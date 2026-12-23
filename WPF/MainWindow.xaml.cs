using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZenStates.Core;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Aod;
using ZenStates.Core.Hardware.DRAM;
using ZenStates.Core.Hardware.DRAM.DDR5.Pmic;
using ZenStates.Core.Hardware.DRAM.DDR5.Spd;
using ZenStates.Core.Hardware.Mock;
using ZenStates.Core.OHWM;
using ZenTimings.Common;
using ZenTimings.Controls;
using ZenTimings.Export;
using ZenTimings.Helpers;
using ZenTimings.Localization;
using ZenTimings.Plugin;
using ZenTimings.Settings;
using ZenTimings.Utils;
using ZenTimings.ViewModels;
using ZenTimings.Windows;
using static ZenTimings.Helpers.DriverCleaner;
using Forms = System.Windows.Forms;
using MessageBox = ZenTimings.Theming.MessageBox;
using MessageBoxButton = ZenTimings.Theming.MessageBoxButton;
using MessageBoxButtonModel = ZenTimings.Theming.MessageBoxButtonModel;
using MessageBoxButtons = ZenTimings.Theming.MessageBoxButtons;
using MessageBoxImage = ZenTimings.Theming.MessageBoxImage;
using MessageBoxModel = ZenTimings.Theming.MessageBoxModel;
using MessageBoxResult = ZenTimings.Theming.MessageBoxResult;
//using OpenHardwareMonitor.Hardware;

