using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ZenStates.Core;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Aod;
using ZenStates.Core.Hardware.Apob;
using ZenStates.Core.Hardware.DRAM;
using ZenStates.Core.Hardware.DRAM.DDR5.Pmic;
using ZenStates.Core.Hardware.Mock;
using ZenTimings.Common;
using ZenTimings.Localization;
using ZenTimings.Plugin;
using ZenTimings.Settings;
using ZenTimings.Utils;
using static ZenTimings.Settings.AppSettings;

namespace ZenTimings.ViewModels
{
    public class MainViewModel : ObservableObject
    {
        public enum VoltageRail
        {
            Vsoc,
            Vddio,
            Vmisc
        }

        // Non-null only when this view model is showing a debug report instead of live hardware
        // (see the MockSystemData-accepting constructor overload below). Every place that would
        // otherwise reach for CpuSingleton.Instance checks this first.
        private readonly MockSystemData mockData;

        private readonly string SmuVersion;

        private BaseDramTimings _timings;
        public BaseDramTimings Timings
        {
            get => _timings;
            set
            {
                _timings = value;
                // Frequency comes from the live power table; a debug report sets its own speed instead.
                // No timings are read when Core starts degraded; the frequency then stays as it is.
                if (mockData == null && value != null)
                    MemoryFrequency = value.Frequency;
                OnPropertyChanged();
            }
        }
        public AppSettings Settings { get; }
        public List<IPlugin> Plugins { get; }

        public string CpuName { get; } = string.Empty;

        private string _motherboardInfo = string.Empty;
        public string MotherboardInfo
        {
            get => _motherboardInfo;
            set => SetProperty(ref _motherboardInfo, value);
        }

        private string _agesaVersion;
        public string AgesaVersion
        {
            get => _agesaVersion;
            set
            {
                string mbName = mockData != null ? mockData.MbName : CpuSingleton.Instance.systemInfo?.MbName;
                string biosVersion = mockData != null ? mockData.BiosVersion : CpuSingleton.Instance.systemInfo?.BiosVersion;
                string agesaVersion;

                if (string.IsNullOrEmpty(value) || value == AppSettings.AGESA_UNKNOWN)
                {
                    MotherboardInfo = $@"{mbName} | BIOS {biosVersion} ({SmuVersion})";
                    agesaVersion = null;
                }
                else
                {
                    MotherboardInfo = $@"{mbName} | BIOS {biosVersion}";
                    agesaVersion = $"AGESA {value} (SMU {SmuVersion})";
                }
                IsAgesaVersionVisible = !string.IsNullOrEmpty(agesaVersion);
                SetProperty(ref _agesaVersion, agesaVersion);
            }
        }

        private bool _isAgesaVersionVisible;
        public bool IsAgesaVersionVisible
        {
            get => _isAgesaVersionVisible;
            set => SetProperty(ref _isAgesaVersionVisible, value);
        }

        public Capacity TotalCapacity { get; }

        private float _memoryFrequency;
        public float MemoryFrequency
        {
            get => _memoryFrequency;
            set
            {
                if (SetProperty(ref _memoryFrequency, value))
                    MemoryFrequencyString = $"{Math.Floor(value)} MT/s";
            }
        }

        private string _memoryFrequencyString;
        public string MemoryFrequencyString
        {
            get => _memoryFrequencyString;
            set => SetProperty(ref _memoryFrequencyString, value);
        }
        public MemType MemoryType { get; }
        public bool IsDimmTelemetryAvailable => Settings.AdvancedMode && MemoryType == MemType.DDR5;
        public bool IsSpdInfoAvailable => Settings.AdvancedMode &&
            (MemoryType == MemType.DDR5 || MemoryType == MemType.LPDDR5 || MemoryType == MemType.DDR4);
        public bool ECC { get; set; }
        private bool IsVmiscSupported => CpuFamily >= Cpu.Family.FAMILY_19H;
        public PowerTable PowerTable { get; }
        public Cpu.CodeName CodeName { get; }
        public Cpu.Family CpuFamily { get; }
        public bool WMIPresent { get; }
        public bool IsMotherboardLogoVisible { get; }
        public string MotherboardLogoTooltip { get; }
        // DDR5 / LPDDR5: all-bank refresh uses tRFC (Fixed 1X) or tRFC2 (Fixed 2X) unless only same-bank refresh is on,
        // tRFCsb is used with same-bank refresh (mixed or same-bank only)
        private bool IsAllBankRefreshInUse => Timings != null &&
            (Timings.RefreshMode == BankRefreshMode.NORMAL || Timings.RefreshMode == BankRefreshMode.FGR ||
             Timings.RefreshMode == BankRefreshMode.MIXED);
        public bool IsRfcEnabled => IsAllBankRefreshInUse && Timings.FGR == 0;
        public bool IsRfc2Enabled => IsAllBankRefreshInUse && Timings.FGR != 0;
        public bool IsRfcsbEnabled => Timings?.RefreshMode == BankRefreshMode.MIXED || Timings?.RefreshMode == BankRefreshMode.PBONLY;

