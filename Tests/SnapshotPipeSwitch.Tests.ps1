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
$providerLaunch = $appType.GetProperty('IsSnapshotProviderLaunch', $static)
$settings = $assembly.GetType('ZenTimings.Settings.ExportSettings', $true)::Instance
$settings.LiveSnapshotPipeEnabled = $false
foreach ($switch in @('', '--snapshot-pipe', '--SNAPSHOT-PIPE=ON', '--snapshot-pipe=off')) {
    $arguments = [string[]]@($switch | Where-Object { $_ })
    Require ($configure.Invoke($null, (, $arguments))) "Parse $switch"
    Require ($enabled.GetValue($null) -eq ($switch -in @('--snapshot-pipe', '--snapshot-pipe=on'))) "Pipe $switch"
    Require ($providerLaunch.GetValue($null) -eq ($switch -in @('--snapshot-pipe', '--snapshot-pipe=on'))) "Provider launch $switch"
}
$arguments = [string[]]@('--snapshot-pipe', '--snapshot-file=on', '--snapshot-pipe=off')
Require ($configure.Invoke($null, (, $arguments))) 'Repeated switch'
Require (!$enabled.GetValue($null)) 'Last pipe switch should win'
Require (!$providerLaunch.GetValue($null)) 'An explicitly disabled pipe keeps ordinary startup prompts'
foreach ($invalid in @('--snapshot-pipe=', '--snapshot-pipe=maybe')) {
    Require (!$configure.Invoke($null, (, [string[]]@($invalid)))) "Invalid switch $invalid"
}
$apply = $appType.GetMethod('ApplySnapshotPipe', $static)
Require ($configure.Invoke($null, (, [string[]]@('--snapshot-pipe')))) 'Enable for this launch'
$apply.Invoke($null, @($true))
Require (!$settings.LiveSnapshotPipeEnabled) 'Confirming unchanged launch choice must keep the saved value'
$apply.Invoke($null, @($false))
Require (!$enabled.GetValue($null)) 'Turn the pipe off while running'
Require ($providerLaunch.GetValue($null)) 'Changing outputs must not change how this instance was launched'

# Both startup callers use CheckForUpdate. ShowChangelog also returns before accessing the window's settings or constructing any UI.
$updater = $assembly.CreateInstance('ZenTimings.Updater')
$updaterType = $updater.GetType()
$manualFlag = $updaterType.GetField('manual', $static)
$manualFlag.SetValue($null, $true)
$updater.CheckForUpdate($false, $false)
$updater.CheckForUpdate($false, $true)
Require ($manualFlag.GetValue($null)) 'Automatic checks must return before starting either update path'
$windowType = $assembly.GetType('ZenTimings.MainWindow', $true)
$window = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($windowType)
[GC]::SuppressFinalize($window)
$windowType.GetMethod('ShowChangelog', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($window, @())
$apply.Invoke($null, @($true))
Require ($settings.LiveSnapshotPipeEnabled) 'Explicit edit must update the saved preference'
Require ($configure.Invoke($null, (, [string[]]@()))) 'Launch with no argument'
Require ($enabled.GetValue($null)) 'Omission uses the saved choice'
Require (!$providerLaunch.GetValue($null)) 'A saved pipe preference keeps ordinary startup prompts'
$settings.LiveSnapshotPipeEnabled = $false
'Snapshot pipe launch checks passed.'
