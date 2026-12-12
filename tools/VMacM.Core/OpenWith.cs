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
    /// <summary>An app of a VM's macOS, and the kinds of files it says it opens.</summary>
    public sealed class MacApp
    {
        public string Bundle = "";
        public string Name = "";
        /// <summary>Where macOS has it, such as /System/Applications/TextEdit.app.</summary>
        public string Path = "";
        /// <summary>The file name extensions of its documents, without the dot; empty where it names none.</summary>
        public List<string> Extensions = new List<string>();
        /// <summary>It says it opens any file.</summary>
        public bool Any;
    }

    /// <summary>A Mac app Windows offers under "Open with".</summary>
    public sealed class OpenWithEntry
    {
        public string Bundle = "";
        public string Name = "";
        public List<string> Extensions = new List<string>();
        /// <summary>The name of its program in vMac-M's folder, which is the name Windows knows it by.</summary>
        public string Exe = "";
        /// <summary>Whether the Start menu has a shortcut that opens the app, and nothing else of the VM.</summary>
        public bool Shortcut = true;
    }

    public sealed class OpenWithIndex
    {
        public List<OpenWithEntry> Apps = new List<OpenWithEntry>();
    }

    /// <summary>
    /// Mac apps in Windows' "Open with". Each app a person chooses gets a small program of its own in
    /// vMac-M's folder, named after the app and the VM ("TextEdit (macOS).exe"), and Windows offers
    /// it for the app's kinds of files, with the app's name and icon. The program hands the files to
    /// vMac-M, which starts the VM where it is off and opens them in the app: a file in a folder
    /// Windows shares with the VM where it lies, any other through a copy vMac-M keeps in step with
    /// the file (OpenMirrors.cs).
    ///
    /// Windows tells the programs it offers apart by their file names alone, so one program with
    /// different arguments could stand for one Mac app only: hence a program per app. Each is a
    /// copy of MacApp.exe, which reads what it stands for from a file beside it.
    /// </summary>
    public static class OpenWith
    {
        const string ApplicationsKey = @"Software\Classes\Applications";

        /// <summary>The program each app's program is a copy of.</summary>
        public static string Stub => Path.Combine(Paths.Bin, "MacApp.exe");

        /// <summary>Where the apps' programs of a VM lie.</summary>
        public static string Folder(Vm vm) => Path.Combine(Paths.Data, "openwith", vm.Name);

        static string IndexFile(Vm vm) => Path.Combine(vm.Dir, "openwith.json");

        static string AppsFile(Vm vm) => Path.Combine(vm.Dir, "apps.json");

        // ------------------------------------------------------------------ macOS's apps

        /// <summary>The apps of the VM's macOS as vMac-M last read them; empty before the first time.</summary>
        public static List<MacApp> KnownApps(Vm vm)
        {
            try
            {
                return File.Exists(AppsFile(vm)) ? Json.Read<List<MacApp>>(File.ReadAllText(AppsFile(vm))) ?? new List<MacApp>() : new List<MacApp>();
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                return new List<MacApp>();
            }
        }

        /// <summary>
        /// Reads the apps of the VM's macOS, which runs: those of the Applications folders, each with
        /// the document types its Info.plist names. Takes some seconds.
        /// </summary>
        public static List<MacApp> ReadApps(Vm vm)
        {
            // One line that names the app, one with its Info.plist as JSON. plutil gives no JSON for a
            // list with dates or data in it: then the three entries that matter are taken out one by one.
            const string script = @"
for d in /Applications /Applications/Utilities /System/Applications /System/Applications/Utilities /System/Library/CoreServices/Applications /Users/*/Applications; do
  for a in ""$d""/*.app; do
    p=""$a/Contents/Info.plist""
    [ -f ""$p"" ] || continue
    j=$(/usr/bin/plutil -convert json -o - ""$p"" 2>/dev/null) || {
      id=$(/usr/bin/plutil -extract CFBundleIdentifier raw -o - ""$p"" 2>/dev/null) || continue
      t=$(/usr/bin/plutil -extract CFBundleDocumentTypes json -o - ""$p"" 2>/dev/null) || t='[]'
      u=$(/usr/bin/plutil -extract UTExportedTypeDeclarations json -o - ""$p"" 2>/dev/null) || u='[]'
      j=""{\""CFBundleIdentifier\"":\""$id\"",\""CFBundleDocumentTypes\"":$t,\""UTExportedTypeDeclarations\"":$u}""
    }
    printf 'APP\t%s\n%s\n' ""$a"" ""$j""
  done
done
exit 0";
            string text;
            using (var qga = new QgaClient(vm, 15000))
                text = qga.MustShell(script, "Reading the apps", 300000);
            var apps = new List<MacApp>();
            string[] lines = text.Split('\n');
            for (int i = 0; i + 1 < lines.Length; i++)
            {
                if (!lines[i].StartsWith("APP\t", StringComparison.Ordinal))
                    continue;
                MacApp app = AppOf(lines[i].Substring(4).Trim(), lines[i + 1]);
                if (app != null && !apps.Any(x => x.Bundle == app.Bundle))
                    apps.Add(app);
            }
            apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Json.Save(AppsFile(vm), apps);
            return apps;
        }

        /// <summary>An app from its place in macOS and its Info.plist as JSON; null where the list makes no app of it.</summary>
        public static MacApp AppOf(string path, string infoJson)
        {
            Dictionary<string, object> info;
            try
            {
                info = Json.Parse(infoJson);
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
            {
                return null;
            }
            string bundle = info?.Str("CFBundleIdentifier");
            if (string.IsNullOrEmpty(bundle))
                return null;
            string file = path.TrimEnd('/');
            file = file.Substring(file.LastIndexOf('/') + 1);
            var app = new MacApp
            {
                Bundle = bundle,
                Path = path,
                // The folder's name is the one Finder shows where the language is English, and the one the app is known by.
                Name = file.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 4) : file,
            };
            // The app's own kinds of files, with the extensions it gives them.
            var own = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new[] { "UTExportedTypeDeclarations", "UTImportedTypeDeclarations" })
            {
                foreach (var t in (info.List(key) ?? new List<object>()).OfType<Dictionary<string, object>>())
                {
                    string id = t.Str("UTTypeIdentifier");
                    var tags = t.Obj("UTTypeTagSpecification");
                    if (string.IsNullOrEmpty(id) || tags == null)
                        continue;
                    own[id] = Strings(tags.Get("public.filename-extension")).ToList();
                }
            }
            var found = new List<string>();
            foreach (var t in (info.List("CFBundleDocumentTypes") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                foreach (string e in Strings(t.Get("CFBundleTypeExtensions")))
                {
                    if (e == "*")
                        app.Any = true;
                    else
                        found.Add(e);
                }
                foreach (string type in Strings(t.Get("LSItemContentTypes")))
                {
                    if (AnyFile.Contains(type))
                        app.Any = true;
                    else if (own.TryGetValue(type, out var mine))
                        found.AddRange(mine);
                    else if (KnownTypes.TryGetValue(type, out string known))
                        found.AddRange(known.Split(' '));
                }
            }
            app.Extensions = Clean(found);
            return app;
        }

        static IEnumerable<string> Strings(object value)
        {
            if (value is string s)
                return new[] { s };
            if (value is System.Collections.IEnumerable list)
                return list.OfType<string>();
            return new string[0];
        }

        /// <summary>Extensions as Windows writes them: lower case, no dot, each once, and none Windows could not name a file with.</summary>
        public static List<string> Clean(IEnumerable<string> extensions)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<string>();
            foreach (string raw in extensions ?? new string[0])
            {
                string e = (raw ?? "").Trim().TrimStart('.').ToLowerInvariant();
                if (e.Length == 0 || e.Length > 32 || e.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || e.Contains(" ") || e.Contains("."))
                    continue;
                if (seen.Add(e))
                    clean.Add(e);
            }
            return clean;
        }

        /// <summary>Kinds of files that stand for every file.</summary>
        static readonly HashSet<string> AnyFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "public.data", "public.item", "public.content", "public.composite-content",
        };

        /// <summary>
        /// The extensions of the kinds of files macOS itself defines and apps name most. An app's own
        /// kinds come with their extensions in its Info.plist; these do not.
        /// </summary>
        static readonly Dictionary<string, string> KnownTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["public.text"] = "txt text md log",
            ["public.plain-text"] = "txt text",
            ["public.utf8-plain-text"] = "txt",
            ["public.utf16-plain-text"] = "txt",
            ["public.rtf"] = "rtf",
            ["com.apple.rtfd"] = "rtfd",
            ["public.html"] = "html htm",
            ["public.xhtml"] = "xhtml",
            ["public.xml"] = "xml",
            ["public.json"] = "json",
            ["public.yaml"] = "yaml yml",
            ["public.css"] = "css",
            ["net.daringfireball.markdown"] = "md markdown",
            ["public.comma-separated-values-text"] = "csv",
            ["public.tab-separated-values-text"] = "tsv",
            ["public.log"] = "log",
            ["com.apple.property-list"] = "plist",
            ["com.apple.xml-property-list"] = "plist",
            ["com.apple.binary-property-list"] = "plist",
            ["com.apple.xcode.strings-text"] = "strings",
            ["public.source-code"] = "c h cpp hpp cc m mm swift py js ts java cs rb go rs sh",
            ["public.c-source"] = "c",
            ["public.c-header"] = "h",
            ["public.c-plus-plus-source"] = "cpp cc cxx",
            ["public.c-plus-plus-header"] = "hpp hh hxx",
            ["public.objective-c-source"] = "m",
            ["public.objective-c-plus-plus-source"] = "mm",
            ["public.swift-source"] = "swift",
            ["public.python-script"] = "py",
            ["public.shell-script"] = "sh",
            ["public.ruby-script"] = "rb",
            ["public.perl-script"] = "pl",
            ["public.php-script"] = "php",
            ["com.netscape.javascript-source"] = "js",
            ["public.script"] = "sh py rb pl",
            ["public.image"] = "png jpg jpeg gif bmp tif tiff heic webp ico",
            ["public.jpeg"] = "jpg jpeg",
            ["public.jpeg-2000"] = "jp2",
            ["public.png"] = "png",
            ["public.tiff"] = "tif tiff",
            ["com.compuserve.gif"] = "gif",
            ["com.microsoft.bmp"] = "bmp",
            ["com.microsoft.ico"] = "ico",
            ["public.heic"] = "heic",
            ["public.heif"] = "heif",
            ["public.svg-image"] = "svg",
            ["org.webmproject.webp"] = "webp",
            ["public.webp"] = "webp",
            ["com.adobe.photoshop-image"] = "psd",
            ["com.adobe.raw-image"] = "dng",
            ["com.apple.icns"] = "icns",
            ["com.adobe.pdf"] = "pdf",
            ["com.adobe.postscript"] = "ps",
            ["com.adobe.encapsulated-postscript"] = "eps",
            ["public.movie"] = "mov mp4 m4v avi mkv",
            ["public.video"] = "mov mp4 m4v avi mkv",
            ["public.audiovisual-content"] = "mov mp4 m4v mp3 m4a wav",
            ["com.apple.quicktime-movie"] = "mov",
            ["public.mpeg-4"] = "mp4",
            ["com.apple.m4v-video"] = "m4v",
            ["public.avi"] = "avi",
            ["public.mpeg"] = "mpg mpeg",
            ["public.mpeg-2-transport-stream"] = "ts",
            ["public.audio"] = "mp3 m4a wav aiff aac flac",
            ["public.mp3"] = "mp3",
            ["public.mpeg-4-audio"] = "m4a",
            ["com.apple.m4a-audio"] = "m4a",
            ["com.microsoft.waveform-audio"] = "wav",
            ["public.aiff-audio"] = "aiff aif",
            ["public.aifc-audio"] = "aifc",
            ["org.xiph.flac"] = "flac",
            ["public.midi-audio"] = "mid midi",
            ["com.microsoft.word.doc"] = "doc",
            ["org.openxmlformats.wordprocessingml.document"] = "docx",
            ["com.microsoft.excel.xls"] = "xls",
            ["org.openxmlformats.spreadsheetml.sheet"] = "xlsx",
            ["com.microsoft.powerpoint.ppt"] = "ppt",
            ["org.openxmlformats.presentationml.presentation"] = "pptx",
            ["org.oasis-open.opendocument.text"] = "odt",
            ["org.oasis-open.opendocument.spreadsheet"] = "ods",
            ["org.oasis-open.opendocument.presentation"] = "odp",
            ["org.idpf.epub-container"] = "epub",
            ["public.zip-archive"] = "zip",
            ["com.pkware.zip-archive"] = "zip",
            ["org.gnu.gnu-zip-archive"] = "gz",
            ["public.tar-archive"] = "tar",
            ["org.gnu.gnu-tar-archive"] = "tar",
            ["public.bzip2-archive"] = "bz2",
            ["org.7-zip.7-zip-archive"] = "7z",
            ["com.apple.disk-image-udif"] = "dmg",
            ["public.iso-image"] = "iso",
            ["public.font"] = "ttf otf",
            ["public.truetype-ttf-font"] = "ttf",
            ["public.opentype-font"] = "otf",
            ["public.vcard"] = "vcf",
            ["com.apple.ical.ics"] = "ics",
            ["public.email-message"] = "eml",
            ["com.apple.mail.email"] = "eml",
        };

        // ------------------------------------------------------------------ Windows' "Open with"

        /// <summary>The Mac apps of a VM that Windows offers.</summary>
        public static List<OpenWithEntry> Registered(Vm vm)
        {
            try
            {
                return Json.Load<OpenWithIndex>(IndexFile(vm)).Apps ?? new List<OpenWithEntry>();
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                return new List<OpenWithEntry>();
            }
        }

        /// <summary>The name Windows shows a Mac app under: the app's, with the VM's after it.</summary>
        public static string DisplayName(Vm vm, string app) => $"{app} ({vm.DisplayName})";

        /// <summary>
        /// Has Windows offer a Mac app for files with @extensions (all files where there are none),
        /// or changes the files it is offered for. @icon is a picture of the app, or null.
        /// </summary>
        public static OpenWithEntry Add(Vm vm, string bundle, string name, IEnumerable<string> extensions, string icon = null, bool? shortcut = null)
        {
            if (string.IsNullOrWhiteSpace(bundle))
                throw new VMacException("Name the app's bundle ID, such as com.apple.TextEdit.");
            if (!File.Exists(Stub))
                throw new VMacException($"{Stub} is missing: set vMac-M up again.");
            if (string.IsNullOrWhiteSpace(name))
                name = bundle.Substring(bundle.LastIndexOf('.') + 1);
            var index = new OpenWithIndex { Apps = Registered(vm) };
            OpenWithEntry entry = index.Apps.FirstOrDefault(a => a.Bundle.Equals(bundle, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                entry = new OpenWithEntry { Bundle = bundle };
                index.Apps.Add(entry);
            }
            else
            {
                Unregister(vm, entry);
            }
            entry.Name = name;
            entry.Extensions = Clean(extensions);
            entry.Exe = ExeName(vm, name, index.Apps.Where(a => a != entry).Select(a => a.Exe));
            if (shortcut != null)
                entry.Shortcut = shortcut.Value;
            Register(vm, entry, icon);
            Json.Save(IndexFile(vm), index);
            Changed();
            return entry;
        }

        /// <summary>Windows offers the Mac app no more. Returns whether it did.</summary>
        public static bool Remove(Vm vm, string bundle)
        {
            var index = new OpenWithIndex { Apps = Registered(vm) };
            OpenWithEntry entry = index.Apps.FirstOrDefault(a => a.Bundle.Equals(bundle, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return false;
            Unregister(vm, entry);
            index.Apps.Remove(entry);
            Json.Save(IndexFile(vm), index);
            Changed();
            return true;
        }

        /// <summary>Windows offers none of the VM's apps any more: the VM goes, or vMac-M does.</summary>
        public static void RemoveAll(Vm vm)
        {
            foreach (OpenWithEntry entry in Registered(vm))
                Unregister(vm, entry);
            try
            {
                if (File.Exists(IndexFile(vm)))
                    File.Delete(IndexFile(vm));
                if (Directory.Exists(Folder(vm)))
                    Directory.Delete(Folder(vm), true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Info($"{vm.Name}: {Folder(vm)} stays: {e.Message}");
            }
            Changed();
        }

        /// <summary>
        /// Windows offers none of the VM's apps while the VM is archived or a template, or once it is
        /// deleted: what it offered stays written in the VM's folder, and comes back with the VM
        /// (<see cref="Refresh"/>).
        /// </summary>
        public static void Unoffer(Vm vm)
        {
            List<OpenWithEntry> offered = Registered(vm);
            if (offered.Count == 0)
                return;
            foreach (OpenWithEntry entry in offered)
                Unregister(vm, entry);
            try
            {
                if (Directory.Exists(Folder(vm)))
                    Directory.Delete(Folder(vm), true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Info($"{vm.Name}: {Folder(vm)} stays: {e.Message}");
            }
            Changed();
        }

        /// <summary>Writes every VM's apps anew: after a setup, vMac-M may lie in another folder, and its programs are new.</summary>
        public static void Refresh()
        {
            bool any = false;
            foreach (Vm vm in Vm.All())
            {
                foreach (OpenWithEntry entry in Registered(vm))
                {
                    try
                    {
                        Register(vm, entry, null);
                        any = true;
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                    {
                        Log.Warn($"{vm.Name}: Open with {entry.Name}: {e.Message}");
                    }
                }
            }
            if (any)
                Changed();
        }

        /// <summary>A file name for an app's program that no other app of any VM has: Windows knows a program by this name alone.</summary>
        static string ExeName(Vm vm, string app, IEnumerable<string> taken)
        {
            string clean = new string(DisplayName(vm, app).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            foreach (Vm other in Vm.All().Where(o => !o.Name.Equals(vm.Name, StringComparison.OrdinalIgnoreCase)))
                foreach (OpenWithEntry e in Registered(other))
                    used.Add(e.Exe);
            string name = clean + ".exe";
            for (int i = 2; used.Contains(name); i++)
                name = $"{clean} {i}.exe";
            return name;
        }

        static string IconFile(Vm vm, OpenWithEntry entry) => Path.Combine(Folder(vm), Path.GetFileNameWithoutExtension(entry.Exe) + ".ico");

        /// <summary>Whether Windows shows the app with its own icon; without one it shows vMac-M's.</summary>
        public static bool HasIcon(Vm vm, OpenWithEntry entry) => File.Exists(IconFile(vm, entry));

        /// <summary>Gives an app Windows offers its icon, from a PNG macOS made of it. Returns whether the app is offered.</summary>
        public static bool SetIcon(Vm vm, string bundleOrName, byte[] png)
        {
            OpenWithEntry entry = Registered(vm).FirstOrDefault(a => a.Bundle.Equals(bundleOrName, StringComparison.OrdinalIgnoreCase))
                                  ?? Registered(vm).FirstOrDefault(a => a.Name.Equals(bundleOrName, StringComparison.OrdinalIgnoreCase));
            if (entry == null || png == null || png.Length == 0)
                return false;
            Directory.CreateDirectory(Folder(vm));
            string ico = IconFile(vm, entry);
            using (var ms = new MemoryStream(png))
            using (var image = System.Drawing.Image.FromStream(ms))
                Icons.WriteIco(image, ico);
            GiveIcon(Path.Combine(Folder(vm), entry.Exe), ico);
            using (RegistryKey i = Registry.CurrentUser.CreateSubKey(ApplicationsKey + "\\" + entry.Exe + @"\DefaultIcon"))
                i.SetValue("", ico);
            MakeShortcut(vm, entry);
            Changed();
            return true;
        }

        /// <summary>
        /// Puts an icon into an app's program: Windows shows a program in "Open with" by the icon
        /// inside it. A program that runs this moment keeps its icon until the next time.
        /// </summary>
        static void GiveIcon(string exe, string ico)
        {
            try
            {
                if (!File.Exists(ico))
                    return;
                // A program without an icon takes one: a new copy of the one all apps' programs are copies of.
                File.Copy(Stub, exe, true);
                Icons.Embed(exe, ico);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is VMacException)
            {
                Log.Info($"Open with: {e.Message}");
            }
        }

        static void Register(Vm vm, OpenWithEntry entry, string icon)
        {
            string folder = Folder(vm);
            Directory.CreateDirectory(folder);
            string exe = Path.Combine(folder, entry.Exe);
            File.Copy(Stub, exe, true);
            // What the program stands for: read by MacApp.exe.
            Json.Save(Path.ChangeExtension(exe, ".json"), new Dictionary<string, object>
            {
                ["App"] = AppLink.AppExe, ["Vm"] = vm.Name, ["Bundle"] = entry.Bundle, ["Name"] = entry.Name,
            });
            string ico = IconFile(vm, entry);
            if (icon != null && File.Exists(icon))
            {
                if (string.Equals(Path.GetExtension(icon), ".ico", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(icon, ico, true);
                }
                else
                {
                    using (var image = System.Drawing.Image.FromFile(icon))
                        Icons.WriteIco(image, ico);
                }
            }
            // The app's own icon where vMac-M has it; macOS's until then, which the app replaces once macOS told it the app's.
            GiveIcon(exe, File.Exists(ico) ? ico : Path.Combine(Paths.Bin, "macos.ico"));
            using (RegistryKey app = Registry.CurrentUser.CreateSubKey(ApplicationsKey + "\\" + entry.Exe))
            {
                app.SetValue("FriendlyAppName", DisplayName(vm, entry.Name));
                using (RegistryKey command = app.CreateSubKey(@"shell\open\command"))
                    command.SetValue("", $"\"{exe}\" \"%1\"");
                using (RegistryKey open = app.CreateSubKey(@"shell\open"))
                    open.SetValue("FriendlyAppName", DisplayName(vm, entry.Name));
                if (File.Exists(ico))
                {
                    using (RegistryKey i = app.CreateSubKey("DefaultIcon"))
                        i.SetValue("", ico);
                }
                // The kinds of files Windows offers it for first. Without any, Windows lists it for every file under "Choose another app".
                app.DeleteSubKeyTree("SupportedTypes", false);
                if (entry.Extensions.Count > 0)
                {
                    using (RegistryKey types = app.CreateSubKey("SupportedTypes"))
                        foreach (string e in entry.Extensions)
                            types.SetValue("." + e, "");
                }
            }
            // "Open with" of a kind of file lists the programs named here, ahead of those it only knows to take the kind.
            foreach (string e in entry.Extensions)
            {
                using (RegistryKey list = Registry.CurrentUser.CreateSubKey($@"Software\Classes\.{e}\OpenWithList\{entry.Exe}"))
                {
                }
            }
            MakeShortcut(vm, entry);
        }

        /// <summary>The folder of the Start menu the apps' shortcuts lie in.</summary>
        public static string ShortcutFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "vMac-M");

        /// <summary>An app's shortcut in the Start menu: named as Windows shows the app, such as "Xcode (macOS)".</summary>
        public static string ShortcutFile(Vm vm, OpenWithEntry entry) =>
            Path.Combine(ShortcutFolder, Path.GetFileNameWithoutExtension(entry.Exe) + ".lnk");

        /// <summary>
        /// The app's shortcut in the Start menu, where the entry has one: Windows' search finds it by
        /// the app's name, and it opens that app alone, with nothing else of the VM on the desktop
        /// (the vMac-M app's "launch-app").
        /// </summary>
        static void MakeShortcut(Vm vm, OpenWithEntry entry)
        {
            string file = ShortcutFile(vm, entry);
            try
            {
                if (!entry.Shortcut)
                {
                    if (File.Exists(file))
                        File.Delete(file);
                    return;
                }
                string ico = IconFile(vm, entry);
                Shortcuts.Make(file, AppLink.AppExe, Run.Join(new[] { "launch-app", vm.Name, entry.Bundle }),
                    File.Exists(ico) ? ico : Path.Combine(Paths.Bin, "macos.ico"), $"Opens {entry.Name} in {vm.DisplayName}");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Runtime.InteropServices.COMException)
            {
                Log.Warn($"{vm.Name}: the Start menu's shortcut of {entry.Name}: {e.Message}");
            }
        }

        static void RemoveShortcut(Vm vm, OpenWithEntry entry)
        {
            try
            {
                string file = ShortcutFile(vm, entry);
                if (File.Exists(file))
                    File.Delete(file);
                // The folder goes with its last shortcut.
                if (Directory.Exists(ShortcutFolder) && !Directory.EnumerateFileSystemEntries(ShortcutFolder).Any())
                    Directory.Delete(ShortcutFolder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: the Start menu's shortcut of {entry.Name}: {e.Message}");
            }
        }

        static void Unregister(Vm vm, OpenWithEntry entry)
        {
            if (string.IsNullOrEmpty(entry.Exe))
                return;
            RemoveShortcut(vm, entry);
            Registry.CurrentUser.DeleteSubKeyTree(ApplicationsKey + "\\" + entry.Exe, false);
            foreach (string e in entry.Extensions)
            {
                string key = $@"Software\Classes\.{e}\OpenWithList";
                using (RegistryKey list = Registry.CurrentUser.OpenSubKey(key, true))
                    list?.DeleteSubKeyTree(entry.Exe, false);
                // A key vMac-M alone used goes with its last entry.
                using (RegistryKey list = Registry.CurrentUser.OpenSubKey(key))
                {
                    if (list != null && list.SubKeyCount == 0 && list.ValueCount == 0)
                        Registry.CurrentUser.DeleteSubKey(key, false);
                }
                using (RegistryKey ext = Registry.CurrentUser.OpenSubKey($@"Software\Classes\.{e}"))
                {
                    if (ext != null && ext.SubKeyCount == 0 && ext.ValueCount == 0)
                        Registry.CurrentUser.DeleteSubKey($@"Software\Classes\.{e}", false);
                }
            }
            foreach (string file in new[] { Path.Combine(Folder(vm), entry.Exe), Path.ChangeExtension(Path.Combine(Folder(vm), entry.Exe), ".json"), IconFile(vm, entry) })
            {
                try
                {
                    if (File.Exists(file))
                        File.Delete(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Info($"{file} stays: {e.Message}");
                }
            }
        }

        /// <summary>Tells Windows that the programs it offers for files changed, so Explorer's menus follow at once.</summary>
        static void Changed()
        {
            const int SHCNE_ASSOCCHANGED = 0x08000000;
            SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        // ------------------------------------------------------------------ opening

        /// <summary>The shell command that opens files in macOS: with the app of @bundle, or each with the app macOS has for it.</summary>
        public static string OpenCommand(long uid, string user, string bundle, IEnumerable<string> macPaths)
        {
            var b = new StringBuilder($"launchctl asuser {uid} sudo -u {QgaClient.ShellQuote(user)} /usr/bin/open");
            if (!string.IsNullOrEmpty(bundle))
                b.Append(" -b ").Append(QgaClient.ShellQuote(bundle));
            b.Append(" --");
            foreach (string p in macPaths)
                b.Append(' ').Append(QgaClient.ShellQuote(p));
            return b.ToString();
        }
    }
}
