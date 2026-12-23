# Windows PowerShell 5.1, STA. Run against a Release build. No sensors or drivers are opened.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$app = [Reflection.Assembly]::LoadFrom((Join-Path ([IO.Path]::GetFullPath($ReleaseDir)) 'ZenTimings.exe'))
$main = $app.GetType('ZenTimings.MainWindow', $true)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$requestType = $main.GetNestedType('LiveRequest', [Reflection.BindingFlags]'NonPublic')
$requestField = $main.GetField('pipeRequest', $flags)
$handler = $main.GetMethod('HandleSnapshotRequest', $flags)
$window = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($main)
$generation = $main.GetField('pipeGeneration', $flags).GetValue($window)
$instance = [Guid]::NewGuid().ToString()
Add-Type -AssemblyName WindowsBase
[Windows.Threading.DispatcherObject].GetField('_dispatcher', $flags).SetValue($window, [Windows.Threading.Dispatcher]::CurrentDispatcher)
$main.GetField('hardwareRefreshAvailable', $flags).SetValue($window, $true)
$main.GetField('pipeInstance', $flags).SetValue($window, $instance)
$main.GetField('PowerCfgTimer', $flags).SetValue($window, [Windows.Threading.DispatcherTimer]::new())
$settings = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($app.GetType('ZenTimings.Settings.AppSettings'))
$settings.AutoRefreshInterval = 2000
$main.GetField('settings', $flags).SetValue($window, $settings)
function Check($condition, $failure) { if (!$condition) { throw $failure } }
function Ask([string]$command, [int]$listenerGeneration = $generation) { $handler.Invoke($window, @($command, $listenerGeneration)) | ConvertFrom-Json }
function StartSubscription {
    $ack = Ask 'CONFIGURE 2000 dimm,power_table,sensors'
    Check ($ack.capabilities_live -eq $true -and $ack.instance_id -eq $instance -and $ack.interval_ms -eq 2000) 'Discovery advertisement'
    $requestField.GetValue($window)
}
function Publish($session, [long]$sequence, [string[]]$addresses) {
    $modules = [Collections.Generic.List[object]]::new()
    foreach ($address in $addresses) {
        $slot = if ($address -eq '52') { 'DIMMB2' } else { "SPD 0x$address" }
        $modules.Add([ZenTimings.Export.SnapshotObject]::new().Add('id',"dimm/spd-$address").Add('slot',$slot).Add('vdd_mv',1365))
    }
    $chip = [ZenTimings.Export.SnapshotObject]::new().Add('id','hardware/chip/0/Temperature/0').Add('name','Motherboard').Add('group','chip').Add('unit','C').Add('value',35)
    $items = [Collections.Generic.List[object]]::new()
    $items.Add($chip)
    $power = [ZenTimings.Export.SnapshotObject]::new().Add('fclk_mhz',1800).Add('cldo_vddp_v',$null)
    $readings = [ZenTimings.Export.SnapshotObject]::new().Add('dimm',$modules).Add('power_table',$power).Add('sensors',[ZenTimings.Export.SnapshotObject]::new().Add('items',$items))
    $snapshot = [ZenTimings.Export.SnapshotObject]::new().Add('readings',$readings)
    $stamp = [ZenTimings.Export.SnapshotObject]::new().Add('instance_id',$instance).Add('sequence',$sequence).Add('completed_at_unix_ms',(1700000000000L+$sequence))
    $requestType.GetMethod('Publish').Invoke($session, [object[]]@($snapshot,$stamp,$sequence,2000))
}
Check ((Ask 'CAPABILITIES LIVE').error -eq 'configure_first') 'Discovery requires a subscription'
$first = StartSubscription
Check ((Ask 'CAPABILITIES LIVE').error -eq 'awaiting_refresh') 'Cold subscription has no completed pass'
Publish $first 41 @('52')
$stale = Ask 'CAPABILITIES LIVE' ($generation - 1)
Check ($stale.error -eq 'shutting_down') 'A previous listener cannot negotiate discovery on the active subscription'
$legacy = Ask 'LATEST'
Check ($null -eq $legacy.PSObject.Properties['catalog_revision'] -and $legacy.refresh.sequence -eq 41) 'Legacy envelope'
$discovery = Ask 'CAPABILITIES LIVE'
Check ($discovery.schema -eq 'zentimings.snapshot' -and $discovery.refresh.instance_id -eq $instance -and $discovery.catalog_revision -eq 41) 'Discovery identity'
$dimm = $discovery.channels | Where-Object id -eq 'dimm/spd-52/vdd_mv'
Check ($dimm.unit -eq 'mV' -and $dimm.pointer -eq '/readings/dimm/0/vdd_mv' -and $dimm.label -eq 'DIMMB2 vdd') 'Stable SPD ID, display slot and discovery location'
Check (($discovery.channels | Where-Object id -eq 'hardware/chip/0/Temperature/0').unit -eq ([string][char]0xb0 + 'C')) 'Sensor units'
Check (($discovery.channels | Where-Object id -eq 'power_table/cldo_vddp_v').unit -eq 'V') 'Null power rail remains discoverable'
$compact = Ask 'LATEST'
Check ($compact.catalog_revision -eq 41 -and $compact.interval_ms -eq 2000 -and !( $compact.snapshot.readings.PSObject.Properties['channels'] )) 'Values-only subscription'
Check (($legacy.snapshot | ConvertTo-Json -Depth 12 -Compress) -ceq ($compact.snapshot | ConvertTo-Json -Depth 12 -Compress)) 'Discovery preserves the data in an already completed pass'
Publish $first 42 @('50', '52')
$next = Ask 'LATEST'
Check ($next.catalog_revision -eq 41 -and $next.refresh.sequence -eq 42 -and $next.snapshot.readings.dimm[1].id -eq 'dimm/spd-52') 'Repeated polling uses stable IDs after a DIMM moves'
$discovery = Ask 'CAPABILITIES LIVE'
Check ($discovery.catalog_revision -eq 42 -and ($discovery.channels | Where-Object id -eq 'dimm/spd-52/vdd_mv').pointer -eq '/readings/dimm/1/vdd_mv') 'Explicit discovery reflects current positions'
Check (($discovery.channels | Where-Object id -eq 'dimm/spd-50/vdd_mv').label -eq 'SPD 0x50 vdd') 'Unmatched address label'
$second = StartSubscription
Check ((Ask 'LATEST').error -eq 'awaiting_refresh') 'Reconfiguration invalidates prior directory and values'
Publish $first 43 @('52')
Check ((Ask 'CAPABILITIES LIVE').error -eq 'awaiting_refresh') 'An in-flight publication from the old subscription cannot populate the new one'
Publish $second 44 @('52')
Check ($null -eq (Ask 'LATEST').PSObject.Properties['catalog_revision']) 'A new legacy client needs no discovery'
Check ((Ask 'RELEASE').ok -eq $true -and (Ask 'CAPABILITIES LIVE').error -eq 'configure_first') 'Releasing drops the negotiated subscription'
'Snapshot pipe discovery checks passed.'