        // DDR4 doesn't have separate RFCsb, but we can still indicate if it's using normal refresh or FGR
        public bool IsDdr4RfcEnabled => (Timings as Ddr4Timings)?.RefreshMode == BankRefreshMode.NORMAL;
        public bool IsDdr4Rfc2Enabled => (Timings as Ddr4Timings)?.FgrMultiplier == 2;
        public bool IsDdr4Rfc4Enabled => (Timings as Ddr4Timings)?.FgrMultiplier == 4;

        public string CpuNameShortWithCores
        {
            get
            {
                string name = CpuName;
                var match = Regex.Match(
                    name,
                    @"\s+(?:\d+\s*-\s*Core\s+Processor|(?:with|w/)\s+Radeon)",
                    RegexOptions.IgnoreCase | RegexOptions.Compiled
                );

                if (match.Success)
                {
                    name = name.Substring(0, match.Index).Trim();
                }

                // A debug report carries its own topology; one from an older build has none, and the live
                // machine's would be wrong for it.
                Cpu.CpuTopology topology = mockData != null ? mockData.CpuInfo.topology : CpuSingleton.Instance.info.topology;
                return topology.cores > 0 ? $"{name} ({topology.cores}C/{topology.logicalCores}T)" : name;
            }
        }

        //private uint _selectedDctOffset = 0;
        //public uint SelectedDctOffset {
        //    get => _selectedDctOffset;
        //    set
        //    {
        //        _selectedDctOffset = value;
        //        if (_channelsApobData != null)
        //        {
        //            ApobData = _channelsApobData[_selectedDctOffset >> 20];
        //        }
        //    }
        //}

        //private readonly ApobData[] _channelsApobData;

        private ApobData _apobMainData;
        public ApobData ApobMainData
        {
            get => _apobMainData;
            set => SetProperty(ref _apobMainData, value);
        }

        private ApobData _apobExtendedData;
        public ApobData ApobExtendedData
        {
            get => _apobExtendedData;
            set => SetProperty(ref _apobExtendedData, value);
        }


        private ApobDataView _apobData;

        public ApobDataView ApobData
        {
            get => _apobData;
            set => SetProperty(ref _apobData, value);
        }

        //public ApobData ApobData
        //{
        //    get
        //    {
        //        if (ApobExtendedData != null 
        //            && ApobExtendedData.ProcOdt != null 
        //            && ApobExtendedData.ProcOdt.RawValue.Equals(ApobMainData.ProcOdt.RawValue))
        //            return ApobExtendedData;
        //        return ApobMainData;
        //    }
        //}

        private CcdlData _ccdlData;
        public CcdlData CcdlData
        {
            get => _ccdlData;
            set => SetProperty(ref _ccdlData, value);
        }

        // Voltages are shown with 4 decimals (FloatToVoltageConverter). Rounding them to that before the
        // equality check skips the binding update, converter call and re-layout for sub-display jitter.
        private bool SetVoltage(ref float storage, float value, [System.Runtime.CompilerServices.CallerMemberName] string propertyName = "")
        {
            return SetProperty(ref storage, (float)Math.Round(value, 4), propertyName);
        }

        private float _swaAdcV;
        public float SwaAdcV
        {
            get => _swaAdcV;
            set => SetVoltage(ref _swaAdcV, value);
        }

        private float _swbAdcV;
        public float SwbAdcV
        {
            get => _swbAdcV;
            set => SetVoltage(ref _swbAdcV, value);
        }

        private float _vppAdcV;
        public float VppAdcV
        {
            get => _vppAdcV;
            set => SetVoltage(ref _vppAdcV, value);
        }

