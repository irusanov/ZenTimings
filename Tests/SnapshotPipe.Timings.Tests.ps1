# Windows PowerShell 5.1, STA. Exercise cached pipe requests without hardware initialization.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$dir = [IO.Path]::GetFullPath($ReleaseDir)
$core = [Reflection.Assembly]::LoadFrom((Join-Path $dir 'ZenStates-Core.dll'))
$app = [Reflection.Assembly]::LoadFrom((Join-Path $dir 'ZenTimings.exe'))
$instance = [Reflection.BindingFlags]'NonPublic,Instance'
$static = [Reflection.BindingFlags]'NonPublic,Static'
function Cached([type]$type) {
    $cached = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
    [GC]::SuppressFinalize($cached)
    $cached
}
function Require($condition, $message) { if (!$condition) { throw $message } }
Add-Type -AssemblyName WindowsBase
$main = $app.GetType('ZenTimings.MainWindow', $true)
$window = Cached $main
[Windows.Threading.DispatcherObject].GetField('_dispatcher', $instance).SetValue($window, [Windows.Threading.Dispatcher]::CurrentDispatcher)
$main.GetField('PowerCfgTimer', $instance).SetValue($window, [Windows.Threading.DispatcherTimer]::new())
$cpuType = $core.GetType('ZenStates.Core.Cpu', $true)
$cpu = Cached $cpuType
$main.GetField('cpu', $instance).SetValue($window, $cpu)
$app.GetType('ZenTimings.Common.CpuSingleton').GetField('instance', $static).SetValue($null, $cpu)
$cpuType.GetField('<Options>k__BackingField', $instance).SetValue($cpu, [ZenStates.Core.CoreOptions]::new())
$memoryType = $core.GetType('ZenStates.Core.Hardware.DRAM.MemoryConfig', $true)
$memory = Cached $memoryType
$cpuType.GetField('memoryConfig').SetValue($cpu, $memory)
$settingsType = $app.GetType('ZenTimings.Settings.AppSettings', $true)
$settingsType.GetField('_instance', $static).SetValue($null, (Cached $settingsType))
$channels = [Collections.Generic.List[Collections.Generic.KeyValuePair[uint32,ZenStates.Core.Hardware.DRAM.BaseDramTimings]]]::new()
$memoryType.GetProperty('Timings').SetValue($memory, $channels)
$controller = [ZenTimings.Common.BiosMemController]::new()
$main.GetField('BMC', $instance).SetValue($window, $controller)
$handler = $main.GetMethod('HandleSnapshotRequest', $instance)
function Read-Timings { $handler.Invoke($window, @('TIMINGS', 0)) | ConvertFrom-Json }
foreach ($kind in @('DDR4', 'LPDDR4', 'DDR5', 'LPDDR5', 'UNKNOWN')) {
    $memoryType.GetProperty('Type').SetValue($memory, [ZenStates.Core.Hardware.DRAM.MemType]$kind)
    $timing = if ($kind -in @('DDR4','LPDDR4')) { [ZenStates.Core.Hardware.DRAM.Ddr4Timings]::new($null) } else { [ZenStates.Core.Hardware.DRAM.Ddr5Timings]::new($null) }
    $timing.GetType().GetProperty('CL').SetValue($timing, [uint32]16)
    $channels.Clear()
    $channels.Add([Collections.Generic.KeyValuePair[uint32,ZenStates.Core.Hardware.DRAM.BaseDramTimings]]::new(0, $timing))
    if ($kind -eq 'DDR4') {
        $missing = Read-Timings
        Require ($null -eq $missing.config.ddr4_bios_controller -and $missing.config.timings.per_dct[0].timings.CL -eq 16) 'Missing optional table must preserve timings'
        Require (@($missing.unavailable | Where-Object path -eq 'config.ddr4_bios_controller').Count -eq 1) 'Explain missing table'
        $table = [byte[]]::new(96)
        $table[33] = 56
        $table[86] = 34
        $controller.Table = $table
    }
    $doc = Read-Timings
    Require ($doc.config.timings.per_dct[0].timings.CL -eq 16) "$kind applied timings"
    if ($kind -in @('DDR4','LPDDR4')) {
        Require ($doc.config.ddr4_bios_controller.ProcODT -eq 56 -and $doc.config.ddr4_bios_controller.AddrCmdSetup -eq 34) "$kind cached controller"
    } else {
        Require ($null -eq $doc.config.PSObject.Properties['ddr4_bios_controller']) "$kind must not request a DDR4 controller"
    }
    Require ($doc.export.serial_numbers -eq 'omitted' -and $doc.export.raw_dumps -eq 'omitted') "$kind privacy"
    Require ($null -eq $doc.PSObject.Properties['static'] -and $null -eq $doc.PSObject.Properties['readings']) "$kind unrequested data"
}
'Pipe one-shot timings checks passed.'

