# Windows PowerShell 5.1, STA. Build snapshots from synthetic cached inventories without initializing hardware.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$dir = [IO.Path]::GetFullPath($ReleaseDir)
$core = [Reflection.Assembly]::LoadFrom((Join-Path $dir 'ZenStates-Core.dll'))
$app = [Reflection.Assembly]::LoadFrom((Join-Path $dir 'ZenTimings.exe'))
$instance = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$static = [Reflection.BindingFlags]'NonPublic,Static'
function Cached([type]$type) {
    $item = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
    [GC]::SuppressFinalize($item)
    return ,$item
}
function Require($condition, $message) { if (!$condition) { throw $message } }
function Device([string]$serial, [string]$locator, [uint32]$size = 16384) {
    $device = Cached ([ZenStates.Core.OHWM.MemoryDevice])
    $device.GetType().GetField('<Size>k__BackingField', $instance).SetValue($device, $size)
    $device.GetType().GetField('<SerialNumber>k__BackingField', $instance).SetValue($device, $serial)
    $device.GetType().GetField('<DeviceLocator>k__BackingField', $instance).SetValue($device, $locator)
    return $device
}
$smbios = Cached ([ZenStates.Core.OHWM.SMBios])
$core.GetType('ZenStates.Core.Hardware.SMBiosSingleton').GetField('instance', $static).SetValue($null, $smbios)
function Inventory([ZenStates.Core.OHWM.MemoryDevice[]]$devices) {
    $smbios.GetType().GetField('<MemoryDevices>k__BackingField', $instance).SetValue($smbios, $devices)
}
$cpu = Cached ([ZenStates.Core.Cpu])
$app.GetType('ZenTimings.Common.CpuSingleton').GetField('instance', $static).SetValue($null, $cpu)
$settings = $app.GetType('ZenTimings.Settings.AppSettings')
$settings.GetField('_instance', $static).SetValue($null, (Cached $settings))
$memory = Cached ([ZenStates.Core.Hardware.DRAM.MemoryConfig])
$cpu.GetType().GetField('memoryConfig').SetValue($cpu, $memory)
$modules = [Collections.Generic.List[ZenStates.Core.Hardware.DRAM.MemoryModule]]::new()
foreach ($slot in 'A1','B1') {
    $module = [ZenStates.Core.Hardware.DRAM.MemoryModule]::new()
    $module.Slot = $slot
    $modules.Add($module)
}
$memory.GetType().GetProperty('Modules').SetValue($memory, $modules)
$options = [ZenTimings.Export.SnapshotOptions]::new()
$options.Sections = 'Spd,DimmTelemetry'
$options.IncludeLegend = $false
function Snapshot {
    $tree = [ZenTimings.Export.SnapshotBuilder]::Build([ZenTimings.Export.SnapshotSource]::new(), $options)
    $json = [ZenTimings.Export.SnapshotWriter]::ToJson($tree)
    Require ($json -notmatch '01234567|ABCDEF12') 'Serial numbers leaked into a shareable snapshot'
    $json | ConvertFrom-Json
}
function CheckSlot([string]$expected) {
    $doc = Snapshot
    $row = @($doc.readings.dimm | Where-Object id -eq 'dimm/spd-52')
    $spd = @($doc.static.spd | Where-Object i2c_address_hex -eq '52')
    Require ($row.Count -eq 1 -and $row[0].slot -ceq $expected) "Expected live slot $expected"
    Require ($spd.Count -eq 1 -and $spd[0].slot -ceq $expected) "Expected static SPD slot $expected"
    $temp = if ($kind -eq 'DDR4') { $row[0].dimm_temp_c } else { $row[0].spd_hub_temp_c }
    Require ($temp -eq 37.5) 'Lost the temperature associated with SPD 0x52'
    Require (!$doc.readings.PSObject.Properties['channels']) 'A standalone file repeats discovery'
}
foreach ($kind in 'DDR4','DDR5') {
    $memory.GetType().GetProperty('Type').SetValue($memory, [ZenStates.Core.Hardware.DRAM.MemType]$kind)
    if ($kind -eq 'DDR4') {
        $spd = [Collections.Generic.Dictionary[byte,ZenStates.Core.Hardware.DRAM.DDR4.Spd.Ddr4SpdInfo]]::new()
        $sensor = [ZenStates.Core.Hardware.DRAM.DDR4.Thermal.Ddr4ThermalData]::new()
        $sensor.IsValid = $sensor.TempSensorEnabled = $true
        $sensor.TemperatureMilliC = 37500
        $sensors = [Collections.Generic.Dictionary[byte,ZenStates.Core.Hardware.DRAM.DDR4.Thermal.Ddr4ThermalData]]::new()
        $sensors.Add(0x52,$sensor)
        $memory.GetType().GetProperty('Ddr4ThermalSensors').SetValue($memory, $sensors)
        $info = [ZenStates.Core.Hardware.DRAM.DDR4.Spd.Ddr4SpdInfo]::new()
        $property = 'Ddr4Spd'
    } else {
        $spd = [Collections.Generic.Dictionary[byte,ZenStates.Core.Hardware.DRAM.DDR5.Spd.Ddr5SpdInfo]]::new()
        $info = [ZenStates.Core.Hardware.DRAM.DDR5.Spd.Ddr5SpdInfo]::new()
        $info.ThermalData = [ZenStates.Core.Hardware.DRAM.DDR5.Thermal.Ddr5ThermalData]::new()
        $info.ThermalData.IsValid = $info.ThermalData.TempSensorEnabled = $true
        $info.ThermalData.TemperatureMilliC = 37500
        $property = 'SpdInfo'
    }
    $info.IsValid = $true
    $info.ModuleSerialNumber = 'abcdef12'
    $spd.Add(0x52,$info)
    $memory.GetType().GetProperty($property).SetValue($memory, $spd)
    # The only responding SPD belongs to the second physical socket. Its GUI controller-slot hint is B1.
    Inventory @((Device 'ABCDEF12' '' 0), (Device '01234567' 'DIMMA2'), (Device ' ABCDEF12 ' 'DIMMB2'))
    CheckSlot 'DIMMB2'
    $spd.Add(0x50,$info)
    $memory.GetType().GetProperty($property).SetValue($memory, $spd)
    CheckSlot 'SPD 0x52'
    $spd.Remove(0x50) | Out-Null
    $memory.GetType().GetProperty($property).SetValue($memory, $spd)
    Inventory @((Device 'ABCDEF12' 'DIMMA2'), (Device 'abcdef12' 'DIMMB2'))
    CheckSlot 'SPD 0x52'
    Inventory @((Device '01234567' 'dimmb2'), (Device 'ABCDEF12' 'DIMMB2'))
    CheckSlot 'SPD 0x52'
    foreach ($locator in 'Unknown', 'To be filled by O.E.M.', 'ABCDEF12', '') {
        Inventory @((Device 'ABCDEF12' $locator))
        CheckSlot 'SPD 0x52'
    }
    foreach ($serial in '', '00000000', 'FFFFFFFF', 'Unknown') {
        $info.ModuleSerialNumber = $serial
        Inventory @((Device $serial 'DIMMB2'))
        CheckSlot 'SPD 0x52'
    }
}
# Soldered LPDDR5: the SPD is a firmware copy keyed by the source row ordinal and has no live bus sensor.
$memory.GetType().GetProperty('Type').SetValue($memory, [ZenStates.Core.Hardware.DRAM.MemType]::LPDDR5)
$apob = Cached ([ZenStates.Core.Hardware.Apob.Apob])
$topology = [ZenStates.Core.Hardware.Apob.ApobDimmSpd]::new()
$topology.GetType().GetProperty('Channel').SetValue($topology, 1)
$topology.GetType().GetProperty('Dimm').SetValue($topology, 1)
$rows = [Collections.Generic.List[ZenStates.Core.Hardware.Apob.ApobDimmSpd]]::new()
$rows.Add($topology)
$apob.GetType().GetProperty('DimmSpd').SetValue($apob, $rows)
$cpuInfo = $cpu.info
$cpuInfo.apob = $apob
$cpu.GetType().GetField('info').SetValue($cpu,$cpuInfo)
$info.FromApob = $true
$spd.Clear()
$spd.Add(0,$info)
$memory.GetType().GetProperty('SpdInfo').SetValue($memory, $spd)
$doc = Snapshot
Require ($doc.static.spd[0].slot -eq 'B2' -and $null -eq $doc.static.spd[0].i2c_address_hex) 'APOB topology and absent bus address'
Require ($null -eq $doc.readings.dimm) 'Firmware copy created a live sensor'
'DDR4/DDR5 slot attribution, redaction, address fallbacks and LPDDR5 firmware SPD checks passed.'
