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
        readonly UsbWatcher usb;
        readonly Dictionary<string, CoherenceController> coherence = new Dictionary<string, CoherenceController>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> wantedView = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> pendingLaunch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
            usb = new UsbWatcher(this);
            Sessions = new SessionManager(true, vm => !ServiceMark.IsSet(vm));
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
                c.UpdateMenuBar();
            Changed?.Invoke();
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
                        Launch(Vm.Get(r.Str("vm")), r.Str("bundle"));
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
            if (pendingLaunch.TryGetValue(s.Vm.Name, out string bundle))
            {
                pendingLaunch.Remove(s.Vm.Name);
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
                c.Leave();
                try
                {
                    c.Enter();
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
            // Accessibility alone: macOS offers Screen Recording only to apps, and the agent reads the titles through Accessibility.
            s.Send(AgentMessage.Permissions, new Dictionary<string, object> { ["request"] = new[] { "accessibility" } });
            Notify($"macOS asks in {vm.DisplayName}'s window: choose Open System Settings and switch vMac-M Agent on, then switch to Coherence again.");
        }

        /// <summary>Opens a macOS app, as its pinned taskbar button asks: the VM starts in Coherence first where it is off.</summary>
        public void Launch(Vm vm, string bundle)
        {
            if (string.IsNullOrWhiteSpace(bundle))
                throw new VMacException("Name the app's bundle ID, such as com.apple.Safari.");
            VmSession s = SessionOf(vm);
            if (!vm.IsRunning || s == null || !s.AgentReady || !InCoherence(vm))
            {
                pendingLaunch[vm.Name] = bundle;
                StartVm(vm, "coherence");
                return;
            }
            OpenApp(s, bundle);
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
                    using (var qga = new QgaClient(s.Vm, 15000))
                        qga.MustShell($"launchctl asuser {uid} sudo -u {QgaClient.ShellQuote(user)} /usr/bin/open -b {QgaClient.ShellQuote(bundle)}",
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
            Changed?.Invoke();
            if (!s.Vm.IsRunning)
                AfterStop(s.Vm);
        }

        void OnAgent(VmSession s)
        {
            if (wantedView.TryGetValue(s.Vm.Name, out string v) && v == "coherence")
                EnterCoherence(s);
            Changed?.Invoke();
        }

        void OnAgentLost(VmSession s)
        {
            // macOS signed out or restarts: its window shows what happens; Coherence comes back with the agent.
            if (coherence.TryGetValue(s.Vm.Name, out var c) && c.Active)
                c.Leave();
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
                case AgentMessage.Icon:
                    Post(() =>
                    {
                        if (coherence.TryGetValue(s.Vm.Name, out var c))
                            c.OnIcon(json, data);
                    });
                    break;
                case AgentMessage.Cursor:
                    Post(() =>
                    {
                        if (coherence.TryGetValue(s.Vm.Name, out var c))
                            c.OnCursor(json, data);
                    });
                    break;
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
