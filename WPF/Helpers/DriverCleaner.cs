
using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using ZenTimings.Localization;

namespace ZenTimings.Helpers
{
    internal class DriverCleaner
    {
        private const string ServiceName = "inpoutx64";

        private const string RegistryKeyPath = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;

        private static readonly string DriverFilePath = Path.Combine(Environment.SystemDirectory, "drivers", ServiceName + ".sys");

        /*
            * Maximum time we wait for the driver to stop.
            *
            * This process is independent from ZenTimings, so the
            * application itself does not have to wait for this.
            */
        private const int StopTimeoutMs = 5000;

        /*
            * Maximum time spent retrying deletion of the driver file.
            */
        private const int DeleteRetryTimeoutMs = 5000;

        private const int DeleteRetryIntervalMs = 250;

        private const uint SC_MANAGER_CONNECT = 0x0001;

        private const uint SERVICE_QUERY_CONFIG = 0x0001;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_STOP = 0x0020;
        private const uint DELETE = 0x00010000;

        private const uint SERVICE_CONTROL_STOP = 0x00000001;

        private const uint SERVICE_STOPPED = 0x00000001;
        private const uint SERVICE_START_PENDING = 0x00000002;
        private const uint SERVICE_STOP_PENDING = 0x00000003;
        private const uint SERVICE_RUNNING = 0x00000004;
        private const uint SERVICE_CONTINUE_PENDING = 0x00000005;
        private const uint SERVICE_PAUSE_PENDING = 0x00000006;
        private const uint SERVICE_PAUSED = 0x00000007;

        private const uint SC_STATUS_PROCESS_INFO = 0;

        private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
        private const int ERROR_SERVICE_CANNOT_ACCEPT_CTRL = 1061;
        private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
        private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;
        private const int ERROR_SERVICE_REQUEST_TIMEOUT = 1053;

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
            public uint dwProcessId;
            public uint dwServiceFlags;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern IntPtr OpenSCManager(string lpMachineName, string lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr hService, uint InfoLevel, out SERVICE_STATUS_PROCESS lpBuffer, uint cbBufSize, out uint pcbBytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceConfig(IntPtr hService, IntPtr lpServiceConfig, uint cbBufSize, out uint pcbBytesNeeded);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DeleteService(IntPtr hService);

        internal enum NotificationLevel
        {
            [Description("None")]
            None = -1,

            [Description("Errors only")]
            Error,

            [Description("All")]
            All,
        }

        internal static void Cleanup(NotificationLevel notificationLevel, int parentProcessId = 0)
        {
            /*
                * Another program (e.g. VainViewer) may be using the driver. Leave it
                * installed: the next ZenTimings exit will clean up once it is gone.
                */
            if (SkipBecauseInUse(notificationLevel, parentProcessId))
                return;

            bool waitedForPending = false;

            IntPtr scm = IntPtr.Zero;
            IntPtr service = IntPtr.Zero;

            try
            {
                /*
                    * Open Service Control Manager.
                    */
                scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);

                if (scm == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (notificationLevel > NotificationLevel.None)
                        DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupScmOpenFailed", error), true);

                    return;
                }

                /*
                    * Open the driver service.
                    */
                service = OpenService(scm, ServiceName, SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS | SERVICE_STOP | DELETE);

                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();

                    /*
                        * Service no longer exists.
                        * Still try to remove the driver file.
                        */
                    if (error == ERROR_SERVICE_DOES_NOT_EXIST)
                    {
                        /*
                            * Neither the service nor the driver file exist:
                            * nothing was installed, so there is nothing to report.
                            */
                        if (!DriverFileExists())
                            return;

                        if (TryDeleteDriverFile())
                        {
                            if (notificationLevel > NotificationLevel.Error)
                                DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupRemoved"));
                        }
                        else
                        {
                            if (notificationLevel > NotificationLevel.None)
                                DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupFileKept"), true);
                        }

                        return;
                    }

                    if (notificationLevel > NotificationLevel.None)
                        DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupServiceOpenFailed", error), true);

                    return;
                }

                SERVICE_STATUS_PROCESS status;

                /*
                    * Get initial status.
                    */
                if (!QueryStatus(service, out status))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (notificationLevel > NotificationLevel.None)
                        DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupServiceQueryFailed", error), true);

                    return;
                }

