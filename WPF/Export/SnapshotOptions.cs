using System;
using System.Collections.Generic;
using ZenTimings.Common;
using ZenTimings.Plugin;

namespace ZenTimings.Export
{
    [Flags]
    public enum SnapshotSections
    {
        None = 0,
        System = 1 << 0,
        Modules = 1 << 1,
        Spd = 1 << 2,
        Timings = 1 << 3,
        Aod = 1 << 4,
        Apob = 1 << 5,
        BiosController = 1 << 6,
        PowerTable = 1 << 7,
        Sensors = 1 << 8,
        DimmTelemetry = 1 << 9,
        AsusWmi = 1 << 10,
        Registers = 1 << 11,

        // What the main window shows. Sections that do not apply to the installed memory type are left out on export.
        Default = System | Modules | Timings | Aod | Apob | BiosController | PowerTable | DimmTelemetry,
        All = System | Modules | Spd | Timings | Registers | Aod | Apob | BiosController | PowerTable | Sensors | DimmTelemetry | AsusWmi,
    }

    public enum SnapshotFormat
    {
        Json,
        Text,
        Html,
    }

    public sealed class SnapshotOptions
    {
        public SnapshotSections Sections { get; set; } = SnapshotSections.Default;

        public bool IncludeSerialNumbers { get; set; }

        public bool IncludeLegend { get; set; } = true;

        public bool Has(SnapshotSections section) => (Sections & section) == section;
    }

    public sealed class RefreshStamp
    {
        public RefreshStamp(string instanceId, long sequence, DateTimeOffset completed)
        {
            InstanceId = instanceId;
            Sequence = sequence;
            Completed = completed;
        }

        public string InstanceId { get; }
        public long Sequence { get; }
        public DateTimeOffset Completed { get; }

        public SnapshotObject ToSnapshot() => new SnapshotObject()
            .Add("instance_id", InstanceId).Add("sequence", Sequence)
            .Add("completed_at_unix_ms", Completed.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Data owned by the main window which is not reachable through CpuSingleton.
    /// </summary>
    public sealed class SnapshotSource
    {
        public BiosMemController.Resistances? BiosMemConfig { get; set; }

        /// <summary>The ASUS WMI sensors; null when the board doesn't have them.</summary>
        public ZenStates.Core.Hardware.AsusWmiHardware AsusWmi { get; set; }

        public List<IPlugin> Plugins { get; set; }

        public RefreshStamp Refresh { get; set; }

        public bool AutoRefreshActive { get; set; }
    }
}