# Exercise the real transport and handler on one connection while controller 1's cached timings arrive.
# Pump the test window's STA dispatcher while the pipe worker is waiting for its TIMINGS callback.
function Read-FrameBytes($stream, [int]$count) {
    $bytes = [byte[]]::new($count)
    $offset = 0
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($offset -lt $count) {
        $read = $stream.ReadAsync($bytes, $offset, $count - $offset)
        while (!$read.IsCompleted) {
            if ($deadline.Elapsed.TotalSeconds -gt 5) { throw 'Timed out reading a pipe reply' }
            [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)
            [Threading.Thread]::Sleep(1)
        }
        if ($read.Result -eq 0) { throw 'TIMINGS disconnected the client' }
        $offset += $read.Result
    }
    return ,$bytes
}
function Ask-PipeTimings($stream) {
    $command = [Text.Encoding]::ASCII.GetBytes('TIMINGS')
    $stream.Write([BitConverter]::GetBytes($command.Length), 0, 4)
    $stream.Write($command, 0, $command.Length)
    $length = [BitConverter]::ToInt32((Read-FrameBytes $stream 4), 0)
    Require ($length -gt 0 -and $length -lt 1048576) 'Unexpected TIMINGS frame length'
    [Text.Encoding]::UTF8.GetString((Read-FrameBytes $stream $length)) | ConvertFrom-Json
}
$memoryType.GetProperty('Type').SetValue($memory, [ZenStates.Core.Hardware.DRAM.MemType]::DDR5)
$controllers = [Collections.Generic.List[ZenStates.Core.Hardware.DRAM.MemoryConfig+Channel]]::new()
foreach ($offset in 0, 1048576) {
    $controllers.Add([ZenStates.Core.Hardware.DRAM.MemoryConfig+Channel]@{ Enabled = $true; Offset = $offset })
}
$memoryType.GetProperty('Channels').SetValue($memory, $controllers)
$row = [Collections.Generic.KeyValuePair[uint32,ZenStates.Core.Hardware.DRAM.BaseDramTimings]]
$first = [ZenStates.Core.Hardware.DRAM.Ddr5Timings]::new($null)
$second = [ZenStates.Core.Hardware.DRAM.Ddr5Timings]::new($null)
$alias = [ZenStates.Core.Hardware.DRAM.Ddr5Timings]::new($null)
$cl = $first.GetType().GetProperty('CL')
$cl.SetValue($first, [uint32]14)
$channels.Clear()
$channels.Add($row::new(0, $first))
$channels.Add($row::new(0, $alias))
$pipeName = 'ZenTimings.Snapshot.' + $PID
$toggle = $main.GetMethod('SetSnapshotPipeEnabled', $instance)
$generation = $main.GetField('pipeGeneration', $instance)
$toggle.Invoke($window, @($true, $false))
$client = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
try {
    $client.Connect(5000)
    $guard = $main.GetField('isRefreshing', $instance)
    $guard.SetValue($window, 1)
    Require ((Ask-PipeTimings $client).error -eq 'busy') 'An active refresh remains distinct from incomplete timings'
    $guard.SetValue($window, 0)
    $reply = Ask-PipeTimings $client
    Require ($reply.error -eq 'incomplete_timings' -and $null -eq $reply.config) 'A missing enabled controller must not produce a partial header'
    $channels.Add($row::new(1048576, $second))
    $channels.Add($row::new(1048576, $alias))
    $cl.SetValue($alias, [uint32]20)
    $reply = Ask-PipeTimings $client
    Require ($reply.error -eq 'incomplete_timings' -and $null -eq $reply.config) 'An alias cannot substitute for the zero-CL controller row'
    $cl.SetValue($second, [uint32]16)
    $reply = Ask-PipeTimings $client
    $applied = $reply.config.timings.per_dct
    Require ($applied.Count -eq 2 -and $applied[0].dct -eq 0 -and $applied[0].timings.CL -eq 14 -and
        $applied[1].dct -eq 1 -and $applied[1].timings.CL -eq 16) 'Four DIMMs on two ready controllers produce two timing rows on the same connection'
} finally {
    $toggle.Invoke($window, @($false, $false))
    $client.Dispose()
}
'Turning off the listener closed the live connection.'
$toggle.Invoke($window, @($true, $false))
$reopened = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
try {
    $reopened.Connect(5000)
    Require (@((Ask-PipeTimings $reopened).config.timings.per_dct).Count -eq 2) 'Reopened listener serves fresh clients'
} finally {
    $toggle.Invoke($window, @($false, $false))
    $reopened.Dispose()
}
'Incomplete TIMINGS and same-connection recovery checks passed.'