namespace ZenTimings
{
    /// <summary>
    ///     Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : ThemedWindow
    {
        private readonly List<BiosACPIFunction> biosFunctions = new List<BiosACPIFunction>();
        private readonly BiosMemController BMC;
        private readonly Cpu cpu;
        private readonly DispatcherTimer PowerCfgTimer = new DispatcherTimer();
        private readonly AppSettings settings = AppSettings.Instance;
        private readonly List<IPlugin> plugins = new List<IPlugin>();
        private SystemInfoWindow siWnd = null;
        private volatile bool systemInfoWindowOpen;
        private volatile bool sensorsWindowOpen;

        // The ASUS WMI sensors from the core; a debug report's window has those rebuilt from the report,
        // whose values don't change
        private AsusWmiHardware AsusWmi => isMockWindow ? mockData?.AsusWmi : cpu?.systemInfo?.GetAsusWmi();
        private AdvancedTimingsWindow advancedTimingsWnd = null;
        private ApobInfoWindow apobInfoWnd = null;
        private ApcbInfoWindow apcbInfoWnd = null;
        private SensorsWindow sensorsWindw = null;
        private OptionsDialog optionsWnd = null;
        private ExportDialog exportWnd = null;
        private AboutDialog aboutWnd = null;
        internal readonly Forms.NotifyIcon _notifyIcon;
        private bool compatMode;
        private Control timingsPanel;
        private readonly MainViewModel mainViewModel;
        private float lastMclk = 0;
        private readonly bool isMockWindow = false;
        private readonly MockSystemData mockData;

        // TODO: Refactor DDR4 to use view model only
        private static readonly string[] Ddr4DramSensorNames =
        {
            "DRAM Voltage",
            "CPU VDDIO",
            "VDIMM",
            "VDDIO",
            "CPU VDDIO Memory",
            // Boards with a separate rail per DIMM pair (ROG ZENITH EXTREME, ZENITH II EXTREME)
            "DIMM A/B",
            "DIMM C/D"
        };

        private readonly string AssemblyProduct = ((AssemblyProductAttribute)Attribute.GetCustomAttribute(
            Assembly.GetExecutingAssembly(),
            typeof(AssemblyProductAttribute), false)).Product;

        private readonly string AssemblyVersion = ((AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(
            Assembly.GetExecutingAssembly(),
            typeof(AssemblyFileVersionAttribute), false)).Version;


        public void CheckForDriver()
        {
            if (DriverHelper.IsPawnIoInstalled)
            {
                var currentVersion = DriverHelper.Version;
                var newVersion = DriverHelper.BundledVersion;
                var skippedVersion = !string.IsNullOrEmpty(AppSettings.Instance.DriverUpdateLastSkippedVersion)
                    ? new Version(AppSettings.Instance.DriverUpdateLastSkippedVersion)
                    : new Version(0, 0, 0, 0);

                if (skippedVersion < newVersion && currentVersion < newVersion)
                {
                    DriverUpdateWindow driverUpdateWindow = new DriverUpdateWindow(currentVersion, newVersion)
                    {
                        Owner = Application.Current.MainWindow
                    };

                    bool? result = driverUpdateWindow.ShowDialog();

                    if (driverUpdateWindow.IsSkipChecked)
                    {
                        AppSettings.Instance.DriverUpdateLastSkippedVersion = newVersion.ToString();
                        AppSettings.Instance.Save();
                    }

                    if (result == true)
                    {
                        SplashWindow.Stop();
                        // Restart even if the update failed: the previous driver may still be usable,
                        // and if it was removed the new instance offers to install it again.
                        DriverHelper.InstallPawnIO();
                        Restart(false);
                        TerminateStartup();
                    }
                }
            }
            else
            {
                {
                    string bundledVersion = "";
                    try
                    {
                        bundledVersion = " " + DriverHelper.BundledVersion;
                    }
                    catch
                    {
                        // The version is only shown in the prompt
                    }

                    const string pawnIoUrl = "https://github.com/namazso/PawnIO";
                    ZenTimings.Theming.MessageBoxResult result;

                    // The splash is topmost and has no taskbar button; the prompt is shown as a normal window instead
                    SplashWindow.HideIfOpen();
                    do
                    {
                        result = ZenTimings.Theming.MessageBox.Show(
                            new ZenTimings.Theming.MessageBoxModel
                            {
                                Caption = UiText.Get("PawnIoRequired"),
                                Text = UiText.Format("PawnIoInstallPrompt", bundledVersion, pawnIoUrl),
                                Icon = ZenTimings.Theming.MessageBoxImage.Information,
                                ShowInTaskbar = true,
                                Buttons = new[]
                                {
                                    ZenTimings.Theming.MessageBoxButtons.Ok(UiText.Get("InstallPawnIo")),
                                    ZenTimings.Theming.MessageBoxButtons.Custom(UiText.Get("OpenGitHub")),
                                    ZenTimings.Theming.MessageBoxButtons.Cancel(UiText.Get("Exit")),
                                },
                            });

                        // The link button opens the page and asks again
                        if (result == ZenTimings.Theming.MessageBoxResult.Custom)
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo(pawnIoUrl) { UseShellExecute = true });
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"Could not open {pawnIoUrl}: {ex.Message}");
                            }
                        }
                    } while (result == ZenTimings.Theming.MessageBoxResult.Custom);

                    if (result == ZenTimings.Theming.MessageBoxResult.OK)
                    {
                        SplashWindow.Stop();
                        if (!DriverHelper.InstallPawnIO())
                        {
                            // InstallPawnIO has already shown the error; restarting would only ask again
                            Application.Current.Shutdown();
                            TerminateStartup();
                        }
                        Restart(false);
                        TerminateStartup();
                    }
                    else
                    {
                        // Cancel, or the dialog closed without an answer: there is no driver to run with
                        Application.Current.Shutdown();
                        TerminateStartup();
                    }
                }
            }
        }

        public MainWindow()
        {
            try
            {
                SplashWindow.Loading("PawnIO");
                CheckForDriver();

                SplashWindow.Loading(UiText.Get("Core"));
                // Core initialization does most of the startup work; its stages are shown when
                // CpuSingleton.VerboseProgress is on (off by default, the splash just says "Core").
                CpuSingleton.LoadInpOutDriver = settings.LoadInpOutDriver;
                CpuSingleton.InitProgress = (stage, detail) => SplashWindow.Loading(UiText.Format("CoreLoading", CoreText.For(stage, detail)));
                cpu = CpuSingleton.Instance;
                CpuSingleton.InitProgress = null;

                if (cpu.info.family.Equals(Cpu.Family.UNSUPPORTED))
                {
                    throw new ApplicationException(UiText.Get("UnsupportedCpuFamily"));
                }
                else if (cpu.info.codeName.Equals(Cpu.CodeName.Unsupported))
                {
                    SplashWindow.HideIfOpen();
                    try
                    {
                        ProblemReport.ShowError(UiText.Get("UnsupportedCpuModel"), UiText.Get("UnsupportedCpuModelTitle"), null, null,
                            MessageBoxImage.Warning, UiText.Get("Continue"));
                    }
                    finally
                    {
                        SplashWindow.ShowIfOpen();
                    }
                }

                if (!cpu.RyzenSmu.IsLoaded)
                {
                    HandleError(UiText.Get("SmuDriverMissing"), UiText.Get("DriverError"));
                    ExitApplication();
                    TerminateStartup();
                }

                // TODO: Add crash-logger and dump any info available to a file for debugging.
                var memoryConfig = cpu.GetMemoryConfig() ?? throw new ApplicationException(UiText.Get("MemoryControllerReadFailed"));
                var memoryType = memoryConfig.Type;

                IconSource = GetIcon("pack://application:,,,/ZenTimings;component/Resources/ZenTimings2022.ico", 16);
                _notifyIcon = GetTrayIcon();

                InitializeComponent();
                //SetResourceReference(NativeBorderBrushProperty, "WindowBorderColor");

                SplashWindow.Loading(UiText.Get("Timings"));
                var timings = ReadTimings();

                SplashWindow.Loading(UiText.Get("MemoryModules"));

                // The SPD read (only the init subset; the SPD window reads the rest) started with the core and ran next to
                // the rest of its startup. What is left of it is waited for here, so the module names, their logos and the
                // PMIC data are in the first frame instead of the module list changing right after the window opens.
                memoryConfig?.WaitForSpdInfo(SpdStartupWaitMs);
                // When the SPD read is already done here, the module list below is built from the full data and there is
                // nothing to apply later; a second rebuild would only make the window change right after it opens.
                bool spdLoadedBeforeModules = memoryConfig.IsSpdInfoLoaded;
                ReadMemoryModulesInfo(memoryConfig?.Modules);

                if (spdLoadedBeforeModules)
                    Interlocked.Exchange(ref spdInfoHandled, 1);

                memoryConfig.SpdInfoLoaded += MemoryConfig_SpdInfoLoaded;
                if (!spdLoadedBeforeModules && memoryConfig.IsSpdInfoLoaded)
                    MemoryConfig_SpdInfoLoaded(memoryConfig, EventArgs.Empty);

                SplashWindow.Loading(UiText.Get("Sensors"));
                new Task(() => cpu.systemInfo?.UpdateSensors()).Start();

                // Motherboard logo
                SplashWindow.Loading(UiText.Get("Resources"));
                var motherboardLogoName = VendorUtils.GetMotherboardLogo(cpu.systemInfo);
                if (motherboardLogoName != null)
                {
                    motherboardLogoImage.SetResourceReference(Image.SourceProperty, motherboardLogoName);
                }

                if (settings.AdvancedMode)
                {
                    hardwareRefreshAvailable = true;
                    PowerCfgTimer.Interval = TimeSpan.FromMilliseconds(settings.AutoRefreshInterval);
                    PowerCfgTimer.Tick += PowerCfgTimer_Tick;

                    SplashWindow.Loading(UiText.Get("ReadingPowerTable"));
                    if (!WaitForPowerTable())
                    {
                        SplashWindow.Loading(UiText.Get("PowerTableError"));
                    }
                    // I/O driver currently used for AOD (memory impedance values) and the BCLK clock registers
                    // Skipped when the user turned the driver off in Options: nothing was loaded, so there is nothing to wait for or report
                    if (settings.LoadInpOutDriver)
                    {
                        SplashWindow.Loading(UiText.Get("IoDriver"));
                        if (!WaitForInpoutDriverLoad() && settings.ShowInpOutDriverError)
                        {
                            ShowInpOutDriverError();
                        }
                    }

                    SplashWindow.Loading(UiText.Get("Plugins"));
                    if (memoryType == MemType.DDR4 || memoryType == MemType.LPDDR4)
                    {
                        SplashWindow.Loading(UiText.Get("Svi2Plugin"));
                        plugins.Add(new SVI2Plugin(cpu));
                        //ReadSVI();

                        SplashWindow.Loading(UiText.Get("MemoryController"));
                        BMC = new BiosMemController();
                    }
                    //plugins.Add(new OHWMPlugin());
                    //plugins[1].Open();
                }

                // What the reports sent from error boxes and menus include from this window
                ProblemReport.BiosMemController = BMC;

                mainViewModel = new MainViewModel(
                    timings,
                    memoryType,
                    compatMode,
                    settings,
                    plugins,
                    motherboardLogoName,
                    GetAgesaVersion(),
                    ModulePmicData(0)
                );

                DataContext = mainViewModel;

                // Both BCLK measurements run in the background while the core starts, so the memory side value can still
                // be missing here. When it arrives the core corrects the power table clocks (MCLK, FCLK, UCLK) and raises
                // the event, which updates the frequency read above. It may also have arrived between the read above
                // and the subscription, so the frequency is read once more after subscribing.
                if (cpu.bclk != null)
                {
                    cpu.bclk.MemoryBclkChanged += Bclk_MemoryBclkChanged;
                    Bclk_MemoryBclkChanged(cpu.bclk, EventArgs.Empty);
                }

                SplashWindow.Loading(UiText.Get("Done"));

                AddTimingsPanel(memoryType);

                // This blocks needs to be after the timings panel is added, because DDR4 still targets the actual elements for some of the timings
                // TODO: Check if works now with the new MVVM approach
                if (settings.AdvancedMode)
                {
                    if (memoryType == MemType.DDR4 || memoryType == MemType.LPDDR4)
                    {
                        ReadDDR4MemoryConfig();
                        ReadSVI();
                    }
                    StartAutoRefresh();
                }
                SetWindowTitle();
                UpdateLiveSnapshotIndicator();
                RestoreWindowPosition();

                ShowChangelog();
            }
            catch (Exception ex)
            {
                var offerReport = (ex as CoreException).Status != CoreStatus.NotAmdCpu;
                HandleError(CoreText.For(ex), UiText.Get("Error"), ex, offerReport);
                ExitApplication();
                TerminateStartup();
            }
        }

        private static void TerminateStartup()
        {
            Environment.Exit(0);
        }

        private void ShowChangelog()
        {
            if (App.IsSnapshotProviderLaunch)
                return;

            if (!settings.NotifiedChangelog.Equals(AssemblyVersion))
            {
                SplashWindow.HideIfOpen();
                new Changelog().ShowDialog();
                settings.NotifiedChangelog = AssemblyVersion;
                settings.Save();
                SplashWindow.ShowIfOpen();
            }
        }

        private MainWindow(MainViewModel viewModel, MockSystemData mockData)
        {
            cpu = CpuSingleton.Instance;
            this.isMockWindow = true;
            this.mockData = mockData;
            mainViewModel = viewModel;

            IconSource = GetIcon("pack://application:,,,/ZenTimings;component/Resources/ZenTimings2022.ico", 16);
            InitializeComponent();

            DataContext = viewModel;
            AddTimingsPanel(viewModel.MemoryType, mockData.CpuInfo.family, mockData.CpuInfo.smuType, mockData.Apob != null && mockData.Apob.IsValid);

            if (timingsPanel is DDR4TimingsPanel ddr4Panel)
                ApplyDdr4Vsoc(ddr4Panel, false);

            // DDR4 takes its ODT/RTT/drive strength fields from the APOB, or else from the BIOS memory controller
            // config, which also has the VDIMM / VTT setpoints; a report carries it as a byte dump. Too short a dump
            // would read past the Resistances layout.
            bool hasBmcTable = mockData.BiosMemControllerTable != null &&
                mockData.BiosMemControllerTable.Length >= Marshal.SizeOf(typeof(BiosMemController.Resistances));

            if ((viewModel.MemoryType == MemType.DDR4 || viewModel.MemoryType == MemType.LPDDR4) &&
                (hasBmcTable || GetApobDdr4ChannelConfig() != null))
            {
                if (hasBmcTable)
                    BMC = new BiosMemController { Table = mockData.BiosMemControllerTable };

                try
                {
                    ApplyDdr4MemoryConfig(timingsPanel as DDR4TimingsPanel);
                    ddr4MemoryConfigApplied = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Debug report: could not apply the BIOS memory controller config: {ex.Message}");
                }
            }

            // The window already shows the report's CPU and board, so the title only marks it as a report and names
            // the build that wrote it. The commit hash is left out: anything longer widens this SizeToContent
            // window in simple mode, as its title bar does not trim.
            string version = mockData.ReportVersion?.Split('+')[0];
            Title = version != null ? UiText.Format("DebugReportVersion", version) : UiText.Get("DebugReport");

            // A debug report is a read-only snapshot: the menu and the screenshot act on the live machine. Module
            // selection needs every channel's timings, which only reports carrying the register dump provide.
            MainMenu.IsEnabled = false;
            buttonSensors.IsEnabled = false;
        }

        private void AddTimingsPanel(MemType memoryType)
        {
            var apob = cpu.info.apob;
            AddTimingsPanel(memoryType, cpu.info.family, cpu.smu.SMU_TYPE, apob != null && apob.IsValid);
        }

        // The AOD-driven panels show the report's AOD fields in a mock window, never the live machine's.
        private LegacyDDR5APUTimingsPanel CreateLegacyApuPanel()
        {
            return mockData != null
                ? new LegacyDDR5APUTimingsPanel(mockData.AodData)
                : new LegacyDDR5APUTimingsPanel();
        }

        // The LPDDR5 panel shows the APOB mode registers: Rembrandt with LPDDR5
        // Other APUs (Phoenix, Krackan, Strix) keep the other panel for now, currently no LPDDR5(X) reports available.
        private bool UseLpddr5Panel()
        {
            //var apob = mockData != null ? mockData.Apob : cpu?.info.apob;
            Cpu.CodeName? codeName = mockData != null ? mockData.CpuInfo.codeName : cpu?.info.codeName;
            return codeName == Cpu.CodeName.Rembrandt; // || apob?.ActiveLpddr5ModeRegisters != null;
        }

        // LPDDR5: the ODT / drive strength / Vref rows come from the APOB mode registers
        private LPDDR5TimingsPanel CreateLpddr5Panel()
        {
            var apob = mockData != null ? mockData.Apob : cpu?.info.apob;
            return new LPDDR5TimingsPanel(apob?.ActiveLpddr5ModeRegisters);
        }

        // Creates the timings panel the main window shows. The All DIMMs window creates its per-channel panels
        // through the same factory, so they match the main one (AOD source, report data in a mock window).
        private Func<Control> timingsPanelFactory;

        private void AddTimingsPanel(MemType memoryType, Cpu.Family family, SMU.SmuType smuType, bool apobValid)
        {
            // Decided once, so panels created later match this one even if the setting changes meanwhile.
            bool useAodPanel = !apobValid || settings.ImpedanceTableSrc == AppSettings.ImpedanceTableSource.AOD;
            timingsPanelFactory = () => CreateTimingsPanel(memoryType, family, smuType, useAodPanel);

            // Add timings panel
            timingsPanel = timingsPanelFactory();

            if (timingsPanel != null)
            {
                timingsPanelSlot.Children.Add(timingsPanel);
            }
        }

        private Control CreateTimingsPanel(MemType memoryType, Cpu.Family family, SMU.SmuType smuType, bool useAodPanel)
        {
            switch (memoryType)
            {
                case MemType.DDR4:
                case MemType.LPDDR4:
                    return new DDR4TimingsPanel();

                case MemType.LPDDR5:
                    if (UseLpddr5Panel())
                        return CreateLpddr5Panel();
                    return CreateLegacyApuPanel();

                case MemType.DDR5:
                    {
                        if (useAodPanel)
                        {
                            if (smuType == SMU.SmuType.TYPE_APU2)
                                return CreateLegacyApuPanel();

                            return mockData != null
                                ? new LegacyDDR5TimingsPanel(mockData.AodData, family)
                                : new LegacyDDR5TimingsPanel();
                        }

                        if (smuType == SMU.SmuType.TYPE_APU2)
                            return new DDR5APUTimingsPanel();

                        if (family == Cpu.Family.FAMILY_1AH)
                            return new DDR5TimingsPanel1Ah();

                        return new DDR5TimingsPanel19h();
                    }

                default:
                    return null;
            }
        }

        // A panel for the All DIMMs window: created like the main one, with the DDR4 rows the code-behind fills
        // (VSOC, VDIMM, VTT, ODT, RTT, drive strengths, setups) filled the same way.
        private FrameworkElement CreateChannelTimingsPanel()
        {
            Control panel = timingsPanelFactory?.Invoke();

            if (panel is DDR4TimingsPanel ddr4Panel)
            {
                ApplyDdr4Vsoc(ddr4Panel, false);

                if (ddr4MemoryConfigApplied)
                {
                    try
                    {
                        ApplyDdr4MemoryConfig(ddr4Panel);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"All DIMMs: could not apply the BIOS memory controller config: {ex.Message}");
                    }
                }
            }

            return panel;
        }

        private Forms.NotifyIcon GetTrayIcon()
        {
            Forms.NotifyIcon notifyIcon = new Forms.NotifyIcon
            {
                Icon = Properties.Resources.ZenTimings2022
            };

            notifyIcon.MouseClick += NotifyIcon_MouseClick;

            // The right-click menu is a WPF ContextMenu (see ShowTrayContextMenu), so it follows the selected theme.
            return notifyIcon;
        }

        // Hidden helper window that owns the tray menu: the menu closes on a click elsewhere only when its owner
        // is the foreground window.
        private Window trayMenuOwner;

        private void ShowTrayContextMenu()
        {
            if (trayMenuOwner == null)
            {
                trayMenuOwner = new Window
                {
                    Style = null,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    ResizeMode = ResizeMode.NoResize,
                    Width = 1,
                    Height = 1,
                    Left = -10000,
                    Top = -10000,
                    Opacity = 0
                };
            }

            if (!trayMenuOwner.IsVisible)
                trayMenuOwner.Show();

            SetForegroundWindow(new WindowInteropHelper(trayMenuOwner).Handle);

            // Built on every open: texts are current and the implicit styles come from the active theme.
            var menu = new ContextMenu { StaysOpen = false };

            // Same border as the themed windows.
            menu.SetResourceReference(Control.BorderBrushProperty, "WindowBorderColor");
            menu.SetResourceReference(Control.BorderThicknessProperty, "WindowBorderThickness");
            menu.Items.Add(CreateTrayMenuItem($"{AssemblyProduct} v{AssemblyVersion}", OnAppContextMenuItemClick));
            menu.Items.Add(CreateTrayMenuItem(UiText.Get("Sensors"), OnSensorsContextMenuItemClick));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateTrayMenuItem(UiText.Get("ReportProblem"), (s, e) => ProblemReport.ShowSendDialog(this)));
            menu.Items.Add(CreateTrayMenuItem(UiText.Get("Exit"), (s, e) => ExitApplication()));

            // Cursor position is in device pixels, the popup placement is in device independent units.
            var cursor = Forms.Cursor.Position;
            Point position = new Point(cursor.X, cursor.Y);
            PresentationSource source = PresentationSource.FromVisual(trayMenuOwner);
            if (source?.CompositionTarget != null)
                position = source.CompositionTarget.TransformFromDevice.Transform(position);

            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint;
            menu.PlacementRectangle = new Rect(position, new Size(0, 0));
            menu.PlacementTarget = trayMenuOwner;
            menu.Closed += (s, e) => trayMenuOwner?.Hide();
            menu.IsOpen = true;
        }

        private static MenuItem CreateTrayMenuItem(string header, RoutedEventHandler click)
        {
            var item = new MenuItem { Header = header };
            item.Click += click;
            return item;
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private void OnAppContextMenuItemClick(object sender, EventArgs e)
        {
            WindowState = WindowState.Normal;
        }

        private void OnSensorsContextMenuItemClick(object sender, EventArgs e)
        {
            OpenSensorsWindow();
            UpdateTrayIconVisibility();
        }

        // The Sensors window hid itself to the tray: the icon has to be there to bring it back.
        private void SensorsWindow_HiddenToTray(object sender, EventArgs e) => UpdateTrayIconVisibility();

        private bool SensorsHiddenToTray => sensorsWindw != null && sensorsWindw.IsLoaded && sensorsWindw.IsHiddenToTray;

        private void UpdateTrayIconVisibility()
        {
            if (_notifyIcon == null)
                return;

            _notifyIcon.Visible = (WindowState == WindowState.Minimized && settings.MinimizeToTray) || SensorsHiddenToTray;
        }

        private void NotifyIcon_MouseClick(object sender, Forms.MouseEventArgs e)
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                // The first click of a double-click already brings the main window back and hides the icon, so a
                // Sensors window hidden to the tray is restored together with it.
                WindowState = WindowState.Normal;
                Activate();

                if (SensorsHiddenToTray)
                    sensorsWindw.RestoreFromTray();

                UpdateTrayIconVisibility();
            }

            else if (e.Button == Forms.MouseButtons.Right)
                ShowTrayContextMenu();
        }

        // Read by the refresh task on a background thread.
        private volatile bool cleanedUp;

        // Set while the refresh task is reading the hardware (not while it updates the UI).
        private int refreshReadingHardware;
        // Longer than the refresh's own longest wait (the SMBus mutex, 5 s), so a refresh that got
        // the bus always finishes before the core is disposed.
        private const int CleanupRefreshWaitMs = 6000;

        // Raised on the SystemEvents thread. The power table in DRAM is not kept up to date by the SMU across sleep, so
        // after a resume it can show values from before it; the core marks it stale until it has changed.
        private void SystemEvents_PowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode != Microsoft.Win32.PowerModes.Resume || cleanedUp)
                return;

            try
            {
                cpu?.powerTable?.InvalidateAfterResume();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Resume: could not invalidate the power table: {ex.Message}");
            }
        }

        private void Cleanup()
        {
            // Restart cleans up before shutting down, and the shutdown closes the window, which exits again.
            if (cleanedUp)
                return;

            cleanedUp = true;
            // Publish cleanedUp before reading the refresh flag (the task sets its flag, then reads
            // cleanedUp), so one of the two always sees the other.
            Thread.MemoryBarrier();

            // Nothing may tick into the core once it is disposed. (A static event, so it would keep the window alive.)
            Microsoft.Win32.SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
            snapshotPipe?.Dispose();
            StopAutoRefresh();

            // Nothing in the window may be used while the waits below keep the dispatcher running
            TryCleanup(() => IsEnabled = false);

            // A refresh that already started keeps reading the hardware on a background thread, and so does a live
            // snapshot that was building when Cleanup began. Let them finish before the core goes away; they don't need
            // the UI thread for that part, and the window keeps painting meanwhile instead of freezing.
            // Still reading after the limit: disposing the core or removing the driver under it could fault. The
            // process is exiting anyway, and Windows releases what it holds.
            WaitWhileBusy(
                () => Volatile.Read(ref refreshReadingHardware) != 0 || Volatile.Read(ref snapshotsRunning) != 0,
                CleanupRefreshWaitMs);

            bool refreshStillRunning = Volatile.Read(ref refreshReadingHardware) != 0 || Volatile.Read(ref snapshotsRunning) != 0;

            // Each step on its own, so one failure doesn't skip the rest (or the shutdown after it).
            foreach (IPlugin plugin in plugins)
                TryCleanup(() => plugin?.Close());

            TryCleanup(() => sensorsWindw?.Close());
            TryCleanup(() => advancedTimingsWnd?.Close());
            TryCleanup(() => optionsWnd?.Close());
            TryCleanup(() => exportWnd?.Close());
            TryCleanup(() => _notifyIcon?.Dispose());
            TryCleanup(() => trayMenuOwner?.Close());

            if (refreshStillRunning)
                return;

            // The startup SPD read may still be on the bus; let it finish before the core goes away
            TryCleanup(() =>
            {
                if (cpu?.memoryConfig != null)
                {
                    cpu.memoryConfig.SpdInfoLoaded -= MemoryConfig_SpdInfoLoaded;
                    MemoryConfig config = cpu.memoryConfig;
                    WaitWhileBusy(() => !config.IsSpdInfoLoaded, CleanupRefreshWaitMs);
                }
            });

            TryCleanup(() =>
            {
                if (cpu?.bclk != null)
                    cpu.bclk.MemoryBclkChanged -= Bclk_MemoryBclkChanged;
            });

            TryCleanup(() => cpu?.Dispose());

            if (settings.AutoUninstallDriver)
            {
                TryCleanup(() => App.CleanupDriverIfLastInstance((NotificationLevel)settings.AutoUninstallDriverNotificationLevel));
            }
        }

        // Waits until stillBusy() turns false or the limit passes. On the UI thread the dispatcher keeps running while
        // it waits (a sleep here froze the window for up to the whole limit); the poll is the same 20 ms step as before.
        private void WaitWhileBusy(Func<bool> stillBusy, int limitMs)
        {
            var budget = Stopwatch.StartNew();

            if (stillBusy() && Dispatcher.CheckAccess() && !Dispatcher.HasShutdownStarted)
            {
                var frame = new DispatcherFrame();
                var poll = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(RefreshWaitStepMs)
                };
                poll.Tick += (s, e) =>
                {
                    if (!stillBusy() || budget.ElapsedMilliseconds >= limitMs)
                        frame.Continue = false;
                };

                poll.Start();
                try
                {
                    Dispatcher.PushFrame(frame);
                }
                finally
                {
                    poll.Stop();
                }
            }

            // Off the UI thread, or the dispatcher stopped before the work finished (the window was closed while
            // waiting): the rest of the limit is slept off, so the core never goes away under a running read
            while (stillBusy() && budget.ElapsedMilliseconds < limitMs)
                Thread.Sleep(RefreshWaitStepMs);
        }

        private static void TryCleanup(Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                CrashLog.Write("Cleanup", ex);
            }
        }

        private void ExitApplication(bool save = true)
        {
            if (isMockWindow)
            {
                Close();
                return;
            }

            try
            {
                if (save) settings.Save();
                Cleanup();
            }
            finally
            {
                Application.Current?.Shutdown();
            }
        }

        private BiosACPIFunction GetFunctionByIdString(string name)
        {
            return biosFunctions.Find(x => x.IDString == name);
        }

        private void ReadMemoryModulesInfo(List<MemoryModule> modules)
        {
            if (modules?.Count > 0)
            {
                foreach (MemoryModule module in modules)
                {
                    string logo = VendorUtils.GetMemoryModuleLogo(module);
                    if (logo != null)
                    {
                        comboBoxPartNumber.Items.Add(CreateModuleItemWithLogo(module, logo, settings.AdvancedMode));
                    }
                    else
                    {
                        comboBoxPartNumber.Items.Add(new ComboBoxItem
                        {
                            Content = settings.AdvancedMode
                                ? $"{module.Slot}: {GetModuleDescription(module, true)}"
                                : module.ToString(),
                            Tag = module.PartNumber
                        });
                    }
                }

                if (comboBoxPartNumber.Items.Count > 0)
                {
                    comboBoxPartNumber.SelectedIndex = 0;
                    comboBoxPartNumber.SelectionChanged += ComboBoxPartNumber_SelectionChanged;
                }

                if (modules.Count > 1 && HasChannelTimings)
                {
                    buttonAllDimms.Visibility = Visibility.Visible;
                    comboBoxPartNumber.IsEnabled = true;
                }
            }
        }

        /// <summary>"A1: [logo] G.Skill F5-6000J3038F16G (16GB, DR)", the vendor name in advanced mode only.</summary>
        private static StackPanel CreateModuleItemWithLogo(MemoryModule module, string logoResourceKey, bool withVendor)
        {
            var image = new Image
            {
                Height = 18,
                Margin = new Thickness(5, 0, 5, 0)
            };
            image.SetResourceReference(Image.SourceProperty, logoResourceKey);

            var stackPanel = new StackPanel { Orientation = Orientation.Horizontal };
            stackPanel.Children.Add(new TextBlock
            {
                Text = $"{module.Slot}: ",
                VerticalAlignment = VerticalAlignment.Center
            });
            stackPanel.Children.Add(image);
            stackPanel.Children.Add(new TextBlock
            {
                Text = GetModuleDescription(module, withVendor),
                VerticalAlignment = VerticalAlignment.Center
            });
            return stackPanel;
        }

        // The part of MemoryModule.ToString() after the slot, built from the fields so that a ':' in the part number
        // cannot split it. The vendor is left out when it is unknown or the part number already starts with it.
        private static string GetModuleDescription(MemoryModule module, bool withVendor)
        {
            string partNumber = module.PartNumber?.Trim() ?? string.Empty;
            string details = $"({module.Capacity}, {module.Rank})";
            string description = partNumber.Length > 0 ? $"{partNumber} {details}" : details;

            if (!withVendor)
                return description;

            string vendor = VendorUtils.GetModuleVendorPrefix(module);
            return vendor == null ? description : $"{vendor} {description}";
        }

        private void RefreshSensors()
        {
            plugins[1].Update();
            /*
            foreach (var sensor in plugins[1].Sensors)
            {
                Debug.WriteLine($"----Name: {sensor.Name}, Value: {sensor.Value}");
            }
            */
        }

        private void ReadSVI()
        {
            if ((cpu.memoryConfig.Type == MemType.DDR4 || cpu.memoryConfig.Type == MemType.LPDDR4) && timingsPanel is DDR4TimingsPanel ddr4Panel)
            {
                ApplyDdr4Vsoc(ddr4Panel, true);
            }
        }

        /// <summary>
        /// Fills a DDR4 panel's VSOC row. The live window reads VSOC from SVI2 telemetry through its plugin,
        /// reading it anew when <paramref name="update"/> is set and taking the last reading otherwise; a debug
        /// report stands in the power table's VDDCR_SOC, which the SMU reports from the same rail.
        /// </summary>
        private void ApplyDdr4Vsoc(DDR4TimingsPanel panel, bool update)
        {
            if (mockData != null)
            {
                float reportVsoc = mockData.PowerTable?.VDDCR_SOC ?? 0;
                if (reportVsoc > 0)
                    panel.rowVSOC_SVI2.Value = $"{reportVsoc:F4}V";
                return;
            }

            if (plugins.Count == 0)
                return;

            IPlugin svi2 = plugins[0];
            bool hasValue = update
                ? svi2.Update()
                : svi2.Sensors?.Count > 0 && svi2.Sensors[0].Value > 0;

            if (hasValue)
                panel.rowVSOC_SVI2.Value = $"{svi2.Sensors[0].Value:F4}V";
        }

        private bool ddr4BmcVddioValid;
        private bool ddr4MemoryConfigApplied;
        private Sensor[] ddr4DramSensors;
        private bool ddr4DramSensorsDetected;

        private bool TryReadDdr4SuperIoDramVoltage(out float voltage)
        {
            voltage = 0;

            if (!ddr4DramSensorsDetected)
            {
                // A debug report's window reads the SuperIO sensors replayed from the report.
                IEnumerable<SensorGroup> groups = mockData != null ? mockData.SensorGroups : cpu?.systemInfo?.SensorGroups;
                ddr4DramSensors = groups?
                    .Where(g => g.HardwareType == HardwareType.SuperIO)
                    .SelectMany(g => g.Sensors)
                    .Where(s => Ddr4DramSensorNames.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                ddr4DramSensorsDetected = ddr4DramSensors != null;
            }

            var sensor = ddr4DramSensors?.FirstOrDefault(s => s.Value > 0 && s.Value < 3);

            if (sensor == null)
                return false;

            voltage = sensor.Value ?? 0;
            return true;
        }

        // TODO: Handle in DLL or replace with read from memory
        /// <summary>
        /// The DDR4 ODT, RTT, drive strength and setup settings of the first populated channel from the APOB
        /// (MEM general configuration), null when the APOB does not have them.
        /// </summary>
        private ZenStates.Core.Hardware.Apob.ApobDdr4ChannelConfig GetApobDdr4ChannelConfig()
        {
            var apob = isMockWindow ? mockData?.Apob : cpu?.info.apob;
            return apob?.MemGeneralConfig?.Channels.FirstOrDefault(c => c.IsPopulated);
        }

        /// <summary>
        /// Fills the DDR4 panel's rails, ODT, RTT, drive strength and setup fields. ODT, RTT, drive strength and
        /// setup come from the APOB when it has them, else from <see cref="BMC"/>; VDIMM and VTT from
        /// <see cref="BMC"/> (VDIMM with the ASUS WMI / SuperIO fallbacks). The live window loads BMC.Table over
        /// WMI first; a debug report's window loads it from the report's "BIOS: Memory Controller Config" dump.
        /// </summary>
        private void ApplyDdr4MemoryConfig(DDR4TimingsPanel panel)
        {
            if (panel == null)
                return;

            // BMC.Config is all zero when the table was not loaded
            BiosMemController.Resistances bmcConfig = BMC?.Config ?? default(BiosMemController.Resistances);

            float vdimm = Convert.ToSingle(Convert.ToDecimal(bmcConfig.MemVddio) / 1000);
            ddr4BmcVddioValid = vdimm > 0 && vdimm < 3;

            float memVddio = vdimm;
            bool hasMemVddio = ddr4BmcVddioValid;

            // ASUS WMI reads the machine this runs on, so it is live only; the SuperIO fallback reads
            // the report's replayed sensors in a debug report's window.
            AsusWmiHardware asusWmi = AsusWmi;
            if (!hasMemVddio && asusWmi != null)
            {
                memVddio = asusWmi.FindSensor("DRAM Voltage")?.Value ?? 0;
                hasMemVddio = memVddio > 0 && memVddio < 3;
            }

            if (!hasMemVddio)
                hasMemVddio = TryReadDdr4SuperIoDramVoltage(out memVddio);

            if (hasMemVddio)
            {
                panel.rowMemVddio.Value = $"{memVddio:F4}V";
                panel.rowMemVddio.IsEnabled = true;
            }
            else
            {
                panel.rowMemVddio.IsEnabled = false;
            }

            // Enabled explicitly, like VDIMM above: the label's default binding is WMIPresent, which a
            // debug report's window never has.
            float vtt = Convert.ToSingle(Convert.ToDecimal(bmcConfig.MemVtt) / 1000);
            if (vtt > 0)
            {
                panel.rowMemVtt.Value = $"{vtt:F4}V";
                panel.rowMemVtt.IsEnabled = true;
            }
            else
            {
                panel.rowMemVtt.IsEnabled = false;
            }

            var apobConfig = GetApobDdr4ChannelConfig();
            if (apobConfig != null)
            {
                SetDdr4ConfigRow(panel.rowProcODT, apobConfig.ProcOdt.ToString());

                SetDdr4ConfigRow(panel.rowClkDrvStren, apobConfig.ClkDrvStren.ToString());
                SetDdr4ConfigRow(panel.rowAddrCmdDrvStren, apobConfig.AddrCmdDrvStren.ToString());
                SetDdr4ConfigRow(panel.rowCsOdtDrvStren, apobConfig.CsOdtCmdDrvStren.ToString());
                SetDdr4ConfigRow(panel.rowCkeDrvStren, apobConfig.CkeDrvStren.ToString());

                SetDdr4ConfigRow(panel.rowRttNom, apobConfig.RttNom.ToString());
                SetDdr4ConfigRow(panel.rowRttWr, apobConfig.RttWr.ToString());
                SetDdr4ConfigRow(panel.rowRttPark, apobConfig.RttPark.ToString());

                SetDdr4ConfigRow(panel.rowAddrCmdSetup, apobConfig.AddrCmdSetup.ToString());
                SetDdr4ConfigRow(panel.rowCsOdtSetup, apobConfig.CsOdtSetup.ToString());
                SetDdr4ConfigRow(panel.rowCkeSetup, apobConfig.CkeSetup.ToString());
                return;
            }

            // Fallback: the APCB config over WMI
            // When ProcODT is 0, then all other resistance values are 0
            // Happens when one DIMM installed in A1 or A2 slot
            if (BMC?.Table == null || ZenStates.Core.Utils.AllZero(BMC.Table) || BMC.Config.ProcODT < 1)
                // throw new Exception("Failed to read AMD ACPI. Odt, Setup and Drive strength parameters will be empty.");
                return;

            panel.rowProcODT.IsEnabled = true;
            panel.rowClkDrvStren.IsEnabled = true;
            panel.rowAddrCmdDrvStren.IsEnabled = true;
            panel.rowCsOdtDrvStren.IsEnabled = true;
            panel.rowCkeDrvStren.IsEnabled = true;
            panel.rowRttNom.IsEnabled = true;
            panel.rowRttWr.IsEnabled = true;
            panel.rowRttPark.IsEnabled = true;
            panel.rowAddrCmdSetup.IsEnabled = true;
            panel.rowCsOdtSetup.IsEnabled = true;
            panel.rowCkeSetup.IsEnabled = true;

            panel.rowProcODT.Value = BMC.GetProcODTString(BMC.Config.ProcODT);

            panel.rowClkDrvStren.Value = BMC.GetDrvStrenString(BMC.Config.ClkDrvStren);
            panel.rowAddrCmdDrvStren.Value = BMC.GetDrvStrenString(BMC.Config.AddrCmdDrvStren);
            panel.rowCsOdtDrvStren.Value = BMC.GetDrvStrenString(BMC.Config.CsOdtCmdDrvStren);
            panel.rowCkeDrvStren.Value = BMC.GetDrvStrenString(BMC.Config.CkeDrvStren);

            panel.rowRttNom.Value = BMC.GetRttString(BMC.Config.RttNom);
            panel.rowRttWr.Value = BMC.GetRttWrString(BMC.Config.RttWr);
            panel.rowRttPark.Value = BMC.GetRttString(BMC.Config.RttPark);

            panel.rowAddrCmdSetup.Value = BMC.GetSetupString(BMC.Config.AddrCmdSetup);
            panel.rowCsOdtSetup.Value = BMC.GetSetupString(BMC.Config.CsOdtSetup);
            panel.rowCkeSetup.Value = BMC.GetSetupString(BMC.Config.CkeSetup);
        }

        private static void SetDdr4ConfigRow(TimingRow row, string value)
        {
            row.Value = value;
            row.IsEnabled = true;
        }

        private void ReadDDR4MemoryConfig()
        {
            string scope = @"root\wmi";
            string className = "AMD_ACPI";

            try
            {
                WMI.Connect($@"{scope}");

                string instanceName = WMI.GetInstanceName(scope, className);

                using (ManagementObject classInstance = new ManagementObject(scope, $"{className}.InstanceName='{instanceName}'", null))
                {
                    /* // Get possible values (index) of a memory option in BIOS
                    var dvaluesPack = WMI.InvokeMethodAndGetValue(classInstance, "Getdvalues", "pack", "ID", 0x20035);
                    if (dvaluesPack != null)
                    {
                        uint[] DValuesBuffer = (uint[])dvaluesPack.GetPropertyValue("DValuesBuffer");
                        for (var i = 0; i < DValuesBuffer.Length; i++)
                        {
                            Debug.WriteLine("{0}", DValuesBuffer[i]);
                        }
                    }*/

                    // Get function names with their IDs
                    var wmiFunctionsDict = AOD.GetWmiFunctions();
                    if (wmiFunctionsDict != null)
                    {
                        foreach (var kvp in wmiFunctionsDict)
                        {
                            biosFunctions.Add(new BiosACPIFunction(kvp.Key, kvp.Value));
                        }
                    }

                    // Get APCB config from BIOS. Holds memory parameters.
                    // A table shorter than the Resistances layout would be read past its end, so it is skipped
                    // and the ODT, RTT, drive strength and setup rows stay empty, as in a debug report.
                    int minTableLength = Marshal.SizeOf(typeof(BiosMemController.Resistances));
                    BiosACPIFunction cmd = GetFunctionByIdString("Get APCB Config");
                    if (cmd == null)
                    {
                        // throw new Exception("Could not get memory controller config");
                        // Use AOD table as an alternative path for now
                        byte[] aodTable = cpu.info.aod?.Table?.RawAodTable;
                        if (aodTable != null && aodTable.Length >= minTableLength)
                            BMC.Table = aodTable;
                    }
                    else
                    {
                        byte[] apcbConfig = WMI.RunCommand(classInstance, cmd.ID);
                        // BiosACPIFunction cmd = new BiosACPIFunction("Get APCB Config", 0x00010001);
                        cmd = GetFunctionByIdString("Get memory voltages");
                        if (cmd != null && apcbConfig != null && apcbConfig.Length > 30)
                        {
                            byte[] voltages = WMI.RunCommand(classInstance, cmd.ID);

                            // MEM_VDDIO is ushort, offset 27
                            // MEM_VTT is ushort, offset 29
                            for (int i = 27; voltages != null && i <= 30 && i < voltages.Length; i++)
                            {
                                byte value = voltages[i];
                                if (value > 0)
                                    apcbConfig[i] = value;
                            }
                        }

                        if (apcbConfig != null && apcbConfig.Length >= minTableLength)
                            BMC.Table = apcbConfig;
                    }
                }

                ApplyDdr4MemoryConfig(timingsPanel as DDR4TimingsPanel);
                ddr4MemoryConfigApplied = true;
            }
            catch (Exception ex)
            {
                compatMode = true;

                MessageBox.Show(
                    CoreText.For(ex),
                    UiText.Get("Warning"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Debug.WriteLine(ex.Message);
            }

            if (!ddr4MemoryConfigApplied && GetApobDdr4ChannelConfig() != null)
            {
                try
                {
                    ApplyDdr4MemoryConfig(timingsPanel as DDR4TimingsPanel);
                    ddr4MemoryConfigApplied = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Could not apply the APOB memory config: {ex.Message}");
                }
            }

            BMC?.Dispose();
        }

        // The live machine's modules, or those of the debug report a mock window shows.
        private List<MemoryModule> MemoryModules => mockData?.Modules ?? cpu.memoryConfig.Modules;

        // Decoded SPD per DIMM - read from SMBus live, parsed out of the report in a mock window.
        // Both carry the PMIC block, so anything reading rails from here works either way.
        private IDictionary<byte, Ddr5SpdInfo> ModuleSpdInfo =>
            mockData != null ? mockData.SpdInfo : cpu?.memoryConfig?.SpdInfo;

        // PMIC of the module at the given index in MemoryModules; SPD entries line up with modules by index.
        private Ddr5Pmic ModulePmicData(int moduleIndex)
        {
            if (mockData != null)
                return mockData.GetPmicData(moduleIndex);

            return ModuleSpdInfo?.Values
                .Where(d => d.IsValid)
                .ElementAtOrDefault(moduleIndex)?.Pmic;
        }

        // Always true live; a debug report has every channel only when it carries the register dump.
        private bool HasChannelTimings =>
            mockData == null || MemoryModules.All(module => mockData.Timings.Any(channel => channel.Key == module.DctOffset));

        private BaseDramTimings ChannelTimings(uint offset)
        {
            return mockData == null ? ReadTimings(offset) : mockData.Timings.FirstOrDefault(channel => channel.Key == offset).Value;
        }

        private BaseDramTimings ReadTimings(uint offset = 0)
        {
            cpu.memoryConfig.ReadTimings(offset);
            var timings = cpu.memoryConfig.Timings;

            if (timings.Count == 0)
                return null;

            var index = timings.FindIndex(m => m.Key.Equals(offset));
            return timings[index < 0 ? 0 : index].Value;
        }

        private bool WaitForInpoutDriverLoad()
        {
            Stopwatch timer = new Stopwatch();
            timer.Start();

            if (cpu.io == null)
                return false;

            bool temp;
            // Refresh until driver is opened. This runs on the UI thread, so keep the splash painted
            // while waiting instead of spinning; a tight loop left it frozen (black) for 5 s.
            while (!(temp = cpu.io.IsInpOutDriverOpen()) && timer.Elapsed.TotalMilliseconds < 5000)
                SplashWindow.Wait(20);

            timer.Stop();

            return temp;
        }

        private bool WaitForPowerTable()
        {
            // A PM table setup delayed by a PCI bus lock timeout is retried on refresh; give it one chance here.
            if (cpu.powerTable != null && cpu.powerTable.DramBaseAddress == 0)
                cpu.RefreshPowerTable();

            if (cpu.powerTable == null || cpu.powerTable.DramBaseAddress == 0)
            {
                HandleError(UiText.Get("PowerTableInitFailed"));
                return false;
            }

            Stopwatch timer = new Stopwatch();
            int timeout = 100000;

            // TODO: Move to Core DLL
            var memoryConfig = cpu.memoryConfig.Timings.FirstOrDefault().Value;
            if (memoryConfig != null)
            {
                cpu.powerTable.ConfiguredClockSpeed = memoryConfig.Frequency;
                cpu.powerTable.MemRatio = memoryConfig.Ratio;
            }

            timer.Start();

            SMU.Status status;
            // Refresh each 200ms seconds until table is transferred to DRAM or timeout
            do
            {
                status = cpu.RefreshPowerTable();
                if (status != SMU.Status.OK)
                {
                    // Runs on the UI thread: wait with the splash kept responsive, and show how long it's been.
                    SplashWindow.Loading(UiText.Format("ReadingPowerTableElapsed", (int)timer.Elapsed.TotalSeconds));
                    SplashWindow.Wait(200);
                }
            } while (status != SMU.Status.OK && timer.Elapsed.TotalMilliseconds < timeout);

            timer.Stop();

            if (status != SMU.Status.OK)
            {
                HandleError(UiText.Get("PowerTableSkipped"));
                return false;
            }

            return true;
        }

        private bool hardwareRefreshAvailable;
        private bool guiRefreshRequested;

        private void SetGuiRefresh(bool enabled)
        {
            guiRefreshRequested = enabled;
            ApplyRefreshTimer();
        }

        private void ApplyRefreshTimer()
        {
            bool enabled = guiRefreshRequested;
            int interval = settings.AutoRefreshInterval;
            var request = pipeRequest;
            if (request != null)
            {
                interval = enabled ? Math.Min(interval, request.IntervalMs) : request.IntervalMs;
                enabled = true;
            }
            PowerCfgTimer.Interval = TimeSpan.FromMilliseconds(interval);
            PowerCfgTimer.IsEnabled = !cleanedUp && enabled;
        }

        private void StartAutoRefresh()
        {
            SetGuiRefresh(settings.AutoRefresh && settings.AdvancedMode && hardwareRefreshAvailable);
        }

        private void StopAutoRefresh()
        {
            SetGuiRefresh(false);
        }

        private int isRefreshing = 0;
        /// <summary>
        /// After a memory P-state switch: the APOB timing blocks of the new P-state become the active ones, and the
        /// values taken from them (ODT, drive strengths, Vrefs, CCD_L) follow the timings.
        /// </summary>
        private void UpdateApobForActivePstate()
        {
            var apob = cpu?.info.apob;
            if (apob == null || !apob.IsValid || mainViewModel?.Timings == null)
                return;

            apob.UpdateActiveTimings(mainViewModel.Timings);

            mainViewModel.ApobExtendedData = apob.ExtendedData;
            mainViewModel.ApobData = new ApobDataView(mainViewModel.ApobMainData, apob.ExtendedData, apob.ExtendedDataPerPstate);
            mainViewModel.CcdlData = apob.CcdlData;

            if (timingsPanel is LPDDR5TimingsPanel lpddr5Panel)
                lpddr5Panel.SetModeRegisters(apob.ActiveLpddr5ModeRegisters);
        }

        // How long a refresh waits for the PCI bus mutex before skipping the memory P-state check for one tick
        private const int PstateCheckLockTimeoutMs = 500;

        private void PowerCfgTimer_Tick(object sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref isRefreshing, 1) == 1) return;

            // UI state the background read needs, taken here on the UI thread: which module is selected and the
            // timings object shown for it
            int selectedIndex = comboBoxPartNumber?.SelectedIndex ?? 0;
            BaseDramTimings shownTimings = mainViewModel?.Timings;
            var request = pipeRequest;
            int intervalMs = (int)PowerCfgTimer.Interval.TotalMilliseconds;

            // Run refresh operation in a new task
            Task.Run(() =>
            {
                // isRefreshing stays set until the UI update queued below has run.
                bool uiUpdateQueued = false;
                try
                {
                    Thread.CurrentThread.IsBackground = true;

                    // Flag first, then check: Cleanup sets cleanedUp first, then waits on the flag, so
                    // either this sees cleanedUp or Cleanup sees the flag.
                    Interlocked.Exchange(ref refreshReadingHardware, 1);

                    if (cleanedUp)
                        return;

                    bool isDdr4 = cpu.memoryConfig.Type == MemType.DDR4 || cpu.memoryConfig.Type == MemType.LPDDR4;

                    var hasAsusDramVoltage = false;
                    float asusDramVoltage = 0;
                    AsusWmiHardware asusWmi = AsusWmi;
                    if (asusWmi != null)
                    {
                        Sensor sensor = asusWmi.FindSensor("DRAM Voltage");

                        // Every ASUS sensor is its own WMI method call, so all of them are read only while
                        // something shows them. Otherwise the main window needs just the DRAM voltage, on DDR4.
                        if (systemInfoWindowOpen || sensorsWindowOpen || (ExportSettings.Instance.LiveSnapshotEnabled && LiveSnapshot.IsDue))
                            asusWmi.Update();
                        else if (isDdr4 && sensor != null)
                            asusWmi.Update(sensor);

                        asusDramVoltage = sensor?.Value ?? 0;
                        hasAsusDramVoltage = isDdr4 && asusDramVoltage > 0 && asusDramVoltage < 3;
                    }

                    //ReadDDR4MemoryConfig();
                    cpu.RefreshPowerTable();
                    cpu.systemInfo?.UpdateSensors();
                    var hasSuperIoDramVoltage = TryReadDdr4SuperIoDramVoltage(out var superIoDramVoltage);

                    // SVI2 is read here, off the UI thread; the UI update below only shows the reading.
                    if (isDdr4 && mockData == null && plugins.Count > 0)
                        plugins[0].Update();

                    var voltagesUpdated = false;
                    if (cpu.memoryConfig != null && cpu.memoryConfig.HasDimmTelemetry)
                    {
                        // Half the interval: the throttle measures from the start of the previous read, and
                        // a tick that runs a little early would otherwise skip every other refresh.
                        voltagesUpdated = cpu.memoryConfig.RefreshTelemetry(intervalMs / 2);
                    }

                    // The memory P-state and the timings are read here too, off the UI thread: the timings read waits
                    // up to 5 s for the PCI bus mutex, which other tools hold. The UI update below only publishes them.
                    float newMclk = cpu.powerTable?.MCLK ?? 0;
                    BaseDramTimings refreshedTimings = null;
                    bool timingsRead = false;
                    bool timingsCurrent = false;
                    try
                    {
                        var modules = cpu.memoryConfig.Modules;

                        // SelectedIndex is -1 with nothing selected, which ?? does not catch, and a stale
                        // index can outlive a shorter module list
                        MemoryModule module = modules != null && selectedIndex >= 0 && selectedIndex < modules.Count
                            ? modules[selectedIndex]
                            : null;
                        uint dctOffset = module?.DctOffset ?? 0;

                        // APUs switch memory P-state with load, and P-states can share MCLK (Rembrandt: P0 to P2 at
                        // 800), so the P-state is checked too. Its register is read under the bus mutex like the
                        // timings; while another tool holds the bus the check waits for the next tick.
                        bool pstateChanged = false;
                        if (shownTimings is Ddr5Timings shownDdr5 && Mutexes.WaitPciBus(PstateCheckLockTimeoutMs))
                        {
                            try
                            {
                                pstateChanged = shownDdr5.MemPstateChanged(dctOffset);
                            }
                            finally
                            {
                                Mutexes.ReleasePciBus();
                            }
                        }

                        if (newMclk != lastMclk || pstateChanged)
                        {
                            refreshedTimings = ReadTimings(dctOffset);
                            timingsRead = true;
                        }

                        timingsCurrent = true;
                    }
                    catch (Exception ex)
                    {
                        // Bus busy past the timeout, or the read failed. The sensors are still shown below, and with
                        // lastMclk left as it was the timings are tried again on the next tick.
                        Debug.WriteLine($"Refresh: reading the timings failed: {ex.Message}");
                    }

                    PublishPipeRefresh(request, intervalMs);
                    Interlocked.Exchange(ref refreshReadingHardware, 0);

                    if (cleanedUp)
                        return;

                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        try
                        {
                            if (cleanedUp)
                                return;

                            // Published only while the module they were read for is still the selected one; a
                            // selection made in the meantime has loaded its own timings
                            if (timingsRead && (comboBoxPartNumber?.SelectedIndex ?? 0) == selectedIndex)
                            {
                                mainViewModel.Timings = refreshedTimings;
                                UpdateApobForActivePstate();
                            }

                            if (voltagesUpdated)
                                mainViewModel.PmicData = ModulePmicData(Math.Max(0, comboBoxPartNumber?.SelectedIndex ?? 0));

                            if (cpu.memoryConfig.Type == MemType.DDR4 || cpu.memoryConfig.Type == MemType.LPDDR4)
                            {
                                if (hasAsusDramVoltage)
                                {
                                    (timingsPanel as DDR4TimingsPanel).rowMemVddio.Value = $"{asusDramVoltage:F4}V";
                                    (timingsPanel as DDR4TimingsPanel).rowMemVddio.IsEnabled = true;
                                }
                                else if (hasSuperIoDramVoltage)
                                {
                                    (timingsPanel as DDR4TimingsPanel).rowMemVddio.Value = $"{superIoDramVoltage:F4}V";
                                }
                                else if (!ddr4BmcVddioValid)
                                {
                                    (timingsPanel as DDR4TimingsPanel).rowMemVddio.IsEnabled = false;
                                }
                            }

                            mainViewModel.RefreshSensors();

                            if (timingsCurrent)
                                lastMclk = newMclk;

                            if (timingsPanel is DDR4TimingsPanel ddr4Panel && isDdr4)
                                ApplyDdr4Vsoc(ddr4Panel, false);
                            // SetFrequencyString();
                            // RefreshSensors();
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine(ex.Message);
                        }
                        finally
                        {
                            Interlocked.Exchange(ref isRefreshing, 0);
                        }
                    }));
                    uiUpdateQueued = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref refreshReadingHardware, 0);
                    if (!uiUpdateQueued)
                        Interlocked.Exchange(ref isRefreshing, 0);
                }
            });
        }

        private ImageSource GetIcon(string iconSource, double width)
        {
            BitmapDecoder decoder = BitmapDecoder.Create(new Uri(iconSource),
                BitmapCreateOptions.DelayCreation,
                BitmapCacheOption.OnDemand);

            BitmapFrame result = decoder.Frames.SingleOrDefault(f => f.Width == width);
            if (result == default(BitmapFrame)) result = decoder.Frames.OrderBy(f => f.Width).First();

            return result;
        }

        /// <summary>
        /// The I/O driver error at startup, with "Don't show again", which turns it off
        /// (<see cref="AppSettings.ShowInpOutDriverError"/>, back on in Options).
        /// </summary>
        private void ShowInpOutDriverError()
        {
            var dontShowAgain = MessageBoxButtons.Custom(UiText.Get("DontShowAgain"));

            // The splash is topmost and could cover the message box during startup.
            SplashWindow.HideIfOpen();
            try
            {
                string reason;
                try
                {
                    // Finds out why the driver is not usable: service state, Win32 errors, Windows settings.
                    // Names the program that keeps the driver open (same scan the driver cleanup uses).
                    ZenStates.Core.Drivers.IODriverDiagnostics.FindDriverUser = () =>
                    {
                        string user;
                        return InpOutUsage.IsUsedByOtherProcess(0, out user) ? user : null;
                    };
                    reason = CoreText.For(ZenStates.Core.Drivers.IODriverDiagnostics.Diagnose());
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"I/O driver diagnostics failed: {ex.Message}");
                    reason = UiText.Get("InpOutDriverNotResponding");
                }

                MessageBoxButtonModel pressed = ProblemReport.ShowErrorWithButtons(
                    UiText.Format("InpOutDriverUnavailable", reason, CoreText.ForLostFeatures(
                        ZenStates.Core.Drivers.IODriverDiagnostics.LostFeatures, ZenStates.Core.Drivers.IODriverDiagnostics.FeatureLossText)),
                    UiText.Get("Error"),
                    null,
                    this,
                    new[] { dontShowAgain });

                if (ReferenceEquals(pressed, dontShowAgain))
                {
                    settings.ShowInpOutDriverError = false;
                    settings.Save();
                }
            }
            finally
            {
                SplashWindow.ShowIfOpen();
            }
        }

        /// <param name="exception">Attached to the report when one is sent, null for none.</param>
        /// <param name="offerReport">Offer to send a debug report; false for errors a report can't help with.</param>
        public void HandleError(string message, string title = null, Exception exception = null, bool offerReport = true)
        {
            title = title ?? UiText.Get("Error");
            // The splash is topmost and could cover the message box during startup.
            SplashWindow.HideIfOpen();
            try
            {
                if (offerReport)
                {
                    ProblemReport.ShowError(message, title, exception, this);
                }
                else
                {
                    MessageBox.Show(
                        message,
                        title,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error
                    );
                }
            }
            finally
            {
                SplashWindow.ShowIfOpen();
            }
        }

        private void Bclk_MemoryBclkChanged(object sender, EventArgs e)
        {
            // Raised on the measurement thread
            Dispatcher.BeginInvoke(new Action(() =>
            {
                BaseDramTimings timings = mainViewModel?.Timings;
                if (timings != null && mockData == null)
                    mainViewModel.MemoryFrequency = timings.Frequency;
            }));
        }

        private AllDimmsWindow allDimmsWnd;

        private void ButtonAllDimms_Click(object sender, RoutedEventArgs e)
        {
            if (allDimmsWnd != null)
            {
                if (allDimmsWnd.WindowState == WindowState.Minimized)
                    allDimmsWnd.WindowState = WindowState.Normal;
                allDimmsWnd.Activate();
                return;
            }

            if (timingsPanel == null)
                return;

            try
            {
                allDimmsWnd = new AllDimmsWindow(
                    () => AllDimmsCapture.Run(MemoryModules, ModuleSpdInfo, ChannelTimings),
                    CreateChannelTimingsPanel,
                    mainViewModel,
                    this);

                // Opened from a debug report, it carries the report's title so it is not mistaken for the live machine.
                if (mockData != null)
                    allDimmsWnd.Title = UiText.Format("AllDimmsTitle", Title);

                allDimmsWnd.Closed += (s, args) => allDimmsWnd = null;
                allDimmsWnd.Show();
            }
            catch (Exception ex)
            {
                HandleError(ex.Message);
            }
        }

        private void Restart(bool save = true)
        {
            if (save)
                settings.Save();

            var location = Application.ResourceAssembly.Location;
            var startInfo = new ProcessStartInfo(location)
            {
                UseShellExecute = true,
                Verb = "runas"
            };

            Cleanup();

            // The new instance must not find this one's single-instance mutex, or it takes itself for a second
            // copy and exits.
            ReleaseInstanceMutex();

            try
            {
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                HandleError(UiText.Format("RestartFailed", nameof(ZenTimings), ex.Message), offerReport: false);
            }

            Application.Current.Shutdown();
        }

        private static void ReleaseInstanceMutex()
        {
            Mutex mutex = App.instanceMutex;
            if (mutex == null)
                return;

            App.instanceMutex = null;

            try
            {
                // Owned only when this instance created it; the app starts it on the UI thread, where this runs.
                if ((Application.Current as App)?.createdNew == true)
                    mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by this thread
            }
            finally
            {
                mutex.Dispose();
            }
        }

        private void ShowWindow()
        {
            Show();
            Activate();
            BringIntoView();
            WindowState = WindowState.Normal;
            MinimizeFootprint();
        }

        public void SetWindowTitle()
        {
            string AssemblyTitle = "ZT";

            if (settings.AdvancedMode)
                AssemblyTitle = ((AssemblyTitleAttribute)Attribute.GetCustomAttribute(
                    Assembly.GetExecutingAssembly(),
                    typeof(AssemblyTitleAttribute), false)).Title;

            string AssemblyVersion = ((AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(),
                typeof(AssemblyFileVersionAttribute), false)).Version;

            Dispatcher.Invoke(() =>
            {
                Title = $"{AssemblyTitle} v{AssemblyVersion.Substring(0, AssemblyVersion.LastIndexOf('.'))}";
#if DEBUG && !BETA
                if (settings.AdvancedMode)
                    Title += $@"{AssemblyVersion.Substring(AssemblyVersion.LastIndexOf('.'))} (debug)";
#endif

#if BETA
                Title += $@"{AssemblyVersion.Substring(AssemblyVersion.LastIndexOf('.'))} - beta";
#endif

                if (compatMode && settings.AdvancedMode)
                    Title += @" (compatibility)";
            });
        }

        private void Window_Initialized(object sender, EventArgs e)
        {
            //if (settings.SaveWindowPosition)
            //{
            //    WindowStartupLocation = WindowStartupLocation.Manual;

            //    // Get the current screen bounds
            //    System.Windows.Forms.Screen screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            //    System.Drawing.Rectangle screenBounds = screen.Bounds;

            //    // Check if the saved window position is outside the screen bounds
            //    if (settings.WindowLeft < screenBounds.Left || settings.WindowLeft + Width > screenBounds.Right ||
            //        settings.WindowTop < screenBounds.Top || settings.WindowTop + Height > screenBounds.Bottom)
            //    {
            //        // Reset the window position to a default value
            //        Left = (screenBounds.Width - Width) / 2 + screenBounds.Left;
            //        Top = (screenBounds.Height - Height) / 2 + screenBounds.Top;
            //    }
            //    else
            //    {
            //        // Set the window position to the saved values
            //        Left = settings.WindowLeft;
            //        Top = settings.WindowTop;
            //    }
            //}            
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == InteropMethods.WM_SHOWME)
                ShowWindow();

            return IntPtr.Zero;
        }

        private void DebugToolstripItem_Click(object sender, RoutedEventArgs e)
        {
            if (settings.AdvancedMode)
            {
                Window parent = Application.Current.MainWindow;
                if (parent != null)
                {
                    DebugDialog debugWnd = new DebugDialog(BMC)
                    {
                        Owner = parent,
                        Width = parent.Width,
                        Height = parent.Height,
                    };
                    debugWnd.Show();
                }
            }
            else
            {
                MessageBoxModel messageBox = new MessageBoxModel
                {
                    Text = UiText.Get("EnableAdvancedForDebug"),
                    Caption = UiText.Get("DebugReport"),
                    Buttons = MessageBoxButtons.YesNoCancel()
                };

                MessageBox.Show(messageBox);

                if (messageBox.Result == MessageBoxResult.Yes)
                {
                    settings.AdvancedMode = true;
                    Restart();
                }
            }
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            // A debug report's window has no tray icon and nothing to refresh.
            if (isMockWindow || _notifyIcon == null)
            {
                MinimizeFootprint();
                return;
            }

            // Do not refresh if app is minimized and sensors window is not open, to save CPU usage
            if (WindowState == WindowState.Minimized && (sensorsWindw == null || !sensorsWindw.IsLoaded))
            {
                StopAutoRefresh();
            }
            else if (WindowState == WindowState.Normal)
            {
                StartAutoRefresh();
            }

            if (WindowState == WindowState.Minimized)
            {
                if (settings.MinimizeToTray)
                {
                    ShowInTaskbar = false;
                }
            }
            else
            {
                ShowInTaskbar = true;
            }

            UpdateTrayIconVisibility();

            MinimizeFootprint();
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => MinimizeFootprint();

        private void Window_Activated(object sender, EventArgs e) => MinimizeFootprint();

        private void ExitToolStripMenuItem_Click(object sender, RoutedEventArgs e) => ExitApplication();

        private void ReportProblemMenuItem_Click(object sender, RoutedEventArgs e) => ProblemReport.ShowSendDialog(this);

        private SentReportsWindow sentReportsWindow;

        private void SentReportsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            // Not modal: a replayed report opens its own window next to it
            if (sentReportsWindow != null)
            {
                sentReportsWindow.Activate();
                return;
            }

            sentReportsWindow = new SentReportsWindow { Owner = this };
            sentReportsWindow.Closed += (s, args) => sentReportsWindow = null;
            sentReportsWindow.Show();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            this.Topmost = true;

            if (isMockWindow)
            {
                //SetWindowTitle();
                this.Topmost = false;
                MinimizeFootprint();
                return;
            }

            //ShowWindow();

            if (settings.StartMinimized)
            {
                WindowState = WindowState.Minimized;
            }

            SplashWindow.Stop();

            Application.Current.MainWindow = this;

            this.Topmost = false;

            if (settings.CheckForUpdates && SplashWindow.DeferUpdateCheck)
            {
                ((App)Application.Current).updater.CheckForUpdate(suppressNetworkErrorDialog: true);
            }

            IntPtr handle = new WindowInteropHelper(Application.Current.MainWindow).Handle;
            HwndSource source = HwndSource.FromHwnd(handle);

            source?.AddHook(WndProc);
            //#if BETA
            //            MessageBox.Show("This is a BETA version of the application. Some functions might be working incorrectly.\n\n" +
            //                    "Please report if something is not working as expected.", "Beta version", MessageBoxButton.OK);
            //#endif
            MinimizeFootprint();
            InitLiveSnapshot();
            SetSnapshotPipeEnabled(App.SnapshotPipeEnabled);
            UpdateLiveSnapshotIndicator();

            Microsoft.Win32.SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;

            if (settings.AdvancedMode && settings.AutoOpenTelemetry)
                OpenSensorsWindowAfterFirstRender();

            // Once the window is up and idle: offer a report when the last run ended with a crash
            Dispatcher.BeginInvoke(new Action(() => ProblemReport.OfferAfterCrash(this)), DispatcherPriority.ApplicationIdle);

            //new Thread(() =>
            //{
            //    mainViewModel.AgesaVersion = GetAgesaVersion();
            //}).Start();
        }

        private void OptionsToolStripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            Window parent = Application.Current.MainWindow;
            if ((optionsWnd == null || !optionsWnd.IsLoaded) && parent != null)
            {
                optionsWnd = new OptionsDialog(SetGuiRefresh, mainViewModel)
                {
                    Owner = parent,
                    //Width = parent.Width,
                    Height = parent.Height,
                };
                optionsWnd.Show();
            }
            else
            {
                optionsWnd.Activate();
            }
        }

        private void AboutToolStripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (aboutWnd == null || !aboutWnd.IsLoaded)
            {
                aboutWnd = new AboutDialog()
                {
                    Owner = this
                };
                aboutWnd.Show();
            }
            else
            {
                aboutWnd.Activate();
            }
        }

        private void ButtonScreenshot_Click(object sender, RoutedEventArgs e)
        {
            Screenshot screenshot = new Screenshot();
            // The window itself rather than the foreground one, with the area outside its rounded corners
            // (Windows 11) left transparent instead of showing what is behind it.
            System.Drawing.Bitmap bitmap = (settings.ScreenshotMode == AppSettings.ScreenshotType.Desktop)
                ? screenshot.CaptureDekstop()
                : screenshot.CaptureWindow(new WindowInteropHelper(this).Handle, WindowUtils.GetCornerRadiusPixels(this));

            using (SaveWindow saveWnd = new SaveWindow(bitmap))
            {
                saveWnd.Owner = Application.Current.MainWindow;
                saveWnd.ShowDialog();
                screenshot.Dispose();
            }
        }

        private const int SpdStartupWaitMs = 8000;

        // Subscribing and then checking IsSpdInfoLoaded can deliver the same load twice (the event fires between the two)
        private int spdInfoHandled;

        // Raised by the core on its SPD thread; the UI work runs on the dispatcher once the window is up.
        private void MemoryConfig_SpdInfoLoaded(object sender, EventArgs e)
        {
            if (cleanedUp)
                return;

            if (Interlocked.Exchange(ref spdInfoHandled, 1) != 0)
                return;

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplySpdInfo));
        }

        // Rebuilds the module list (the manufacturer and its logo come from the SPD) and shows the PMIC data of the
        // selected module. Live only; a report window has its SPD from the start.
        private void ApplySpdInfo()
        {
            if (cleanedUp || mockData != null || cpu?.memoryConfig == null)
                return;

            try
            {
                int selected = comboBoxPartNumber.SelectedIndex;

                comboBoxPartNumber.SelectionChanged -= ComboBoxPartNumber_SelectionChanged;
                comboBoxPartNumber.Items.Clear();
                ReadMemoryModulesInfo(cpu.memoryConfig.Modules);

                // ReadMemoryModulesInfo selects the first module; going back to another one reloads its timings too
                if (selected > 0 && selected < comboBoxPartNumber.Items.Count)
                    comboBoxPartNumber.SelectedIndex = selected;

                if (mainViewModel != null)
                    mainViewModel.PmicData = ModulePmicData(Math.Max(0, comboBoxPartNumber.SelectedIndex));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Applying the SPD info failed: {ex.Message}");
            }
        }

        private void ComboBoxPartNumber_SelectionChanged(object sender, RoutedEventArgs e)
        {
            if (sender is ComboBox combo && combo.Items.Count > 0)
            {
                var dctOffset = MemoryModules[combo.SelectedIndex].DctOffset;
                mainViewModel.Timings = ChannelTimings(dctOffset);
                //mainViewModel.SelectedDctOffset = dctOffset;

                // The rails are per DIMM, so they follow the selection - live and from a report alike.
                mainViewModel.PmicData = ModulePmicData(combo.SelectedIndex);
            }
        }

        private void SystemInfoToolstripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            double sysInfoWindowWidth = Width;
            double sysInfoWindowHeight = Height;
            double sysInfoWindowTop = 0;
            double sysInfoWindowLeft = 0;
            WindowStartupLocation location = WindowStartupLocation.CenterScreen;

            if (settings.SaveWindowPosition
                && settings?.SysInfoWindowHeight != 0
                && settings?.SysInfoWindowWidth != 0
                && settings?.SysInfoWindowLeft != -1
                && settings?.SysInfoWindowTop != -1
                && IsPositionOnScreen(settings.SysInfoWindowLeft, settings.SysInfoWindowTop, settings.SysInfoWindowWidth, settings.SysInfoWindowHeight))
            {
                location = WindowStartupLocation.Manual;
                sysInfoWindowLeft = settings.SysInfoWindowLeft;
                sysInfoWindowTop = settings.SysInfoWindowTop;
                sysInfoWindowHeight = settings.SysInfoWindowHeight;
                sysInfoWindowWidth = settings.SysInfoWindowWidth;
            }

            siWnd = new SystemInfoWindow(cpu.memoryConfig, BMC?.Config, AsusWmi)
            {
                Width = sysInfoWindowWidth,
                Height = sysInfoWindowHeight,
                WindowStartupLocation = location,
                Top = sysInfoWindowTop,
                Left = sysInfoWindowLeft
            };

            // The refresh reads all ASUS WMI sensors while this window shows them
            SystemInfoWindow shownWnd = siWnd;
            shownWnd.Closed += (s, args) =>
            {
                if (ReferenceEquals(siWnd, shownWnd))
                    systemInfoWindowOpen = false;
            };
            systemInfoWindowOpen = true;
            siWnd.Show();
        }

        private void AdvancedTimingsToolstripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (advancedTimingsWnd == null || !advancedTimingsWnd.IsLoaded)
            {
                advancedTimingsWnd = new AdvancedTimingsWindow
                {
                    Owner = this
                };
                advancedTimingsWnd.Show();
            }
            else
            {
                advancedTimingsWnd.Activate();
            }
        }

        private void ApobInfoToolstripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (apobInfoWnd != null && apobInfoWnd.IsLoaded)
            {
                apobInfoWnd.Activate();
                return;
            }

            try
            {
                // A window opened from a debug report shows the APOB of the report
                var apob = isMockWindow ? mockData?.Apob : cpu?.info.apob;
                apobInfoWnd = new ApobInfoWindow(apob)
                {
                    Owner = this
                };
                apobInfoWnd.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenApobFailed", CoreText.For(ex)), UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApcbInfoToolstripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (apcbInfoWnd != null && apcbInfoWnd.IsLoaded)
            {
                apcbInfoWnd.Activate();
                return;
            }

            try
            {
                // The APCB is read from the SPI flash of the running system; a debug report has none
                var apob = isMockWindow ? mockData?.Apob : cpu?.info.apob;
                apcbInfoWnd = new ApcbInfoWindow(apob)
                {
                    Owner = this
                };
                apcbInfoWnd.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenApcbFailed", CoreText.For(ex)), UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DumpApobTable_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (cpu?.info.apob == null || cpu.info.apob.RawTable == null)
                {
                    MessageBoxModel messageBox = new MessageBoxModel
                    {
                        Text = UiText.Get("ApobUnavailable"),
                        Caption = UiText.Get("ApobDump"),
                        Buttons = new[] { MessageBoxButtons.Ok() }
                    };
                    MessageBox.Show(messageBox);
                    return;
                }

                Forms.SaveFileDialog saveFileDialog = new Forms.SaveFileDialog
                {
                    Filter = UiText.Get("ApobFileFilter"),
                    DefaultExt = "bin",
                    FileName = $"APOB_{cpu.info.codeName}_{cpu.systemInfo.CpuId:X8}_{DateTime.Now:yyyyMMdd_HHmmss}.bin"
                };

                if (saveFileDialog.ShowDialog() == Forms.DialogResult.OK)
                {
                    try
                    {
                        File.WriteAllBytes(saveFileDialog.FileName, cpu.info.apob.RawTable);
                        MessageBoxModel successBox = new MessageBoxModel
                        {
                            Text = UiText.Format("ApobDumpSaved", saveFileDialog.FileName),
                            Caption = UiText.Get("ApobDump"),
                            Buttons = new[] { MessageBoxButtons.Ok() }
                        };
                        MessageBox.Show(successBox);
                    }
                    catch (Exception ex)
                    {
                        MessageBoxModel errorBox = new MessageBoxModel
                        {
                            Text = UiText.Format("FileWriteFailed", ex.Message),
                            Caption = UiText.Get("ApobDumpError"),
                            Buttons = new[] { MessageBoxButtons.Ok() }
                        };
                        MessageBox.Show(errorBox);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBoxModel errorBox = new MessageBoxModel
                {
                    Text = UiText.Format("ApobDumpFailed", ex.Message),
                    Caption = UiText.Get("ApobDumpError"),
                    Buttons = new[] { MessageBoxButtons.Ok() }
                };
                MessageBox.Show(errorBox);
            }
        }

        private bool hasRendered;

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            hasRendered = true;
        }

        // Opens the sensors window at startup once this window is on screen, so the two don't draw
        // over each other while both are still loading. This window keeps the focus.
        private void OpenSensorsWindowAfterFirstRender()
        {
            if (WindowState == WindowState.Minimized)
            {
                // A minimized window isn't rendered until it is restored.
                OpenSensorsWindow(true);
                return;
            }

            Action open = () => Dispatcher.BeginInvoke(
                new Action(() => OpenSensorsWindow(settings.StartMinimized, false)),
                DispatcherPriority.ApplicationIdle);

            // Already rendered when a dialog shown from Loaded (the changelog) ran its own message loop.
            if (hasRendered)
            {
                open();
                return;
            }

            EventHandler onRendered = null;
            onRendered = (s, e) =>
            {
                ContentRendered -= onRendered;
                open();
            };
            ContentRendered += onRendered;
        }

        private void OpenSensorsWindow(bool startMinimized = false, bool activate = true)
        {
            try
            {
                double telemetryWindowWidth = 390;
                double telemetryWindowHeight = 625;
                double telemetryWindowTop = 0;
                double telemetryWindowLeft = 0;
                WindowStartupLocation location = WindowStartupLocation.CenterScreen;

                if (settings.SaveWindowPosition
                    && settings.SensorsWindowHeight > 0
                    && settings.SensorsWindowWidth > 0)
                {
                    // The saved size is kept even when the saved position can't be used any more.
                    telemetryWindowHeight = Math.Min(settings.SensorsWindowHeight, SystemParameters.VirtualScreenHeight);
                    telemetryWindowWidth = Math.Min(settings.SensorsWindowWidth, SystemParameters.VirtualScreenWidth);

                    // Only part of the window has to be on a screen: a window snapped to a screen edge sits a few pixels
                    // outside it (invisible resize borders), which a fully-inside check rejected.
                    if (settings.SensorsWindowLeft != -1
                        && settings.SensorsWindowTop != -1
                        && IsWindowUsablyOnScreen(settings.SensorsWindowLeft, settings.SensorsWindowTop, telemetryWindowWidth, telemetryWindowHeight))
                    {
                        location = WindowStartupLocation.Manual;
                        telemetryWindowLeft = settings.SensorsWindowLeft;
                        telemetryWindowTop = settings.SensorsWindowTop;
                    }
                }

                if (sensorsWindw == null || !sensorsWindw.IsLoaded)
                {
                    sensorsWindw = new Windows.SensorsWindow()
                    {
                        Width = telemetryWindowWidth,
                        Height = telemetryWindowHeight,
                        WindowStartupLocation = location,
                        Top = telemetryWindowTop,
                        Left = telemetryWindowLeft,
                        ShowActivated = activate,
                        HideToTrayEnabled = _notifyIcon != null
                    };
                    sensorsWindw.HiddenToTray += SensorsWindow_HiddenToTray;

                    // The refresh reads all ASUS WMI sensors only while a window shows them
                    Windows.SensorsWindow shownSensorsWnd = sensorsWindw;
                    shownSensorsWnd.Closed += (s, args) =>
                    {
                        if (ReferenceEquals(sensorsWindw, shownSensorsWnd))
                            sensorsWindowOpen = false;
                    };
                    sensorsWindowOpen = true;
                    sensorsWindw.Show();

                    if (startMinimized)
                        sensorsWindw.WindowState = WindowState.Minimized;
                }
                else if (sensorsWindw.IsHiddenToTray)
                {
                    sensorsWindw.RestoreFromTray();
                }
                else
                {
                    sensorsWindw.Activate();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenSensorsFailed", CoreText.For(ex)), UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ButtonSensors_Click(object sender, RoutedEventArgs e)
        {
            if (sensorsWindw != null && sensorsWindw.IsLoaded && !sensorsWindw.IsHiddenToTray)
            {
                sensorsWindw.Close();
            }
            else
            {
                OpenSensorsWindow();
                UpdateTrayIconVisibility();
            }
        }

        private void TelemetryMonitorToolstripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            OpenSensorsWindow();
        }

        private void UclkRatioMenuItem_Click(object sender, RoutedEventArgs e)
        {
            settings.Save();
            mainViewModel.RefreshUclkLabel();
        }

        private void SpdInfoToolstripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var spdWindow = new SpdInfoWindow
                {
                    Owner = this
                };
                spdWindow.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenSpdFailed", CoreText.For(ex)), UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (isMockWindow)
            {
                return;
            }

            siWnd?.Close();

            if (settings.SaveWindowPosition)
            {
                // A minimized window reports -32000 for Left/Top, use where it will be restored
                Rect bounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, Width, Height)
                    : RestoreBounds;
                settings.WindowLeft = bounds.Left;
                settings.WindowTop = bounds.Top;
                settings.Save();
            }

            ExitApplication();
        }

        private void MenuItem_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl("https://www.paypal.com/donate/?hosted_button_id=NLSRLE9MVDPCW");
        }

        private void MenuItem_Click_1(object sender, RoutedEventArgs e)
        {
            OpenUrl("https://revolut.me/ivanrusanov");
        }

        private void MenuItem_Click_2(object sender, RoutedEventArgs e)
        {
            OpenUrl("https://discord.gg/8cfR3UZ");
        }

        private void MenuItem_Click_3(object sender, RoutedEventArgs e)
        {
            OpenUrl("https://github.com/irusanov/ZenTimings");
        }
        private void MenuItem_Click_4(object sender, RoutedEventArgs e)
        {
            OpenUrl("https://docs.google.com/spreadsheets/d/12zg6yT_H7H-W1voyw1ZoIrj0GSE7WI4Ug-uLlv-Asa8/edit?gid=937453961#gid=937453961");
        }

        private void MenuItem_Click_6(object sender, RoutedEventArgs e)
        {
            OpenUrl("https://drive.google.com/drive/folders/1HAJO9_jxvQrIkLb4Ws9ZfKHcHFQ_yOqp?usp=sharing");
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return;

            try
            {
                using (Process.Start(url)) { }
            }
            catch (Exception ex)
            {
                // e.g. no default browser associated
                MessageBox.Show(UiText.Format("OpenLinkFailed", url, ex.Message), UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportToolStripMenuItem_Click(object sender, RoutedEventArgs e)
        {
            //Config Config = new Config(cpu.memoryConfig, BMC.Config/*, cpu.powerTable*/);
            //Debug.WriteLine(Config.GetXML());
        }

        private void MotherboardLinkButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(VendorUtils.GetMotherboardLink(cpu.systemInfo));
        }

        private string GetAgesaVersion()
        {
            if (cpu?.systemInfo == null)
                return "";

            if (!string.IsNullOrEmpty(cpu?.systemInfo.AgesaVersion))
            {
                return cpu.systemInfo.AgesaVersion;
            }

            // TODO: Move to core DLL
            string version = AgesaHelper.FindAgesaVersionInMemory();

            if (!string.IsNullOrEmpty(version))
            {
                cpu.systemInfo.AgesaVersion = version;
            }

            return version;
        }

        // Checks whether the given window rectangle is fully within the combined bounds of all
        // monitors (the virtual screen). Used to detect saved positions that are no longer valid,
        // e.g. after a monitor was disconnected or the display layout changed.
        private static bool IsPositionOnScreen(double left, double top, double width, double height)
        {
            double virtualLeft = SystemParameters.VirtualScreenLeft;
            double virtualTop = SystemParameters.VirtualScreenTop;
            double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            return left >= virtualLeft && top >= virtualTop &&
                   left + width <= virtualRight && top + height <= virtualBottom;
        }

        // True when enough of the window is on a screen to grab and move it: its title bar area overlaps the
        // combined screens, and the top edge is not above them. Small overshoots (snapped windows) are fine.
        private static bool IsWindowUsablyOnScreen(double left, double top, double width, double height)
        {
            const double Tolerance = 16;
            double virtualLeft = SystemParameters.VirtualScreenLeft;
            double virtualTop = SystemParameters.VirtualScreenTop;
            double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            if (top < virtualTop - Tolerance || top > virtualBottom - MinVisibleWindowHeight)
                return false;

            double visibleWidth = Math.Min(left + width, virtualRight) - Math.Max(left, virtualLeft);
            return visibleWidth >= Math.Min(MinVisibleWindowWidth, width);
        }

        // The smallest part of the window, from its top-left corner, that must be on a screen for a
        // saved position to be used: enough of the title bar to grab it.
        private const double MinVisibleWindowWidth = 200;
        private const double MinVisibleWindowHeight = 40;

        // Called before the window is first shown. Its size isn't known yet (SizeToContent), so only
        // its top-left corner has to be on a screen.
        private void RestoreWindowPosition()
        {
            if (settings.SaveWindowPosition)
            {
                if (settings?.WindowLeft == -1 || settings?.WindowTop == -1)
                {
                    return;
                }

                if (IsPositionOnScreen(settings.WindowLeft, settings.WindowTop, MinVisibleWindowWidth, MinVisibleWindowHeight))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = settings.WindowLeft;
                    Top = settings.WindowTop;
                }
            }
        }

        private const int RefreshWaitStepMs = 20;
        private const int RefreshWaitLimitMs = 5000;

        private DateTime? lastRefreshUtc;

        // Called once the live window is loaded, a debug report window has no live data to export
        private void InitLiveSnapshot()
        {
            // All values were read during startup, right before the window was shown
            lastRefreshUtc = DateTime.UtcNow;

            UpdateLiveSnapshotIndicator();

            // The application's own auto refresh timer drives the live snapshot, with its interval and its start/stop rules
            PowerCfgTimer.Tick += ExportTimer_Tick;
            Application.Current.Exit += (s, e) =>
            {
                if (!ExportSettings.Instance.LiveSnapshotEnabled)
                    return;

                if (ExportSettings.Instance.LiveSnapshotDeleteOnExit)
                    LiveSnapshot.Stop();
                else
                    LiveSnapshot.Detach();
            };

            if (ExportSettings.Instance.LiveSnapshotEnabled)
                UpdateLiveSnapshot();
        }

        // Runs right after the regular tick handler, which has just started the refresh task
        private void ExportTimer_Tick(object sender, EventArgs e)
        {
            lastRefreshUtc = DateTime.UtcNow;
            if (!ExportSettings.Instance.LiveSnapshotEnabled || !LiveSnapshot.IsDue)
                return;

            // The one that is still writing is enough, the next tick asks again
            if (Volatile.Read(ref snapshotsRunning) != 0)
                return;

            // Waits for that refresh to finish so that the snapshot holds the new values
            RunSnapshotTask(() =>
            {
                lastRefreshUtc = DateTime.UtcNow;
                LiveSnapshot.Update(GetSnapshotSource(true));
            });
        }

        // Number of snapshot tasks that have not finished; Cleanup waits for them like for a refresh.
        private int snapshotsRunning;

        // A snapshot reads what the refresh writes (BMC, ASUS sensors, the plugins), so it runs in the refresh's own slot:
        // it waits until no refresh is running, takes the slot, and the next tick skips while it holds it. It does not
        // start once Cleanup has begun, and Cleanup waits for one that has.
        private void RunSnapshotTask(Action work)
        {
            if (cleanedUp)
                return;

            Interlocked.Increment(ref snapshotsRunning);
            Task.Run(() =>
            {
                bool hasSlot = false;
                try
                {
                    for (int waited = 0; waited < RefreshWaitLimitMs && !cleanedUp; waited += RefreshWaitStepMs)
                    {
                        if (Interlocked.CompareExchange(ref isRefreshing, 1, 0) == 0)
                        {
                            hasSlot = true;
                            break;
                        }

                        Thread.Sleep(RefreshWaitStepMs);
                    }

                    // A refresh that outlasts the wait skips this snapshot; the next one is not far off
                    if (hasSlot && !cleanedUp)
                        work();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Live snapshot failed: {ex.Message}");
                }
                finally
                {
                    if (hasSlot)
                        Interlocked.Exchange(ref isRefreshing, 0);
                    Interlocked.Decrement(ref snapshotsRunning);
                }
            });
        }

        // The menu item is checked and the button next to the screenshot button is shown while the live snapshot is on
        private void UpdateLiveSnapshotIndicator()
        {
            ExportSettings exportSettings = ExportSettings.Instance;
            bool enabled = exportSettings.LiveSnapshotEnabled || snapshotPipe != null;

            menuItemLiveSnapshot.IsChecked = enabled;
            buttonLiveSnapshot.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled)
            {
                buttonLiveSnapshot.BeginAnimation(UIElement.OpacityProperty, null);
                return;
            }

            buttonLiveSnapshot.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(0.45, 1.0, TimeSpan.FromSeconds(2.0))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });

            if (!exportSettings.LiveSnapshotEnabled)
            {
                buttonLiveSnapshot.ToolTip = UiText.Get("LocalSnapshotPipe");
                return;
            }
            string path = LiveSnapshot.GetFilePath(exportSettings.LiveSnapshotDirectory, exportSettings.LiveSnapshotFileName, exportSettings.LiveSnapshotFormat);
            double seconds = Math.Max(LiveSnapshot.MinIntervalMs, exportSettings.LiveSnapshotIntervalMs) / 1000.0;
            buttonLiveSnapshot.ToolTip = UiText.Format("LiveSnapshotActiveHint", path, seconds) +
                (snapshotPipe == null ? "" : Environment.NewLine + UiText.Get("LocalSnapshotPipe"));
        }

        private SnapshotSource GetSnapshotSource(bool? autoRefreshActive = null)
        {
            return new SnapshotSource
            {
                BiosMemConfig = BMC?.Config,
                AsusWmi = AsusWmi,
                Plugins = plugins,
                LastRefreshUtc = lastRefreshUtc,
                AutoRefreshActive = autoRefreshActive ?? PowerCfgTimer.IsEnabled,
            };
        }

        private void UpdateLiveSnapshot()
        {
            SnapshotSource source = GetSnapshotSource();
            RunSnapshotTask(() =>
            {
                // Not Invoke: Cleanup on the UI thread may be waiting for this task
                if (!LiveSnapshot.WriteNow(source))
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!cleanedUp)
                            HandleError(UiText.Format("LiveSnapshotWriteFailed", LiveSnapshot.LastError), UiText.Get("LiveSnapshot"), offerReport: false);
                    }));
            });
        }

        private void ExportSnapshotMenuItem_Click(object sender, RoutedEventArgs e)
        {
            object tagValue = (sender as MenuItem)?.Tag;
            SnapshotFormat format;
            if (tagValue is SnapshotFormat typed)
            {
                format = typed;
            }
            else if (tagValue is string text && text.Equals("Html", StringComparison.OrdinalIgnoreCase))
            {
                format = SnapshotFormat.Html;
            }
            else
            {
                format = SnapshotFormat.Json;
            }
            if (exportWnd != null && exportWnd.IsLoaded)
            {
                exportWnd.SelectFormat(format);
                exportWnd.Activate();
                return;
            }

            exportWnd = new ExportDialog(
                (options, selectedFormat) =>
                {
                    // The refresh reads only the ASUS sensor it needs, so read them all for the export.
                    AsusWmi?.Update();
                    return SnapshotWriter.Write(SnapshotBuilder.Build(GetSnapshotSource(), options), selectedFormat);
                },
                format,
                false,
                SnapshotBuilder.GetUnavailableSections(GetSnapshotSource()))
            {
                Owner = this
            };
            exportWnd.Closed += (s, args) => exportWnd = null;
            exportWnd.Show();
        }

        private void LiveSnapshotMenuItem_Click(object sender, RoutedEventArgs e)
        {
            bool wasEnabled = ExportSettings.Instance.LiveSnapshotEnabled;
            var options = ExportSettings.Instance;
            string oldPath = LiveSnapshot.GetFilePath(options.LiveSnapshotDirectory, options.LiveSnapshotFileName, options.LiveSnapshotFormat);
            ExportDialog liveSnapshotWnd = new ExportDialog(null, ExportSettings.Instance.LiveSnapshotFormat, true,
                SnapshotBuilder.GetUnavailableSections(GetSnapshotSource()))
            {
                Owner = this
            };

            if (liveSnapshotWnd.ShowDialog() != true)
                return;

            SetSnapshotPipeEnabled(App.SnapshotPipeEnabled, interactive: true);
            UpdateLiveSnapshotIndicator();
            if (!wasEnabled && !ExportSettings.Instance.LiveSnapshotEnabled)
                return;

            // Turned off: the file is the user's to keep. A kept file is simply overwritten if the same
            // folder and name are used again later.
            string written = LiveSnapshot.LastWrittenPath;
            if (wasEnabled && !ExportSettings.Instance.LiveSnapshotEnabled && written != null && System.IO.File.Exists(written))
            {
                MessageBoxResult answer = MessageBox.Show(
                    UiText.Format("DeleteLiveSnapshot", written),
                    UiText.Get("LiveSnapshot"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (answer != MessageBoxResult.Yes)
                {
                    LiveSnapshot.Detach();
                    return;
                }
            }

            string newPath = LiveSnapshot.GetFilePath(options.LiveSnapshotDirectory, options.LiveSnapshotFileName, options.LiveSnapshotFormat);
            if (!options.LiveSnapshotEnabled || !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                LiveSnapshot.Remove();
            if (ExportSettings.Instance.LiveSnapshotEnabled)
                UpdateLiveSnapshot();
        }

        private void MenuItem_Click_5(object sender, RoutedEventArgs e)
        {
            try
            {
                var changelogPath = Changelog.FilePath;

                if (File.Exists(changelogPath))
                {
                    Process.Start(changelogPath);
                }
                else
                {
                    MessageBox.Show(UiText.Format("ChangelogNotFound", changelogPath), UiText.Get("FileNotFound"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenChangelogFailed", ex.Message), UiText.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenDebugLogAsMockWindow_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Forms.OpenFileDialog openFileDialog = new Forms.OpenFileDialog
                {
                    Filter = UiText.Get("ReportFileFilter"),
                    Title = UiText.Get("OpenDebugReport")
                };

                if (openFileDialog.ShowDialog() != Forms.DialogResult.OK)
                    return;

                OpenDebugReportFile(openFileDialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenDebugReportFailed", ex.Message), UiText.Get("DebugReportWindow"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>Shows a debug report file in a window of its own, as if it were the live system.</summary>
        internal void OpenDebugReportFile(string fileName)
        {
            try
            {
                string debugReportText = File.ReadAllText(fileName);
                MockSystemData mockData = MockSystemData.CreateFromDebugReport(debugReportText);

                if (mockData.Warnings.Count > 0)
                {
                    Debug.WriteLine($"MockSystemData warnings for {fileName}:");
                    foreach (string warning in mockData.Warnings)
                        Debug.WriteLine(" - " + warning);
                }

                BaseDramTimings mockTimings = mockData.Timings.Count > 0 ? mockData.Timings[0].Value : null;

                var viewModel = new MainViewModel(
                    mockTimings,
                    mockData.MemoryType,
                    compatMode: false,
                    settings,
                    new List<IPlugin>(),
                    null,
                    mockData.AgesaVersion,
                    mockData.PmicData,
                    mockData
                );

                MainWindow mockWindow = new MainWindow(viewModel, mockData)
                {
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                mockWindow.ReadMemoryModulesInfo(mockData.Modules);
                mockWindow.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiText.Format("OpenDebugReportFailed", ex.Message), UiText.Get("DebugReportWindow"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        //protected override void OnSourceInitialized(EventArgs e)
        //{
        //    base.OnSourceInitialized(e);
        //    ApplyNativeBorderBrush(NativeBorderBrush);
        //}

        //private static void OnNativeBorderBrushChanged(
        //    DependencyObject d,
        //    DependencyPropertyChangedEventArgs e)
        //{
        //    var window = (MainWindow)d;
        //    window.ApplyNativeBorderBrush(e.NewValue as Brush);
        //}

        //private void ApplyNativeBorderBrush(Brush brush)
        //{
        //    if (brush is SolidColorBrush scb)
        //    {
        //        uint colorRef = WindowUtils.ToColorRef(
        //            scb.Color.R,
        //            scb.Color.G,
        //            scb.Color.B);

        //        WindowUtils.SetBorderColor(this, colorRef);
        //    }
        //}
    }
}