                /*
                    * A service with start type 4 (disabled) was most likely switched off on purpose:
                    * by a Windows / Microsoft mitigation for the driver or by an administrator.
                    * Removing it would undo that, and the next ZenTimings start installs the driver
                    * again. Ask before doing that; leave it alone when the answer is no.
                    */
                if (IsDisabled(service) && !ConfirmRemovingDisabledService())
                    return;

                /*
                    * If another process/service operation is already
                    * stopping the driver, do not interfere with it.
                    */
                if (status.dwCurrentState == SERVICE_STOP_PENDING)
                {
                    if (notificationLevel > NotificationLevel.None)
                    {
                        string holder = FindHolder();

                        if (holder != null)
                            DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupStopHeldBy", holder), true);
                        else
                            DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupBusy"), true);
                    }

                    return;
                }

                /*
                    * Already stopped.
                    */
                if (status.dwCurrentState == SERVICE_STOPPED)
                {
                    DeleteServiceNoThrow(service);

                    CloseServiceHandle(service);
                    service = IntPtr.Zero;

                    CloseServiceHandle(scm);
                    scm = IntPtr.Zero;

                    TryDeleteRegistryKey();

                    if (!TryDeleteDriverFile())
                    {
                        if (notificationLevel > NotificationLevel.None)
                            DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupServiceRemovedFileKept"), true);

                        return;
                    }

                    if (notificationLevel > NotificationLevel.Error)
                        DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupRemoved"));

                    return;
                }

                /*
                    * If the service is currently starting, continuing or
                    * pausing, wait until it reaches a stable state.
                    */
                if (status.dwCurrentState == SERVICE_START_PENDING || status.dwCurrentState == SERVICE_CONTINUE_PENDING || status.dwCurrentState == SERVICE_PAUSE_PENDING)
                {
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(StopTimeoutMs);

                    WaitUntilStable(service, deadline);
                    waitedForPending = true;

                    if (!QueryStatus(service, out status))
                    {
                        int error = Marshal.GetLastWin32Error();

                        if (notificationLevel > NotificationLevel.None)
                            DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupServiceQueryFailed", error), true);

                        return;
                    }

                    /*
                        * It may have become STOP_PENDING while we waited.
                        */
                    if (status.dwCurrentState == SERVICE_STOP_PENDING)
                    {
                        if (notificationLevel > NotificationLevel.None)
                            DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupBusy"), true);

                        return;
                    }

                    if (status.dwCurrentState == SERVICE_STOPPED)
                    {
                        DeleteServiceNoThrow(service);

                        CloseServiceHandle(service);
                        service = IntPtr.Zero;

                        CloseServiceHandle(scm);
                        scm = IntPtr.Zero;

                        TryDeleteRegistryKey();

                        if (TryDeleteDriverFile())
                        {
                            if (notificationLevel > NotificationLevel.Error)
                                DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupRemoved"));
                        }
                        else
                        {
                            if (notificationLevel > NotificationLevel.None)
                                DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupServiceRemovedFileKept"), true);
                        }

                        return;
                    }
                }

                /*
                    * Only request STOP if the service is actually running.
                    */
                if (status.dwCurrentState == SERVICE_RUNNING)
                {
                    /*
                        * A service that was still starting is most likely being started by
                        * another program, which may not have opened the device when we checked
                        * at the top. Check again before stopping it. Otherwise the check at the
                        * top was only moments ago and is not repeated, to keep the cleanup fast.
                        * A stop request is not harmless while the driver is in use, since
                        * Windows may refuse new opens of the device once an unload is pending.
                        */
                    if (waitedForPending && SkipBecauseInUse(notificationLevel, parentProcessId))
                        return;

                    SERVICE_STATUS controlStatus;

                    if (!ControlService(service, SERVICE_CONTROL_STOP, out controlStatus))
                    {
                        int error = Marshal.GetLastWin32Error();

                        /*
                            * ERROR_SERVICE_NOT_ACTIVE means it stopped
                            * between our status query and ControlService.
                            */
                        if (error == ERROR_SERVICE_NOT_ACTIVE)
                        {
                            /*
                                * Re-query below.
                                */
                        }
                        else
                        {
                            if (notificationLevel > NotificationLevel.None)
                                DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupStopFailed", error), true);

                            return;
                        }
                    }
                }

