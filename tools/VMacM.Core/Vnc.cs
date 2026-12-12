// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// The picture of a VM that runs with no window, through QEMU's VNC server on a socket in the
    /// VM's folder. A VM vMac-M's service started runs in Windows' session 0, where no window can
    /// show on a person's desktop: the vMac-M app reads its screen this way and shows it, for
    /// Coherence, in a window of its own. QEMU sends the parts of the screen that changed, about
    /// thirty times a second while something moves and nothing while the screen stands still.
    /// Keyboard and pointer do not go this way: they go through the VM's input monitor, as for
    /// every other window of Coherence.
    /// </summary>
    public sealed class VncClient : IDisposable
    {
        const int Raw = 0, DesktopSize = -223, LastRect = -224, ExtendedDesktopSize = -308;

        readonly Socket socket;
        readonly NetworkStream stream;
        readonly Thread reader;
        readonly object sendGate = new object();
        volatile bool closed;
        bool canResize;

        /// <summary>Guards Pixels, Width and Height.</summary>
        public readonly object Gate = new object();
        public int Width { get; private set; }
        public int Height { get; private set; }
        /// <summary>The screen: four bytes a pixel, blue, green, red and one unused, row by row.</summary>
        public byte[] Pixels { get; private set; }
        /// <summary>A part of the screen changed. Called on the reading thread.</summary>
        public event Action<Rectangle> Updated;
        /// <summary>The screen has another size: Pixels is new. Called on the reading thread.</summary>
        public event Action Resized;
        /// <summary>The connection ended: the VM stopped. Called on the reading thread.</summary>
        public event Action Lost;

        /// <summary>The socket of a VM's VNC server.</summary>
        public static string SocketOf(Vm vm) => vm.Socket("vnc");

        /// <summary>Whether the VM that runs has the socket: one started by a vMac-M before this has none until it starts again.</summary>
        public static bool Has(Vm vm) => vm.IsRunning && File.Exists(SocketOf(vm));

        public VncClient(Vm vm)
        {
            if (!Has(vm))
                throw new VMacException($"{vm.DisplayName} runs with no window and shows none from the start it had: shut it down and start it again with this vMac-M.");
            try
            {
                socket = UnixEndPoint.Connect(SocketOf(vm), 5000);
            }
            catch (SocketException e)
            {
                throw new VMacException($"{vm.DisplayName}'s screen cannot be read: {e.Message}");
            }
            stream = new NetworkStream(socket, true);
            try
            {
                Handshake();
            }
            catch (Exception e) when (e is IOException || e is SocketException)
            {
                stream.Dispose();
                throw new VMacException($"{vm.DisplayName}'s screen cannot be read: {e.Message}");
            }
            reader = new Thread(Read) { IsBackground = true, Name = "screen of " + vm.Name };
            reader.Start();
        }

        byte[] Take(int count)
        {
            var b = new byte[count];
            Fill(b, 0, count);
            return b;
        }

        void Fill(byte[] b, int offset, int count)
        {
            while (count > 0)
            {
                int n = stream.Read(b, offset, count);
                if (n <= 0)
                    throw new IOException("QEMU closed the connection");
                offset += n;
                count -= n;
            }
        }

        static int U16(byte[] b, int at) => b[at] << 8 | b[at + 1];
        static int S32(byte[] b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];

        void Send(byte[] message)
        {
            lock (sendGate)
            {
                stream.Write(message, 0, message.Length);
                stream.Flush();
            }
        }

        void Handshake()
        {
            socket.ReceiveTimeout = 15000;
            string version = Encoding.ASCII.GetString(Take(12));
            if (!version.StartsWith("RFB 003.", StringComparison.Ordinal))
                throw new IOException("the socket does not speak VNC");
            Send(Encoding.ASCII.GetBytes("RFB 003.008\n"));
            int kinds = Take(1)[0];
            if (kinds == 0)
                throw new IOException("QEMU refused the connection");
            byte[] offered = Take(kinds);
            if (Array.IndexOf(offered, (byte)1) < 0)
                throw new IOException("QEMU asks for a password, which vMac-M's own start does not set");
            Send(new byte[] { 1 });
            if (S32(Take(4), 0) != 0)
                throw new IOException("QEMU refused the connection");
            Send(new byte[] { 1 }); // shared: another reader stays connected
            byte[] init = Take(24);
            Width = U16(init, 0);
            Height = U16(init, 2);
            Take(S32(init, 20));
            Pixels = new byte[Math.Max(1, Width) * Math.Max(1, Height) * 4];
            // 32 bits a pixel, little-endian, red at bit 16: the bytes come as blue, green, red, unused.
            Send(new byte[] { 0, 0, 0, 0, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0 });
            int[] encodings = { Raw, DesktopSize, ExtendedDesktopSize, LastRect };
            var set = new byte[4 + encodings.Length * 4];
            set[0] = 2;
            set[3] = (byte)encodings.Length;
            for (int i = 0; i < encodings.Length; i++)
            {
                set[4 + i * 4] = (byte)(encodings[i] >> 24);
                set[5 + i * 4] = (byte)(encodings[i] >> 16);
                set[6 + i * 4] = (byte)(encodings[i] >> 8);
                set[7 + i * 4] = (byte)encodings[i];
            }
            Send(set);
            socket.ReceiveTimeout = 0;
            Ask(false);
        }

        /// <summary>Asks for the screen: all of it, or what changes from now on.</summary>
        void Ask(bool changesOnly)
        {
            int w = Width, h = Height;
            Send(new byte[] { 3, (byte)(changesOnly ? 1 : 0), 0, 0, 0, 0, (byte)(w >> 8), (byte)w, (byte)(h >> 8), (byte)h });
        }

        /// <summary>
        /// Asks QEMU to give the VM's display another size, where its display takes one from its
        /// viewer: @width by @height pixels, at @scale120 pixels a point in 120ths (120 at 1x,
        /// 240 at 2x; 0 leaves the scale to macOS), which vMac-M's QEMU passes on to the display.
        /// False where this QEMU's display has a size of its own.
        /// </summary>
        public bool RequestSize(int width, int height, int scale120 = 0)
        {
            if (!canResize || closed || width < 640 || height < 480)
                return false;
            var m = new byte[8 + 16];
            m[0] = 251;
            m[2] = (byte)(width >> 8);
            m[3] = (byte)width;
            m[4] = (byte)(height >> 8);
            m[5] = (byte)height;
            m[6] = 1; // one screen
            m[16] = (byte)(width >> 8);
            m[17] = (byte)width;
            m[18] = (byte)(height >> 8);
            m[19] = (byte)height;
            // The screen's flags, which the protocol leaves to the two ends: the scale.
            m[22] = (byte)(scale120 >> 8);
            m[23] = (byte)scale120;
            try
            {
                Send(m);
                return true;
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                return false;
            }
        }

        void Resize(int width, int height)
        {
            if (width == Width && height == Height)
                return;
            lock (Gate)
            {
                Width = width;
                Height = height;
                Pixels = new byte[Math.Max(1, width) * Math.Max(1, height) * 4];
            }
            Resized?.Invoke();
        }

        void Read()
        {
            var head = new byte[12];
            var row = new byte[0];
            try
            {
                while (!closed)
                {
                    int type = Take(1)[0];
                    switch (type)
                    {
                        case 0:
                        {
                            byte[] h = Take(3);
                            int rects = U16(h, 1);
                            bool resized = false;
                            for (int i = 0; i < rects; i++)
                            {
                                Fill(head, 0, 12);
                                int x = U16(head, 0), y = U16(head, 2), w = U16(head, 4), ht = U16(head, 6), encoding = S32(head, 8);
                                if (encoding == LastRect)
                                    break;
                                if (encoding == DesktopSize)
                                {
                                    Resize(w, ht);
                                    resized = true;
                                }
                                else if (encoding == ExtendedDesktopSize)
                                {
                                    int screens = Take(4)[0];
                                    Take(screens * 16);
                                    canResize = true;
                                    // y is the answer to a request of this viewer: 0 took it; the size is the display's either way.
                                    if (w > 0 && ht > 0)
                                    {
                                        resized |= w != Width || ht != Height;
                                        Resize(w, ht);
                                    }
                                }
                                else if (encoding == Raw)
                                {
                                    if (row.Length < w * 4)
                                        row = new byte[w * 4];
                                    for (int line = 0; line < ht; line++)
                                    {
                                        Fill(row, 0, w * 4);
                                        lock (Gate)
                                        {
                                            if (y + line < Height && x < Width)
                                                Buffer.BlockCopy(row, 0, Pixels, ((y + line) * Width + x) * 4, Math.Min(w, Width - x) * 4);
                                        }
                                    }
                                    Updated?.Invoke(new Rectangle(x, y, w, ht));
                                }
                                else
                                    throw new IOException("QEMU sent a picture in a form vMac-M did not ask for");
                            }
                            // After a new size the whole screen comes again; else what changes next.
                            Ask(!resized);
                            break;
                        }
                        case 1:
                        {
                            byte[] h = Take(5);
                            Take(U16(h, 3) * 6);
                            break;
                        }
                        case 2:
                            break;
                        case 3:
                        {
                            byte[] h = Take(7);
                            Take(S32(h, 3));
                            break;
                        }
                        default:
                            throw new IOException("QEMU sent a message vMac-M does not know");
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                if (!closed)
                {
                    closed = true;
                    Lost?.Invoke();
                }
            }
        }

        public void Dispose()
        {
            closed = true;
            try
            {
                stream.Dispose();
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>
    /// The mark that the vMac-M app holds a VM the service started, or a job's VM, for as long as it
    /// shows one of its apps: the app's process ID in the VM's folder. The service lets go of the
    /// VM's agent while the mark stands, since macOS's agent takes one program at a time, and
    /// takes it up again once the mark is gone or the app has ended.
    /// </summary>
    public static class AppLease
    {
        static string FileOf(Vm vm) => Path.Combine(vm.Dir, "app.lease");

        public static void Take(Vm vm)
        {
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
                File.WriteAllText(FileOf(vm), self.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        public static void Release(Vm vm)
        {
            try
            {
                File.Delete(FileOf(vm));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: {e.Message}");
            }
        }

        /// <summary>The process that holds the VM, where it still runs; 0 where none does.</summary>
        public static int Holder(Vm vm)
        {
            try
            {
                string f = FileOf(vm);
                if (!File.Exists(f) || !int.TryParse(File.ReadAllText(f).Trim(), out int pid))
                    return 0;
                return Native.ProcessRunning(pid) ? pid : 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return 0;
            }
        }

        public static bool Held(Vm vm) => Holder(vm) != 0;

        public static bool IsMine(Vm vm)
        {
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
                return Holder(vm) == self.Id;
        }
    }
}
