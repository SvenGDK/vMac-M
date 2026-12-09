// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Win32;

namespace VMacM.Usb
{
    /// <summary>
    /// What vMac-M's first connection to iPhones (iPhone.cmd) left on a PC, and its removal.
    ///
    /// That connection ran in a window of its own. For as long as the window was open it changed
    /// the iPhone's drivers in Windows: libusb0 as a filter above Apple's driver, Apple's own
    /// filter out, and other values for the configuration Windows selects. It wrote what it
    /// changed into a record (HKLM\SOFTWARE\Reims.WindowsIpad) and put everything back as its
    /// window closed. Where the window's end was not a clean one, the changes and the record
    /// stayed for its next start to undo, which never comes now: Recover undoes them. Its tools
    /// (PowerShell, Python, pyusb and libusb-win32, some 300 MB) lie in vMac-M's data folder.
    /// </summary>
    public static class OldIphoneTool
    {
        const string JournalKey = @"SOFTWARE\Reims.WindowsIpad";
        const string Control = @"SYSTEM\CurrentControlSet";
        static readonly string[] Settings = { "UpperFilters", "LowerFilters", "OriginalConfigurationValue", "AltConfigurationValue", "EnumeratorClass" };
        static readonly string[] Kinds = { "Absent", "Binary", "None", "DWord", "QWord", "String", "ExpandString", "MultiString" };

        /// <summary>The tools it downloaded.</summary>
        static string Folder => Path.Combine(Paths.Data, "iphone");

        /// <summary>A value of the registry as the record keeps it: its kind ("Absent" where there is none) and its data.</summary>
        internal sealed class Setting
        {
            public string Kind;
            public object Value;
        }

        /// <summary>The record of a driver session.</summary>
        internal sealed class Journal
        {
            /// <summary>"prepared": nothing changed yet. "device": the iPhone's values changed. "restored": they are back; the driver was still to go.</summary>
            public string Stage;
            /// <summary>The iPhone's instance ID.</summary>
            public string Id;
            /// <summary>The key of Apple's driver for it, below Control\Class.</summary>
            public string Driver;
            public string Cookie;
            public Dictionary<string, Setting> Original = new Dictionary<string, Setting>(StringComparer.Ordinal);
        }

        // ----------------------------------------------------------- what is left

        /// <summary>Whether its downloaded tools are still in vMac-M's data folder.</summary>
        public static bool LeftFiles => Directory.Exists(Folder);

