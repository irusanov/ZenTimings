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
$provider = $appType.GetProperty('IsSnapshotProviderLaunch', $static)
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
        Require ($provider.GetValue($null) -eq $forced) "Provider launch for $switch, saved $saved"
        $enabled = if ($switch) { $forced } else { $saved }
        Require ($live.GetProperty('Enabled', $static).GetValue($null) -eq $enabled) "File $switch, saved $saved"
        Require ($settings.LiveSnapshotEnabled -eq $saved) 'Saved checkbox changed'

        foreach ($advanced in @($true, $false)) {
            $windowType.GetField('hardwareRefreshAvailable', $instance).SetValue($window, $advanced)
            $windowType.GetMethod('SetGuiRefresh', $instance).Invoke($window, (, $false))
            Require ($timer.IsEnabled -eq ($advanced -and $enabled)) "Refresh timer, $switch, advanced $advanced"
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
$parseArgs = [string[]]@('--snapshot-file=on', '--refresh-interval-ms=1750', '--snapshot-interval-ms=0')
Require ($configure.Invoke($null, (, $parseArgs))) 'Parse per-refresh cadence'
$settings.LiveSnapshotIntervalMs = 5000
$settings.LiveSnapshotEnabled = $false
$windowType.GetField('hardwareRefreshAvailable', $instance).SetValue($window, $true)
$windowType.GetMethod('SetGuiRefresh', $instance).Invoke($window, (, $false))
Require ($timer.Interval.TotalMilliseconds -eq 1750) 'Launch cadence did not reach the hardware timer'
$writeInterval = $appType.GetProperty('SnapshotWriteInterval', $static)
Require ($writeInterval.GetValue($null) -eq 0) 'Per-refresh export was throttled'
Require ([Diagnostics.FileVersionInfo]::GetVersionInfo($assembly.Location).Comments.Split() -contains 'ZenTimings.SnapshotCadence/1') 'Missing version-resource marker'
$applyFile = $appType.GetMethod('ApplySnapshotFile', $static)
$applyFile.Invoke($null, @($true, 0))
Require (!$settings.LiveSnapshotEnabled -and $settings.LiveSnapshotIntervalMs -eq 5000) 'Opening the dialog must preserve saved preferences'
$applyFile.Invoke($null, @($false, 1300))
Require ($provider.GetValue($null)) 'Changing file export in the GUI keeps the original launch mode'
# Both automatic startup paths must return before touching the network or showing a dialog.
$updaterType = $assembly.GetType('ZenTimings.Updater', $true)
$updater = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($updaterType)
$manual = $updaterType.GetField('manual', $static)
$manual.SetValue($null, $true)
$updater.CheckForUpdate($false, $false)
$updater.CheckForUpdate($false, $true)
Require ($manual.GetValue($null)) 'An automatic update check ran during provider startup'
$windowType.GetMethod('ShowChangelog', $instance).Invoke($window, @())
Require (!$refreshSettings.NotifiedChangelog) 'Provider startup acknowledged the release notes'
Require (!$live.GetProperty('Enabled', $static).GetValue($null) -and $writeInterval.GetValue($null) -eq 1300) 'Dialog cannot edit the launch override'
foreach ($bad in @('--refresh-interval-ms=0', '--refresh-interval-ms=60001', '--snapshot-interval-ms=999', '--snapshot-interval-ms=abc')) {
    Require (!$configure.Invoke($null, (, [string[]]@($bad)))) "Accepted invalid interval $bad"
}
$configure.Invoke($null, (, [string[]]@('--snapshot-file=off'))) | Out-Null
$applyFile.Invoke($null, @($true, 0))
$windowType.GetMethod('SetGuiRefresh', $instance).Invoke($window, (, $false))
Require $timer.IsEnabled 'Re-enabling file export must resume refresh with GUI auto refresh off'
$timer.Stop()
'Live Snapshot launch checks passed.'
