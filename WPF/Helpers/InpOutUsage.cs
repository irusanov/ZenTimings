using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ZenTimings.Localization;

namespace ZenTimings.Helpers
{
    /// <summary>
    /// Tells whether another program has the inpoutx64 device open, so the driver cleanup can
    /// leave the driver installed.
    /// </summary>
    /// <remarks>
    /// There is no handshake with other programs: the inpoutx64 library installs, starts and
    /// (depending on the version) removes the driver on its own. This scans the system handle
    /// table for any other process holding \Device\inpoutx64. That works for any program,
    /// whatever it is called or which copy of the library it uses, and a program that does not
    /// load the driver is not affected.
    ///
    /// Services are the usual blind spot: they run as SYSTEM, in session 0, and a handle in such a process can only be
    /// duplicated with SeDebugPrivilege, which an administrator has but which is switched off until it is enabled.
    /// It is enabled for the scan. Processes that still can't be opened (protected processes) are not inspected; for
    /// those, and for handles that are skipped because their name query could block, a second check looks for a
    /// loaded inpout library in the processes of running services.
    ///
    /// A program that starts right after the check can still be missed. If the scan cannot run
    /// (no access) or does not finish in time, the result is "not in use", so the cleanup behaves
    /// as it did before this check existed.
    ///
    /// The scan is the expensive part, so it runs on several threads. The name of a handle can
    /// only be queried by asking the object itself, and for a few handle types (e.g. a synchronous
    /// pipe with a pending read) that call never returns. A watchdog replaces a thread that has
    /// been inside such a call for too long and abandons it.
    /// </remarks>
    internal static class InpOutUsage
    {
        private const string DeviceName = @"\Device\inpoutx64";

        // Overall limit for the scan.
        private const int ScanTimeoutMs = 5000;

        // A name query taking longer than this is considered blocked.
        private const int NameQueryTimeoutMs = 100;

        private const int MaxScanThreads = 8;

        private const int NameBufferSize = 2048;

        // Access masks of handles whose name query is known to block forever: synchronous pipes (and the like)
        // with a read or write pending. A thread stuck in that query can't be ended, not even when the process exits,
        // so the process stays in Task Manager without a window and keeps its files locked. They are queried last.
        // (Skipping them altogether was tried: it is wrong, the inpoutx64 device is opened with such an access mask
        // too, and a program holding it was no longer found.)
        private static bool MayBlockNameQuery(uint grantedAccess)
        {
            return grantedAccess == 0x0012019F
                || grantedAccess == 0x001A019F
                || grantedAccess == 0x00120189
                || grantedAccess == 0x00100000;
        }

        private const int SystemExtendedHandleInformation = 0x40;
        private const int ObjectNameInformation = 1;

        private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

        private const uint PROCESS_DUP_HANDLE = 0x0040;
        private const uint DUPLICATE_SAME_ACCESS = 0x00000002;

