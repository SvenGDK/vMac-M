// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// DirectComposition, as far as Coherence uses it: a window of Windows shows a surface another
    /// process fills, the VM's graphics driver, and the desktop's compositor reads it where it lies, on
    /// the graphics card. The interfaces are dcomp.h's, whose methods of one name with two kinds of
    /// argument lie in a class's table the last one first.
    /// </summary>
    static class Composition
    {
        [ComImport, Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDevice
        {
            [PreserveSig] int Commit();
            [PreserveSig] int WaitForCommitCompletion();
            [PreserveSig] int GetFrameStatistics(IntPtr statistics);
            [PreserveSig] int CreateVisual(out IVisual visual);
            [PreserveSig] int CreateSurfaceFactory(IntPtr renderer, out IntPtr factory);
            [PreserveSig] int CreateSurface(int width, int height, int format, int alpha, out IntPtr surface);
            [PreserveSig] int CreateVirtualSurface(int width, int height, int format, int alpha, out IntPtr surface);
            [PreserveSig] int CreateTranslateTransform(out IntPtr made);
            [PreserveSig] int CreateScaleTransform(out IntPtr made);
            [PreserveSig] int CreateRotateTransform(out IntPtr made);
            [PreserveSig] int CreateSkewTransform(out IntPtr made);
            [PreserveSig] int CreateMatrixTransform(out IntPtr made);
            [PreserveSig] int CreateTransformGroup(IntPtr transforms, int count, out IntPtr made);
            [PreserveSig] int CreateTranslateTransform3D(out IntPtr made);
            [PreserveSig] int CreateScaleTransform3D(out IntPtr made);
            [PreserveSig] int CreateRotateTransform3D(out IntPtr made);
            [PreserveSig] int CreateMatrixTransform3D(out IntPtr made);
            [PreserveSig] int CreateTransform3DGroup(IntPtr transforms, int count, out IntPtr made);
            [PreserveSig] int CreateEffectGroup(out IntPtr made);
            [PreserveSig] int CreateRectangleClip(out IntPtr made);
            [PreserveSig] int CreateAnimation(out IntPtr made);
            [PreserveSig] int CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out ITarget target);
            [PreserveSig] int CreateSurfaceFromHandle(IntPtr handle, [MarshalAs(UnmanagedType.IUnknown)] out object surface);
        }

        [ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ITarget
        {
            [PreserveSig] int SetRoot(IVisual visual);
        }

        [ComImport, Guid("4D93059D-097B-4651-9A60-F0F25116E2F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IVisual
        {
            [PreserveSig] int AnimateOffsetX(IntPtr animation);
            [PreserveSig] int SetOffsetX(float x);
            [PreserveSig] int AnimateOffsetY(IntPtr animation);
            [PreserveSig] int SetOffsetY(float y);
            [PreserveSig] int SetTransformObject(IntPtr transform);
            [PreserveSig] int SetTransform(ref Matrix matrix);
            [PreserveSig] int SetTransformParent(IntPtr visual);
            [PreserveSig] int SetEffect(IntPtr effect);
            [PreserveSig] int SetBitmapInterpolationMode(int mode);
            [PreserveSig] int SetBorderMode(int mode);
            [PreserveSig] int SetClipObject(IntPtr clip);
            [PreserveSig] int SetClip(ref Box rect);
            [PreserveSig] int SetContent([MarshalAs(UnmanagedType.IUnknown)] object content);
            [PreserveSig] int AddVisual(IVisual visual, [MarshalAs(UnmanagedType.Bool)] bool above, IVisual reference);
            [PreserveSig] int RemoveVisual(IVisual visual);
            [PreserveSig] int RemoveAllVisuals();
        }

        /// <summary>D2D_MATRIX_3X2_F: here a scale alone.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Matrix
        {
            public float M11, M12, M21, M22, Dx, Dy;
        }

        /// <summary>D2D_RECT_F</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Box
        {
            public float Left, Top, Right, Bottom;
        }

        // DCOMPOSITION_BITMAP_INTERPOLATION_MODE and DCOMPOSITION_BORDER_MODE
        public const int Nearest = 0, Linear = 1, HardEdge = 1;

        [DllImport("dcomp.dll")]
        static extern int DCompositionCreateDevice2(IntPtr renderer, ref Guid iid, out IDevice device);

        static IDevice device;

        /// <summary>The app's device, made at the first call; null where Windows has none. On the app's thread alone.</summary>
        public static IDevice Device
        {
            get
            {
                if (device != null)
                    return device;
                try
                {
                    Guid iid = typeof(IDevice).GUID;
                    int hr = DCompositionCreateDevice2(IntPtr.Zero, ref iid, out IDevice made);
                    if (hr >= 0)
                        device = made;
                    else
                        Log.Warn($"DirectComposition: 0x{hr:X8}: Coherence cuts macOS's windows out of its screen");
                }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
                {
                    Log.Warn("DirectComposition: " + e.Message);
                }
                return device;
            }
        }

        public static void Release(object com)
        {
            if (com != null && Marshal.IsComObject(com))
                Marshal.ReleaseComObject(com);
        }
    }

    /// <summary>What a surface shows that is drawn from macOS's whole screen (WindowSurfaces.Follow).</summary>
    enum Shape
    {
        /// <summary>A window: its own picture gives its corners, its shadow and what is translucent in it.</summary>
        Window,
        /// <summary>One of macOS's glass, which mixes with what lies behind it: its own picture gives its shape and its shadow alone.</summary>
        Glass,
        /// <summary>A part of the screen as it is: a surface that never has a picture of its own.</summary>
        Plain,
    }

    /// <summary>
    /// The surfaces of a VM's windows: each holds the picture of one macOS window, which the VM's
    /// graphics driver fills as macOS draws the window (its "vMac-M.Window" message, with the numbers
    /// of its module doc: 4 to 10). On the app's thread alone.
    /// </summary>
    sealed class WindowSurfaces : IDisposable
    {
        const int Hears = 4, Opens = 5, Closes = 6, Follows = 7, Sees = 8, Leaves = 9, Shows = 10;
        /// <summary>Beside Follows: a plain part of the screen, a window of glass; and with no place, that the window's own last picture is current.</summary>
        const long Plain = 1L << 40, Glass = 1L << 41, Current = 1L << 42;
        /// <summary>The driver's answer where it has such surfaces: one without them answers 0 or 1.</summary>
        const long HasSurfaces = 0x564D0001;
        static readonly uint Message = Win32.RegisterWindowMessage("vMac-M.Window");

        readonly IntPtr vmWindow;
        readonly Listener listener;
        readonly Dictionary<ulong, Action<int, int>> heard = new Dictionary<ulong, Action<int, int>>();

        /// <summary>Takes the driver's news: posted to this window, which shows nowhere.</summary>
        sealed class Listener : NativeWindow
        {
            readonly WindowSurfaces owner;

            public Listener(WindowSurfaces owner)
            {
                this.owner = owner;
                CreateHandle(new CreateParams { Caption = "vMac-M surfaces", Parent = (IntPtr)(-3) /* HWND_MESSAGE */ });
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WindowSurfaces.Message && WindowSurfaces.Message != 0)
                {
                    long size = (long)m.LParam;
                    if (owner.heard.TryGetValue(unchecked((ulong)(long)m.WParam), out Action<int, int> tell))
                        tell((int)(size & 0xFFFF), (int)((size >> 16) & 0xFFFF));
                    return;
                }
                base.WndProc(ref m);
            }
        }

        WindowSurfaces(IntPtr vmWindow)
        {
            this.vmWindow = vmWindow;
            listener = new Listener(this);
        }

        /// <summary>
        /// The surfaces of the VM whose window is @vmWindow; null where its driver has none, or Windows can't show them, or,
        /// @busy, the window did not answer in time.
        /// </summary>
        public static WindowSurfaces Of(IntPtr vmWindow, out bool busy)
        {
            busy = false;
            if (Composition.Device == null)
                return null;
            var made = new WindowSurfaces(vmWindow);
            if (made.Ask(Hears, made.listener.Handle) == HasSurfaces)
                return made;
            busy = !made.Answered;
            made.listener.DestroyHandle();
            return null;
        }

        /// <summary>Whether the VM's window answered the last question in time: a PC short of memory may keep it busy for longer.</summary>
        public bool Answered { get; private set; } = true;

        long Ask(long what, IntPtr of)
        {
            Answered = Win32.SendMessageTimeout(vmWindow, Message, (IntPtr)what, of, 0x0002, 2000, out IntPtr answer) != IntPtr.Zero;
            return Answered ? (long)answer : 0;
        }

        /// <summary>
        /// Has the driver draw a surface from the picture of macOS's whole screen from now on, whose pixels @place are the
        /// window's, but for those in @holes, which another window covers: there it keeps what it shows. A window with no
        /// picture of its own yet is drawn so from its first one on, but for a Plain one, which shows at once. False where
        /// the driver does not.
        /// </summary>
        public bool Follow(WindowSurface surface, Rectangle place, IEnumerable<Rectangle> holes, Shape shape)
        {
            long which = (long)surface.Theirs << 8, at = Packed(place);
            if (at == 0)
                return false;
            foreach (Rectangle hole in holes)
            {
                if (Ask(Leaves | which, (IntPtr)Packed(hole)) != 1)
                    return false;
            }
            return Ask(Follows | which | (shape == Shape.Plain ? Plain : shape == Shape.Glass ? Glass : 0), (IntPtr)at) == 1;
        }

        /// <summary>
        /// Has the driver draw a surface from the window's own pictures again: from the last one at once where that is
        /// @current, as macOS's side went on sending them; else from the next one, and what it shows stays until then.
        /// </summary>
        public void Unfollow(WindowSurface surface, bool current) => Ask(Follows | (long)surface.Theirs << 8 | (current ? Current : 0), IntPtr.Zero);

        /// <summary>
        /// Tells the driver which window shows a surface: it draws the surface in the colors of the screen that window lies on,
        /// and anew as it is told of another one.
        /// </summary>
        public void ShownBy(WindowSurface surface, IntPtr window) => Ask(Shows | (long)surface.Theirs << 8, window);

        /// <summary>A rectangle of macOS's screen as the driver's message takes it: 16 bits a number; 0 for one it doesn't take.</summary>
        static long Packed(Rectangle r) =>
            r.X < 0 || r.Y < 0 || r.Width <= 0 || r.Height <= 0 || r.X > 0xFFFF || r.Y > 0xFFFF || r.Width > 0xFFFF || r.Height > 0xFFFF ? 0
                : unchecked((long)((uint)r.X | (ulong)(uint)r.Y << 16 | (ulong)(uint)r.Width << 32 | (ulong)(uint)r.Height << 48));

        /// <summary>Whether anything of the picture of macOS's whole screen shows here: the VM's hidden window draws none of it while not.</summary>
        public void See(bool whole) => Ask(Sees, (IntPtr)(whole ? 1 : 0));

        static ulong NewName()
        {
            var bytes = new byte[8];
            using (var random = RandomNumberGenerator.Create())
                random.GetBytes(bytes);
            ulong name = BitConverter.ToUInt64(bytes, 0);
            return name == 0 ? 1 : name;
        }

        /// <summary>
        /// Opens a surface: its name, which macOS's side presents pictures under, and what shows it, to be hung into a
        /// visual. @news hears the size of its picture's window in pixels as the first picture comes, and at each other
        /// size; 0 by 0 once it has none. Null where the driver has no more, or did not answer in time (Answered).
        /// </summary>
        public WindowSurface Open(Action<int, int> news)
        {
            ulong name = NewName();
            long theirs = Ask(Opens, unchecked((IntPtr)(long)name));
            if (theirs == 0)
            {
                // What the driver opens after all, nobody would close: it hears of that next.
                if (!Answered)
                    Win32.PostMessage(vmWindow, Message, (IntPtr)Closes, unchecked((IntPtr)(long)name));
                return null;
            }
            IntPtr handle = Win32.HandleOf(vmWindow, (IntPtr)theirs);
            object content = null;
            int hr = handle == IntPtr.Zero ? -1 : Composition.Device.CreateSurfaceFromHandle(handle, out content);
            if (hr < 0 || content == null)
            {
                Log.Warn($"a window's surface can't be shown: {(handle == IntPtr.Zero ? "its handle can't be duplicated" : $"0x{hr:X8}")}");
                if (handle != IntPtr.Zero)
                    Win32.CloseHandle(handle);
                Ask(Closes, unchecked((IntPtr)(long)name));
                return null;
            }
            heard[name] = news;
            return new WindowSurface(this, name, (IntPtr)theirs, handle, content);
        }

        public void Close(WindowSurface surface)
        {
            if (heard.Remove(surface.Name) && Win32.IsWindow(vmWindow))
                Ask(Closes, unchecked((IntPtr)(long)surface.Name));
        }

        public void Dispose()
        {
            heard.Clear();
            listener.DestroyHandle();
        }
    }

    /// <summary>One window's surface (WindowSurfaces.Open).</summary>
    sealed class WindowSurface : IDisposable
    {
        readonly WindowSurfaces owner;
        IntPtr handle;
        public ulong Name { get; }
        /// <summary>Its handle in the VM's process, by which the driver knows it too.</summary>
        public IntPtr Theirs { get; }
        /// <summary>What a visual shows it by.</summary>
        public object Content { get; private set; }

        public WindowSurface(WindowSurfaces owner, ulong name, IntPtr theirs, IntPtr handle, object content)
        {
            this.owner = owner;
            Name = name;
            Theirs = theirs;
            this.handle = handle;
            Content = content;
        }

        public bool Follow(Rectangle place, IEnumerable<Rectangle> holes, Shape shape) => owner.Follow(this, place, holes, shape);
        public void Unfollow(bool current) => owner.Unfollow(this, current);
        public void ShownBy(IntPtr window) => owner.ShownBy(this, window);

        public void Dispose()
        {
            if (Content == null)
                return;
            owner.Close(this);
            Composition.Release(Content);
            Content = null;
            Win32.CloseHandle(handle);
            handle = IntPtr.Zero;
        }
    }

    /// <summary>
    /// A macOS window's own picture in its window of Windows, with macOS's round corners and what is
    /// translucent in it, and macOS's shadow around it. The shadow lies in a second window, which belongs to the
    /// first: Windows keeps it with it in front and behind, minimizes it with it and closes it with it. That
    /// window shows what of the picture lies outside the first, none of what lies in it, and the mouse
    /// goes through it to what is there. macOS's menu bar, a plain part of its screen, has none around.
    /// </summary>
    sealed class SurfacePicture : IDisposable
    {
        readonly Form window;
        readonly bool topmost, shadowed;
        readonly Action changed;
        readonly PicturePlace place = new PicturePlace();
        WindowSurface surface;
        Composition.ITarget target, aroundTarget;
        Composition.IVisual visual, aroundRoot;
        readonly Composition.IVisual[] strips = new Composition.IVisual[4];
        Surround around;
        bool shown;
        IntPtr screen;

        /// <summary>The window around, for the shadow.</summary>
        sealed class Surround : NativeWindow
        {
            public Surround(IntPtr owner, bool topmost)
            {
                CreateHandle(new CreateParams
                {
                    Caption = "",
                    Parent = owner,
                    Style = unchecked((int)0x80000000), // WS_POPUP
                    // WS_EX_NOREDIRECTIONBITMAP, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW; WS_EX_LAYERED with WS_EX_TRANSPARENT:
                    // the mouse goes through the window, to other programs' windows too.
                    ExStyle = 0x00200000 | 0x08000000 | 0x80 | 0x00080000 | 0x20 | (topmost ? 0x8 : 0),
                });
            }
        }

        SurfacePicture(Form window, bool topmost, bool shadowed, Action changed)
        {
            this.window = window;
            this.topmost = topmost;
            this.shadowed = shadowed;
            this.changed = changed;
            window.VisibleChanged += ShadowWithWindow;
        }

        /// <summary>
        /// The shadow shows where its window does, right in front of that one: Windows puts a window it makes in front of all
        /// others, and from then on keeps both together. Minimized, it hides the shadow, and shows it again, with its window.
        /// </summary>
        void ShadowWithWindow(object sender, EventArgs e)
        {
            if (around == null || !shown)
                return;
            if (!window.Visible)
            {
                Win32.ShowWindow(around.Handle, 0); // SW_HIDE
                return;
            }
            IntPtr front = window.Handle;
            do
                front = Win32.GetWindow(front, Win32.GW_HWNDPREV);
            while (front == around.Handle);
            // Nothing lies in front, or only windows that stay in front of all others, as this one does not.
            if (!topmost && front != IntPtr.Zero && ((long)Win32.GetWindowLongPtr(front, -20 /* GWL_EXSTYLE */) & 0x8) != 0)
                front = Win32.HWND_TOP;
            Win32.SetWindowPos(around.Handle, front, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | Win32.SWP_SHOWWINDOW);
        }

        /// <summary>
        /// A picture for @window, whose surface @surfaces opens; null where there is none. @changed is called as its first
        /// whole picture came (Ready), at each one of another size (Pictured), and as it has none any more. @shadowed: what
        /// lies around the window in it shows too.
        /// </summary>
        public static SurfacePicture For(Form window, bool topmost, WindowSurfaces surfaces, Action changed, bool shadowed = true)
        {
            var p = new SurfacePicture(window, topmost, shadowed, changed);
            p.surface = surfaces.Open(p.Heard);
            if (p.surface == null)
                return null;
            if (p.Build())
                return p;
            p.Dispose();
            return null;
        }

        /// <summary>The name macOS's side presents the window's pictures under.</summary>
        public ulong Name => surface?.Name ?? 0;

        /// <summary>Whether a whole picture has come.</summary>
        public bool Ready => place.HasPicture;

        /// <summary>The window's size in pixels in its newest picture, as the driver told it; empty where there is none.</summary>
        public Size Pictured { get; private set; }

        /// <summary>The picture is drawn from macOS's whole screen (WindowSurfaces.Follow).</summary>
        public bool Follow(Rectangle place, IEnumerable<Rectangle> holes, Shape shape) => surface != null && surface.Follow(place, holes, shape);

        /// <summary>The picture is drawn from the window's own pictures again (WindowSurfaces.Unfollow).</summary>
        public void Unfollow(bool current) => surface?.Unfollow(current);

        static bool Ok(int hr, string what)
        {
            if (hr >= 0)
                return true;
            Log.Warn($"DirectComposition: {what}: 0x{hr:X8}");
            return false;
        }

        /// <summary>Tells the driver of the screen the window lies on, once for each it comes to.</summary>
        void TellScreen()
        {
            IntPtr now = Win32.MonitorFromWindow(window.Handle, Win32.MONITOR_DEFAULTTONEAREST);
            if (now == screen)
                return;
            screen = now;
            surface.ShownBy(window.Handle);
        }

        bool Build()
        {
            Composition.IDevice d = Composition.Device;
            if (!Ok(d.CreateTargetForHwnd(window.Handle, true, out target), "a window's target") || !Ok(d.CreateVisual(out visual), "a visual"))
                return false;
            visual.SetContent(surface.Content);
            TellScreen();
            if (!shadowed)
                return true;
            around = new Surround(window.Handle, topmost);
            if (!Ok(d.CreateTargetForHwnd(around.Handle, true, out aroundTarget), "a shadow's target") || !Ok(d.CreateVisual(out aroundRoot), "a visual"))
                return false;
            for (int i = 0; i < strips.Length; i++)
            {
                if (!Ok(d.CreateVisual(out strips[i]), "a visual"))
                    return false;
                strips[i].SetBorderMode(Composition.HardEdge);
                strips[i].SetContent(surface.Content);
                aroundRoot.AddVisual(strips[i], true, null);
            }
            return true;
        }

        void Heard(int width, int height)
        {
            bool before = Ready;
            place.Pictured(width, height);
            Pictured = Ready ? new Size(width, height) : Size.Empty;
            if (before == Ready && Ready)
                Lay();
            changed();
        }

        double originX, originY, scale = 1, pixels = 1;
        Rectangle at;

        /// <summary>
        /// The window's frame in macOS (@x to @h, in points, with what a menu's window keeps around it), where macOS's
        /// screen lies on Windows', its pixels for a point there and here, and the window of Windows for it.
        /// </summary>
        public void Place(double x, double y, double w, double h, double originX, double originY, double scale, double pixels, Rectangle at)
        {
            place.Moved(x, y, w, h);
            this.originX = originX;
            this.originY = originY;
            this.scale = scale;
            this.pixels = pixels;
            this.at = at;
            TellScreen();
            if (shown)
                Lay();
        }

        /// <summary>Shows the picture in the window, and its shadow around it.</summary>
        public void Show()
        {
            if (!shown)
            {
                shown = true;
                target.SetRoot(visual);
                aroundTarget?.SetRoot(aroundRoot);
            }
            Lay();
            if (window.WindowState != FormWindowState.Minimized)
                ShadowWithWindow(null, null);
            Composition.Device.WaitForCommitCompletion();
        }

        /// <summary>Takes the picture out of the window: it shows another way again.</summary>
        public void Hide()
        {
            if (!shown)
                return;
            shown = false;
            if (around != null)
                Win32.ShowWindow(around.Handle, 0); // SW_HIDE
            target.SetRoot(null);
            aroundTarget?.SetRoot(null);
            Composition.Device.Commit();
        }

        static void Put(Composition.IVisual v, double left, double top, double scale)
        {
            v.SetOffsetX((float)left);
            v.SetOffsetY((float)top);
            var m = new Composition.Matrix { M11 = (float)scale, M22 = (float)scale };
            v.SetTransform(ref m);
            v.SetBitmapInterpolationMode(scale == 1 ? Composition.Nearest : Composition.Linear);
        }

        void Lay()
        {
            if (!shown || !Ready || at.Width <= 0)
                return;
            PictureLayout l = place.Lay(originX, originY, scale, pixels, new PixelEdges(at.Left, at.Top, at.Right, at.Bottom));
            Put(visual, l.Left - at.Left, l.Top - at.Top, l.Scale);
            if (around == null)
            {
                Composition.Device.Commit();
                return;
            }
            int left = (int)l.Around.Left, top = (int)l.Around.Top;
            Win32.SetWindowPos(around.Handle, IntPtr.Zero, left, top, (int)l.Around.Width, (int)l.Around.Height,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
            for (int i = 0; i < strips.Length; i++)
            {
                PixelEdges e = l.Strips[i];
                var clip = new Composition.Box { Left = (float)e.Left, Top = (float)e.Top, Right = (float)e.Right, Bottom = (float)e.Bottom };
                Put(strips[i], l.Left - left, l.Top - top, l.Scale);
                strips[i].SetClip(ref clip);
            }
            Composition.Device.Commit();
        }

        public void Dispose()
        {
            if (surface == null)
                return;
            window.VisibleChanged -= ShadowWithWindow;
            shown = false;
            target?.SetRoot(null);
            aroundTarget?.SetRoot(null);
            for (int i = 0; i < strips.Length; i++)
            {
                strips[i]?.SetContent(null);
                Composition.Release(strips[i]);
                strips[i] = null;
            }
            visual?.SetContent(null);
            Composition.Release(visual);
            Composition.Release(aroundRoot);
            Composition.Release(target);
            Composition.Release(aroundTarget);
            visual = aroundRoot = null;
            target = aroundTarget = null;
            Composition.Device.Commit();
            around?.DestroyHandle();
            around = null;
            surface.Dispose();
            surface = null;
        }
    }
}
