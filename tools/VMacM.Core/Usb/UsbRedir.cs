// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using VMacM.Cli;

namespace VMacM.Usb
{
    /// <summary>
    /// The host's end of the usbredir protocol (usbredirproto.h, version 0.8), on top of a device of
    /// this PC (IUsbTransport: through usbipd-win, or through libusb0 for an iPhone): QEMU's usb-redir
    /// device talks to this as to usbredirhost, and this passes each request on as a transfer. It
    /// keeps the device's endpoints and interfaces, as the descriptors of its current configuration
    /// and alternate settings describe them, streams the isochronous and interrupt endpoints QEMU
    /// starts, and drops transfers QEMU cancels.
    /// </summary>
    public sealed class UsbRedirBridge : IDisposable
    {
        // Packet types
        const uint Hello = 0, DeviceConnect = 1, DeviceDisconnect = 2, Reset = 3, InterfaceInfo = 4, EpInfo = 5,
            SetConfiguration = 6, GetConfiguration = 7, ConfigurationStatus = 8, SetAltSetting = 9, GetAltSetting = 10,
            AltSettingStatus = 11, StartIsoStream = 12, StopIsoStream = 13, IsoStreamStatus = 14,
            StartInterruptReceiving = 15, StopInterruptReceiving = 16, InterruptReceivingStatus = 17,
            AllocBulkStreams = 18, FreeBulkStreams = 19, BulkStreamsStatus = 20, CancelDataPacket = 21,
            FilterReject = 22, FilterFilter = 23, DeviceDisconnectAck = 24, StartBulkReceiving = 25, StopBulkReceiving = 26,
            ControlPacket = 100, BulkPacket = 101, IsoPacket = 102, InterruptPacket = 103;

        // Statuses
        const byte Success = 0, Cancelled = 1, Inval = 2, IoError = 3, Stall = 4, Timeout = 5, Babble = 6;

        // Capabilities: connect_device_version, ep_info_max_packet_size, 64bits_ids, 32bits_bulk_length. The last
        // three are what QEMU needs for a device on its xHCI controller.
        const uint OurCaps = (1u << 1) | (1u << 4) | (1u << 5) | (1u << 6);
        const int MaxPacket = 64 << 20;

        readonly Stream qemu;
        readonly IUsbTransport device;
        readonly Action<string> log;
        readonly object writeLock = new object();
        readonly object stateLock = new object();
        readonly ManualResetEvent ended = new ManualResetEvent(false);
        readonly Dictionary<ulong, UsbIpTransfer> inFlight = new Dictionary<ulong, UsbIpTransfer>();
        readonly Dictionary<byte, EndpointStream> streams = new Dictionary<byte, EndpointStream>();
        readonly Dictionary<byte, byte> altSettings = new Dictionary<byte, byte>();
        readonly Dictionary<byte, Endpoint> endpoints = new Dictionary<byte, Endpoint>();
        readonly List<Interface> interfaces = new List<Interface>();
        bool ids64;
        uint peerCaps;
        byte[] deviceDescriptor;
        readonly Dictionary<byte, byte[]> configurations = new Dictionary<byte, byte[]>();
        byte configuration;
        volatile bool closing;

        /// <summary>
        /// A line for each packet of QEMU and each answer to it, without the data they carry, in the
        /// file the environment variable VMACM_USB_TRACE names: it shows what macOS asks of a device
        /// that does not work, and what the device says. Null where the variable names none.
        /// </summary>
        readonly TextWriter trace = OpenTrace();

        static TextWriter OpenTrace()
        {
            string file = Environment.GetEnvironmentVariable("VMACM_USB_TRACE");
            if (string.IsNullOrWhiteSpace(file))
                return null;
            try
            {
                var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                return TextWriter.Synchronized(new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                return null;
            }
        }

        void Trace(string line)
        {
            try
            {
                trace?.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + line);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException)
            {
            }
        }

        static readonly Dictionary<uint, string> PacketNames = new Dictionary<uint, string>
        {
            [Hello] = "hello", [DeviceConnect] = "device-connect", [DeviceDisconnect] = "device-disconnect", [Reset] = "reset",
            [InterfaceInfo] = "interface-info", [EpInfo] = "ep-info", [SetConfiguration] = "set-configuration",
            [GetConfiguration] = "get-configuration", [ConfigurationStatus] = "configuration-status", [SetAltSetting] = "set-alt-setting",
            [GetAltSetting] = "get-alt-setting", [AltSettingStatus] = "alt-setting-status", [StartIsoStream] = "start-iso-stream",
            [StopIsoStream] = "stop-iso-stream", [IsoStreamStatus] = "iso-stream-status", [StartInterruptReceiving] = "start-interrupt-receiving",
            [StopInterruptReceiving] = "stop-interrupt-receiving", [InterruptReceivingStatus] = "interrupt-receiving-status",
            [AllocBulkStreams] = "alloc-bulk-streams", [FreeBulkStreams] = "free-bulk-streams", [BulkStreamsStatus] = "bulk-streams-status",
            [CancelDataPacket] = "cancel", [FilterReject] = "filter-reject", [FilterFilter] = "filter", [DeviceDisconnectAck] = "device-disconnect-ack",
            [StartBulkReceiving] = "start-bulk-receiving", [StopBulkReceiving] = "stop-bulk-receiving", [ControlPacket] = "control",
            [BulkPacket] = "bulk", [IsoPacket] = "iso", [InterruptPacket] = "interrupt",
        };