        private float _apuVddio;
        public float ApuVddio
        {
            get => _apuVddio;
            set => SetVoltage(ref _apuVddio, value);
        }

        private float _vsoc;
        public float Vsoc
        {
            get => _vsoc;
            set => SetVoltage(ref _vsoc, value);
        }

        private float _vmisc;
        public float Vmisc
        {
            get => _vmisc;
            set => SetVoltage(ref _vmisc, value);
        }

        // UCLK row label with the memory controller's ratio to MCLK, e.g. "UCLK [1:1]", switched on from Tools
        private string _uclkLabel = "UCLK";
        public string UclkLabel
        {
            get => _uclkLabel;
            set => SetProperty(ref _uclkLabel, value);
        }

        // Row labels naming the source each rail's value came from, e.g. "VSOC (SMU)" or "VDDIO (AOD)".
        // They keep the plain name while a rail has no reading.
        private string _vsocLabel = "VSOC";
        public string VsocLabel
        {
            get => _vsocLabel;
            set => SetProperty(ref _vsocLabel, value);
        }

        private string _vddioLabel = "CPU VDDIO";
        public string VddioLabel
        {
            get => _vddioLabel;
            set => SetProperty(ref _vddioLabel, value);
        }

        private string _vmiscLabel = "VDD MISC";
        public string VmiscLabel
        {
            get => _vmiscLabel;
            set => SetProperty(ref _vmiscLabel, value);
        }

        // The decoded AOD table: rebuilt from the debug report's raw dump in a mock window, read from
        // the live machine otherwise. Everything below that needs AOD goes through here.
        private AodData AodData =>
            mockData != null ? mockData.AodData : CpuSingleton.Instance?.info.aod?.Table?.Data;

        private Ddr5Pmic _ddr5PmicData;
        public Ddr5Pmic PmicData
        {
            get => _ddr5PmicData;
            set
            {
                if (value == null) return;

                _ddr5PmicData = value;

                if (value.SwaAdcMv > 0)
                    SwaAdcV = value.SwaAdcMv / 1000.0f;

                if (value.SwbAdcMv > 0)
                    SwbAdcV = value.SwbAdcMv / 1000.0f;

                if (value.SwcAdcMv > 0)
                    VppAdcV = value.SwcAdcMv / 1000.0f;
            }
        }

        public MainViewModel CreateChannelViewModel(BaseDramTimings timings)
        {
            return CreateChannelViewModel(timings, PmicData);
        }

        public MainViewModel CreateChannelViewModel(BaseDramTimings timings, Ddr5Pmic pmicData)
        {
            return CreateChannelViewModel(timings, pmicData, null);
        }

        // capacityOverride lets a caller (the All DIMMs window) show that channel's own module capacity
        // in the "Capacity" row instead of the whole kit's TotalCapacity.
        public MainViewModel CreateChannelViewModel(BaseDramTimings timings, Ddr5Pmic pmicData, Capacity capacityOverride)
        {
            return new MainViewModel(
                timings,
                MemoryType,
                false,
                Settings,
                Plugins,
                null,
                mockData != null ? mockData.AgesaVersion : null,
                pmicData,
                mockData,
                capacityOverride);
        }

