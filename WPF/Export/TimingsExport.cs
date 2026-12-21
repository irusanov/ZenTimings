using System;
using System.IO;
using System.Linq;
using System.Text;
using ZenStates.Core;
using ZenStates.Core.Hardware.DRAM;
using ZenTimings.Common;
using ZenTimings.Helpers;
using ZenTimings.Settings;

namespace ZenTimings.Export
{
    internal static class TimingsExport
    {
        private const string Switch = "--export-timings";
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        internal static bool Requested(string[] args) =>
            args.Any(a => a.Equals(Switch, StringComparison.OrdinalIgnoreCase));

        internal static bool TryGetDestination(string[] args, out string destination)
        {
            destination = null;
            if (args.Length != 2 || !args[0].Equals(Switch, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
                return false;
            destination = args[1];
            return true;
        }

        internal static void Write(string destination, Func<Cpu, byte[]> readControllerTable = null)
        {
            bool stdout = destination == "-";
            string path = stdout ? null : Path.GetFullPath(destination);
            var settings = AppSettings.Instance;
            CpuSingleton.LoadInpOutDriver = settings.LoadInpOutDriver;
            CpuSingleton.SpdLoadInBackground = false;
            byte[] json;
            try
            {
                var cpu = CpuSingleton.Instance;
                var source = new SnapshotSource();
                var sections = SnapshotBuilder.AppliedTimingsSections(cpu.GetMemoryConfig()?.Type ?? MemType.UNKNOWN);
                if ((sections & SnapshotSections.BiosController) != 0)
                {
                    try
                    {
                        var table = (readControllerTable ?? BiosControllerTable.Read)(cpu);
                        if (table != null)
                            using (var controller = new BiosMemController(table))
                                source.BiosMemConfig = controller.Config;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("DDR4 BIOS controller table unavailable: " + ex.Message);
                    }
                }
                var snapshot = SnapshotBuilder.BuildShareableTimings(source);
                json = Utf8.GetBytes(SnapshotWriter.ToJson(snapshot));
            }
            finally
            {
                var cpu = CpuSingleton.Existing;
                if (cpu != null)
                {
                    cpu.Dispose();
                    if (settings.LoadInpOutDriver && settings.AutoUninstallDriver)
                        App.CleanupDriverIfLastInstance(DriverCleaner.NotificationLevel.None);
                }
            }

            if (stdout)
            {
                using (Stream output = Console.OpenStandardOutput())
                {
                    if (output == Stream.Null)
                        throw new IOException("Redirect stdout to a pipe or file, or specify a destination file.");
                    output.Write(json, 0, json.Length);
                }
            }
            else
                WriteAtomically(path, json);
        }

        private static void WriteAtomically(string path, byte[] json)
        {
            string temporary = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName());
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                    stream.Write(json, 0, json.Length);
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
        }
    }
}
