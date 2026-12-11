// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// Files of Windows that a Mac app has open and that lie in no folder Windows shares with the
    /// VM. macOS can't reach such a file, so vMac-M puts a copy into the VM's transfer folder
    /// (Transfer.cs, under "open"), opens that in the app, and carries what the app saves back to
    /// the file: the person edits the file of Windows, in a Mac app.
    ///
    /// What is carried back, and when: the copy changed since vMac-M last looked, and has been
    /// still for a moment. Where the file of Windows changed meanwhile too, nothing is written
    /// over: macOS's version goes beside it, named "(from macOS)", and the person hears of it.
    /// The copies live as long as the VM runs; before its next start empties the transfer folder,
    /// what is still to carry back is.
    ///
    /// vMac-M looks at the copies once a second while there are any. Windows tells a program of a
    /// changed file only once the program that wrote it lets go of the file, and QEMU keeps the
    /// files macOS has open (measured: no word of a write from macOS within seconds, while the
    /// file's size and time are new at once).
    /// </summary>
    public sealed class OpenMirrors : IDisposable
    {
        /// <summary>One file: where it is in Windows, its copy, and how each was when they last agreed.</summary>
        public sealed class Entry
        {
            public string Id = "";
            public string Original = "";
            public string Name = "";
            public long Size;
            public DateTime Written;
            public long CopySize;
            public DateTime CopyWritten;
        }

        public sealed class Index
        {
            public List<Entry> Files = new List<Entry>();
        }

        static readonly Dictionary<string, OpenMirrors> all = new Dictionary<string, OpenMirrors>(StringComparer.OrdinalIgnoreCase);

        readonly Vm vm;
        readonly object gate = new object();
        readonly Timer look;
        /// <summary>How each changed copy was at the last look: one that is the same at the next has been still.</summary>
        readonly Dictionary<string, (long Size, DateTime Written)> seen = new Dictionary<string, (long, DateTime)>();
        bool looking, disposed;

        /// <summary>Something the person should hear: a file that could not be written, or two versions of one.</summary>
        public event Action<string> Note;

        OpenMirrors(Vm vm)
        {
            this.vm = vm;
            look = new Timer(_ => Look(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>The copies of a VM: one keeper per VM in a program.</summary>
        public static OpenMirrors For(Vm vm)
        {
            lock (all)
            {
                if (!all.TryGetValue(vm.Name, out OpenMirrors m) || m.disposed)
                    all[vm.Name] = m = new OpenMirrors(vm);
                return m;
            }
        }

        public static string FolderOf(Vm vm) => Path.Combine(Transfer.Root(vm), "open");

        static string IndexFile(Vm vm) => Path.Combine(vm.Dir, "open-files.json");

        string Folder => FolderOf(vm);

        Index Load()
        {
            try
            {
                return Json.Load<Index>(IndexFile(vm));
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                return new Index();
            }
        }

        void Save(Index index) => Json.Save(IndexFile(vm), index);

        static (long Size, DateTime Written) State(string file)
        {
            var info = new FileInfo(Paths.Long(file));
            return (info.Length, info.LastWriteTimeUtc);
        }

        static bool Same((long Size, DateTime Written) a, long size, DateTime written) =>
            a.Size == size && Math.Abs((a.Written - written).TotalSeconds) < 2;

        /// <summary>
        /// Makes or renews the copy of a file of Windows and returns where macOS has it. What macOS
        /// changed in an earlier copy of the same file is carried back first.
        /// </summary>
        public string Add(string windowsFile)
        {
            string original = Path.GetFullPath(windowsFile);
            if (Directory.Exists(original))
                throw new VMacException($"{original} is a folder in none of the folders shared with {vm.DisplayName}: share it in the VM's settings, then open it.");
            if (!File.Exists(original))
                throw new VMacException($"There is no file {original}.");
            string mac;
            lock (gate)
            {
                // What macOS saved in an earlier copy of the file goes back first, still or not.
                Sync(true);
                Index index = Load();
                Entry e = index.Files.FirstOrDefault(x => x.Original.Equals(original, StringComparison.OrdinalIgnoreCase));
                if (e == null)
                {
                    e = new Entry { Id = Guid.NewGuid().ToString("n").Substring(0, 10), Original = original, Name = Path.GetFileName(original) };
                    index.Files.Add(e);
                }
                string copy = Path.Combine(Folder, e.Id, e.Name);
                var now = State(original);
                if (!File.Exists(copy) || !Same(now, e.Size, e.Written))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(copy));
                    File.Copy(Paths.Long(original), Paths.Long(copy), true);
                    // The copy is the person's to change in macOS, whatever the file of Windows is marked as.
                    File.SetAttributes(copy, File.GetAttributes(copy) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
                    (e.Size, e.Written) = now;
                    (e.CopySize, e.CopyWritten) = State(copy);
                }
                Save(index);
                seen.Remove(e.Id);
                mac = Transfer.MacRoot + "/open/" + e.Id + "/" + e.Name;
            }
            // There is a copy to look at from now on.
            Start();
            return mac;
        }

        /// <summary>Looks at the copies once a second from now on, and carries back what changed while nobody looked.</summary>
        public void Start()
        {
            lock (gate)
            {
                if (looking || disposed)
                    return;
                looking = true;
            }
            try
            {
                look.Change(0, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        void Look()
        {
            bool any = true;
            try
            {
                Sync(false);
                lock (gate)
                    any = Load().Files.Count > 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: open files: {e.Message}");
            }
            try
            {
                // With no copy to look at, the next file a person opens starts the looking again.
                lock (gate)
                {
                    if (disposed)
                        return;
                    if (!any)
                    {
                        looking = false;
                        return;
                    }
                }
                look.Change(1000, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// Carries what macOS changed back to the files of Windows: a copy that changed and is as it
        /// was at the look before, so no app is in the middle of saving it; with @now, every copy
        /// that changed.
        /// </summary>
        public void Sync(bool now = true)
        {
            lock (gate)
            {
                Index index = Load();
                bool changed = false;
                foreach (Entry e in index.Files)
                {
                    string copy = Path.Combine(Folder, e.Id, e.Name);
                    if (!File.Exists(copy))
                        continue;
                    (long Size, DateTime Written) state;
                    try
                    {
                        state = State(copy);
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    if (Same(state, e.CopySize, e.CopyWritten))
                    {
                        seen.Remove(e.Id);
                        continue;
                    }
                    if (!now && (!seen.TryGetValue(e.Id, out var before) || before != state))
                    {
                        seen[e.Id] = state;
                        continue;
                    }
                    seen.Remove(e.Id);
                    try
                    {
                        CarryBack(e, copy);
                    }
                    catch (Exception x) when (x is IOException || x is UnauthorizedAccessException)
                    {
                        // The file of Windows is open in a program that shares it with nobody, or its folder is gone: said once per change.
                        Note?.Invoke($"What {vm.DisplayName} saved did not reach {e.Original}: {x.Message} macOS's version is at {copy} until the VM starts again.");
                    }
                    (e.CopySize, e.CopyWritten) = state;
                    changed = true;
                }
                if (changed)
                    Save(index);
            }
        }

        void CarryBack(Entry e, string copy)
        {
            string original = e.Original;
            bool there = File.Exists(original);
            if (there && !Same(State(original), e.Size, e.Written))
            {
                // Both changed: neither is written over.
                string beside = Beside(original);
                File.Copy(Paths.Long(copy), Paths.Long(beside), false);
                Note?.Invoke($"{Path.GetFileName(original)} changed in Windows and in {vm.DisplayName}: macOS's version is saved as {Path.GetFileName(beside)} beside it.");
                Log.Info($"{vm.Name}: open files: {original} changed on both sides, macOS's version is {beside}");
                return;
            }
            string folder = Path.GetDirectoryName(original);
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "." + Path.GetFileName(original) + "." + Guid.NewGuid().ToString("n").Substring(0, 6) + ".tmp");
            File.Copy(Paths.Long(copy), Paths.Long(temp), true);
            try
            {
                File.SetAttributes(temp, File.GetAttributes(temp) | FileAttributes.Hidden);
                if (there)
                {
                    FileAttributes was = File.GetAttributes(original);
                    if ((was & FileAttributes.ReadOnly) != 0)
                        throw new IOException("the file is read-only.");
                    // The file keeps its place, its permissions and its marks; its content is macOS's.
                    File.Replace(Paths.Long(temp), Paths.Long(original), null, true);
                    File.SetAttributes(original, was);
                }
                else
                {
                    File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.Hidden);
                    File.Move(Paths.Long(temp), Paths.Long(original));
                }
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            (e.Size, e.Written) = State(original);
            Log.Info($"{vm.Name}: open files: {original} has what macOS saved");
        }

        static string Beside(string original)
        {
            string folder = Path.GetDirectoryName(original), name = Path.GetFileNameWithoutExtension(original), ext = Path.GetExtension(original);
            string file = Path.Combine(folder, $"{name} (from macOS){ext}");
            for (int i = 2; File.Exists(file); i++)
                file = Path.Combine(folder, $"{name} (from macOS {i}){ext}");
            return file;
        }

        /// <summary>The files of Windows that have a copy now.</summary>
        public List<Entry> Files()
        {
            lock (gate)
                return Load().Files.Where(e => File.Exists(Path.Combine(Folder, e.Id, e.Name))).ToList();
        }

        /// <summary>
        /// Before a VM's start empties its transfer folder: what macOS saved and nobody carried back
        /// yet, because vMac-M's app was not running, is carried back. Then the copies go.
        /// </summary>
        public static void Finish(Vm vm, Action<string> note = null)
        {
            OpenMirrors m = For(vm);
            if (note != null)
                m.Note += note;
            try
            {
                if (File.Exists(IndexFile(vm)))
                    m.Sync(true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: open files: {e.Message}");
            }
            finally
            {
                if (note != null)
                    m.Note -= note;
            }
            m.Dispose();
            try
            {
                if (File.Exists(IndexFile(vm)))
                    File.Delete(IndexFile(vm));
                if (Directory.Exists(FolderOf(vm)))
                    Transfer.Remove(FolderOf(vm));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Info($"{vm.Name}: open files: {e.Message}");
            }
        }

        public void Dispose()
        {
            lock (gate)
                disposed = true;
            look.Dispose();
            lock (all)
            {
                if (all.TryGetValue(vm.Name, out OpenMirrors m) && ReferenceEquals(m, this))
                    all.Remove(vm.Name);
            }
        }
    }
}