        static readonly string[] StatusNames = { "ok", "cancelled", "invalid", "io-error", "stall", "timeout", "babble" };

        static string StatusName(byte status) => status < StatusNames.Length ? StatusNames[status] : "status " + status;

        /// <summary>A packet for the trace: its kind, its ID, and what its header says, never its data.</summary>
        void Trace(bool fromQemu, uint type, ulong id, byte[] b)
        {
            var line = new StringBuilder(fromQemu ? "macOS  " : "device ");
            line.Append(PacketNames.TryGetValue(type, out string name) ? name : "type " + type).Append(" #").Append(id);
            switch (type)
            {
                case ControlPacket when b.Length >= 10:
                    line.Append($" ep {b[0]:x2} request {b[2]:x2}.{b[1]:x2} value {b[4] | b[5] << 8:x4} index {b[6] | b[7] << 8:x4} length {b[8] | b[9] << 8}");
                    if (!fromQemu)
                        line.Append(' ').Append(StatusName(b[3]));
                    break;
                case BulkPacket when b.Length >= 10:
                    line.Append($" ep {b[0]:x2} length {(b[2] | b[3] << 8) | (b[8] | b[9] << 8) << 16}");
                    if (!fromQemu)
                        line.Append(' ').Append(StatusName(b[1]));
                    break;
                case InterruptPacket when b.Length >= 4:
                case IsoPacket when b.Length >= 4:
                    line.Append($" ep {b[0]:x2} length {b[2] | b[3] << 8}");
                    if (!fromQemu)
                        line.Append(' ').Append(StatusName(b[1]));
                    break;
                case SetConfiguration when b.Length >= 1:
                    line.Append($" {b[0]}");
                    break;
                case ConfigurationStatus when b.Length >= 2:
                    line.Append($" {b[1]} {StatusName(b[0])}");
                    break;
                case SetAltSetting when b.Length >= 2:
                    line.Append($" interface {b[0]} setting {b[1]}");
                    break;
                case AltSettingStatus when b.Length >= 3:
                    line.Append($" interface {b[1]} setting {b[2]} {StatusName(b[0])}");
                    break;
                case GetAltSetting when b.Length >= 1:
                    line.Append($" interface {b[0]}");
                    break;
                case StartIsoStream when b.Length >= 1:
                case StopIsoStream when b.Length >= 1:
                case StartInterruptReceiving when b.Length >= 1:
                case StopInterruptReceiving when b.Length >= 1:
                    line.Append($" ep {b[0]:x2}");
                    break;
                case IsoStreamStatus when b.Length >= 2:
                case InterruptReceivingStatus when b.Length >= 2:
                    line.Append($" ep {b[1]:x2} {StatusName(b[0])}");
                    break;
                case DeviceConnect when b.Length >= 8:
                    line.Append($" speed {b[0]} class {b[1]:x2}.{b[2]:x2}.{b[3]:x2} id {b[4] | b[5] << 8:x4}:{b[6] | b[7] << 8:x4}");
                    break;
            }
            Trace(line.ToString());
        }

        /// <summary>The bridge ended because the device left Windows' USB: unplugged, or starting anew as another kind of device.</summary>
        public bool DeviceLeft { get; private set; }

        /// <summary>Runs once the device has answered with its descriptors and QEMU knows of it: the guest sees it from then on.</summary>
        public Action Connected;

        /// <summary>
        /// The device did not answer the requests for its descriptors: Windows started it anew as
        /// usbipd-win took it, and it is not there yet, or a driver of Windows has it again.
        /// </summary>
        public bool DeviceSilent { get; private set; }

        sealed class Endpoint
        {
            public byte Address;
            public byte Type; // 0 control, 1 isochronous, 2 bulk, 3 interrupt
            public byte Interval;
            public byte Interface;
            public int MaxPacketSize;
        }

        sealed class Interface
        {
            public byte Number;
            public byte Class;
            public byte SubClass;
            public byte Protocol;
        }

        /// <summary>An isochronous stream or the receiving of an interrupt endpoint that QEMU started.</summary>
        sealed class EndpointStream
        {
            public byte Endpoint;
            public bool Iso;
            public int PacketsPerUrb;
            public int Urbs;
            public int PacketSize;
            public bool Running;
            public readonly List<UsbIpTransfer> Outstanding = new List<UsbIpTransfer>();
            /// <summary>An OUT stream's packets, until they fill a transfer.</summary>
            public readonly List<byte[]> Queued = new List<byte[]>();
        }

        /// <summary>What QEMU and the device said of themselves, for the log.</summary>
        public string PeerVersion { get; private set; }

        long controls, bulkIn, bulkOut, interruptIn, interruptOut, isoIn, isoOut, isoPackets, failures;

        /// <summary>What went through the bridge, for the log.</summary>
        public string Statistics =>
            $"{controls} control transfers; bulk {Output.Bytes(bulkIn)} in, {Output.Bytes(bulkOut)} out; " +
            $"interrupt {Output.Bytes(interruptIn)} in, {Output.Bytes(interruptOut)} out; " +
            $"isochronous {Output.Bytes(isoIn)} in ({isoPackets} packets), {Output.Bytes(isoOut)} out; {failures} failed";

        void Count(ref long counter, long bytes, int status)
        {
            Interlocked.Add(ref counter, bytes);
            if (status != 0 && status != UsbIpClient.EXDEV && status != UsbIpClient.EREMOTEIO)
                Interlocked.Increment(ref failures);
        }

