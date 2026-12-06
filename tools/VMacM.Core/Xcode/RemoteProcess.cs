// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM.Xcode
{
    /// <summary>
    /// An in-memory pipe, as a Stream: one thread feeds it, a reader reads it, with or without
    /// waiting a thread. Above its limit the feeder waits until the reader takes something.
    /// </summary>
    public sealed class PipeBuffer : Stream
    {
        readonly object gate = new object();
        readonly Queue<byte[]> chunks = new Queue<byte[]>();
        readonly long limit;
        int headOffset;
        long queued;
        bool completed;
        bool disposed;
        TaskCompletionSource<bool> waiter;
        readonly ManualResetEventSlim room = new ManualResetEventSlim(true);

        public PipeBuffer(long limit = 32L * 1024 * 1024) { this.limit = limit; }

        /// <summary>Adds bytes for the reader; waits while the pipe holds more than its limit.</summary>
        public void Feed(byte[] data, int offset, int count)
        {
            if (count <= 0)
                return;
            room.Wait();
            var copy = new byte[count];
            Buffer.BlockCopy(data, offset, copy, 0, count);
            TaskCompletionSource<bool> wake;
            lock (gate)
            {
                if (completed || disposed)
                    return;
                chunks.Enqueue(copy);
                queued += count;
                if (queued > limit)
                    room.Reset();
                wake = waiter;
                waiter = null;
            }
            wake?.TrySetResult(true);
        }

        /// <summary>No more bytes come: the reader gets what is left, then the end.</summary>
        public void Complete()
        {
            TaskCompletionSource<bool> wake;
            lock (gate)
            {
                completed = true;
                wake = waiter;
                waiter = null;
            }
            room.Set();
            wake?.TrySetResult(true);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (count == 0)
                return 0;
            while (true)
            {
                Task wait;
                lock (gate)
                {
                    if (disposed)
                        throw new ObjectDisposedException(nameof(PipeBuffer));
                    if (chunks.Count > 0)
                    {
                        int n = 0;
                        while (n < count && chunks.Count > 0)
                        {
                            byte[] head = chunks.Peek();
                            int take = Math.Min(count - n, head.Length - headOffset);
                            Buffer.BlockCopy(head, headOffset, buffer, offset + n, take);
                            n += take;
                            headOffset += take;
                            if (headOffset == head.Length)
                            {
                                chunks.Dequeue();
                                headOffset = 0;
                            }
                        }
                        queued -= n;
                        if (queued <= limit / 2)
                            room.Set();
                        return n;
                    }
                    if (completed)
                        return 0;
                    if (waiter == null)
                        waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = waiter.Task;
                }
                if (cancellationToken.CanBeCanceled)
                {
                    var cancelled = new TaskCompletionSource<bool>();
                    using (cancellationToken.Register(() => cancelled.TrySetCanceled()))
                    {
                        if (await Task.WhenAny(wait, cancelled.Task).ConfigureAwait(false) == cancelled.Task)
                            cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                else
                {
                    await wait.ConfigureAwait(false);
                }
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            TaskCompletionSource<bool> wake;
            lock (gate)
            {
                disposed = true;
                completed = true;
                chunks.Clear();
                wake = waiter;
                waiter = null;
            }
            room.Set();
            wake?.TrySetResult(true);
            base.Dispose(disposing);
        }
    }

    /// <summary>What to run in macOS through vmac-xcode.</summary>
    public sealed class RemoteCommand
    {
        public List<string> Argv = new List<string>();
        /// <summary>The folder it runs in, a path of macOS; null: the user's home.</summary>
        public string Cwd;
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        /// <summary>The macOS user it runs as; null: the one at the screen, else the first one.</summary>
        public string User;
        /// <summary>Called on the reading thread with each piece of the program's errors.</summary>
        public Action<byte[], int, int> OnError;

        public RemoteCommand() { }

        public RemoteCommand(params string[] argv) { Argv.AddRange(argv); }

        public override string ToString() => string.Join(" ", Argv);
    }

    /// <summary>A program running in macOS through vmac-xcode: its input, output and end.</summary>
    public sealed class RemoteProcess : IDisposable
    {
        const byte InData = 1, InEof = 2, InSignal = 3;
        const byte OutStdout = 0x11, OutStderr = 0x12, OutExit = 0x13;
        public const int Sigint = 2, Sigkill = 9, Sigterm = 15;

        readonly TcpClient client;
        readonly NetworkStream net;
        readonly object writeLock = new object();
        readonly PipeBuffer output = new PipeBuffer();
        readonly TaskCompletionSource<int> exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly Action<byte[], int, int> onError;
        volatile bool closed;

        public int Pid { get; }
        public string User { get; }
        public string Home { get; }
        /// <summary>The version of vmac-xcode that runs it.</summary>
        public string ServiceVersion { get; }
        public string Description { get; }

        /// <summary>The program's output, until it ends.</summary>
        public Stream StandardOutput => output;
        /// <summary>The program's input: each write goes to it.</summary>
        public Stream StandardInput { get; }
        /// <summary>Its exit code, or minus the signal that ended it; int.MinValue where the connection broke first.</summary>
        public Task<int> Exited => exited.Task;
        public bool HasExited => exited.Task.IsCompleted;

        internal RemoteProcess(TcpClient client, NetworkStream net, Dictionary<string, object> answer, RemoteCommand command)
        {
            this.client = client;
            this.net = net;
            onError = command.OnError;
            Pid = (int)answer.Long("pid");
            User = answer.Str("user");
            Home = answer.Str("home");
            ServiceVersion = answer.Str("version");
            Description = command.ToString();
            StandardInput = new InputStream(this);
            new Thread(ReadLoop) { IsBackground = true, Name = "vmac-xcode " + Pid }.Start();
        }

        void ReadLoop()
        {
            var header = new byte[5];
            var buffer = new byte[64 * 1024];
            int code = int.MinValue;
            try
            {
                while (true)
                {
                    if (!ReadExact(header, 5))
                        break;
                    uint len = BitConverter.ToUInt32(header, 1);
                    if (len > 64u * 1024 * 1024)
                        throw new InvalidDataException("vmac-xcode sent a frame of " + len + " bytes");
                    byte[] payload = len <= buffer.Length ? buffer : new byte[len];
                    if (!ReadExact(payload, (int)len))
                        break;
                    switch (header[0])
                    {
                        case OutStdout:
                            output.Feed(payload, 0, (int)len);
                            break;
                        case OutStderr:
                            try
                            {
                                onError?.Invoke(payload, 0, (int)len);
                            }
                            catch (Exception e)
                            {
                                Log.Error("handling the errors of " + Description, e);
                            }
                            break;
                        case OutExit:
                            if (len >= 4)
                                code = BitConverter.ToInt32(payload, 0);
                            break;
                    }
                    if (header[0] == OutExit)
                        break;
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException || e is InvalidDataException)
            {
                if (!closed)
                    Log.Warn($"the connection to {Description} in macOS broke: {e.Message}");
            }
            finally
            {
                output.Complete();
                closed = true;
                try
                {
                    client.Close();
                }
                catch (SocketException)
                {
                }
                exited.TrySetResult(code);
            }
        }

        bool ReadExact(byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = net.Read(buf, got, count - got);
                if (n <= 0)
                    return false;
                got += n;
            }
            return true;
        }

        void SendFrame(byte type, byte[] data, int offset, int count)
        {
            var header = new byte[5];
            header[0] = type;
            BitConverter.GetBytes((uint)count).CopyTo(header, 1);
            lock (writeLock)
            {
                if (closed)
                    throw new IOException("The program in macOS has ended.");
                net.Write(header, 0, 5);
                if (count > 0)
                    net.Write(data, offset, count);
            }
        }

        /// <summary>The program's input ends: it reads the end after what came before.</summary>
        public void CloseInput()
        {
            try
            {
                SendFrame(InEof, null, 0, 0);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>Sends a signal to the program and what it started.</summary>
        public void Signal(int signal)
        {
            try
            {
                SendFrame(InSignal, BitConverter.GetBytes(signal), 0, 4);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>Ends the program and everything it started: vmac-xcode does that as the connection ends.</summary>
        public void Kill()
        {
            closed = true;
            try
            {
                client.Client.Shutdown(SocketShutdown.Both);
            }
            catch (Exception e) when (e is SocketException || e is ObjectDisposedException)
            {
            }
            client.Close();
        }

        public void Dispose()
        {
            Kill();
            output.Dispose();
        }

        sealed class InputStream : Stream
        {
            readonly RemoteProcess owner;
            public InputStream(RemoteProcess owner) { this.owner = owner; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    int n = Math.Min(count, 1024 * 1024);
                    owner.SendFrame(InData, buffer, offset, n);
                    offset += n;
                    count -= n;
                }
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Write(buffer, offset, count);
                return Task.CompletedTask;
            }
        }
    }

    /// <summary>What a program in macOS printed, and how it ended.</summary>
    public sealed class RemoteResult
    {
        public int ExitCode;
        public byte[] Output = new byte[0];
        public string Errors = "";
        public bool TimedOut;
        public string Text => Encoding.UTF8.GetString(Output);
        public bool Ok => ExitCode == 0 && !TimedOut;
    }
}
