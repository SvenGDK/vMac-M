// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    /// <summary>
    /// The Docker of Windows (Docker Desktop, on WSL 2 and Hyper-V), for Docker's command line in
    /// macOS: macOS reaches this PC at 10.0.2.2, through vMac-M's Docker relay in macOS (the socket
    /// /var/run/vmac-m-docker.sock), and this passes its connections on to Docker's pipe. It takes
    /// connections from the VM's QEMU alone, which Windows names as the owner of each one, so no
    /// other program of this PC gets at Docker through it.
    /// </summary>
    public sealed class DockerBridge : IDisposable
    {
        const string Pipe = "docker_engine";
        const int PipeTypeMessage = 4;
        const int ErrorFileNotFound = 2;
        /// <summary>A write of none of its bytes: a message of no bytes on a message pipe.</summary>
        static readonly byte[] NoBytes = new byte[1];
        readonly int qemuPid;
        readonly TcpListener listener;
        volatile bool stopped;

        public int Port { get; }

        /// <summary>Docker's address for programs of macOS: the relay's socket, which every program reaches.</summary>
        public string GuestHost => "unix:///var/run/vmac-m-docker.sock";

        public DockerBridge(int qemuPid)
        {
            this.qemuPid = qemuPid;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(AcceptLoop) { IsBackground = true, Name = "Docker bridge" }.Start();
            Log.Info($"Docker bridge on 127.0.0.1:{Port} for QEMU {qemuPid}");
        }

        public static bool DockerRunning
        {
            get
            {
                try
                {
                    using (var p = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut))
                    {
                        p.Connect(500);
                        return true;
                    }
                }
                catch (Exception e) when (e is TimeoutException || e is IOException || e is UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        void AcceptLoop()
        {
            while (!stopped)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                var remote = (IPEndPoint)client.Client.RemoteEndPoint;
                int owner = Native.OwnerOfConnection(remote.Port, Port);
                if (owner != qemuPid)
                {
                    Log.Warn($"Docker bridge: refused a connection of process {owner}, which is not the VM's");
                    client.Close();
                    continue;
                }
                Task.Run(() => Relay(client));
            }
        }

        static bool IsGone(Exception e) =>
            e is IOException || e is ObjectDisposedException || e is SocketException || e is InvalidOperationException;

        static async Task Relay(TcpClient client)
        {
            client.NoDelay = true;
            using (client)
            using (var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                NetworkStream net = client.GetStream();
                try
                {
                    // Where Docker doesn't run, its pipe is missing: macOS learns it at once.
                    if (!WaitNamedPipe($@"\\.\pipe\{Pipe}", 1) && Marshal.GetLastWin32Error() == ErrorFileNotFound)
                        throw new IOException("no pipe");
                    await pipe.ConnectAsync(5000).ConfigureAwait(false);
                }
                catch (Exception e) when (e is TimeoutException || e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Warn("Docker bridge: Docker does not run on Windows (no pipe docker_engine)");
                    await Refuse(client, net, "Docker Desktop does not run on Windows. Start it there, then try again.").ConfigureAwait(false);
                    return;
                }
                bool messages = GetNamedPipeInfo(pipe.SafePipeHandle, out uint flags, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) &&
                                (flags & PipeTypeMessage) != 0;

                void End()
                {
                    try
                    {
                        client.Close();
                    }
                    catch (SocketException)
                    {
                    }
                    pipe.Dispose();
                }

                // Docker to macOS. Docker's end reaches macOS as the end of what it sends.
                async Task Down()
                {
                    try
                    {
                        await pipe.CopyToAsync(net, 81920).ConfigureAwait(false);
                        client.Client.Shutdown(SocketShutdown.Send);
                    }
                    catch (Exception e) when (IsGone(e))
                    {
                        End();
                    }
                }

                // macOS to Docker. The end of what macOS sends (a command's input that ended) reaches
                // Docker as from its own command line on Windows: a message of no bytes. Docker sends
                // what it still has, as the container's output after its input ended.
                async Task Up(Task down)
                {
                    try
                    {
                        await net.CopyToAsync(pipe, 81920).ConfigureAwait(false);
                        await pipe.FlushAsync().ConfigureAwait(false);
                        if (messages)
                            await pipe.WriteAsync(NoBytes, 0, 0).ConfigureAwait(false);
                        else
                        {
                            // A pipe of bytes has no such message: Docker gets a moment for what is in flight.
                            await Task.WhenAny(down, Task.Delay(2000)).ConfigureAwait(false);
                            End();
                        }
                    }
                    catch (Exception e) when (IsGone(e))
                    {
                        End();
                    }
                }

                Task d = Down();
                await Task.WhenAll(Up(d), d).ConfigureAwait(false);
            }
        }

        /// <summary>Answers the request as Docker answers an error, which Docker's command line shows.</summary>
        static async Task Refuse(TcpClient client, NetworkStream net, string text)
        {
            byte[] body = Encoding.UTF8.GetBytes(Json.Write(new Dictionary<string, object> { ["message"] = text }) + "\n");
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nContent-Type: application/json\r\n" +
                                                  $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            try
            {
                // The request first: a client still writing it is not cut off.
                var buffer = new byte[16384];
                Task<int> read = net.ReadAsync(buffer, 0, buffer.Length);
                _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                await Task.WhenAny(read, Task.Delay(2000)).ConfigureAwait(false);
                await net.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
                await net.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                client.Client.Shutdown(SocketShutdown.Send);
                await Task.WhenAny(read, Task.Delay(1000)).ConfigureAwait(false);
            }
            catch (Exception e) when (IsGone(e))
            {
            }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool WaitNamedPipe(string name, int timeoutMs);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeInfo(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint flags, IntPtr outBufferSize,
            IntPtr inBufferSize, IntPtr maxInstances);

        public void Dispose()
        {
            stopped = true;
            listener.Stop();
        }
    }
}
