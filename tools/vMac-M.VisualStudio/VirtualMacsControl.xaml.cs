// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace VMacM.VisualStudio
{
    /// <summary>A VM in the Virtual Macs window, as vmacmctl list shows it.</summary>
    public sealed class VmRow : INotifyPropertyChanged
    {
        string display, state, cpus, memory, disk, tools;

        public VmRow(string name) { Name = name; }

        public string Name { get; }
        public string Display { get => display; set => Set(ref display, value); }
        public string Cpus { get => cpus; set => Set(ref cpus, value); }
        public string Memory { get => memory; set => Set(ref memory, value); }
        public string Disk { get => disk; set => Set(ref disk, value); }
        public string Tools { get => tools; set => Set(ref tools, value); }

        /// <summary>running, paused, stopped, template, or what QEMU said</summary>
        public string State
        {
            get => state;
            set
            {
                if (Set(ref state, value))
                {
                    Changed(nameof(StateText));
                    Changed(nameof(Icon));
                }
            }
        }

        public bool IsRunning => State == "running";
        public bool IsPaused => State == "paused";
        public bool IsOn => State != "stopped" && State != "template";
        public bool IsOff => State == "stopped";

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case "running": return "Running";
                    case "paused": return "Paused";
                    case "stopped": return "Off";
                    case "template": return "Template";
                    default: return string.IsNullOrEmpty(State) ? "" : char.ToUpperInvariant(State[0]) + State.Substring(1);
                }
            }
        }

        public ImageMoniker Icon
        {
            get
            {
                switch (State)
                {
                    case "running": return KnownMonikers.VirtualMachineOK;
                    case "paused": return KnownMonikers.StatusPaused;
                    case "template": return KnownMonikers.VirtualMachineLibrary;
                    case "stopped": return KnownMonikers.VirtualMachineStopped;
                    default: return KnownMonikers.VirtualMachine;
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        bool Set(ref string field, string value, [CallerMemberName] string name = null)
        {
            if (field == value)
                return false;
            field = value;
            Changed(name);
            return true;
        }

        void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// vMac-M's VMs in a tool window of Visual Studio: start, pause, shut down and restart them, show
    /// them in their window or in Coherence, take and restore snapshots, and open their settings.
    /// </summary>
    public partial class VirtualMacsControl : UserControl
    {
        public ObservableCollection<VmRow> Rows { get; } = new ObservableCollection<VmRow>();

        readonly DispatcherTimer timer;
        bool refreshing;
        // Actions running now, by VM: the buttons wait for them.
        readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public VirtualMacsControl()
        {
            InitializeComponent();
            DataContext = this;
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (s, e) => Refresh();
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible)
                {
                    Refresh();
                    timer.Start();
                }
                else
                    timer.Stop();
            };
            Loaded += (s, e) => ThemeImages();
            VSColorTheme.ThemeChanged += e => ThemeImages();
            UpdateButtons();
        }

        /// <summary>Icons drawn for the window's background, light or dark.</summary>
        void ThemeImages()
        {
            System.Drawing.Color c = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
            ImageThemingUtilities.SetImageBackgroundColor(this, Color.FromArgb(c.A, c.R, c.G, c.B));
        }

        VmRow Selected => List.SelectedItem as VmRow;

        // ------------------------------------------------------------------ the list

        public void Refresh()
        {
            if (refreshing)
                return;
            if (Vmac.Vmacmctl == null)
            {
                ShowEmpty(Vmac.NotInstalled);
                return;
            }
            refreshing = true;
            Task.Run(async () =>
            {
                List<Dictionary<string, object>> vms = null;
                string error = null;
                try
                {
                    vms = Vmac.List(await Vmac.JsonAsync(new[] { "list", "-a", "-j", "-o", "name,status,display,cpus,memory,disk,tools" }).ConfigureAwait(false))
                        .Select(Vmac.Obj).ToList();
                }
                catch (Exception e) when (e is InvalidOperationException || e is ArgumentException || e is System.ComponentModel.Win32Exception)
                {
                    error = e.Message;
                }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                refreshing = false;
                if (vms == null)
                {
                    ShowEmpty("vMac-M did not list its VMs: " + error);
                    return;
                }
                Apply(vms);
            }).FileAndForget("vMacM/VirtualMacs/Refresh");
        }

        void Apply(List<Dictionary<string, object>> vms)
        {
            var names = new HashSet<string>(vms.Select(v => v.Str("name")), StringComparer.OrdinalIgnoreCase);
            foreach (VmRow gone in Rows.Where(r => !names.Contains(r.Name)).ToList())
                Rows.Remove(gone);
            int index = 0;
            foreach (var v in vms.OrderBy(v => v.Str("display") ?? v.Str("name"), StringComparer.CurrentCultureIgnoreCase))
            {
                string name = v.Str("name");
                VmRow row = Rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
                if (row == null)
                {
                    row = new VmRow(name);
                    Rows.Insert(Math.Min(index, Rows.Count), row);
                }
                else if (Rows.IndexOf(row) != index && index < Rows.Count)
                    Rows.Move(Rows.IndexOf(row), index);
                row.Display = string.IsNullOrEmpty(v.Str("display")) ? name : v.Str("display");
                row.State = v.Str("status");
                row.Cpus = v.Str("cpus");
                row.Memory = v.Str("memory");
                row.Disk = v.Str("disk");
                row.Tools = string.IsNullOrEmpty(v.Str("tools")) ? "none" : v.Str("tools");
                index++;
            }
            if (Rows.Count == 0)
                ShowEmpty("There is no virtual Mac yet. Make one with New virtual Mac (+).");
            else
                Empty.Visibility = Visibility.Collapsed;
            if (Selected == null && Rows.Count > 0)
                List.SelectedIndex = 0;
            UpdateButtons();
        }

        void ShowEmpty(string text)
        {
            Rows.Clear();
            Empty.Text = text;
            Empty.Visibility = Visibility.Visible;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            VmRow r = Selected;
            bool free = r != null && !busy.Contains(r.Name);
            StartButton.IsEnabled = free && (r.IsOff || r.IsPaused);
            PauseButton.IsEnabled = free && r.IsRunning;
            StopButton.IsEnabled = free && r.IsOn;
            RestartButton.IsEnabled = free && r.IsRunning;
            WindowButton.IsEnabled = free && r.IsOn;
            CoherenceButton.IsEnabled = free && r.IsRunning;
            SnapshotButton.IsEnabled = free && r.IsOff;
            SettingsButton.IsEnabled = r != null;
        }

        void Say(string text, bool error = false)
        {
            Status.Text = text;
            Status.Foreground = error
                ? (Brush)FindResource(EnvironmentColors.ToolWindowValidationErrorTextBrushKey)
                : (Brush)FindResource(EnvironmentColors.ToolWindowTextBrushKey);
            Status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ------------------------------------------------------------------ actions

        /// <summary>Runs vmacmctl for a VM; the VM's buttons wait for it, and the window says how it ended.</summary>
        void Act(VmRow r, string doing, params string[] args)
        {
            if (r == null || busy.Contains(r.Name))
                return;
            busy.Add(r.Name);
            UpdateButtons();
            Say($"{r.Display}: {doing}...");
            VMacMPackage.Instance?.Say($"> vmacmctl {Vmac.Quote(args)}");
            Task.Run(async () =>
            {
                VmacmctlResult result = null;
                string error = null;
                try
                {
                    result = await Vmac.RunAsync(args, default, line => VMacMPackage.Instance?.Say(line)).ConfigureAwait(false);
                }
                catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                {
                    error = e.Message;
                }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                busy.Remove(r.Name);
                if (error != null || !result.Ok)
                    Say($"{r.Display}: {error ?? result.Message}", true);
                else
                    Say(LastLine(result.Output));
                Refresh();
                UpdateButtons();
            }).FileAndForget("vMacM/VirtualMacs/Act");
        }

        static string LastLine(string text) =>
            (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";

        static bool Confirm(string text) =>
            VsShellUtilities.ShowMessageBox(VMacMPackage.Instance, text, "vMac-M", Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_QUERY,
                Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_OKCANCEL,
                Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND) == 1;

        void Start(VmRow r, string view = null)
        {
            if (r == null)
                return;
            if (r.IsPaused)
                Act(r, "running on", "resume", r.Name);
            else if (view == null)
                Act(r, "starting", "start", r.Name);
            else
                Act(r, "starting", "start", r.Name, "--view", view);
        }

        void OnStart(object sender, RoutedEventArgs e) => Start(Selected);
        void OnPause(object sender, RoutedEventArgs e) => Act(Selected, "pausing", "pause", Selected?.Name);
        void OnStop(object sender, RoutedEventArgs e) => Act(Selected, "shutting down", "stop", Selected?.Name);
        void OnRestart(object sender, RoutedEventArgs e) => Act(Selected, "restarting", "restart", Selected?.Name);
        void OnWindow(object sender, RoutedEventArgs e) => Show(Selected, "window");
        void OnCoherence(object sender, RoutedEventArgs e) => Show(Selected, "coherence");
        void OnRefresh(object sender, RoutedEventArgs e) => Refresh();
        void OnNew(object sender, RoutedEventArgs e) => App("new");
        void OnControlCenter(object sender, RoutedEventArgs e) => App();

        void Show(VmRow r, string view)
        {
            if (r == null)
                return;
            if (r.IsPaused)
            {
                Say($"{r.Display} is paused: let it run on first.", true);
                return;
            }
            Act(r, view == "coherence" ? "switching to Coherence" : "showing its window", view, r.Name);
        }

        void OnSnapshot(object sender, RoutedEventArgs e)
        {
            VmRow r = Selected;
            if (r == null)
                return;
            string name = "Snapshot " + DateTime.Now.ToString("yyyy-MM-dd HH.mm");
            Act(r, "taking a snapshot", "snapshot", r.Name, "-n", name);
        }

        void OnSettings(object sender, RoutedEventArgs e)
        {
            if (Selected != null)
                App("settings", Selected.Name);
        }

        void App(params string[] args)
        {
            try
            {
                Vmac.StartApp(args);
            }
            catch (InvalidOperationException ex)
            {
                Say(ex.Message, true);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Say(ex.Message, true);
            }
        }

        void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

        void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // A double click on a row, not on the column headers or the empty space below them
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) != null)
                Activate(Selected);
        }

        /// <summary>What a double click or Enter does: starts a VM that is off or paused, shows one that runs.</summary>
        void Activate(VmRow r)
        {
            if (r == null || busy.Contains(r.Name))
                return;
            if (r.IsOff || r.IsPaused)
                Start(r);
            else if (r.IsRunning)
                Show(r, "window");
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5)
            {
                Refresh();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Selected != null)
            {
                Activate(Selected);
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------ the menu of a VM

        void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            VmRow r = Selected;
            Menu.Items.Clear();
            if (r == null)
            {
                e.Handled = true;
                return;
            }
            bool free = !busy.Contains(r.Name);
            Item("Start", r.IsOff && free, () => Start(r), KnownMonikers.Run);
            Item("Start with No Window", r.IsOff && free, () => Start(r, "headless"));
            Item("Run On", r.IsPaused && free, () => Start(r));
            Item("Pause", r.IsRunning && free, () => Act(r, "pausing", "pause", r.Name), KnownMonikers.Pause);
            Menu.Items.Add(new Separator());
            Item("Show in Its Window", r.IsRunning && free, () => Show(r, "window"), KnownMonikers.NewWindow);
            Item("Show in Coherence", r.IsRunning && free, () => Show(r, "coherence"), KnownMonikers.Application);
            Menu.Items.Add(new Separator());
            Item("Shut Down", r.IsOn && free, () => Act(r, "shutting down", "stop", r.Name), KnownMonikers.Stop);
            Item("Restart", r.IsRunning && free, () => Act(r, "restarting", "restart", r.Name), KnownMonikers.Restart);
            Item("Turn Off", r.IsOn && free, () =>
            {
                if (Confirm($"Turn {r.Display} off at once, as a power cut does? What macOS has not saved is lost."))
                    Act(r, "turning off", "stop", r.Name, "--kill");
            });
            Item("Reset", r.IsRunning && free, () =>
            {
                if (Confirm($"Reset {r.Display}, as the reset button of a PC does? What macOS has not saved is lost."))
                    Act(r, "resetting", "reset", r.Name);
            });
            Menu.Items.Add(new Separator());
            var snapshots = new MenuItem { Header = "Snapshots", IsEnabled = r.IsOff && free };
            snapshots.Items.Add(new MenuItem { Header = "(listing...)", IsEnabled = false });
            Menu.Items.Add(snapshots);
            if (snapshots.IsEnabled)
                FillSnapshots(r, snapshots);
            Item("Install vMac-M's Tools Again", r.IsRunning && free, () => Act(r, "installing vMac-M's tools", "installtools", r.Name));
            Item("Back Up Now", r.IsOff && free, () => Act(r, "backing up", "backup", r.Name));
            Menu.Items.Add(new Separator());
            Item("Settings...", true, () => App("settings", r.Name), KnownMonikers.Settings);
        }

        void Item(string header, bool enabled, Action run, ImageMoniker? icon = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (icon.HasValue)
                item.Icon = new CrispImage { Moniker = icon.Value, Width = 16, Height = 16 };
            item.Click += (s, e) => run();
            Menu.Items.Add(item);
        }

        void FillSnapshots(VmRow r, MenuItem menu)
        {
            Task.Run(async () =>
            {
                List<Dictionary<string, object>> list = null;
                try
                {
                    list = Vmac.List(await Vmac.JsonAsync(new[] { "snapshot-list", r.Name, "-j" }).ConfigureAwait(false)).Select(Vmac.Obj).ToList();
                }
                catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
                {
                }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                menu.Items.Clear();
                var take = new MenuItem { Header = "Take a Snapshot", Icon = new CrispImage { Moniker = KnownMonikers.TakeSnapshot, Width = 16, Height = 16 } };
                take.Click += (s, e) => OnSnapshot(s, e);
                menu.Items.Add(take);
                if (list == null || list.Count == 0)
                    return;
                menu.Items.Add(new Separator());
                foreach (var snap in list)
                {
                    string id = snap.Str("id");
                    string label = $"{snap.Str("name")} ({(snap.Str("created") ?? "").Replace('T', ' ')})";
                    var one = new MenuItem { Header = label };
                    var back = new MenuItem { Header = "Go Back to It..." };
                    back.Click += (s, e) =>
                    {
                        if (Confirm($"Take {r.Display} back to {label}? What changed since is gone."))
                            Act(r, "going back to the snapshot", "snapshot-switch", r.Name, "-i", id);
                    };
                    var delete = new MenuItem { Header = "Delete..." };
                    delete.Click += (s, e) =>
                    {
                        if (Confirm($"Delete the snapshot {label} of {r.Display}? It cannot be undone."))
                            Act(r, "deleting the snapshot", "snapshot-delete", r.Name, "-i", id);
                    };
                    one.Items.Add(back);
                    one.Items.Add(delete);
                    menu.Items.Add(one);
                }
            }).FileAndForget("vMacM/VirtualMacs/Snapshots");
        }
    }
}