        // SYSTEM_HANDLE_INFORMATION_EX (64-bit): two pointer-sized header fields, then 40-byte entries.
        private const int HeaderSize = 16;
        private const int EntrySize = 40;

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int informationClass, IntPtr buffer, int length, out int returnLength);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryObject(IntPtr handle, int informationClass, IntPtr buffer, int length, out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess, out IntPtr targetHandle, uint desiredAccess, bool inheritHandle, uint options);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern void OutputDebugString(string message);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string systemName, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState, int bufferLength, IntPtr previous, IntPtr returnLength);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManager(string machineName, string databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumServicesStatusEx(IntPtr scManager, int infoLevel, uint serviceType, uint serviceState,
            IntPtr services, uint bufferSize, out uint bytesNeeded, out uint servicesReturned, ref uint resumeHandle, string groupName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Module32FirstW(IntPtr snapshot, ref ModuleEntry32 entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Module32NextW(IntPtr snapshot, ref ModuleEntry32 entry);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivileges
        {
            public uint Count;
            public long Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ModuleEntry32
        {
            public uint Size;
            public uint ModuleId;
            public uint ProcessId;
            public uint GlobalUsage;
            public uint ProcessUsage;
            public IntPtr BaseAddress;
            public uint BaseSize;
            public IntPtr Module;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string ModuleName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExePath;
        }

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint SE_PRIVILEGE_ENABLED = 2;
        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SERVICE_WIN32 = 0x30;
        private const uint SERVICE_ACTIVE = 1;
        private const uint TH32CS_SNAPMODULE = 0x8;
        private const uint TH32CS_SNAPMODULE32 = 0x10;

        // Libraries that open the inpout device when they load. A program with one of them loaded is treated as a user
        // of the driver even when its handle can't be found by the scan (see FindLibraryUser).
        private static readonly string[] InpOutLibraries = { "inpoutx64.dll", "inpout32.dll", "inpoutx64", "inpout32" };

        private struct Candidate
        {
            public int Pid;
            public IntPtr Process;
            public IntPtr Handle;
        }

        private sealed class ScanThread
        {
            public volatile bool Retired;

            // Stopwatch timestamp of the name query in progress, 0 when not in one.
            public long QueryStart;
        }

        private sealed class ScanState
        {
            public readonly object Sync = new object();
            public readonly List<ScanThread> Threads = new List<ScanThread>();
            public List<Candidate> Candidates;
            public DateTime Deadline;
            public volatile bool Stop;
            public int Next = -1;
            public int FoundPid;
            public int Active;
            public int Checked;
            public int TimedOut;
        }

        /// <summary>
        /// Returns true if another process has the driver's device open. <paramref name="user"/>
        /// is the name of that process, for the notification.
        /// </summary>
        /// <param name="ignoreProcessId">
        /// The ZenTimings process that started the cleanup. It is usually still exiting and still
        /// has the driver open, which the cleanup is meant to cope with. Ignored only if it is
        /// still a process with our own name, in case its id has been reused.
        /// </param>
        internal static bool IsUsedByOtherProcess(int ignoreProcessId, out string user)
        {
            user = null;

            if (!Environment.Is64BitProcess)
                return false;

            Stopwatch timer = Stopwatch.StartNew();

            try
            {
                return HasDeviceOpen(ValidateIgnoredProcess(ignoreProcessId), timer, out user);
            }
            catch
            {
                // Can't tell: don't block the cleanup on that.
                return false;
            }
        }

        private static int ValidateIgnoredProcess(int processId)
        {
            if (processId <= 0)
                return 0;

            try
            {
                using (Process current = Process.GetCurrentProcess())
                using (Process other = Process.GetProcessById(processId))
                {
                    if (string.Equals(other.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase))
                        return processId;
                }
            }
            catch
            {
                // Not running (anymore): nothing to ignore.
            }

            return 0;
        }

        private static bool HasDeviceOpen(int ignoreId, Stopwatch timer, out string user)
        {
            user = null;

            int currentId;
            string exePath;

            using (Process current = Process.GetCurrentProcess())
            {
                currentId = current.Id;
                exePath = current.MainModule.FileName;
            }

            // Handles are matched by object type, and the index of the File type is not fixed
            // between Windows versions. Open a file here and look up its type index.
            using (FileStream probe = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                IntPtr table = QueryHandleTable();

                if (table == IntPtr.Zero)
                    return false;

                try
                {
                    ushort fileTypeIndex;

                    if (!TryFindTypeIndex(table, currentId, probe.SafeFileHandle.DangerousGetHandle(), out fileTypeIndex))
                        return false;

                    // Pass 1 runs with the rights the process has, exactly as before: the processes that can be opened
                    // are scanned first, so a normal program holding the device is found quickly.
                    HashSet<int> unreadable;
                    int found = RunPass(table, currentId, ignoreId, fileTypeIndex, null, out unreadable, timer);

                    // Pass 2: services (SYSTEM, session 0) can only be opened with SeDebugPrivilege, which an administrator
                    // has but which is switched off until enabled. Only the processes pass 1 could not open are scanned.
                    if (found == 0 && unreadable.Count > 0)
                    {
                        IntPtr debugToken = EnableDebugPrivilege();

                        if (debugToken != IntPtr.Zero)
                        {
                            try
                            {
                                HashSet<int> stillUnreadable;
                                found = RunPass(table, currentId, ignoreId, fileTypeIndex, unreadable, out stillUnreadable, timer);
                            }
                            finally
                            {
                                RestorePrivilege(debugToken);
                            }
                        }
                    }

                    if (found != 0)
                    {
                        user = Describe(found, currentId);
                        return true;
                    }

                    // Nothing found. The scan can't see into protected processes, and it skips handles whose name query
                    // could block (see MayBlockNameQuery), so look for a loaded inpout library in the services as well.
                    int libraryUser = FindLibraryUser(currentId, ignoreId);

                    Trace("InpOutUsage: library check " + (libraryUser != 0 ? "found pid " + libraryUser : "found nothing"));

                    if (libraryUser != 0)
                    {
                        user = Describe(libraryUser, currentId);
                        return true;
                    }

                    return false;
                }
                finally
                {
                    Marshal.FreeHGlobal(table);
                }
            }
        }

        // One scan over the handle table. onlyPids limits it to those processes (null: all). unreadable receives the
        // processes that could not be opened. Returns the id of a process that has the device open, or 0.
        private static int RunPass(IntPtr table, int currentId, int ignoreId, ushort fileTypeIndex, HashSet<int> onlyPids, out HashSet<int> unreadable, Stopwatch timer)
        {
            ScanState state = new ScanState();
            state.Deadline = DateTime.UtcNow.AddMilliseconds(ScanTimeoutMs);

            Dictionary<int, IntPtr> processHandles = new Dictionary<int, IntPtr>();

            try
            {
                state.Candidates = CollectCandidates(table, currentId, ignoreId, fileTypeIndex, processHandles, onlyPids, out unreadable);

                int found = RunScan(state);

                Trace(string.Format("InpOutUsage: {0} ms, {1} candidates, {2} checked, {3} blocked, {4} not readable, {5}",
                    timer.ElapsedMilliseconds, state.Candidates.Count, state.Checked, state.TimedOut, unreadable.Count, found != 0 ? "in use" : "not in use"));

                return found;
            }
            finally
            {
                // Threads that are still running may still be using these.
                if (Volatile.Read(ref state.Active) <= 0)
                {
                    foreach (IntPtr process in processHandles.Values)
                    {
                        if (process != IntPtr.Zero)
                            CloseHandle(process);
                    }
                }
            }
        }

        private static void Trace(string message)
        {
            try
            {
                OutputDebugString(message);
            }
            catch
            {
            }
        }

        // ---------------------------------------------------------------- handle table

        private static IntPtr QueryHandleTable()
        {
            int size = 4 * 1024 * 1024;

            for (int attempt = 0; attempt < 8; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                int returned;
                int status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out returned);

                if (status >= 0)
                    return buffer;

                Marshal.FreeHGlobal(buffer);

                if (status != STATUS_INFO_LENGTH_MISMATCH)
                    return IntPtr.Zero;

                // The table grows while we are asking; leave room for that.
                size = Math.Max(size * 2, returned + 4 * 1024 * 1024);
            }

            return IntPtr.Zero;
        }

        private static long EntryCount(IntPtr table)
        {
            return Marshal.ReadInt64(table, 0);
        }

        private static IntPtr EntryAt(IntPtr table, long index)
        {
            return IntPtr.Add(table, HeaderSize + (int)(index * EntrySize));
        }

        private static bool TryFindTypeIndex(IntPtr table, int processId, IntPtr handleValue, out ushort typeIndex)
        {
            long count = EntryCount(table);

            for (long i = 0; i < count; i++)
            {
                IntPtr entry = EntryAt(table, i);

                if (Marshal.ReadInt64(entry, 8) == processId && Marshal.ReadInt64(entry, 16) == handleValue.ToInt64())
                {
                    typeIndex = (ushort)Marshal.ReadInt16(entry, 30);
                    return true;
                }
            }

            typeIndex = 0;
            return false;
        }

        // File handles of other processes, one per file object, whose owner can be opened.
        // unreadable counts the processes that could not be opened (protected processes, no access).
        private static List<Candidate> CollectCandidates(IntPtr table, int currentId, int ignoreId, ushort fileTypeIndex, Dictionary<int, IntPtr> processHandles, HashSet<int> onlyPids, out HashSet<int> unreadable)
        {
            List<Candidate> candidates = new List<Candidate>();
            List<Candidate> riskyCandidates = new List<Candidate>();
            HashSet<long> seenObjects = new HashSet<long>();
            long count = EntryCount(table);
            unreadable = new HashSet<int>();

            for (long i = 0; i < count; i++)
            {
                IntPtr entry = EntryAt(table, i);

                if ((ushort)Marshal.ReadInt16(entry, 30) != fileTypeIndex)
                    continue;

                int pid = (int)Marshal.ReadInt64(entry, 8);

                if (pid == currentId || pid == ignoreId || pid <= 4)
                    continue;

                if (onlyPids != null && !onlyPids.Contains(pid))
                    continue;

                // GrantedAccess follows the handle value in SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX.
                // These handles are not skipped: 0x0012019F is GENERIC_READ|GENERIC_WRITE on a synchronous handle, which is
                // also how a program opens the inpout device, so skipping them hides ordinary users of the driver. They are
                // queried last instead, after every other handle, so a blocked query costs the least.
                bool risky = MayBlockNameQuery((uint)Marshal.ReadInt32(entry, 24));

                IntPtr process;

                if (!processHandles.TryGetValue(pid, out process))
                {
                    process = OpenProcess(PROCESS_DUP_HANDLE, false, pid);
                    processHandles[pid] = process;

                    if (process == IntPtr.Zero)
                        unreadable.Add(pid);
                }

                // Checked after the process was opened: a file object whose first handle sits in a process that can't be
                // opened must still be reachable through a handle in a process that can.
                if (process == IntPtr.Zero)
                    continue;

                // The same file object can be reached through several handles.
                if (!seenObjects.Add(Marshal.ReadInt64(entry, 0)))
                    continue;

                Candidate candidate;
                candidate.Pid = pid;
                candidate.Process = process;
                candidate.Handle = (IntPtr)Marshal.ReadInt64(entry, 16);

                if (risky)
                    riskyCandidates.Add(candidate);
                else
                    candidates.Add(candidate);
            }

            candidates.AddRange(riskyCandidates);
            return candidates;
        }

        // ---------------------------------------------------------------- services and privileges

        // Enables SeDebugPrivilege in the token of this process. Returns the token handle to pass to RestorePrivilege,
        // or zero when the privilege is not held (not an administrator) or was enabled already.
        private static IntPtr EnableDebugPrivilege()
        {
            IntPtr token = IntPtr.Zero;

            try
            {
                long luid;

                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token) || !LookupPrivilegeValue(null, "SeDebugPrivilege", out luid))
                {
                    if (token != IntPtr.Zero)
                        CloseHandle(token);

                    return IntPtr.Zero;
                }

                TokenPrivileges privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };

                // Succeeds with ERROR_NOT_ALL_ASSIGNED (1300) when the token does not hold the privilege.
                if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero) || Marshal.GetLastWin32Error() != 0)
                {
                    CloseHandle(token);
                    return IntPtr.Zero;
                }

                return token;
            }
            catch
            {
                if (token != IntPtr.Zero)
                    CloseHandle(token);

                return IntPtr.Zero;
            }
        }

        // Switches SeDebugPrivilege off again, so the rest of the process runs with the rights it had.
        private static void RestorePrivilege(IntPtr token)
        {
            if (token == IntPtr.Zero)
                return;

            try
            {
                long luid;

                if (LookupPrivilegeValue(null, "SeDebugPrivilege", out luid))
                {
                    TokenPrivileges privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 0 };
                    AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch
            {
            }
            finally
            {
                CloseHandle(token);
            }
        }

        // Process id -> names of the running services in it (several services can share a svchost process).
        private static Dictionary<int, string> QueryServiceProcesses()
        {
            Dictionary<int, string> result = new Dictionary<int, string>();
            IntPtr scm = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;

            try
            {
                scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);

                if (scm == IntPtr.Zero)
                    return result;

                uint size = 256 * 1024;
                uint resume = 0;
                uint needed;
                uint returned;

                buffer = Marshal.AllocHGlobal((int)size);

                if (!EnumServicesStatusEx(scm, 0, SERVICE_WIN32, SERVICE_ACTIVE, buffer, size, out needed, out returned, ref resume, null))
                {
                    if (Marshal.GetLastWin32Error() != 234 || needed == 0) // ERROR_MORE_DATA
                        return result;

                    Marshal.FreeHGlobal(buffer);
                    size = needed + 4096;
                    resume = 0;
                    buffer = Marshal.AllocHGlobal((int)size);

                    if (!EnumServicesStatusEx(scm, 0, SERVICE_WIN32, SERVICE_ACTIVE, buffer, size, out needed, out returned, ref resume, null))
                        return result;
                }

                // ENUM_SERVICE_STATUS_PROCESS: two string pointers, then SERVICE_STATUS_PROCESS (36 bytes, process id at
                // offset 28), the whole struct aligned to the pointer size.
                int stride = (IntPtr.Size * 2 + 36 + IntPtr.Size - 1) / IntPtr.Size * IntPtr.Size;

                for (int i = 0; i < returned; i++)
                {
                    IntPtr item = IntPtr.Add(buffer, i * stride);
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item, 0));
                    int pid = Marshal.ReadInt32(item, IntPtr.Size * 2 + 28);

                    if (pid <= 4 || string.IsNullOrEmpty(name))
                        continue;

                    string existing;
                    result[pid] = result.TryGetValue(pid, out existing) ? existing + ", " + name : name;
                }
            }
            catch
            {
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                    Marshal.FreeHGlobal(buffer);

                if (scm != IntPtr.Zero)
                    CloseServiceHandle(scm);
            }

            return result;
        }

        // Looks for an inpout library in the processes of the running services (and nowhere else: the scan covers the
        // other processes, and a snapshot of every process would be slow). Returns the process id, or 0.
        private static int FindLibraryUser(int currentId, int ignoreId)
        {
            foreach (int pid in QueryServiceProcesses().Keys)
            {
                if (pid == currentId || pid == ignoreId)
                    continue;

                if (HasInpOutLibrary(pid))
                    return pid;
            }

            return 0;
        }

        private static bool HasInpOutLibrary(int pid)
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);

            // Protected processes and processes that are starting or ending can't be listed.
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
                return false;

            try
            {
                ModuleEntry32 entry = new ModuleEntry32();
                entry.Size = (uint)Marshal.SizeOf(typeof(ModuleEntry32));

                for (bool ok = Module32FirstW(snapshot, ref entry); ok; ok = Module32NextW(snapshot, ref entry))
                {
                    string name = entry.ModuleName;

                    if (string.IsNullOrEmpty(name))
                        continue;

                    foreach (string library in InpOutLibraries)
                    {
                        if (string.Equals(name, library, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                CloseHandle(snapshot);
            }

            return false;
        }

        // ---------------------------------------------------------------- scan

        // Returns the id of a process that has the device open, or 0.
        private static int RunScan(ScanState state)
        {
            if (state.Candidates.Count == 0)
                return 0;

            int threads = Math.Min(Math.Max(Environment.ProcessorCount, 2), MaxScanThreads);

            lock (state.Sync)
            {
                state.Active = threads;

                for (int i = 0; i < threads; i++)
                    StartScanThread(state);
            }

            // Watchdog: replaces threads stuck in a name query, until all work is done.
            while (true)
            {
                lock (state.Sync)
                {
                    if (state.Active <= 0)
                        break;
                }

                if (Volatile.Read(ref state.FoundPid) != 0 || DateTime.UtcNow > state.Deadline)
                    break;

                CheckForBlockedThreads(state);

                Thread.Sleep(10);
            }

            state.Stop = true;

            return Volatile.Read(ref state.FoundPid);
        }

        // Caller holds state.Sync or has not published the state to other threads yet.
        private static void StartScanThread(ScanState state)
        {
            ScanThread self = new ScanThread();
            state.Threads.Add(self);

            Thread thread = new Thread(() => ScanLoop(state, self));
            thread.IsBackground = true;
            thread.Start();
        }

        private static void CheckForBlockedThreads(ScanState state)
        {
            long now = Stopwatch.GetTimestamp();

            lock (state.Sync)
            {
                foreach (ScanThread thread in state.Threads.ToArray())
                {
                    long started = Volatile.Read(ref thread.QueryStart);

                    if (thread.Retired || started == 0 || (now - started) * 1000 / Stopwatch.Frequency <= NameQueryTimeoutMs)
                        continue;

                    thread.Retired = true;
                    state.Threads.Remove(thread);
                    state.TimedOut++;

                    // The replacement takes over the slot, or the slot closes if nothing is left.
                    if (Volatile.Read(ref state.Next) < state.Candidates.Count - 1 && DateTime.UtcNow < state.Deadline)
                        StartScanThread(state);
                    else
                        state.Active--;
                }
            }
        }

        private static void ScanLoop(ScanState state, ScanThread self)
        {
            IntPtr buffer = Marshal.AllocHGlobal(NameBufferSize);

            try
            {
                while (!self.Retired && !state.Stop && Volatile.Read(ref state.FoundPid) == 0)
                {
                    int index = Interlocked.Increment(ref state.Next);

                    if (index >= state.Candidates.Count)
                        break;

                    Candidate candidate = state.Candidates[index];
                    IntPtr duplicate;

                    if (!DuplicateHandle(candidate.Process, candidate.Handle, GetCurrentProcess(), out duplicate, 0, false, DUPLICATE_SAME_ACCESS))
                        continue;

                    Volatile.Write(ref self.QueryStart, Stopwatch.GetTimestamp());
                    string name = QueryName(duplicate, buffer);
                    Volatile.Write(ref self.QueryStart, 0);

                    CloseHandle(duplicate);
                    Interlocked.Increment(ref state.Checked);

                    if (self.Retired)
                        return;

                    if (name != null && string.Equals(name, DeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        Interlocked.CompareExchange(ref state.FoundPid, candidate.Pid, 0);
                        break;
                    }
                }
            }
            finally
            {
                // The buffer is only freed once the query is over, even for an abandoned thread.
                Marshal.FreeHGlobal(buffer);

                lock (state.Sync)
                {
                    if (!self.Retired)
                        state.Active--;
                }
            }
        }

        private static string QueryName(IntPtr handle, IntPtr buffer)
        {
            int returned;

            if (NtQueryObject(handle, ObjectNameInformation, buffer, NameBufferSize, out returned) < 0)
                return null;

            // UNICODE_STRING (64-bit): Length at 0, Buffer pointer at 8.
            int length = (ushort)Marshal.ReadInt16(buffer, 0);
            IntPtr text = Marshal.ReadIntPtr(buffer, 8);

            if (length == 0 || text == IntPtr.Zero)
                return null;

            return Marshal.PtrToStringUni(text, length / 2);
        }

        // "name (service "Svc", PID 123)" or "name (PID 123)".
        private static string Describe(int pid, int currentId)
        {
            string name;

            try
            {
                using (Process process = Process.GetProcessById(pid))
                    name = process.ProcessName;
            }
            catch
            {
                name = UiText.Get("AnotherProgram");
            }

            string services;

            if (QueryServiceProcesses().TryGetValue(pid, out services))
                return string.Format("{0} (service {1}, PID {2})", name, services, pid);

            return string.Format("{0} (PID {1})", name, pid);
        }

        /// <summary>
        /// For the driver diagnostics: the process that has the device open (see <see cref="IsUsedByOtherProcess"/>),
        /// with its service name and process id, or null.
        /// </summary>
        internal static string FindUser()
        {
            string user;

            return IsUsedByOtherProcess(0, out user) ? user : null;
        }
    }
}
