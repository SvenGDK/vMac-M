// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace VMacM
{
    /// <summary>
    /// vMac-M's own log, data\logs\vmac-m.log, beside QEMU's logs in each VM's folder. It keeps the
    /// last 2 MB and the 2 MB before them (vmac-m.1.log).
    /// </summary>
    public static class Log
    {
        const long MaxBytes = 2 * 1024 * 1024;
        static readonly object Gate = new object();
        static string program = Process.GetCurrentProcess().ProcessName;

        public static string File => Path.Combine(Paths.Logs, "vmac-m.log");

        /// <summary>Lines also go here, as a console program shows them.</summary>
        public static Action<string> Echo;

        public static void Info(string text) => Write("info", text);
        public static void Warn(string text) => Write("warn", text);

        public static void Error(string text, Exception e = null) =>
            Write("error", e == null ? text : text + ": " + Describe(e));

        public static string Describe(Exception e)
        {
            var sb = new StringBuilder();
            for (Exception x = e; x != null; x = x.InnerException)
            {
                if (sb.Length > 0)
                    sb.Append(" <- ");
                sb.Append(x is VMacException ? x.Message : x.GetType().Name + ": " + x.Message);
            }
            if (!(e is VMacException))
                sb.Append(Environment.NewLine).Append(e.StackTrace);
            return sb.ToString();
        }

        static void Write(string level, string text)
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {program}[{Process.GetCurrentProcess().Id}] {level}: {text}";
            Echo?.Invoke(line);
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Paths.Logs);
                    var info = new FileInfo(File);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string old = Path.Combine(Paths.Logs, "vmac-m.1.log");
                        if (System.IO.File.Exists(old))
                            System.IO.File.Delete(old);
                        System.IO.File.Move(File, old);
                    }
                    using (var w = new StreamWriter(new FileStream(File, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)))
                        w.WriteLine(line);
                }
                catch (IOException)
                {
                    // Another program holds the log for a moment: the line is not worth an error.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
