# Windows PowerShell 5.1. Run on an STA thread after building the WPF Release target.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$release = (Resolve-Path $ReleaseDir).Path
$null = [Reflection.Assembly]::LoadFrom((Join-Path $release 'ZenStates-Core.dll'))
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $release 'ZenTimings.exe'))
$appType = $assembly.GetType('ZenTimings.App', $true)
$static = [Reflection.BindingFlags]'Static,Public,NonPublic'
function Require($condition, $message) { if (!$condition) { throw $message } }

$configure = $appType.GetMethod('ConfigureSnapshotPipe', $static)
$enabled = $appType.GetProperty('SnapshotPipeEnabled', $static)
foreach ($switch in @('', '--snapshot-pipe', '--SNAPSHOT-PIPE=ON', '--snapshot-pipe=off')) {
    $arguments = [string[]]@($switch | Where-Object { $_ })
    Require ($configure.Invoke($null, (, $arguments))) "Parse $switch"
    Require ($enabled.GetValue($null) -eq ($switch -in @('--snapshot-pipe', '--snapshot-pipe=on'))) "Pipe $switch"
}
$arguments = [string[]]@('--snapshot-pipe', '--snapshot-file=on', '--snapshot-pipe=off')
Require ($configure.Invoke($null, (, $arguments))) 'Repeated switch'
Require (!$enabled.GetValue($null)) 'Last pipe switch should win'
foreach ($invalid in @('--snapshot-pipe=', '--snapshot-pipe=maybe')) {
    Require (!$configure.Invoke($null, (, [string[]]@($invalid)))) "Invalid switch $invalid"
}
'Snapshot pipe launch checks passed.'
