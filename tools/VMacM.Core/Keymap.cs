// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace VMacM
{
    /// <summary>
    /// A key with the modifier keys held: "Ctrl+Shift+Z" on Windows' side of a rule, "Cmd+Shift+Z"
    /// on macOS's. The key is one of Windows' virtual keys, so a rule names the key by what it
    /// types ("Z"), not by where it lies: on a German keyboard, Z is the key right of T.
    /// </summary>
    public sealed class KeyChord
    {
        /// <summary>Ctrl on Windows' side, Control on macOS's.</summary>
        public bool Control;
        /// <summary>Alt on Windows' side, Option on macOS's.</summary>
        public bool Alt;
        public bool Shift;
        /// <summary>The Windows key on Windows' side, Command on macOS's.</summary>
        public bool Command;
        /// <summary>Windows' virtual key; <see cref="Keymap.AnyKey"/> for any key that types, <see cref="Keymap.Click"/> for the mouse button.</summary>
        public int Key;

        public bool SameModifiers(KeyChord o) => Control == o.Control && Alt == o.Alt && Shift == o.Shift && Command == o.Command;

        public override bool Equals(object obj) => obj is KeyChord o && SameModifiers(o) && Key == o.Key;

        public override int GetHashCode() => Key * 16 + (Control ? 1 : 0) + (Alt ? 2 : 0) + (Shift ? 4 : 0) + (Command ? 8 : 0);

        /// <summary>The chord in words: with Windows' names of the modifier keys, or macOS's.</summary>
        public string ToString(bool mac)
        {
            var parts = new List<string>();
            if (Control)
                parts.Add(mac ? "Control" : "Ctrl");
            if (Alt)
                parts.Add(mac ? "Option" : "Alt");
            if (Shift)
                parts.Add("Shift");
            if (Command)
                parts.Add(mac ? "Cmd" : "Win");
            parts.Add(Keymap.KeyName(Key));
            return string.Join("+", parts);
        }

        public override string ToString() => ToString(false);

        /// <summary>
        /// Reads "Ctrl+Shift+Z": either side's names of the modifier keys are taken (Ctrl or Control,
        /// Alt or Option, Win, Cmd or Command), in any order, the key last.
        /// </summary>
        public static KeyChord Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new VMacException("A shortcut names a key, such as Ctrl+Y.");
            var chord = new KeyChord();
            // "Ctrl++" is Ctrl with the plus key.
            string t = text.Trim();
            var words = new List<string>();
            int start = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == '+' && i > start)
                {
                    words.Add(t.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            words.Add(t.Substring(start).Trim());
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i];
                bool last = i == words.Count - 1;
                switch (w.ToLowerInvariant())
                {
                    case "ctrl": case "control": case "strg":
                        if (!last) { chord.Control = true; continue; }
                        break;
                    case "alt": case "option": case "opt":
                        if (!last) { chord.Alt = true; continue; }
                        break;
                    case "shift":
                        if (!last) { chord.Shift = true; continue; }
                        break;
                    case "win": case "windows": case "cmd": case "command":
                        if (!last) { chord.Command = true; continue; }
                        break;
                }
                if (!last)
                    throw new VMacException($"\"{text}\" is no shortcut: {w} is no modifier key. Those are Ctrl, Alt, Shift and Win, or Control, Option, Shift and Cmd in macOS.");
                if (w.Length == 0)
                    throw new VMacException($"\"{text}\" names no key: a shortcut ends with one, such as Ctrl+Y.");
                chord.Key = Keymap.KeyOf(w);
                if (chord.Key == 0)
                    throw new VMacException($"\"{text}\" is no shortcut: there is no key {w}. Keys are letters, digits, F1 to F12, and names such as Left, Home, Delete, Enter, Tab and Space.");
            }
            return chord;
        }
    }

    /// <summary>One rule of a keymap: what a shortcut of Windows is in macOS.</summary>
    public sealed class KeyRule
    {
        public KeyChord From;
        /// <summary>The shortcut macOS gets; null: the keys go to macOS as they are.</summary>
        public KeyChord To;
        /// <summary>The app's bundle ID where the rule is one app's alone, <see cref="Keymap.Terminals"/> for the terminal apps; null: every app.</summary>
        public string App;
        /// <summary>What the rule is for, as the list of shortcuts shows it.</summary>
        public string Note;
        /// <summary>Whether the rule is one the person made, from keymap.json.</summary>
        public bool Custom;

        public bool AppliesTo(string bundle)
        {
            if (App == null)
                return true;
            if (App == Keymap.Terminals)
                return Keymap.IsTerminal(bundle);
            return string.Equals(App, bundle, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The keymap of Coherence: with the "windows" keymap, Windows' shortcuts do in macOS's windows
    /// what they do in Windows' (Ctrl+C copies, Home goes to the start of the line, Alt+F4 quits);
    /// with "mac", every key goes to macOS as it is. A person's own rules, in keymap.json of the data
    /// folder, come before vMac-M's.
    /// </summary>
    public static class Keymap
    {
        public const string Windows = "windows";
        public const string Mac = "mac";
        public static readonly string[] Names = { Windows, Mac };

        /// <summary>In a rule's From: any key that types a character, and Enter. Its To has the same key.</summary>
        public const int AnyKey = -1;
        /// <summary>The left mouse button.</summary>
        public const int Click = -2;
        /// <summary>A rule's App for the terminal apps of macOS, where Ctrl+C must stay Ctrl+C.</summary>
        public const string Terminals = "terminals";

        static readonly HashSet<string> TerminalApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "com.apple.Terminal", "com.googlecode.iterm2", "dev.warp.Warp-Stable", "net.kovidgoyal.kitty", "com.github.wez.wezterm",
            "org.alacritty", "io.alacritty", "co.zeit.hyper", "com.mitchellh.ghostty", "org.tabby", "com.termius-dmg.mac",
        };

        public static bool IsTerminal(string bundle) => bundle != null && TerminalApps.Contains(bundle);

        public static string File => Path.Combine(Paths.Data, "keymap.json");

        // ------------------------------------------------------------------ keys by name

        static readonly Dictionary<string, int> NamedKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Backspace"] = 0x08, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Return"] = 0x0D, ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Space"] = 0x20,
            ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["End"] = 0x23, ["Home"] = 0x24, ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27,
            ["Down"] = 0x28, ["PrintScreen"] = 0x2C, ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Del"] = 0x2E,
            ["Plus"] = 0xBB, ["Comma"] = 0xBC, ["Minus"] = 0xBD, ["Period"] = 0xBE,
            ["Any"] = AnyKey, ["Click"] = Click,
        };

        /// <summary>Windows' virtual key of a key's name; 0 where there is none.</summary>
        public static int KeyOf(string name)
        {
            if (NamedKeys.TryGetValue(name, out int vk))
                return vk;
            if (name.Length == 1)
            {
                char c = char.ToUpperInvariant(name[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                    return c;
                switch (c)
                {
                    case '+': return 0xBB;
                    case ',': return 0xBC;
                    case '-': return 0xBD;
                    case '.': return 0xBE;
                }
            }
            if (name.Length >= 2 && (name[0] == 'F' || name[0] == 'f') && int.TryParse(name.Substring(1), out int f) && f >= 1 && f <= 12)
                return 0x6F + f;
            return 0;
        }

        public static string KeyName(int vk)
        {
            if (vk == AnyKey)
                return "Any";
            if (vk == Click)
                return "Click";
            if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9'))
                return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x7B)
                return "F" + (vk - 0x6F);
            foreach (var kv in NamedKeys)
                if (kv.Value == vk && kv.Key != "Return" && kv.Key != "Escape" && kv.Key != "Del")
                    return kv.Key;
            return "key " + vk;
        }

        /// <summary>Whether a key types a character, or is Enter: what <see cref="AnyKey"/> stands for.</summary>
        public static bool Types(int vk) =>
            (vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9') || vk == 0x0D ||
            (vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xDF) || vk == 0xE2 ||
            vk == 0x6B || vk == 0x6D || vk == 0x60; // the number pad's plus, minus and 0, as Ctrl with them zooms

        // ------------------------------------------------------------------ the keys macOS gets

        /// <summary>QEMU's numbers (PC scan codes, 0x80 more for the extended ones) of the keys rules name that type nothing.</summary>
        static readonly Dictionary<int, int> FixedKeys = new Dictionary<int, int>
        {
            [0x08] = 0x0E, [0x09] = 0x0F, [0x0D] = 0x1C, [0x1B] = 0x01, [0x20] = 0x39,
            [0x21] = 0xC9, [0x22] = 0xD1, [0x23] = 0xCF, [0x24] = 0xC7, [0x25] = 0xCB, [0x26] = 0xC8, [0x27] = 0xCD, [0x28] = 0xD0,
            [0x2C] = 0xB7, [0x2D] = 0xD2, [0x2E] = 0xD3,
            [0x70] = 0x3B, [0x71] = 0x3C, [0x72] = 0x3D, [0x73] = 0x3E, [0x74] = 0x3F, [0x75] = 0x40, [0x76] = 0x41, [0x77] = 0x42,
            [0x78] = 0x43, [0x79] = 0x44, [0x7A] = 0x57, [0x7B] = 0x58,
        };

        public const int LeftControl = 0x1D, RightControl = 0x9D, LeftShift = 0x2A, RightShift = 0x36, LeftAlt = 0x38, RightAlt = 0xB8,
            LeftCommand = 0xDB, RightCommand = 0xDC;

        [DllImport("user32.dll")]
        static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);

        [DllImport("user32.dll")]
        static extern IntPtr GetKeyboardLayout(uint thread);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);

        /// <summary>
        /// QEMU's number of the key that types what virtual key @vk types, on the keyboard layout
        /// of the window in front: macOS is taken to have the same layout. 0 where the layout has
        /// no such key.
        /// </summary>
        public static int QnumOf(int vk)
        {
            if (FixedKeys.TryGetValue(vk, out int q))
                return q;
            IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero));
            uint scan = MapVirtualKeyEx((uint)vk, 0 /* MAPVK_VK_TO_VSC */, layout);
            return scan == 0 || scan > 0x7F ? 0 : (int)scan;
        }

        // ------------------------------------------------------------------ the rules

        static KeyRule Rule(string from, string to, string note, string app = null) => new KeyRule
        {
            From = KeyChord.Parse(from), To = to == null ? null : KeyChord.Parse(to), Note = note, App = app,
        };

        /// <summary>
        /// vMac-M's rules of the "windows" keymap, the first that fits a shortcut taken. Terminal apps
        /// come first: there Ctrl+C ends a command, so only what Windows Terminal does with Ctrl+Shift
        /// is passed on as macOS's shortcut, and every other key goes as it is.
        /// </summary>
        public static List<KeyRule> BuiltIn()
        {
            var r = new List<KeyRule>
            {
                Rule("Ctrl+Shift+C", "Cmd+C", "Copy, in a terminal", Terminals),
                Rule("Ctrl+Shift+V", "Cmd+V", "Paste, in a terminal", Terminals),
                Rule("Ctrl+Shift+F", "Cmd+F", "Find, in a terminal", Terminals),
                Rule("Ctrl+Shift+T", "Cmd+T", "New tab, in a terminal", Terminals),
                Rule("Ctrl+Shift+N", "Cmd+N", "New window, in a terminal", Terminals),
                Rule("Ctrl+Shift+W", "Cmd+W", "Close the tab, in a terminal", Terminals),
                Rule("Ctrl+Insert", "Cmd+C", "Copy, in a terminal", Terminals),
                Rule("Shift+Insert", "Cmd+V", "Paste, in a terminal", Terminals),
                Rule("Alt+F4", "Cmd+Q", "Quit the app", Terminals),
                Rule("Ctrl+Any", null, "A terminal's own keys, such as Ctrl+C", Terminals),
                Rule("Ctrl+Shift+Any", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+Alt+Any", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+Click", null, "A terminal's own click", Terminals),
                Rule("Ctrl+Left", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+Right", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+Backspace", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+Delete", null, "A terminal's own keys", Terminals),
                Rule("Home", null, "A terminal's own keys", Terminals),
                Rule("End", null, "A terminal's own keys", Terminals),
                Rule("Shift+Home", null, "A terminal's own keys", Terminals),
                Rule("Shift+End", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+Home", null, "A terminal's own keys", Terminals),
                Rule("Ctrl+End", null, "A terminal's own keys", Terminals),

                Rule("F2", "Enter", "Rename, in Finder", "com.apple.finder"),
                Rule("Delete", "Cmd+Backspace", "Move to the Trash, in Finder", "com.apple.finder"),
                Rule("Shift+Delete", "Cmd+Option+Backspace", "Delete at once, in Finder", "com.apple.finder"),
                Rule("Alt+Enter", "Cmd+I", "Get Info, in Finder", "com.apple.finder"),
                Rule("Alt+Up", "Cmd+Up", "The folder above, in Finder", "com.apple.finder"),
                Rule("Alt+Left", "Cmd+Left", "Back"),
                Rule("Alt+Right", "Cmd+Right", "Forward"),

                Rule("Alt+F4", "Cmd+Q", "Quit the app"),
                Rule("Ctrl+F4", "Cmd+W", "Close the window or tab"),
                Rule("Ctrl+Y", "Cmd+Shift+Z", "Redo"),
                Rule("F5", "Cmd+R", "Reload"),
                Rule("F11", "Control+Cmd+F", "Full screen"),
                Rule("PrintScreen", "Cmd+Shift+3", "A picture of the screen"),
                Rule("Alt+PrintScreen", "Cmd+Shift+4", "A picture of a part of the screen"),
                Rule("Ctrl+Shift+Esc", "Cmd+Option+Esc", "Force Quit"),

                Rule("Ctrl+Left", "Option+Left", "A word to the left"),
                Rule("Ctrl+Right", "Option+Right", "A word to the right"),
                Rule("Ctrl+Shift+Left", "Option+Shift+Left", "Select a word to the left"),
                Rule("Ctrl+Shift+Right", "Option+Shift+Right", "Select a word to the right"),
                Rule("Ctrl+Up", "Option+Up", "The paragraph's start"),
                Rule("Ctrl+Down", "Option+Down", "The paragraph's end"),
                Rule("Ctrl+Backspace", "Option+Backspace", "Delete the word to the left"),
                Rule("Ctrl+Delete", "Option+Delete", "Delete the word to the right"),
                Rule("Home", "Cmd+Left", "The line's start"),
                Rule("End", "Cmd+Right", "The line's end"),
                Rule("Shift+Home", "Cmd+Shift+Left", "Select to the line's start"),
                Rule("Shift+End", "Cmd+Shift+Right", "Select to the line's end"),
                Rule("Ctrl+Home", "Cmd+Up", "The text's start"),
                Rule("Ctrl+End", "Cmd+Down", "The text's end"),
                Rule("Ctrl+Shift+Home", "Cmd+Shift+Up", "Select to the text's start"),
                Rule("Ctrl+Shift+End", "Cmd+Shift+Down", "Select to the text's end"),
                Rule("Ctrl+Insert", "Cmd+C", "Copy"),
                Rule("Shift+Insert", "Cmd+V", "Paste"),
                Rule("Shift+Delete", "Cmd+X", "Cut"),

                // macOS's own: the next tab of a window, and the input menu.
                Rule("Ctrl+Tab", null, "The next tab"),
                Rule("Ctrl+Shift+Tab", null, "The tab before"),
                Rule("Ctrl+Space", null, "macOS's own"),

                Rule("Ctrl+Click", "Cmd+Click", "Select one more item"),
                Rule("Ctrl+Shift+Click", "Cmd+Shift+Click", "Select one more item"),
                Rule("Ctrl+Any", "Cmd+Any", "Windows' shortcuts with Ctrl: copy, paste, save, find and the rest"),
                Rule("Ctrl+Shift+Any", "Cmd+Shift+Any", "Windows' shortcuts with Ctrl and Shift"),
                Rule("Ctrl+Alt+Any", "Cmd+Option+Any", "Windows' shortcuts with Ctrl and Alt"),
                Rule("Ctrl+Alt+Shift+Any", "Cmd+Option+Shift+Any", "Windows' shortcuts with Ctrl, Alt and Shift"),
            };
            return r;
        }

        /// <summary>A person's own rules, from keymap.json: none where the file is not there.</summary>
        public static List<KeyRule> Custom()
        {
            var list = new List<KeyRule>();
            if (!System.IO.File.Exists(File))
                return list;
            Dictionary<string, object> d;
            try
            {
                d = Json.Parse(System.IO.File.ReadAllText(File));
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException || e is UnauthorizedAccessException)
            {
                throw new VMacException($"{File} can't be read: {e.Message}");
            }
            foreach (var o in (d.List("rules") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                string to = o.Str("to");
                list.Add(new KeyRule
                {
                    From = KeyChord.Parse(o.Str("from")),
                    To = string.IsNullOrWhiteSpace(to) ? null : KeyChord.Parse(to),
                    App = string.IsNullOrWhiteSpace(o.Str("app")) ? null : o.Str("app").Trim(),
                    Note = o.Str("note") ?? "",
                    Custom = true,
                });
            }
            return list;
        }

        /// <summary>Writes a person's own rules to keymap.json; with none, the file goes.</summary>
        public static void SaveCustom(IEnumerable<KeyRule> rules)
        {
            var list = rules.Select(r => (object)new Dictionary<string, object>
            {
                ["from"] = r.From.ToString(false),
                ["to"] = r.To == null ? "" : r.To.ToString(true),
                ["app"] = r.App ?? "",
                ["note"] = r.Note ?? "",
            }).ToList();
            if (list.Count == 0)
            {
                if (System.IO.File.Exists(File))
                    System.IO.File.Delete(File);
                return;
            }
            Json.Save(File, new Dictionary<string, object> { ["rules"] = list });
        }

        /// <summary>The rules of keymap @name, a person's own first; none for "mac".</summary>
        public static List<KeyRule> Rules(string name)
        {
            if (!string.Equals(name, Windows, StringComparison.OrdinalIgnoreCase))
                return new List<KeyRule>();
            var rules = Custom();
            rules.AddRange(BuiltIn());
            return rules;
        }

        /// <summary>The rule for a shortcut in the app in front; null where no rule names it.</summary>
        public static KeyRule Find(List<KeyRule> rules, KeyChord pressed, string bundle)
        {
            foreach (KeyRule r in rules)
            {
                if (!r.From.SameModifiers(pressed) || !r.AppliesTo(bundle))
                    continue;
                if (r.From.Key == pressed.Key || (r.From.Key == AnyKey && Types(pressed.Key)))
                    return r;
            }
            return null;
        }
    }

    /// <summary>
    /// Turns the keys a person presses into the keys macOS gets, by a keymap's rules. Windows' Ctrl
    /// is held back until the next key says what it is for: with C, macOS gets Command and C, and
    /// never sees Control; with Tab, it gets Control and Tab. A key that a rule turns into another
    /// shortcut has macOS's modifier keys set for that shortcut while it is down, and as the person
    /// holds them once it is up.
    /// </summary>
    public sealed class KeyTranslator
    {
        /// <summary>A key event for macOS: QEMU's number of the key, and whether it goes down.</summary>
        public struct Out
        {
            public int Qnum;
            public bool Down;
            public Out(int qnum, bool down)
            {
                Qnum = qnum;
                Down = down;
            }
        }

        List<KeyRule> rules = new List<KeyRule>();
        // The modifier keys the person holds, by QEMU's numbers, and those macOS holds.
        readonly HashSet<int> held = new HashSet<int>();
        readonly HashSet<int> guest = new HashSet<int>();
        // The other keys that are down: what macOS got for each, and whether a rule turned it.
        readonly Dictionary<int, int> keys = new Dictionary<int, int>();
        readonly HashSet<int> turned = new HashSet<int>();
        // Windows' Ctrl is down and macOS has not been told: no key said yet what it is for.
        bool controlWaits;
        // A key or a click came while Ctrl was down: Ctrl was not pressed for itself.
        bool controlUsed;
        // macOS's modifier keys while a rule's shortcut is down, and after it while the same keys are held: null, as the person holds them.
        HashSet<int> shortcut;
        bool clickTurned;

        public void SetRules(List<KeyRule> list) => rules = list ?? new List<KeyRule>();

        public bool HasRules => rules.Count > 0;

        static bool IsModifier(int qnum) =>
            qnum == Keymap.LeftControl || qnum == Keymap.RightControl || qnum == Keymap.LeftShift || qnum == Keymap.RightShift ||
            qnum == Keymap.LeftAlt || qnum == Keymap.RightAlt || qnum == Keymap.LeftCommand || qnum == Keymap.RightCommand;

        static bool IsControl(int qnum) => qnum == Keymap.LeftControl || qnum == Keymap.RightControl;

        KeyChord Pressed(int vk) => new KeyChord
        {
            Control = held.Contains(Keymap.LeftControl) || held.Contains(Keymap.RightControl),
            // The right Alt key is AltGr on many keyboards, which types characters: no shortcut's Alt.
            Alt = held.Contains(Keymap.LeftAlt),
            Shift = held.Contains(Keymap.LeftShift) || held.Contains(Keymap.RightShift),
            Command = held.Contains(Keymap.LeftCommand) || held.Contains(Keymap.RightCommand),
            Key = vk,
        };

        static HashSet<int> ModifiersOf(KeyChord c)
        {
            var set = new HashSet<int>();
            if (c.Control)
                set.Add(Keymap.LeftControl);
            if (c.Alt)
                set.Add(Keymap.LeftAlt);
            if (c.Shift)
                set.Add(Keymap.LeftShift);
            if (c.Command)
                set.Add(Keymap.LeftCommand);
            return set;
        }

        /// <summary>The modifier keys macOS is to hold now.</summary>
        HashSet<int> Wanted()
        {
            if (shortcut != null)
                return shortcut;
            var set = new HashSet<int>(held);
            if (controlWaits)
            {
                set.Remove(Keymap.LeftControl);
                set.Remove(Keymap.RightControl);
            }
            return set;
        }

        void Settle(List<Out> o)
        {
            HashSet<int> wanted = Wanted();
            // A shortcut's Shift is Shift whichever of the two the person holds: no key goes up to press its twin.
            foreach (int q in guest.ToList())
            {
                if (wanted.Contains(q) || (shortcut != null && wanted.Contains(Twin(q)) && !guest.Contains(Twin(q)) && held.Contains(q)))
                    continue;
                guest.Remove(q);
                o.Add(new Out(q, false));
            }
            foreach (int q in wanted)
            {
                if (guest.Contains(q) || (shortcut != null && guest.Contains(Twin(q))))
                    continue;
                guest.Add(q);
                o.Add(new Out(q, true));
            }
        }

        static int Twin(int q)
        {
            switch (q)
            {
                case Keymap.LeftControl: return Keymap.RightControl;
                case Keymap.RightControl: return Keymap.LeftControl;
                case Keymap.LeftShift: return Keymap.RightShift;
                case Keymap.RightShift: return Keymap.LeftShift;
                case Keymap.LeftAlt: return Keymap.RightAlt;
                case Keymap.RightAlt: return Keymap.LeftAlt;
                case Keymap.LeftCommand: return Keymap.RightCommand;
                default: return Keymap.LeftCommand;
            }
        }

        /// <summary>
        /// A key went down or up: @qnum is QEMU's number of it, @vk Windows' virtual key, @bundle the
        /// app in front in macOS. Returns the key events macOS gets for it, in their order.
        /// </summary>
        public List<Out> Key(int qnum, int vk, bool down, string bundle)
        {
            var o = new List<Out>();
            if (IsModifier(qnum))
            {
                if (down)
                {
                    if (!held.Add(qnum))
                        return o; // Windows' repeat of a held key
                    if (IsControl(qnum) && rules.Count > 0 && shortcut == null)
                    {
                        controlWaits = true;
                        controlUsed = false;
                    }
                }
                else
                {
                    if (!held.Remove(qnum))
                        return o;
                    if (IsControl(qnum) && controlWaits && !held.Contains(Twin(qnum)))
                    {
                        // Ctrl alone, pressed and let go: macOS gets the same.
                        controlWaits = false;
                        if (turned.Count == 0 && !controlUsed)
                        {
                            o.Add(new Out(qnum, true));
                            o.Add(new Out(qnum, false));
                        }
                    }
                }
                // A shortcut's modifier keys stay while its key is down; then macOS's follow the person's again.
                if (shortcut != null && turned.Count == 0 && !clickTurned)
                    shortcut = null;
                Settle(o);
                return o;
            }
            if (down)
            {
                if (keys.ContainsKey(qnum))
                    return o; // Windows' repeat: macOS repeats a held key by itself
                controlUsed = true;
                KeyRule rule = rules.Count > 0 ? Keymap.Find(rules, Pressed(vk), bundle) : null;
                int send = qnum;
                if (rule?.To != null)
                {
                    int target = rule.To.Key == Keymap.AnyKey ? qnum : Keymap.QnumOf(rule.To.Key);
                    if (target != 0)
                    {
                        send = target;
                        shortcut = ModifiersOf(rule.To);
                        turned.Add(qnum);
                    }
                    else
                        rule = null;
                }
                if (rule?.To == null)
                {
                    // The key goes as it is, with the modifier keys the person holds: Ctrl too now. A
                    // shortcut still held ends first, or its modifier keys would be this key's.
                    foreach (int other in turned.ToList())
                    {
                        o.Add(new Out(keys[other], false));
                        keys.Remove(other);
                    }
                    turned.Clear();
                    controlWaits = false;
                    if (!clickTurned)
                        shortcut = null;
                }
                Settle(o);
                keys[qnum] = send;
                o.Add(new Out(send, true));
                return o;
            }
            if (!keys.TryGetValue(qnum, out int sent))
                return o;
            keys.Remove(qnum);
            o.Add(new Out(sent, false));
            if (turned.Remove(qnum) && turned.Count == 0 && !clickTurned)
            {
                // The shortcut is over. While the person still holds Ctrl, the next key says anew what it is for.
                shortcut = null;
                controlWaits = rules.Count > 0 && (held.Contains(Keymap.LeftControl) || held.Contains(Keymap.RightControl));
                Settle(o);
            }
            return o;
        }

        /// <summary>
        /// The left mouse button goes down or up, in the app @bundle: returns the key events macOS
        /// gets before the button's own event, so that Ctrl with a click selects one more item, as
        /// Command with a click does in macOS.
        /// </summary>
        public List<Out> Button(bool down, string bundle)
        {
            var o = new List<Out>();
            if (down)
            {
                controlUsed = true;
                KeyRule rule = rules.Count > 0 ? Keymap.Find(rules, Pressed(Keymap.Click), bundle) : null;
                if (rule?.To != null)
                {
                    shortcut = ModifiersOf(rule.To);
                    clickTurned = true;
                }
                else
                {
                    controlWaits = false;
                    if (turned.Count == 0)
                        shortcut = null;
                }
                Settle(o);
                return o;
            }
            if (clickTurned)
            {
                clickTurned = false;
                if (turned.Count == 0)
                {
                    shortcut = null;
                    controlWaits = rules.Count > 0 && (held.Contains(Keymap.LeftControl) || held.Contains(Keymap.RightControl));
                }
            }
            return o;
        }

        /// <summary>
        /// What macOS gets after the button's own up event: its modifier keys as the person holds
        /// them again.
        /// </summary>
        public List<Out> AfterButton()
        {
            var o = new List<Out>();
            Settle(o);
            return o;
        }

        /// <summary>Every key is let go: the keyboard went to another window. Returns the up events macOS gets.</summary>
        public List<Out> ReleaseAll()
        {
            var o = new List<Out>();
            foreach (int sent in keys.Values)
                o.Add(new Out(sent, false));
            foreach (int q in guest)
                o.Add(new Out(q, false));
            keys.Clear();
            turned.Clear();
            guest.Clear();
            held.Clear();
            shortcut = null;
            controlWaits = false;
            controlUsed = false;
            clickTurned = false;
            return o;
        }
    }
}
