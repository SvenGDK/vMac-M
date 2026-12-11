// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace VMacM
{
    /// <summary>
    /// What Install.cmd sets up on Windows for vMac-M's programs, and takes away again: vmacmctl
    /// and vmacmsrvctl on the PATH, their Tab completion, the app's shortcut and its start at sign-in,
    /// and, where the developer tools are on, vMac-M in Visual Studio (VisualStudioSetup).
    /// </summary>
    public static class Setup
    {
        const string BeginPrefix = "# >>> vMac-M:";
        const string Begin = BeginPrefix + " Tab completion for vmacmctl and vmacmsrvctl >>>";
        const string End = "# <<< vMac-M <<<";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string CompletionScript => Path.Combine(Paths.Bin, "completion.ps1");
        static string ClinkFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "clink");
        static string ClinkScript => Path.Combine(ClinkFolder, "vmac-m.lua");
        public static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "vMac-M.lnk");

        /// <summary>The PowerShell profiles of this user: Windows PowerShell's and PowerShell 7's, for every host.</summary>
        static IEnumerable<string> Profiles()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            yield return Path.Combine(docs, "WindowsPowerShell", "profile.ps1");
            yield return Path.Combine(docs, "PowerShell", "profile.ps1");
        }

        public static List<string> Install(bool autostart = true, Action<string> status = null)
        {
            var notes = new List<string>();
            ClearOldIphoneTool(notes, status);
            AddToPath();
            WriteCompletionScripts();
            foreach (string profile in Profiles())
                AddToProfile(profile);
            if (Directory.Exists(ClinkFolder))
                notes.Add("Clink completes vmacmctl in the Command Prompt.");
            if (!WindowsPowerShellRunsProfiles())
                notes.Add("Windows PowerShell runs no scripts on this PC, so it completes vmacmctl only once you allow them: " +
                          "Set-ExecutionPolicy RemoteSigned CurrentUser. PowerShell 7 completes it as it is.");
            if (File.Exists(AppLink.AppExe))
            {
                Shortcuts.Make(StartMenuShortcut, AppLink.AppExe, "", AppLink.AppExe, "The Control Center of vMac-M's VMs");
                RegisterNotifications();
                SetAutostart(autostart);
                // Shortcuts of VMs that an earlier vMac-M made start the VMs through the app now.
                foreach (Vm vm in Vm.All())
                    Shortcuts.Refresh(vm);
                // The Mac apps Windows offers under "Open with" follow this vMac-M's folder and its new programs.
                OpenWith.Refresh();
            }
            // The developer tools, where they are on: projects of the Mac and vMac-M's extension of
            // Visual Studio find vMac-M through its registration, which follows the folder of this vMac-M.
            DeveloperTools.Decide();
            if (DeveloperTools.On)
            {
                VisualStudioSetup.Register();
                status?.Invoke("Putting vMac-M's extensions into Visual Studio, Visual Studio Code and the JetBrains IDEs");
                notes.AddRange(VisualStudioSetup.Install());
                notes.AddRange(VisualStudioCodeSetup.Install());
                notes.AddRange(JetBrainsSetup.Install());
            }
            // The distributions of WSL that have vmacmctl and vmacmsrvctl get this vMac-M's, where it moved or is newer.
            notes.AddRange(WslSetup.Refresh());
            if (WslSetup.Hint() is string wsl)
                notes.Add(wsl);
            Log.Info("set up: PATH, Tab completion, PowerShell module, shortcut" + (DeveloperTools.On ? ", the editors' extensions" : ""));
            return notes;
        }

        /// <summary>
        /// iPhones are USB devices of a VM like any other now. What vMac-M's first connection to them
        /// (iPhone.cmd) left goes: the tools it downloaded, and its driver setup in Windows, which
        /// Windows asks administrator rights for, once. Declined, that part goes the next time an
        /// iPhone is connected to a VM or given back to Windows.
        /// </summary>
        static void ClearOldIphoneTool(List<string> notes, Action<string> status)
        {
            if (Usb.OldIphoneTool.RemoveFiles() is string kept)
                notes.Add(kept);
            if (!Usb.OldIphoneTool.LeftDrivers)
                return;
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            if (g.OldIphoneToolAsked)
                return;
            g.OldIphoneToolAsked = true;
            Json.Save(Paths.Settings, g);
            status?.Invoke("Removing the driver setup of the earlier iPhone connection from Windows (Windows asks for administrator rights)");
            try
            {
                Elevation.Srvctl("usb-helper", "cleanup");
                notes.Add("iPhones connect like other USB devices now: the VM's USB devices list them. The driver setup of the earlier connection is removed.");
            }
            catch (VMacException e)
            {
                notes.Add("The earlier iPhone connection left its driver setup in Windows, and it stays for now: " + e.Message +
                          " It goes the next time an iPhone is connected to a VM or given back to Windows.");
            }
        }

        // ---------------------------------------------------------------- notifications

        /// <summary>
        /// The ID Windows knows vMac-M by for its notifications, macOS's among them (the app's
        /// Notifications.cs). Windows shows a notification of a desktop program only under an ID it
        /// finds here, with the name and icon to show it under.
        /// </summary>
        public const string NotificationId = "SvenGDK.vMac-M";
        const string NotificationKey = @"Software\Classes\AppUserModelId\" + NotificationId;

        /// <summary>The picture of vMac-M's icon, which Windows shows beside its notifications.</summary>
        public static string NotificationIcon => Path.Combine(Paths.Bin, "vmac-m.png");

        static void RegisterNotifications()
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(NotificationKey))
            {
                key.SetValue("DisplayName", "vMac-M");
                if (File.Exists(NotificationIcon))
                    key.SetValue("IconUri", NotificationIcon);
                else
                    key.DeleteValue("IconUri", false);
            }
        }

        /// <summary>Whether Windows knows vMac-M for its notifications: set up, and not removed since.</summary>
        public static bool NotificationsRegistered
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(NotificationKey))
                    return key != null;
            }
        }

        /// <summary>Takes all of it away again; says what did not go.</summary>
        public static List<string> Uninstall()
        {
            RemoveFromPath();
            foreach (string profile in Profiles())
                RemoveFromProfile(profile);
            foreach (string f in new[] { ClinkScript, StartMenuShortcut })
                if (File.Exists(f))
                    File.Delete(f);
            SetAutostart(false);
            Registry.CurrentUser.DeleteSubKeyTree(NotificationKey, false);
            foreach (Vm vm in Vm.All())
                OpenWith.Unoffer(vm);
            List<string> notes = VisualStudioSetup.Uninstall();
            notes.AddRange(VisualStudioCodeSetup.Uninstall());
            notes.AddRange(JetBrainsSetup.Uninstall());
            notes.AddRange(WslSetup.RemoveEverywhere());
            VisualStudioSetup.Unregister();
            RemoveInstalledAppsEntry();
            Log.Info("set up no longer: PATH, Tab completion, PowerShell module, shortcut, the editors' extensions");
            return notes;
        }

        /// <summary>
        /// Removal by hand leaves no entry under Installed apps, where Setup made one for this
        /// installation. An entry that leads to another vMac-M stays.
        /// </summary>
        static void RemoveInstalledAppsEntry()
        {
            const string entry = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\vMac-M";
            string where;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(entry))
                where = key?.GetValue("InstallLocation") as string;
            if (where != null && SamePath(where, Paths.Root))
                Registry.CurrentUser.DeleteSubKeyTree(entry, false);
        }

        // ---------------------------------------------------------------- PATH

        static List<string> UserPath(out RegistryValueKind kind)
        {
            using (RegistryKey env = Registry.CurrentUser.OpenSubKey("Environment"))
            {
                string value = env?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                kind = env != null && env.GetValueNames().Contains("Path", StringComparer.OrdinalIgnoreCase) ? env.GetValueKind("Path") : RegistryValueKind.ExpandString;
                return value.Split(';').Where(p => p.Trim().Length > 0).ToList();
            }
        }

        static void SaveUserPath(List<string> parts, RegistryValueKind kind)
        {
            using (RegistryKey env = Registry.CurrentUser.CreateSubKey("Environment"))
                env.SetValue("Path", string.Join(";", parts), kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);
            Native.BroadcastEnvironmentChange();
        }

        static bool SamePath(string a, string b) =>
            string.Equals(Environment.ExpandEnvironmentVariables(a).TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        public static bool OnPath => UserPath(out _).Any(p => SamePath(p, Paths.Bin));

        public static void AddToPath()
        {
            var parts = UserPath(out RegistryValueKind kind);
            if (parts.Any(p => SamePath(p, Paths.Bin)))
                return;
            parts.Add(Paths.Bin);
            SaveUserPath(parts, kind);
        }

        public static void RemoveFromPath()
        {
            var parts = UserPath(out RegistryValueKind kind);
            int before = parts.Count;
            parts.RemoveAll(p => SamePath(p, Paths.Bin));
            if (parts.Count != before)
                SaveUserPath(parts, kind);
        }

        // ------------------------------------------------------- Tab completion

        public static string PowerShellCompletion() =>
            "# vMac-M by SvenGDK. Copyright (C) 2026 SvenGDK. SPDX-License-Identifier: GPL-2.0-or-later\r\n" +
            "# Tab completion for vMac-M's vmacmctl and vmacmsrvctl. The programs say what fits where the cursor is.\r\n" +
            "Register-ArgumentCompleter -Native -CommandName vmacmctl, vmacmctl.exe, vmacmsrvctl, vmacmsrvctl.exe -ScriptBlock {\r\n" +
            "    param($wordToComplete, $commandAst, $cursorPosition)\r\n" +
            "    $elements = @($commandAst.CommandElements | Where-Object { $_.Extent.StartOffset -lt $cursorPosition })\r\n" +
            "    $tool = if ($elements[0].Extent.Text -match 'vmacmsrvctl') { 'vmacmsrvctl' } else { 'vmacmctl' }\r\n" +
            "    $exe = Join-Path '" + Paths.Bin.Replace("'", "''") + "' \"$tool.exe\"\r\n" +
            "    if (-not (Test-Path -LiteralPath $exe)) { $exe = \"$tool.exe\" }\r\n" +
            "    $words = @($elements | Select-Object -Skip 1 | ForEach-Object { $_.Extent.Text.Trim('\"', \"'\") })\r\n" +
            "    if ($wordToComplete -ne '' -and $words.Count -gt 0) { $words = @($words | Select-Object -First ($words.Count - 1)) }\r\n" +
            "    $partial = $wordToComplete.Trim('\"', \"'\")\r\n" +
            "    & $exe __complete \"w:$partial\" @words 2>$null | ForEach-Object {\r\n" +
            "        $text = if ($_ -match '[\\s''`$;&(),{}]' -and $_ -notmatch '^\".*\"$') { \"'\" + $_.Replace(\"'\", \"''\") + \"'\" } else { $_ }\r\n" +
            "        $shown = $_.Trim('\"')\r\n" +
            "        [System.Management.Automation.CompletionResult]::new($text, $shown, 'ParameterValue', $shown)\r\n" +
            "    }\r\n" +
            "}\r\n" + PowerShellModuleLines();

        /// <summary>
        /// Lets a PowerShell session find the vMacM module in data\bin\PowerShell: the folder joins the
        /// session's module folders, and PowerShell loads the module at the first use of a cmdlet.
        /// </summary>
        static string PowerShellModuleLines() =>
            "# vMac-M's PowerShell module (Get-VMac, Start-VMac, ...): PowerShell finds it in this folder and loads it at the first use of one of its cmdlets.\r\n" +
            "& {\r\n" +
            "    $modules = '" + Path.Combine(Paths.Bin, "PowerShell").Replace("'", "''") + "'\r\n" +
            "    if ((Test-Path -LiteralPath (Join-Path $modules 'vMacM\\vMacM.psd1')) -and (($env:PSModulePath -split ';') -notcontains $modules)) {\r\n" +
            "        $env:PSModulePath = $env:PSModulePath.TrimEnd(';') + ';' + $modules\r\n" +
            "    }\r\n" +
            "}\r\n";

        public static string ClinkCompletion()
        {
            string bin = Paths.Bin.Replace("\\", "\\\\").Replace("\"", "");
            return
                "-- vMac-M by SvenGDK. Copyright (C) 2026 SvenGDK. SPDX-License-Identifier: GPL-2.0-or-later\n" +
                "-- Tab completion for vMac-M's vmacmctl and vmacmsrvctl in the Command Prompt, with Clink.\n" +
                "local bin = \"" + bin + "\"\n" +
                "local generator = clink.generator(20)\n" +
                "function generator:generate(line_state, match_builder)\n" +
                "    local first = line_state:getword(1):lower():gsub('%.exe$', '')\n" +
                "    local tool = first:match('([^\\\\/]+)$')\n" +
                "    if tool ~= 'vmacmctl' and tool ~= 'vmacmsrvctl' then return false end\n" +
                "    local count = line_state:getwordcount()\n" +
                "    if count < 2 then return false end\n" +
                "    local command = '\"' .. bin .. '\\\\' .. tool .. '.exe\" __complete \"w:' .. line_state:getendword() .. '\"'\n" +
                "    for i = 2, count - 1 do command = command .. ' \"' .. line_state:getword(i) .. '\"' end\n" +
                "    local pipe = io.popen('\"' .. command .. ' 2>nul\"')\n" +
                "    if not pipe then return false end\n" +
                "    local found = false\n" +
                "    for match in pipe:lines() do\n" +
                "        match_builder:addmatch((match:gsub('^\"(.*)\"$', '%1')))\n" +
                "        found = true\n" +
                "    end\n" +
                "    pipe:close()\n" +
                "    return found\n" +
                "end\n";
        }

        static void WriteCompletionScripts()
        {
            Directory.CreateDirectory(Paths.Bin);
            File.WriteAllText(CompletionScript, PowerShellCompletion(), new UTF8Encoding(true));
            if (Directory.Exists(ClinkFolder))
                File.WriteAllText(ClinkScript, ClinkCompletion(), new UTF8Encoding(false));
        }

        static void AddToProfile(string profile)
        {
            string block = Begin + "\r\nif (Test-Path -LiteralPath '" + CompletionScript.Replace("'", "''") + "') { . '" +
                           CompletionScript.Replace("'", "''") + "' }\r\n" + End + "\r\n";
            string text = File.Exists(profile) ? File.ReadAllText(profile) : "";
            string without = Strip(text);
            string next = without.Length > 0 && !without.EndsWith("\n", StringComparison.Ordinal) ? without + "\r\n" + block : without + block;
            if (next == text)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(profile));
            File.WriteAllText(profile, next, new UTF8Encoding(true));
        }

        static void RemoveFromProfile(string profile)
        {
            if (!File.Exists(profile))
                return;
            string text = File.ReadAllText(profile);
            string without = Strip(text);
            if (without == text)
                return;
            // A profile that held vMac-M's lines alone came with them: it goes with them.
            if (without.Trim().Length == 0)
                File.Delete(profile);
            else
                File.WriteAllText(profile, without, new UTF8Encoding(true));
        }

        /// <summary>
        /// The profile without vMac-M's blocks: each from a line that starts with BeginPrefix to the
        /// end line. The prefix also finds the blocks of earlier versions, whose first line named
        /// the programs by their names of then.
        /// </summary>
        static string Strip(string text)
        {
            for (int from = 0; ;)
            {
                int b = text.IndexOf(BeginPrefix, from, StringComparison.Ordinal);
                if (b < 0)
                    return text;
                if (b > 0 && text[b - 1] != '\n')
                {
                    from = b + BeginPrefix.Length;
                    continue;
                }
                int e = text.IndexOf(End, b, StringComparison.Ordinal);
                if (e < 0)
                    return text;
                e += End.Length;
                while (e < text.Length && (text[e] == '\r' || text[e] == '\n'))
                    e++;
                text = text.Substring(0, b) + text.Substring(e);
                from = b;
            }
        }

        /// <summary>Whether Windows PowerShell runs the profile scripts of this user.</summary>
        public static bool WindowsPowerShellRunsProfiles()
        {
            string[] keys =
            {
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\PowerShell",
                @"HKEY_CURRENT_USER\SOFTWARE\Policies\Microsoft\Windows\PowerShell",
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell",
            };
            foreach (string key in keys)
            {
                string policy = Registry.GetValue(key, "ExecutionPolicy", null) as string;
                if (key.Contains(@"\Policies\") && Registry.GetValue(key, "EnableScripts", null) is int enabled && enabled == 0)
                    return false;
                if (!string.IsNullOrEmpty(policy))
                    return !(string.Equals(policy, "Restricted", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(policy, "AllSigned", StringComparison.OrdinalIgnoreCase));
            }
            return false; // Windows' own default: Restricted
        }

        // ------------------------------------------------------------ autostart

        public static bool Autostart
        {
            get
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                    return run?.GetValue("vMac-M") != null;
            }
        }

        /// <summary>The app starts at sign-in, in the notification area, and starts the VMs set to start with it.</summary>
        public static void SetAutostart(bool on)
        {
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on && File.Exists(AppLink.AppExe))
                    run.SetValue("vMac-M", "\"" + AppLink.AppExe + "\" --autostart");
                else if (run.GetValue("vMac-M") != null)
                    run.DeleteValue("vMac-M");
            }
            var settings = Json.Load<GlobalSettings>(Paths.Settings);
            if (settings.StartWithWindows != on)
            {
                settings.StartWithWindows = on;
                Json.Save(Paths.Settings, settings);
            }
        }
    }
}