$settings = $settingsType.GetField('_instance', $static).GetValue($null)
$settings.AutoRefresh = $false
$settings.AutoRefreshInterval = 2000
$main.GetField('settings', $instance).SetValue($window, $settings)
$main.GetField('hardwareRefreshAvailable', $instance).SetValue($window, $true)
$instanceId = [Guid]::NewGuid().ToString()
$main.GetField('pipeInstance', $instance).SetValue($window, $instanceId)
$timer = $main.GetField('PowerCfgTimer', $instance).GetValue($window)
$timer.Interval = [TimeSpan]::FromMilliseconds(3000)
$request = $main.GetField('pipeRequest', $instance)
$publish = $main.GetMethod('PublishPipeRefresh', $instance)
$power = Cached ($cpuType.GetField('powerTable').FieldType)
$power.MCLK = 1600
$cpuType.GetField('powerTable').SetValue($cpu, $power)
$currentGeneration = $generation.GetValue($window)
function Ask([string]$command) { $handler.Invoke($window, @($command, $currentGeneration)) | ConvertFrom-Json }

Require ((Ask 'PREVIEW power_table').error -eq 'awaiting_refresh') 'Preview before first pass'
Require ((Ask 'PREVIEW timings').error -eq 'invalid_group') 'Unsupported preview group'
$publish.Invoke($window, @($null, 2000))
$idle = Ask 'PREVIEW power_table'
Require ($idle.snapshot.readings.power_table.mclk_mhz -eq 1600 -and !$timer.IsEnabled) 'Read completed cache while timer is off'
Require ($idle.snapshot.export.sections.Count -eq 1 -and $idle.snapshot.export.sections[0] -eq 'PowerTable') 'Preview selects only requested groups'
Require ($null -eq $idle.snapshot.readings.PSObject.Properties['sensors'] -and $null -eq $idle.snapshot.readings.PSObject.Properties['dimm']) 'Omit unrequested readings'
Require (@($idle.snapshot.unavailable | Where-Object { $_.path -notlike 'readings.power_table*' }).Count -eq 0) 'Omit unavailable entries for unrequested groups'
Require ($idle.refresh.instance_id -eq $instanceId -and $idle.refresh.sequence -eq 1 -and $idle.interval_ms -eq 2000) 'Hardware pass identity and cadence'
Require (($idle.refresh.completed_at_unix_ms -gt 0) -and ((Ask 'PREVIEW dimm').refresh.completed_at_unix_ms -eq $idle.refresh.completed_at_unix_ms)) 'Per-pass UTC timestamp'
$memoryType.GetProperty('Type').SetValue($memory, [ZenStates.Core.Hardware.DRAM.MemType]::LPDDR4)
$publish.Invoke($window, @($null, 2000))
$unsupported = Ask 'PREVIEW dimm'
Require ($unsupported.snapshot.export.not_applicable_to_lpddr4 -contains 'DimmTelemetry' -and $null -eq $unsupported.snapshot.readings) 'Explain inapplicable selection'
Require ($null -eq (Ask 'PREVIEW power_table').snapshot.export.PSObject.Properties['not_applicable_to_lpddr4']) 'Omit unrelated skipped groups'
Require ((Ask 'LATEST').error -eq 'configure_first') 'Idle preview must not subscribe'
$null = Ask 'RELEASE'
Require (!$timer.IsEnabled -and $timer.Interval.TotalMilliseconds -eq 3000) 'Passive client leaving must not reset timer'
$guard.SetValue($window, 1)
$power.MCLK = 1800
Require ((Ask 'PREVIEW power_table').snapshot.readings.power_table.mclk_mhz -eq 1600 -and $guard.GetValue($window) -eq 1) 'A partial refresh must not leak or block preview'
$guard.SetValue($window, 0)
Require ((Ask 'PREVIEW power_table').snapshot.readings.power_table.mclk_mhz -eq 1600) 'Independent cache updates must not change a completed reading'

