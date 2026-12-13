// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using VMacM.Xcode;

namespace VMacM.App
{
    /// <summary>
    /// The running app: its icon in the notification area, the sessions of the running VMs,
    /// Coherence, the clipboard, the pipe through which vmacmctl reaches it, and the Control Center.
    /// </summary>
    sealed class AppHost : ApplicationContext
    {
        public static AppHost Current { get; private set; }
        public static readonly Icon AppIcon = LoadIcon();

        public readonly Control Ui;
        public GlobalSettings Settings { get; private set; }
        public readonly SessionManager Sessions;
        readonly NotifyIcon tray;
        readonly ClipboardSync clipboard;
        readonly NotificationBridge notifications;
        readonly UsbWatcher usb;
        readonly Dictionary<string, CoherenceController> coherence = new Dictionary<string, CoherenceController>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> wantedView = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> pendingLaunch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The VMs whose Coherence begins for one app, and ends with its last window (vmacmctl launch-app).</summary>
        readonly HashSet<string> appOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The VMs of the service, and of jobs, this app holds while it shows an app of theirs (AppLease).</summary>
        readonly HashSet<string> leased = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Files to open in a VM's macOS once someone is signed in there: each with the app's bundle ID, or null for macOS's choice.</summary>
        readonly Dictionary<string, List<(string Bundle, string[] Files)>> pendingOpen =
            new Dictionary<string, List<(string, string[])>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The VMs whose copies of opened files this app keeps in step (OpenMirrors.cs).</summary>
        readonly Dictionary<string, OpenMirrors> mirrors = new Dictionary<string, OpenMirrors>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> permissionsTold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, bool> backups = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly CancellationTokenSource quitting = new CancellationTokenSource();
        KeyboardHook hook;
        ControlCenter center;
        bool autostarted;

        public event Action Changed;

        public AppHost()
        {
            Current = this;
            Ui = new Control();
            Ui.CreateControl();
            IntPtr force = Ui.Handle; // the handle exists now, on this thread
            Settings = Json.Load<GlobalSettings>(Paths.Settings);

            tray = new NotifyIcon { Icon = AppIcon, Text = "vMac-M", Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            tray.ContextMenuStrip.Opening += (s, e) => BuildTrayMenu(tray.ContextMenuStrip);
            tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ShowControlCenter();
            };
            BuildTrayMenu(tray.ContextMenuStrip);

            clipboard = new ClipboardSync(this);
            notifications = new NotificationBridge(this);
            usb = new UsbWatcher(this);
            // The service's VMs and the VMs of jobs are not the app's, until it shows an app of one (Launch).
            Sessions = new SessionManager(true, vm => AppLease.IsMine(vm) || (!ServiceMark.IsSet(vm) && vm.Settings.Job == null));
            Sessions.Added += OnAdded;
            Sessions.Removed += s => Post(() => OnRemoved(s));
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.DisplaySettingsChanged += (s, e) => Post(RefitCoherence);
            new Thread(ServePipe) { IsBackground = true, Name = "vMac-M pipe" }.Start();
            // VMs that were in Coherence as the app ended last: they go on in it.
            try
            {
                foreach (Vm vm in Vm.All().Where(v => CoherenceController.WasOn(v)))
                {
                    if (vm.IsRunning)
                        wantedView[vm.Name] = "coherence";
                    else
                        CoherenceController.Restore(vm);
                }
            }
            catch (Exception e) when (e is VMacException || e is IOException)
            {
                Log.Warn(e.Message);
            }
            Log.Info("app started");
        }

