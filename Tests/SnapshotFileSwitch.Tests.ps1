# Windows PowerShell 5.1. Run on an STA thread after building the WPF Release target.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$release = (Resolve-Path $ReleaseDir).Path
$null = [Reflection.Assembly]::LoadFrom((Join-Path $release 'ZenStates-Core.dll'))
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $release 'ZenTimings.exe'))
$appType = $assembly.GetType('ZenTimings.App', $true)
$static = [Reflection.BindingFlags]'Static,Public,NonPublic'
function Require($condition, $message) { if (!$condition) { throw $message } }

$configure = $appType.GetMethod('ConfigureSnapshotFile', $static)
$live = $assembly.GetType('ZenTimings.Export.LiveSnapshot', $true)
$settings = [ZenTimings.Settings.ExportSettings]::Instance
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$windowType = $assembly.GetType('ZenTimings.MainWindow', $true)
$window = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($windowType)
$timer = [Windows.Threading.DispatcherTimer]::new()
$refreshSettings = [ZenTimings.Settings.AppSettings].GetMethod('CreateDefaults', $static).Invoke($null, $null)
$windowType.GetField('settings', $instance).SetValue($window, $refreshSettings)
$windowType.GetField('PowerCfgTimer', $instance).SetValue($window, $timer)

foreach ($saved in @($false, $true)) {
    $settings.LiveSnapshotEnabled = $saved
    foreach ($switch in @('', '--snapshot-file', '--SNAPSHOT-FILE=ON', '--snapshot-file=off')) {
        $arguments = [string[]]@($switch | Where-Object { $_ })
        Require ($configure.Invoke($null, (, $arguments))) "Parse $switch"
        $forced = $switch -in @('--snapshot-file', '--snapshot-file=on')
        $enabled = if ($switch) { $forced } else { $saved }
        Require ($live.GetProperty('Enabled', $static).GetValue($null) -eq $enabled) "File $switch, saved $saved"
        Require ($settings.LiveSnapshotEnabled -eq $saved) 'Saved checkbox changed'

        foreach ($advanced in @($true, $false)) {
            $windowType.GetField('hardwareRefreshAvailable', $instance).SetValue($window, $advanced)
            $windowType.GetMethod('SetGuiRefresh', $instance).Invoke($window, (, $false))
            Require ($timer.IsEnabled -eq ($advanced -and $forced)) "Refresh timer, $switch, advanced $advanced"
        }
        if ($switch -eq '--snapshot-file=off') {
            Require (!$live.GetMethod('WriteNow', $static).Invoke($null, (, $null))) 'Forced off allowed a file write'
        }
    }
}
$arguments = [string[]]@('--snapshot-file=off', '--snapshot-file', '--snapshot-pipe=off')
Require ($configure.Invoke($null, (, $arguments))) 'Repeated switch'
Require ($live.GetProperty('Enabled', $static).GetValue($null)) 'Last file switch should win'
foreach ($invalid in @('--snapshot-file=', '--snapshot-file=maybe')) {
    Require (!$configure.Invoke($null, (, [string[]]@($invalid)))) "Invalid switch $invalid"
}
$timer.Stop()
'Live Snapshot launch checks passed.'
