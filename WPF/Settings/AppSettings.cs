using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml.Linq;
using ZenTimings.Helpers;
using ZenTimings.Localization;
using ZenTimings.Utils;
using static ZenTimings.Helpers.DriverCleaner;

namespace ZenTimings.Settings
{
    [Serializable]
    public sealed class AppSettings : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public const int VersionMajor = 1;
        public const int VersionMinor = 17;

        private static readonly string Filename = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.xml");
        public const string AGESA_UNKNOWN = "Unknown";

        private static AppSettings _instance = null;

        private AppSettings() { }

        // One-shot exports honor the user's driver options but must never create, migrate or back up their preferences.
        internal static bool ReadOnlyForSession { get; set; }

        public static AppSettings CreateDefaults() => new AppSettings();

        public static AppSettings Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = new AppSettings().Load();
                }

                return _instance;
            }
        }

        public enum Theme : int
        {
            Light,
            Dark,
            DarkMint,
            DarkMintGradient,
            AsusRog,
            Dracula,
            RetroWave,
            BurntOrange,
            Charcoal,
            Black,
        }

        public enum ScreenshotType : int
        {
            Window,
            Desktop,
        }

        public enum ImpedanceTableSource : int
        {
            AOD,
            APOB
        }

        /// <summary>Which update feed the updater checks.</summary>
        public enum ReleaseChannel : int
        {
            /// <summary>Stable releases only.</summary>
            Stable,
            /// <summary>Beta releases only.</summary>
            Beta,
            /// <summary>Both feeds; the newer version wins.</summary>
            Any,
        }

        public enum VoltageSensorSource : int
        {
            Auto = -1,
            SuperIo,
            Svi3,
            Aod
        }

        public AppSettings Create(bool save = true)
        {
            if (save) Save();

            return this;
        }

        public AppSettings Reset() => Create();

        /// <summary>
        /// Set when the settings file could not be read as a whole or had values dropped. Shown by
        /// <see cref="ShowLoadNotice"/> once the app starts; never shown while loading, because that runs in the
        /// App constructor, before the app has any window or message loop of its own.
        /// </summary>
        private static string loadNotice;

        public AppSettings Load()
        {
            try
            {
                if (File.Exists(Filename))
                {
                    return LoadTolerant();
                }
            }
            catch (Exception ex)
            {
                // Not XML at all, or nothing in it could be used: start with defaults, keep the old file as .bak
                Debug.WriteLine(ex.Message);
                string backup = BackupUnreadableFile();
                loadNotice = backup != null ? UiText.Format("UnreadableSettingsBackup", backup) : UiText.Get("UnreadableSettings");
            }

            return Create();
        }

        /// <summary>Shows what <see cref="Load"/> had to report, once. Call it where a message box is safe (not from a constructor).</summary>
        public static void ShowLoadNotice()
        {
            string notice = loadNotice;
            loadNotice = null;

            if (notice == null)
                return;

            try
            {
                MessageBox.Show(notice, UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                // Must never stop the startup
                Debug.WriteLine(ex.Message);
            }
        }

        /// <summary>
        /// Reads the settings file. Values written by older versions are migrated, and a value that can't be read
        /// (an enum name that no longer exists, text in a number) is dropped, so it takes its default while the
        /// rest of the file is kept. Throws only when the file is not usable at all.
        /// </summary>
        private AppSettings LoadTolerant()
        {
            // Read as text, not from the stream: files of earlier versions are UTF-8 but declare encoding="utf-16",
            // and a stream reader would trust the declaration and fail
            XDocument doc;
            using (StreamReader reader = new StreamReader(Filename))
                doc = XDocument.Load(reader);
            XElement root = doc.Root;

            if (root == null)
                throw new InvalidDataException("The settings file has no root element.");

            bool migrated = MigrateLegacyValues(root);

            AppSettings settings;
            try
            {
                settings = Deserialize(doc);
            }
            catch (InvalidOperationException)
            {
                // Find the elements that can't be read, one at a time, and leave them out
                int dropped = 0;
                foreach (XElement element in root.Elements().ToList())
                {
                    XDocument single = new XDocument(new XElement(root.Name, element));
                    try
                    {
                        Deserialize(single);
                    }
                    catch (InvalidOperationException)
                    {
                        Debug.WriteLine("Settings: dropped unreadable value " + element.Name.LocalName);
                        element.Remove();
                        dropped++;
                    }
                }

                // Still failing with every value checked on its own: the file is not usable
                settings = Deserialize(doc);

                if (dropped > 0)
                {
                    string backup = BackupUnreadableFile();
                    loadNotice = backup != null
                        ? UiText.Format("UnreadableSettingsBackup", backup)
                        : UiText.Get("UnreadableSettings");
                }

                migrated = true;
            }

            // Writes the migrated values back, so the old ones are not read again
            if (migrated)
                settings.Save();

            return settings;
        }

        private static AppSettings Deserialize(XDocument doc)
        {
            return XmlUtils.DeserializeFromXmlString<AppSettings>(doc.ToString(SaveOptions.DisableFormatting));
        }

        /// <summary>Renamed values of earlier versions. Returns true when something was changed.</summary>
        private static bool MigrateLegacyValues(XElement root)
        {
            bool changed = false;

            foreach (XElement channel in root.Elements("UpdateReleaseChannel"))
            {
                // The Release channel was renamed to Stable
                if (string.Equals(channel.Value.Trim(), "Release", StringComparison.OrdinalIgnoreCase))
                {
                    channel.Value = nameof(ReleaseChannel.Stable);
                    changed = true;
                }
            }

            return changed;
        }

        // The file is replaced with defaults when it can't be read, so the old one is kept for the user to look at or repair
        private static string BackupUnreadableFile()
        {
            if (ReadOnlyForSession)
                return null;

            try
            {
                string backup = Filename + ".bak";
                File.Copy(Filename, backup, true);
                return backup;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.Message);
                return null;
            }
        }

        public void Save()
        {
            if (ReadOnlyForSession)
                return;

            try
            {
                // Without the driver the app does not start, so a file made now would only hold defaults. An existing
                // one is saved as usual.
                if (!DriverHelper.IsPawnIoInstalled && !File.Exists(Filename))
                {
                    Debug.WriteLine("Settings not saved: PawnIO is not installed and there is no settings file yet.");
                    return;
                }

                Version = new Version(VersionMajor, VersionMinor).ToString();

                string xmlContent = XmlUtils.SerializeToXml<AppSettings>(this);
                XmlUtils.WriteAllTextAtomic(Filename, xmlContent);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.Message);
                ZenTimings.Theming.MessageBox.Show(
                    UiText.Get("SaveSettingsFailed"),
                    UiText.Get("Error"),
                    ZenTimings.Theming.MessageBoxButton.OK,
                    ZenTimings.Theming.MessageBoxImage.Error);
            }
        }

        private static Uri ThemeUri(string name) =>
            new Uri("pack://application:,,,/ZenTimings;component/Themes/" + name + ".xaml", UriKind.Absolute);

        // Maps each theme by enum value (not by index) to its resource dictionary.
        private static Uri GetThemeUri(Theme theme)
        {
            switch (theme)
            {
                case Theme.Light: return ThemeUri("Light");
                case Theme.Dark: return ThemeUri("Dark");
                case Theme.DarkMint: return ThemeUri("DarkMint");
                case Theme.DarkMintGradient: return ThemeUri("DarkMintGradient");
                case Theme.AsusRog: return ThemeUri("AsusRog");
                case Theme.Dracula: return ThemeUri("Dracula");
                case Theme.RetroWave: return ThemeUri("RetroWave");
                case Theme.BurntOrange: return ThemeUri("BurntOrange");
                // Charcoal.xaml is not part of the build. Previous builds mapped the
                // stored "Charcoal" value (selected via the "Black" combo item) to Black.xaml.
                case Theme.Charcoal: return ThemeUri("Black");
                case Theme.Black: return ThemeUri("Black");
                default: return ThemeUri("DarkMintGradient");
            }
        }

        public void ApplyTheme()
        {
            try
            {
                ZenTimings.Theming.ThemeManager.SetTheme(GetThemeUri(AppTheme));
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.Message);

                try
                {
                    ZenTimings.Theming.ThemeManager.SetTheme(GetThemeUri(Theme.DarkMintGradient));
                }
                catch (Exception fallbackEx)
                {
                    Debug.WriteLine(fallbackEx.Message);
                }
            }

            try
            {
                ThemedWindow.RefreshAllOpenWindows();
            }
            catch { }
        }

        public string Version { get; set; } = new Version(VersionMajor, VersionMinor).ToString();

        private bool _autoRefresh = true;
        public bool AutoRefresh
        {
            get => _autoRefresh;
            set
            {
                if (_autoRefresh != value)
                {
                    _autoRefresh = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AutoRefresh)));
                }
            }
        }

        private int _autoRefreshInterval = 2000;
        public int AutoRefreshInterval
        {
            get => _autoRefreshInterval;
            set
            {
                if (_autoRefreshInterval != value)
                {
                    _autoRefreshInterval = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AutoRefreshInterval)));
                }
            }
        }
        public bool AdvancedMode { get; set; } = true;

        private string _language = "";

        /// <summary>
        /// The user interface language: "" for the Windows display language, else a culture name such as "en" or "de".
        /// Applied at startup; a name without texts falls back to the system language, then to English.
        /// </summary>
        public string Language
        {
            get => _language;
            set => _language = NormalizeLanguage(value);
        }

        /// <summary>
        /// Trims the setting and maps the values of the earlier numeric language option (System, English,
        /// SimplifiedChinese, by name or number) to culture names, so an old settings file keeps its choice.
        /// </summary>
        internal static string NormalizeLanguage(string value)
        {
            string language = value?.Trim() ?? "";
            switch (language)
            {
                case "0":
                case "System":
                    return "";
                case "1":
                case "English":
                    return "en";
                case "2":
                case "SimplifiedChinese":
                    return "zh-CN";
                default:
                    return language;
            }
        }

        public Theme AppTheme { get; set; } = Theme.DarkMintGradient;
        public ScreenshotType ScreenshotMode { get; set; } = ScreenshotType.Window;
        public string ScreenshotSaveLocation { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Screenshots");
        public bool CheckForUpdates { get; set; } = true;
#if BETA
        public ReleaseChannel UpdateReleaseChannel { get; set; } = ReleaseChannel.Any;
#else
        public ReleaseChannel UpdateReleaseChannel { get; set; } = ReleaseChannel.Stable;
#endif

        /// <summary>
        /// Migration only: reads the old on/off beta setting from settings files written before
        /// <see cref="UpdateReleaseChannel"/> existed (on maps to Any, off to Stable). Never written back.
        /// </summary>
        [Browsable(false)]
        public bool? ParticipateInBetaUpdates
        {
            get => null;
            set
            {
                if (value.HasValue)
                    UpdateReleaseChannel = value.Value ? ReleaseChannel.Any : ReleaseChannel.Stable;
            }
        }

        public bool ShouldSerializeParticipateInBetaUpdates() => false;
        public string UpdaterSkippedVersion { get; set; } = "";
        public string DriverUpdateLastSkippedVersion { get; set; } = "";
        public string UpdaterRemindLaterAt { get; set; } = "";
        public bool MinimizeToTray { get; set; }
        public bool SaveWindowPosition { get; set; } = true;
        public bool EnableWindowSnapping { get; set; } = true;
        public string WindowSnapStates { get; set; } = "";
        public bool AutostartWithWindows { get; set; }
        public int AutostartDelaySeconds { get; set; } = 12;
        public bool StartMinimized { get; set; }
        public bool AutoUninstallDriver { get; set; } = true;
        public int AutoUninstallDriverNotificationLevel { get; set; } = (int)NotificationLevel.All;
        /// <summary>Load the InpOut driver at all (<see cref="ZenStates.Core.CoreOptions.LoadInpOutDriver"/>); off skips loading it and the features that need it (AOD, BCLK). Applies on restart.</summary>
        public bool LoadInpOutDriver { get; set; } = true;
        /// <summary>Show the error at startup when the inpoutx64 driver can't be loaded (e.g. blocked by the system). Not applicable when <see cref="LoadInpOutDriver"/> is off.</summary>
        public bool ShowInpOutDriverError { get; set; } = true;
        public double WindowLeft { get; set; } = -1;
        public double WindowTop { get; set; } = -1;
        public double SysInfoWindowLeft { get; set; } = -1;
        public double SysInfoWindowTop { get; set; } = -1;
        public double SysInfoWindowWidth { get; set; }
        public double SysInfoWindowHeight { get; set; }
        public double SensorsWindowLeft { get; set; } = -1;
        public double SensorsWindowTop { get; set; } = -1;
        public double SensorsWindowWidth { get; set; }
        public double SensorsWindowHeight { get; set; }
        public double AdvancedTimingsWindowLeft { get; set; } = -1;
        public double AdvancedTimingsWindowTop { get; set; } = -1;
        public double AdvancedTimingsWindowWidth { get; set; }
        public double AdvancedTimingsWindowHeight { get; set; }
        public string NotifiedChangelog { get; set; } = "";
        public string LastCrashOffered { get; set; } = "";
        public bool SingleInstance { get; set; } = true;
        public bool AutoOpenTelemetry { get; set; } = false;
        public bool ShowUclkRatio { get; set; } = false;
        public bool FirstStart { get; set; } = true;
        public int CornerRadius { get; set; } = 0;
        public ImpedanceTableSource ImpedanceTableSrc { get; set; } = ImpedanceTableSource.APOB;
        public VoltageSensorSource VsocSensorSource { get; set; } = VoltageSensorSource.Auto;
        public VoltageSensorSource VddioSensorSource { get; set; } = VoltageSensorSource.Auto;
        public VoltageSensorSource VmiscSensorSource { get; set; } = VoltageSensorSource.Auto;

        public string GetWindowSnapTarget(string windowId)
        {
            if (string.IsNullOrWhiteSpace(windowId) || string.IsNullOrWhiteSpace(WindowSnapStates))
                return null;

            foreach (var entry in WindowSnapStates.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split(new[] { '=' }, 2);
                if (parts.Length == 2 && string.Equals(parts[0], windowId, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrWhiteSpace(parts[1]) ? null : parts[1];
            }

            return null;
        }

        public void SetWindowSnapTarget(string windowId, string targetId)
        {
            if (string.IsNullOrWhiteSpace(windowId))
                return;

            var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(WindowSnapStates))
            {
                foreach (var entry in WindowSnapStates.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = entry.Split(new[] { '=' }, 2);
                    if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]))
                        entries[parts[0]] = parts[1];
                }
            }

            if (string.IsNullOrWhiteSpace(targetId))
                entries.Remove(windowId);
            else
                entries[windowId] = targetId;

            WindowSnapStates = string.Join(";", entries.Select(x => $"{x.Key}={x.Value}"));
        }
    }
}
