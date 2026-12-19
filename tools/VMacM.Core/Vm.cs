// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM
{
    public enum VmState { Stopped, Running, Paused, Template, Archived }

    /// <summary>A folder Windows shares with macOS.</summary>
    public sealed class SharedFolder
    {
        /// <summary>The name macOS mounts it by, at /Volumes/NAME.</summary>
        public string Name { get; set; }
        public string Path { get; set; }
        public bool ReadOnly { get; set; }
    }

    /// <summary>A drive of the PC the VM has whole, as an internal disk of the Mac.</summary>
    public sealed class PhysicalDiskEntry
    {
        /// <summary>Windows' unique ID of the disk, which stays as its number changes.</summary>
        public string UniqueId { get; set; }
        public string Name { get; set; }
        public long Size { get; set; }
    }

    /// <summary>A USB device the VM takes at each start, and as it is plugged in while the VM runs.</summary>
    public sealed class UsbDeviceEntry
    {
        /// <summary>Windows' device instance ID</summary>
        public string InstanceId { get; set; }
        /// <summary>"2e8a:0003": finds a device without a serial number in another port</summary>
        public string VidPid { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// The mark of a VM vMac-M made for one job: a linked clone of a template or VM that goes
    /// when the job is done. The program that made it is named with its start time, which tells
    /// it from a later program that got the same number.
    /// </summary>
    public sealed class JobMark
    {
        /// <summary>
        /// job: one run of a script; standby: started ahead and paused, for a job to come; build: a template in the making;
        /// gitlab: a job of GitLab Runner's, which several programs run one after another; kept: a job's VM left for a look
        /// </summary>
        public string Kind { get; set; }
        /// <summary>The template or VM it is a clone of</summary>
        public string Source { get; set; }
        public int Owner { get; set; }
        public long OwnerStarted { get; set; }
        /// <summary>For a standby VM: the macOS user that is signed in, and the simulated devices that run</summary>
        public string User { get; set; }
        public List<string> Simulators { get; set; } = new List<string>();
        /// <summary>For a standby VM: when it was ready, in UTC</summary>
        public string Ready { get; set; }
        /// <summary>For a job of GitLab Runner's: the file that holds the job's record between its programs</summary>
        public string State { get; set; }

        /// <summary>Whether the program that made it still runs.</summary>
        public bool OwnerRuns
        {
            get
            {
                if (Owner <= 0 || !Native.ProcessRunning(Owner))
                    return false;
                try
                {
                    using (Process p = Process.GetProcessById(Owner))
                        return OwnerStarted == 0 || p.StartTime.ToUniversalTime().Ticks == OwnerStarted;
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                {
                    return false;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    return true; // another account's process, such as the service's: it is there
                }
            }
        }

        public static JobMark Mine(string kind, string source)
        {
            using (Process self = Process.GetCurrentProcess())
                return new JobMark { Kind = kind, Source = source, Owner = self.Id, OwnerStarted = self.StartTime.ToUniversalTime().Ticks };
        }
    }

    /// <summary>What vMac-M keeps of a VM, beside reims-ctl's vm.toml: vmac.json.</summary>
    public sealed class VmSettings
    {
        public string DisplayName { get; set; }
        public string Description { get; set; }
        public string Group { get; set; }
        /// <summary>icon.ico in the VM's folder, where it has one of its own</summary>
        public bool CustomIcon { get; set; }
        public bool ShareClipboard { get; set; } = true;
        /// <summary>
        /// The keymap of Coherence (Keymap.cs): "windows", where Windows' shortcuts do in macOS's
        /// windows what they do in Windows' (Ctrl+C copies), or "mac", where every key goes as it is.
        /// </summary>
        public string Keymap { get; set; } = VMacM.Keymap.Windows;
        /// <summary>
        /// Whether Windows shows macOS's notifications as its own: "coherence" (while the VM is in
        /// Coherence, where macOS's own never show), "always" or "off".
        /// </summary>
        public string Notifications { get; set; } = "coherence";
        public static readonly string[] NotificationModes = { "coherence", "always", "off" };
        /// <summary>
        /// Whether files and text go between Windows and macOS's windows by drag and drop, in
        /// Coherence: the VM starts with a transfer folder of its own for them (Transfer.cs).
        /// </summary>
        public bool DragAndDrop { get; set; } = true;
        /// <summary>
        /// Whether Coherence shows each of macOS's windows from a picture of its own, whole and with macOS's shadow,
        /// which macOS's window server draws and the graphics card holds (Composition.cs). macOS asks for Screen Recording
        /// for it, once; without it, and with this off, each window is cut out of the picture of macOS's whole screen.
        /// </summary>
        public bool WindowSurfaces { get; set; } = true;
        /// <summary>
        /// Whether macOS may open its files in programs of Windows: "Open in Windows" in Finder's
        /// Open With, and vmac-open (WindowsOpen.cs). Off until the person allows it; vMac-M's app
        /// asks at the first file.
        /// </summary>
        public bool OpenInWindows { get; set; }
        /// <summary>window, coherence or headless</summary>
        public string StartupView { get; set; } = "window";
        /// <summary>The VM's window covers its screen as it opens (VmWindow.cs).</summary>
        public bool FullScreen { get; set; }
        /// <summary>
        /// The most pictures a second macOS's display shows, in hertz; 0: as many as the PC's screen.
        /// macOS draws one for each refresh while anything on its screen moves, and its emulated
        /// processor cannot draw the 144 or 240 a second of a fast screen: it spends a whole processor
        /// on trying, and everything else in macOS waits behind it.
        /// </summary>
        public int DisplayRefresh { get; set; } = DefaultDisplayRefresh;
        public const int DefaultDisplayRefresh = 60;
        /// <summary>
        /// The display rests at a refresh a second while nobody looks at it: the VM runs with no window, or Coherence
        /// shows none of macOS's windows. Off for a VM whose jobs test Mac apps by their windows, which draw at that rate then.
        /// </summary>
        public bool DisplayRest { get; set; } = true;
        /// <summary>
        /// Whether QEMU keeps the code it translated in a file of the VM's folder (Vm.CodeFile), and takes it from
        /// there at the next start and whenever macOS loads the same code again, instead of translating it anew.
        /// </summary>
        public bool KeepCode { get; set; } = true;
        /// <summary>
        /// Whether QEMU keeps the VM's memory, its translated code and its jump tables in large pages of Windows, where
        /// the account that starts the VM may lock pages in memory (LargePages.cs). Off: pages of 4 KB, which Windows
        /// can write to its page file while the PC is short of memory.
        /// </summary>
        public bool LargePages { get; set; } = true;
        /// <summary>
        /// Which adapter draws macOS where the VM names none (Picture.cs): "monitor", the one that drives the screen its
        /// window opens on, or "power-saving", the processor's own before a graphics card. Null: a graphics card first.
        /// </summary>
        public string GpuRule { get; set; }
        /// <summary>The colors of macOS's display: "auto" (those of the PC's screen), "srgb" or "p3".</summary>
        public string DisplayColors { get; set; } = "auto";
        /// <summary>
        /// Whether a G-SYNC, FreeSync or Adaptive-Sync screen may refresh as macOS's pictures come: "auto", "off", or the
        /// screen's range of rates, such as "48-144", where Windows knows none of it.
        /// </summary>
        public string VariableRefresh { get; set; } = "auto";
        public bool RollbackMode { get; set; }
        /// <summary>off, logon (when you sign in to Windows) or service (as Windows starts)</summary>
        public string Autostart { get; set; } = "off";
        public int StartupDelay { get; set; }
        public List<SharedFolder> SharedFolders { get; set; } = new List<SharedFolder>();
        public bool ShareDocker { get; set; }
        public List<PhysicalDiskEntry> PhysicalDisks { get; set; } = new List<PhysicalDiskEntry>();
        /// <summary>Readers whose cards macOS gets: a reader's name, or part of it</summary>
        public List<string> SmartCardReaders { get; set; } = new List<string>();
        public bool SmartCardExclusive { get; set; }
        /// <summary>USB devices of the PC it takes from Windows while it runs</summary>
        public List<UsbDeviceEntry> UsbDevices { get; set; } = new List<UsbDeviceEntry>();
        public bool FileHistoryBackup { get; set; }
        public string LastBackup { get; set; }
        public string CreatedFrom { get; set; }
        public string Created { get; set; }
        /// <summary>The version of the guest tools vMac-M last put into macOS</summary>
        public string ToolsVersion { get; set; }
        /// <summary>Set for a VM made for one job (Jobs.cs); null for every other VM</summary>
        public JobMark Job { get; set; }
    }

    /// <summary>A VM: its folder, reims-ctl's settings of it, and vMac-M's.</summary>
    public sealed class Vm
    {
        public string Name { get; }
        public string Dir { get; }
        public bool IsTemplate { get; }
        public VmSettings Settings { get; private set; }
        public TomlDocument Config { get; private set; }

        Vm(string dir, bool template)
        {
            Dir = dir;
            Name = Path.GetFileName(dir);
            IsTemplate = template;
            Reload();
        }

        public void Reload()
        {
            Config = TomlDocument.Load(Path.Combine(Dir, "vm.toml"));
            Settings = Json.Load<VmSettings>(SettingsFile);
        }

        public string SettingsFile => Path.Combine(Dir, "vmac.json");

        public void Save() => Json.Save(SettingsFile, Settings);

        public string DisplayName => !string.IsNullOrWhiteSpace(Settings.DisplayName) ? Settings.DisplayName :
            string.Equals(Name, "macos", StringComparison.OrdinalIgnoreCase) ? "macOS" : Name;

        public int Cpus => (int)(Config.GetInt("", "cpus") ?? 0);
        public long MemoryMiB => Config.GetInt("", "memory_mib") ?? 0;
        public string DiskFile => Path.Combine(Dir, Config.GetString("", "disk") ?? "disk.img");
        public bool DiskIsQcow2 => string.Equals(Config.GetString("", "disk_format"), "qcow2", StringComparison.OrdinalIgnoreCase);
        public string Mac => Config.GetString("network", "mac");
        public int? SshPort => Config.GetInt("network", "ssh_port") is long p && p > 0 ? (int)p : (int?)null;
        public int Displays => (int)(Config.GetInt("display", "displays") ?? 1);
        public string Resolution => Config.GetString("display", "resolution");
        public string IconFile => Settings.CustomIcon && File.Exists(Path.Combine(Dir, "icon.ico")) ? Path.Combine(Dir, "icon.ico") : null;

        /// <summary>
        /// The file of translated code that QEMU keeps for the VM (VmSettings.KeepCode). A full one of which a run
        /// used little QEMU sets aside under this name with ".old" for one more run, and fills a new one with what
        /// is still used.
        /// </summary>
        public string CodeFile => Path.Combine(Dir, CodeFileName);
        public const string CodeFileName = "code.tbs";
        /// <summary>The most a code file grows to, in MiB.</summary>
        public const int CodeFileMiB = 4096;

        /// <summary>Whether a file of a VM's folder is translated code: QEMU makes it again, and no copy of a VM takes it along.</summary>
        public static bool IsCodeFile(string name) =>
            string.Equals(name, CodeFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, CodeFileName + ".old", StringComparison.OrdinalIgnoreCase);

        /// <summary>Deletes the VM's translated code, which must be off; the bytes this freed.</summary>
        public long DeleteCode()
        {
            long freed = 0;
            foreach (string f in new[] { CodeFile, CodeFile + ".old" })
            {
                try
                {
                    var info = new FileInfo(f);
                    if (info.Exists)
                    {
                        long length = info.Length;
                        info.Delete();
                        freed += length;
                    }
                }
                catch (IOException e)
                {
                    Log.Warn($"{f}: {e.Message}");
                }
                catch (UnauthorizedAccessException e)
                {
                    Log.Warn($"{f}: {e.Message}");
                }
            }
            return freed;
        }

        /// <summary>
        /// Where the VMs of jobs keep their translated code. Such a VM is gone with its job, so what QEMU translated
        /// for it stays beside the shared disk that it and its template's other clones read through, for the next job.
        /// </summary>
        public static string SharedCodeFolder => Path.Combine(Paths.Bases, "code");

        /// <summary>The translated code of the VMs that read through the shared disk @baseImage.</summary>
        public static string SharedCodeFile(string baseImage) => Path.Combine(SharedCodeFolder, Path.GetFileName(baseImage) + ".tbs");

        /// <summary>The files of jobs' translated code: all of them, or those whose shared disk is gone.</summary>
        public static List<string> SharedCodeFiles(bool leftOver = false)
        {
            var list = new List<string>();
            if (!Directory.Exists(SharedCodeFolder))
                return list;
            foreach (string f in Directory.GetFiles(SharedCodeFolder))
            {
                string name = Path.GetFileName(f);
                string disk = name.EndsWith(".tbs.old", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 8)
                    : name.EndsWith(".tbs", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : null;
                if (disk != null && !(leftOver && File.Exists(Path.Combine(Paths.Bases, disk))))
                    list.Add(f);
            }
            return list;
        }

        /// <summary>
        /// Deletes jobs' translated code, all of it or what is left of shared disks that are gone; the bytes this
        /// freed. A file that a running VM has open stays.
        /// </summary>
        public static long DeleteSharedCode(bool leftOver = false)
        {
            long freed = 0;
            foreach (string f in SharedCodeFiles(leftOver))
            {
                try
                {
                    long length = new FileInfo(f).Length;
                    File.Delete(f);
                    freed += length;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return freed;
        }

        /// <summary>The bytes the VM's translated code takes on Windows.</summary>
        public long CodeBytes()
        {
            long bytes = 0;
            foreach (string f in new[] { CodeFile, CodeFile + ".old" })
            {
                try
                {
                    var info = new FileInfo(f);
                    if (info.Exists)
                        bytes += info.Length;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return bytes;
        }

        /// <summary>Whether Install.cmd finished, or vMac-M made the VM from another one.</summary>
        public bool IsReady => File.Exists(Path.Combine(Dir, "ready.txt"));

        public int? Pid
        {
            get
            {
                try
                {
                    string text = File.ReadAllText(Path.Combine(Dir, "qemu.pid")).Trim();
                    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
                        return null;
                    using (Process p = Process.GetProcessById(pid))
                        return string.Equals(p.ProcessName, "qemu-system-aarch64", StringComparison.OrdinalIgnoreCase) && Native.ProcessRunning(pid) ? pid : (int?)null;
                }
                catch (IOException)
                {
                    return null;
                }
                catch (ArgumentException)
                {
                    return null; // no such process
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
            }
        }

        public bool IsRunning => Pid != null;

        public VmState State => IsTemplate ? VmState.Template : IsRunning ? VmState.Running : VmState.Stopped;

        /// <summary>The path of one of the VM's sockets: in its folder, or where the path is short.</summary>
        public string Socket(string kind)
        {
            string own = Path.Combine(Dir, kind + ".sock");
            if (own.Length < 100)
                return own;
            string hash = Hash(Dir.ToLowerInvariant());
            string run = Path.Combine(Paths.Data, "run", hash + "-" + kind + ".sock");
            if (run.Length < 100)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(run));
                return run;
            }
            string shortRun = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "vMac-M", "run",
                hash + "-" + kind + ".sock");
            Directory.CreateDirectory(Path.GetDirectoryName(shortRun));
            return shortRun;
        }

        static string Hash(string s)
        {
            ulong h = 0xcbf29ce484222325;
            foreach (byte b in Encoding.UTF8.GetBytes(s))
                h = (h ^ b) * 0x100000001b3;
            return h.ToString("x16");
        }

        /// <summary>The VMs, ready ones first by name.</summary>
        public static List<Vm> All(bool includeUnready = false)
        {
            var list = new List<Vm>();
            foreach (string dir in Folders(Paths.Vms))
            {
                try
                {
                    var vm = new Vm(dir, false);
                    if (includeUnready || vm.IsReady)
                        list.Add(vm);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException)
                {
                    Log.Warn($"{dir}: {e.Message}");
                }
            }
            return list.OrderBy(v => v.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static List<Vm> Templates()
        {
            var list = new List<Vm>();
            foreach (string dir in Folders(Paths.Templates))
            {
                try
                {
                    list.Add(new Vm(dir, true));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
                {
                    Log.Warn($"{dir}: {e.Message}");
                }
            }
            return list.OrderBy(v => v.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static IEnumerable<string> Folders(string parent)
        {
            if (!Directory.Exists(parent))
                yield break;
            foreach (string dir in Directory.GetDirectories(parent))
                if (File.Exists(Path.Combine(dir, "vm.toml")))
                    yield return dir;
        }

        /// <summary>A VM or template by its name or what Windows shows of it; null where none.</summary>
        public static Vm Find(string name, bool templates = false)
        {
            var all = templates ? Templates() : All(true);
            return all.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) ??
                   all.FirstOrDefault(v => string.Equals(v.DisplayName, name, StringComparison.CurrentCultureIgnoreCase));
        }

        public static Vm Get(string name)
        {
            Vm vm = Find(name);
            if (vm != null)
                return vm;
            if (Find(name, true) is Vm template)
                throw new VMacException($"{template.DisplayName} is a template, not a VM. \"vmacmctl clone {template.Name} --name NEW\" makes a VM of it.");
            throw new VMacException($"There is no VM named {name}. \"vmacmctl list -a\" lists them.");
        }

        public static Vm Open(string dir) => new Vm(dir, string.Equals(Path.GetDirectoryName(Path.GetFullPath(dir)),
            Path.GetFullPath(Paths.Templates), StringComparison.OrdinalIgnoreCase));

        /// <summary>Whether the name suits a VM's folder: what Install.cmd takes.</summary>
        public static bool ValidName(string name) =>
            !string.IsNullOrEmpty(name) && name.Length <= 30 && name.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-');

        /// <summary>A folder name for a new VM, from what a person calls it.</summary>
        public static string NewName(string wanted)
        {
            var sb = new StringBuilder();
            foreach (char c in wanted ?? "")
                sb.Append((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ? c : '-');
            string b = sb.ToString().Trim('-');
            if (b.Length == 0)
                b = "macos";
            if (b.Length > 26)
                b = b.Substring(0, 26).Trim('-');
            string name = b;
            for (int i = 2; Directory.Exists(Path.Combine(Paths.Vms, name)) || Directory.Exists(Path.Combine(Paths.Templates, name)) ||
                            Directory.Exists(Path.Combine(Paths.Archives, name)); i++)
                name = b + "-" + i;
            return name;
        }

        public override string ToString() => DisplayName;
    }
}
