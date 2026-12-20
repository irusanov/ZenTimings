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
        typeof(MemoryConfig).GetProperty("Type").SetValue(memory, MemType.DDR4);
        var channels = new List<KeyValuePair<uint, BaseDramTimings>>();
        var controllers = new List<MemoryConfig.Channel>();
        for (uint i = 0; i < 2; ++i)
        {
            uint offset = i << 20;
            controllers.Add(new MemoryConfig.Channel { Offset = offset, Enabled = true });
            if (i == 1 && args.Length > 1 && args[1] == "missing")
                continue;

            var timing = new Ddr4Timings(null);
            uint cl = args.Length == 1 || i == 0 ? 14 + i * 2 : 0;
            typeof(BaseDramTimings).GetProperty("CL").SetValue(timing, cl);
            channels.Add(new KeyValuePair<uint, BaseDramTimings>(offset, timing));
            // Two DIMMs share this controller. The core updates only the first row.
            var alias = new Ddr4Timings(null);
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
            app.GetType("ZenTimings.Export.TimingsExport", true).GetMethod("Write", statics).Invoke(null, new object[] { args[0] });
        }
        catch (TargetInvocationException ex)
        {
            Console.Error.WriteLine(ex.InnerException.Message);
            Environment.ExitCode = 1;
        }
    }
}
