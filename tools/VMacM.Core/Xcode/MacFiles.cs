// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM.Xcode
{
    /// <summary>
    /// Files on their way between macOS and Windows through the build service: a file of macOS
    /// comes as a stream, whatever its size, and a file or folder of Windows goes as a tar archive
    /// that macOS unpacks.
    /// </summary>
    public static class MacFiles
    {
        /// <summary>Copies a file of macOS into a file of Windows, in place of one that is there. Returns its size.</summary>
        public static long Fetch(MacBridge bridge, string macFile, string windowsFile)
        {
            string target = Path.GetFullPath(windowsFile);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            // Under another name until it is whole: a copy that breaks off leaves no half file under the real one.
            string part = target + ".part";
            var errors = new StringBuilder();
            var cat = new RemoteCommand("/bin/cat", "--", macFile)
            {
                OnError = (b, o, n) =>
                {
                    lock (errors)
                        errors.Append(Encoding.UTF8.GetString(b, o, n));
                },
            };
            long size;
            using (RemoteProcess p = bridge.Start(cat))
            {
                p.CloseInput();
                using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    p.StandardOutput.CopyTo(file, 1 << 20);
                    size = file.Length;
                }
                p.Exited.Wait();
                if (p.Exited.Result != 0)
                {
                    File.Delete(part);
                    string why;
                    lock (errors)
                        why = errors.ToString().Trim();
                    throw new VMacException($"macOS did not hand over {macFile}" + (why.Length > 0 ? ": " + why : "."));
                }
            }
            if (File.Exists(target))
                File.Delete(target);
            File.Move(part, target);
            return size;
        }

        /// <summary>The files right in a folder of macOS, by name, each with its size; folders have size -1.</summary>
        public static List<(string Name, long Size)> List(MacBridge bridge, string macFolder)
        {
            // stat's %z is a file's size, %HT its kind; one entry a line, the name last as it may hold spaces.
            RemoteResult r = bridge.Run(MacBridge.Shell(
                "cd \"$1\" 2>/dev/null || exit 0; for f in * .[!.]*; do [ -e \"$f\" ] || continue; " +
                "if [ -d \"$f\" ]; then printf '%s\\t%s\\n' -1 \"$f\"; else printf '%s\\t%s\\n' \"$(/usr/bin/stat -f %z \"$f\")\" \"$f\"; fi; done", macFolder), 120000);
            var list = new List<(string, long)>();
            foreach (string line in r.Text.Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0 && long.TryParse(line.Substring(0, tab), out long size))
                    list.Add((line.Substring(tab + 1), size));
            }
            return list;
        }

        /// <summary>
        /// Sends a file or a folder of Windows into a folder of macOS, which it makes, under its own
        /// name. Programs keep the mark that lets macOS run them: Mach-O files and scripts. Returns
        /// its path in macOS.
        /// </summary>
        public static string Send(MacBridge bridge, string windowsPath, string macFolder)
        {
            string source = Path.GetFullPath(windowsPath).TrimEnd('\\');
            bool folder = Directory.Exists(source);
            if (!folder && !File.Exists(source))
                throw new VMacException($"There is no {source}.");
            string name = Path.GetFileName(source);
            var errors = new StringBuilder();
            RemoteCommand tar = MacBridge.Shell("/bin/mkdir -p \"$1\" && cd \"$1\" && exec /usr/bin/tar -x -f -", macFolder);
            tar.OnError = (b, o, n) =>
            {
                lock (errors)
                    errors.Append(Encoding.UTF8.GetString(b, o, n));
            };
            using (RemoteProcess p = bridge.Start(tar))
            {
                var drain = p.StandardOutput.CopyToAsync(Stream.Null);
                var writer = new TarWriter(p.StandardInput);
                if (folder)
                {
                    writer.AddFolder(name);
                    foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories).OrderBy(d => d, StringComparer.Ordinal))
                        writer.AddFolder(name + "/" + dir.Substring(source.Length + 1).Replace('\\', '/'));
                    foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                        Add(writer, file, name + "/" + file.Substring(source.Length + 1).Replace('\\', '/'));
                }
                else
                {
                    Add(writer, source, name);
                }
                writer.Finish();
                p.CloseInput();
                p.Exited.Wait();
                drain.Wait(5000);
                if (p.Exited.Result != 0)
                {
                    string why;
                    lock (errors)
                        why = errors.ToString().Trim();
                    throw new VMacException($"macOS did not take {source}" + (why.Length > 0 ? ": " + why : "."));
                }
            }
            return macFolder.TrimEnd('/') + "/" + name;
        }

        static void Add(TarWriter writer, string file, string relative)
        {
            var info = new FileInfo(file);
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                writer.AddFile(relative, s, info.Length, info.LastWriteTimeUtc, Runs(s));
        }

        /// <summary>Whether a file is a program of macOS: a Mach-O file, thin or universal, or a script with its "#!" line.</summary>
        static bool Runs(Stream s)
        {
            var head = new byte[4];
            int n = s.Read(head, 0, 4);
            s.Position = 0;
            if (n >= 2 && head[0] == '#' && head[1] == '!')
                return true;
            if (n < 4)
                return false;
            uint magic = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
            return magic == 0xfeedfacf || magic == 0xcffaedfe || magic == 0xfeedface || magic == 0xcefaedfe || magic == 0xcafebabe || magic == 0xbebafeca;
        }
    }
}
