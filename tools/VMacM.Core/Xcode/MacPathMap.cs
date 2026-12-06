// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VMacM.Xcode
{
    /// <summary>
    /// Where a folder of Windows is in macOS, and back: the copies of project folders on the Mac's
    /// disk that builds, the language server and the debugger work on (ProjectMirror); the VM's
    /// shared folders at /Volumes/NAME; the project folders vMac-M links into /Volumes/WindowsProjects.
    /// A running VM keeps the shares it started with (shares.json in its folder); a change in its
    /// settings counts from its next start.
    /// </summary>
    public sealed class MacPathMap
    {
        sealed class Root
        {
            public string Windows;
            public string Mac;
            public bool Project;
        }

        readonly List<Root> mirrors = new List<Root>();
        readonly List<Root> shares = new List<Root>();
        readonly List<Root> projects = new List<Root>();

        public Vm Vm { get; }
        /// <summary>Whether the VM's QEMU has the projects folder: a VM started before vMac-M had it lacks it until it restarts.</summary>
        public bool HasProjects { get; private set; }

        MacPathMap(Vm vm) { Vm = vm; }

        /// <summary>The shares and project folders of @vm, as its QEMU has them now.</summary>
        public static MacPathMap For(Vm vm)
        {
            var map = new MacPathMap(vm);
            string file = Path.Combine(vm.Dir, "shares.json");
            Dictionary<string, object> started = null;
            if (vm.IsRunning && File.Exists(file))
            {
                try
                {
                    started = Json.Parse(File.ReadAllText(file));
                    if (started.Long("qemu") != (vm.Pid ?? -1))
                        started = null;
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
                {
                    started = null;
                }
            }
            if (started != null)
            {
                foreach (object o in started.List("shares"))
                    if (o is Dictionary<string, object> s && s.Str("path") is string p && s.Str("tag") is string t)
                        map.shares.Add(new Root { Windows = ProjectFolders.Normalize(p), Mac = "/Volumes/" + t });
                map.HasProjects = started.Bool("projects");
            }
            else
            {
                foreach (var (folder, tag) in VmControl.ShareTags(vm))
                    map.shares.Add(new Root { Windows = ProjectFolders.Normalize(folder.Path), Mac = "/Volumes/" + tag });
                // A VM that is off gets the projects folder at its next start.
                map.HasProjects = !vm.IsRunning;
            }
            foreach (ProjectFolders.Entry e in ProjectFolders.All())
                map.projects.Add(new Root { Windows = ProjectFolders.Normalize(e.Target), Mac = e.MacPath, Project = true });
            foreach (var (windows, mac) in ProjectMirror.Known(vm))
                map.mirrors.Add(new Root { Windows = ProjectFolders.Normalize(windows), Mac = mac });
            map.Sort();
            return map;
        }

        /// <summary>Takes a copy that was just made into the map.</summary>
        public void Add(ProjectMirror mirror)
        {
            mirrors.RemoveAll(r => string.Equals(r.Windows, mirror.WindowsRoot, StringComparison.OrdinalIgnoreCase));
            mirrors.Add(new Root { Windows = mirror.WindowsRoot, Mac = mirror.MacRoot });
            Sort();
            textPattern = null;
        }

        System.Text.RegularExpressions.Regex textPattern;

        /// <summary>A text, such as a line a compiler printed, with each path of macOS that Windows has in Windows' form.</summary>
        public string MapText(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('/') < 0)
                return text;
            if (textPattern == null)
            {
                var roots = mirrors.Concat(shares).Concat(projects).Select(r => r.Mac).Distinct().OrderByDescending(m => m.Length).ToList();
                if (roots.Count == 0)
                    return text;
                textPattern = new System.Text.RegularExpressions.Regex(
                    "(" + string.Join("|", roots.Select(System.Text.RegularExpressions.Regex.Escape)) + @")(/[^\s'"":;,()\[\]<>|]*)?");
            }
            return textPattern.Replace(text, m => ToWindows(m.Value) ?? m.Value);
        }

        void Sort()
        {
            mirrors.Sort((a, b) => b.Windows.Length.CompareTo(a.Windows.Length));
            shares.Sort((a, b) => b.Windows.Length.CompareTo(a.Windows.Length));
            projects.Sort((a, b) => b.Windows.Length.CompareTo(a.Windows.Length));
        }

        static bool Under(string path, string root, char sep) =>
            path.Length >= root.Length && string.Compare(path, 0, root, 0, root.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
            (path.Length == root.Length || path[root.Length] == sep || root.EndsWith(sep.ToString(), StringComparison.Ordinal));

        /// <summary>
        /// The path in macOS of a file or folder of Windows, or null where macOS doesn't see it: in a
        /// project's copy where there is one, else in a shared folder.
        /// </summary>
        public string ToMac(string windowsPath) => ToMac(windowsPath, true);

        /// <summary>The path in macOS of a file or folder of Windows in a shared folder alone: where macOS sees it live.</summary>
        public string ToMacShared(string windowsPath) => ToMac(windowsPath, false);

        string ToMac(string windowsPath, bool mirrored)
        {
            if (string.IsNullOrEmpty(windowsPath))
                return null;
            string full;
            try
            {
                full = Path.GetFullPath(windowsPath);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return null;
            }
            foreach (List<Root> list in new[] { mirrored ? mirrors : new List<Root>(), shares, projects })
            {
                if (list == projects && !HasProjects)
                    break;
                foreach (Root r in list)
                {
                    if (!Under(full, r.Windows, '\\'))
                        continue;
                    string rest = full.Substring(r.Windows.Length).TrimStart('\\');
                    return rest.Length == 0 ? r.Mac : r.Mac + "/" + rest.Replace('\\', '/');
                }
            }
            return null;
        }

        /// <summary>The path in Windows of a file or folder macOS names, or null where it is none of Windows'.</summary>
        public string ToWindows(string macPath)
        {
            if (string.IsNullOrEmpty(macPath) || macPath[0] != '/')
                return null;
            Root best = null;
            foreach (Root r in mirrors.Concat(shares).Concat(projects))
                if (Under(macPath, r.Mac, '/') && (best == null || r.Mac.Length > best.Mac.Length))
                    best = r;
            if (best == null)
                return null;
            string rest = macPath.Substring(best.Mac.Length).TrimStart('/');
            if (rest.Length == 0)
                return best.Windows;
            // A path from macOS has no backslashes and none of the characters Windows refuses in names;
            // one that has them is no file of this PC.
            if (rest.IndexOfAny(new[] { '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
                return null;
            return Path.Combine(best.Windows, rest.Replace('/', '\\'));
        }

        /// <summary>
        /// The path in macOS of @windowsFolder, linking it into /Volumes/WindowsProjects where no share
        /// holds it. Fails where the VM needs a restart to have the projects folder.
        /// </summary>
        public string Ensure(string windowsFolder)
        {
            string mac = ToMacShared(windowsFolder);
            if (mac != null)
                return mac;
            string full = ProjectFolders.Normalize(windowsFolder);
            if (!HasProjects)
                throw new VMacException($"{Vm.DisplayName} started before vMac-M could pass project folders to it. Restart it once " +
                                        $"(vmacmctl restart {Vm.Name}, or shut it down and start it), or share {full} in its settings.");
            ProjectFolders.Entry e = ProjectFolders.Link(full);
            projects.Add(new Root { Windows = ProjectFolders.Normalize(e.Target), Mac = e.MacPath, Project = true });
            Sort();
            return ToMacShared(windowsFolder) ?? throw new VMacException($"vMac-M could not pass {full} on to macOS.");
        }

        /// <summary>Each folder of Windows macOS sees, and where.</summary>
        public IEnumerable<(string Windows, string Mac, bool Project)> Roots =>
            shares.Concat(projects).Select(r => (r.Windows, r.Mac, r.Project));

        /// <summary>The copies of project folders on the Mac's disk.</summary>
        public IEnumerable<(string Windows, string Mac)> Mirrors => mirrors.Select(r => (r.Windows, r.Mac));
    }
}
