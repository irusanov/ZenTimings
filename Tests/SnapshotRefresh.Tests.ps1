# Windows PowerShell 5.1, no hardware or driver. Run against the built Windows application.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$ReleaseDir = [IO.Path]::GetFullPath($ReleaseDir)
[void][Reflection.Assembly]::LoadFrom((Join-Path $ReleaseDir 'ZenStates-Core.dll'))
$app = [Reflection.Assembly]::LoadFrom((Join-Path $ReleaseDir 'ZenTimings.exe'))
function Require($condition, $message) { if (!$condition) { throw $message } }
function JsonStamp($stamp) { [ZenTimings.Export.SnapshotWriter]::ToJson($stamp.ToSnapshot()) | ConvertFrom-Json }

$instant = [DateTimeOffset]::Parse('2023-11-15T09:13:20.456+11:00', [Globalization.CultureInfo]::InvariantCulture)
$known = JsonStamp ([ZenTimings.Export.RefreshStamp]::new('test', 42, $instant))
Require ($known.completed_at_unix_ms -eq 1700000000456) 'Use UTC Unix milliseconds, independently of local offset'

# Skip WPF startup and hardware entirely. With the exporter disabled the worker only publishes its stamp.
$type = $app.GetType('ZenTimings.MainWindow', $true)
$window = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$type.GetField('refreshInstanceId', $instance).SetValue($window, 'test-instance')
$settings = [ZenTimings.Settings.ExportSettings]::Instance
$settings.LiveSnapshotEnabled = $false
$publish = $type.GetMethod('PublishCompletedRefresh', $instance)
$last = $type.GetField('lastRefresh', $instance)
Require ($null -eq $last.GetValue($window)) 'No completed hardware pass at startup'

$publish.Invoke($window, $null)
$first = $last.GetValue($window)
$a = JsonStamp $first
$b = JsonStamp $first
Require ($a.instance_id -eq 'test-instance' -and $a.sequence -eq 1) 'First completed pass'
Require ($b.completed_at_unix_ms -eq $a.completed_at_unix_ms -and $b.sequence -eq $a.sequence) 'Repeated serialization preserves the stamp'
$publish.Invoke($window, $null)
$c = JsonStamp ($last.GetValue($window))
Require ($c.sequence -eq 2 -and $c.instance_id -eq $a.instance_id) 'Next completed pass'
Require ((JsonStamp $first).sequence -eq 1) 'Earlier snapshots retain their own stamp'
'Snapshot refresh checks passed.'