        public MainViewModel(
            BaseDramTimings timings,
            MemType memoryType,
            bool compatMode,
            AppSettings settings,
            List<IPlugin> plugins,
            string motherboardLogoName,
            string agesaVersion,
            Ddr5Pmic pmicData,
            MockSystemData mockData = null,
            Capacity capacityOverride = null)
        {
            this.mockData = mockData;
            Timings = timings;
            Settings = settings;
            Plugins = plugins;

            if (mockData != null)
            {
                // Debug-report-driven ("mock") window: everything comes from the parsed report,
                // never from the live machine's CpuSingleton.
                CpuName = mockData.CpuName ?? UiText.Get("UnknownCpu");
                SmuVersion = mockData.SmuVersion ?? UiText.Get("Unknown");
                TotalCapacity = mockData.TotalCapacity;
                CodeName = mockData.CpuInfo.codeName;
                CpuFamily = mockData.CpuInfo.family;
                PowerTable = mockData.PowerTable;
                MemoryFrequencyString = $"{(PowerTable.MCLK * 2)} MT/s";
            }
            else
            {
                CpuName = VendorUtils.GetCpuNameString(CpuSingleton.Instance.systemInfo);
                SmuVersion = CpuSingleton.Instance?.systemInfo?.SmuVersion.ToString() ?? UiText.Get("Unknown");
                TotalCapacity = CpuSingleton.Instance.GetMemoryConfig()?.TotalCapacity;
                CodeName = CpuSingleton.Instance.info.codeName;
                CpuFamily = CpuSingleton.Instance.info.family;
                PowerTable = CpuSingleton.Instance?.powerTable;
            }

            // All DIMMs window: show own module capacity instead of the whole kit's total.
            if (capacityOverride != null)
                TotalCapacity = capacityOverride;

            MemoryType = memoryType;

            // APOB - either the mock report's own instance, or the live one
            Apob apob = mockData != null ? mockData.Apob : CpuSingleton.Instance.info.apob;
            if (apob != null && apob.IsValid)
            {
                ApobMainData = apob.Data;
                ApobExtendedData = apob.ExtendedData;
                CcdlData = apob.CcdlData;
                ApobData = new ApobDataView(ApobMainData, ApobExtendedData, apob.ExtendedDataPerPstate);
            }

            AgesaVersion = mockData != null ? (mockData.AgesaVersion ?? agesaVersion) : agesaVersion;

            WMIPresent = mockData == null &&
                         ((!compatMode && memoryType == MemType.DDR4) || memoryType == MemType.LPDDR4);

            IsMotherboardLogoVisible = motherboardLogoName != null;
            MotherboardLogoTooltip = motherboardLogoName != null
                ? UiText.Format("VisitMotherboardPage", (mockData != null ? mockData.MbName : CpuSingleton.Instance.systemInfo?.MbName))
                : string.Empty;

            if (memoryType == MemType.DDR5 || memoryType == MemType.LPDDR5)
            {
                if (pmicData != null && pmicData.IsValid)
                {
                    PmicData = pmicData;
                }
                else
                {
                    // Fall back to the AOD table's programmed rails when the PMIC can't be read - live
                    // over SMBus, or from a report without SPD dumps.
                    var aodData = AodData;
                    if (aodData != null)
                    {
                        SwaAdcV = aodData?.MemVddio != null ? aodData.MemVddio.RawValue / 1000.0f : 0;
                        SwbAdcV = aodData?.MemVddq != null ? aodData.MemVddq.RawValue / 1000.0f : 0;
                        VppAdcV = aodData?.MemVpp != null ? aodData.MemVpp.RawValue / 1000.0f : 0;
                    }
                }
            }

            // ECC: not captured by the debug report today, so left at its default (false) for mock data
            ECC = mockData == null && SystemInfo.SMBios.MemoryDevices.Any(d => d.HasEcc);

            // Live or mock - RefreshSensors picks the sources each can offer.
            RefreshSensors();
        }

        private static readonly string[] ApuVddioSensorNames = { "CPU VDDIO", "VDIMM", "VDDIO", "CPU VDDIO Memory" };
        private static readonly string[] VsocSensorNames = { "CPU NB/SoC", "Vcore SoC", "VSOC", "VDDCR_SOC", "CPU SoC", "Northbridge/SoC" };
        private static readonly string[] VmiscSensorNames = { "CPU MISC", "VMISC", "Vcore Misc", "VDD Misc" };

        private bool _sensorsDetected;
        private Sensor _apuVddioSensor;
        private Sensor _vsocSensor;
        private Sensor _vmiscSensor;

        // SuperIO sensors: replayed from the debug report's register dumps in a mock window, live otherwise.
        private IEnumerable<SensorGroup> SensorGroups =>
            mockData != null ? mockData.SensorGroups : CpuSingleton.Instance?.systemInfo?.SensorGroups;

        // Locates the relevant sensors once and caches them so subsequent refreshes don't need to search by name again.
        private void DetectSensors()
        {
            // Only the SuperIO groups: the SVI3 group is the power table, offered as its own source.
            var sensors = SensorGroups?
                .Where(g => g.HardwareType == HardwareType.SuperIO)
                .SelectMany(g => g.Sensors)
                .ToList();

            _apuVddioSensor = sensors?.FirstOrDefault(s => ApuVddioSensorNames.Contains(s.Name, StringComparer.OrdinalIgnoreCase));
            _vsocSensor = sensors?.FirstOrDefault(s => VsocSensorNames.Contains(s.Name, StringComparer.OrdinalIgnoreCase));
            _vmiscSensor = sensors?.FirstOrDefault(s => VmiscSensorNames.Contains(s.Name, StringComparer.OrdinalIgnoreCase));

            _sensorsDetected = true;
        }

