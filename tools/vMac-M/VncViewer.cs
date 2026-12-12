// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// The screen of a VM that runs with no window, in a window of this app: the picture comes
    /// from QEMU's VNC server (VncClient). Coherence takes the window as it takes a VM's own: it
    /// stays hidden from the screen (DWM's cloak, on the same message a VM's window takes), and
    /// each macOS window shows the part of it where that window is. The window's inside is always
    /// as large as the VM's screen, a pixel for a pixel, so nothing is scaled here; where QEMU's
    /// display takes a size from its viewer, the window asks for the size Coherence gives it,
    /// with the scale of the screen it is on: on a screen of 150 % and more macOS draws two
    /// pixels a point, and a point of macOS is as large as one of Windows.
    /// </summary>
    sealed class VncViewer : Form
    {
        static readonly uint CloakMessage = Win32.RegisterWindowMessage("vMac-M.Window");
        const int DWMWA_CLOAK = 13;

        readonly Vm vm;
        /// <summary>The connection to QEMU's VNC server; null while nobody looks (Paused).</summary>
        VncClient client;
        readonly object dirtyGate = new object();
        readonly Timer sizeTimer = new Timer { Interval = 400 };
        Bitmap picture;
        Rectangle dirty;
        bool posted, closing;
        Size wanted;
        int asked;

        /// <summary>The VM stopped, or its screen can no longer be read.</summary>
        public event Action Lost;

        public VncViewer(Vm vm)
        {
            Text = vm.DisplayName;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            this.vm = vm;
            Connect();
            sizeTimer.Tick += (s, e) =>
            {
                sizeTimer.Stop();
                if (wanted.IsEmpty || client == null)
                    return;
                var (size, scale120) = DisplayFor(wanted, Math.Max(96u, Win32.GetDpiForWindow(Handle)) / 96.0);
                if (size.Width != client.Width || size.Height != client.Height || scale120 != asked)
                {
                    asked = scale120;
                    client.RequestSize(size.Width, size.Height, scale120);
                }
            };
        }

        /// <summary>
        /// The display to ask the VM for, for an area of @area pixels on a screen that Windows
        /// scales by @screenScale (1.5 at 150 %): its pixels, and its pixels a point in 120ths.
        /// From 150 % on macOS draws two pixels a point, so its text is as sharp as Windows' and a
        /// point of macOS is one of Windows; the picture then has (2 / scale) pixels for each of
        /// the area's, which Windows fits. Below 150 % macOS draws one pixel a point, a pixel of
        /// the picture for each of the area's.
        /// </summary>
        public static (Size Pixels, int Scale120) DisplayFor(Size area, double screenScale)
        {
            if (screenScale < 1.5)
                return (area, 120);
            double factor = 2 / screenScale;
            // The display rounds its width down to a multiple of 16 and its height to an even number: asked for as it will be.
            int w = (int)Math.Round(area.Width * factor) & ~15, h = (int)Math.Round(area.Height * factor) & ~1;
            // What QEMU's display server carries at most (vMac-M's QEMU: 8192 by 4320). A screen whose doubled points are more gets one pixel a point.
            if (w > 8192 || h > 4320)
                return (area, 120);
            return (new Size(w, h), 240);
        }

        /// <summary>Connects to the VM's screen and takes its picture from then on.</summary>
        void Connect()
        {
            var c = new VncClient(vm);
            client = c;
            asked = 0;
            NewPicture();
            c.Updated += r =>
            {
                if (ReferenceEquals(client, c))
                    OnUpdated(r);
            };
            c.Resized += () => Post(() =>
            {
                if (!ReferenceEquals(client, c))
                    return;
                NewPicture();
                Invalidate();
            });
            c.Lost += () => Post(() =>
            {
                // A connection this window closed itself is none that was lost.
                if (!closing && ReferenceEquals(client, c))
                    Lost?.Invoke();
            });
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW: no taskbar button, never the active window
                return cp;
            }
        }

        void Post(Action a)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            try
            {
                BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <summary>A picture of the screen's size, and the window's inside as large.</summary>
        void NewPicture()
        {
            VncClient c = client;
            if (c == null)
                return;
            int w, h;
            lock (c.Gate)
            {
                w = Math.Max(1, c.Width);
                h = Math.Max(1, c.Height);
            }
            Bitmap old = picture;
            picture = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            old?.Dispose();
            Fit();
            lock (dirtyGate)
                dirty = new Rectangle(0, 0, w, h);
            Flush();
        }

        void OnUpdated(Rectangle r)
        {
            lock (dirtyGate)
            {
                dirty = dirty.IsEmpty ? r : Rectangle.Union(dirty, r);
                if (posted)
                    return;
                posted = true;
            }
            Post(Flush);
        }

        /// <summary>Takes what changed of the screen into the picture, and has Windows draw that part.</summary>
        void Flush()
        {
            Rectangle r;
            lock (dirtyGate)
            {
                r = dirty;
                dirty = Rectangle.Empty;
                posted = false;
            }
            VncClient c = client;
            if (picture == null || r.IsEmpty || c == null)
                return;
            lock (c.Gate)
            {
                r.Intersect(new Rectangle(0, 0, Math.Min(picture.Width, c.Width), Math.Min(picture.Height, c.Height)));
                if (r.IsEmpty)
                    return;
                BitmapData bits = picture.LockBits(r, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < r.Height; y++)
                        Marshal.Copy(c.Pixels, ((r.Y + y) * c.Width + r.X) * 4, bits.Scan0 + y * bits.Stride, r.Width * 4);
                }
                finally
                {
                    picture.UnlockBits(bits);
                }
            }
            Invalidate(r);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (picture == null)
                return;
            e.Graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            e.Graphics.DrawImage(picture, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
        }

        /// <summary>
        /// The window's inside is as large as the picture. Windows Forms holds a form to the size of
        /// the PC's screens, and the VM's screen may have more pixels (two a point on a screen of
        /// 150 %), so the window gets its size from Windows itself, which asks the window for its
        /// limits (WM_GETMINMAXINFO, answered below).
        /// </summary>
        void Fit()
        {
            if (picture == null)
                return;
            if (IsHandleCreated)
                Win32.SetWindowPos(Handle, IntPtr.Zero, 0, 0, picture.Width, picture.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOMOVE);
            else
                Size = picture.Size;
        }

        /// <summary>
        /// The area of the PC's screen that Coherence gives macOS, in pixels: the VM's display is
        /// asked for the size and scale that fill it (DisplayFor), where the display takes one.
        /// </summary>
        public void SetArea(Size area)
        {
            wanted = area;
            sizeTimer.Stop();
            sizeTimer.Start();
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (IsHandleCreated && picture != null)
            {
                // Whatever size is asked for, the inside stays the picture's.
                uint flags = Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE;
                if ((specified & BoundsSpecified.Location) == 0)
                    flags |= Win32.SWP_NOMOVE;
                Win32.SetWindowPos(Handle, IntPtr.Zero, x, y, picture.Width, picture.Height, flags);
                return;
            }
            base.SetBoundsCore(x, y, width, height, specified);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Fit();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)CloakMessage && CloakMessage != 0)
            {
                int on = m.WParam != IntPtr.Zero ? 1 : 0;
                Win32.DwmSetWindowAttribute(Handle, DWMWA_CLOAK, ref on, 4);
                m.Result = (IntPtr)1;
                return;
            }
            const int WM_GETMINMAXINFO = 0x0024;
            if (m.Msg == WM_GETMINMAXINFO && picture != null)
            {
                // The VM's screen may have more pixels than the PC's: the window is as large, whatever Windows holds windows to.
                base.WndProc(ref m);
                var info = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                info.maxTrackX = Math.Max(info.maxTrackX, picture.Width);
                info.maxTrackY = Math.Max(info.maxTrackY, picture.Height);
                info.maxSizeX = Math.Max(info.maxSizeX, picture.Width);
                info.maxSizeY = Math.Max(info.maxSizeY, picture.Height);
                Marshal.StructureToPtr(info, m.LParam, false);
                return;
            }
            const int WM_WINDOWPOSCHANGING = 0x0046;
            if (m.Msg == WM_WINDOWPOSCHANGING && picture != null)
            {
                // Whatever size a call of Windows gives: the inside stays the picture's.
                var pos = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                const int SWP_NOSIZE = 0x0001;
                if ((pos.flags & SWP_NOSIZE) == 0 && (pos.cx != picture.Width || pos.cy != picture.Height))
                {
                    pos.cx = picture.Width;
                    pos.cy = picture.Height;
                    Marshal.StructureToPtr(pos, m.LParam, false);
                }
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS
        {
            public IntPtr hwnd, hwndInsertAfter;
            public int x, y, cx, cy, flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MINMAXINFO
        {
            public int reservedX, reservedY, maxSizeX, maxSizeY, maxPositionX, maxPositionY, minTrackX, minTrackY, maxTrackX, maxTrackY;
        }

        /// <summary>
        /// Nobody looks at the picture: the viewer lets go of the VM's screen, and the VM's display
        /// rests. QEMU reads a screen for every viewer that is connected, also one that asks for
        /// nothing, so the connection is closed for that time and made again when someone looks.
        /// </summary>
        public bool Paused
        {
            get => client == null;
            set
            {
                if (value == (client == null) || closing)
                    return;
                if (value)
                {
                    VncClient c = client;
                    client = null;
                    c.Dispose();
                    return;
                }
                try
                {
                    Connect();
                    Invalidate();
                    if (!wanted.IsEmpty)
                    {
                        sizeTimer.Stop();
                        sizeTimer.Start();
                    }
                }
                catch (VMacException)
                {
                    // The VM stopped meanwhile.
                    Lost?.Invoke();
                }
            }
        }

        /// <summary>Closes the window and the connection; the VM runs on with no window.</summary>
        public void CloseNow()
        {
            closing = true;
            sizeTimer.Dispose();
            client?.Dispose();
            client = null;
            if (!IsDisposed)
                Close();
            picture?.Dispose();
            picture = null;
        }
    }
}
