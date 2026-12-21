using System.Management;
using System.Runtime.InteropServices;
using ZenStates.Core;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Aod;
using ZenTimings.Common;

namespace ZenTimings.Export
{
    internal static class BiosControllerTable
    {
        // Shared by the DDR4 timings panel and a standalone timings export.
        internal static byte[] Read(Cpu cpu)
        {
            const string scope = @"root\wmi";
            const string className = "AMD_ACPI";
            WMI.Connect(scope);
            string instance = WMI.GetInstanceName(scope, className);
            using (var acpi = new ManagementObject(scope, $"{className}.InstanceName='{instance}'", null))
            {
                var functions = AOD.GetWmiFunctions();
                byte[] table;
                if (functions != null && functions.TryGetValue("Get APCB Config", out uint configId))
                {
                    table = WMI.RunCommand(acpi, configId);
                    if (table != null && table.Length > 30 && functions.TryGetValue("Get memory voltages", out uint voltageId))
                    {
                        byte[] voltages = WMI.RunCommand(acpi, voltageId);
                        // MEM_VDDIO and MEM_VTT occupy bytes 27 to 30 in the BIOS table.
                        for (int i = 27; voltages != null && i <= 30 && i < voltages.Length; i++)
                            if (voltages[i] != 0)
                                table[i] = voltages[i];
                    }
                }
                else
                    table = cpu.info.aod?.Table?.RawAodTable;

                return table != null && table.Length >= Marshal.SizeOf(typeof(BiosMemController.Resistances)) ? table : null;
            }
        }
    }
}
