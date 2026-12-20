# Windows PowerShell 5.1. Run after building the WPF Release target. Uses no hardware or driver.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$ReleaseDir = [IO.Path]::GetFullPath($ReleaseDir)
$core = [Reflection.Assembly]::LoadFrom((Join-Path $ReleaseDir 'ZenStates-Core.dll'))
$app = [Reflection.Assembly]::LoadFrom((Join-Path $ReleaseDir 'ZenTimings.exe'))
$builder = $app.GetType('ZenTimings.Export.SnapshotBuilder', $true)
$static = [Reflection.BindingFlags]'Static,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
function Require($condition, $message) { if (!$condition) { throw $message } }
function Json($tree) { [ZenTimings.Export.SnapshotWriter]::ToJson($tree) | ConvertFrom-Json }
function Resistance([string]$type, [int]$code) {
    $value = [Activator]::CreateInstance($core.GetType("ZenStates.Core.Common.$type", $true), [object[]]@($code))
    Json ($builder.GetMethod('Ddr4Resistance', $static).Invoke($null, [object[]]@($value)))
}
$odt = Resistance Ddr4ProcOdt 56
Require ($odt.raw -eq 56 -and $odt.ohms -eq 40 -and $odt.text -eq '40.0 Ω') 'ProcODT encoding'
$rtt = Resistance Ddr4Rtt 7
Require ($rtt.text -eq 'RZQ/7 (34)' -and [Math]::Abs($rtt.ohms - 240.0/7) -lt 0.000001) 'RTT nominal ohms'
Require ((Resistance Ddr4Rtt 1).ohms -eq 60) 'The raw code is not the RZQ divisor'
Require ((Resistance Ddr4DrvStren 7).ohms -eq 30) 'Drive strength'
foreach ($test in @(@('Ddr4Rtt',0), @('Ddr4RttWr',3), @('Ddr4ProcOdt',4))) {
    $r = Resistance $test[0] $test[1]
    Require ($null -eq $r.ohms -and $r.raw -eq $test[1]) "Non-numeric encoding $test"
}

# Use different setup values in the global WMI table and each APOB channel to detect source substitution or swapped keys.
$setupKeys = @('AddrCmdSetup', 'CsOdtSetup', 'CkeSetup')
$bios = [ZenTimings.Common.BiosMemController+Resistances]::new()
$bios.ProcODT = 56
$bios.RttNom = 7
$bios.RttWr = 4
$bios.RttPark = 4
$bios.ClkDrvStren = 0
$bios.AddrCmdDrvStren = 1
$bios.CsOdtCmdDrvStren = 15
$bios.CkeDrvStren = 31
$bios.MemVddio = 1450
$bios.MemVtt = 725
$bios.MemVpp = 0
$bios.AddrCmdSetup = 0
$bios.CsOdtSetup = 34
$bios.CkeSetup = 255
$controllerSource = [ZenTimings.Export.SnapshotSource]::new()
$controllerSource.BiosMemConfig = $bios
$controllerBuilder = $builder.GetConstructors($instance)[0].Invoke([object[]]@($controllerSource, $null))
$controllerSection = $builder.GetMethod('BuildBiosController', $instance)
$channelType = [ZenStates.Core.Hardware.Apob.ApobDdr4ChannelConfig]
$channelList = [Collections.Generic.List[ZenStates.Core.Hardware.Apob.ApobDdr4ChannelConfig]]::new()
foreach ($values in @(@(0, 32, 1, 0), @(2, 63, 96, 128))) {
    $channel = [Activator]::CreateInstance($channelType)
    $channelType.GetProperty('Channel').SetValue($channel, [int]$values[0])
    $channelType.GetProperty('IsPopulated').SetValue($channel, $true)
    for ($i = 0; $i -lt $setupKeys.Count; $i++) {
        $setup = [ZenStates.Core.Common.Ddr4Setup]::new($values[$i + 1])
        $channelType.GetProperty($setupKeys[$i]).SetValue($channel, $setup)
    }
    if ($values[0] -eq 0) {
        $channelType.GetProperty('RttNom').SetValue($channel, [ZenStates.Core.Common.Ddr4Rtt]::new(0))
        $channelType.GetProperty('ProcOdt').SetValue($channel, [ZenStates.Core.Common.Ddr4ProcOdt]::new(4))
    }
    $channelList.Add($channel)
}
$channelList.Add([Activator]::CreateInstance($channelType))
$controller = Json ($controllerSection.Invoke($controllerBuilder, (, $channelList)))
function CheckSetup($record, [int[]]$raw, [string[]]$text) {
    for ($i = 0; $i -lt $setupKeys.Count; $i++) {
        $value = $record.($setupKeys[$i])
        Require ($null -ne $value.raw -and $value.raw -eq $raw[$i] -and $value.text -ceq $text[$i]) "Setup $($setupKeys[$i])"
        Require ($null -eq $value.PSObject.Properties['ohms']) 'A setup code has no resistance unit'
    }
}
foreach ($field in $bios.GetType().GetFields()) {
    Require ($null -ne $controller.PSObject.Properties[$field.Name] -and $controller.($field.Name) -eq $field.GetValue($bios)) "Preserve raw WMI $($field.Name)"
}
$expectedOhms = @{ ProcODT=40; RttNom=240/7; RttWr=80; RttPark=240; ClkDrvStren=120; AddrCmdDrvStren=60; CsOdtCmdDrvStren=24; CkeDrvStren=20 }
foreach ($name in $expectedOhms.Keys) {
    $value = $controller.decoded.$name
    Require ($value.raw -eq $bios.$name -and [Math]::Abs($value.ohms - $expectedOhms[$name]) -lt 0.000001) "WMI impedance $name"
}
CheckSetup $controller.decoded @(0, 34, 255) @('0', '34 (1/2)', '255 (7/31)')
Require (($controller.apob_per_channel.channel -join ',') -eq '0,2') 'Only populated APOB channels'
CheckSetup $controller.apob_per_channel[0].decoded @(32, 1, 0) @('32 (1/0)', '1 (0/1)', '0')
CheckSetup $controller.apob_per_channel[1].decoded @(63, 96, 128) @('63 (1/31)', '96 (3/0)', '128 (4/0)')
$first = $controller.apob_per_channel[0].decoded
Require ($first.RttNom.raw -eq 0 -and $first.RttNom.text -eq 'Disabled' -and $null -eq $first.RttNom.ohms) 'Explicitly disabled RTT'
Require ($first.ProcODT.raw -eq 4 -and $first.ProcODT.text -eq 'N/A' -and $null -eq $first.ProcODT.ohms) 'Unknown proc ODT'
Require ($null -eq $controller.apob_per_channel[1].decoded.ProcODT) 'Absent source field'
$bios.ProcODT = 0
$controllerSource.BiosMemConfig = $bios
$controller = Json ($controllerSection.Invoke($controllerBuilder, (, $channelList)))
Require ($null -eq $controller.PSObject.Properties['decoded'] -and $controller.apob_per_channel.Count -eq 2) 'Unavailable WMI leaves APOB intact'
$controllerSource.BiosMemConfig = $null
$controller = Json ($controllerSection.Invoke($controllerBuilder, (, $channelList)))
Require ($null -eq $controller.PSObject.Properties['ProcODT'] -and $controller.apob_per_channel.Count -eq 2) 'APOB survives absent WMI table'
Require ($null -eq $controllerSection.Invoke($controllerBuilder, (, $null))) 'Neither source available'

'DDR4 controller export checks passed.'