        static Icon LoadIcon()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("vmac-m.ico"))
                return s != null ? new Icon(s) : SystemIcons.Application;
        }

        /// <summary>Runs @a on the app's thread.</summary>
        public void Post(Action a)
        {
            if (Ui.IsDisposed)
                return;
            try
            {
                Ui.BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Notify(string text, ToolTipIcon icon = ToolTipIcon.Info)
        {
            Log.Info("note: " + text);
            Post(() => tray.ShowBalloonTip(8000, "vMac-M", text, icon));
        }

        readonly HashSet<string> noted = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>A note that shows once while vMac-M runs; the log keeps the later ones.</summary>
        public void NotifyOnce(string key, string text)
        {
            bool first;
            lock (noted)
                first = noted.Add(key);
            if (first)
                Notify(text);
            else
                Log.Info("note: " + text);
        }

        public static void Fail(Exception e)
        {
            if (e is VMacException || e is OperationCanceledException)
            {
                MessageBox.Show(e.Message, "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Log.Error("vMac-M", e);
            MessageBox.Show("Something went wrong: " + e.Message + "\n\nThe log has the details: " + Log.File, "vMac-M",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public void Refresh()
        {
            Settings = Json.Load<GlobalSettings>(Paths.Settings);
            foreach (VmSession s in Sessions.All)
            {
                s.Vm.Reload();
                if (s.AgentReady)
                    s.SendConfig();
            }
            foreach (CoherenceController c in coherence.Values)
            {
                c.UpdateMenuBar();
                // The keymap a person chose, and the rules of their own.
                c.ReloadKeymap();
                c.ReloadSurfaces();
            }
            foreach (VmSession s in Sessions.All)
                AskIcons(s);
            Changed?.Invoke();
        }

        /// <summary>
        /// The Mac apps Windows offers under "Open with" get their icons from macOS, which the agent
        /// sends by an app's name (OnMessage takes them): asked for where one is missing.
        /// </summary>
        void AskIcons(VmSession s)
        {
            if (!s.AgentReady)
                return;
            foreach (OpenWithEntry e in OpenWith.Registered(s.Vm))
            {
                if (!OpenWith.HasIcon(s.Vm, e))
                    s.Send(AgentMessage.IconRequest, new Dictionary<string, object> { ["name"] = e.Name, ["bundle"] = e.Bundle });
            }
        }

        // ----------------------------------------------------------- requests

        /// <summary>A request of a start of the app or of vmacmctl, on the app's thread. An error goes back as text.</summary>
        public string Handle(Dictionary<string, object> r, bool first = false)
        {
            try
            {
                switch (r.Str("command"))
                {
                    case "ping":
                    case "tray":
                        break;
                    case "show":
                        ShowControlCenter();
                        break;
                    case "autostart":
                        Autostart();
                        break;
                    case "start":
                        StartVm(Vm.Get(r.Str("vm")), r.Str("view"));
                        break;
                    case "view":
                        SetView(Vm.Get(r.Str("vm")), r.Str("view"));
                        break;
                    case "launch":
                        Launch(Vm.Get(r.Str("vm")), r.Str("bundle"), r.Bool("appOnly"));
                        break;
                    case "open":
                        OpenFiles(Vm.Get(r.Str("vm")), r.Str("bundle"), (r.List("files") ?? new List<object>()).OfType<string>().ToArray());
                        break;
                    case "refresh":
                        Refresh();
                        break;
                    case "settings":
                        ShowSettings(Vm.Find(r.Str("vm")) ?? Vm.Find(r.Str("vm"), true) ?? throw new VMacException($"There is no VM named {r.Str("vm")}."));
                        break;
                    case "new":
                        ShowControlCenter();
                        new NewVmForm(this).Show(center);
                        break;
                    case "cleanup":
                        new CleanupForm(this).Show();
                        break;
                    case "memory":
                        new MemoryForm(this).Show();
                        break;
                    case "media":
                        new MediaForm(this).Show();
                        break;
                    case "quit":
                        // "force": Install.cmd replaces the app; the VMs run on.
                        if (r.Bool("force"))
                            QuitNow();
                        else
                            Quit();
                        break;
                    default:
                        return "vMac-M does not know " + r.Str("command") + ".";
                }
                return null;
            }
            catch (VMacException e)
            {
                if (first)
                    Notify(e.Message, ToolTipIcon.Warning);
                return e.Message;
            }
        }

        void ServePipe()
        {
            while (!quitting.IsCancellationRequested)
            {
                try
                {
                    using (NamedPipeServerStream pipe = AppLink.Listen())
                    {
                        pipe.WaitForConnectionAsync(quitting.Token).Wait();
                        var reader = new StreamReader(pipe, new UTF8Encoding(false));
                        string line = reader.ReadLine();
                        if (line == null)
                            continue;
                        Dictionary<string, object> request;
                        try
                        {
                            request = Json.Parse(line);
                        }
                        catch (ArgumentException)
                        {
                            continue;
                        }
                        string error = null;
                        var done = new ManualResetEventSlim();
                        Post(() =>
                        {
                            try
                            {
                                error = Handle(request);
                            }
                            catch (Exception e)
                            {
                                error = e.Message;
                                Log.Error("request " + line, e);
                            }
                            finally
                            {
                                done.Set();
                            }
                        });
                        done.Wait(TimeSpan.FromSeconds(25));
                        var answer = error == null ? new Dictionary<string, object> { ["ok"] = true } : new Dictionary<string, object> { ["error"] = error };
                        byte[] bytes = Encoding.UTF8.GetBytes(Json.Write(answer) + "\n");
                        pipe.Write(bytes, 0, bytes.Length);
                        pipe.Flush();
                        pipe.WaitForPipeDrain();
                    }
                }
                catch (AggregateException) when (quitting.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is AggregateException || e is ObjectDisposedException)
                {
                    if (quitting.IsCancellationRequested)
                        return;
                    Log.Warn("pipe: " + e.Message);
                    Thread.Sleep(200);
                }
            }
        }

        // -------------------------------------------------------- VMs and views

        public VmSession SessionOf(Vm vm) => Sessions[vm.Name];

        /// <summary>The session of the VM named @name; null where it does not run.</summary>
        public VmSession SessionOf(string name) => Sessions[name];

        /// <summary>
        /// Brings a running VM to the front: in Coherence the window macOS has in front, or brings in
        /// front next (an app a notification opens takes a moment); else the VM's own window.
        /// </summary>
        public void BringUp(Vm vm)
        {
            if (coherence.TryGetValue(vm.Name, out var c) && c.Active)
            {
                c.BringFrontUp();
                return;
            }
            VmSession s = SessionOf(vm);
            if (s == null)
                return;
            IntPtr window = Win32.WindowsOf(s.Pid).FirstOrDefault(h => Win32.IsWindowVisible(h) && Win32.GetClientRect(h, out var r) && r.Width > 0);
            if (window != IntPtr.Zero)
            {
                if (Win32.IsIconic(window))
                    Win32.ShowWindow(window, Win32.SW_RESTORE);
                Win32.SetForegroundWindow(window);
            }
        }

        public string ViewOf(Vm vm) =>
            coherence.TryGetValue(vm.Name, out var c) && c.Active ? "coherence" :
            wantedView.TryGetValue(vm.Name, out string v) ? v : vm.Settings.StartupView;

        public bool InCoherence(Vm vm) => coherence.TryGetValue(vm.Name, out var c) && c.Active;

        /// <summary>Starts a VM in a view, its own by default; one that runs switches to the view.</summary>
        public void StartVm(Vm vm, string view = null)
        {
            view = string.IsNullOrEmpty(view) ? vm.Settings.StartupView : view.ToLowerInvariant();
            if (!Launcher.Views.Contains(view))
                throw new VMacException($"A VM shows in a window, in Coherence or not at all (headless), not as {view}.");
            if (vm.IsRunning)
            {
                SetView(vm, view);
                return;
            }
            if (view != "headless")
                wantedView[vm.Name] = view;
            RunSta($"Starting {vm.DisplayName}", () => Launcher.Start(vm, view, false), () =>
            {
                Sessions.Scan();
                Changed?.Invoke();
            });
        }

        /// <summary>Work on a thread of its own that may show Windows' prompts, such as the one for administrator rights.</summary>
        public void RunSta(string what, Action work, Action done = null)
        {
            var t = new Thread(() =>
            {
                try
                {
                    work();
                    if (done != null)
                        Post(done);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Error(what, e);
                    Notify(e.Message, ToolTipIcon.Warning);
                    Post(() => Changed?.Invoke());
                }
                catch (Exception e)
                {
                    Log.Error(what, e);
                    Notify($"{what} did not work: {e.Message}", ToolTipIcon.Error);
                }
            }) { IsBackground = true, Name = what };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public void SetView(Vm vm, string view)
        {
            view = (view ?? "window").ToLowerInvariant();
            if (view == "headless")
                throw new VMacException($"{vm.DisplayName} runs: it goes without a window from its next start (vmacmctl start {vm.Name} --view headless).");
            wantedView[vm.Name] = view;
            VmSession s = SessionOf(vm);
            if (view == "window")
            {
                if (coherence.TryGetValue(vm.Name, out var c) && c.Active)
                    c.Leave();
                else
                    CoherenceController.Restore(vm); // hidden by an app that ended in Coherence
                Changed?.Invoke();
                return;
            }
            if (s == null || !s.AgentReady)
            {
                Notify($"{vm.DisplayName} shows in Coherence once macOS has started and you signed in.");
                return;
            }
            EnterCoherence(s);
        }

        void EnterCoherence(VmSession s)
        {
            if (!coherence.TryGetValue(s.Vm.Name, out CoherenceController c) || !ReferenceEquals(c.Session, s))
            {
                c?.Dispose();
                c = new CoherenceController(this, s);
                coherence[s.Vm.Name] = c;
            }
            try
            {
                c.Enter();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
                appOnly.Remove(s.Vm.Name);
                pendingLaunch.Remove(s.Vm.Name);
                if (leased.Remove(s.Vm.Name))
                    AppLease.Release(s.Vm);
                wantedView[s.Vm.Name] = "window";
                Notify(e.Message, ToolTipIcon.Warning);
                return;
            }
            if (hook == null)
                hook = new KeyboardHook(OwnerOf);
            var hello = s.Hello;
            if (hello != null && !hello.Bool("accessibility") && permissionsTold.Add(s.Vm.Name))
                Notify($"In {s.Vm.DisplayName}, allow vMac-M Agent in System Settings > Privacy & Security > Accessibility, to raise, move and " +
                       "close windows and show their titles. The Control Center asks macOS for it: VM > Ask macOS for permissions.");
            Changed?.Invoke();
            if (appOnly.Remove(s.Vm.Name))
                c.AppOnly = true;
            if (pendingLaunch.TryGetValue(s.Vm.Name, out string bundle))
            {
                pendingLaunch.Remove(s.Vm.Name);
                c.NoteLaunch(bundle);
                OpenApp(s, bundle);
            }
        }

        CoherenceController OwnerOf(IntPtr foreground)
        {
            foreach (CoherenceController c in coherence.Values)
                if (c.Active && c.Owns(foreground))
                    return c;
            return null;
        }

        void RefitCoherence()
        {
            // The screens changed: each Coherence starts again on its screen.
            foreach (CoherenceController c in coherence.Values.Where(c => c.Active).ToList())
            {
                try
                {
                    c.Refit();
                }
                catch (VMacException e)
                {
                    Notify(e.Message, ToolTipIcon.Warning);
                }
            }
        }

        /// <summary>Asks macOS for the permissions Coherence uses; macOS asks the person in the VM's window.</summary>
        public void AskPermissions(Vm vm)
        {
            VmSession s = SessionOf(vm);
            if (s == null || !s.AgentReady)
                throw new VMacException($"{vm.DisplayName}'s macOS has not started yet, or nobody signed in.");
            SetView(vm, "window");
            // Accessibility: macOS offers Screen Recording only to apps, and the agent reads the titles through Accessibility.
            // The folders Windows shares, which macOS counts as network volumes: drag and drop reads and writes files there.
            bool folders = vm.Settings.DragAndDrop && Transfer.Has(vm);
            // The screen's recording for vMac-M Windows, an app of its own, which takes the pictures of macOS's windows one by one.
            bool pictures = vm.Settings.WindowSurfaces;
            var request = new List<string> { "accessibility" };
            if (folders)
                request.Add("sharedFolders");
            if (pictures)
                request.Add("windowPictures");
            s.Send(AgentMessage.Permissions, new Dictionary<string, object> { ["request"] = request });
            Notify($"macOS asks in {vm.DisplayName}'s window: choose Open System Settings and switch vMac-M Agent on" +
                   (pictures ? ", and vMac-M Windows under Screen & System Audio Recording, for each window whole and with its shadow" : "") +
                   (folders ? ", and choose Allow where it asks about files on a network volume, which drag and drop uses" : "") +
                   ". Then switch to Coherence again.");
        }

        /// <summary>macOS does not let vMac-M take pictures of single windows: the person hears once for a VM's run how to allow it.</summary>
        public void TellPictures(Vm vm)
        {
            if (permissionsTold.Add(vm.Name + ":pictures"))
                Notify($"In {vm.DisplayName}, allow vMac-M Windows in System Settings > Privacy & Security > Screen & System Audio Recording, and Coherence shows each " +
                       "macOS window whole, with its shadow. The Control Center asks macOS for it: VM > Ask macOS for permissions.");
        }

        /// <summary>Opens a macOS app, as its pinned taskbar button asks: the VM starts in Coherence first where it is off.</summary>
        public void Launch(Vm vm, string bundle, bool forOneApp = false)
        {
            if (string.IsNullOrWhiteSpace(bundle))
                throw new VMacException("Name the app: its name, or its bundle ID such as com.apple.Safari.");
            if (vm.IsTemplate)
                throw new VMacException($"{vm.DisplayName} is a template: make a VM from it first (vmacmctl clone).");
            VmSession s = SessionOf(vm);
            if (vm.IsRunning && s != null && s.AgentReady && InCoherence(vm))
            {
                if (coherence.TryGetValue(vm.Name, out CoherenceController shows))
                    shows.NoteLaunch(bundle);
                OpenApp(s, bundle);
                return;
            }
            pendingLaunch[vm.Name] = bundle;
            if (forOneApp)
                appOnly.Add(vm.Name);
            if (!vm.IsRunning)
            {
                if (!forOneApp)
                {
                    StartVm(vm, "coherence");
                    return;
                }
                // For one app the VM starts with its window off the screen: the app's windows are all that shows of it.
                wantedView[vm.Name] = "coherence";
                RunSta($"Starting {vm.DisplayName}", () =>
                {
                    Launcher.Start(vm, "coherence", false, null, true);
                    // Its button in the taskbar goes as its window is there.
                    for (int i = 0; i < 100 && vm.IsRunning; i++)
                    {
                        List<IntPtr> windows = vm.Pid is int pid ? Win32.WindowsOf(pid) : new List<IntPtr>();
                        if (windows.Count > 0)
                        {
                            foreach (IntPtr w in windows)
                                Win32.TaskbarButton(w, false);
                            break;
                        }
                        Thread.Sleep(150);
                    }
                }, () =>
                {
                    Sessions.Scan();
                    Changed?.Invoke();
                });
                return;
            }
            // A VM the service started, or a job's: the app takes it for as long as it shows an app of it.
            if ((ServiceMark.IsSet(vm) || vm.Settings.Job != null) && !AppLease.IsMine(vm))
            {
                AppLease.Take(vm);
                leased.Add(vm.Name);
                wantedView[vm.Name] = "coherence";
                // The service lets go of macOS's agent within moments; the agent's answer brings Coherence and the app.
                Sessions.Scan();
                return;
            }
            if (s == null || !s.AgentReady)
            {
                wantedView[vm.Name] = "coherence";
                Notify($"{vm.DisplayName} opens the app once macOS has started and someone is signed in.");
                return;
            }
            SetView(vm, "coherence");
        }

        /// <summary>
        /// The last window of a Coherence that began for one app is closed. A VM with no window of its
        /// own runs on as it did before: its screen is no longer read, and a VM of the service is the
        /// service's again. A VM with a window stays in Coherence, with nothing on the desktop.
        /// </summary>
        public void DropBack(CoherenceController c)
        {
            Vm vm = c.Vm;
            if (!c.ThroughViewer)
                return;
            c.Leave();
            wantedView.Remove(vm.Name);
            if (leased.Remove(vm.Name))
            {
                AppLease.Release(vm);
                Sessions.Scan();
            }
            Log.Info($"{vm.Name}: its last window is closed; it runs on with no window");
            Changed?.Invoke();
        }

        /// <summary>
        /// Opens files of Windows in macOS: in the app of @bundle, as Windows' "Open with" asks, or
        /// each in the app macOS has for it. A VM that is off starts first, and the files open once
        /// someone is signed in. A file in a folder Windows shares with the VM opens where it lies;
        /// any other through a copy that vMac-M keeps in step with it (OpenMirrors.cs).
        /// </summary>
        public void OpenFiles(Vm vm, string bundle, string[] files)
        {
            if (bundle == "-" || string.IsNullOrWhiteSpace(bundle))
                bundle = null;
            if (files.Length == 0)
            {
                Launch(vm, bundle ?? throw new VMacException("Name the files to open, or an app's bundle ID."));
                return;
            }
            foreach (string f in files)
                if (!File.Exists(f) && !Directory.Exists(f))
                    throw new VMacException($"There is no file {f}.");
            VmSession s = SessionOf(vm);
            if (!vm.IsRunning || s == null || !s.AgentReady)
            {
                if (!pendingOpen.TryGetValue(vm.Name, out var waiting))
                    pendingOpen[vm.Name] = waiting = new List<(string, string[])>();
                waiting.Add((bundle, files));
                if (!vm.IsRunning)
                    StartVm(vm, "coherence");
                else
                    Notify($"{vm.DisplayName} opens {(files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + " files")} once someone is signed in to macOS.");
                return;
            }
            OpenNow(s, bundle, files);
        }

        void OpenNow(VmSession s, string bundle, string[] files)
        {
            var hello = s.Hello;
            long uid = hello?.Long("uid") ?? 0;
            string user = hello?.Str("user");
            if (uid <= 0 || string.IsNullOrEmpty(user))
                return;
            Vm vm = s.Vm;
            Task.Run(() =>
            {
                try
                {
                    MacPathMap map = null;
                    try
                    {
                        map = MacPathMap.For(vm);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException)
                    {
                        Log.Warn($"{vm.Name}: open: {e.Message}");
                    }
                    var there = new List<string>();
                    foreach (string f in files)
                    {
                        string mac = map?.ToMacShared(f);
                        if (mac == null)
                        {
                            if (!Transfer.Has(vm))
                                throw new VMacException($"{vm.DisplayName} opens files outside its shared folders from its next start: shut it down and start it again.");
                            mac = MirrorsOf(vm).Add(f);
                        }
                        there.Add(mac);
                    }
                    using (var qga = new QgaClient(vm, 15000))
                        qga.MustShell(OpenWith.OpenCommand(uid, user, bundle, there), "Opening " + (files.Length == 1 ? Path.GetFileName(files[0]) : "the files"), 60000);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException || e is System.Net.Sockets.SocketException)
                {
                    Notify(e.Message, ToolTipIcon.Warning);
                }
            });
        }

        /// <summary>The VMs for which the question below shows: one at a time for each.</summary>
        readonly HashSet<string> askingToOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// macOS asks for files of its own to open in Windows (WindowsOpen.cs): on the app's thread.
        /// The first time for a VM, the person says whether macOS may. The answer goes back to
        /// macOS, where vmac-open waits for it.
        /// </summary>
        void OpenInWindows(VmSession s, Dictionary<string, object> json)
        {
            Vm vm = s.Vm;
            string id = json.Str("id") ?? "";
            var items = new List<WindowsOpen.Item>();
            foreach (var f in (json.List("files") ?? new List<object>()).OfType<Dictionary<string, object>>())
                items.Add(new WindowsOpen.Item
                {
                    MacPath = f.Str("path") ?? "", Copy = f.Str("copy") ?? "", Folder = f.Bool("folder"), Direct = f.Bool("direct"), Downloaded = f.Bool("downloaded"),
                });
            if (id.Length == 0 || items.Count == 0)
                return;
            // ok with "done": the files are open. ok with places: where the agent puts the copies, before it asks again.
            void Answer(bool ok, string why = "", bool done = false, List<string> places = null) =>
                s.Send(AgentMessage.OpenedInWindows, new Dictionary<string, object>
                {
                    ["id"] = id, ["ok"] = ok, ["why"] = why, ["done"] = done, ["places"] = (places ?? new List<string>()).Cast<object>().ToList(),
                });
            // The agent's second word on a request: its copies are there.
            bool ready = json.Bool("ready");
            vm.Reload();
            if (!vm.Settings.OpenInWindows && ready)
            {
                Answer(false, "Opening files in Windows is off for this Mac. In Windows, the VM's Settings > Coherence turn it on.");
                return;
            }
            if (!vm.Settings.OpenInWindows)
            {
                if (!askingToOpen.Add(vm.Name))
                {
                    Answer(false, "Windows asks whether this Mac may open files there. Answer it in Windows, then open the file again.");
                    return;
                }
                DialogResult choice;
                try
                {
                    string what = items.Count == 1 ? WindowsOpen.NameOf(items[0].MacPath) : $"{items.Count} files";
                    // A window of the app's own, in front of the others: the question belongs to the person at this PC.
                    using (var front = new Form
                    {
                        TopMost = true, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Opacity = 0,
                        StartPosition = FormStartPosition.CenterScreen, Size = new Size(1, 1),
                    })
                    {
                        front.Show();
                        choice = MessageBox.Show(front,
                            $"{vm.DisplayName} wants to open {what} in a program of Windows.\n\n" +
                            "Allow this VM to open its files in Windows? Windows opens documents for it, and no programs or scripts. " +
                            "The VM's Settings > Coherence turn it off again.",
                            "vMac-M", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    }
                }
                finally
                {
                    askingToOpen.Remove(vm.Name);
                }
                if (choice != DialogResult.Yes)
                {
                    Answer(false, "Opening files in Windows is off for this Mac. In Windows, the VM's Settings > Coherence turn it on.");
                    return;
                }
                vm.Reload();
                vm.Settings.OpenInWindows = true;
                vm.Save();
            }
            bool choose = json.Bool("choose");
            Task.Run(() =>
            {
                try
                {
                    if (!ready)
                    {
                        List<string> places = WindowsOpen.Places(vm, items);
                        if (items.Any(i => !i.Direct))
                        {
                            Answer(true, places: places);
                            return;
                        }
                    }
                    WindowsOpen.Open(vm, items, choose);
                    Answer(true, done: true);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    Answer(false, e.Message);
                }
            });
        }

        /// <summary>The keeper of a VM's copies of opened files, watching them from its first use by this app.</summary>
        OpenMirrors MirrorsOf(Vm vm)
        {
            lock (mirrors)
            {
                if (!mirrors.TryGetValue(vm.Name, out OpenMirrors m))
                {
                    mirrors[vm.Name] = m = OpenMirrors.For(vm);
                    m.Note += text => Notify(text, ToolTipIcon.Warning);
                }
                m.Start();
                return m;
            }
        }

        void OpenApp(VmSession s, string bundle)
        {
            var hello = s.Hello;
            long uid = hello?.Long("uid") ?? 0;
            string user = hello?.Str("user");
            if (uid <= 0 || string.IsNullOrEmpty(user))
                return;
            Task.Run(() =>
            {
                try
                {
                    // A bundle ID such as com.apple.Safari, or the app's name as Finder shows it.
                    bool id = System.Text.RegularExpressions.Regex.IsMatch(bundle, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9_-]+)+$") &&
                              !bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase);
                    using (var qga = new QgaClient(s.Vm, 15000))
                        qga.MustShell($"launchctl asuser {uid} sudo -u {QgaClient.ShellQuote(user)} /usr/bin/open {(id ? "-b" : "-a")} {QgaClient.ShellQuote(bundle)}",
                            "Opening the app", 60000);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                {
                    Notify(e.Message, ToolTipIcon.Warning);
                }
            });
        }

        // ------------------------------------------------------------ sessions

        /// <summary>A VM runs: on the manager's thread, before its session starts, so that no event goes unheard.</summary>
        void OnAdded(VmSession s)
        {
            s.AgentConnected += x => Post(() => OnAgent(x));
            s.AgentLost += x => Post(() => OnAgentLost(x));
            s.Message += OnMessage;
            Post(() => Changed?.Invoke());
        }

        void OnRemoved(VmSession s)
        {
            if (coherence.TryGetValue(s.Vm.Name, out var c) && ReferenceEquals(c.Session, s))
            {
                c.Dispose();
                coherence.Remove(s.Vm.Name);
            }
            if (!coherence.Values.Any(x => x.Active))
            {
                hook?.Dispose();
                hook = null;
            }
            permissionsTold.Remove(s.Vm.Name);
            permissionsTold.Remove(s.Vm.Name + ":pictures");
            notifications.Forget(s.Vm);
            pendingOpen.Remove(s.Vm.Name);
            appOnly.Remove(s.Vm.Name);
            if (!s.Vm.IsRunning && leased.Remove(s.Vm.Name))
                AppLease.Release(s.Vm);
            // What macOS saved last in a copy of an opened file is carried back before nobody watches the copies.
            OpenMirrors kept;
            lock (mirrors)
            {
                if (mirrors.TryGetValue(s.Vm.Name, out kept))
                    mirrors.Remove(s.Vm.Name);
            }
            if (kept != null)
            {
                Task.Run(() =>
                {
                    try
                    {
                        kept.Sync(true);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Log.Warn($"{s.Vm.Name}: open files: {e.Message}");
                    }
                    kept.Dispose();
                });
            }
            Changed?.Invoke();
            if (!s.Vm.IsRunning)
                AfterStop(s.Vm);
        }

        void OnAgent(VmSession s)
        {
            if (wantedView.TryGetValue(s.Vm.Name, out string v) && v == "coherence")
                EnterCoherence(s);
            // Files a person opened while nobody was signed in, and copies macOS changed while this app was not running.
            if (pendingOpen.TryGetValue(s.Vm.Name, out var waiting))
            {
                pendingOpen.Remove(s.Vm.Name);
                foreach (var (bundle, files) in waiting)
                    OpenNow(s, bundle, files);
            }
            if (Transfer.Has(s.Vm) && Directory.Exists(OpenMirrors.FolderOf(s.Vm)))
                Task.Run(() => MirrorsOf(s.Vm));
            AskIcons(s);
            Changed?.Invoke();
        }

        void OnAgentLost(VmSession s)
        {
            // macOS signed out or restarts: its window shows what happens; Coherence comes back with the agent.
            if (coherence.TryGetValue(s.Vm.Name, out var c) && c.Active)
                c.Leave();
            notifications.Forget(s.Vm);
            Changed?.Invoke();
        }

        void OnMessage(VmSession s, AgentMessage type, Dictionary<string, object> json, byte[] data)
        {
            switch (type)
            {
                case AgentMessage.Windows:
                    Post(() =>
                    {
                        if (coherence.TryGetValue(s.Vm.Name, out var c) && ReferenceEquals(c.Session, s))
                            c.OnWindows(json);
                    });
                    break;
                case AgentMessage.Hello:
                case AgentMessage.WindowPictures:
                case AgentMessage.WindowsMoved:
                    Post(() =>
                    {
                        if (!coherence.TryGetValue(s.Vm.Name, out var c) || !ReferenceEquals(c.Session, s))
                            return;
                        if (type == AgentMessage.Hello)
                            c.OnAgent();
                        else if (type == AgentMessage.WindowsMoved)
                            c.OnMoved(json);
                        else
                            c.OnWindowPictures(json);
                    });
                    break;
                case AgentMessage.Icon:
                    Post(() =>
                    {
                        // An app's icon by its name is a notification's, or that of an app Windows offers under "Open with"; by its process, a window's.
                        if (!string.IsNullOrEmpty(json.Str("name")))
                        {
                            try
                            {
                                OpenWith.SetIcon(s.Vm, json.Str("name"), data);
                            }
                            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
                            {
                                Log.Warn($"{s.Vm.Name}: icon of {json.Str("name")}: {e.Message}");
                            }
                            notifications.OnIcon(s, json, data);
                        }
                        else if (coherence.TryGetValue(s.Vm.Name, out var c))
                        {
                            c.OnIcon(json, data);
                        }
                    });
                    break;
                case AgentMessage.Notifications:
                    Post(() => notifications.OnList(s, json));
                    break;
                case AgentMessage.Dropped:
                case AgentMessage.Dropping:
                case AgentMessage.Drag:
                case AgentMessage.Exported:
                    Post(() =>
                    {
                        if (!coherence.TryGetValue(s.Vm.Name, out var c) || !ReferenceEquals(c.Session, s))
                            return;
                        if (type == AgentMessage.Dropped)
                            c.OnDropped(json);
                        else if (type == AgentMessage.Dropping)
                            c.OnDropping(json);
                        else if (type == AgentMessage.Drag)
                            c.OnDrag(json);
                        else
                            c.OnExported(json);
                    });
                    break;
                case AgentMessage.Cursor:
                    Post(() =>
                    {
                        if (coherence.TryGetValue(s.Vm.Name, out var c))
                            c.OnCursor(json, data);
                    });
                    break;
                case AgentMessage.OpenInWindows:
                    Post(() => OpenInWindows(s, json));
                    break;
                case AgentMessage.Note:
                {
                    // What macOS's agent has to tell the person, as a file that both sides changed.
                    string note = json.Str("text") ?? "";
                    if (note.Length > 0)
                        Notify($"{s.Vm.DisplayName}: {note}", ToolTipIcon.Warning);
                    break;
                }
                case AgentMessage.Clipboard:
                    Post(() =>
                    {
                        try
                        {
                            clipboard.FromMacos(s, json, data);
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Runtime.InteropServices.ExternalException)
                        {
                            Log.Warn($"{s.Vm.Name}: clipboard: {e.Message}");
                        }
                    });
                    break;
                case AgentMessage.Log:
                    string text = json.Str("text") ?? "";
                    if (text.StartsWith("macOS does not let", StringComparison.Ordinal))
                        Notify($"{s.Vm.DisplayName}: {text}");
                    else if (text.Contains("larger than"))
                        // Once: copies of large files within macOS would bring it up each time.
                        NotifyOnce(s.Vm.Name + ":clipboard-size", $"{s.Vm.DisplayName}: {text}");
                    break;
            }
        }

        /// <summary>A VM stopped: its backup for File History, where it has one.</summary>
        void AfterStop(Vm vm)
        {
            vm.Reload();
            if (!vm.Settings.FileHistoryBackup || !backups.TryAdd(vm.Name, true))
                return;
            Task.Run(() =>
            {
                try
                {
                    // macOS's last writes reach the disk as QEMU ends.
                    Thread.Sleep(3000);
                    if (vm.IsRunning)
                        return;
                    Backups.Backup(vm, null, quitting.Token);
                    Notify($"{vm.DisplayName} is backed up{(Backups.FileHistoryOn ? "; File History keeps the backup" : "")}.");
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    Notify($"{vm.DisplayName} was not backed up: {e.Message}", ToolTipIcon.Warning);
                }
                finally
                {
                    backups.TryRemove(vm.Name, out _);
                    Post(() => Changed?.Invoke());
                }
            });
        }

        public bool BackingUp(Vm vm) => backups.ContainsKey(vm.Name);

        void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume)
                return;
            // macOS's clock stood still while Windows slept.
            foreach (VmSession s in Sessions.All)
                Task.Run(() => s.SyncTimeNow());
        }

        /// <summary>The VMs set to start as the person signs in, each after its delay.</summary>
        void Autostart()
        {
            if (autostarted)
                return;
            autostarted = true;
            foreach (Vm vm in Vm.All().Where(v => v.Settings.Autostart == "logon").OrderBy(v => v.Settings.StartupDelay))
            {
                Vm v = vm;
                var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, v.Settings.StartupDelay * 1000) };
                timer.Tick += (s, e) =>
                {
                    timer.Dispose();
                    try
                    {
                        if (!v.IsRunning)
                            StartVm(v, v.Settings.StartupView);
                    }
                    catch (VMacException ex)
                    {
                        Notify(ex.Message, ToolTipIcon.Warning);
                    }
                };
                timer.Start();
            }
        }

        // ------------------------------------------------------------- windows

        readonly Dictionary<string, VmSettingsForm> settingsForms = new Dictionary<string, VmSettingsForm>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A VM's settings, in a window of their own: one for each VM.</summary>
        public void ShowSettings(Vm vm)
        {
            if (!settingsForms.TryGetValue(vm.Name, out VmSettingsForm f) || f.IsDisposed)
            {
                f = new VmSettingsForm(this, vm);
                settingsForms[vm.Name] = f;
                f.FormClosed += (s, e) => settingsForms.Remove(vm.Name);
            }
            f.Show();
            f.Activate();
        }

        public void ShowControlCenter()
        {
            if (center == null || center.IsDisposed)
            {
                center = new ControlCenter(this);
                center.FormClosed += (s, e) => center = null;
            }
            center.Show();
            if (center.WindowState == FormWindowState.Minimized)
                center.WindowState = FormWindowState.Normal;
            center.Activate();
        }

        void BuildTrayMenu(ContextMenuStrip menu)
        {
            menu.Items.Clear();
            var open = new ToolStripMenuItem("vMac-M Control Center", null, (s, e) => ShowControlCenter()) { Font = new Font(menu.Font, FontStyle.Bold) };
            menu.Items.Add(open);
            menu.Items.Add(new ToolStripSeparator());
            List<Vm> vms;
            try
            {
                vms = Vm.All();
            }
            catch (VMacException)
            {
                vms = new List<Vm>();
            }
            foreach (Vm vm in vms)
            {
                Vm v = vm;
                bool running = v.IsRunning;
                var item = new ToolStripMenuItem(v.DisplayName + (running ? " (" + (InCoherence(v) ? "Coherence" : "running") + ")" : ""));
                if (running)
                {
                    item.DropDownItems.Add("Show in its window", null, (s, e) => Guard(() => SetView(v, "window")));
                    item.DropDownItems.Add("Coherence", null, (s, e) => Guard(() => SetView(v, "coherence")));
                    item.DropDownItems.Add(new ToolStripSeparator());
                    item.DropDownItems.Add("Shut down", null, (s, e) => Actions.Stop(this, v, false));
                    item.DropDownItems.Add("Restart", null, (s, e) => Guard(() => VmControl.Restart(v)));
                }
                else
                {
                    item.DropDownItems.Add("Start in its window", null, (s, e) => Guard(() => StartVm(v, "window")));
                    item.DropDownItems.Add("Start in Coherence", null, (s, e) => Guard(() => StartVm(v, "coherence")));
                    item.DropDownItems.Add("Start with no window", null, (s, e) => Guard(() => StartVm(v, "headless")));
                }
                item.DropDownItems.Add(new ToolStripSeparator());
                item.DropDownItems.Add("Settings...", null, (s, e) => Guard(() => ShowSettings(v)));
                menu.Items.Add(item);
            }
            if (vms.Count > 0)
                menu.Items.Add(new ToolStripSeparator());
            var tools = new ToolStripMenuItem("Tools");
            tools.DropDownItems.Add("Disk cleanup...", null, (s, e) => new CleanupForm(this).Show());
            tools.DropDownItems.Add("Free memory...", null, (s, e) => new MemoryForm(this).Show());
            tools.DropDownItems.Add("Download and convert media...", null, (s, e) => new MediaForm(this).Show());
            menu.Items.Add(tools);
            var autostart = new ToolStripMenuItem("Start with Windows") { Checked = Setup.Autostart };
            autostart.Click += (s, e) => Guard(() =>
            {
                Setup.SetAutostart(!Setup.Autostart);
                Refresh();
            });
            menu.Items.Add(autostart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit vMac-M", null, (s, e) => Quit());
        }

        public static void Guard(Action a)
        {
            try
            {
                a();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                Fail(e);
            }
        }

        public void Quit()
        {
            int running = Vm.All().Count(v => v.IsRunning);
            if (running > 0 && MessageBox.Show(
                    $"{running} VM{(running == 1 ? "" : "s")} run{(running == 1 ? "s" : "")} on without vMac-M: with no Coherence and no shared clipboard " +
                    "until vMac-M starts again. Quit vMac-M?", "vMac-M", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            QuitNow();
        }

        /// <summary>
        /// Quits with no question: VMs in Coherence show in their windows again, and run on; the
        /// app's next start takes their Coherence up again.
        /// </summary>
        void QuitNow()
        {
            foreach (CoherenceController c in coherence.Values)
                c.Dispose(resume: true);
            coherence.Clear();
            ExitThread();
        }

        bool disposed;

        protected override void Dispose(bool disposing)
        {
            // Application.Run's end disposes the context, and Program's using does again.
            if (disposing && !disposed)
            {
                disposed = true;
                quitting.Cancel();
                SystemEvents.PowerModeChanged -= OnPower;
                foreach (CoherenceController c in coherence.Values)
                    c.Dispose(resume: true);
                hook?.Dispose();
                Sessions.Dispose();
                notifications.Dispose();
                clipboard.Dispose();
                usb.Dispose();
                tray.Visible = false;
                tray.Dispose();
                Ui.Dispose();
                Log.Info("app quit");
            }
            base.Dispose(disposing);
        }
    }
}
