// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// The Coherence tab of a VM's settings: what Windows and macOS share while macOS's windows lie
    /// on the Windows desktop. The keyboard's shortcuts, macOS's notifications in Windows, drag and
    /// drop, and the Mac apps Windows offers under "Open with".
    /// </summary>
    sealed partial class VmSettingsForm
    {
        readonly ComboBox keymap = new ComboBox { Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ComboBox notifications = new ComboBox { Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox dragDrop = new CheckBox { Text = "Drag files and text between Windows and macOS's windows", AutoSize = true };
        readonly CheckBox windowSurfaces = new CheckBox { Text = "Show each macOS window from a picture of its own, with its shadow", AutoSize = true };
        readonly CheckBox openInWindows = new CheckBox { Text = "macOS opens its files in programs of Windows: Open in Windows, and vmac-open", AutoSize = true };
        readonly ListView offered = new ListView { View = View.Details, FullRowSelect = true, Width = 520, Height = 120, HideSelection = false, MultiSelect = false };

        Control Coherence()
        {
            var g = Grid(1);
            g.Controls.Add(Caption("Keyboard", true));
            keymap.Items.AddRange(new object[]
            {
                "Shortcuts of Windows: Ctrl+C copies, Ctrl+Z undoes, Alt+F4 closes",
                "Shortcuts of the Mac: the Windows key is Command",
            });
            g.Controls.Add(keymap);
            var shortcuts = new Button { Text = "Shortcuts...", AutoSize = true };
            shortcuts.Click += (s, e) =>
            {
                using (var f = new KeymapForm(host))
                    f.ShowDialog(this);
            };
            g.Controls.Add(shortcuts);
            g.Controls.Add(Note("With the shortcuts of Windows, vMac-M gives macOS the shortcut a Mac has for the same thing. Terminal apps keep " +
                                "Ctrl+C for ending a command; Ctrl+Shift+C and Ctrl+Shift+V copy and paste there, as in Windows Terminal."));

            g.Controls.Add(Caption("Windows", true));
            g.Controls.Add(windowSurfaces);
            g.Controls.Add(Note("In Coherence. No other window of macOS covers a part of it, and its corners and its shadow are macOS's own. macOS asks " +
                                "whether vMac-M Windows may record the screen: allow it in System Settings > Privacy & Security > Screen & System " +
                                "Audio Recording, and choose Allow where macOS asks once more. Until then, and with this off, each window is cut out of " +
                                "the picture of macOS's whole screen."));

            g.Controls.Add(Caption("Notifications", true));
            notifications.Items.AddRange(new object[]
            {
                "Show macOS's notifications in Windows while in Coherence",
                "Show macOS's notifications in Windows always",
                "Don't show macOS's notifications in Windows",
            });
            g.Controls.Add(notifications);
            g.Controls.Add(Note("They show in Windows' notification center under vMac-M, with the Mac app's name, icon and buttons. A click opens the " +
                                "notification in macOS."));

            g.Controls.Add(Caption("Drag and drop", true));
            g.Controls.Add(dragDrop);
            g.Controls.Add(Note("In Coherence. Files dropped on a Mac app arrive as copies, unless they lie in a folder shared with the VM. The first " +
                                "time, macOS asks whether vMac-M Agent may access files on a network volume: choose Allow."));

            g.Controls.Add(Caption("Files of macOS in Windows", true));
            g.Controls.Add(openInWindows);
            g.Controls.Add(Note("In macOS, choose Open in Windows under Open With in Finder, drop files on that app, or type vmac-open FILE in " +
                                "Terminal. Windows opens documents with its own programs, and no programs or scripts; what you save there " +
                                "comes back to the file."));

            g.Controls.Add(Caption("Mac apps in Windows' \"Open with\"", true));
            offered.Columns.Add("App", LogicalToDeviceUnits(160));
            offered.Columns.Add("Offered for", LogicalToDeviceUnits(260));
            offered.Columns.Add("Start menu", LogicalToDeviceUnits(80));
            g.Controls.Add(offered);
            var buttons = new FlowLayoutPanel { AutoSize = true };
            var add = new Button { Text = "Add...", AutoSize = true };
            var change = new Button { Text = "Change files...", AutoSize = true };
            var shortcut = new Button { Text = "Start menu shortcut", AutoSize = true };
            var remove = new Button { Text = "Remove", AutoSize = true };
            add.Click += (s, e) => AddOffer();
            change.Click += (s, e) => ChangeOffer();
            shortcut.Click += (s, e) => ToggleShortcut();
            offered.DoubleClick += (s, e) => ChangeOffer();
            remove.Click += (s, e) => RemoveOffer();
            buttons.Controls.AddRange(new Control[] { add, change, shortcut, remove });
            g.Controls.Add(buttons);
            g.Controls.Add(Note("Windows offers these apps for files of their kinds, each under its name with the VM's after it. A file in a shared " +
                                "folder opens where it lies. Of any other file, what the Mac app saves reaches the file of Windows too. " +
                                "An app with a shortcut is in the Start menu's folder vMac-M and opens alone, with nothing else of the VM on the " +
                                "desktop. Changes to this list take effect at once."));
            return g;
        }

        void LoadCoherence(VmSettings s)
        {
            keymap.SelectedIndex = string.Equals(s.Keymap, Keymap.Mac, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            notifications.SelectedIndex = s.Notifications == "always" ? 1 : s.Notifications == "off" ? 2 : 0;
            dragDrop.Checked = s.DragAndDrop;
            windowSurfaces.Checked = s.WindowSurfaces;
            openInWindows.Checked = s.OpenInWindows;
            bool template = vm.IsTemplate;
            foreach (Control c in new Control[] { offered })
                c.Enabled = !template;
            ShowOffers();
        }

        void SaveCoherence(VmSettings s)
        {
            s.Keymap = keymap.SelectedIndex == 1 ? Keymap.Mac : Keymap.Windows;
            s.Notifications = notifications.SelectedIndex == 1 ? "always" : notifications.SelectedIndex == 2 ? "off" : "coherence";
            s.DragAndDrop = dragDrop.Checked;
            s.WindowSurfaces = windowSurfaces.Checked;
            s.OpenInWindows = openInWindows.Checked;
        }

        void ShowOffers()
        {
            offered.Items.Clear();
            foreach (OpenWithEntry e in OpenWith.Registered(vm))
            {
                offered.Items.Add(new ListViewItem(new[]
                {
                    e.Name, e.Extensions.Count == 0 ? "every file, under \"Choose another app\"" : string.Join(" ", e.Extensions),
                    e.Shortcut ? "shortcut" : "",
                }) { Tag = e });
            }
        }

        void AddOffer()
        {
            if (vm.IsTemplate)
                return;
            try
            {
                using (var picker = new MacAppPicker(vm, OpenWith.Registered(vm).Select(x => x.Bundle)))
                {
                    if (picker.ShowDialog(this) != DialogResult.OK || picker.Chosen == null)
                        return;
                    string icon = Path.Combine(Paths.Cache, "icons", vm.Name, picker.Chosen.Bundle + ".ico");
                    OpenWith.Add(vm, picker.Chosen.Bundle, picker.Chosen.Name, picker.Extensions, File.Exists(icon) ? icon : null, picker.Shortcut);
                }
                ShowOffers();
                // macOS tells the app's icon where vMac-M has none yet.
                host.Refresh();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Gives the chosen app a shortcut in the Start menu, or takes it away.</summary>
        void ToggleShortcut()
        {
            if (offered.SelectedItems.Count == 0 || !(offered.SelectedItems[0].Tag is OpenWithEntry entry))
                return;
            try
            {
                string icon = Path.Combine(Paths.Cache, "icons", vm.Name, entry.Bundle + ".ico");
                OpenWith.Add(vm, entry.Bundle, entry.Name, entry.Extensions, File.Exists(icon) ? icon : null, !entry.Shortcut);
                ShowOffers();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void ChangeOffer()
        {
            if (offered.SelectedItems.Count == 0 || !(offered.SelectedItems[0].Tag is OpenWithEntry entry))
                return;
            string text = PromptForm.Ask(this, entry.Name, "The file name extensions Windows offers it for, such as: txt md rtf. None: every file.",
                string.Join(" ", entry.Extensions));
            if (text == null)
                return;
            try
            {
                OpenWith.Add(vm, entry.Bundle, entry.Name, text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries));
                ShowOffers();
                host.Refresh();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void RemoveOffer()
        {
            if (offered.SelectedItems.Count == 0 || !(offered.SelectedItems[0].Tag is OpenWithEntry entry))
                return;
            try
            {
                OpenWith.Remove(vm, entry.Bundle);
                ShowOffers();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    /// <summary>The apps of a VM's macOS, to choose one that Windows is to offer under "Open with", and the files to offer it for.</summary>
    sealed class MacAppPicker : AppForm
    {
        readonly Vm vm;
        readonly HashSet<string> taken;
        readonly TextBox filter = new TextBox { Width = 300 };
        readonly ListView list = new ListView { View = View.Details, FullRowSelect = true, Width = 560, Height = 300, HideSelection = false, MultiSelect = false };
        readonly TextBox extensions = new TextBox { Width = 560 };
        readonly Button ok = new Button { Text = "Add", DialogResult = DialogResult.OK, Enabled = false };
        readonly CheckBox shortcut = new CheckBox { Text = "A shortcut in the Start menu, which opens the app alone", AutoSize = true, Checked = true };
        List<MacApp> apps;

        public MacApp Chosen { get; private set; }
        public bool Shortcut => shortcut.Checked;
        public List<string> Extensions => OpenWith.Clean(extensions.Text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries));

        public MacAppPicker(Vm vm, IEnumerable<string> offeredAlready)
        {
            this.vm = vm;
            taken = new HashSet<string>(offeredAlready, StringComparer.OrdinalIgnoreCase);
            Text = "A Mac app for \"Open with\"";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(600, 550);
            var g = Grid(1);
            var top = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
            top.Controls.Add(new Label { Text = "Find", AutoSize = true, Margin = new Padding(3, 7, 6, 3) });
            top.Controls.Add(filter);
            var again = new Button { Text = "Read the apps again", AutoSize = true };
            top.Controls.Add(again);
            g.Controls.Add(top);
            list.Columns.Add("App", LogicalToDeviceUnits(190));
            list.Columns.Add("Opens", LogicalToDeviceUnits(340));
            g.Controls.Add(list);
            g.Controls.Add(Caption("File name extensions to offer it for"));
            g.Controls.Add(extensions);
            g.Controls.Add(Note("Those the app names for its documents, to change as you like. With none, Windows lists the app for every file " +
                                "under \"Choose another app\"."));
            g.Controls.Add(shortcut);
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            Controls.Add(g);
            Controls.Add(Buttons(cancel, ok));
            AcceptButton = ok;
            CancelButton = cancel;
            filter.TextChanged += (s, e) => Fill();
            again.Click += (s, e) => Read(true);
            list.SelectedIndexChanged += (s, e) =>
            {
                Chosen = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as MacApp : null;
                ok.Enabled = Chosen != null;
                if (Chosen != null)
                    extensions.Text = string.Join(" ", Chosen.Extensions);
            };
            list.DoubleClick += (s, e) =>
            {
                if (Chosen != null)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };
            Shown += (s, e) => Read(false);
        }

        /// <summary>The apps as vMac-M knows them; read from macOS where it knows none, or anew.</summary>
        void Read(bool anew)
        {
            apps = anew ? new List<MacApp>() : OpenWith.KnownApps(vm);
            if (apps.Count == 0)
            {
                if (!vm.IsRunning)
                {
                    MessageBox.Show(this, $"{vm.DisplayName} is off. vMac-M reads the apps of its macOS while it runs: start it, then come back here.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    apps = OpenWith.KnownApps(vm);
                }
                else
                {
                    try
                    {
                        ProgressForm.Run(this, "Reading the apps of " + vm.DisplayName, (progress, cancel) => apps = OpenWith.ReadApps(vm));
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                    {
                        MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        apps = OpenWith.KnownApps(vm);
                    }
                }
            }
            Fill();
        }

        void Fill()
        {
            string find = filter.Text.Trim();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (MacApp a in apps ?? new List<MacApp>())
            {
                if (taken.Contains(a.Bundle))
                    continue;
                if (find.Length > 0 && a.Name.IndexOf(find, StringComparison.OrdinalIgnoreCase) < 0 && a.Bundle.IndexOf(find, StringComparison.OrdinalIgnoreCase) < 0 &&
                    !a.Extensions.Any(x => x.Equals(find.TrimStart('.'), StringComparison.OrdinalIgnoreCase)))
                    continue;
                string opens = a.Extensions.Count > 0 ? string.Join(" ", a.Extensions) : a.Any ? "every file" : "";
                list.Items.Add(new ListViewItem(new[] { a.Name, opens }) { Tag = a });
            }
            list.EndUpdate();
            Chosen = null;
            ok.Enabled = false;
        }
    }

    /// <summary>The shortcuts of the "windows" keymap: vMac-M's rules, and a person's own, which come first.</summary>
    sealed class KeymapForm : AppForm
    {
        readonly AppHost host;
        readonly ListView list = new ListView { View = View.Details, FullRowSelect = true, Width = 640, Height = 360, HideSelection = false, MultiSelect = false };
        readonly Button remove = new Button { Text = "Remove", AutoSize = true, Enabled = false };

        public KeymapForm(AppHost host)
        {
            this.host = host;
            Text = "Shortcuts of Windows in macOS";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(680, 520);
            var g = Grid(1);
            g.Controls.Add(Note("With the shortcuts of Windows chosen, each shortcut here reaches macOS as the Mac's shortcut beside it, in Coherence. " +
                                "The first rule that fits is taken; your own rules come first."));
            list.Columns.Add("In Windows", LogicalToDeviceUnits(150));
            list.Columns.Add("In macOS", LogicalToDeviceUnits(150));
            list.Columns.Add("Where", LogicalToDeviceUnits(120));
            list.Columns.Add("For", LogicalToDeviceUnits(190));
            g.Controls.Add(list);
            var buttons = new FlowLayoutPanel { AutoSize = true };
            var add = new Button { Text = "Add a rule...", AutoSize = true };
            add.Click += (s, e) => Add();
            remove.Click += (s, e) => Remove();
            list.SelectedIndexChanged += (s, e) => remove.Enabled = list.SelectedItems.Count > 0 && (list.SelectedItems[0].Tag as KeyRule)?.Custom == true;
            buttons.Controls.AddRange(new Control[] { add, remove });
            g.Controls.Add(buttons);
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
            Controls.Add(g);
            Controls.Add(Buttons(close));
            CancelButton = close;
            Fill();
        }

        void Fill()
        {
            list.Items.Clear();
            List<KeyRule> rules;
            try
            {
                rules = Keymap.Rules(Keymap.Windows);
            }
            catch (VMacException e)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                rules = Keymap.BuiltIn();
            }
            foreach (KeyRule r in rules)
            {
                var item = new ListViewItem(new[]
                {
                    r.From.ToString(false), r.To == null ? "the same keys" : r.To.ToString(true),
                    r.App == null ? "every app" : r.App == Keymap.Terminals ? "terminal apps" : r.App, (r.Custom ? "(yours) " : "") + (r.Note ?? ""),
                }) { Tag = r };
                if (r.Custom)
                    item.Font = new Font(list.Font, FontStyle.Bold);
                list.Items.Add(item);
            }
            remove.Enabled = false;
        }

        void Add()
        {
            using (var f = new KeyRuleForm())
            {
                if (f.ShowDialog(this) != DialogResult.OK)
                    return;
                try
                {
                    List<KeyRule> own = Keymap.Custom();
                    own.RemoveAll(r => r.From.Equals(f.Rule.From) && string.Equals(r.App, f.Rule.App, StringComparison.OrdinalIgnoreCase));
                    own.Insert(0, f.Rule);
                    Keymap.SaveCustom(own);
                    host.Refresh();
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            Fill();
        }

        void Remove()
        {
            if (list.SelectedItems.Count == 0 || !(list.SelectedItems[0].Tag is KeyRule rule) || !rule.Custom)
                return;
            try
            {
                List<KeyRule> own = Keymap.Custom();
                own.RemoveAll(r => r.From.Equals(rule.From) && string.Equals(r.App, rule.App, StringComparison.OrdinalIgnoreCase));
                Keymap.SaveCustom(own);
                host.Refresh();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Fill();
        }
    }

    /// <summary>A rule of a person's own: a shortcut of Windows, what macOS gets for it, and where.</summary>
    sealed class KeyRuleForm : AppForm
    {
        readonly TextBox from = new TextBox { Width = 260 };
        readonly TextBox to = new TextBox { Width = 260 };
        readonly ComboBox where = new ComboBox { Width = 260 };
        readonly TextBox note = new TextBox { Width = 260 };

        public KeyRule Rule { get; private set; }

        public KeyRuleForm()
        {
            Text = "A shortcut of your own";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(470, 300);
            var g = Grid(2);
            void Row(string label, Control c)
            {
                g.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3) });
                g.Controls.Add(c);
            }
            Row("In Windows", from);
            Row("In macOS", to);
            where.Items.AddRange(new object[] { "Every app", "Terminal apps" });
            where.SelectedIndex = 0;
            Row("Where", where);
            Row("For", note);
            var hint = Note("Write shortcuts with their keys' names, such as Ctrl+Shift+Z and Cmd+Shift+Z. Leave \"In macOS\" empty for a shortcut that " +
                            "reaches macOS as its keys are. \"Where\" takes an app's bundle ID too, such as com.apple.Safari.");
            hint.MaximumSize = new Size(440, 0);
            var ok = new Button { Text = "OK" };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            ok.Click += (s, e) =>
            {
                try
                {
                    string app = where.SelectedIndex == 0 || where.Text.Trim().Length == 0 || where.Text == "Every app" ? null
                        : where.SelectedIndex == 1 || where.Text == "Terminal apps" ? Keymap.Terminals : where.Text.Trim();
                    var rule = new KeyRule
                    {
                        From = KeyChord.Parse(from.Text),
                        To = to.Text.Trim().Length == 0 ? null : KeyChord.Parse(to.Text),
                        App = app,
                        Note = note.Text.Trim(),
                        Custom = true,
                    };
                    if (rule.From.Key == Keymap.AnyKey || rule.From.Key == Keymap.Click)
                        throw new VMacException("A rule of your own names one key.");
                    Rule = rule;
                    DialogResult = DialogResult.OK;
                    Close();
                }
                catch (VMacException x)
                {
                    MessageBox.Show(this, x.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            var below = Grid(1);
            below.Controls.Add(hint);
            Controls.Add(below);
            Controls.Add(g);
            Controls.Add(Buttons(cancel, ok));
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
