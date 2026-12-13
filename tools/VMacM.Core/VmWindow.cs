// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// The windows of a running VM, one for each of its displays, and their full screen: a window that covers its screen,
    /// with nothing of Windows over it, gets its pictures to the screen the shortest way. The window does it itself, as for
    /// Ctrl+Alt+Enter and the item of its system menu (Reims, reims-vgpu-window's windows/full_screen.rs).
    /// </summary>
    public static class VmWindow
    {
        const uint WM_SYSCOMMAND = 0x0112;
        static readonly IntPtr Cover = (IntPtr)0x0F20, Back = (IntPtr)0x0F30;
        const int GWL_STYLE = -16;
        const long WS_CAPTION = 0x00C00000;
        /// <summary>The window class of the line that names the keys over a full-screen window.</summary>
        const string HintClass = "reims-vgpu.hint";

        delegate bool EnumWindowsProc(IntPtr window, IntPtr param);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc proc, IntPtr param);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder name, int max);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        /// <summary>The windows the process @pid shows, one for each display of the VM.</summary>
        public static List<IntPtr> Of(int pid)
        {
            var found = new List<IntPtr>();
            EnumWindows((window, param) =>
            {
                GetWindowThreadProcessId(window, out uint owner);
                if (owner == pid && IsWindowVisible(window) && !IsHint(window))
                    found.Add(window);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static bool IsHint(IntPtr window)
        {
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            return name.ToString() == HintClass;
        }

        /// <summary>Whether a VM's window covers its screen: it has no title bar then.</summary>
        public static bool IsFullScreen(IntPtr window) => ((long)GetWindowLongPtr(window, GWL_STYLE) & WS_CAPTION) == 0;

        /// <summary>
        /// Makes a VM's window cover the screen it is on, or brings it back to its size and place. False where the window did not
        /// do so in @milliseconds, as that of a VM started by an earlier version of vMac-M.
        /// </summary>
        public static bool SetFullScreen(IntPtr window, bool on, int milliseconds = 3000)
        {
            if (IsFullScreen(window) == on)
                return true;
            if (!PostMessage(window, WM_SYSCOMMAND, on ? Cover : Back, IntPtr.Zero))
                return false;
            var waited = Stopwatch.StartNew();
            while (IsFullScreen(window) != on)
            {
                if (waited.ElapsedMilliseconds > milliseconds)
                    return false;
                Thread.Sleep(20);
            }
            return true;
        }

        /// <summary>Makes the windows of a running VM cover their screens, or brings them back.</summary>
        public static void SetFullScreen(Vm vm, bool on)
        {
            List<IntPtr> windows = vm.Pid is int pid ? Of(pid) : new List<IntPtr>();
            if (windows.Count == 0)
                throw new VMacException($"{vm.DisplayName} has no window on this desktop: it runs without one.");
            if (windows.Count(w => SetFullScreen(w, on)) < windows.Count)
                throw new VMacException($"{vm.DisplayName}'s window did not {(on ? "go full screen" : "come back from full screen")}.");
        }
    }
}
