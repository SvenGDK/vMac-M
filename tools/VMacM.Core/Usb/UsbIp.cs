// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace VMacM.Usb
{
    /// <summary>A device a USB/IP server exports, as its reply to the import describes it.</summary>
    public sealed class UsbIpDevice
    {
        public string Path;
        public string BusId;
        public uint BusNum;
        public uint DevNum;
        /// <summary>Linux's speeds: 1 low, 2 full, 3 high, 4 wireless, 5 super, 6 super+.</summary>
        public uint Speed;
        public ushort VendorId;
        public ushort ProductId;
        public ushort BcdDevice;
        public byte DeviceClass;
        public byte DeviceSubClass;
        public byte DeviceProtocol;
        public byte ConfigurationValue;
        public byte NumConfigurations;
        public byte NumInterfaces;
    }

    /// <summary>
    /// One transfer (an URB) to the device: a request, and once the server answered, its result.
    /// Isochronous transfers carry a length for each packet and get a result for each.
    /// </summary>
    public sealed class UsbIpTransfer
    {
        /// <summary>The endpoint's address: its number, with 0x80 for IN.</summary>
        public byte Endpoint;
        /// <summary>The setup packet of a control transfer (endpoint 0 or 0x80), 8 bytes.</summary>
        public byte[] Setup;
        /// <summary>What an OUT transfer sends.</summary>
        public byte[] Data;
        /// <summary>How much an IN transfer takes at most.</summary>
        public int Length;
        /// <summary>The endpoint's interval; the server takes a transfer with one for an interrupt transfer, without for bulk.</summary>
        public int Interval;
        /// <summary>The length of each packet of an isochronous transfer, or null.</summary>
        public int[] IsoLengths;
        /// <summary>An IN transfer that ends short fails, instead of returning what came.</summary>
        public bool ShortNotOk;
        /// <summary>Anything the owner keeps with it.</summary>
        public object Tag;
        /// <summary>Runs on the client's reading thread once the server answered, or the connection ended.</summary>
        public Action<UsbIpTransfer> Completed;

        public bool In => (Endpoint & 0x80) != 0;
        public bool IsIso => IsoLengths != null;

        // The result
        public uint Seq { get; internal set; }
        /// <summary>0, or a negative Linux error number (UsbIp.ENOENT and the others).</summary>
        public int Status { get; internal set; }
        public int ActualLength { get; internal set; }
        /// <summary>What an IN transfer brought; for an isochronous one, each packet's data one after another.</summary>
        public byte[] Result { get; internal set; }
        public int[] IsoActual { get; internal set; }
        public int[] IsoStatus { get; internal set; }
        /// <summary>The transfer was unlinked before the server finished it.</summary>
        public bool Unlinked { get; internal set; }
    }

    /// <summary>
    /// A client of the USB/IP protocol (docs.kernel.org/usb/usbip_protocol.html), as Linux's
    /// vhci-hcd speaks it: it imports one device a server exports, and passes transfers to it.
    /// usbipd-win is the server on Windows. All numbers on the wire are big-endian.
    /// </summary>
    public sealed class UsbIpClient : IUsbTransport
    {
        public const int Port = 3240;
        const ushort Version = 0x0111;
        const uint CmdSubmit = 1, CmdUnlink = 2, RetSubmit = 3, RetUnlink = 4;
        const int HeaderSize = 48;

        // Linux error numbers the server answers with
        public const int ENOENT = -2, EPIPE = -32, ECONNRESET = -104, ESHUTDOWN = -108, EOVERFLOW = -75, ETIMEDOUT = -110,
            ETIME = -62, EPROTO = -71, EILSEQ = -84, EREMOTEIO = -121, EINPROGRESS = -115, EINVAL = -22, EXDEV = -18;

        readonly TcpClient tcp;
        readonly NetworkStream stream;
        readonly object writeLock = new object();
        readonly object stateLock = new object();
        readonly Dictionary<uint, UsbIpTransfer> pending = new Dictionary<uint, UsbIpTransfer>();
        readonly Thread reader;
        uint nextSeq;
        bool closed;
        uint devId;

        public UsbIpDevice Device { get; }

        /// <summary>Raised once, as the connection ends: the device left, the server stopped, or this client closed.</summary>
        public event Action<Exception> Closed;

        public bool Isochronous => true;

        /// <summary>usbipd-win resets no port for a client: the device keeps its configuration.</summary>
        public bool Reset() => false;

        UsbIpClient(TcpClient tcp, UsbIpDevice device)
        {
            this.tcp = tcp;
            stream = tcp.GetStream();
            Device = device;
            devId = (device.BusNum << 16) | (device.DevNum & 0xffff);
            reader = new Thread(Read) { IsBackground = true, Name = "USB/IP " + device.BusId };
        }

        /// <summary>
        /// Imports a device from the server at host:port, by its bus ID ("1-3"). The server takes the
        /// device from Windows for this connection, and gives it back as the connection ends.
        /// </summary>
        /// <param name="attachedElsewhere">whether usbipd-win names a client that has the device: a busy answer then means that client; else Windows keeps the device busy.</param>
        public static UsbIpClient Import(string busId, string host = "127.0.0.1", int port = Port, int timeoutMs = 30000, bool attachedElsewhere = false)
        {
            var tcp = new TcpClient { NoDelay = true, ReceiveTimeout = timeoutMs, SendTimeout = timeoutMs };
            try
            {
                tcp.Connect(host, port);
                NetworkStream s = tcp.GetStream();
                var request = new byte[8 + 32];
                PutU16(request, 0, Version);
                PutU16(request, 2, 0x8003); // OP_REQ_IMPORT
                byte[] id = Encoding.ASCII.GetBytes(busId);
                if (id.Length >= 32)
                    throw new VMacException($"{busId} is no bus ID of a USB device.");
                Array.Copy(id, 0, request, 8, id.Length);
                s.Write(request, 0, request.Length);
                byte[] reply = ReadExactly(s, 8);
                uint status = GetU32(reply, 4);
                if (GetU16(reply, 2) != 0x0003)
                    throw new VMacException("usbipd-win answered the import with an unknown reply.");
                if (status != 0)
                    throw ImportFailure(status, busId, attachedElsewhere);
                byte[] d = ReadExactly(s, 312);
                var device = new UsbIpDevice
                {
                    Path = CString(d, 0, 256),
                    BusId = CString(d, 256, 32),
                    BusNum = GetU32(d, 288),
                    DevNum = GetU32(d, 292),
                    Speed = GetU32(d, 296),
                    VendorId = GetU16(d, 300),
                    ProductId = GetU16(d, 302),
                    BcdDevice = GetU16(d, 304),
                    DeviceClass = d[306],
                    DeviceSubClass = d[307],
                    DeviceProtocol = d[308],
                    ConfigurationValue = d[309],
                    NumConfigurations = d[310],
                    NumInterfaces = d[311],
                };
                // Transfers can take long: a bulk read waits for the device as long as the guest wants.
                tcp.ReceiveTimeout = 0;
                tcp.SendTimeout = 0;
                var client = new UsbIpClient(tcp, device);
                client.reader.Start();
                return client;
            }
            catch (Exception e) when (e is SocketException || e is IOException)
            {
                tcp.Close();
                throw new VMacException($"usbipd-win does not answer ({e.Message}). Check that its service, USBIP Device Host, runs.", e);
            }
            catch
            {
                tcp.Close();
                throw;
            }
        }

        /// <summary>Why usbipd-win did not give a device to this client, by the status of its answer (usbipd-win's ConnectedClient).</summary>
        static VMacException ImportFailure(uint status, string busId, bool attachedElsewhere)
        {
            switch (status)
            {
                case 2:
                    // Busy: another client has the device, or Windows refused its restart while a program keeps it open.
                    return new VMacException(attachedElsewhere
                        ? $"Another computer or VM has the USB device {busId} already."
                        : $"Windows keeps the USB device {busId} busy: close the programs that use it, then connect it again.");
                case 4:
                    return new VMacException($"There is no shared USB device {busId}: it was unplugged, or it is no longer shared.");
                case 3:
                    // Windows started the device anew, and it came back with a driver of Windows, not usbipd-win's.
                    return new UsbHeldException($"Windows' driver of the USB device {busId} does not let go of it.");
                case 1:
                    return new VMacException($"Windows still uses the USB device {busId}: close the programs that use it, then connect it again.");
                default:
                    return new VMacException($"usbipd-win could not take the USB device {busId} from Windows (status {status}).");
            }
        }

        /// <summary>Sends a transfer; its Completed runs once the server answered it.</summary>
        public void Submit(UsbIpTransfer t)
        {
            bool control = (t.Endpoint & 0x0f) == 0;
            int length = t.In ? (t.IsIso ? Sum(t.IsoLengths) : t.Length) : (t.Data?.Length ?? 0);
            int packets = t.IsIso ? t.IsoLengths.Length : 0;
            var message = new byte[HeaderSize + (t.In ? 0 : length) + packets * 16];
            lock (stateLock)
            {
                if (closed)
                    throw new IOException("The USB device is gone.");
                t.Seq = ++nextSeq == 0 ? ++nextSeq : nextSeq;
                pending[t.Seq] = t;
            }
            PutU32(message, 0, CmdSubmit);
            PutU32(message, 4, t.Seq);
            PutU32(message, 8, devId);
            PutU32(message, 12, t.In ? 1u : 0u);
            PutU32(message, 16, (uint)(t.Endpoint & 0x0f));
            // Linux's flags: URB_SHORT_NOT_OK, URB_ISO_ASAP, URB_DIR_IN
            uint flags = (t.ShortNotOk && t.In ? 0x1u : 0u) | (t.IsIso ? 0x2u : 0u) | (t.In ? 0x200u : 0u);
            PutU32(message, 20, flags);
            PutU32(message, 24, (uint)length);
            PutU32(message, 28, 0); // start_frame
            // number_of_packets: the server takes a transfer with packets for an isochronous one
            PutU32(message, 32, t.IsIso ? (uint)packets : 0xffffffffu);
            PutU32(message, 36, control ? 0u : (uint)Math.Max(0, t.Interval));
            if (control)
            {
                if (t.Setup == null || t.Setup.Length != 8)
                    throw new ArgumentException("A control transfer needs its 8-byte setup packet.");
                Array.Copy(t.Setup, 0, message, 40, 8);
            }
            int at = HeaderSize;
            if (!t.In && length > 0)
            {
                Array.Copy(t.Data, 0, message, at, length);
                at += length;
            }
            if (t.IsIso)
            {
                int offset = 0;
                foreach (int l in t.IsoLengths)
                {
                    PutU32(message, at, (uint)offset);
                    PutU32(message, at + 4, (uint)l);
                    at += 16;
                    offset += l;
                }
            }
            try
            {
                lock (writeLock)
                    stream.Write(message, 0, message.Length);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                lock (stateLock)
                    pending.Remove(t.Seq);
                throw new IOException("The USB device is gone.", e);
            }
        }

        /// <summary>
        /// Asks the server to drop a transfer that has not finished. Its Completed runs either with
        /// its result, where the server was quicker, or as unlinked.
        /// </summary>
        public void Unlink(UsbIpTransfer t)
        {
            var message = new byte[HeaderSize];
            uint seq;
            lock (stateLock)
            {
                if (closed || !pending.ContainsKey(t.Seq))
                    return;
                seq = ++nextSeq == 0 ? ++nextSeq : nextSeq;
                // The unlink's reply names only the unlink: which transfer it dropped comes from this.
                unlinks[seq] = t.Seq;
            }
            PutU32(message, 0, CmdUnlink);
            PutU32(message, 4, seq);
            PutU32(message, 8, devId);
            PutU32(message, 12, t.In ? 1u : 0u);
            PutU32(message, 16, (uint)(t.Endpoint & 0x0f));
            PutU32(message, 20, t.Seq);
            try
            {
                lock (writeLock)
                    stream.Write(message, 0, message.Length);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                // The connection ended: its end completes every transfer.
            }
        }

        readonly Dictionary<uint, uint> unlinks = new Dictionary<uint, uint>();

        void Read()
        {
            Exception why = null;
            try
            {
                var header = new byte[HeaderSize];
                while (true)
                {
                    ReadInto(stream, header, HeaderSize);
                    uint command = GetU32(header, 0);
                    uint seq = GetU32(header, 4);
                    if (command == RetSubmit)
                    {
                        int status = (int)GetU32(header, 20);
                        int actual = (int)GetU32(header, 24);
                        int packets = (int)GetU32(header, 32);
                        UsbIpTransfer t;
                        lock (stateLock)
                        {
                            pending.TryGetValue(seq, out t);
                            pending.Remove(seq);
                        }
                        // The data follows for IN transfers; isochronous ones then have their packets' results.
                        bool incoming = t?.In ?? GetU32(header, 12) == 1;
                        byte[] data = incoming && actual > 0 ? ReadExactly(stream, actual) : null;
                        int[] isoActual = null, isoStatus = null;
                        if (packets > 0 && packets != -1 && (t == null || t.IsIso))
                        {
                            byte[] desc = ReadExactly(stream, packets * 16);
                            isoActual = new int[packets];
                            isoStatus = new int[packets];
                            for (int i = 0; i < packets; i++)
                            {
                                isoActual[i] = (int)GetU32(desc, i * 16 + 8);
                                isoStatus[i] = (int)GetU32(desc, i * 16 + 12);
                            }
                        }
                        if (t == null)
                            continue; // unlinked meanwhile: nobody waits for it
                        t.Status = status;
                        t.ActualLength = actual;
                        t.Result = data ?? new byte[0];
                        t.IsoActual = isoActual;
                        t.IsoStatus = isoStatus;
                        Complete(t);
                    }
                    else if (command == RetUnlink)
                    {
                        int status = (int)GetU32(header, 20);
                        UsbIpTransfer t = null;
                        lock (stateLock)
                        {
                            if (unlinks.TryGetValue(seq, out uint target))
                            {
                                unlinks.Remove(seq);
                                // ECONNRESET: the server dropped it, and sends no reply of the transfer.
                                if (status == ECONNRESET && pending.TryGetValue(target, out t))
                                    pending.Remove(target);
                            }
                        }
                        if (t != null)
                        {
                            t.Unlinked = true;
                            t.Status = ECONNRESET;
                            t.ActualLength = 0;
                            t.Result = new byte[0];
                            Complete(t);
                        }
                    }
                    else
                        throw new IOException($"usbipd-win sent an unknown message ({command}).");
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                why = e;
            }
            finally
            {
                Close(why);
            }
        }

        static void Complete(UsbIpTransfer t)
        {
            try
            {
                t.Completed?.Invoke(t);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException || e is InvalidOperationException)
            {
                // The other side of the bridge is gone; its end follows.
                Log.Info("USB: a completion was not delivered: " + e.Message);
            }
        }

        void Close(Exception why)
        {
            List<UsbIpTransfer> left;
            lock (stateLock)
            {
                if (closed)
                    return;
                closed = true;
                left = new List<UsbIpTransfer>(pending.Values);
                pending.Clear();
            }
            try
            {
                tcp.Close();
            }
            catch (SocketException)
            {
            }
            foreach (UsbIpTransfer t in left)
            {
                t.Status = ESHUTDOWN;
                t.ActualLength = 0;
                t.Result = new byte[0];
                Complete(t);
            }
            Closed?.Invoke(why);
        }

        public void Dispose() => Close(null);

        // ------------------------------------------------------------------ the wire

        static byte[] ReadExactly(Stream s, int count)
        {
            var b = new byte[count];
            ReadInto(s, b, count);
            return b;
        }

        static void ReadInto(Stream s, byte[] b, int count)
        {
            for (int at = 0; at < count;)
            {
                int n = s.Read(b, at, count - at);
                if (n <= 0)
                    throw new IOException("The USB/IP connection ended.");
                at += n;
            }
        }

        static int Sum(int[] values)
        {
            int s = 0;
            foreach (int v in values)
                s += v;
            return s;
        }

        static string CString(byte[] b, int at, int max)
        {
            int end = at;
            while (end < at + max && b[end] != 0)
                end++;
            return Encoding.UTF8.GetString(b, at, end - at);
        }

        internal static ushort GetU16(byte[] b, int at) => (ushort)(b[at] << 8 | b[at + 1]);

        internal static uint GetU32(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);

        static void PutU16(byte[] b, int at, ushort v)
        {
            b[at] = (byte)(v >> 8);
            b[at + 1] = (byte)v;
        }

        static void PutU32(byte[] b, int at, uint v)
        {
            b[at] = (byte)(v >> 24);
            b[at + 1] = (byte)(v >> 16);
            b[at + 2] = (byte)(v >> 8);
            b[at + 3] = (byte)v;
        }
    }
}
