// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VMacM.Usb
{
    /// <summary>
    /// What the usbredir bridge needs of a USB device of this PC: its transfers, and word of its end.
    /// One way to a device is usbipd-win's USB/IP server (UsbIpClient), another is libusb0.sys
    /// (Libusb0Transport). Transfers and their results are UsbIpTransfer's, with Linux's error numbers.
    /// </summary>
    public interface IUsbTransport : IDisposable
    {
        UsbIpDevice Device { get; }

        /// <summary>Raised once, as the device leaves or the transport closes.</summary>
        event Action<Exception> Closed;

        /// <summary>Whether isochronous transfers reach the device this way.</summary>
        bool Isochronous { get; }

        /// <summary>
        /// Sends a transfer. Its Completed runs once it ended, on another thread than the caller's.
        /// Throws IOException where the device is gone.
        /// </summary>
        void Submit(UsbIpTransfer t);

        /// <summary>Drops a transfer that has not ended: its Completed runs with its result, or as unlinked.</summary>
        void Unlink(UsbIpTransfer t);

        /// <summary>
        /// The guest reset the device's port. True where the device has no configuration after it, as
        /// after a reset of its own port; false where it keeps the one it had.
        /// </summary>
        bool Reset();
    }

    /// <summary>
    /// A USB device through libusb0.sys of libusb-win32, which filters it (AppleUsb). The driver
    /// selects any configuration of a device, which is why an iPhone goes this way. A program reaches
    /// it through the driver's own device (\\.\libusb0-NNNN) with the requests of driver_api.h.
    ///
    /// The driver answers control transfers and settings before the request returns, and ends one
    /// that the device does not answer after 5 seconds: they go through a queue, one after the
    /// other, as a device takes them. Bulk and interrupt transfers stay with the driver until the
    /// device ends them or they are cancelled; their ends come through a completion port, read by
    /// one thread, so they reach the guest in the order the device ended them.
    ///
    /// The driver keeps the pipes of the configuration it selected itself: SET_CONFIGURATION and
    /// SET_INTERFACE of the guest become its requests for them, and a CLEAR_FEATURE of a halted
    /// endpoint its reset of the pipe, which clears the halt on the device and in Windows. It says
    /// "failed" for a stalled request and for any other error of the bus alike: the guest hears
    /// a stall, clears it, and both sides start the endpoint anew.
    /// </summary>
    public sealed unsafe class Libusb0Transport : IUsbTransport
    {
        // CTL_CODE(FILE_DEVICE_UNKNOWN, function, method, FILE_ANY_ACCESS) of libusb-win32's driver_api.h
        const uint IoSetConfiguration = 0x00222004, IoSetInterface = 0x0022200C, IoWrite = 0x00222029, IoRead = 0x0022202E,
            IoResetEndpoint = 0x00222038, IoGetObjectName = 0x002223FC, IoControlWrite = 0x00222429, IoControlRead = 0x0022242E;

        /// <summary>libusb_request: a timeout in milliseconds, then 20 bytes that each request reads its own way.</summary>
        const int RequestSize = 24;

        /// <summary>The driver gives each device it has a number below this one.</summary>
        const int MaxDevices = 256;

        const uint StatusTimeout = 0x00000102, StatusPending = 0x00000103, StatusInvalidHandle = 0xC0000008;

        const int ERROR_FILE_NOT_FOUND = 2, ERROR_ACCESS_DENIED = 5, ERROR_INVALID_HANDLE = 6, ERROR_NOT_READY = 21, ERROR_BAD_COMMAND = 22, ERROR_GEN_FAILURE = 31,
            ERROR_DEV_NOT_EXIST = 55, ERROR_INVALID_PARAMETER = 87, ERROR_SEM_TIMEOUT = 121, ERROR_MORE_DATA = 234, WAIT_TIMEOUT = 258,
            ERROR_DELETE_PENDING = 303, ERROR_NO_SUCH_DEVICE = 433, ERROR_OPERATION_ABORTED = 995, ERROR_IO_PENDING = 997,
            ERROR_DEVICE_NOT_CONNECTED = 1167, ERROR_DEVICE_REMOVED = 1617;

        const int ENODEV = -19;
        const uint FILE_FLAG_OVERLAPPED = 0x40000000, Forever = 0xFFFFFFFF;

        [StructLayout(LayoutKind.Sequential)]
        struct IoStatusBlock
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        [DllImport("ntdll.dll")]
        static extern uint NtDeviceIoControlFile(SafeFileHandle file, SafeWaitHandle done, IntPtr apcRoutine, IntPtr apcContext,
            IoStatusBlock* status, uint code, byte* input, int inputSize, byte* output, int outputSize);

        [DllImport("ntdll.dll")]
        static extern uint RtlNtStatusToDosError(uint status);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte* input, int inputSize, byte* output, int outputSize,
            int* returned, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CancelIoEx(SafeFileHandle device, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateIoCompletionPort(SafeFileHandle file, IntPtr existing, UIntPtr key, uint threads);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetQueuedCompletionStatus(IntPtr port, out uint bytes, out UIntPtr key, out IntPtr overlapped, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool PostQueuedCompletionStatus(IntPtr port, uint bytes, UIntPtr key, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        /// <summary>A bulk or interrupt transfer the driver has: its memory holds the OVERLAPPED, the request and the data.</summary>
        sealed class Call
        {
            public UsbIpTransfer Transfer;
            /// <summary>The bytes of data in the memory.</summary>
            public int Size;
            /// <summary>What an IN transfer takes at most.</summary>
            public int Most;
        }

        static readonly int RequestAt = sizeof(NativeOverlapped);
        static readonly int DataAt = RequestAt + RequestSize;
        /// <summary>Keys of what this end posts to its completion port itself: a transfer Windows turned down at once, and a wake-up.</summary>
        static readonly UIntPtr FailedKey = (UIntPtr)1, WakeKey = (UIntPtr)2;

        readonly SafeFileHandle handle;
        readonly IntPtr port;
        readonly string instanceId;
        /// <summary>When Windows started the device (UsbDevices.ArrivalOf): another time, and it is not this one any longer.</summary>
        readonly long arrival;
        readonly object stateLock = new object();
        /// <summary>Held by whoever talks to the driver about the control endpoint and the device's settings.</summary>
        readonly object controlLock = new object();
        /// <summary>Held while a transfer goes to the driver, which takes one at a time (SubmitData).</summary>
        readonly object submitLock = new object();
        readonly ManualResetEvent asked = new ManualResetEvent(false);
        readonly Dictionary<IntPtr, Call> calls = new Dictionary<IntPtr, Call>();
        readonly Dictionary<UsbIpTransfer, IntPtr> memory = new Dictionary<UsbIpTransfer, IntPtr>();
        readonly HashSet<UsbIpTransfer> unlinked = new HashSet<UsbIpTransfer>();
        /// <summary>Control transfers that wait for their turn.</summary>
        readonly LinkedList<UsbIpTransfer> queue = new LinkedList<UsbIpTransfer>();
        readonly Timer watch;
        /// <summary>The configuration the device has, as this end selected it.</summary>
        byte configuration;
        volatile bool closed;

        public UsbIpDevice Device { get; }
        public event Action<Exception> Closed;
        public bool Isochronous => false;

        Libusb0Transport(SafeFileHandle handle, string instanceId, string busId)
        {
            this.handle = handle;
            this.instanceId = instanceId;
            arrival = UsbDevices.ArrivalOf(instanceId);
            var d = new byte[18];
            uint status = Ask(handle, asked, IoControlRead, ControlRequest(0x80, 6, 0x0100, 0, 18), d, d.Length, out int got);
            if (status != 0 || got < 18)
                throw new VMacException($"The USB device {busId} does not answer through libusb0 (status {status:x8}).");
            // The device starts without a configuration, as one that was just plugged in: what an
            // earlier connection left of settings and of transfers ends here, in the driver and in the device.
            status = Ask(handle, asked, IoSetConfiguration, Request(5000, 0), null, 0, out _);
            if (status != 0)
                throw new VMacException($"The USB device {busId} does not take a request for its configuration (status {status:x8}).");
            port = CreateIoCompletionPort(handle, IntPtr.Zero, UIntPtr.Zero, 1);
            if (port == IntPtr.Zero)
                throw new VMacException($"Windows gives no completion port for the USB device {busId} (error {Marshal.GetLastWin32Error()}).");
            Device = new UsbIpDevice
            {
                Path = instanceId,
                BusId = busId,
                Speed = UsbDevices.SpeedOf(instanceId),
                VendorId = (ushort)(d[8] | d[9] << 8),
                ProductId = (ushort)(d[10] | d[11] << 8),
                BcdDevice = (ushort)(d[12] | d[13] << 8),
                DeviceClass = d[4],
                DeviceSubClass = d[5],
                DeviceProtocol = d[6],
                ConfigurationValue = 0,
                NumConfigurations = d[17],
            };
            new Thread(Completions) { IsBackground = true, Name = "USB transfers " + busId }.Start();
            new Thread(Controls) { IsBackground = true, Name = "USB control " + busId }.Start();
            // A device that left and came back has left: Windows may keep requests to the old one for a while.
            watch = new Timer(_ =>
            {
                if (Left())
                    Close(new IOException("The device left Windows' USB."));
            }, null, 250, 250);
        }

        bool Left() => UsbDevices.ArrivalOf(instanceId) != arrival;

        /// <summary>
        /// Opens the device with the instance ID @instanceId, which libusb0.sys filters. The driver
        /// numbers its devices as they come (\\.\libusb0-0001 and on), and says of each one which
        /// device of Windows it is.
        /// </summary>
        public static Libusb0Transport Open(string instanceId, string busId)
        {
            // The driver names the registry key of the device: ...\Enum\USB\VID_05AC&PID_12A8\SERIAL\Device Parameters
            string wanted = @"\Enum\" + instanceId + @"\";
            for (int n = 1; n < MaxDevices; n++)
            {
                SafeFileHandle h = Native.CreateFile(@"\\.\libusb0-" + n.ToString("d4"), Native.GENERIC_READ | Native.GENERIC_WRITE,
                    Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                bool taken = false;
                try
                {
                    if (h.IsInvalid)
                        continue;
                    var name = new byte[1024];
                    int got;
                    uint status;
                    using (var done = new ManualResetEvent(false))
                        status = Ask(h, done, IoGetObjectName, Request(0, 0), name, name.Length, out got);
                    string key = status == 0 ? Encoding.ASCII.GetString(name, 0, Math.Max(0, Math.Min(got, name.Length))).TrimEnd('\0') + @"\" : "";
                    if (key.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var transport = new Libusb0Transport(h, instanceId, busId);
                    taken = true;
                    return transport;
                }
                finally
                {
                    if (!taken)
                        h.Dispose();
                }
            }
            throw new VMacException($"Windows has the USB device {busId} without the driver vMac-M reaches it through. Connect it once more, which sets it up again.");
        }

        // ---------------------------------------------------------- requests

        static byte[] Request(int timeoutMs, params uint[] fields)
        {
            var r = new byte[RequestSize];
            BitConverter.GetBytes(timeoutMs).CopyTo(r, 0);
            for (int i = 0; i < fields.Length; i++)
                BitConverter.GetBytes(fields[i]).CopyTo(r, 4 + 4 * i);
            return r;
        }

        /// <summary>A control transfer's request: the fields of its setup packet. The driver has its own time limit for them.</summary>
        static byte[] ControlRequest(byte type, byte request, ushort value, ushort index, ushort length)
        {
            var r = new byte[RequestSize];
            r[4] = type;
            r[5] = request;
            r[6] = (byte)value;
            r[7] = (byte)(value >> 8);
            r[8] = (byte)index;
            r[9] = (byte)(index >> 8);
            r[10] = (byte)length;
            r[11] = (byte)(length >> 8);
            return r;
        }

        /// <summary>
        /// A request that the driver answers before it returns: its NTSTATUS, and in @moved the bytes
        /// that came or went. Without a context of its own, its end stays out of the completion port.
        /// One at a time for each event.
        /// </summary>
        static uint Ask(SafeFileHandle h, EventWaitHandle done, uint code, byte[] request, byte[] data, int size, out int moved)
        {
            moved = 0;
            IoStatusBlock io = default;
            uint status;
            try
            {
                done.Reset();
                fixed (byte* input = request)
                fixed (byte* output = data)
                {
                    status = NtDeviceIoControlFile(h, done.SafeWaitHandle, IntPtr.Zero, IntPtr.Zero, &io, code, input, request.Length,
                        size > 0 ? output : null, size);
                    if (status == StatusPending)
                    {
                        // Not the driver's way, but Windows' right: the data stays where it is until the request is back.
                        done.WaitOne();
                        status = (uint)io.Status.ToInt64();
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                return StatusInvalidHandle; // closed meanwhile
            }
            if ((status & 0xC0000000) != 0xC0000000)
                moved = (int)io.Information.ToInt64();
            return status;
        }

        /// <summary>Windows' error for the NTSTATUS of a request, with the driver's "took too long" among them.</summary>
        static int Win32(uint status) => status == 0 ? 0 : status == StatusTimeout ? ERROR_SEM_TIMEOUT : (int)RtlNtStatusToDosError(status);

        /// <summary>Windows' errors for a request to a device that left; "access denied" is its word for a driver that is going.</summary>
        static bool Gone(int error) =>
            error == ERROR_DEVICE_NOT_CONNECTED || error == ERROR_DELETE_PENDING || error == ERROR_NO_SUCH_DEVICE || error == ERROR_FILE_NOT_FOUND ||
            error == ERROR_INVALID_HANDLE || error == ERROR_DEV_NOT_EXIST || error == ERROR_DEVICE_REMOVED || error == ERROR_NOT_READY ||
            error == ERROR_ACCESS_DENIED;

        /// <summary>Linux's error number for Windows' error of a transfer, as the bridge reads results.</summary>
        static int Errno(int error)
        {
            switch (error)
            {
                case 0:
                    return 0;
                case ERROR_OPERATION_ABORTED:
                    return UsbIpClient.ECONNRESET;
                case ERROR_SEM_TIMEOUT:
                    return UsbIpClient.ETIMEDOUT;
                case ERROR_MORE_DATA:
                    return UsbIpClient.EOVERFLOW;
                case ERROR_INVALID_PARAMETER:
                    return UsbIpClient.EINVAL;
                // The driver's word for a stalled endpoint, for more data than was asked for, and for any other
                // error of the bus; and Windows' for a request to a device that has no configuration.
                case ERROR_GEN_FAILURE:
                case ERROR_BAD_COMMAND:
                    return UsbIpClient.EPIPE;
                default:
                    return Gone(error) ? ENODEV : UsbIpClient.EPROTO;
            }
        }

        static void Finish(UsbIpTransfer t, int status, int actual, byte[] result, bool wasUnlinked)
        {
            t.Status = status;
            t.ActualLength = actual;
            t.Result = result ?? (t.In ? new byte[0] : null);
            t.Unlinked = wasUnlinked;
            t.Completed?.Invoke(t);
        }

        public void Submit(UsbIpTransfer t)
        {
            if ((t.Endpoint & 0x0f) == 0)
            {
                if (t.Setup == null || t.Setup.Length != 8)
                    throw new ArgumentException("A control transfer needs its 8-byte setup packet.");
                lock (stateLock)
                {
                    if (closed)
                        throw new IOException("The USB device is gone.");
                    queue.AddLast(t);
                    Monitor.PulseAll(stateLock);
                }
            }
            else if (t.IsIso)
                throw new IOException("No isochronous transfers reach the device this way.");
            else
                SubmitData(t);
        }

        // ------------------------------------- control transfers and settings

        void Controls()
        {
            for (;;)
            {
                UsbIpTransfer t;
                lock (stateLock)
                {
                    while (queue.Count == 0 && !closed)
                        Monitor.Wait(stateLock);
                    if (closed)
                        return; // Close ended what waited
                    t = queue.First.Value;
                    queue.RemoveFirst();
                }
                int error, actual = 0;
                byte[] result = null;
                lock (controlLock)
                    error = Control(t, ref actual, ref result);
                Finish(t, Errno(error), actual, result, false);
                if (Gone(error))
                    Close(new IOException($"The device left Windows' USB (error {error})."));
            }
        }

        /// <summary>One control transfer, with the control lock held: Windows' error for it, and what it moved.</summary>
        int Control(UsbIpTransfer t, ref int actual, ref byte[] result)
        {
            byte[] s = t.Setup;
            ushort value = (ushort)(s[2] | s[3] << 8), index = (ushort)(s[4] | s[5] << 8), length = (ushort)(s[6] | s[7] << 8);
            bool incoming = (s[0] & 0x80) != 0;
            uint status;
            bool setting = true;
            if (s[0] == 0x00 && s[1] == 9)
            {
                // SET_CONFIGURATION: the driver selects it, and knows its pipes from then on.
                status = Configure((byte)value);
            }
            else if (s[0] == 0x01 && s[1] == 11)
            {
                // SET_INTERFACE: interface @index takes its alternate setting @value.
                status = Ask(handle, asked, IoSetInterface, Request(5000, (uint)(index & 0xff), (uint)(value & 0xff)), null, 0, out _);
            }
            else if (s[0] == 0x02 && s[1] == 1 && value == 0 && (index & 0x0f) != 0)
            {
                // CLEAR_FEATURE(ENDPOINT_HALT): the driver resets the pipe, which clears the halt on both sides.
                status = Ask(handle, asked, IoResetEndpoint, Request(5000, (uint)(index & 0xff)), null, 0, out _);
            }
            else if (incoming && length > 0)
            {
                setting = false;
                var data = new byte[length];
                status = Ask(handle, asked, IoControlRead, ControlRequest(s[0], s[1], value, index, length), data, data.Length, out int moved);
                if (status == 0)
                {
                    result = new byte[Math.Max(0, Math.Min(moved, data.Length))];
                    Array.Copy(data, result, result.Length);
                    actual = result.Length;
                }
            }
            else
            {
                // With data for the device, or with none either way, which the driver takes as a write.
                setting = false;
                byte[] data = incoming ? new byte[0] : t.Data ?? new byte[0];
                status = Ask(handle, asked, IoControlWrite, ControlRequest(s[0], s[1], value, index, (ushort)data.Length), data, data.Length, out _);
                if (status == 0)
                    actual = data.Length;
            }
            int error = Win32(status);
            // "Bad command" is the driver's answer for a device without a configuration, and for one Windows has stopped.
            if (error == ERROR_BAD_COMMAND && Left())
                error = ERROR_DEVICE_NOT_CONNECTED;
            // A device refuses a setting it does not have with a stall, whatever the driver calls it.
            return setting && error != 0 && !Gone(error) && error != ERROR_SEM_TIMEOUT ? ERROR_GEN_FAILURE : error;
        }

        /// <summary>
        /// Selects a configuration, with the control lock held. The driver leaves the one it selected
        /// as it is when asked for it again, where a device starts it anew: the device loses its
        /// configuration first.
        /// </summary>
        uint Configure(byte value)
        {
            uint status = 0;
            if (configuration != 0 && (value == 0 || value == configuration))
            {
                status = Ask(handle, asked, IoSetConfiguration, Request(5000, 0), null, 0, out _);
                if (status == 0)
                    configuration = 0;
            }
            if (status == 0 && value != 0)
            {
                status = Ask(handle, asked, IoSetConfiguration, Request(5000, value), null, 0, out _);
                if (status == 0)
                    configuration = value;
            }
            return status;
        }

        /// <summary>
        /// A reset of the device's port in the guest. Windows keeps the port as it is; the device
        /// loses its configuration, as a reset would take it, and with it every pipe and what was on them.
        /// </summary>
        public bool Reset()
        {
            if (closed)
                return false;
            CancelAll();
            for (int i = 0; i < 50; i++)
            {
                lock (stateLock)
                    if (calls.Count == 0)
                        break;
                Thread.Sleep(10);
            }
            lock (controlLock)
            {
                if (closed)
                    return false;
                uint status = Ask(handle, asked, IoSetConfiguration, Request(5000, 0), null, 0, out _);
                if (status == 0)
                    configuration = 0;
                return status == 0;
            }
        }

        // ------------------------------------- bulk and interrupt transfers

        void SubmitData(UsbIpTransfer t)
        {
            bool incoming = t.In;
            byte[] send = incoming ? null : t.Data ?? new byte[0];
            // A read of no bytes still needs room, which the driver asks for; what comes into it is too much.
            int size = incoming ? Math.Max(1, t.Length) : send.Length;
            IntPtr block = Marshal.AllocHGlobal(DataAt + size);
            var p = (byte*)block;
            for (int i = 0; i < DataAt; i++)
                p[i] = 0;
            // The request names the endpoint; all else stays 0: no time limit, and transfers as large as Windows takes them.
            *(uint*)(p + RequestAt + 4) = t.Endpoint;
            if (!incoming && size > 0)
                Marshal.Copy(send, 0, block + DataAt, size);
            lock (stateLock)
            {
                if (closed)
                {
                    Marshal.FreeHGlobal(block);
                    throw new IOException("The USB device is gone.");
                }
                calls[block] = new Call { Transfer = t, Size = size, Most = incoming ? t.Length : 0 };
                memory[t] = block;
            }
            bool ok;
            int error = 0;
            try
            {
                // One at a time: the driver drops a transfer that meets another one's start on its endpoint,
                // and says that it went well.
                lock (submitLock)
                {
                    ok = DeviceIoControl(handle, incoming ? IoRead : IoWrite, p + RequestAt, RequestSize, size > 0 ? p + DataAt : null, size,
                        null, (NativeOverlapped*)block);
                    if (!ok)
                        error = Marshal.GetLastWin32Error();
                }
            }
            catch (ObjectDisposedException)
            {
                ok = false;
                error = ERROR_INVALID_HANDLE;
            }
            if (!ok && error != ERROR_IO_PENDING)
            {
                // Windows turned it down at once and sends no end for it: this end does, to the thread that reads them.
                if (!PostQueuedCompletionStatus(port, (uint)error, FailedKey, block))
                    Complete(block, error, 0);
                return;
            }
            lock (stateLock)
            {
                // Dropped while it was on its way to the driver
                if (unlinked.Contains(t) && calls.TryGetValue(block, out Call c) && c.Transfer == t)
                    Cancel(block);
            }
        }

        /// <summary>Cancels the transfer with the memory @block, or all the driver has where it is null.</summary>
        void Cancel(IntPtr block)
        {
            try
            {
                CancelIoEx(handle, (NativeOverlapped*)block);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        void CancelAll() => Cancel(IntPtr.Zero);

        /// <summary>Reads the ends of transfers, in the order Windows has them, until the transport closed and all are back.</summary>
        void Completions()
        {
            DateTime giveUp = DateTime.MaxValue;
            for (;;)
            {
                bool ok = GetQueuedCompletionStatus(port, out uint bytes, out UIntPtr key, out IntPtr block, closed ? 100 : Forever);
                int error = ok ? 0 : Marshal.GetLastWin32Error();
                if (block != IntPtr.Zero)
                {
                    if (key == FailedKey)
                    {
                        error = (int)bytes;
                        bytes = 0;
                    }
                    Complete(block, error, (int)bytes);
                }
                else if (!ok && error != WAIT_TIMEOUT)
                    break; // the port is gone
                if (!closed)
                    continue;
                lock (stateLock)
                    if (calls.Count == 0)
                        break;
                // Cancelled as the transport closed, they are back within moments. What Windows keeps
                // longer keeps its memory: Windows may still write to it.
                if (giveUp == DateTime.MaxValue)
                    giveUp = DateTime.UtcNow.AddSeconds(5);
                else if (DateTime.UtcNow > giveUp)
                    break;
            }
            handle.Dispose();
            CloseHandle(port);
        }

        void Complete(IntPtr block, int error, int moved)
        {
            Call c;
            bool dropped;
            lock (stateLock)
            {
                if (!calls.TryGetValue(block, out c))
                    return;
                calls.Remove(block);
                memory.Remove(c.Transfer);
                dropped = unlinked.Remove(c.Transfer);
            }
            UsbIpTransfer t = c.Transfer;
            // For a transfer, "bad command" is the driver's answer once Windows has stopped the device.
            if (error == ERROR_BAD_COMMAND)
                error = ERROR_DEVICE_NOT_CONNECTED;
            int status = Errno(error), actual = 0;
            byte[] result = null;
            if (t.In)
            {
                if (error == 0)
                {
                    int n = Math.Max(0, Math.Min(moved, c.Size));
                    if (n > c.Most)
                    {
                        n = c.Most;
                        status = UsbIpClient.EOVERFLOW;
                    }
                    result = new byte[n];
                    if (n > 0)
                        Marshal.Copy(block + DataAt, result, 0, n);
                    actual = n;
                }
            }
            else if (error == 0)
            {
                actual = Math.Max(0, Math.Min(moved, c.Size));
                // All of it or an error: less is a transfer the driver dropped.
                if (actual != c.Size)
                    status = UsbIpClient.EPROTO;
            }
            Marshal.FreeHGlobal(block);
            Finish(t, status, actual, result, dropped && error == ERROR_OPERATION_ABORTED);
            if (Gone(error))
                Close(new IOException($"The device left Windows' USB (error {error})."));
        }

        public void Unlink(UsbIpTransfer t)
        {
            lock (stateLock)
            {
                if (!queue.Remove(t))
                {
                    // The driver has it, or it is on its way there, where SubmitData cancels it. A control
                    // transfer the driver works on ends on its own: by the device, or by the driver's time limit.
                    if (memory.TryGetValue(t, out IntPtr block))
                    {
                        unlinked.Add(t);
                        Cancel(block);
                    }
                    return;
                }
            }
            ThreadPool.QueueUserWorkItem(_ => Finish(t, UsbIpClient.ECONNRESET, 0, null, true));
        }

        // -------------------------------------------------------------- end

        void Close(Exception why)
        {
            List<UsbIpTransfer> waiting;
            lock (stateLock)
            {
                if (closed)
                    return;
                closed = true;
                waiting = new List<UsbIpTransfer>(queue);
                queue.Clear();
                Monitor.PulseAll(stateLock);
            }
            watch?.Dispose();
            // What the driver still has comes back as cancelled, each to its own end; the thread that
            // reads the ends closes the device once all are back.
            CancelAll();
            PostQueuedCompletionStatus(port, 0, WakeKey, IntPtr.Zero);
            foreach (UsbIpTransfer t in waiting)
                Finish(t, ENODEV, 0, null, false);
            Closed?.Invoke(why);
        }

        public void Dispose() => Close(null);
    }
}