        public bool IsVoltageSourceSelectionSupported => MemoryType == MemType.DDR5 || MemoryType == MemType.LPDDR5;

        public IReadOnlyList<VoltageSensorSource> GetAvailableVoltageSources(VoltageRail rail)
        {
            if (!_sensorsDetected)
                DetectSensors();

            var sources = new List<VoltageSensorSource>() { VoltageSensorSource.Auto };

            if (rail == VoltageRail.Vmisc && !IsVmiscSupported)
                return sources;

            if ((rail == VoltageRail.Vsoc && PowerTable?.VDDCR_SOC > 0) ||
                (rail == VoltageRail.Vmisc && PowerTable?.VDD_MISC > 0))
            {
                sources.Add(VoltageSensorSource.Svi3);
            }

            if ((rail == VoltageRail.Vsoc && _vsocSensor != null) ||
                (rail == VoltageRail.Vddio && _apuVddioSensor != null) ||
                (rail == VoltageRail.Vmisc && _vmiscSensor != null))
            {
                sources.Add(VoltageSensorSource.SuperIo);
            }

            if (rail == VoltageRail.Vddio && AodData?.ApuVddio != null)
            {
                sources.Add(VoltageSensorSource.Aod);
            }

            return sources;
        }

        /// <summary>
        /// Gets the default sensor source for a specific voltage rail.
        /// Returns the preferred source when the user has not explicitly selected one.
        /// </summary>
        private VoltageSensorSource GetDefaultSourceForRail(VoltageRail rail)
        {
            switch (rail)
            {
                case VoltageRail.Vsoc:
                    return VoltageSensorSource.Svi3;
                case VoltageRail.Vddio:
                    return VoltageSensorSource.SuperIo;
                case VoltageRail.Vmisc:
                    return VoltageSensorSource.Svi3;
                default:
                    return VoltageSensorSource.Svi3;
            }
        }

        private VoltageSensorSource GetSelectedVoltageSource(VoltageRail rail)
        {
            var availableSources = GetAvailableVoltageSources(rail);
            VoltageSensorSource selectedSource;
            switch (rail)
            {
                case VoltageRail.Vsoc:
                    selectedSource = Settings.VsocSensorSource;
                    break;
                case VoltageRail.Vddio:
                    selectedSource = Settings.VddioSensorSource;
                    break;
                default:
                    selectedSource = Settings.VmiscSensorSource;
                    break;
            }

            // If the selected source is Default, resolve it to the rail-specific default
            if (selectedSource == VoltageSensorSource.Auto || !IsVoltageSourceSelectionSupported)
            {
                selectedSource = GetDefaultSourceForRail(rail);
            }

            return availableSources.Contains(selectedSource) ? selectedSource : availableSources.FirstOrDefault();
        }

        // Reads a single source for one rail. Returns 0 when that source has nothing to report right now.
        private float ReadVoltageFrom(VoltageRail rail, VoltageSensorSource source)
        {
            switch (source)
            {
                case VoltageSensorSource.SuperIo:
                    switch (rail)
                    {
                        case VoltageRail.Vsoc:
                            return _vsocSensor?.Value ?? 0;
                        case VoltageRail.Vddio:
                            return _apuVddioSensor?.Value ?? 0;
                        default:
                            return _vmiscSensor?.Value ?? 0;
                    }
                case VoltageSensorSource.Svi3:
                    switch (rail)
                    {
                        case VoltageRail.Vsoc:
                            return PowerTable?.VDDCR_SOC ?? 0;
                        case VoltageRail.Vmisc:
                            return PowerTable?.VDD_MISC ?? 0;
                        default:
                            return 0;
                    }
                case VoltageSensorSource.Aod:
                    if (rail != VoltageRail.Vddio)
                        return 0;

                    var aodData = AodData;
                    return aodData?.ApuVddio == null ? 0 : aodData.ApuVddio.RawValue / 1000.0f;
                default:
                    return 0;
            }
        }