        public UsbRedirBridge(Stream qemu, IUsbTransport device, Action<string> log)
        {
            this.qemu = qemu;
            this.device = device;
            this.log = log ?? (_ => { });
            device.Closed += e =>
            {
                if (!closing)
                {
                    DeviceLeft = true;
                    this.log("the device left Windows' USB: " + (e?.Message ?? "the connection ended"));
                    Trace("the device left Windows' USB: " + (e?.Message ?? "the connection ended"));
                }
                End(true);
            };
        }

        /// <summary>Runs until QEMU or the device goes away. Returns why it ended.</summary>
        public string Run()
        {
            string why = "QEMU closed the connection";
            try
            {
                ReadHello();
                try
                {
                    ReadDescriptors();
                }
                catch (IOException)
                {
                    DeviceSilent = true;
                    throw;
                }
                Announce();
                Connected?.Invoke();
                var thread = new Thread(ReadLoop) { IsBackground = true, Name = "usbredir " + device.Device.BusId };
                thread.Start();
                ended.WaitOne();
                if (lastError != null)
                    why = lastError;
            }
            catch (Exception e) when (e is IOException || e is VMacException || e is SocketException || e is ObjectDisposedException)
            {
                why = e.Message;
            }
            finally
            {
                End(false);
            }
            return why;
        }

        string lastError;

