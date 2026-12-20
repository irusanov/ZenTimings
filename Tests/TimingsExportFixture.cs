using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using ZenStates.Core;
using ZenStates.Core.Hardware.DRAM;
using ZenTimings.Settings;

internal static class TimingsExportFixture
{
    // This fixture supplies only the fields read by the snapshot builder. No hardware constructor runs.
    private sealed class CachedCpu : Cpu
    {
        protected override void Dispose(bool disposing) { }
    }

    private static void Main(string[] args)
    {
        var app = typeof(AppSettings).Assembly;
        var cpu = (CachedCpu)FormatterServices.GetUninitializedObject(typeof(CachedCpu));
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        // Install the singleton before invoking the production command.
        app.GetType("ZenTimings.Common.CpuSingleton", true).GetField("instance", statics).SetValue(null, cpu);
        typeof(Cpu).GetField("<Options>k__BackingField", instance).SetValue(cpu, new CoreOptions());
        var memory = (MemoryConfig)FormatterServices.GetUninitializedObject(typeof(MemoryConfig));
        typeof(Cpu).GetField("memoryConfig").SetValue(cpu, memory);
        string mode = args.Length > 1 ? args[1] : null;
        MemType kind = mode == "ddr5" ? MemType.DDR5 : mode == "lpddr4" ? MemType.LPDDR4 : MemType.DDR4;
        typeof(MemoryConfig).GetProperty("Type").SetValue(memory, kind);
        var channels = new List<KeyValuePair<uint, BaseDramTimings>>();
        var controllers = new List<MemoryConfig.Channel>();
        for (uint i = 0; i < 2; ++i)
        {
            uint offset = i << 20;
            controllers.Add(new MemoryConfig.Channel { Offset = offset, Enabled = true });
            if (i == 1 && args.Length > 1 && args[1] == "missing")
                continue;

            BaseDramTimings timing = kind == MemType.DDR5 ? (BaseDramTimings)new Ddr5Timings(null) : new Ddr4Timings(null);
            uint cl = i == 1 && mode == "invalid" ? 0 : 14 + i * 2;
            typeof(BaseDramTimings).GetProperty("CL").SetValue(timing, cl);
            channels.Add(new KeyValuePair<uint, BaseDramTimings>(offset, timing));
            // Two DIMMs share this controller. The core updates only the first row.
            BaseDramTimings alias = kind == MemType.DDR5 ? (BaseDramTimings)new Ddr5Timings(null) : new Ddr4Timings(null);
            if (i == 1 && args.Length > 1 && args[1] == "invalid")
                typeof(BaseDramTimings).GetProperty("CL").SetValue(alias, 20u);
            channels.Add(new KeyValuePair<uint, BaseDramTimings>(offset, alias));
        }
        typeof(MemoryConfig).GetProperty("Channels").SetValue(memory, controllers);
        typeof(MemoryConfig).GetProperty("Timings").SetValue(memory, channels);
        var settings = AppSettings.CreateDefaults();
        settings.AutoUninstallDriver = false;
        typeof(AppSettings).GetField("_instance", statics).SetValue(null, settings);

        try
        {
            int tableReads = 0;
            Func<Cpu, byte[]> readController = unused =>
            {
                tableReads++;
                if (mode == "no-wmi") return null;
                if (mode == "failed-wmi") throw new InvalidOperationException("fixture unavailable");
                byte[] table = new byte[96];
                table[33] = 56;
                table[86] = 34;
                return table;
            };
            app.GetType("ZenTimings.Export.TimingsExport", true).GetMethod("Write", statics).Invoke(null, new object[] { args[0], readController });
            if (tableReads != (kind == MemType.DDR5 ? 0 : 1))
                throw new InvalidOperationException("Unexpected controller table reads");
        }
        catch (TargetInvocationException ex)
        {
            Console.Error.WriteLine(ex.InnerException.Message);
            Environment.ExitCode = 1;
        }
    }
}
