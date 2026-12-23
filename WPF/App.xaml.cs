using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using ZenStates.Core.OHWM;
using ZenTimings.Helpers;
using ZenTimings.Localization;
using ZenTimings.Settings;
using ZenTimings.Windows;
using static ZenTimings.Helpers.DriverCleaner;

namespace ZenTimings
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App
    {
        internal const string mutexName = "Local\\ZenTimings";

        private const string cleanupMutexName = "Local\\ZenTimings.DriverCleanup";

        // Held by each cleanup-mode process so it isn't counted as a running app instance.
        private const string cleanupProcessMarkerPrefix = "Local\\ZenTimings.DriverCleanup.Process.";

        private static Mutex cleanupProcessMarker;

        internal static Mutex instanceMutex;
        internal bool createdNew;

        internal static bool? SnapshotFileOverride { get; private set; }
        internal static bool IsSnapshotProviderLaunch { get; private set; }

        private static int? refreshOverrideMs;
        private static int? writeIntervalOverrideMs;
        internal static int ResolveRefreshInterval(int saved) => refreshOverrideMs ?? saved;
        internal static int SnapshotWriteInterval => writeIntervalOverrideMs ?? ExportSettings.Instance.LiveSnapshotIntervalMs;

        internal static bool ApplyRefreshInterval(int value)
        {
            var settings = AppSettings.Instance;
            if (value == ResolveRefreshInterval(settings.AutoRefreshInterval))
                return false;
            refreshOverrideMs = null;
            settings.AutoRefreshInterval = value;
            return true;
        }

        internal static void ApplySnapshotFile(bool enabled, int intervalMs)
        {
            var settings = ExportSettings.Instance;
            if (enabled != (SnapshotFileOverride ?? settings.LiveSnapshotEnabled))
            {
                SnapshotFileOverride = null;
                settings.LiveSnapshotEnabled = enabled;
            }
            if (intervalMs != SnapshotWriteInterval)
            {
                writeIntervalOverrideMs = null;
                settings.LiveSnapshotIntervalMs = intervalMs;
            }
        }

        internal static bool ConfigureSnapshotFile(string[] args)
        {
            if (!SnapshotStartupSwitch.TryRead(args, "--snapshot-file", out var value)
                || !TryReadInterval(args, "--refresh-interval-ms", 60000, false, out var refresh)
                || !TryReadInterval(args, "--snapshot-interval-ms", 3600000, true, out var writeInterval))
                return false;
            SnapshotFileOverride = value;
            IsSnapshotProviderLaunch = value == true;
            refreshOverrideMs = refresh;
            writeIntervalOverrideMs = writeInterval;
            return true;
        }

        private static bool TryReadInterval(string[] args, string name, int maximum, bool allowEveryRefresh, out int? value)
        {
            value = null;
            foreach (string arg in args)
            {
                int equals = arg.IndexOf('=');
                if (!string.Equals(equals < 0 ? arg : arg.Substring(0, equals), name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (equals < 0 || !int.TryParse(arg.Substring(equals + 1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int ms)
                    || !((ms >= 1000 && ms <= maximum) || (allowEveryRefresh && ms == 0)))
                {
                    Console.Error.WriteLine(name + " accepts " + (allowEveryRefresh ? "0 or " : "") + "1000.." + maximum + " milliseconds.");
                    return false;
                }
                value = ms;
            }
            return true;
        }

        public Updater updater;

        internal static bool IsDriverCleanupMode { get; private set; }

        public App()
        {
            // Registered here rather than in OnStartup: the constructor runs before App.xaml's
            // resources (themes, control styles) are loaded and before any static settings are read, and
            // in driver-cleanup mode too, so failures there are logged as well.
            RegisterUnhandledExceptionHandlers();

            // Before App.xaml's resources load, as their styles hold texts too. The driver cleanup process takes the
            // language of the app that started it (see StartDriverCleanup) and does not read the settings.
            string[] args = Environment.GetCommandLineArgs();
            bool cleanup = args.Any(a => string.Equals(a, "/driver-cleanup", StringComparison.OrdinalIgnoreCase));
            UiText.SetLanguage(cleanup ? GetArgument(args, "/language:") : AppSettings.Instance.Language);
        }

        /// <summary>
        /// Must not touch any ZenStates-Core type, directly or through a callee's inlined body: the JIT resolves
        /// those types when it compiles a method, so a missing or unloadable ZenStates-Core.dll would fail here,
        /// outside any try/catch. Everything that uses the library lives in StartApplication.
        /// </summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            if (!ConfigureSnapshotFile(e.Args))
            {
                Shutdown(2);
                return;
            }

            if (!EnsureCoreAssemblyLoads(e))
            {
                Environment.Exit(1);
                return;
            }

            StartApplication(e);
        }

        /// <summary>
        /// Loads ZenStates-Core (by reflection, so no Core type is needed to call it) and reports a missing,
        /// blocked, corrupt or mismatched file with a message instead of an unhandled crash.
        /// </summary>
        private static bool EnsureCoreAssemblyLoads(StartupEventArgs e)
        {
            try
            {
                foreach (AssemblyName name in typeof(App).Assembly.GetReferencedAssemblies())
                {
                    if (name.Name.StartsWith("ZenStates-Core", StringComparison.OrdinalIgnoreCase))
                        Assembly.Load(name);
                }

                return true;
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException)
            {
                CrashLog.Write("Startup (ZenStates-Core)", ex);

                // The driver cleanup process is hidden and unattended: log only
                bool cleanup = e.Args.Any(a => string.Equals(a, "/driver-cleanup", StringComparison.OrdinalIgnoreCase));

                if (!cleanup)
                {
                    try
                    {
                        MessageBox.Show(
                            UiText.Format("CoreAssemblyMissing", ex.Message),
                            "ZenTimings",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                    }
                    catch
                    {
                        // Nothing more can be done if the message box itself fails.
                    }
                }

                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void StartApplication(StartupEventArgs e)
        {
            IsDriverCleanupMode = e.Args.Any(
                a => string.Equals(a, "/driver-cleanup", StringComparison.OrdinalIgnoreCase));

            // Lets the driver diagnostics name the program (or service) that has the InpOut driver open.
            ZenStates.Core.Drivers.IODriverDiagnostics.FindDriverUser = InpOutUsage.FindUser;

            if (IsDriverCleanupMode)
            {
                StartCleanupProcess(e);
                return;
            }

            // Before the first window: the splash shown while waiting for driver cleanup is one
            ApplyCultures();

            WaitForDriverCleanup();

            instanceMutex = new Mutex(true, mutexName, out createdNew);
            AppSettings settings = AppSettings.Instance;

            // Before the splash: a message box can't end up behind it
            AppSettings.ShowLoadNotice();

            if (!createdNew && settings.SingleInstance)
            {
                // App is already running! Exit the application and
                // show the other window.
                InteropMethods.PostMessage(
                    (IntPtr)InteropMethods.HWND_BROADCAST,
                    InteropMethods.WM_SHOWME,
                    IntPtr.Zero,
                    IntPtr.Zero);

                Current.Shutdown();
                Environment.Exit(0);
            }

            updater = new Updater();

            bool startedFromScheduledTask = Array.Exists(e.Args, arg => arg.Equals(StartupHelper.AutostartArgument, StringComparison.OrdinalIgnoreCase));

            GC.KeepAlive(instanceMutex);

            SplashWindow.Start(startedFromScheduledTask && settings.AutostartWithWindows);

            base.OnStartup(e);
        }

        /// <summary>
        /// Numbers and dates are always formatted as en-US (as are the bindings, through FrameworkElement.Language); the
        /// UI culture follows the language of the texts (UiText, selected in the constructor).
        /// </summary>
        private static void ApplyCultures()
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");
            Thread.CurrentThread.CurrentUICulture = UiText.CurrentCulture;

            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(
                    XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
        }

        // Every unexpected exception is written to crash.log (see CrashLog). An exception on the UI
        // thread is also shown and marked handled, so a failure in one action (a link that can't be
        // opened, a dialog that throws) doesn't close the app; the normal exit path still runs later.
        // Set while the error box is open: its message loop keeps timers and layout running, so an
        // exception that repeats is only logged instead of stacking more boxes.
        private static bool showingError;

        private void RegisterUnhandledExceptionHandlers()
        {
            DispatcherUnhandledException += (sender, args) =>
            {
                CrashLog.Write("UI thread", args.Exception);

                // Driver-cleanup mode has no UI and must not linger: log and exit.
                if (IsDriverCleanupMode)
                {
                    args.Handled = true;
                    Environment.Exit(1);
                    return;
                }

                args.Handled = true;

                // Until the main window is up (OnStartup, window construction) there is nothing to keep
                // running: carrying on would leave a windowless process holding the single-instance
                // mutex. Show the error, then exit.
                bool started = Current?.MainWindow is global::ZenTimings.MainWindow mainWindow && mainWindow.IsLoaded;

                if (showingError)
                {
                    if (!started)
                        Environment.Exit(1);
                    return;
                }

                showingError = true;
                string message = CrashLog.LastPath != null
                    ? UiText.Format("UnexpectedErrorWithLog", args.Exception.Message, CrashLog.LastPath)
                    : UiText.Format("UnexpectedError", args.Exception.Message);
                try
                {
                    // Offers to send a report with the exception attached
                    ProblemReport.ShowError(message, "ZenTimings", args.Exception);
                }
                catch
                {
                    // The themed box or the send dialog failed too (a broken theme): fall back to the plain box
                    try
                    {
                        MessageBox.Show(message, "ZenTimings", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    catch
                    {
                        // Nothing more can be done if the message box itself fails.
                    }
                }
                finally
                {
                    showingError = false;
                }

                if (!started)
                    Environment.Exit(1);
            };

            // Unobserved task exceptions no longer end the process (.NET 4.5+); log them only.
            TaskScheduler.UnobservedTaskException += (sender, args) =>
            {
                CrashLog.Write("Unobserved task", args.Exception);
                args.SetObserved();
            };

            // Background-thread crashes can't be stopped here; record them before the process ends.
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
                CrashLog.Write("Background thread", args.ExceptionObject, args.IsTerminating);
        }

        private static void StartCleanupProcess(StartupEventArgs e)
        {
            using (Process current = Process.GetCurrentProcess())
                cleanupProcessMarker = new Mutex(false, cleanupProcessMarkerPrefix + current.Id);

            NotificationLevel notificationLevel = GetNotificationLevel(e.Args);

            using (Mutex cleanupMutex = new Mutex(false, cleanupMutexName))
            {
                AcquireMutex(cleanupMutex);

                try
                {
                    DriverCleaner.Cleanup(notificationLevel, GetParentProcessId(e.Args));
                }
                finally
                {
                    cleanupMutex.ReleaseMutex();
                }
            }

            // Keep the notification alive only after the mutex is released, so a new instance isn't blocked.
            DriverCleanerNotification.WaitForPending();

            Environment.Exit(0);
        }

        // The ZenTimings process that started the cleanup; it may still be exiting while the cleanup
        // runs, so it must not count as another program using the driver.
        private static int GetParentProcessId(string[] args)
        {
            string value = args.FirstOrDefault(a => a.StartsWith("/parent:", StringComparison.OrdinalIgnoreCase))?.Substring("/parent:".Length);

            return int.TryParse(value, out int parentId) ? parentId : 0;
        }

        private static string GetArgument(string[] args, string prefix)
        {
            return args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Substring(prefix.Length);
        }

        private static NotificationLevel GetNotificationLevel(string[] args)
        {
            string value = GetArgument(args, "/notifications:");

            if (Enum.TryParse(value, true, out NotificationLevel level))
                return level;

            return NotificationLevel.All;
        }

        private static void WaitForDriverCleanup()
        {
            using (Mutex cleanupMutex = new Mutex(false, cleanupMutexName))
            {
                if (AcquireMutex(cleanupMutex, 0))
                {
                    cleanupMutex.ReleaseMutex();
                    return;
                }

                // Defer the update check here; it is performed by the regular
                // SplashWindow.Start() call in OnStartup once cleanup has finished.
                SplashWindow.Start(true);
                SplashWindow.Loading(UiText.Get("WaitingForDriverCleanup"));

                AcquireMutex(cleanupMutex);
                cleanupMutex.ReleaseMutex();

                // SplashWindow.Stop();
            }
        }

        internal static void CleanupDriverIfLastInstance(NotificationLevel notificationLevel = NotificationLevel.All)
        {
            using (Mutex cleanupMutex = new Mutex(false, cleanupMutexName))
            {
                AcquireMutex(cleanupMutex);

                try
                {
                    if (!IsLastInstance())
                        return;

                    if (!StartDriverCleanup(notificationLevel))
                        return;
                }
                finally
                {
                    cleanupMutex.ReleaseMutex();
                }
            }
        }

        /// <summary>
        /// Waits for the mutex. An abandoned mutex (previous owner exited without
        /// releasing it) is still acquired by the caller, so treat it as success.
        /// </summary>
        private static bool AcquireMutex(Mutex mutex, int millisecondsTimeout = Timeout.Infinite)
        {
            try
            {
                return mutex.WaitOne(millisecondsTimeout);
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        private static bool IsLastInstance()
        {
            int currentProcessId;
            string currentProcessName;

            using (Process currentProcess = Process.GetCurrentProcess())
            {
                currentProcessId = currentProcess.Id;
                currentProcessName = currentProcess.ProcessName;
            }

            Process[] processes = Process.GetProcessesByName(currentProcessName);

            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (process.Id != currentProcessId && !IsCleanupProcess(process.Id))
                            return false;
                    }
                    catch
                    {
                    }
                }

                return true;
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }

        private static bool IsCleanupProcess(int processId)
        {
            if (Mutex.TryOpenExisting(cleanupProcessMarkerPrefix + processId, out Mutex marker))
            {
                marker.Dispose();
                return true;
            }

            return false;
        }

        internal static bool StartDriverCleanup(NotificationLevel notificationLevel = NotificationLevel.All)
        {
            if (IsDriverCleanupMode)
                return false;

            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                string arguments = "/driver-cleanup /notifications:" + notificationLevel.ToString().ToLowerInvariant();

                using (Process current = Process.GetCurrentProcess())
                    arguments += " /parent:" + current.Id;

                // A culture name has no spaces or quotes; empty means the system language there too
                if (!string.IsNullOrEmpty(UiText.ConfiguredLanguage))
                    arguments += " /language:" + UiText.ConfiguredLanguage;

                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = arguments,
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });

                return true;
            }
            catch
            {
                /*
                 * Cleanup must never prevent ZenTimings from closing.
                 */
                return false;
            }
        }
    }
}