$null = Ask 'CONFIGURE 1000 dimm,power_table'
Require ((Ask 'PREVIEW power_table').refresh.sequence -eq 2 -and (Ask 'LATEST').error -eq 'awaiting_refresh') 'Warm preview cannot publish a subscribed pass'
$power.MCLK = 1866
$publish.Invoke($window, @($request.GetValue($window), 1000))
$latest = $handler.Invoke($window, @('LATEST', $currentGeneration))
$active = Ask 'PREVIEW power_table'
Require ($active.refresh.sequence -eq 3 -and $active.refresh.completed_at_unix_ms -eq ($latest | ConvertFrom-Json).refresh.completed_at_unix_ms) 'Preview and subscription share one pass'
Require ($active.snapshot.readings.power_table.mclk_mhz -eq 1866 -and !$active.snapshot.readings.stale) 'Read the newly completed pass'
Require ($handler.Invoke($window, @('LATEST', $currentGeneration)) -ceq $latest -and $timer.Interval.TotalMilliseconds -eq 1000) 'Preview preserves live reply and cadence'
$catalog = Ask 'CAPABILITIES LIVE'
Require ($catalog.refresh.sequence -eq $active.refresh.sequence -and ($catalog.channels.id -contains 'power_table/mclk_mhz')) 'Subscribed directory describes the published pass'
$negotiated = $handler.Invoke($window, @('LATEST', $currentGeneration))
$other = Ask 'PREVIEW sensors'
Require ($other.refresh.sequence -eq $catalog.catalog_revision -and !$other.PSObject.Properties['catalog_revision']) 'Preview has its own selection and no negotiated directory'
Require ($null -eq $other.snapshot.readings.power_table -and $other.snapshot.export.sections -contains 'Sensors') 'Only the requested preview group is returned'
Require ($handler.Invoke($window, @('LATEST', $currentGeneration)) -ceq $negotiated) 'Preview leaves the negotiated values and revision intact'
$old = $handler.Invoke($window, @('RELEASE', -1)) | ConvertFrom-Json
Require ($old.error -eq 'shutting_down' -and $timer.Interval.TotalMilliseconds -eq 1000) 'A previous listener cannot release the active subscription'
$null = Ask 'RELEASE'
Require (!$timer.IsEnabled -and $timer.Interval.TotalMilliseconds -eq 2000 -and !$settings.AutoRefresh -and $settings.AutoRefreshInterval -eq 2000) 'Leave GUI settings intact'
'Passive preview and subscription checks passed.'
