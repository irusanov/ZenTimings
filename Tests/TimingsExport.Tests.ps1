# Verifies the real WinExe's argument validation and settings-loading path without starting hardware acquisition.
param([string]$ReleaseDir = (Join-Path $PSScriptRoot '../WPF/bin/Release'))
$ErrorActionPreference = 'Stop'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('zt-cli-settings-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
    foreach ($name in @('ZenTimings.exe', 'ZenTimings.exe.config', 'ZenStates-Core.dll')) {
        Copy-Item -LiteralPath (Join-Path $ReleaseDir $name) -Destination $fixture
    }
    function RunCli($exe, $arguments, $code) {
        $start = [Diagnostics.ProcessStartInfo]::new($exe, $arguments)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $process = [Diagnostics.Process]::Start($start)
        try {
            $output = $process.StandardOutput.ReadToEndAsync()
            $errorOutput = $process.StandardError.ReadToEndAsync()
            if (!$process.WaitForExit(15000)) {
                $process.Kill()
                throw 'Timed out waiting for command to exit.'
            }
            if ($process.ExitCode -ne $code) { throw "Expected $code, got $($process.ExitCode). $($errorOutput.Result)" }
            [PSCustomObject]@{ StdOut = $output.Result; StdErr = $errorOutput.Result }
        } finally { $process.Dispose() }
    }
    $exe = Join-Path $fixture 'ZenTimings.exe'
    foreach ($scenario in @('missing', 'malformed', 'legacy', 'partial')) {
        $config = Join-Path $fixture 'settings.xml'
        $expected = switch ($scenario) {
            'missing' { $null }
            'malformed' { 'not valid xml <' }
            'legacy' { '<AppSettings><UpdateReleaseChannel>Release</UpdateReleaseChannel></AppSettings>' }
            'partial' { '<AppSettings><AutoRefreshInterval>no-number</AutoRefreshInterval></AppSettings>' }
        }
        if ($null -ne $expected) {
            [IO.File]::WriteAllText($config, $expected)
            $priorHash = (Get-FileHash -LiteralPath $config).Hash
        }
        $reply = RunCli $exe '--export-timings' 2
        if ($reply.StdOut -or !$reply.StdErr.Contains('Usage: ZenTimings --export-timings')) { throw "Usage failed ($scenario)" }
        if (Test-Path -LiteralPath "$config.bak") { throw "Unexpected backup ($scenario)" }
        if ($null -eq $expected) {
            if (Test-Path -LiteralPath $config) { throw 'CLI created missing settings' }
        } elseif ((Get-FileHash -LiteralPath $config).Hash -ne $priorHash) {
            throw "CLI changed settings ($scenario)"
        }
    }
    # Feed the binary an in-memory, two-channel core. It has no driver handles or hardware initialization.
    $source = Join-Path $PSScriptRoot 'TimingsExportFixture.cs'
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
    if (!$compiler) { throw 'Could not locate the Visual Studio C# compiler' }
    $mock = Join-Path $fixture 'TimingsExportFixture.exe'
    & $compiler /nologo "/out:$mock" "/reference:$fixture/ZenStates-Core.dll" "/reference:$exe" $source
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the timings fixture' }
    $stdout = RunCli $mock '-' 0
    if ($stdout.StdErr) { throw $stdout.StdErr }
    $product = [Reflection.Assembly]::LoadFrom((Join-Path ([IO.Path]::GetFullPath($ReleaseDir)) 'ZenTimings.exe'))
    $schema = $product.GetType('ZenTimings.Export.SnapshotBuilder').GetField('SchemaVersion').GetRawConstantValue()
    function CheckSnapshot($json, $controller = 'present') {
        $doc = $json | ConvertFrom-Json
        $channels = $doc.config.timings.per_dct
        $sections = if ($controller -eq 'inapplicable') { 'Timings' } else { 'Timings,BiosController' }
        if ($doc.schema -ne 'zentimings.snapshot' -or $doc.schema_version -ne $schema -or $doc.schema_version -notmatch '^1\.[0-9]+$' -or
            ($channels.dct -join ',') -ne '0,1' -or ($channels.timings.CL -join ',') -ne '14,16' -or
            ($doc.export.sections -join ',') -ne $sections -or $doc.export.serial_numbers -ne 'omitted' -or
            $doc.export.raw_dumps -ne 'omitted' -or $doc.static -or $doc.readings -or
            @($channels | Where-Object { $_.PSObject.Properties['registers'] }).Count) {
            throw 'Unexpected shareable timing document'
        }
        if ($controller -eq 'present') {
            if ($doc.config.ddr4_bios_controller.ProcODT -ne 56 -or $doc.config.ddr4_bios_controller.AddrCmdSetup -ne 34) { throw 'Controller fields' }
        } elseif ($doc.config.ddr4_bios_controller) {
            throw 'Unexpected DDR4 controller'
        } elseif ($controller -eq 'missing' -and !@($doc.unavailable | Where-Object path -eq 'config.ddr4_bios_controller').Count) {
            throw 'No missing controller diagnostic'
        }
    }
    CheckSnapshot $stdout.StdOut
    CheckSnapshot (RunCli $mock '- lpddr4' 0).StdOut
    CheckSnapshot (RunCli $mock '- ddr5' 0).StdOut 'inapplicable'
    CheckSnapshot (RunCli $mock '- no-wmi' 0).StdOut 'missing'
    $optionalFailure = RunCli $mock '- failed-wmi' 0
    CheckSnapshot $optionalFailure.StdOut 'missing'
    if ($optionalFailure.StdErr -notmatch 'fixture unavailable') { throw 'WMI failure should be reported on stderr' }
    $dest = Join-Path $fixture 'applied timings.json'
    [IO.File]::WriteAllText($dest, 'original')
    $output = RunCli $mock ('"' + $dest + '"') 0
    if ($output.StdOut -or $output.StdErr) { throw 'File export printed output' }
    CheckSnapshot ([IO.File]::ReadAllText($dest))
    $priorHash = (Get-FileHash -LiteralPath $dest).Hash
    $lock = [IO.File]::Open($dest, 'Open', 'Read', 'Read')
    try {
        $failure = RunCli $mock ('"' + $dest + '"') 1
        if ($failure.StdOut -or !$failure.StdErr) { throw 'Expected an output error on stderr' }
    } finally { $lock.Dispose() }
    if ((Get-FileHash -LiteralPath $dest).Hash -ne $priorHash) { throw 'Changed the locked destination' }
    foreach ($invalid in @('invalid','missing')) {
        $failure = RunCli $mock ('"' + $dest + '" ' + $invalid) 1
        if ($failure.StdOut -or !$failure.StdErr -or (Get-FileHash -LiteralPath $dest).Hash -ne $priorHash) {
            throw "Changed the original file with $invalid controller timings"
        }
    }

    # A missing dependency should be reported to the caller without any desktop dialog or partial output.
    [IO.File]::Delete((Join-Path $fixture 'ZenStates-Core.dll'))
    $reply = RunCli $exe '--export-timings -' 1
    if ($reply.StdOut -or !$reply.StdErr) { throw 'Missing core should report a diagnostic only to stderr' }

    'Shareable timings, stdout/file output, failure preservation and read-only settings checks passed.'
} finally {
    foreach ($file in [IO.Directory]::EnumerateFiles($fixture)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($fixture)
}