                /*
                    * Wait for STOPPED.
                    */
                DateTime stopDeadline = DateTime.UtcNow.AddMilliseconds(StopTimeoutMs);

                if (!WaitUntilStopped(service, stopDeadline))
                {
                    if (notificationLevel > NotificationLevel.None)
                    {
                        /*
                            * The stop request is pending, but Windows can't finish it while a program still has the
                            * device open. The service stays in that state until the holder is closed or stopped (it is
                            * often a service of another program, which the check at the top could not see).
                            * Say which program it is.
                            */
                        string holder = FindHolder();

                        if (holder != null)
                            DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupStopHeldBy", holder), true);
                        else
                            DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupStopTimeout"), true);
                    }

                    return;
                }

                /*
                    * The service is definitely stopped now.
                    */
                if (!DeleteServiceNoThrow(service))
                {
                    if (notificationLevel > NotificationLevel.None)
                        DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupServiceDeleteFailed"), true);

                    return;
                }
            }
            finally
            {
                if (service != IntPtr.Zero)
                {
                    CloseServiceHandle(service);
                    service = IntPtr.Zero;
                }

                if (scm != IntPtr.Zero)
                {
                    CloseServiceHandle(scm);
                    scm = IntPtr.Zero;
                }
            }

            /*
                * DeleteService() has been called and all service handles
                * have been closed.
                */
            TryDeleteRegistryKey();

            if (!TryDeleteDriverFile())
            {
                if (notificationLevel > NotificationLevel.None)
                    DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupServiceRemovedFileKept"), true);

                return;
            }