        /// <summary>
        /// Whether it left what only an administrator can clear: its record, or its driver service
        /// with no device that uses it.
        /// </summary>
        public static bool LeftDrivers
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(JournalKey))
                        if (k != null)
                            return true;
                }
                catch (Exception e) when (e is SecurityException || e is UnauthorizedAccessException)
                {
                    return true; // there, and an administrator's to read
                }
                return AppleUsb.OldServiceUnused();
            }
        }

        /// <summary>Deletes the tools it downloaded. Says what it could not delete.</summary>
        public static string RemoveFiles()
        {
            if (!LeftFiles)
                return null;
            // The driver among them is the one iPhones still go through: its file stays, in its new place.
            AppleUsb.TakeDriver(Path.Combine(Folder, "libusb", "libusb-win32-bin-" + AppleUsb.DriverVersion, "bin", "amd64", "libusb0.sys"));
            try
            {
                Directory.Delete(Paths.Long(Folder), true);
                Log.Info("USB: the tools of the earlier iPhone connection are deleted");
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return $"{Folder} is not needed any longer and could not be deleted ({e.Message}). Delete it yourself.";
            }
        }

        // --------------------------------------------------------------- the record

        /// <summary>
        /// Reads a record, which PowerShell wrote as CLIXML: a table of the session's values, the
        /// original settings among them as a table of tables. Throws FormatException for anything else.
        /// </summary>
        internal static Journal Parse(string clixml)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Parse(clixml);
            }
            catch (System.Xml.XmlException e)
            {
                throw new FormatException(e.Message);
            }
            XElement first = doc.Root?.Elements().FirstOrDefault() ?? throw new FormatException("empty");
            if (!(Value(first, new Dictionary<string, object>()) is Dictionary<string, object> table))
                throw new FormatException("no table");
            var j = new Journal
            {
                Stage = table.Str("Stage"),
                Id = table.Str("Id"),
                Driver = table.Str("Driver"),
                Cookie = table.Str("Cookie"),
            };
            if (!(table.Get("Version") is long version) || version != 1 || !new[] { "prepared", "device", "restored" }.Contains(j.Stage) ||
                j.Id == null || !Regex.IsMatch(j.Id, @"\AUSB\\VID_05AC&PID_12A8\\[a-zA-Z0-9_&-]{1,160}\z") ||
                j.Driver == null || !Regex.IsMatch(j.Driver, @"\A\{88bae032-5a81-49f0-bc3d-a4ff138216d6\}\\[0-9]{4}\z") ||
                j.Cookie == null || !Regex.IsMatch(j.Cookie, @"\A[a-f0-9]{32}\z") ||
                !(table.Get("Original") is Dictionary<string, object> original) || original.Count != Settings.Length)
                throw new FormatException("unknown values");
            foreach (string name in Settings)
            {
                if (!(original.Get(name) is Dictionary<string, object> s) || !Kinds.Contains(s.Str("Kind")))
                    throw new FormatException("unknown setting " + name);
                object value = s.Get("Value");
                if (value is List<object> list)
                    value = list.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToArray();
                j.Original[name] = new Setting { Kind = s.Str("Kind"), Value = value };
            }
            return j;
        }

        /// <summary>One value of CLIXML: a string, a number, a truth value, bytes, nothing, a table (DCT) or a list (LST).</summary>
        static object Value(XElement e, Dictionary<string, object> seen)
        {
            switch (e.Name.LocalName)
            {
                case "S":
                    // PowerShell writes a character XML cannot carry as _xHHHH_.
                    return Regex.Replace(e.Value, "_x([0-9A-Fa-f]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
                case "I16":
                case "I32":
                case "I64":
                case "U16":
                case "U32":
                case "By":
                case "SB":
                    return long.Parse(e.Value, CultureInfo.InvariantCulture);
                case "B":
                    return e.Value == "true";
                case "BA":
                    return Convert.FromBase64String(e.Value);
                case "Nil":
                    return null;
                case "Ref":
                    return seen.TryGetValue((string)e.Attribute("RefId") ?? "", out object known) ? known : null;
                case "Obj":
                    object made = null;
                    XElement table = e.Elements().FirstOrDefault(x => x.Name.LocalName == "DCT");
                    XElement list = e.Elements().FirstOrDefault(x => x.Name.LocalName == "LST" || x.Name.LocalName == "IE" || x.Name.LocalName == "QUE" || x.Name.LocalName == "STK");
                    if (table != null)
                    {
                        var map = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (XElement entry in table.Elements())
                        {
                            XElement key = entry.Elements().FirstOrDefault(x => (string)x.Attribute("N") == "Key");
                            XElement value = entry.Elements().FirstOrDefault(x => (string)x.Attribute("N") == "Value");
                            if (key != null)
                                map[Convert.ToString(Value(key, seen), CultureInfo.InvariantCulture)] = value == null ? null : Value(value, seen);
                        }
                        made = map;
                    }
                    else if (list != null)
                        made = list.Elements().Select(x => Value(x, seen)).ToList();
                    if ((string)e.Attribute("RefId") is string id)
                        seen[id] = made;
                    return made;
                default:
                    return e.Value;
            }
        }

        // ------------------------------------------------------- the registry's values

        static string KeyOf(Journal j, string name) =>
            name == "EnumeratorClass" ? $@"{Control}\Control\Class\{j.Driver}"
            : name == "UpperFilters" || name == "LowerFilters" ? $@"{Control}\Enum\{j.Id}"
            : $@"{Control}\Enum\{j.Id}\Device Parameters";

        /// <summary>The value as it is now; null where its key is gone.</summary>
        static Setting Read(Journal j, string name)
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(KeyOf(j, name)))
            {
                if (k == null)
                    return null;
                if (!k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
                    return new Setting { Kind = "Absent" };
                return new Setting
                {
                    Kind = k.GetValueKind(name).ToString(),
                    Value = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames),
                };
            }
        }

        static string[] Parts(object value)
        {
            if (value == null)
                return new string[0];
            if (value is string[] strings)
                return strings;
            if (value is byte[] bytes)
                return bytes.Select(b => b.ToString(CultureInfo.InvariantCulture)).ToArray();
            return new[] { Convert.ToString(value, CultureInfo.InvariantCulture) };
        }

        static bool Same(Setting a, Setting b) =>
            a != null && b != null && a.Kind == b.Kind && (a.Kind == "Absent" || Parts(a.Value).SequenceEqual(Parts(b.Value), StringComparer.Ordinal));

        /// <summary>What the connection set a value to while its window was open: as it looked at the iPhone, and as it used it.</summary>
        static IEnumerable<Setting> Theirs(Journal j, string name)
        {
            switch (name)
            {
                case "UpperFilters":
                    yield return new Setting { Kind = "MultiString", Value = Parts(j.Original[name].Value).Concat(new[] { AppleUsb.Filter }).ToArray() };
                    break;
                case "LowerFilters":
                    string[] lower = Parts(j.Original[name].Value).Where(f => f != "AppleLowerFilter").ToArray();
                    yield return lower.Length > 0 ? new Setting { Kind = "MultiString", Value = lower } : new Setting { Kind = "Absent" };
                    break;
                case "OriginalConfigurationValue":
                    yield return new Setting { Kind = "DWord", Value = 2 };
                    yield return new Setting { Kind = "DWord", Value = 4 };
                    break;
                case "AltConfigurationValue":
                    yield return new Setting { Kind = "DWord", Value = 0 };
                    yield return new Setting { Kind = "DWord", Value = 2 };
                    break;
                case "EnumeratorClass":
                    yield return new Setting { Kind = "Binary", Value = new byte[] { 2, 0, 0 } };
                    break;
            }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Set_DevNode_Registry_PropertyW(uint node, uint property, byte[] buffer, int length, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

        /// <summary>Puts a value back as the record has it. False where Windows keeps another one.</summary>
        static bool Write(Journal j, string name, Setting to)
        {
            if (name == "UpperFilters" || name == "LowerFilters")
            {
                // A device's filters are Windows' to set; a device that is not plugged in keeps its values too (1).
                if (CM_Locate_DevNodeW(out uint node, j.Id, 1) == 0)
                {
                    byte[] data = to.Kind == "Absent" ? null : Encoding.Unicode.GetBytes(string.Join("\0", Parts(to.Value)) + "\0\0");
                    CM_Set_DevNode_Registry_PropertyW(node, name == "UpperFilters" ? 0x12u : 0x13u, data, data?.Length ?? 0, 0);
                }
                if (Same(Read(j, name), to))
                    return true;
            }
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(KeyOf(j, name), true))
                {
                    if (k == null)
                        return false;
                    if (to.Kind == "Absent")
                        k.DeleteValue(name, false);
                    else
                    {
                        var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), to.Kind);
                        object value = to.Value;
                        if (kind == RegistryValueKind.DWord)
                            value = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                        else if (kind == RegistryValueKind.QWord)
                            value = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                        k.SetValue(name, value, kind);
                    }
                }
            }
            catch (Exception e) when (e is SecurityException || e is UnauthorizedAccessException || e is IOException || e is ArgumentException)
            {
                return false;
            }
            return Same(Read(j, name), to);
        }

        // ------------------------------------------------------------------ recovery

        /// <summary>
        /// Elevated: undoes what a session of the connection left. The iPhone of the record gets its
        /// values back where they are still the connection's, and starts anew with them; the driver
        /// service goes where no device uses it; the record goes. An iPhone that has other drivers
        /// by now (one a VM takes) keeps them: Windows gives it its own drivers and values again as
        /// it is given back to Windows.
        /// </summary>
        public static void Recover()
        {
            string saved = null;
            bool known = false;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(JournalKey))
            {
                known = k != null;
                saved = k?.GetValue("Session") as string;
            }
            if (saved != null)
            {
                Journal j;
                try
                {
                    j = Parse(saved);
                }
                catch (FormatException e)
                {
                    // Its values are unknown: nothing is changed by guesses. Windows itself restores an iPhone's
                    // drivers as the device is removed in the Device Manager and plugged in again.
                    Log.Warn($"USB: the record of the earlier iPhone connection is not readable ({e.Message}); it stays as it is");
                    return;
                }
                if (j.Stage == "device")
                    Restore(j);
            }
            AppleUsb.RemoveServiceIfUnused();
            if (known)
            {
                Registry.LocalMachine.DeleteSubKeyTree(JournalKey, false);
                Log.Info("USB: the record of the earlier iPhone connection is cleared");
            }
        }

        static void Restore(Journal j)
        {
            bool sameDriver;
            using (RegistryKey device = Registry.LocalMachine.OpenSubKey($@"{Control}\Enum\{j.Id}"))
            {
                if (device == null)
                {
                    Log.Info("USB: Windows does not know the iPhone of the earlier connection any longer; nothing to put back");
                    return;
                }
                if (!string.Equals(device.GetValue("Service") as string, "usbccgp", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Info("USB: the iPhone of the earlier connection has other drivers now; Windows restores its own as it is given back");
                    return;
                }
                sameDriver = string.Equals(device.GetValue("Driver") as string, j.Driver, StringComparison.OrdinalIgnoreCase);
            }
            var restored = new List<string>();
            var kept = new List<string>();
            foreach (string name in Settings)
            {
                // A driver key of its own time: Windows gave the iPhone another one since.
                if (name == "EnumeratorClass" && !sameDriver)
                    continue;
                Setting original = j.Original[name], actual = Read(j, name);
                if (actual == null || Same(actual, original))
                    continue;
                // Apple's filter sets this one itself: 2 while Apple's software for phones runs, 0 while not.
                if (name == "OriginalConfigurationValue" && actual.Kind == "DWord" && (Parts(actual.Value)[0] == "0" || Parts(actual.Value)[0] == "2"))
                    continue;
                // Another value than the connection's own: changed since, and not its to undo.
                if (!Theirs(j, name).Any(t => Same(actual, t)) || !Write(j, name, original))
                    kept.Add(name);
                else
                    restored.Add(name);
            }
            if (restored.Count > 0)
            {
                Restart(j.Id);
                Log.Info($"USB: the iPhone of the earlier connection has its own {string.Join(", ", restored)} again");
            }
            if (kept.Count > 0)
                Log.Warn($"USB: {string.Join(", ", kept)} of the iPhone of the earlier connection changed since; left as it is");
        }

        /// <summary>Has Windows start a device anew, with the drivers its values name now.</summary>
        static void Restart(string instanceId)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return; // not plugged in: it starts with its values as it comes
            Run.Program(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), new[] { "/restart-device", instanceId }, timeout: TimeSpan.FromSeconds(30));
            for (int i = 0; i < 48; i++)
            {
                if (CM_Locate_DevNodeW(out node, instanceId, 0) != 0 ||
                    CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == 0 && (status & 0x8) != 0 && problem == 0)
                    return;
                Thread.Sleep(250);
            }
        }
    }
}
