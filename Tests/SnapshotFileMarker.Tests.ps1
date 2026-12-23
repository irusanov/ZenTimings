# Windows PowerShell 5.1. Exercise the marker using only the current process, with no window or hardware.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$app = [Reflection.Assembly]::LoadFrom((Join-Path $ReleaseDir 'ZenTimings.exe'))
$live = $app.GetType('ZenTimings.Export.LiveSnapshot', $true)
$advertise = $live.GetMethod('AdvertiseFile', [Reflection.BindingFlags]'Static,NonPublic')
$name = 'Global\ZenTimings.LiveSnapshot.File.' + $PID
try {
    $advertise.Invoke($null, @($true))
    $marker = [Threading.Mutex]::OpenExisting($name, [Security.AccessControl.MutexRights]::Synchronize)
    $marker.Dispose()
} finally {
    $advertise.Invoke($null, @($false))
}
$marker = $null
if ([Threading.Mutex]::TryOpenExisting($name, [ref]$marker)) {
    $marker.Dispose()
    throw 'Discovery marker survived after file export stopped'
}
'File exporter marker opened with Synchronize access and closed when disabled.'