            if (notificationLevel > NotificationLevel.Error)
                DriverCleanerNotification.Show("ZenTimings", UiText.Get("DriverCleanupRemoved"));
        }

        private const uint SERVICE_DISABLED = 4;

        // dwStartType is the second DWORD of QUERY_SERVICE_CONFIG. Unknown (query failed) counts as not disabled.
        private static bool IsDisabled(IntPtr service)
        {
            IntPtr buffer = Marshal.AllocHGlobal(8192);

            try
            {
                uint needed;

                if (!QueryServiceConfig(service, buffer, 8192, out needed))
                    return false;

                return (uint)Marshal.ReadInt32(buffer, 4) == SERVICE_DISABLED;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // Runs in the hidden cleanup process (see App.StartCleanupProcess), on its UI thread, after the main window
        // has gone. The prompt is the themed message box, shown as a window of its own with a taskbar button.
        private static bool ConfirmRemovingDisabledService()
        {
            try
            {
                System.Windows.Application app = System.Windows.Application.Current;

                if (app != null)
                {
                    // The only window here is the prompt: closing it must not end the process before the cleanup is done.
                    app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

                    try
                    {
                        // The cleanup process never opens the splash, which is what normally applies the theme.
                        ZenTimings.Settings.AppSettings.Instance.ApplyTheme();
                    }
                    catch
                    {
                        // Unthemed is better than no question.
                    }

                    ZenTimings.Theming.MessageBoxModel model = new ZenTimings.Theming.MessageBoxModel
                    {
                        Text = UiText.Get("DriverCleanupDisabledService"),
                        Caption = "ZenTimings",
                        Icon = ZenTimings.Theming.MessageBoxImage.Warning,
                        Buttons = ZenTimings.Theming.MessageBoxButtons.YesNo(UiText.Get("RemoveService"), UiText.Get("LeaveServiceAsIs")),
                        ShowInTaskbar = true,
                    };

                    // Enter and a closed window both mean: leave it.
                    model.SetDefaultButton(ZenTimings.Theming.MessageBoxResult.No);
                    ZenTimings.Theming.MessageBox.Show(model);

                    return model.Result == ZenTimings.Theming.MessageBoxResult.Yes;
                }
            }
            catch
            {
                // Fall through to the system message box.
            }

            return AskWithSystemMessageBox();
        }

        private static bool AskWithSystemMessageBox()
        {
            const uint MB_YESNO = 0x00000004;
            const uint MB_ICONQUESTION = 0x00000020;
            const uint MB_DEFBUTTON2 = 0x00000100;
            const uint MB_SETFOREGROUND = 0x00010000;
            const uint MB_TOPMOST = 0x00040000;
            const int IDYES = 6;

            try
            {
                return MessageBox(IntPtr.Zero,
                    UiText.Get("DriverCleanupDisabledServiceYesNo"),
                    "ZenTimings",
                    MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2 | MB_SETFOREGROUND | MB_TOPMOST) == IDYES;
            }
            catch
            {
                // Can't ask: leave a service somebody disabled alone.
                return false;
            }
        }

        // The program (and its service, when it is one) that has the driver open, or null when none is found.
        private static string FindHolder()
        {
            try
            {
                return InpOutUsage.FindUser();
            }
            catch
            {
                return null;
            }
        }

        private static bool SkipBecauseInUse(NotificationLevel notificationLevel, int parentProcessId)
        {
            string user;

            if (!InpOutUsage.IsUsedByOtherProcess(parentProcessId, out user))
                return false;

            if (notificationLevel > NotificationLevel.None)
                DriverCleanerNotification.Show("ZenTimings", UiText.Format("DriverCleanupInUse", user), true);

            return true;
        }

        private static bool QueryStatus(IntPtr service, out SERVICE_STATUS_PROCESS status)
        {
            uint bytesNeeded;

            return QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, out status, (uint)Marshal.SizeOf(typeof(SERVICE_STATUS_PROCESS)), out bytesNeeded);
        }

        private static void WaitUntilStable(IntPtr service, DateTime deadline)
        {
            SERVICE_STATUS_PROCESS status;

            while (DateTime.UtcNow < deadline)
            {
                if (!QueryStatus(service, out status))
                    return;

                if (status.dwCurrentState != SERVICE_START_PENDING && status.dwCurrentState != SERVICE_CONTINUE_PENDING && status.dwCurrentState != SERVICE_PAUSE_PENDING)
                    return;

                SleepFromWaitHint(status.dwWaitHint);
            }
        }

        private static bool WaitUntilStopped(IntPtr service, DateTime deadline)
        {
            SERVICE_STATUS_PROCESS status;

            while (DateTime.UtcNow < deadline)
            {
                if (!QueryStatus(service, out status))
                    return false;

                if (status.dwCurrentState == SERVICE_STOPPED)
                    return true;

                /*
                    * If it changes to something other than
                    * STOP_PENDING, stop waiting.
                    */
                if (status.dwCurrentState != SERVICE_STOP_PENDING)
                    return false;

                SleepFromWaitHint(status.dwWaitHint);
            }

            return false;
        }

        private static void SleepFromWaitHint(uint waitHint)
        {
            int sleep = (int)(waitHint / 10);

            if (sleep < 100)
                sleep = 100;

            if (sleep > 500)
                sleep = 500;

            System.Threading.Thread.Sleep(sleep);
        }

        private static bool DeleteServiceNoThrow(IntPtr service)
        {
            try
            {
                if (DeleteService(service))
                    return true;

                int error = Marshal.GetLastWin32Error();

                /*
                    * Already marked for deletion is effectively
                    * successful for our purposes.
                    */
                if (error == ERROR_SERVICE_MARKED_FOR_DELETE)
                    return true;
            }
            catch
            {
            }

            return false;
        }

        private static void TryDeleteRegistryKey()
        {
            try
            {
                using (RegistryKey services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", true))
                {
                    if (services == null)
                        return;

                    try
                    {
                        services.DeleteSubKeyTree(ServiceName, false);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private static bool DriverFileExists()
        {
            try
            {
                return File.Exists(DriverFilePath);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryDeleteDriverFile()
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(DeleteRetryTimeoutMs);

            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (!File.Exists(DriverFilePath))
                        return true;

                    File.Delete(DriverFilePath);

                    if (!File.Exists(DriverFilePath))
                        return true;
                }
                catch
                {
                }

                System.Threading.Thread.Sleep(DeleteRetryIntervalMs);
            }

            return !File.Exists(DriverFilePath);
        }
    }
}
