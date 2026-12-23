# Windows PowerShell 5.1, .NET Framework 4.7.2. This runs the transport with an in-memory provider.
$ErrorActionPreference = 'Stop'
# Use the compiler installed with Visual Studio for the same language version as the WPF project.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$compiler = & $vswhere -latest -products '*' -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
if (!$compiler) { throw 'Could not locate the Visual Studio C# compiler' }
$temp = Join-Path ([IO.Path]::GetTempPath()) ('zentimings-pipe-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
try {
    $fixture = Join-Path $temp 'TransportTest.cs'
    @'
using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using ZenTimings.Export;

class TransportTest
{
    static NamedPipeClientStream Connect(string name) {
        var client = new NamedPipeClientStream(".", name, PipeAccessRights.ReadWrite, PipeOptions.None,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        client.Connect(5000);
        return client;
    }

    static string Ask(Stream stream, string command) {
        byte[] data = Encoding.UTF8.GetBytes(command);
        var length = BitConverter.GetBytes(data.Length);
        // Split both the prefix and command across writes.
        foreach (byte b in length) stream.WriteByte(b);
        foreach (byte b in data) stream.WriteByte(b);
        var reader = new BinaryReader(stream, Encoding.UTF8, true);
        int count = reader.ReadInt32();
        return Encoding.UTF8.GetString(reader.ReadBytes(count));
    }

    static void Main() {
        var name = "ZenTimings.Test." + Guid.NewGuid().ToString("N");
        var released = new AutoResetEvent(false);
        int clock = 0;
        using (var server = new SnapshotPipe(name, null, command => {
            if (command == "FAIL") throw new InvalidOperationException();
            if (command == "ADVANCE") ++clock;
            return "{\"sequence\":" + clock + "}";
        }, () => released.Set())) {
            using (var first = Connect(name)) {
                if (Ask(first, "ADVANCE") != "{\"sequence\":1}" || Ask(first, "LATEST") != "{\"sequence\":1}")
                    throw new Exception("Response framing failed");
                if (!Ask(first, "FAIL").Contains("request_failed")) throw new Exception("Failed request");
                var tooBig = BitConverter.GetBytes(257);
                first.Write(tooBig, 0, tooBig.Length);
                if (!released.WaitOne(5000)) throw new Exception("Oversized request was not disconnected");
            }
            using (var second = Connect(name)) {
                if (Ask(second, "ADVANCE") != "{\"sequence\":2}") throw new Exception("Reconnect failed");
                second.WriteByte(1);
            }
            if (!released.WaitOne(5000)) throw new Exception("Partial request was not released");
        }
        Console.WriteLine("Snapshot pipe transport checks passed.");
    }
}
'@ | Set-Content -LiteralPath $fixture -Encoding UTF8
    $binary = Join-Path $temp 'TransportTest.exe'
    $pipeSource = Join-Path $PSScriptRoot '../WPF/Export/SnapshotPipe.cs'
    & $compiler /nologo "/out:$binary" $pipeSource $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed' }
    & $binary
    if ($LASTEXITCODE -ne 0) { throw 'Fixture failed' }
} finally {
    foreach ($name in @('TransportTest.exe', 'TransportTest.cs')) {
        $file = Join-Path $temp $name
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    [IO.Directory]::Delete($temp)
}
