// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>A window of macOS, as vMac-M's agent reports it, in macOS's points.</summary>
    sealed class MacWindow
    {
        public long Id;
        public int Pid;
        public string App = "", Title = "", Bundle = "";
        public double X, Y, W, H, Alpha;
        /// <summary>The whole window as macOS has it: a menu's keeps room for its shadow around what it holds, and X to H are what it holds.</summary>
        public double WholeX, WholeY, WholeW, WholeH;
        /// <summary>The window it belongs to, as a sheet or a popover does; 0: none.</summary>
        public long Parent;
        /// <summary>
        /// Not a window but what one draws that is clear else and as large as the screen: the Dock, Notification
        /// Center's banners. It stays in macOS, and covers macOS's windows there.
        /// </summary>
        public bool IsPart;
        double[] drawn;
        public int Layer;
        /// <summary>
        /// The radii of its corners as macOS rounds them, in points: top left, top right, bottom right,
        /// bottom left; null where the agent names none.
        /// </summary>
        public double[] Radii;

        static readonly HashSet<string> SystemBundles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "com.apple.WindowManager", "com.apple.controlcenter", "com.apple.notificationcenterui", "com.apple.systemuiserver",
        };

        /// <summary>
        /// A piece of macOS itself among the apps' windows, such as the handle between two tiled windows
        /// or Stage Manager's strip (WindowManager's): on the screen, but no app's window of the taskbar.
        /// </summary>
        public bool IsSystemUi => SystemBundles.Contains(Bundle ?? "") || App == "WindowManager";

        /// <summary>Its window has room for its shadow around what it holds: a menu's, an alert's.</summary>
        public bool HoldsShadow => WholeW > W + 1 || WholeH > H + 1;

        /// <summary>What a clear window as large as the screen draws (IsPart); null where it draws nothing, or is no such window.</summary>
        public MacWindow DrawnPart()
        {
            if (drawn == null || drawn[2] < 1 || drawn[3] < 1)
                return null;
            return new MacWindow
            {
                Id = Id, Pid = Pid, App = App, Bundle = Bundle, Layer = Layer, Alpha = Alpha, IsPart = true, X = drawn[0], Y = drawn[1], W = drawn[2], H = drawn[3],
                WholeX = drawn[0], WholeY = drawn[1], WholeW = drawn[2], WholeH = drawn[3],
            };
        }

        /// <summary>Takes over the frame of a message about windows that moved.</summary>
        public void MovedTo(Dictionary<string, object> d)
        {
            X = d.Num("x");
            Y = d.Num("y");
            W = d.Num("w");
            H = d.Num("h");
            WholeX = d.Num("wx", X);
            WholeY = d.Num("wy", Y);
            WholeW = d.Num("ww", W);
            WholeH = d.Num("wh", H);
        }

        public static MacWindow From(Dictionary<string, object> d)
        {
            MacWindow w = Read(d);
            bool whole = d.Num("ww") > 0 && d.Num("wh") > 0;
            w.WholeX = whole ? d.Num("wx") : w.X;
            w.WholeY = whole ? d.Num("wy") : w.Y;
            w.WholeW = whole ? d.Num("ww") : w.W;
            w.WholeH = whole ? d.Num("wh") : w.H;
            w.Parent = d.Long("parent");
            if (d.ContainsKey("dw"))
                w.drawn = new[] { d.Num("dx"), d.Num("dy"), d.Num("dw"), d.Num("dh") };
            return w;
        }

        static MacWindow Read(Dictionary<string, object> d) => new MacWindow
        {
            Id = d.Long("id"),
            Pid = (int)d.Long("pid"),
            App = d.Str("app") ?? "",
            Title = d.Str("title") ?? "",
            Bundle = d.Str("bundle") ?? "",
            X = d.Num("x"),
            Y = d.Num("y"),
            W = d.Num("w"),
            H = d.Num("h"),
            Layer = (int)d.Long("layer"),
            Alpha = d.Num("alpha", 1),
            Radii = RadiiOf(d),
        };

        static double[] RadiiOf(Dictionary<string, object> d)
        {
            List<object> list = d.List("radii");
            if (list == null || list.Count != 4)
                return null;
            var radii = new double[4];
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    radii[i] = Math.Max(0, Convert.ToDouble(list[i], CultureInfo.InvariantCulture));
                }
                catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException)
                {
                    return null;
                }
            }
            return radii.Any(r => r > 0) ? radii : null;
        }
    }

    /// <summary>
    /// Coherence for one VM: macOS's windows, each in a window of its own on the Windows desktop
    /// and taskbar. The VM's own window stays, hidden from the screen (DWM's cloak), and sized to
    /// the screen it was on; each macOS window shows the part of it where that window is, as a
    /// live DWM thumbnail, until macOS sends a picture of that window alone, with its shadow
    /// (Composition.cs; the VM's setting WindowSurfaces). Mouse and keyboard go to macOS through
    /// the VM's input monitor.
    /// </summary>
    sealed partial class CoherenceController : IDisposable
    {
        /// <summary>A format of vMac-M's own in a drag of Windows: what it carries is a drag of macOS's, on its way through Windows (DragDrop.cs).</summary>
        public const string OwnDrag = "vMac-M drag of macOS";

        static readonly uint CloakMessage = Win32.RegisterWindowMessage("vMac-M.Window");

        readonly AppHost host;
        public readonly VmSession Session;
        public Vm Vm => Session.Vm;
        IntPtr source;
        /// <summary>The window of this app that shows the screen of a VM with no window of its own; null for a VM that has one.</summary>
        VncViewer viewer;
        /// <summary>
        /// Coherence began for one app (vmacmctl launch-app, a Start menu shortcut): once macOS's last
        /// window is closed, nothing of the VM shows any more, and a VM with no window is let go of.
        /// </summary>
        public bool AppOnly;
        /// <summary>For one app: the apps that were asked for, by bundle ID or name. Their windows show whenever they opened.</summary>
        readonly HashSet<string> launched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// For one app: the windows other apps had open when it began. They stay in macOS; a window that opens
        /// afterwards shows, whichever app it belongs to (the Simulator's, where Xcode starts it). Null until the
        /// first list of windows.
        /// </summary>
        HashSet<long> leftInMac;
        bool hadWindow;
        DateTime emptySince = DateTime.MaxValue, entered;
        /// <summary>Looks every few seconds whether anything of the VM shows: while nothing does, its display rests.</summary>
        readonly System.Windows.Forms.Timer restTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        DateTime nothingSince = DateTime.MaxValue;
        bool resting;
        Win32.RECT savedRect;
        bool savedZoomed, savedFull;
        QmpClient qmp;
        InputQueue input;
        readonly Dictionary<long, CoherenceWindow> forms = new Dictionary<long, CoherenceWindow>();
        MenuBarStrip menuBar;
        readonly Dictionary<int, Icon> icons = new Dictionary<int, Icon>();
        readonly Dictionary<int, string> iconFiles = new Dictionary<int, string>();
        readonly HashSet<int> iconAsked = new HashSet<int>();
        IntPtr cursor;

        // macOS's screen in points, where it lies on Windows, and the VM window's client size
        double screenW = 1, screenH = 1, menuBarHeight = 24, menuBarCovers;
        Rectangle area;
        double scale = 1, originX, originY, macPixels = 1;
        int clientW = 1, clientH = 1;
        // Fires a moment after macOS's screen changed size: macOS's pointer is moved a step then.
        readonly System.Windows.Forms.Timer settled = new System.Windows.Forms.Timer { Interval = 700 };
        public long FrontWindow { get; private set; }
        public int FrontPid { get; private set; }
        /// <summary>The bundle ID of the app in front in macOS, which the keymap's rules for single apps go by; "" where it has none.</summary>
        public string FrontBundle { get; private set; } = "";

        public bool Active { get; private set; }
        public IntPtr Cursor => cursor;

        public CoherenceController(AppHost host, VmSession session)
        {
            this.host = host;
            Session = session;
            settled.Tick += (s, e) =>
            {
                settled.Stop();
                input?.Nudge();
            };
            restTimer.Tick += (s, e) =>
            {
                CheckRest();
                CheckAppOnly();
                if (Active && startAgain && Win32.IsWindow(source))
                    StartSurfaces();
            };
            followTimer.Tick += (s, e) =>
            {
                if (DateTime.UtcNow >= openAgain)
                    UpdateSurfaces();
                else
                    UpdateFollows();
            };
        }

        // ------------------------------------------------------------ enter, leave

        /// <summary>The VM's window of its first display: its title is the VM's name.</summary>
        IntPtr FindSource()
        {
            var windows = Win32.WindowsOf(Session.Pid);
            // Its title is the VM's name, and a hint the window adds after it.
            IntPtr named = windows.FirstOrDefault(h => IsFirstDisplay(Win32.TitleOf(h), Vm.DisplayName));
            if (named != IntPtr.Zero)
                return named;
            return windows.FirstOrDefault(h => !Win32.TitleOf(h).Contains("(port ") && Win32.GetClientRect(h, out var r) && r.Width > 0);
        }

        static bool IsFirstDisplay(string title, string name) =>
            title.StartsWith(name, StringComparison.Ordinal) && !title.Substring(name.Length).Contains("(port ");

        public void Enter()
        {
            if (Active)
                return;
            source = FindSource();
            if (source == IntPtr.Zero)
            {
                // A VM with no window, such as one the service started: its screen comes through QEMU's VNC server into a window of this app.
                viewer = new VncViewer(Vm);
                viewer.Lost += () => host.Post(() =>
                {
                    if (Active)
                        Leave();
                });
                viewer.Show();
                source = viewer.Handle;
            }
            hadWindow = false;
            // No window shows yet: where none ever does, the time counts from here.
            emptySince = DateTime.UtcNow;
            entered = DateTime.UtcNow;
            leftInMac = null;
            IntPtr monitor = Win32.MonitorFromWindow(source, Win32.MONITOR_DEFAULTTONEAREST);
            var info = new Win32.MONITORINFO { Size = Marshal.SizeOf(typeof(Win32.MONITORINFO)) };
            Win32.GetMonitorInfo(monitor, ref info);
            area = Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
            Cloak(true);
            Win32.TaskbarButton(source, false);
            // The window's place before Coherence: from the file an earlier start of the app left,
            // where Coherence ran when it ended; else as it is now. From full screen it comes back first.
            if (viewer == null && !ReadState(Vm, out savedRect, out savedZoomed, out savedFull))
            {
                savedFull = VmWindow.IsFullScreen(source);
                if (savedFull && !VmWindow.SetFullScreen(source, false))
                    Log.Warn($"{Vm.Name}: the VM's window stays full screen in Coherence");
                savedZoomed = Win32.IsZoomed(source);
                Win32.GetWindowRect(source, out savedRect);
                WriteState(Vm, savedRect, savedZoomed, savedFull);
            }
            if (Win32.IsIconic(source) || savedZoomed)
                Win32.ShowWindow(source, Win32.SW_RESTORE);
            if (viewer != null)
            {
                // The viewer stays as large as the VM's screen and asks the VM for a display that fills the area.
                Win32.SetWindowPos(source, IntPtr.Zero, area.Left, area.Top, 0, 0, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOSIZE);
                viewer.SetArea(area.Size);
            }
            else
            {
                // macOS takes the size of its window: the screen's, without the taskbar.
                var frame = new Win32.RECT(area.Left, area.Top, area.Right, area.Bottom);
                uint dpi = Win32.GetDpiForWindow(source);
                Win32.AdjustWindowRectExForDpi(ref frame, (int)Win32.GetWindowLongPtr(source, Win32.GWL_STYLE), false,
                    (int)Win32.GetWindowLongPtr(source, Win32.GWL_EXSTYLE), dpi == 0 ? 96 : dpi);
                Win32.SetWindowPos(source, IntPtr.Zero, frame.Left, frame.Top, frame.Width, frame.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            }

            qmp = new QmpClient(Vm.Socket("input"), 5000);
            input = new InputQueue(qmp, this);
            ReloadKeymap();
            menuBar = new MenuBarStrip(this);
            Active = true;
            Session.Coherence = true;
            StartSurfaces();
            nothingSince = DateTime.MaxValue;
            resting = false;
            restTimer.Start();
            Log.Info($"{Vm.Name}: Coherence on{(viewer != null ? ", through this app's viewer of the VM's screen" : "")}");
        }

        public void Leave() => Leave(false);

        /// <summary>Begins anew on the screen as it is now, as what it was: for all of macOS's windows, or for one app's.</summary>
        public void Refit()
        {
            bool only = AppOnly;
            List<string> asked = launched.ToList();
            Leave();
            Enter();
            AppOnly = only;
            foreach (string app in asked)
                launched.Add(app);
        }

        /// <summary>
        /// Shows the VM in its window again. With @resume, as the app ends while the VM runs on, the
        /// mark that the VM is in Coherence stays: the app's next start takes Coherence up again.
        /// </summary>
        void Leave(bool resume)
        {
            if (!Active)
                return;
            // What was on its way between Windows and macOS by drag and drop stops here (DragDrop.cs).
            EndDragDrop();
            Active = false;
            // The next Coherence shows every window again, unless it begins for one app too.
            AppOnly = false;
            launched.Clear();
            restTimer.Stop();
            Rest(false);
            StopSurfaces();
            try
            {
                if (!Session.Ended)
                    Session.Coherence = false;
            }
            catch (Exception e) when (e is IOException || e is VMacException)
            {
            }
            foreach (CoherenceWindow f in forms.Values.ToList())
                f.CloseNow();
            forms.Clear();
            surfaces?.Dispose();
            surfaces = null;
            menuBar?.CloseNow();
            menuBar = null;
            settled.Stop();
            // The next Coherence takes macOS's screen as new.
            screenW = screenH = 1;
            input?.Dispose();
            input = null;
            qmp?.Dispose();
            qmp = null;
            if (viewer != null)
            {
                // The VM runs on with no window, as before.
                viewer.CloseNow();
                viewer = null;
                source = IntPtr.Zero;
            }
            else if (Win32.IsWindow(source))
            {
                Win32.SetWindowPos(source, IntPtr.Zero, savedRect.Left, savedRect.Top, savedRect.Width, savedRect.Height,
                    Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                if (savedZoomed)
                    Win32.ShowWindow(source, 3); // SW_MAXIMIZE
                if (savedFull)
                    VmWindow.SetFullScreen(source, true);
                Win32.TaskbarButton(source, true);
                Cloak(false);
                Win32.SetForegroundWindow(source);
            }
            if (!resume)
                ClearState(Vm);
            Log.Info(resume ? $"{Vm.Name}: Coherence off until the app starts again" : $"{Vm.Name}: Coherence off");
        }

        /// <summary>Takes the VM's keymap and a person's own rules anew: as Coherence begins, and as the settings change.</summary>
        public void ReloadKeymap()
        {
            if (input == null)
                return;
            try
            {
                input.SetKeymap(Keymap.Rules(Vm.Settings.Keymap));
            }
            catch (VMacException e)
            {
                // A rule of the person's own that can't be read: vMac-M's rules alone, and why.
                Log.Warn($"{Vm.Name}: the keymap: {e.Message}");
                input.SetKeymap(string.Equals(Vm.Settings.Keymap, Keymap.Windows, StringComparison.OrdinalIgnoreCase) ? Keymap.BuiltIn() : new List<KeyRule>());
            }
        }

        static string StateFile(Vm vm) => Path.Combine(vm.Dir, "coherence.json");

        static void WriteState(Vm vm, Win32.RECT r, bool zoomed, bool fullScreen) => Json.Save(StateFile(vm), new Dictionary<string, object>
        {
            ["left"] = r.Left, ["top"] = r.Top, ["right"] = r.Right, ["bottom"] = r.Bottom, ["zoomed"] = zoomed, ["fullScreen"] = fullScreen,
        });

        static bool ReadState(Vm vm, out Win32.RECT r, out bool zoomed, out bool fullScreen)
        {
            r = default;
            zoomed = false;
            fullScreen = false;
            try
            {
                if (!File.Exists(StateFile(vm)))
                    return false;
                var d = Json.Parse(File.ReadAllText(StateFile(vm)));
                r = new Win32.RECT((int)d.Long("left"), (int)d.Long("top"), (int)d.Long("right"), (int)d.Long("bottom"));
                zoomed = d.Bool("zoomed");
                fullScreen = d.Bool("fullScreen");
                return r.Width > 0 && r.Height > 0;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                return false;
            }
        }

        static void ClearState(Vm vm)
        {
            try
            {
                if (File.Exists(StateFile(vm)))
                    File.Delete(StateFile(vm));
            }
            catch (IOException)
            {
            }
        }

        /// <summary>Whether Coherence ran for the VM as the app ended last: the app then takes it up again.</summary>
        public static bool WasOn(Vm vm) => File.Exists(StateFile(vm));

        /// <summary>
        /// The VM's window as it was before Coherence, where an app that ended left it hidden:
        /// shown, at its place and on the taskbar again.
        /// </summary>
        public static void Restore(Vm vm)
        {
            if (!ReadState(vm, out var r, out bool zoomed, out bool fullScreen))
            {
                // A VM that started with its window off the screen, for one app, and never came to Coherence: the window shows as it is.
                if (vm.Pid is int running)
                {
                    foreach (IntPtr w in Win32.WindowsOf(running))
                    {
                        Win32.SendMessageTimeout(w, CloakMessage, IntPtr.Zero, IntPtr.Zero, 0x0002, 2000, out _);
                        Win32.TaskbarButton(w, true);
                    }
                }
                return;
            }
            int? pid = vm.Pid;
            if (pid != null)
            {
                var windows = Win32.WindowsOf(pid.Value);
                IntPtr h = windows.FirstOrDefault(w => IsFirstDisplay(Win32.TitleOf(w), vm.DisplayName));
                if (h == IntPtr.Zero)
                    h = windows.FirstOrDefault(w => !Win32.TitleOf(w).Contains("(port "));
                if (h != IntPtr.Zero)
                {
                    Win32.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                    if (zoomed)
                        Win32.ShowWindow(h, 3);
                    if (fullScreen)
                        VmWindow.SetFullScreen(h, true);
                    Win32.TaskbarButton(h, true);
                    Win32.SendMessageTimeout(h, CloakMessage, IntPtr.Zero, IntPtr.Zero, 0x0002, 2000, out _);
                }
            }
            ClearState(vm);
        }

        /// <summary>
        /// While none of macOS's windows shows on the desktop, and not its menu bar, nobody looks at the VM's screen. After ten
        /// seconds of that the VM's window is told (the "vMac-M.Window" message, 2), and its display rests at a refresh a second
        /// until a window shows again (3): macOS draws next to nothing meanwhile, and builds have the processors.
        /// </summary>
        /// <summary>
        /// For one app: once no app's window has shown for some seconds, nothing of the VM shows any
        /// more (AppHost.DropBack). macOS tells of its windows as they change, and says nothing while
        /// none is there, so the timer looks too. An app that opened no window at all gets a minute
        /// and a half for its start.
        /// </summary>
        void CheckAppOnly()
        {
            if (!AppOnly || !Active || emptySince == DateTime.MaxValue)
                return;
            // A VM with a window of its own stays as it is, with nothing on the desktop: what other apps had open
            // stays in macOS until the VM is shown in its window, or in Coherence as a whole.
            if (!ThroughViewer)
                return;
            if ((DateTime.UtcNow - emptySince).TotalSeconds >= (hadWindow ? 4 : 90) && (DateTime.UtcNow - entered).TotalSeconds >= 20)
            {
                AppOnly = false;
                host.Post(() => host.DropBack(this));
            }
        }

        void CheckRest()
        {
            if (!Active)
                return;
            bool looked = forms.Count > 0 || (menuBar != null && menuBar.Visible);
            if (looked)
            {
                nothingSince = DateTime.MaxValue;
                Rest(false);
            }
            else if (nothingSince == DateTime.MaxValue)
                nothingSince = DateTime.UtcNow;
            else if ((DateTime.UtcNow - nothingSince).TotalSeconds >= 10)
                Rest(true);
        }

        void Rest(bool on)
        {
            if (resting == on)
                return;
            resting = on;
            if (viewer != null)
                viewer.Paused = on;
            else if (Win32.IsWindow(source))
                Win32.SendMessageTimeout(source, CloakMessage, (IntPtr)(on ? 2 : 3), IntPtr.Zero, 0x0002, 2000, out _);
            Log.Info($"{Vm.Name}: {(on ? "nothing of it shows: its display rests" : "its display runs at its rate again")}");
        }

        void Cloak(bool on)
        {
            // QEMU answers within moments; a VM that hangs must not hang the app.
            Win32.SendMessageTimeout(source, CloakMessage, (IntPtr)(on ? 1 : 0), IntPtr.Zero, 0x0002, 2000, out _);
        }

        public void Dispose() => Dispose(false);

        /// <summary>Ends Coherence: for good, as the VM stops; with @resume as the app ends, until it starts again.</summary>
        public void Dispose(bool resume)
        {
            Leave(resume);
            settled.Dispose();
            restTimer.Dispose();
            followTimer.Dispose();
            foreach (Icon i in icons.Values)
                i.Dispose();
            icons.Clear();
            if (cursor != IntPtr.Zero)
                Win32.DestroyCursor(cursor);
            cursor = IntPtr.Zero;
        }

        // --------------------------------------------------------- macOS's windows

        /// <summary>An app was asked for by its bundle ID or name (vmacmctl launch-app, a Start menu shortcut): its windows show.</summary>
        public void NoteLaunch(string app)
        {
            if (!string.IsNullOrWhiteSpace(app))
                launched.Add(app.Trim());
        }

        bool WasLaunched(MacWindow w) => launched.Contains(w.Bundle ?? "") || launched.Contains(w.App ?? "");

        /// <summary>The agent's list of windows, front to back: on the app's thread.</summary>
        public void OnWindows(Dictionary<string, object> json)
        {
            if (!Active || !Win32.IsWindow(source))
                return;
            var screen = json.Obj("screen");
            if (screen != null && screen.Num("w") > 0 && screen.Num("h") > 0)
            {
                if (screenW != screen.Num("w") || screenH != screen.Num("h"))
                {
                    // macOS draws its pointer into its picture once its screen changed size, and
                    // until the pointer moves: a second pointer that stands in a window while
                    // Windows' pointer is elsewhere. A step of the pointer takes it out, now and
                    // again once macOS has settled in its new size.
                    input?.Nudge();
                    settled.Stop();
                    settled.Start();
                }
                screenW = screen.Num("w");
                screenH = screen.Num("h");
                macPixels = screen.Num("pw") > 0 ? screen.Num("pw") / screenW : 1;
            }
            Win32.GetClientRect(source, out var client);
            clientW = Math.Max(1, client.Width);
            clientH = Math.Max(1, client.Height);
            // macOS's screen fills the area, its sides kept.
            scale = Math.Min(area.Width / screenW, area.Height / screenH);
            originX = area.Left + (area.Width - screenW * scale) / 2;
            originY = area.Top + (area.Height - screenH * scale) / 2;

            var list = (json.List("windows") ?? new List<object>()).OfType<Dictionary<string, object>>().Select(MacWindow.From).ToList();
            FrontPid = (int)json.Long("front");
            var bars = list.Where(w => (w.Layer == 24 || w.Layer == 25) && w.Y < 1 && w.H < 60).Select(w => w.H).ToList();
            menuBarHeight = bars.DefaultIfEmpty(24).Max();
            // Over a window in full screen macOS shows no menu bar, and there is no window of it then.
            menuBarCovers = bars.DefaultIfEmpty(0).Max();

            var shown = new List<MacWindow>();
            // What of macOS covers what, whether Windows shows it or not.
            stack = new List<MacWindow>();
            foreach (MacWindow w in list)
            {
                if (w.Alpha <= 0.01 || w.W < 3 || w.H < 3)
                    continue;
                if (w.DrawnPart() is MacWindow part)
                    stack.Add(part);
                if (w.Bundle == "com.apple.dock" || w.App == "Dock" || w.App == "Window Server")
                    continue;
                // Below the windows lies macOS's desktop: its widgets, which Notification Center draws
                // at the desktop's levels, and what else belongs to it stay in macOS.
                if (w.Layer < 0)
                    continue;
                // A window above the apps' that spans the screen (Notification Center's, which holds
                // its banners, and other sheets over the whole screen) is clear but for what it
                // holds, and shows macOS's desktop through it on Windows: it stays in macOS too.
                if (w.Layer > 0 && w.W * w.H >= 0.9 * screenW * screenH)
                    continue;
                if (w.Y + w.H <= menuBarHeight + 1 && w.Layer >= 20)
                    continue; // the menu bar and its items: the strip shows them
                // The picture of a drag: a clear window as large as the screen, or as the window the drag began in,
                // at macOS's level for drags (500). macOS's windows show the picture as it passes over them. As a
                // window of Windows it would cover Windows' windows with macOS's screen, and lie under
                // the pointer where the drag leaves for Windows (DragDrop.cs).
                if (w.Layer == 500)
                    continue;
                if (w.X >= screenW || w.Y >= screenH || w.X + w.W <= 0 || w.Y + w.H <= 0)
                    continue;
                shown.Add(w);
                stack.Add(w);
            }
            dragging = list.Any(w => w.Layer == 500 && w.Alpha > 0.01);
            if (AppOnly)
            {
                // The app that was asked for shows alone: what other apps had open before stays in macOS.
                if (leftInMac == null)
                    leftInMac = new HashSet<long>(shown.Where(w => w.Layer == 0 && !WasLaunched(w)).Select(w => w.Id));
                else
                    leftInMac.IntersectWith(list.Select(w => w.Id));
                shown.RemoveAll(w => leftInMac.Contains(w.Id) && !WasLaunched(w));
            }
            else
                leftInMac = null;
            MacWindow front = shown.FirstOrDefault(w => w.Layer == 0 && !w.IsSystemUi && w.Pid == FrontPid) ??
                              shown.FirstOrDefault(w => w.Layer == 0 && !w.IsSystemUi);
            long previousFront = FrontWindow;
            FrontWindow = front?.Id ?? 0;
            // The app in front by macOS's word, with the bundle ID of one of its windows.
            FrontBundle = list.FirstOrDefault(w => w.Pid == FrontPid && !string.IsNullOrEmpty(w.Bundle))?.Bundle ?? front?.Bundle ?? "";
            input?.FrontChanged(FrontWindow);

            // For one app: once its windows, and every other app's, are closed, the VM shows nothing any more.
            bool apps = shown.Any(w => w.Layer == 0 && !w.IsSystemUi);
            if (apps)
            {
                hadWindow = true;
                emptySince = DateTime.MaxValue;
            }
            else if (emptySince == DateTime.MaxValue)
                emptySince = DateTime.UtcNow;
            CheckAppOnly();
            // A window to show: the display runs at its rate again before the window draws.
            if (shown.Count > 0)
            {
                nothingSince = DateTime.MaxValue;
                Rest(false);
            }
            var keep = new HashSet<long>(shown.Select(w => w.Id));
            foreach (var gone in forms.Where(kv => !keep.Contains(kv.Key)).ToList())
            {
                gone.Value.CloseNow();
                forms.Remove(gone.Key);
            }
            bool ours = OwnsForeground();
            // back to front, so that each topmost window goes above the one before
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                MacWindow w = shown[i];
                if (!forms.TryGetValue(w.Id, out CoherenceWindow f))
                {
                    f = new CoherenceWindow(this, w);
                    forms[w.Id] = f;
                    f.Place(w);
                    if (!TakesPictures || !f.ShowWithPicture(surfaces))
                        f.ShowFirst(ours && w.Layer == 0 && w.Id == FrontWindow);
                }
                else
                    f.Place(w);
                if (!iconAsked.Contains(w.Pid))
                {
                    iconAsked.Add(w.Pid);
                    Session.Send(AgentMessage.IconRequest, new Dictionary<string, object> { ["pid"] = w.Pid });
                }
                else if (icons.TryGetValue(w.Pid, out Icon icon))
                    f.SetIcon(icon, iconFiles.TryGetValue(w.Pid, out string file) ? file : null);
            }
            UpdateSurfaces();
            // macOS brought another window to the front: Windows does too, while vMac-M's are in front.
            bool asked = DateTime.UtcNow < bringUpUntil;
            if ((ours || asked) && FrontWindow != 0 && FrontWindow != previousFront && forms.TryGetValue(FrontWindow, out CoherenceWindow top) && !top.ContainsFocus)
                top.BringForward();
            UpdateMenuBar();
        }

        /// <summary>The frames of macOS's windows that moved since the last list, as the agent sends them while a person drags one.</summary>
        public void OnMoved(Dictionary<string, object> json)
        {
            if (!Active || !Win32.IsWindow(source))
                return;
            foreach (var moved in (json.List("windows") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                long id = moved.Long("id");
                MacWindow w = forms.TryGetValue(id, out CoherenceWindow f) ? f.Mac : stack.FirstOrDefault(s => s.Id == id && !s.IsPart);
                if (w == null || moved.Num("w") <= 0 || moved.Num("h") <= 0)
                    continue;
                w.MovedTo(moved);
                f?.Place(w);
            }
            UpdateFollows();
        }

        // Until when the window macOS brings to the front comes to the front in Windows too, whatever Windows has in front.
        DateTime bringUpUntil;

        /// <summary>
        /// Brings the window macOS has in front to the front in Windows, and the one it brings in
        /// front within the next seconds: a notification's click opens its app in macOS, whose
        /// window may come a moment later.
        /// </summary>
        public void BringFrontUp()
        {
            bringUpUntil = DateTime.UtcNow.AddSeconds(4);
            if (FrontWindow != 0 && forms.TryGetValue(FrontWindow, out CoherenceWindow top))
                top.BringForward();
        }

        public bool OwnsForeground()
        {
            IntPtr fg = Win32.GetForegroundWindow();
            return forms.Values.Any(f => f.IsHandleCreated && f.Handle == fg) || (menuBar != null && menuBar.IsHandleCreated && menuBar.Handle == fg);
        }

        public bool Owns(IntPtr hwnd) =>
            forms.Values.Any(f => f.IsHandleCreated && f.Handle == hwnd) || (menuBar != null && menuBar.IsHandleCreated && menuBar.Handle == hwnd);

        /// <summary>
        /// macOS's menu bar at the top of the screen: while a macOS window is in front, or all the time
        /// where the settings say so. All the time, Windows keeps its own windows below it, and it hides
        /// while a program of Windows fills the screen.
        /// </summary>
        public void UpdateMenuBar()
        {
            if (menuBar == null)
                return;
            bool always = host.Settings.CoherenceMenuBarAlways;
            bool show = always ? !menuBar.FullScreenApp : host.Settings.CoherenceMenuBar && OwnsForeground();
            menuBar.SetDocked(always);
            if (show)
            {
                menuBar.Place();
                if (!menuBar.Visible)
                    menuBar.ShowStrip();
            }
            else if (menuBar.Visible)
                menuBar.Hide();
            UpdateFollows();
        }

        public void OnIcon(Dictionary<string, object> json, byte[] png)
        {
            int pid = (int)json.Long("pid");
            if (png == null || png.Length == 0)
                return;
            try
            {
                string bundle = json.Str("bundle");
                string dir = Path.Combine(Paths.Cache, "icons", Vm.Name);
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, (string.IsNullOrEmpty(bundle) ? "pid-" + pid : bundle) + ".ico");
                using (var ms = new MemoryStream(png))
                using (var image = Image.FromStream(ms))
                    Icons.WriteIco(image, file);
                var icon = new Icon(file);
                if (icons.TryGetValue(pid, out Icon old))
                    old.Dispose();
                icons[pid] = icon;
                iconFiles[pid] = file;
                foreach (CoherenceWindow f in forms.Values.Where(f => f.Mac.Pid == pid))
                    f.SetIcon(icon, file);
            }
            catch (Exception e) when (e is ArgumentException || e is IOException || e is ExternalException)
            {
                Log.Warn($"{Vm.Name}: the icon of process {pid}: {e.Message}");
            }
        }

        /// <summary>macOS's pointer, as Windows shows it over its windows.</summary>
        public void OnCursor(Dictionary<string, object> json, byte[] png)
        {
            if (png == null || png.Length == 0)
                return;
            try
            {
                using (var ms = new MemoryStream(png))
                using (var image = Image.FromStream(ms))
                {
                    double w = Math.Max(1, json.Num("w", image.Width)), h = Math.Max(1, json.Num("h", image.Height));
                    int pw = Math.Max(1, (int)Math.Round(w * scale)), ph = Math.Max(1, (int)Math.Round(h * scale));
                    using (var bmp = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.Clear(Color.Transparent);
                            g.DrawImage(image, 0, 0, pw, ph);
                        }
                        IntPtr hicon = bmp.GetHicon();
                        try
                        {
                            var info = new Win32.ICONINFO();
                            if (!GetIconInfo(hicon, out info))
                                return;
                            info.IsIcon = false;
                            info.HotspotX = Math.Min(pw - 1, (int)Math.Round(json.Num("hotX") * scale));
                            info.HotspotY = Math.Min(ph - 1, (int)Math.Round(json.Num("hotY") * scale));
                            IntPtr made = Win32.CreateIconIndirect(ref info);
                            Win32.DeleteObject(info.Mask);
                            Win32.DeleteObject(info.Color);
                            if (made == IntPtr.Zero)
                                return;
                            IntPtr old = cursor;
                            cursor = made;
                            if (old != IntPtr.Zero)
                                Win32.DestroyCursor(old);
                            if (OwnsUnderPointer())
                                Win32.SetCursor(cursor);
                        }
                        finally
                        {
                            Win32.DestroyIcon(hicon);
                        }
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException || e is ExternalException)
            {
                Log.Warn($"{Vm.Name}: the pointer's picture: {e.Message}");
            }
        }

        [DllImport("user32.dll")]
        static extern bool GetIconInfo(IntPtr icon, out Win32.ICONINFO info);

        bool OwnsUnderPointer()
        {
            Win32.GetCursorPos(out var p);
            return forms.Values.Any(f => f.Visible && f.Bounds.Contains(p.X, p.Y));
        }

        // ---------------------------------------------- windows with pictures of their own

        /// <summary>The VM's surfaces for single windows; null where its driver has none, or the VM's setting says no.</summary>
        WindowSurfaces surfaces;
        /// <summary>macOS's side takes pictures of single windows: it can, and the person allowed it there.</summary>
        bool pictures;
        /// <summary>The windows the agent was last told of, each with its surface's name; null: it has to be told anew.</summary>
        string picturesOf;
        /// <summary>Windows macOS gives no picture of: they stay parts of the VM's picture.</summary>
        readonly HashSet<long> pictureless = new HashSet<long>();
        /// <summary>When to ask for the surfaces anew that the VM's window did not answer for in time; and whether it answered nothing at all yet.</summary>
        DateTime openAgain = DateTime.MaxValue;
        bool startAgain;
        /// <summary>The windows of the agent's last list, front to back, and what the Dock and Notification Center draw among them: what covers what in macOS.</summary>
        List<MacWindow> stack = new List<MacWindow>();
        /// <summary>Something is dragged in macOS: its picture passes over its windows.</summary>
        bool dragging;
        /// <summary>Looks ten times a second which windows lie open, and which wait for their first picture.</summary>
        readonly System.Windows.Forms.Timer followTimer = new System.Windows.Forms.Timer { Interval = 100 };
        /// <summary>The VM's hidden window draws macOS's whole screen; and since when nothing has shown a part of it.</summary>
        bool wholeDrawn = true;
        DateTime wholeUnused = DateTime.MaxValue;

        /// <summary>Whether windows show pictures of their own now: there are surfaces for them, and macOS's side takes such pictures.</summary>
        bool TakesPictures => surfaces != null && pictures;

        void StartSurfaces()
        {
            pictures = false;
            picturesOf = null;
            pictureless.Clear();
            // The VM's window draws it all as Coherence begins, and as a new program asks for its surfaces.
            wholeDrawn = true;
            wholeUnused = DateTime.MaxValue;
            // A VM with no window of its own shows through this app's viewer, which has the whole picture alone.
            bool busy = false;
            if (surfaces == null && viewer == null && Vm.Settings.WindowSurfaces)
                surfaces = WindowSurfaces.Of(source, out busy);
            startAgain = busy;
            if (surfaces != null)
                SendPictures();
        }

        /// <summary>Every window shows its part of the VM's picture again, and macOS's side takes no more pictures.</summary>
        void StopSurfaces()
        {
            CloseSurfaces();
            if (surfaces != null && !Session.Ended)
                Session.Send(AgentMessage.WindowPictures, new Dictionary<string, object> { ["on"] = false, ["windows"] = new object[0] });
            pictures = false;
            picturesOf = null;
        }

        void CloseSurfaces()
        {
            followTimer.Stop();
            NeedWhole();
            foreach (CoherenceWindow f in forms.Values.ToList())
                f.CloseSurface();
            menuBar?.CloseSurface();
        }

        /// <summary>A part of macOS's whole screen shows here from now on: the VM's hidden window draws it again.</summary>
        public void NeedWhole()
        {
            wholeUnused = DateTime.MaxValue;
            if (wholeDrawn || surfaces == null)
                return;
            wholeDrawn = true;
            surfaces.See(true);
        }

        /// <summary>
        /// Has each window that lies open in macOS drawn from the picture of macOS's whole screen, and each other one
        /// from its own pictures, which macOS's side takes of those alone (OpenWindows.cs says why). Where nothing
        /// shows a part of that whole picture itself, the VM's hidden window stops drawing it.
        /// </summary>
        public void UpdateFollows()
        {
            if (!Active || !TakesPictures)
                return;
            DateTime now = DateTime.UtcNow;
            var screen = new PixelEdges(0, menuBarCovers, screenW, screenH);
            var order = stack.Select(w => new StackedWindow
            {
                Id = w.Id, Frame = new PixelEdges(w.WholeX, w.WholeY, w.WholeX + w.WholeW, w.WholeY + w.WholeH), Shadowed = !w.HoldsShadow && !w.IsPart,
                Overlay = w.Layer != 0 && !w.IsPart, Parent = w.Parent,
            }).ToList();
            var holes = new List<PixelEdges>();
            bool changed = false, whole = false;
            foreach (CoherenceWindow f in forms.Values.ToList())
            {
                int at = order.FindIndex(w => w.Id == f.Mac.Id);
                bool open = at >= 0 && OpenWindows.LiesOpen(order, at, screen, holes);
                if (dragging)
                    holes.Clear();
                changed |= f.UpdateFollow(now, f.Mac.Id == FrontWindow, open, holes, dragging);
                if (f.LacksScreen)
                {
                    // macOS's screen comes to the driver in no picture of its own, as macOS started without Reims' display.
                    pictureless.Add(f.Mac.Id);
                    f.CloseSurface();
                    changed = true;
                }
                f.CheckFirst(now);
                whole |= f.ShowsWhole;
            }
            if (changed)
                SendPictures();
            if (menuBar != null && menuBar.Visible)
                whole |= !menuBar.ShowSurface(surfaces);
            if (whole)
                NeedWhole();
            else if (wholeDrawn)
            {
                // Not for the moments between two windows: a picture not drawn meanwhile is an old one.
                if (wholeUnused == DateTime.MaxValue)
                    wholeUnused = now;
                else if (now - wholeUnused > TimeSpan.FromSeconds(1))
                {
                    wholeDrawn = false;
                    surfaces.See(false);
                }
            }
        }

        /// <summary>Takes up the VM's setting anew, as it changed while the VM is in Coherence.</summary>
        public void ReloadSurfaces()
        {
            if (!Active || Vm.Settings.WindowSurfaces == (surfaces != null))
                return;
            if (surfaces == null)
            {
                StartSurfaces();
                return;
            }
            StopSurfaces();
            surfaces.Dispose();
            surfaces = null;
        }

        /// <summary>The agent started anew in macOS: what it was told before is void.</summary>
        public void OnAgent()
        {
            if (!Active || surfaces == null)
                return;
            CloseSurfaces();
            StartSurfaces();
        }

        /// <summary>macOS's side tells whether it takes pictures of windows, and which windows it got none of.</summary>
        public void OnWindowPictures(Dictionary<string, object> json)
        {
            if (!Active || surfaces == null)
                return;
            bool now = json.Bool("able") && json.Bool("allowed");
            if (now != pictures)
            {
                pictures = now;
                Log.Info($"{Vm.Name}: {(now ? "macOS's windows have pictures of their own" : !json.Bool("able") ? "macOS's side takes no pictures of single windows" : "macOS does not let vMac-M Windows record the screen: its windows are cut out of the VM's picture")}");
                if (now)
                    followTimer.Start();
                else
                    CloseSurfaces();
            }
            if (json.Bool("able") && !json.Bool("allowed"))
                host.TellPictures(Vm);
            foreach (CoherenceWindow f in Named(json, "failed"))
            {
                pictureless.Add(f.Mac.Id);
                f.CloseSurface();
            }
            foreach (CoherenceWindow f in Named(json, "solid"))
                f.Solid = true;
            foreach (CoherenceWindow f in Named(json, "clear"))
                f.Solid = false;
            UpdateSurfaces();
        }

        /// <summary>The windows whose surfaces' names the agent lists under @what.</summary>
        List<CoherenceWindow> Named(Dictionary<string, object> json, string what)
        {
            var names = new HashSet<string>((json.List(what) ?? new List<object>()).OfType<string>());
            return names.Count == 0 ? new List<CoherenceWindow>()
                : forms.Values.Where(f => f.SurfaceName != 0 && names.Contains(SurfaceText(f.SurfaceName))).ToList();
        }

        /// <summary>A surface's name as the agent's messages carry it: a number of 64 bits, which JSON's numbers can't hold.</summary>
        static string SurfaceText(ulong name) => name.ToString("x16", CultureInfo.InvariantCulture);

        /// <summary>Gives each window that shows a surface of its own, and tells macOS's side which windows have one.</summary>
        void UpdateSurfaces()
        {
            openAgain = DateTime.MaxValue;
            if (surfaces == null || !pictures)
                return;
            pictureless.IntersectWith(forms.Keys);
            foreach (CoherenceWindow f in forms.Values.Where(f => !pictureless.Contains(f.Mac.Id)))
            {
                if (f.OpenSurface(surfaces))
                    continue;
                if (!surfaces.Answered)
                {
                    // The VM's window is busy: again in a moment.
                    openAgain = DateTime.UtcNow.AddSeconds(1);
                    break;
                }
                pictureless.Add(f.Mac.Id);
            }
            SendPictures();
            UpdateFollows();
        }

        void SendPictures()
        {
            // One that rests is drawn without macOS's side, or not at all: no pictures are taken of it meanwhile.
            var list = forms.Values.Where(f => f.SurfaceName != 0).OrderBy(f => f.Mac.Id).Select(f => new Dictionary<string, object>
            {
                ["id"] = f.Mac.Id, ["surface"] = SurfaceText(f.SurfaceName), ["rests"] = f.PicturesRest,
            }).ToArray();
            string now = string.Join(",", list.Select(w => w["id"] + ":" + w["surface"] + ":" + w["rests"]));
            if (now == picturesOf)
                return;
            picturesOf = now;
            Session.Send(AgentMessage.WindowPictures, new Dictionary<string, object> { ["on"] = true, ["windows"] = list });
        }

        // ------------------------------------------------------------- mapping

        public Rectangle ToScreen(double x, double y, double w, double h)
        {
            int left = (int)Math.Round(originX + x * scale), top = (int)Math.Round(originY + y * scale);
            int right = (int)Math.Round(originX + (x + w) * scale), bottom = (int)Math.Round(originY + (y + h) * scale);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        public Win32.RECT ToSource(double x, double y, double w, double h) => new Win32.RECT(
            (int)Math.Round(x * clientW / screenW), (int)Math.Round(y * clientH / screenH),
            (int)Math.Round((x + w) * clientW / screenW), (int)Math.Round((y + h) * clientH / screenH));

        public double MenuBarHeight => menuBarHeight;
        public double ScreenWidth => screenW;
        /// <summary>Where macOS's screen starts on Windows', and the pixels macOS has for one of its points.</summary>
        public double OriginX => originX;
        public double OriginY => originY;
        public double MacPixels => macPixels;
        /// <summary>Pixels of Windows' screen for a point of macOS's.</summary>
        public double Scale => scale;
        public IntPtr Source => source;
        /// <summary>Whether the VM has no window of its own, and this app shows its screen.</summary>
        public bool ThroughViewer => viewer != null;

        /// <summary>A point on Windows' screen as the guest's absolute pointer takes it, 0 to 32767 on each axis.</summary>
        public (int x, int y) ToPointer(int screenX, int screenY)
        {
            double mx = (screenX - originX) / scale, my = (screenY - originY) / scale;
            int ax = (int)Math.Round(Math.Max(0, Math.Min(screenW, mx)) * 32767 / screenW);
            int ay = (int)Math.Round(Math.Max(0, Math.Min(screenH, my)) * 32767 / screenH);
            return (Math.Min(32767, ax), Math.Min(32767, ay));
        }

        public InputQueue Input => input;

        // ---------------------------------------------------------- the user acts

        /// <summary>A macOS window became Windows' active window: macOS raises it too.</summary>
        public void Activated(CoherenceWindow f)
        {
            if (f.Mac.Layer == 0 && f.Mac.Id != FrontWindow)
                Session.Send(AgentMessage.Activate, new Dictionary<string, object> { ["pid"] = f.Mac.Pid, ["id"] = f.Mac.Id });
            UpdateMenuBar();
        }

        public void Deactivated()
        {
            input?.ReleaseAll();
            host.Ui.BeginInvoke((Action)UpdateMenuBar);
        }

        public void CloseWindow(CoherenceWindow f) =>
            Session.Send(AgentMessage.Close, new Dictionary<string, object> { ["pid"] = f.Mac.Pid, ["id"] = f.Mac.Id });

        /// <summary>
        /// Windows moved or sized a macOS window itself (Snap, Win+arrow keys, the keyboard's Move): macOS
        /// gives its window that place too, through Accessibility. Its own moves come back as it reports them.
        /// </summary>
        public void MoveWindow(CoherenceWindow f, Rectangle screen)
        {
            double x = (screen.Left - originX) / scale, y = (screen.Top - originY) / scale;
            double w = screen.Width / scale, h = screen.Height / scale;
            if (Math.Abs(x - f.Mac.X) < 1 && Math.Abs(y - f.Mac.Y) < 1 && Math.Abs(w - f.Mac.W) < 1 && Math.Abs(h - f.Mac.H) < 1)
                return;
            Session.Send(AgentMessage.Frame, new Dictionary<string, object>
            {
                ["pid"] = f.Mac.Pid, ["id"] = f.Mac.Id,
                ["x"] = Math.Round(x), ["y"] = Math.Round(y), ["w"] = Math.Round(w), ["h"] = Math.Round(h),
            });
        }

        public void QuitApp(int pid) => Session.Send(AgentMessage.QuitApp, new Dictionary<string, object> { ["pid"] = pid });

        public string AppId(MacWindow w) =>
            "vMac-M." + Safe(Vm.Name) + "." + Safe(string.IsNullOrEmpty(w.Bundle) ? w.App : w.Bundle);

        static string Safe(string s)
        {
            var chars = (s ?? "").Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '-').ToArray();
            string r = new string(chars);
            return r.Length > 50 ? r.Substring(0, 50) : r;
        }

        public string RelaunchCommand(MacWindow w) => string.IsNullOrEmpty(w.Bundle) ? null :
            "\"" + AppLink.AppExe + "\" launch " + Vm.Name + " " + w.Bundle;
    }

    /// <summary>
    /// A macOS window on the Windows desktop: a live picture of it, which passes on the mouse. The
    /// picture is macOS's own of the window, from a surface (Composition.cs), where macOS's side sends
    /// one; until the first came, and wherever there is none, it is the part of the VM's picture where
    /// the window is.
    /// </summary>
    sealed class CoherenceWindow : Form
    {
        readonly CoherenceController owner;
        public MacWindow Mac { get; private set; }
        // The live picture: thumbnails of the VM's window, one for each band of the window's shape,
        // with the part of the window and of the VM's window each shows now.
        readonly List<IntPtr> thumbnails = new List<IntPtr>();
        readonly List<Win32.RECT> shownTo = new List<Win32.RECT>(), shownFrom = new List<Win32.RECT>();
        bool closingNow;
        // Set while Place() moves it: what Windows moves otherwise goes to macOS, a moment after the last move.
        bool placing;
        readonly System.Windows.Forms.Timer moved = new System.Windows.Forms.Timer { Interval = 150 };
        // Above the apps' windows in macOS (menus, alerts): above Windows' windows too.
        readonly bool overlay;
        // No app's window: an overlay, or a piece of macOS itself. No taskbar button, no focus of its own.
        readonly bool bare;
        string appIdSet;
        // The window's shape as last set: its size, its corners' radii in pixels (none: a rectangle),
        // and the bands these make.
        Size shapedSize;
        double[] shapedRadii;
        List<Win32.RECT> bands;
        // The window's own picture, and whether the window shows it: then it has no thumbnails.
        SurfacePicture own;
        bool ownShown;
        // Until when a new window waits for that picture before it shows at all.
        DateTime firstUntil = DateTime.MaxValue;
        bool waits;
        // Whether the driver draws the window from macOS's whole screen: the rule, what the driver was told last, and when to
        // ask it again where it did not; and whether the mouse holds the window's title bar or an edge.
        readonly FollowRule rule;
        bool follows, held;
        string followsAt;
        DateTime askAgain;
        int refusals;

        public CoherenceWindow(CoherenceController owner, MacWindow mac)
        {
            this.owner = owner;
            Mac = mac;
            overlay = mac.Layer != 0;
            bare = overlay || mac.IsSystemUi;
            rule = new FollowRule(overlay);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = !bare;
            AutoScaleMode = AutoScaleMode.None;
            Text = TitleFor(mac);
            Icon = AppHost.AppIcon;
            AllowDrop = true;
            moved.Tick += (s, e) =>
            {
                moved.Stop();
                if (!IsDisposed && WindowState == FormWindowState.Normal && Visible)
                    owner.MoveWindow(this, Bounds);
            };
        }

        static string TitleFor(MacWindow m) =>
            string.IsNullOrEmpty(m.Title) || m.Title == m.App ? m.App : m.Title + " - " + m.App;

        // Drag and drop (DragDrop.cs): what Windows drags over the window is dropped in macOS at the
        // pointer; a drag of macOS's own that comes back from Windows goes on in macOS.
        protected override void OnDragEnter(DragEventArgs e) => OnDragOver(e);

        protected override void OnDragOver(DragEventArgs e)
        {
            var at = new Point(e.X, e.Y);
            if (owner.DragCameBack(e.Data, at))
            {
                e.Effect = DragDropEffects.Copy;
            }
            else if (owner.Takes(e.Data))
            {
                owner.Hover(at);
                e.Effect = DragDropEffects.Copy;
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        }

        protected override void OnDragLeave(EventArgs e) => owner.DragLeftAgain();

        protected override void OnDragDrop(DragEventArgs e)
        {
            var at = new Point(e.X, e.Y);
            if (e.Data.GetDataPresent(CoherenceController.OwnDrag))
                owner.DropCameBack(at);
            else if (owner.Takes(e.Data))
                owner.DropFromWindows(e.Data, at, this);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style = unchecked((int)0x80000000) | 0x00080000; // WS_POPUP | WS_SYSMENU: the taskbar's menu has Close
                // WS_EX_NOREDIRECTIONBITMAP: the window draws nothing itself. All of it is the live
                // picture, and where the picture leaves a round corner free, what lies behind shows.
                cp.ExStyle |= 0x00200000;
                if (bare)
                    cp.ExStyle |= 0x80 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                else
                    cp.ExStyle |= 0x40000; // WS_EX_APPWINDOW
                // Above Windows' windows by its style, not by the form's TopMost: a form with TopMost takes the
                // keyboard as it shows. A menu, or the picture of a drag, that did so took the foreground from
                // the window under the pointer, and with it the mouse button macOS held: the drag ended there.
                if (overlay)
                    cp.ExStyle |= 0x8; // WS_EX_TOPMOST
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            bands = null;
            RoundCorners(true);
            UpdatePicture();
        }

        /// <summary>
        /// Windows rounds the window a little and gives it its shadow: DWMWCP_ROUNDSMALL for menus,
        /// DWMWCP_ROUND for windows. macOS's own corners are rounder, and cut within these. A picture of
        /// macOS's has its corners and its shadow: Windows adds none (DWMWCP_DONOTROUND).
        /// </summary>
        void RoundCorners(bool windows)
        {
            int round = !windows ? 1 : bare ? 3 : 2;
            Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        }

        // --------------------------------------------------------- its own picture

        /// <summary>The name of the window's surface, which macOS's side presents its pictures under; 0 where it has none.</summary>
        public ulong SurfaceName => own?.Name ?? 0;

        /// <summary>Gives the window a surface for a picture of its own, which shows as its first picture came. False where there is none to have.</summary>
        public bool OpenSurface(WindowSurfaces surfaces)
        {
            if (own != null)
                return true;
            if (!IsHandleCreated || closingNow)
                return false;
            own = SurfacePicture.For(this, overlay, surfaces, PictureCame);
            PlaceOwn();
            return own != null;
        }

        /// <summary>The window shows its part of the VM's picture again.</summary>
        public void CloseSurface()
        {
            if (own == null)
                return;
            SurfacePicture gone = own;
            own = null;
            follows = false;
            followsAt = null;
            if (!closingNow)
            {
                if (ownShown)
                    ShowPart();
                ShowAnyway();
            }
            ownShown = false;
            gone.Dispose();
        }

        /// <summary>The window shows a part of the VM's whole picture.</summary>
        public bool ShowsWhole => !ownShown && !waits && Visible && WindowState != FormWindowState.Minimized;

        /// <summary>A window of glass that the driver can't draw from macOS's whole screen: its own picture is grey, so it is cut out of the VM's picture.</summary>
        public bool LacksScreen => own != null && rule.Glass && rule.Follows && refusals >= Refused && WindowState != FormWindowState.Minimized;

        /// <summary>The driver's refusals in a row that count: it may just have taken a picture of another size, of which it tells next.</summary>
        const int Refused = 3;

        /// <summary>macOS's side takes no pictures of the window now: the driver draws it from macOS's whole screen, or nobody sees it.</summary>
        public bool PicturesRest => ownShown && (follows && rule.Rests || WindowState == FormWindowState.Minimized);

        /// <summary>Whether the window is opaque all over, as macOS's side says.</summary>
        public bool Solid { set => rule.Solid = value; }

        /// <summary>
        /// A new window shows with its own picture, which macOS's side sends within a few frames, rather than as a part of
        /// the VM's picture first: CheckFirst ends the wait. False where it has no surface.
        /// </summary>
        public bool ShowWithPicture(WindowSurfaces surfaces)
        {
            waits = true;
            DropPicture();
            if (!OpenSurface(surfaces))
            {
                waits = false;
                return false;
            }
            firstUntil = DateTime.UtcNow.AddMilliseconds(250);
            // Where it lies in macOS decides whether its first picture takes the screen's pixels (UpdateFollow).
            owner.UpdateFollows();
            return true;
        }

        /// <summary>A window whose picture does not come shows as a part of the VM's picture.</summary>
        public void CheckFirst(DateTime now)
        {
            if (waits && now >= firstUntil)
                ShowAnyway();
        }

        void ShowAnyway()
        {
            if (!waits)
                return;
            waits = false;
            if (!ownShown)
                owner.NeedWhole();
            ShowFirst(owner.OwnsForeground() && Mac.Layer == 0 && Mac.Id == owner.FrontWindow);
        }

        /// <summary>
        /// Has the driver draw the window from macOS's whole screen while it lies @open there, but for @holes, and from its
        /// own pictures else (FollowRule). True where that changed what macOS's side has to send.
        /// </summary>
        public bool UpdateFollow(DateTime now, bool front, bool open, List<PixelEdges> holes, bool dragging)
        {
            rule.Attached = Mac.Parent != 0;
            rule.Update(now, new PixelEdges(Mac.WholeX, Mac.WholeY, Mac.WholeX + Mac.WholeW, Mac.WholeY + Mac.WholeH), front, open, held, ownShown, dragging);
            if (own != null && rule.Follows && WindowState != FormWindowState.Minimized)
            {
                Rectangle place = InPixels(new PixelEdges(Mac.WholeX, Mac.WholeY, Mac.WholeX + Mac.WholeW, Mac.WholeY + Mac.WholeH));
                List<Rectangle> left = holes.Select(InPixels).ToList();
                Shape shape = rule.Glass ? Shape.Glass : Shape.Window;
                string at = shape.ToString() + place + string.Concat(left);
                // Only a picture of the window's size tells its shape there: until it comes, the driver goes on as before.
                bool fits = !own.Ready || own.Pictured == place.Size;
                if (fits && (at != followsAt || (!follows && now >= askAgain)))
                {
                    followsAt = at;
                    follows = own.Follow(place, left, shape);
                    refusals = follows ? 0 : refusals + 1;
                    askAgain = follows ? DateTime.MinValue : now.AddSeconds(refusals < Refused ? 0.1 : 1);
                }
            }
            else if (follows || followsAt != null)
            {
                // Its own last picture shows at once where macOS's side went on with them; else it keeps what it
                // shows until the next one comes.
                follows = false;
                followsAt = null;
                own?.Unfollow(!restsTold && now - runs >= FollowRule.Still);
            }
            bool was = restsTold;
            restsTold = PicturesRest;
            if (was && !restsTold)
                runs = now;
            return was != restsTold;
        }

        // Whether macOS's side was told to take no pictures of the window, and since when it takes them.
        bool restsTold;
        DateTime runs = DateTime.UtcNow;

        Rectangle InPixels(PixelEdges e)
        {
            double p = owner.MacPixels;
            int left = (int)Math.Round(e.Left * p), top = (int)Math.Round(e.Top * p);
            return new Rectangle(left, top, (int)Math.Round(e.Right * p) - left, (int)Math.Round(e.Bottom * p) - top);
        }

        /// <summary>The mouse took hold of the title bar or of an edge, with which a person moves and sizes a window, or let go.</summary>
        void Held(ref Message m)
        {
            const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203, WM_CAPTURECHANGED = 0x215;
            bool before = held;
            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
            {
                long at = (long)m.LParam;
                double x = (short)(at & 0xFFFF) / owner.Scale, y = (short)((at >> 16) & 0xFFFF) / owner.Scale;
                held = y < TitleBar || x < EdgeRoom || x > Mac.W - EdgeRoom || y > Mac.H - EdgeRoom;
            }
            else if (m.Msg == WM_LBUTTONUP || m.Msg == WM_CAPTURECHANGED)
                held = false;
            if (held && !before)
                owner.UpdateFollows();
        }

        // In macOS's points: a title bar with a toolbar in it, and how far from an edge macOS takes hold of it.
        const double TitleBar = 52, EdgeRoom = 8;

        /// <summary>The first whole picture came, or one of another size, or macOS has none of the window any more.</summary>
        void PictureCame()
        {
            if (own == null || closingNow || !IsHandleCreated)
                return;
            if (!own.Ready)
            {
                follows = false;
                followsAt = null;
                owner.NeedWhole();
                ShowPart();
                own.Hide();
                return;
            }
            if (ownShown)
            {
                // Of another size: the driver can draw the window from macOS's screen at that size now.
                owner.UpdateFollows();
                return;
            }
            ownShown = true;
            // The window's shape would cut the picture's corners, which fade out over a pixel.
            Win32.SetWindowRgn(Handle, IntPtr.Zero, true);
            int line = Win32.DWMWA_COLOR_NONE;
            Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_BORDER_COLOR, ref line, 4);
            RoundCorners(false);
            PlaceOwn();
            // Over the part of the VM's picture, which goes once Windows shows the window's own.
            own.Show();
            DropPicture();
            ShowAnyway();
        }

        void ShowPart()
        {
            ownShown = false;
            bands = null;
            RoundCorners(true);
            UpdatePicture();
        }

        void PlaceOwn()
        {
            if (own == null || WindowState == FormWindowState.Minimized)
                return;
            // Where Windows moved the window itself (Snap), the picture goes with it, until macOS's window has followed.
            Rectangle there = owner.ToScreen(Mac.X, Mac.Y, Mac.W, Mac.H), here = Bounds;
            own.Place(Mac.WholeX, Mac.WholeY, Mac.WholeW, Mac.WholeH, owner.OriginX + here.Left - there.Left, owner.OriginY + here.Top - there.Top,
                owner.Scale, owner.MacPixels, here);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            own?.Dispose();
            own = null;
            ownShown = follows = false;
            DropPicture();
            base.OnHandleDestroyed(e);
        }

        void DropPicture()
        {
            foreach (IntPtr t in thumbnails)
                Win32.DwmUnregisterThumbnail(t);
            thumbnails.Clear();
            shownTo.Clear();
            shownFrom.Clear();
        }

        /// <summary>
        /// Shows macOS's picture of the window, in macOS's shape of it: its corners rounded by the radii
        /// macOS gives them. The picture is a rectangle of macOS's screen, with macOS's desktop in the
        /// corners a rounded window leaves, and Windows cuts a thumbnail to no shape but a rectangle (a
        /// window region leaves it whole). So a rounded window shows its picture in bands, each as wide
        /// as macOS's shape is there, and what lies behind the window on Windows shows beside them. The
        /// same shape takes the mouse. Bands fit only where a pixel of macOS is a pixel of Windows:
        /// a picture Windows scales stays a rectangle, with Windows' own small corners.
        /// </summary>
        void UpdatePicture()
        {
            if (!IsHandleCreated || ownShown || waits)
                return;
            Win32.GetClientRect(Handle, out var client);
            var size = new Size(client.Width, client.Height);
            Win32.RECT source = owner.ToSource(Mac.X, Mac.Y, Mac.W, Mac.H);
            double[] radii = null;
            if (Mac.Radii != null && size.Width >= 2 && size.Height >= 2 && source.Width == size.Width && source.Height == size.Height)
            {
                radii = Mac.Radii.Select(r => Math.Max(0, r * owner.Scale)).ToArray();
                if (radii.All(r => r < 0.5))
                    radii = null;
            }
            if (bands == null || size != shapedSize || (radii == null ? shapedRadii != null : shapedRadii == null || !radii.SequenceEqual(shapedRadii)))
            {
                bool lineChanges = bands == null || (radii == null) != (shapedRadii == null);
                shapedSize = size;
                shapedRadii = radii;
                bands = radii == null ? new List<Win32.RECT> { new Win32.RECT(0, 0, size.Width, size.Height) }
                    : Win32.RoundedBands(size.Width, size.Height, radii);
                IntPtr region = radii == null ? IntPtr.Zero : Win32.RegionOf(bands, size.Width, size.Height);
                // Windows owns the region it took.
                if (Win32.SetWindowRgn(Handle, region, true) == 0 && region != IntPtr.Zero)
                    Win32.DeleteObject(region);
                if (lineChanges)
                {
                    // Windows' line around the window follows Windows' corners: it would cross macOS's.
                    int line = radii == null ? Win32.DWMWA_COLOR_DEFAULT : Win32.DWMWA_COLOR_NONE;
                    Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_BORDER_COLOR, ref line, 4);
                }
            }
            while (thumbnails.Count > bands.Count)
            {
                int last = thumbnails.Count - 1;
                Win32.DwmUnregisterThumbnail(thumbnails[last]);
                thumbnails.RemoveAt(last);
                shownTo.RemoveAt(last);
                shownFrom.RemoveAt(last);
            }
            while (thumbnails.Count < bands.Count)
            {
                if (Win32.DwmRegisterThumbnail(Handle, owner.Source, out IntPtr t) != 0 || t == IntPtr.Zero)
                    break;
                thumbnails.Add(t);
                shownTo.Add(default(Win32.RECT));
                shownFrom.Add(default(Win32.RECT));
            }
            for (int i = 0; i < thumbnails.Count; i++)
            {
                Win32.RECT to = bands[i];
                Win32.RECT from = radii == null ? source
                    : new Win32.RECT(source.Left + to.Left, source.Top + to.Top, source.Left + to.Right, source.Top + to.Bottom);
                if (Same(to, shownTo[i]) && Same(from, shownFrom[i]))
                    continue;
                var p = new Win32.DWM_THUMBNAIL_PROPERTIES
                {
                    Flags = Win32.DWM_TNP_RECTDESTINATION | Win32.DWM_TNP_RECTSOURCE | Win32.DWM_TNP_VISIBLE | Win32.DWM_TNP_SOURCECLIENTAREAONLY | Win32.DWM_TNP_OPACITY,
                    Destination = to,
                    Source = from,
                    Opacity = 255,
                    Visible = true,
                    SourceClientAreaOnly = true,
                };
                if (Win32.DwmUpdateThumbnailProperties(thumbnails[i], ref p) != 0)
                    continue;
                shownTo[i] = to;
                shownFrom[i] = from;
            }
        }

        static bool Same(Win32.RECT a, Win32.RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        public void ShowFirst(bool activate)
        {
            if (activate)
            {
                Show();
                Activate();
            }
            else
            {
                // A new window while the person works in another program: shown, not taking the keyboard.
                Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
                Visible = true;
            }
            UpdatePicture();
        }

        public void BringForward()
        {
            if (WindowState == FormWindowState.Minimized)
                return;
            Activate();
        }

        public void Place(MacWindow mac)
        {
            Mac = mac;
            string title = TitleFor(mac);
            if (Text != title)
                Text = title;
            if (WindowState == FormWindowState.Minimized)
            {
                if (!bare)
                    return;
                // A menu or another piece of macOS has no taskbar button to come back by: a program that
                // minimized every window (Win+D does not, but tools do) left a stub of it on the desktop.
                Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
            }
            Rectangle r = owner.ToScreen(mac.X, mac.Y, mac.W, mac.H);
            if (Bounds != r)
            {
                placing = true;
                try
                {
                    Win32.SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
                }
                finally
                {
                    placing = false;
                }
                // macOS's own place wins over a move of Windows' still waiting to go out.
                moved.Stop();
            }
            if (overlay)
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            UpdatePicture();
            PlaceOwn();
        }

        public void SetIcon(Icon icon, string iconFile)
        {
            if (!ReferenceEquals(Icon, icon))
                Icon = icon;
            if (bare || !IsHandleCreated)
                return;
            string id = owner.AppId(Mac);
            if (appIdSet == id)
                return;
            appIdSet = id;
            Win32.SetWindowApp(Handle, id, owner.RelaunchCommand(Mac), Mac.App, iconFile);
        }

        public void CloseNow()
        {
            closingNow = true;
            if (IsHandleCreated && appIdSet != null)
                Win32.SetWindowApp(Handle, null, null, null, null);
            Close();
            Dispose();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closingNow && e.CloseReason == CloseReason.UserClosing)
            {
                // Closed from the taskbar or with Alt+F4: macOS closes it, and it goes then.
                e.Cancel = true;
                owner.CloseWindow(this);
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CloseSurface();
            DropPicture();
            base.OnFormClosed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdatePicture();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // The window has nothing of its own to draw.
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            owner.Activated(this);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            owner.Deactivated();
        }

        protected override void WndProc(ref Message m)
        {
            if (!bare)
                Held(ref m);
            if (Pointer.Handle(ref m, this, owner, bare ? 0 : Mac.Id) || KeyMessages.Handle(ref m, owner))
                return;
            base.WndProc(ref m);
            const int WM_WINDOWPOSCHANGED = 0x47;
            if (m.Msg == WM_WINDOWPOSCHANGED && !placing && !closingNow && IsHandleCreated)
            {
                PlaceOwn();
                if (!bare)
                {
                    moved.Stop();
                    moved.Start();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                moved.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Keys that reach a macOS window as messages: where the keyboard hook is not there to take
    /// them first. The Windows keys stay Windows' then.
    /// </summary>
    static class KeyMessages
    {
        public static bool Handle(ref Message m, CoherenceController owner)
        {
            if (m.Msg != 0x100 && m.Msg != 0x101 && m.Msg != 0x104 && m.Msg != 0x105) // WM_(SYS)KEYDOWN, WM_(SYS)KEYUP
                return false;
            InputQueue input = owner.Input;
            if (input == null)
                return false;
            long l = (long)m.LParam;
            int scan = (int)((l >> 16) & 0xFF);
            bool extended = ((l >> 24) & 1) != 0;
            if (scan == 0 || scan > 0x7F)
                return false;
            input.KeyEvent(scan | (extended ? 0x80 : 0), (int)(long)m.WParam & 0xFF, m.Msg == 0x100 || m.Msg == 0x104);
            return true;
        }
    }

    /// <summary>
    /// macOS's menu bar, along the top of the screen: while a macOS window is in front, or all the time,
    /// docked like the taskbar (an appbar), so that Windows keeps its windows below it.
    /// </summary>
    sealed class MenuBarStrip : Form
    {
        static readonly uint AppBarMessage = Win32.RegisterWindowMessage("vMac-M.MenuBar");

        readonly CoherenceController owner;
        IntPtr thumbnail;
        // The strip's surface, which the driver draws from macOS's whole screen, where windows have surfaces; and what it shows.
        SurfacePicture surface;
        Rectangle surfaceOf;
        bool closingNow;
        bool docked;
        Rectangle dockedAt;

        /// <summary>A program of Windows fills the screen: a docked menu bar gives way to it.</summary>
        public bool FullScreenApp { get; private set; }

        public MenuBarStrip(CoherenceController owner)
        {
            this.owner = owner;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            AutoScaleMode = AutoScaleMode.None;
            Text = "macOS menu bar";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style = unchecked((int)0x80000000);
                // A tool window: no taskbar button. It takes the keyboard only where a click asks for it
                // while nothing of macOS is in front (WM_MOUSEACTIVATE below). Topmost by its style, not by
                // the form's TopMost, with which it took the foreground as it showed: from the macOS window
                // a click had just brought to the front, whose click was lost.
                cp.ExStyle |= 0x80 | 0x8;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            TakeThumbnail();
        }

        void TakeThumbnail()
        {
            if (thumbnail == IntPtr.Zero && Win32.DwmRegisterThumbnail(Handle, owner.Source, out thumbnail) != 0)
                thumbnail = IntPtr.Zero;
        }

        void DropThumbnail()
        {
            if (thumbnail != IntPtr.Zero)
                Win32.DwmUnregisterThumbnail(thumbnail);
            thumbnail = IntPtr.Zero;
        }

        /// <summary>Has the strip show macOS's menu bar from a surface of its own. True once it does, and shows no part of the VM's whole picture any more.</summary>
        public bool ShowSurface(WindowSurfaces surfaces)
        {
            if (!IsHandleCreated || closingNow)
                return false;
            if (surface == null)
            {
                surface = SurfacePicture.For(this, true, surfaces, SurfaceCame, shadowed: false);
                surfaceOf = Rectangle.Empty;
                if (surface == null)
                    return false;
            }
            double p = owner.MacPixels;
            var of = new Rectangle(0, 0, (int)Math.Round(owner.ScreenWidth * p), (int)Math.Round(owner.MenuBarHeight * p));
            if (of != surfaceOf)
                surfaceOf = surface.Follow(of, new Rectangle[0], Shape.Plain) ? of : Rectangle.Empty;
            PlaceSurface();
            return surfaceOf == of && surface.Ready;
        }

        void SurfaceCame()
        {
            if (surface == null || closingNow)
                return;
            if (surface.Ready)
            {
                PlaceSurface();
                surface.Show();
                DropThumbnail();
                return;
            }
            surfaceOf = Rectangle.Empty;
            owner.NeedWhole();
            TakeThumbnail();
            Place();
            surface.Hide();
        }

        void PlaceSurface() =>
            surface?.Place(0, 0, owner.ScreenWidth, owner.MenuBarHeight, owner.OriginX, owner.OriginY, owner.Scale, owner.MacPixels, Bounds);

        /// <summary>The strip shows its part of the VM's whole picture again.</summary>
        public void CloseSurface()
        {
            if (surface == null)
                return;
            SurfacePicture gone = surface;
            surface = null;
            if (!closingNow && IsHandleCreated)
            {
                TakeThumbnail();
                Place();
            }
            gone.Dispose();
        }

        public void ShowStrip()
        {
            Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
            Visible = true;
            Place();
        }

        /// <summary>
        /// Docks the strip as an appbar at the screen's top edge, or lets go of the edge: docked, Windows
        /// keeps maximized windows below it, as below a taskbar at the top.
        /// </summary>
        public void SetDocked(bool on)
        {
            if (on == docked || !IsHandleCreated && !on)
                return;
            var data = new Win32.APPBARDATA { Size = Marshal.SizeOf(typeof(Win32.APPBARDATA)), Hwnd = Handle, CallbackMessage = AppBarMessage };
            if (on)
            {
                if (Win32.SHAppBarMessage(Win32.ABM_NEW, ref data) == UIntPtr.Zero)
                    return; // Windows takes no appbar now: the strip shows over the windows instead
                docked = true;
                dockedAt = Rectangle.Empty;
            }
            else
            {
                Win32.SHAppBarMessage(Win32.ABM_REMOVE, ref data);
                docked = false;
                FullScreenApp = false;
            }
        }

        /// <summary>Tells Windows the edge's room the docked strip takes: macOS's menu bar, where macOS's screen has it.</summary>
        void Reserve(Rectangle r)
        {
            if (!docked || r == dockedAt || r.Width <= 0 || r.Height <= 0)
                return;
            var data = new Win32.APPBARDATA
            {
                Size = Marshal.SizeOf(typeof(Win32.APPBARDATA)), Hwnd = Handle, Edge = Win32.ABE_TOP,
                Rect = new Win32.RECT(r.Left, r.Top, r.Right, r.Bottom),
            };
            Win32.SHAppBarMessage(Win32.ABM_SETPOS, ref data);
            dockedAt = r;
        }

        public void Place()
        {
            Rectangle r = owner.ToScreen(0, 0, owner.ScreenWidth, owner.MenuBarHeight);
            Reserve(r);
            if (Bounds != r)
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, r.X, r.Y, r.Width, r.Height, Win32.SWP_NOACTIVATE);
            PlaceSurface();
            if (thumbnail == IntPtr.Zero)
                return;
            var p = new Win32.DWM_THUMBNAIL_PROPERTIES
            {
                Flags = Win32.DWM_TNP_RECTDESTINATION | Win32.DWM_TNP_RECTSOURCE | Win32.DWM_TNP_VISIBLE | Win32.DWM_TNP_SOURCECLIENTAREAONLY,
                Destination = new Win32.RECT(0, 0, r.Width, r.Height),
                Source = owner.ToSource(0, 0, owner.ScreenWidth, owner.MenuBarHeight),
                Visible = true,
                SourceClientAreaOnly = true,
            };
            Win32.DwmUpdateThumbnailProperties(thumbnail, ref p);
        }

        public void CloseNow()
        {
            closingNow = true;
            SetDocked(false);
            Close();
            Dispose();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closingNow && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SetDocked(false);
            CloseSurface();
            DropThumbnail();
            base.OnFormClosed(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            owner.Deactivated();
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21, MA_ACTIVATE = 1, MA_NOACTIVATE = 3, WM_ACTIVATE = 0x6, WM_WINDOWPOSCHANGED = 0x47;
            if (m.Msg == AppBarMessage && AppBarMessage != 0)
            {
                switch ((int)m.WParam)
                {
                    case Win32.ABN_FULLSCREENAPP:
                        FullScreenApp = m.LParam != IntPtr.Zero;
                        owner.UpdateMenuBar();
                        break;
                    case Win32.ABN_POSCHANGED:
                        // Another bar came or went (the taskbar moved): the room is taken anew.
                        dockedAt = Rectangle.Empty;
                        if (Visible)
                            Place();
                        break;
                }
                return;
            }
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                // While a window of macOS is in front, it keeps the keyboard. With none in front, the
                // click brings the keyboard to macOS through the strip: Spotlight and the menus take keys.
                m.Result = (IntPtr)(owner.OwnsForeground() ? MA_NOACTIVATE : MA_ACTIVATE);
                return;
            }
            if (Pointer.Handle(ref m, this, owner, 0))
                return;
            base.WndProc(ref m);
            if (docked && (m.Msg == WM_ACTIVATE || m.Msg == WM_WINDOWPOSCHANGED))
            {
                // An appbar tells Windows of these, which keeps its place among the bars by them.
                var data = new Win32.APPBARDATA { Size = Marshal.SizeOf(typeof(Win32.APPBARDATA)), Hwnd = Handle };
                Win32.SHAppBarMessage(m.Msg == WM_ACTIVATE ? 6u /* ABM_ACTIVATE */ : 9u /* ABM_WINDOWPOSCHANGED */, ref data);
            }
        }
    }

    /// <summary>The mouse over a macOS window: where it is and what it does goes to macOS.</summary>
    static class Pointer
    {
        const int WM_SETCURSOR = 0x20, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203,
            WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_RBUTTONDBLCLK = 0x206, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208,
            WM_MBUTTONDBLCLK = 0x209, WM_MOUSEWHEEL = 0x20A, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C, WM_XBUTTONDBLCLK = 0x20D,
            WM_MOUSEHWHEEL = 0x20E, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;

        public static bool Handle(ref Message m, Form form, CoherenceController owner, long raiseWindow)
        {
            InputQueue input = owner.Input;
            if (input == null)
                return false;
            switch (m.Msg)
            {
                case WM_SETCURSOR:
                    if (((int)m.LParam & 0xFFFF) == 1 && owner.Cursor != IntPtr.Zero) // HTCLIENT
                    {
                        Win32.SetCursor(owner.Cursor);
                        m.Result = (IntPtr)1;
                        return true;
                    }
                    return false;
                case WM_MOUSEACTIVATE:
                    if (raiseWindow == 0)
                    {
                        m.Result = (IntPtr)MA_NOACTIVATE; // menus and the menu bar keep the active window
                        return true;
                    }
                    return false;
                case WM_MOUSEMOVE:
                    {
                        Point at = Screen(form, m.LParam);
                        input.Move(at);
                        // With the left button down, a drag of macOS may leave for Windows here (DragDrop.cs).
                        if (((long)m.WParam & 1) != 0)
                            owner.PointerMoved(form, at);
                        return true;
                    }
                case WM_LBUTTONDOWN:
                case WM_LBUTTONDBLCLK:
                    Press(form, input, m.LParam, "left", true, raiseWindow);
                    return true;
                case WM_LBUTTONUP:
                    Press(form, input, m.LParam, "left", false, 0);
                    return true;
                case WM_RBUTTONDOWN:
                case WM_RBUTTONDBLCLK:
                    Press(form, input, m.LParam, "right", true, raiseWindow);
                    return true;
                case WM_RBUTTONUP:
                    Press(form, input, m.LParam, "right", false, 0);
                    return true;
                case WM_MBUTTONDOWN:
                case WM_MBUTTONDBLCLK:
                    Press(form, input, m.LParam, "middle", true, raiseWindow);
                    return true;
                case WM_MBUTTONUP:
                    Press(form, input, m.LParam, "middle", false, 0);
                    return true;
                case WM_XBUTTONDOWN:
                case WM_XBUTTONDBLCLK:
                case WM_XBUTTONUP:
                    {
                        string button = (((long)m.WParam >> 16) & 0xFFFF) == 1 ? "side" : "extra";
                        Press(form, input, m.LParam, button, m.Msg != WM_XBUTTONUP, m.Msg != WM_XBUTTONUP ? raiseWindow : 0);
                        m.Result = (IntPtr)1;
                        return true;
                    }
                case WM_MOUSEWHEEL:
                case WM_MOUSEHWHEEL:
                    {
                        int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
                        Win32.GetCursorPos(out var p);
                        input.Move(new Point(p.X, p.Y));
                        input.Wheel(m.Msg == WM_MOUSEHWHEEL, delta);
                        return true;
                    }
            }
            return false;
        }

        static Point Screen(Form form, IntPtr lParam)
        {
            int x = (short)((long)lParam & 0xFFFF), y = (short)(((long)lParam >> 16) & 0xFFFF);
            return form.PointToScreen(new Point(x, y));
        }

        static void Press(Form form, InputQueue input, IntPtr lParam, string button, bool down, long raiseWindow)
        {
            input.Move(Screen(form, lParam));
            input.Button(button, down, raiseWindow);
            // The mouse stays the window's while a button is down, out of the window too: a drag of
            // a macOS window by its title bar goes on as the pointer leaves the old place.
            form.Capture = down;
        }
    }

    /// <summary>
    /// What goes to macOS's keyboard and mouse, in order, from a thread of its own: moves that
    /// pile up merge into the last, and a click on a window macOS has not raised yet waits until
    /// it has, so that the click lands on that window.
    /// </summary>
    sealed class InputQueue : IDisposable
    {
        readonly QmpClient qmp;
        readonly CoherenceController owner;
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly Thread thread;
        readonly object moveGate = new object();
        Point? pendingMove;
        int lastX = -1, lastY = -1;
        readonly KeyTranslator translator = new KeyTranslator();
        readonly HashSet<string> buttonsDown = new HashSet<string>();
        readonly ManualResetEventSlim frontChanged = new ManualResetEventSlim(false);
        long front;
        int wheelX, wheelY;

        public InputQueue(QmpClient qmp, CoherenceController owner)
        {
            this.qmp = qmp;
            this.owner = owner;
            thread = new Thread(Run) { IsBackground = true, Name = "Coherence input " + owner.Vm.Name };
            thread.Start();
        }

        void Run()
        {
            try
            {
                foreach (Action a in queue.GetConsumingEnumerable())
                    a();
            }
            catch (VMacException e)
            {
                Log.Warn($"{owner.Vm.Name}: Coherence's input: {e.Message}");
            }
        }

        void Send(params Dictionary<string, object>[] events) =>
            qmp.Post("input-send-event", new Dictionary<string, object> { ["events"] = events });

        static Dictionary<string, object> Abs(string axis, int value) => new Dictionary<string, object>
        {
            ["type"] = "abs", ["data"] = new Dictionary<string, object> { ["axis"] = axis, ["value"] = value },
        };

        static Dictionary<string, object> Btn(string button, bool down) => new Dictionary<string, object>
        {
            ["type"] = "btn", ["data"] = new Dictionary<string, object> { ["down"] = down, ["button"] = button },
        };

        static Dictionary<string, object> Key(int qnum, bool down) => new Dictionary<string, object>
        {
            ["type"] = "key",
            ["data"] = new Dictionary<string, object> { ["down"] = down, ["key"] = new Dictionary<string, object> { ["type"] = "number", ["data"] = qnum } },
        };

        volatile bool held;

        /// <summary>
        /// Holds macOS's pointer where it is, or lets it follow Windows' again: while the agent
        /// drops something at it, and while a drag of macOS is over Windows.
        /// </summary>
        public void Hold(bool on)
        {
            held = on;
            if (on)
            {
                lock (moveGate)
                    pendingMove = null;
            }
        }

        /// <summary>Lets what was sent so far take effect in macOS before what comes next goes out.</summary>
        public void Pause(int milliseconds)
        {
            Add(() => Thread.Sleep(milliseconds));
        }

        public void Move(Point screen)
        {
            if (held)
                return;
            lock (moveGate)
            {
                bool queued = pendingMove != null;
                pendingMove = screen;
                if (queued)
                    return;
            }
            Add(FlushMove);
        }

        void FlushMove()
        {
            Point p;
            lock (moveGate)
            {
                if (pendingMove == null)
                    return;
                p = pendingMove.Value;
                pendingMove = null;
            }
            var (x, y) = owner.ToPointer(p.X, p.Y);
            if (x == lastX && y == lastY)
                return;
            lastX = x;
            lastY = y;
            Send(Abs("x", x), Abs("y", y));
        }

        /// <summary>
        /// Moves macOS's pointer a step aside and back, which has macOS draw it anew: no step while
        /// a mouse button is down, as a drag's own moves do the same.
        /// </summary>
        public void Nudge()
        {
            Add(() =>
            {
                if (buttonsDown.Count > 0)
                    return;
                // Where the pointer was sent last; the screen's middle before any. A side of the
                // screen has 32768 steps: 40 of them are more than a pixel of any screen macOS drives.
                int x = lastX < 0 ? 16384 : lastX, y = lastY < 0 ? 16384 : lastY;
                int aside = x + 40 <= 32767 ? x + 40 : x - 40;
                Send(Abs("x", aside), Abs("y", y));
                Send(Abs("x", x), Abs("y", y));
                lastX = x;
                lastY = y;
            });
        }

        public void FrontChanged(long window)
        {
            Interlocked.Exchange(ref front, window);
            frontChanged.Set();
        }

        public void Button(string button, bool down, long raiseWindow)
        {
            Add(() =>
            {
                FlushMove();
                if (down && raiseWindow != 0 && Interlocked.Read(ref front) != raiseWindow)
                {
                    // macOS raises the window first: the click is for it, not for one above it in macOS.
                    var until = DateTime.UtcNow.AddMilliseconds(600);
                    while (Interlocked.Read(ref front) != raiseWindow && DateTime.UtcNow < until)
                    {
                        frontChanged.Reset();
                        frontChanged.Wait(50);
                    }
                }
                if (down)
                    buttonsDown.Add(button);
                else if (!buttonsDown.Remove(button))
                    return;
                // The keymap's say on a click with Ctrl held: macOS's modifier keys before the button, and as held again after it.
                if (button == "left")
                    SendKeys(translator.Button(down, owner.FrontBundle));
                Send(Btn(button, down));
                if (button == "left" && !down)
                    SendKeys(translator.AfterButton());
            });
        }

        void SendKeys(List<KeyTranslator.Out> events)
        {
            foreach (KeyTranslator.Out e in events)
                Send(Key(e.Qnum, e.Down));
        }

        /// <summary>The keymap's rules, from the next key on: every key macOS holds is let go first.</summary>
        public void SetKeymap(List<KeyRule> rules)
        {
            Add(() =>
            {
                SendKeys(translator.ReleaseAll());
                translator.SetRules(rules);
            });
        }

        public void Wheel(bool horizontal, int delta)
        {
            Add(() =>
            {
                FlushMove();
                // a notch is 120; fine-grained wheels and touchpads send less at a time
                if (horizontal)
                    wheelX += delta;
                else
                    wheelY += delta;
                while (Math.Abs(horizontal ? wheelX : wheelY) >= 120)
                {
                    int sign = Math.Sign(horizontal ? wheelX : wheelY);
                    string b = horizontal ? (sign > 0 ? "wheel-right" : "wheel-left") : (sign > 0 ? "wheel-up" : "wheel-down");
                    Send(Btn(b, true));
                    Send(Btn(b, false));
                    if (horizontal)
                        wheelX -= sign * 120;
                    else
                        wheelY -= sign * 120;
                }
            });
        }

        /// <summary>
        /// A key went down or up: QEMU's number of it and Windows' virtual key, by which the keymap
        /// knows it. The keymap says what macOS gets: the key as it is, or macOS's shortcut for
        /// Windows' (Keymap.cs).
        /// </summary>
        public void KeyEvent(int qnum, int vk, bool down)
        {
            Add(() => SendKeys(translator.Key(qnum, vk, down, owner.FrontBundle)));
        }

        /// <summary>Lets go of every key and button macOS holds down: the keyboard went to another window.</summary>
        public void ReleaseAll()
        {
            Add(() =>
            {
                SendKeys(translator.ReleaseAll());
                foreach (string b in buttonsDown.ToList())
                    Send(Btn(b, false));
                buttonsDown.Clear();
            });
        }

        void Add(Action a)
        {
            try
            {
                if (!queue.IsAddingCompleted)
                    queue.Add(a);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Dispose()
        {
            ReleaseAll();
            queue.CompleteAdding();
            thread.Join(2000);
        }
    }

    /// <summary>
    /// The keyboard while a macOS window is in front: every key goes to macOS, the Windows keys
    /// as Command, so that Windows' own shortcuts don't fire. Alt+Tab, Ctrl+Esc and the volume
    /// and media keys stay Windows'.
    /// </summary>
    sealed class KeyboardHook : IDisposable
    {
        readonly Func<IntPtr, CoherenceController> ownerOf;
        readonly Win32.HookProc proc;
        IntPtr hook;
        bool altDown, ctrlDown;

        public KeyboardHook(Func<IntPtr, CoherenceController> ownerOf)
        {
            this.ownerOf = ownerOf;
            proc = Callback;
            hook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, proc, Win32.GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
                Log.Warn("Coherence: Windows did not let vMac-M watch the keyboard; the Windows keys stay Windows'");
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
                bool up = (k.Flags & Win32.LLKHF_UP) != 0;
                if (k.VkCode == 0x12 || k.VkCode == 0xA4 || k.VkCode == 0xA5)
                    altDown = !up;
                if (k.VkCode == 0x11 || k.VkCode == 0xA2 || k.VkCode == 0xA3)
                    ctrlDown = !up;
                // Keys of on-screen keyboards and remote tools come injected: they go to macOS too.
                CoherenceController owner = ownerOf(Win32.GetForegroundWindow());
                if (owner?.Input != null && !Passes(k))
                {
                    // AltGr is two keys to Windows: a left Ctrl that no finger presses, with a scan
                    // code of its own, and the right Alt. macOS gets the right Alt, its Option key,
                    // alone: with Control held too, Option types nothing.
                    if (k.VkCode == 0xA2 && k.ScanCode == 0x21D)
                        return (IntPtr)1;
                    int qnum = Qnum(k);
                    if (qnum > 0)
                    {
                        owner.Input.KeyEvent(qnum, (int)k.VkCode, !up);
                        return (IntPtr)1;
                    }
                }
            }
            return Win32.CallNextHookEx(hook, code, wParam, lParam);
        }

        bool Passes(Win32.KBDLLHOOKSTRUCT k)
        {
            uint vk = k.VkCode;
            if (vk >= 0xAD && vk <= 0xB7) // volume, media, mail and app keys
                return true;
            if (vk == 0x09 && altDown) // Alt+Tab
                return true;
            if (vk == 0x1B && ctrlDown && !altDown) // Ctrl+Esc: the Start menu
                return true;
            return false;
        }

        /// <summary>QEMU's number of a key: its PC scan code, 0x80 more for the extended ones.</summary>
        static int Qnum(Win32.KBDLLHOOKSTRUCT k)
        {
            switch (k.VkCode)
            {
                case 0x13: return 0xC6; // Pause
                case 0x90: return 0x45; // Num Lock
                case 0x2C: return 0xB7; // Print Screen
                // The Shift keys by their names: the hook marks the right one as an extended key, which it is not to macOS.
                case 0xA0: return Keymap.LeftShift;
                case 0xA1: return Keymap.RightShift;
            }
            uint scan = k.ScanCode;
            bool extended = (k.Flags & Win32.LLKHF_EXTENDED) != 0;
            if (scan == 0)
            {
                uint ex = Win32.MapVirtualKey(k.VkCode, Win32.MAPVK_VK_TO_VSC_EX);
                scan = ex & 0xFF;
                extended = (ex & 0xFF00) == 0xE000;
            }
            if (scan == 0 || scan > 0x7F)
                return 0;
            return (int)scan | (extended ? 0x80 : 0);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero)
                Win32.UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
    }
}