        void ReadLoop()
        {
            try
            {
                int headerSize = ids64 ? 16 : 12;
                var header = new byte[headerSize];
                while (!closing)
                {
                    ReadInto(qemu, header, headerSize);
                    uint type = U32(header, 0);
                    int length = (int)U32(header, 4);
                    ulong id = ids64 ? U64(header, 8) : U32(header, 8);
                    if (length < 0 || length > MaxPacket)
                        throw new IOException($"QEMU sent a packet of {length} bytes.");
                    var body = new byte[length];
                    ReadInto(qemu, body, length);
                    Dispatch(type, id, body);
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                if (!closing)
                    lastError = e.Message;
            }
            catch (Exception e)
            {
                lastError = "the bridge failed: " + e;
                log(lastError);
            }
            finally
            {
                End(false);
            }
        }

        void End(bool deviceGone)
        {
            lock (stateLock)
            {
                if (closing)
                    return;
                closing = true;
            }
            if (deviceGone)
            {
                // QEMU detaches the device from the guest, as an unplug.
                try
                {
                    Send(DeviceDisconnect, 0, new byte[0]);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
                {
                }
            }
            try
            {
                qemu.Dispose();
            }
            catch (IOException)
            {
            }
            device.Dispose();
            trace?.Dispose();
            ended.Set();
        }

        public void Dispose() => End(false);

        // --------------------------------------------------------------- hello

        void ReadHello()
        {
            // Both sides start with a hello with 32-bit IDs, before they know each other's capabilities.
            var ours = new byte[64 + 4];
            byte[] version = Encoding.ASCII.GetBytes("vMac-M " + typeof(UsbRedirBridge).Assembly.GetName().Version.ToString(3));
            Array.Copy(version, ours, Math.Min(63, version.Length));
            Put32(ours, 64, OurCaps);
            var header = new byte[12];
            Put32(header, 0, Hello);
            Put32(header, 4, (uint)ours.Length);
            Put32(header, 8, 0);
            lock (writeLock)
            {
                qemu.Write(header, 0, header.Length);
                qemu.Write(ours, 0, ours.Length);
                qemu.Flush();
            }
            ReadInto(qemu, header, 12);
            uint type = U32(header, 0);
            int length = (int)U32(header, 4);
            if (type != Hello || length < 64 || length > 1024)
                throw new IOException("QEMU did not greet with a usbredir hello.");
            var hello = new byte[length];
            ReadInto(qemu, hello, length);
            int end = Array.IndexOf(hello, (byte)0, 0, 64);
            PeerVersion = Encoding.ASCII.GetString(hello, 0, end < 0 ? 64 : end);
            peerCaps = length >= 68 ? U32(hello, 64) : 0;
            ids64 = (peerCaps & (1u << 5)) != 0;
            uint needed = (1u << 4) | (1u << 5) | (1u << 6);
            if ((peerCaps & needed) != needed)
                throw new IOException("QEMU's usb-redir lacks what the xHCI controller needs (64-bit IDs, packet sizes, 32-bit bulk lengths).");
        }

        bool Both(int cap) => (peerCaps & (1u << cap)) != 0 && (OurCaps & (1u << cap)) != 0;

        // --------------------------------------------------------- descriptors

        /// <summary>Reads the device's descriptor and the descriptor of each of its configurations.</summary>
        void ReadDescriptors()
        {
            deviceDescriptor = ControlIn(0x80, 6, 0x0100, 0, 18);
            if (deviceDescriptor.Length < 18)
                throw new IOException("The device's descriptor is incomplete.");
            int count = deviceDescriptor[17];
            for (int i = 0; i < count; i++)
            {
                byte[] head = ControlIn(0x80, 6, (ushort)(0x0200 | i), 0, 9);
                if (head.Length < 9)
                    continue;
                int total = head[2] | head[3] << 8;
                byte[] full = total > 9 ? ControlIn(0x80, 6, (ushort)(0x0200 | i), 0, (ushort)total) : head;
                if (full.Length >= 9)
                    configurations[full[5]] = full;
            }
            configuration = device.Device.ConfigurationValue;
            if (configuration == 0 && configurations.Count > 0)
                configuration = 0;
            Layout();
        }

        /// <summary>The interfaces and endpoints of the current configuration, with each interface's current alternate setting.</summary>
        void Layout()
        {
            lock (stateLock)
            {
                interfaces.Clear();
                endpoints.Clear();
                if (configuration == 0 || !configurations.TryGetValue(configuration, out byte[] conf))
                    return;
                Interface current = null;
                bool selected = false;
                for (int at = 0; at + 2 <= conf.Length;)
                {
                    int len = conf[at];
                    byte kind = conf[at + 1];
                    if (len < 2 || at + len > conf.Length)
                        break;
                    if (kind == 4 && len >= 9) // interface
                    {
                        byte number = conf[at + 2], alt = conf[at + 3];
                        altSettings.TryGetValue(number, out byte want);
                        selected = alt == want;
                        if (selected)
                        {
                            current = new Interface { Number = number, Class = conf[at + 5], SubClass = conf[at + 6], Protocol = conf[at + 7] };
                            interfaces.Add(current);
                        }
                    }
                    else if (kind == 5 && len >= 7 && selected && current != null) // endpoint
                    {
                        byte address = conf[at + 2];
                        int raw = conf[at + 4] | conf[at + 5] << 8;
                        byte type = (byte)(conf[at + 3] & 3);
                        int size = raw & 0x7ff;
                        // High-bandwidth isochronous and interrupt endpoints of a high-speed device move up to three packets each microframe.
                        if (type == 1 || type == 3)
                            size *= 1 + ((raw >> 11) & 3);
                        var ep = new Endpoint { Address = address, Type = type, Interval = conf[at + 6], Interface = current.Number, MaxPacketSize = size };
                        // A SuperSpeed endpoint's companion says how many packets it bursts.
                        int next = at + len;
                        if (next + 6 <= conf.Length && conf[next + 1] == 0x30 && conf[next] >= 6)
                        {
                            int burst = conf[next + 2] + 1;
                            int mult = type == 1 ? (conf[next + 3] & 3) + 1 : 1;
                            if (type == 1 || type == 3)
                                ep.MaxPacketSize = (raw & 0x7ff) * burst * mult;
                        }
                        endpoints[address] = ep;
                    }
                    at += len;
                }
            }
        }

        static int Slot(byte address) => ((address & 0x80) >> 3) | (address & 0x0f);

        void SendInterfaceInfo()
        {
            var body = new byte[4 + 4 * 32];
            lock (stateLock)
            {
                Put32(body, 0, (uint)interfaces.Count);
                for (int i = 0; i < interfaces.Count && i < 32; i++)
                {
                    body[4 + i] = interfaces[i].Number;
                    body[36 + i] = interfaces[i].Class;
                    body[68 + i] = interfaces[i].SubClass;
                    body[100 + i] = interfaces[i].Protocol;
                }
            }
            Send(InterfaceInfo, 0, body);
        }

        void SendEpInfo()
        {
            bool sizes = Both(4);
            bool streamsCap = Both(0);
            var body = new byte[96 + (sizes ? 64 : 0) + (streamsCap ? 128 : 0)];
            for (int i = 0; i < 32; i++)
            {
                body[i] = 255; // invalid
                body[64 + i] = 255;
            }
            int mps0 = deviceDescriptor[7];
            foreach (int slot in new[] { 0, 16 })
            {
                body[slot] = 0;
                body[32 + slot] = 0;
                body[64 + slot] = 0;
                if (sizes)
                    Put16(body, 96 + slot * 2, (ushort)mps0);
            }
            lock (stateLock)
            {
                foreach (Endpoint ep in endpoints.Values)
                {
                    int slot = Slot(ep.Address);
                    body[slot] = ep.Type;
                    body[32 + slot] = ep.Interval;
                    body[64 + slot] = ep.Interface;
                    if (sizes)
                        Put16(body, 96 + slot * 2, (ushort)Math.Min(0xffff, ep.MaxPacketSize));
                }
            }
            Send(EpInfo, 0, body);
        }

        void Announce()
        {
            SendInterfaceInfo();
            SendEpInfo();
            UsbIpDevice d = device.Device;
            byte speed = d.Speed == 1 ? (byte)0 : d.Speed == 2 ? (byte)1 : d.Speed == 3 || d.Speed == 4 ? (byte)2 :
                d.Speed >= 5 ? (byte)3 : (byte)255;
            bool version = Both(1);
            var body = new byte[version ? 10 : 8];
            body[0] = speed;
            body[1] = deviceDescriptor[4];
            body[2] = deviceDescriptor[5];
            body[3] = deviceDescriptor[6];
            Put16(body, 4, (ushort)(deviceDescriptor[8] | deviceDescriptor[9] << 8));
            Put16(body, 6, (ushort)(deviceDescriptor[10] | deviceDescriptor[11] << 8));
            if (version)
                Put16(body, 8, (ushort)(deviceDescriptor[12] | deviceDescriptor[13] << 8));
            Send(DeviceConnect, 0, body);
            log($"connected {d.VendorId:x4}:{d.ProductId:x4} at {SpeedName(d.Speed)} speed to {PeerVersion}");
        }

        static string SpeedName(uint speed) => speed == 1 ? "low" : speed == 2 ? "full" : speed == 3 ? "high" : speed >= 5 ? "super" : "unknown";

        // ------------------------------------------------------------ dispatch

        void Dispatch(uint type, ulong id, byte[] body)
        {
            if (trace != null)
                Trace(true, type, id, body);
            switch (type)
            {
                case ControlPacket:
                    Control(id, body);
                    break;
                case BulkPacket:
                    Bulk(id, body);
                    break;
                case InterruptPacket:
                    InterruptOut(id, body);
                    break;
                case IsoPacket:
                    IsoOut(body);
                    break;
                case CancelDataPacket:
                    Cancel(id);
                    break;
                case SetConfiguration:
                    ThreadPool.QueueUserWorkItem(_ => SetConfig(id, body.Length > 0 ? body[0] : (byte)0));
                    break;
                case GetConfiguration:
                    Send(ConfigurationStatus, id, new[] { Success, configuration });
                    break;
                case SetAltSetting:
                    if (body.Length >= 2)
                    {
                        byte number = body[0], alt = body[1];
                        ThreadPool.QueueUserWorkItem(_ => SetAlt(id, number, alt));
                    }
                    break;
                case GetAltSetting:
                    if (body.Length >= 1)
                    {
                        byte alt;
                        lock (stateLock)
                            altSettings.TryGetValue(body[0], out alt);
                        bool known;
                        lock (stateLock)
                            known = interfaces.Any(i => i.Number == body[0]);
                        Send(AltSettingStatus, id, new[] { known ? Success : Inval, body[0], alt });
                    }
                    break;
                case StartIsoStream:
                    if (body.Length >= 3)
                        StartStream(id, body[0], true, body[1], body[2]);
                    break;
                case StopIsoStream:
                    if (body.Length >= 1)
                        StopStream(id, body[0], true);
                    break;
                case StartInterruptReceiving:
                    if (body.Length >= 1)
                        StartStream(id, body[0], false, 1, 2);
                    break;
                case StopInterruptReceiving:
                    if (body.Length >= 1)
                        StopStream(id, body[0], false);
                    break;
                case Reset:
                    DeviceReset();
                    break;
                case AllocBulkStreams:
                case FreeBulkStreams:
                    // No bulk streams: this end does not offer them, and QEMU asks only where it does.
                    Send(BulkStreamsStatus, id, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, Inval });
                    break;
                case DeviceDisconnectAck:
                case FilterFilter:
                case Hello:
                    break;
                default:
                    log($"QEMU sent a usbredir packet of type {type}, which this end does not know");
                    break;
            }
        }

        // ------------------------------------------------------------ transfers

        static byte Status(int errno)
        {
            switch (errno)
            {
                case 0:
                    return Success;
                case UsbIpClient.ENOENT:
                case UsbIpClient.ECONNRESET:
                    return Cancelled;
                case UsbIpClient.EPIPE:
                    return Stall;
                case UsbIpClient.EOVERFLOW:
                    return Babble;
                case UsbIpClient.ETIMEDOUT:
                case UsbIpClient.ETIME:
                    return Timeout;
                case UsbIpClient.EINVAL:
                    return Inval;
                default:
                    return IoError;
            }
        }

        void Track(ulong id, UsbIpTransfer t)
        {
            lock (stateLock)
                inFlight[id] = t;
        }

        void Untrack(ulong id)
        {
            lock (stateLock)
                inFlight.Remove(id);
        }

        void Control(ulong id, byte[] body)
        {
            if (body.Length < 10)
                return;
            byte endpoint = body[0], request = body[1], requestType = body[2];
            ushort value = (ushort)(body[4] | body[5] << 8), index = (ushort)(body[6] | body[7] << 8), length = (ushort)(body[8] | body[9] << 8);
            bool incoming = (requestType & 0x80) != 0;
            var setup = new byte[] { requestType, request, (byte)value, (byte)(value >> 8), (byte)index, (byte)(index >> 8), (byte)length, (byte)(length >> 8) };
            byte[] data = incoming ? null : Slice(body, 10, body.Length - 10);
            var t = new UsbIpTransfer
            {
                Endpoint = incoming ? (byte)0x80 : (byte)0,
                Setup = setup,
                Data = data,
                Length = incoming ? length : 0,
                Completed = r =>
                {
                    Untrack(id);
                    Count(ref controls, 1, r.Unlinked ? 0 : r.Status);
                    var reply = new byte[10 + (incoming ? r.ActualLength : 0)];
                    reply[0] = endpoint;
                    reply[1] = request;
                    reply[2] = requestType;
                    reply[3] = r.Unlinked ? Cancelled : Status(r.Status);
                    Put16(reply, 4, value);
                    Put16(reply, 6, index);
                    Put16(reply, 8, (ushort)(incoming ? r.ActualLength : r.Status == 0 ? length : 0));
                    if (incoming && r.ActualLength > 0)
                        Array.Copy(r.Result, 0, reply, 10, Math.Min(r.ActualLength, r.Result.Length));
                    Send(ControlPacket, id, reply);
                },
            };
            Track(id, t);
            Submit(t, () => Send(ControlPacket, id, new byte[] { endpoint, request, requestType, IoError, body[4], body[5], body[6], body[7], 0, 0 }));
        }

        void Bulk(ulong id, byte[] body)
        {
            if (body.Length < 10)
                return;
            byte endpoint = body[0];
            int length = (body[2] | body[3] << 8) | (body[8] | body[9] << 8) << 16;
            uint stream = U32(body, 4);
            bool incoming = (endpoint & 0x80) != 0;
            var t = new UsbIpTransfer
            {
                Endpoint = endpoint,
                Data = incoming ? null : Slice(body, 10, body.Length - 10),
                Length = incoming ? length : 0,
                Interval = 0, // bulk: the server takes a transfer with no interval for one
                Completed = r =>
                {
                    Untrack(id);
                    int actual = r.Unlinked ? 0 : r.ActualLength;
                    if (incoming)
                        Count(ref bulkIn, actual, r.Unlinked ? 0 : r.Status);
                    else
                        Count(ref bulkOut, actual, r.Unlinked ? 0 : r.Status);
                    var reply = new byte[10 + (incoming ? actual : 0)];
                    reply[0] = endpoint;
                    reply[1] = r.Unlinked ? Cancelled : Status(r.Status);
                    Put16(reply, 2, (ushort)actual);
                    Put32(reply, 4, stream);
                    Put16(reply, 8, (ushort)(actual >> 16));
                    if (incoming && actual > 0)
                        Array.Copy(r.Result, 0, reply, 10, Math.Min(actual, r.Result.Length));
                    Send(BulkPacket, id, reply);
                },
            };
            Track(id, t);
            Submit(t, () =>
            {
                var reply = new byte[10];
                reply[0] = endpoint;
                reply[1] = IoError;
                Put32(reply, 4, stream);
                Send(BulkPacket, id, reply);
            });
        }

        void InterruptOut(ulong id, byte[] body)
        {
            if (body.Length < 4)
                return;
            byte endpoint = body[0];
            if ((endpoint & 0x80) != 0)
                return; // IN interrupt data comes from receiving, which QEMU starts
            Endpoint ep;
            lock (stateLock)
                endpoints.TryGetValue(endpoint, out ep);
            var t = new UsbIpTransfer
            {
                Endpoint = endpoint,
                Data = Slice(body, 4, body.Length - 4),
                Interval = Math.Max(1, (int)(ep?.Interval ?? 1)),
                Completed = r =>
                {
                    Untrack(id);
                    Count(ref interruptOut, r.Status == 0 ? body.Length - 4 : 0, r.Unlinked ? 0 : r.Status);
                    var reply = new byte[4];
                    reply[0] = endpoint;
                    reply[1] = r.Unlinked ? Cancelled : Status(r.Status);
                    Put16(reply, 2, (ushort)(r.Status == 0 ? body.Length - 4 : 0));
                    Send(InterruptPacket, id, reply);
                },
            };
            Track(id, t);
            Submit(t, () => Send(InterruptPacket, id, new byte[] { endpoint, IoError, 0, 0 }));
        }

        void Cancel(ulong id)
        {
            UsbIpTransfer t;
            lock (stateLock)
                inFlight.TryGetValue(id, out t);
            if (t != null)
                device.Unlink(t);
        }

        /// <summary>Submits a transfer; where the device is gone, @failed answers QEMU instead.</summary>
        void Submit(UsbIpTransfer t, Action failed)
        {
            try
            {
                device.Submit(t);
            }
            catch (IOException)
            {
                failed();
            }
        }

        // ---------------------------------------- configurations and settings

        void SetConfig(ulong id, byte value)
        {
            StopAllStreams();
            byte status = Success;
            try
            {
                var r = ControlSync(new byte[] { 0x00, 9, value, 0, 0, 0, 0, 0 }, null, 0);
                if (r.Status != 0)
                    status = Status(r.Status);
            }
            catch (IOException)
            {
                status = IoError;
            }
            if (status == Success)
            {
                lock (stateLock)
                {
                    configuration = value;
                    altSettings.Clear();
                }
                Layout();
                SendInterfaceInfo();
                SendEpInfo();
            }
            Send(ConfigurationStatus, id, new[] { status, configuration });
        }

        void SetAlt(ulong id, byte number, byte alt)
        {
            StopStreamsOf(number);
            byte status = Success;
            try
            {
                var r = ControlSync(new byte[] { 0x01, 11, alt, 0, number, 0, 0, 0 }, null, 0);
                if (r.Status != 0)
                    status = Status(r.Status);
            }
            catch (IOException)
            {
                status = IoError;
            }
            if (status == Success)
            {
                lock (stateLock)
                    altSettings[number] = alt;
                Layout();
                SendEpInfo();
            }
            byte now;
            lock (stateLock)
                altSettings.TryGetValue(number, out now);
            Send(AltSettingStatus, id, new[] { status, number, now });
        }

        /// <summary>
        /// A reset of the device's port in the guest. Windows keeps the port as it is; what was in
        /// flight ends, and the guest sets its configuration again. Whether the device keeps the one
        /// it had until then is the transport's to say.
        /// </summary>
        void DeviceReset()
        {
            StopAllStreams();
            List<UsbIpTransfer> all;
            lock (stateLock)
            {
                all = inFlight.Values.ToList();
                altSettings.Clear();
            }
            foreach (UsbIpTransfer t in all)
                device.Unlink(t);
            if (device.Reset())
                lock (stateLock)
                    configuration = 0;
            Layout();
        }

        // ---------------------------------------------------------- streams

        void StartStream(ulong id, byte address, bool iso, int packetsPerUrb, int urbs)
        {
            Endpoint ep;
            lock (stateLock)
                endpoints.TryGetValue(address, out ep);
            uint statusType = iso ? IsoStreamStatus : InterruptReceivingStatus;
            if (ep == null || ep.Type != (iso ? 1 : 3) || (!iso && (address & 0x80) == 0))
            {
                Send(statusType, id, new[] { Inval, address });
                return;
            }
            if (iso && !device.Isochronous)
            {
                // QEMU takes the refusal as an error of the stream and leaves the endpoint silent.
                log($"endpoint {address:x2} stays silent: isochronous transfers do not reach this device from a VM");
                Send(statusType, id, new[] { Inval, address });
                return;
            }
            var s = new EndpointStream
            {
                Endpoint = address,
                Iso = iso,
                PacketsPerUrb = Math.Max(1, Math.Min(32, packetsPerUrb)),
                Urbs = Math.Max(1, Math.Min(16, urbs)),
                PacketSize = Math.Max(1, ep.MaxPacketSize),
                Running = true,
            };
            EndpointStream previous;
            lock (stateLock)
            {
                streams.TryGetValue(address, out previous);
                streams[address] = s;
            }
            if (previous != null)
                Stop(previous);
            Send(statusType, id, new[] { Success, address });
            if ((address & 0x80) != 0)
                for (int i = 0; i < s.Urbs; i++)
                    SubmitStreamIn(s);
        }

        void SubmitStreamIn(EndpointStream s)
        {
            Endpoint ep;
            lock (stateLock)
            {
                if (!s.Running || closing)
                    return;
                endpoints.TryGetValue(s.Endpoint, out ep);
            }
            var t = new UsbIpTransfer
            {
                Endpoint = s.Endpoint,
                Length = s.Iso ? 0 : s.PacketSize,
                IsoLengths = s.Iso ? Enumerable.Repeat(s.PacketSize, s.PacketsPerUrb).ToArray() : null,
                Interval = Math.Max(1, (int)(ep?.Interval ?? 1)),
                Tag = s,
                Completed = StreamInDone,
            };
            lock (stateLock)
            {
                if (!s.Running)
                    return;
                s.Outstanding.Add(t);
            }
            try
            {
                device.Submit(t);
            }
            catch (IOException)
            {
                lock (stateLock)
                    s.Outstanding.Remove(t);
            }
        }

        void StreamInDone(UsbIpTransfer t)
        {
            var s = (EndpointStream)t.Tag;
            bool running;
            lock (stateLock)
            {
                s.Outstanding.Remove(t);
                running = s.Running && !closing;
            }
            if (!running || t.Unlinked)
                return;
            if (s.Iso)
            {
                // Each packet goes to QEMU on its own, with its own status, as usbredirhost sends them.
                int at = 0;
                int packets = t.IsoActual?.Length ?? 0;
                for (int i = 0; i < packets; i++)
                {
                    int len = Math.Max(0, t.IsoActual[i]);
                    if (at + len > t.Result.Length)
                        len = Math.Max(0, t.Result.Length - at);
                    var p = new byte[4 + len];
                    p[0] = s.Endpoint;
                    p[1] = t.Status != 0 && t.Status != UsbIpClient.EXDEV ? Status(t.Status) : Status(t.IsoStatus[i]);
                    Put16(p, 2, (ushort)len);
                    Array.Copy(t.Result, at, p, 4, len);
                    at += len;
                    Send(IsoPacket, 0, p);
                }
                Interlocked.Add(ref isoPackets, packets);
                Count(ref isoIn, at, t.Status);
                if (packets == 0 && t.Status != 0)
                    Send(IsoStreamStatus, 0, new[] { Status(t.Status), s.Endpoint });
            }
            else
            {
                if (t.Status != 0 && t.Status != UsbIpClient.EREMOTEIO)
                {
                    // A stalled or failed interrupt endpoint stops; QEMU starts it again after it cleared the halt.
                    lock (stateLock)
                        s.Running = false;
                    Send(InterruptReceivingStatus, 0, new[] { Status(t.Status), s.Endpoint });
                    return;
                }
                Count(ref interruptIn, t.ActualLength, 0);
                var p = new byte[4 + t.ActualLength];
                p[0] = s.Endpoint;
                p[1] = Success;
                Put16(p, 2, (ushort)t.ActualLength);
                Array.Copy(t.Result, 0, p, 4, Math.Min(t.ActualLength, t.Result.Length));
                Send(InterruptPacket, 0, p);
            }
            SubmitStreamIn(s);
        }

        /// <summary>An isochronous OUT packet: packets gather until they fill a transfer.</summary>
        void IsoOut(byte[] body)
        {
            if (body.Length < 4)
                return;
            byte address = body[0];
            EndpointStream s;
            lock (stateLock)
                streams.TryGetValue(address, out s);
            if (s == null || !s.Running || (address & 0x80) != 0)
                return;
            List<byte[]> packets = null;
            lock (stateLock)
            {
                s.Queued.Add(Slice(body, 4, body.Length - 4));
                if (s.Queued.Count >= s.PacketsPerUrb && s.Outstanding.Count < s.Urbs)
                {
                    packets = new List<byte[]>(s.Queued);
                    s.Queued.Clear();
                }
                else if (s.Queued.Count > s.PacketsPerUrb * s.Urbs * 2)
                    s.Queued.RemoveRange(0, s.Queued.Count - s.PacketsPerUrb * s.Urbs); // the device fell behind: the oldest go
            }
            if (packets == null)
                return;
            var data = new byte[packets.Sum(p => p.Length)];
            int at = 0;
            foreach (byte[] p in packets)
            {
                Array.Copy(p, 0, data, at, p.Length);
                at += p.Length;
            }
            Endpoint ep;
            lock (stateLock)
                endpoints.TryGetValue(address, out ep);
            var t = new UsbIpTransfer
            {
                Endpoint = address,
                Data = data,
                IsoLengths = packets.Select(p => p.Length).ToArray(),
                Interval = Math.Max(1, (int)(ep?.Interval ?? 1)),
                Tag = s,
                Completed = r =>
                {
                    lock (stateLock)
                        s.Outstanding.Remove(r);
                    if (!r.Unlinked)
                        Count(ref isoOut, r.Status == 0 ? data.Length : 0, r.Status);
                    if (!r.Unlinked && r.Status != 0 && r.Status != UsbIpClient.EXDEV && s.Running)
                        Send(IsoStreamStatus, 0, new[] { Status(r.Status), address });
                },
            };
            lock (stateLock)
                s.Outstanding.Add(t);
            try
            {
                device.Submit(t);
            }
            catch (IOException)
            {
                lock (stateLock)
                    s.Outstanding.Remove(t);
            }
        }

        void StopStream(ulong id, byte address, bool iso)
        {
            EndpointStream s;
            lock (stateLock)
            {
                streams.TryGetValue(address, out s);
                streams.Remove(address);
            }
            if (s != null)
                Stop(s);
            Send(iso ? IsoStreamStatus : InterruptReceivingStatus, id, new[] { Success, address });
        }

        void Stop(EndpointStream s)
        {
            List<UsbIpTransfer> outstanding;
            lock (stateLock)
            {
                s.Running = false;
                s.Queued.Clear();
                outstanding = new List<UsbIpTransfer>(s.Outstanding);
            }
            foreach (UsbIpTransfer t in outstanding)
                device.Unlink(t);
        }

        void StopStreamsOf(byte interfaceNumber)
        {
            List<EndpointStream> mine;
            lock (stateLock)
            {
                mine = streams.Values.Where(s => endpoints.TryGetValue(s.Endpoint, out Endpoint e) && e.Interface == interfaceNumber).ToList();
                foreach (EndpointStream s in mine)
                    streams.Remove(s.Endpoint);
            }
            foreach (EndpointStream s in mine)
                Stop(s);
        }

        void StopAllStreams()
        {
            List<EndpointStream> all;
            lock (stateLock)
            {
                all = streams.Values.ToList();
                streams.Clear();
            }
            foreach (EndpointStream s in all)
                Stop(s);
        }

        // ------------------------------------------------------------ helpers

        byte[] ControlIn(byte requestType, byte request, ushort value, ushort index, ushort length)
        {
            var setup = new byte[] { requestType, request, (byte)value, (byte)(value >> 8), (byte)index, (byte)(index >> 8), (byte)length, (byte)(length >> 8) };
            UsbIpTransfer r = ControlSync(setup, null, length);
            if (r.Status != 0)
                throw new IOException($"The device refused a request for its descriptors (error {r.Status}).");
            return r.ActualLength >= r.Result.Length ? r.Result : Slice(r.Result, 0, r.ActualLength);
        }

        /// <summary>A control transfer that this end makes itself, waited for.</summary>
        UsbIpTransfer ControlSync(byte[] setup, byte[] data, int length)
        {
            using (var done = new ManualResetEventSlim(false))
            {
                bool incoming = (setup[0] & 0x80) != 0;
                var t = new UsbIpTransfer
                {
                    Endpoint = incoming ? (byte)0x80 : (byte)0,
                    Setup = setup,
                    Data = data,
                    Length = incoming ? length : 0,
                    Completed = _ => done.Set(),
                };
                device.Submit(t);
                if (!done.Wait(TimeSpan.FromSeconds(10)))
                {
                    device.Unlink(t);
                    if (!done.Wait(TimeSpan.FromSeconds(5)))
                        throw new IOException("The device did not answer a control request.");
                }
                return t;
            }
        }

        void Send(uint type, ulong id, byte[] body)
        {
            if (trace != null)
                Trace(false, type, id, body);
            int headerSize = ids64 ? 16 : 12;
            var packet = new byte[headerSize + body.Length];
            Put32(packet, 0, type);
            Put32(packet, 4, (uint)body.Length);
            if (ids64)
                Put64(packet, 8, id);
            else
                Put32(packet, 8, (uint)id);
            Array.Copy(body, 0, packet, headerSize, body.Length);
            try
            {
                lock (writeLock)
                {
                    qemu.Write(packet, 0, packet.Length);
                    qemu.Flush();
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                if (!closing)
                {
                    lastError = "QEMU closed the connection";
                    ThreadPool.QueueUserWorkItem(_ => End(false));
                }
            }
        }

        static byte[] Slice(byte[] b, int at, int count)
        {
            var r = new byte[Math.Max(0, count)];
            if (count > 0)
                Array.Copy(b, at, r, 0, count);
            return r;
        }

        static void ReadInto(Stream s, byte[] b, int count)
        {
            for (int at = 0; at < count;)
            {
                int n = s.Read(b, at, count - at);
                if (n <= 0)
                    throw new IOException("QEMU closed the connection");
                at += n;
            }
        }

        static uint U32(byte[] b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);

        static ulong U64(byte[] b, int at) => U32(b, at) | (ulong)U32(b, at + 4) << 32;

        static void Put16(byte[] b, int at, ushort v)
        {
            b[at] = (byte)v;
            b[at + 1] = (byte)(v >> 8);
        }

        static void Put32(byte[] b, int at, uint v)
        {
            b[at] = (byte)v;
            b[at + 1] = (byte)(v >> 8);
            b[at + 2] = (byte)(v >> 16);
            b[at + 3] = (byte)(v >> 24);
        }

        static void Put64(byte[] b, int at, ulong v)
        {
            Put32(b, at, (uint)v);
            Put32(b, at + 4, (uint)(v >> 32));
        }
    }
}
