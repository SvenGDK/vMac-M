// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace VMacM.App
{
    /// <summary>What the app asks of Windows beyond Windows Forms.</summary>
    static class Win32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
            public RECT(int l, int t, int r, int b)
            {
                Left = l;
                Top = t;
                Right = r;
                Bottom = b;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X, Y;
        }

        // ------------------------------------------------------------------- windows

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

        public static string TitleOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>The visible top-level windows of a VM's process, one for each of its displays.</summary>
        public static List<IntPtr> WindowsOf(int pid) => VmWindow.Of(pid);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string name);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hwnd, uint which);
        /// <summary>GetWindow: the window right in front of one.</summary>
        public const uint GW_HWNDPREV = 3;

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DuplicateHandle(IntPtr from, IntPtr handle, IntPtr to, out IntPtr made, uint access, bool inherit, uint options);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        /// <summary>A handle of this process for what @handle names in the process of the window @hwnd; zero where Windows gives none.</summary>
        public static IntPtr HandleOf(IntPtr hwnd, IntPtr handle)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            IntPtr process = OpenProcess(0x0040 /* PROCESS_DUP_HANDLE */, false, pid);
            if (process == IntPtr.Zero)
                return IntPtr.Zero;
            bool made = DuplicateHandle(process, handle, GetCurrentProcess(), out IntPtr ours, 0, false, 2 /* DUPLICATE_SAME_ACCESS */);
            CloseHandle(process);
            return made ? ours : IntPtr.Zero;
        }

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40,
            SWP_NOOWNERZORDER = 0x200, SWP_ASYNCWINDOWPOS = 0x4000;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero, HWND_TOPMOST = (IntPtr)(-1), HWND_NOTOPMOST = (IntPtr)(-2);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int cmd);

        public const int SW_RESTORE = 9, SW_SHOWNOACTIVATE = 4, SW_MINIMIZE = 6;

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;

        [DllImport("user32.dll")]
        public static extern bool AdjustWindowRectExForDpi(ref RECT rect, int style, bool menu, int exStyle, uint dpi);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        public const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int Size;
            public RECT Monitor;
            public RECT Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        public static extern bool FlashWindowEx(ref FLASHWINFO info);

        [StructLayout(LayoutKind.Sequential)]
        public struct FLASHWINFO
        {
            public int Size;
            public IntPtr Hwnd;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        // ----------------------------------------------------------------------- DWM

        [StructLayout(LayoutKind.Sequential)]
        public struct DWM_THUMBNAIL_PROPERTIES
        {
            public int Flags;
            public RECT Destination;
            public RECT Source;
            public byte Opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool Visible;
            [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
        }

        public const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_RECTSOURCE = 0x2, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8,
            DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

        [DllImport("dwmapi.dll")]
        public static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

        [DllImport("dwmapi.dll")]
        public static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

        [DllImport("dwmapi.dll")]
        public static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34, DWMWA_CLOAKED = 14;
        /// <summary>Values of DWMWA_BORDER_COLOR: Windows' own line around a window, or none.</summary>
        public const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF), DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

        // ------------------------------------------------------------------- regions

        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

        [DllImport("gdi32.dll")]
        static extern IntPtr ExtCreateRegion(IntPtr transform, uint count, byte[] data);

        /// <summary>
        /// How far macOS's corner of radius @r cuts into the row whose middle lies @d below the window's
        /// edge, in pixels from the window's side. macOS rounds with Apple's continuous corner, three
        /// Bezier curves that begin 1.528665 radii from the corner and meet the sides without a jump in
        /// curvature; a circle of the radius leaves a sliver of macOS's desktop at each corner's shoulders
        /// (measured in macOS 27.2: 9 pixels in the first row of a window with 16 points at twice the size).
        /// </summary>
        static double ContinuousCorner(double r, double d)
        {
            const double reach = 1.528665, a = 1.08849296, b = 0.86840694, c = 0.63149379, e = 0.07491139, f = 0.37282383, g = 0.16905956;
            if (r <= 0 || d >= reach * r)
                return 0;
            d = Math.Max(0, d) / r;
            // Each curve as (x from the side, y from the top), in radii: y grows along all three.
            double[][] curves =
            {
                new[] { reach, 0, a, 0, b, 0, c, e },
                new[] { c, e, f, g, g, f, e, c },
                new[] { e, c, 0, b, 0, a, 0, reach },
            };
            foreach (double[] k in curves)
            {
                if (d > k[7])
                    continue;
                double lo = 0, hi = 1;
                for (int i = 0; i < 40; i++)
                {
                    double t = (lo + hi) / 2, u = 1 - t;
                    double y = u * u * u * k[1] + 3 * u * u * t * k[3] + 3 * u * t * t * k[5] + t * t * t * k[7];
                    if (y < d)
                        lo = t;
                    else
                        hi = t;
                }
                double s = (lo + hi) / 2, v = 1 - s;
                return r * (v * v * v * k[0] + 3 * v * v * s * k[2] + 3 * v * s * s * k[4] + s * s * s * k[6]);
            }
            return 0;
        }

        /// <summary>
        /// macOS's shape of a window of @width by @height pixels whose corners it rounds by @radii (top
        /// left, top right, bottom right, bottom left, in pixels), as rectangles from top to bottom: a
        /// row of pixels where a corner cuts, rows of one width joined, and the rest between the corners.
        /// A pixel belongs to the shape where its middle does.
        /// </summary>
        public static List<RECT> RoundedBands(int width, int height, double[] radii)
        {
            const double reach = 1.528665;
            // A corner's curve takes 1.528665 radii of each side: two corners share a side.
            double limit = Math.Min(width, height) / (2 * reach);
            double tl = Math.Min(limit, Math.Max(0, radii[0])), tr = Math.Min(limit, Math.Max(0, radii[1]));
            double br = Math.Min(limit, Math.Max(0, radii[2])), bl = Math.Min(limit, Math.Max(0, radii[3]));
            int Inset(double r, double d) => Math.Max(0, (int)Math.Ceiling(ContinuousCorner(r, d)));
            int top = Math.Min(height, (int)Math.Ceiling(reach * Math.Max(tl, tr)));
            int bottom = Math.Min(height - top, (int)Math.Ceiling(reach * Math.Max(bl, br)));
            var rects = new List<RECT>();
            void Add(int left, int y, int right, int end)
            {
                if (right <= left || end <= y)
                    return;
                RECT last = rects.Count > 0 ? rects[rects.Count - 1] : default(RECT);
                if (rects.Count > 0 && last.Left == left && last.Right == right && last.Bottom == y)
                    rects[rects.Count - 1] = new RECT(left, last.Top, right, end);
                else
                    rects.Add(new RECT(left, y, right, end));
            }
            for (int y = 0; y < top; y++)
                Add(Inset(tl, y + 0.5), y, width - Inset(tr, y + 0.5), y + 1);
            Add(0, top, width, height - bottom);
            for (int y = height - bottom; y < height; y++)
                Add(Inset(bl, height - y - 0.5), y, width - Inset(br, height - y - 0.5), y + 1);
            return rects;
        }

        /// <summary>
        /// A region of @rects, which lie from top to bottom in a window of @width by @height pixels.
        /// Windows owns the region once SetWindowRgn took it.
        /// </summary>
        public static IntPtr RegionOf(List<RECT> rects, int width, int height)
        {
            // RGNDATA: a header of 32 bytes (its size, RDH_RECTANGLES, the count, the rectangles' size, their bounds), then the rectangles.
            var data = new byte[32 + rects.Count * 16];
            void Put(int at, int value) => BitConverter.GetBytes(value).CopyTo(data, at);
            Put(0, 32);
            Put(4, 1);
            Put(8, rects.Count);
            Put(12, rects.Count * 16);
            Put(16, 0);
            Put(20, 0);
            Put(24, width);
            Put(28, height);
            for (int i = 0; i < rects.Count; i++)
            {
                Put(32 + i * 16, rects[i].Left);
                Put(36 + i * 16, rects[i].Top);
                Put(40 + i * 16, rects[i].Right);
                Put(44 + i * 16, rects[i].Bottom);
            }
            return ExtCreateRegion(IntPtr.Zero, (uint)data.Length, data);
        }

        // -------------------------------------------------------------------- appbars

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int Size;
            public IntPtr Hwnd;
            public uint CallbackMessage;
            public uint Edge;
            public RECT Rect;
            public IntPtr LParam;
        }

        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABE_TOP = 1;
        public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;

        [DllImport("shell32.dll")]
        public static extern UIntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

        // -------------------------------------------------------------------- cursors

        [StructLayout(LayoutKind.Sequential)]
        public struct ICONINFO
        {
            [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
            public int HotspotX, HotspotY;
            public IntPtr Mask, Color;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr CreateIconIndirect(ref ICONINFO info);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        public static extern bool DestroyCursor(IntPtr cursor);

        [DllImport("user32.dll")]
        public static extern IntPtr SetCursor(IntPtr cursor);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bits, IntPtr data);

        // ------------------------------------------------------------------- keyboard

        public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint VkCode, ScanCode, Flags, Time;
            public IntPtr ExtraInfo;
        }

        public const int WH_KEYBOARD_LL = 13;
        public const uint LLKHF_EXTENDED = 0x01, LLKHF_INJECTED = 0x10, LLKHF_UP = 0x80;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        public static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string name);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint code, uint type);

        public const uint MAPVK_VK_TO_VSC_EX = 4;

        // ------------------------------------------------------------------ clipboard

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        public const int WM_CLIPBOARDUPDATE = 0x031D;

        // ------------------------------------------------- taskbar: a window's app

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct PropertyKey
        {
            public Guid FormatId;
            public uint PropertyId;
            public PropertyKey(Guid id, uint pid)
            {
                FormatId = id;
                PropertyId = pid;
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [DllImport("shell32.dll")]
        static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        static readonly Guid AppUserModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

        /// <summary>
        /// The app Windows takes a window for on the taskbar: windows of one ID group on one
        /// button, with the icon, name and command that pinning keeps. Nulls take it all back.
        /// </summary>
        public static void SetWindowApp(IntPtr hwnd, string appId, string relaunchCommand, string displayName, string iconFile)
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out IPropertyStore store) != 0 || store == null)
                return;
            try
            {
                // The relaunch keys first: Windows reads them when the ID comes.
                Set(store, 2, relaunchCommand);
                Set(store, 4, displayName);
                Set(store, 3, iconFile);
                Set(store, 5, appId);
                store.Commit();
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        static void Set(IPropertyStore store, uint id, string value)
        {
            var key = new PropertyKey(AppUserModel, id);
            var v = new PropVariant();
            if (value != null)
            {
                v.Type = 31; // VT_LPWSTR
                v.Pointer = Marshal.StringToCoTaskMemUni(value);
            }
            try
            {
                store.SetValue(ref key, ref v);
            }
            finally
            {
                if (v.Pointer != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(v.Pointer);
            }
        }

        // ------------------------------------------------- taskbar: a window's button

        [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr hwnd);
            [PreserveSig] int DeleteTab(IntPtr hwnd);
            [PreserveSig] int ActivateTab(IntPtr hwnd);
            [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        class TaskbarList
        {
        }

        /// <summary>
        /// Shows or hides a window's taskbar button, another process's window too. The taskbar's
        /// object is made for each call: one kept from a thread that has ended since cannot be used
        /// any more, and a VM that starts for one app hides its button from a thread of its own.
        /// A taskbar that cannot be reached leaves the button as it is.
        /// </summary>
        public static void TaskbarButton(IntPtr hwnd, bool show)
        {
            ITaskbarList taskbar = null;
            try
            {
                taskbar = (ITaskbarList)new TaskbarList();
                taskbar.HrInit();
                if (show)
                    taskbar.AddTab(hwnd);
                else
                    taskbar.DeleteTab(hwnd);
            }
            catch (Exception e) when (e is COMException || e is InvalidComObjectException || e is InvalidCastException)
            {
                Log.Warn($"the taskbar's button of a window: {e.Message}");
            }
            finally
            {
                if (taskbar != null)
                    Marshal.ReleaseComObject(taskbar);
            }
        }
    }
}
