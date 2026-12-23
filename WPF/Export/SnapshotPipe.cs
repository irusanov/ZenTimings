using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ZenTimings.Export
{
    // One local client per process. Length framing keeps a partial request bounded and lets replies use snapshot JSON.
    internal sealed class SnapshotPipe : IDisposable
    {
        private readonly NamedPipeServerStream stream;
        private readonly Func<string, string> request;
        private readonly Action disconnected;
        private volatile bool disposed;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public SnapshotPipe(string name, SecurityIdentifier extraReader, Func<string, string> request, Action disconnected)
        {
            this.request = request;
            this.disconnected = disconnected;
            var acl = new PipeSecurity();
            acl.SetAccessRuleProtection(true, false);
            using (var identity = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            if (extraReader != null)
                acl.AddAccessRule(new PipeAccessRule(extraReader, PipeAccessRights.ReadWrite, AccessControlType.Allow));

            stream = OpenLocalPipe(name, acl);
            _ = Task.Run(ServeAsync);
        }

        // The framework constructor does not expose PIPE_REJECT_REMOTE_CLIENTS. Denying the NETWORK SID would also
        // exclude a same-machine client started under WinRM. Have Windows check where the connection comes from.
        private static NamedPipeServerStream OpenLocalPipe(string name, PipeSecurity acl)
        {
            const uint Duplex = 3, FirstInstance = 0x00080000, Overlapped = 0x40000000, RejectRemoteClients = 8;
            var descriptor = GCHandle.Alloc(acl.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
            try
            {
                var attributes = new SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    Descriptor = descriptor.AddrOfPinnedObject(),
                };
                var handle = CreateNamedPipe(@"\\.\pipe\" + name, Duplex | FirstInstance | Overlapped,
                    RejectRemoteClients, 1, 16384, 4096, 0, ref attributes);
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new Win32Exception(error);
                }
                try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
                catch { handle.Dispose(); throw; }
            }
            finally { descriptor.Free(); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            internal int Length;
            internal IntPtr Descriptor;
            internal int InheritHandle;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode,
            uint maxInstances, uint outBuffer, uint inBuffer, uint timeout, ref SecurityAttributes attributes);

        private async Task ServeAsync()
        {
            try
            {
                var length = new byte[4];
                var input = new byte[256];
                while (!disposed)
                {
                    await stream.WaitForConnectionAsync().ConfigureAwait(false);
                    try
                    {
                        while (await ReadExactly(length, length.Length).ConfigureAwait(false))
                        {
                            int size = BitConverter.ToInt32(length, 0);
                            if (size <= 0 || size > input.Length || !await ReadExactly(input, size).ConfigureAwait(false))
                                break;

                            string command = Utf8.GetString(input, 0, size);
                            string reply;
                            try { reply = request(command); }
                            catch (Exception ex)
                            {
                                Debug.WriteLine("Snapshot request failed: " + ex.Message);
                                reply = "{\"error\":\"request_failed\"}";
                            }
                            byte[] response = Utf8.GetBytes(reply);
                            await stream.WriteAsync(BitConverter.GetBytes(response.Length), 0, 4).ConfigureAwait(false);
                            await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                        }
                    }
                    catch (IOException) { } // A client can close in the middle of a frame.
                    catch (DecoderFallbackException) { }
                    finally
                    {
                        if (!disposed)
                        {
                            disconnected();
                            stream.Disconnect();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!disposed)
                    Debug.WriteLine("Snapshot pipe stopped: " + ex.Message);
            }
            finally { Dispose(); }
        }

        private async Task<bool> ReadExactly(byte[] bytes, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = await stream.ReadAsync(bytes, offset, count - offset).ConfigureAwait(false);
                if (read == 0)
                    return false;
                offset += read;
            }
            return true;
        }

        public void Dispose()
        {
            disposed = true;
            stream.Dispose();
        }
    }
}