        // Reads the selected source, falling back to the other available ones. usedSource is the one
        // that produced the value, or null when none had a reading.
        private float ReadVoltage(VoltageRail rail, out VoltageSensorSource? usedSource)
        {
            usedSource = null;

            var availableSources = GetAvailableVoltageSources(rail);
            if (availableSources.Count == 0)
                return 0;

            var selectedSource = GetSelectedVoltageSource(rail);
            float value = ReadVoltageFrom(rail, selectedSource);
            if (IsValidReading(rail, selectedSource, value))
            {
                usedSource = selectedSource;
                return value;
            }

            foreach (var source in availableSources)
            {
                if (source == selectedSource)
                    continue;

                value = ReadVoltageFrom(rail, source);
                if (IsValidReading(rail, source, value))
                {
                    usedSource = source;
                    return value;
                }
            }

            return 0;
        }

        private const float MinSuperIoVddio = 1.08f;
        private const float MaxSuperIoVddio = 1.65f;
        private const float MaxSuperIoAodVddioDelta = 0.2f;

        // SuperIO VDDIO readings outside the plausible range, or too far from the AOD VDDIO, are ignored
        // (so AOD is used instead), unless the user explicitly selected SuperIO as the VDDIO source.
        // Still unsure about the best reasonable min/max range
        private bool IsValidReading(VoltageRail rail, VoltageSensorSource source, float value)
        {
            if (value <= 0)
                return false;

            if (rail == VoltageRail.Vddio && source == VoltageSensorSource.SuperIo)
            {
                bool sioForced = IsVoltageSourceSelectionSupported && Settings.VddioSensorSource == VoltageSensorSource.SuperIo;
                if (sioForced)
                    return true;

                if (value < MinSuperIoVddio || value > MaxSuperIoVddio)
                    return false;

                // Only an AOD value that is set and plausible itself is used to judge the SuperIO reading
                float aodVddio = ReadVoltageFrom(VoltageRail.Vddio, VoltageSensorSource.Aod);
                if (aodVddio >= MinSuperIoVddio && aodVddio <= MaxSuperIoVddio &&
                    Math.Abs(value - aodVddio) > MaxSuperIoAodVddioDelta)
                {
                    return false;
                }
            }

            return true;
        }

        private static string VoltageLabel(string name, string plainLabel, VoltageSensorSource? source)
        {
            if (!source.HasValue)
                return plainLabel;

            switch (source.Value)
            {
                case VoltageSensorSource.SuperIo: return name + " (SIO)";
                case VoltageSensorSource.Svi3: return name + " (SVI3)";
                case VoltageSensorSource.Aod: return name + " (AOD)";
                default: return plainLabel;
            }
        }

        // The memory controller runs at MCLK or at half of it, any other reading is not a ratio it has.
        // Compared within half a percent, the clocks come out of the power table as measured values.
        private static string UclkRatioLabel(float uclk, float mclk)
        {
            if (uclk <= 0 || mclk <= 0)
                return "UCLK";

            float ratio = uclk / mclk;

            if (Math.Abs(ratio - 1.0f) < 0.005f)
                return "UCLK [1:1]";

            if (Math.Abs(ratio - 0.5f) < 0.005f)
                return "UCLK [1:2]";

            return "UCLK";
        }

        // Call after CpuSingleton.Instance.systemInfo.UpdateSensors() to refresh the live sensor readings.
        public void RefreshSensors()
        {
            // A mock window's sources are the ones the report rebuilds: its SuperIO dump, power table
            // (SMU) and AOD table. Their values are the captured ones, so refreshing them is harmless.
            if (!_sensorsDetected)
                DetectSensors();

            VoltageSensorSource? source;

            ApuVddio = ReadVoltage(VoltageRail.Vddio, out source);
            VddioLabel = VoltageLabel("VDDIO", "CPU VDDIO", source);

            Vsoc = ReadVoltage(VoltageRail.Vsoc, out source);
            VsocLabel = VoltageLabel("VSOC", "VSOC", source);

            Vmisc = ReadVoltage(VoltageRail.Vmisc, out source);
            VmiscLabel = VoltageLabel("MISC", "VDD MISC", source);

            RefreshUclkLabel();
        }

        // Also called on its own when the Tools item is switched, the clocks it needs are already read
        public void RefreshUclkLabel()
        {
            UclkLabel = Settings.ShowUclkRatio ? UclkRatioLabel(PowerTable?.UCLK ?? 0, PowerTable?.MCLK ?? 0) : "UCLK";
        }
    }
}