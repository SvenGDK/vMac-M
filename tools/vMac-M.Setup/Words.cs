// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace VMacMSetup
{
    /// <summary>An error whose message tells the person what happened and what to do.</summary>
    class SetupException : Exception
    {
        public SetupException(string message) : base(message) { }
        public SetupException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>This PC cannot run vMac-M: Setup ends with exit code 3.</summary>
    sealed class PcException : SetupException
    {
        public PcException(string message) : base(message) { }
    }

    /// <summary>Sizes, speeds and times as Setup says them.</summary>
    static class Words
    {
        const long KiB = 1L << 10, MiB = 1L << 20, GiB = 1L << 30, TiB = 1L << 40;

        /// <summary>A size as Explorer and vMac-M's tools show it: in units of 1024, called KB, MB, GB and TB.</summary>
        public static string Bytes(long bytes)
        {
            if (bytes < 0)
                return "?";
            if (bytes >= TiB)
                return (bytes / (double)TiB).ToString("0.0", CultureInfo.InvariantCulture) + " TB";
            if (bytes >= GiB)
                return (bytes / (double)GiB).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= MiB)
                return (bytes / (double)MiB).ToString("0", CultureInfo.InvariantCulture) + " MB";
            return (bytes / (double)KiB).ToString("0", CultureInfo.InvariantCulture) + " KB";
        }

        /// <summary>The room of a drive in whole GB, as "412 GB", or in TB above 1024 of them.</summary>
        public static string Room(long bytes) =>
            bytes >= TiB ? (bytes / (double)TiB).ToString("0.0", CultureInfo.InvariantCulture) + " TB" :
            (bytes / GiB).ToString(CultureInfo.InvariantCulture) + " GB";

        /// <summary>How long something still takes, in words a person plans by.</summary>
        public static string TimeLeft(TimeSpan t)
        {
            if (t.TotalSeconds < 50)
                return "less than a minute left";
            int minutes = (int)Math.Round(t.TotalMinutes);
            if (minutes < 60)
                return minutes == 1 ? "1 minute left" : minutes + " minutes left";
            int hours = minutes / 60;
            minutes %= 60;
            return (hours == 1 ? "1 hour" : hours + " hours") + (minutes == 0 ? "" : minutes == 1 ? " 1 minute" : " " + minutes + " minutes") + " left";
        }

        /// <summary>"12.4 GB of 23.8 GB, 38 MB/s, 5 minutes left": the state of a download.</summary>
        public static string Download(long done, long total, double bytesPerSecond)
        {
            var sb = new StringBuilder(Bytes(done)).Append(" of ").Append(Bytes(total));
            if (bytesPerSecond >= 1)
            {
                sb.Append(", ").Append(Bytes((long)bytesPerSecond)).Append("/s");
                if (total > done)
                    sb.Append(", ").Append(TimeLeft(TimeSpan.FromSeconds((total - done) / bytesPerSecond)));
            }
            return sb.ToString();
        }

        /// <summary>The text with Windows' line ends, as its text boxes need them.</summary>
        public static string WindowsLines(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

        public static bool SamePath(string a, string b) =>
            string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>A path without the backslash at its end, which only a drive's own folder keeps.</summary>
        public static string Trim(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            string p = path.TrimEnd('\\', '/');
            return p.Length == 2 && p[1] == ':' ? p + "\\" : p;
        }

        /// <summary>Whether @path is @folder or lies in it.</summary>
        public static bool Inside(string path, string folder) =>
            path != null && folder != null &&
            (Trim(path) + "\\").StartsWith(Trim(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>How fast a download goes: the bytes of the last seconds, so the number follows the connection and does not jump.</summary>
    sealed class SpeedMeter
    {
        readonly Queue<KeyValuePair<DateTime, long>> samples = new Queue<KeyValuePair<DateTime, long>>();
        readonly TimeSpan window;

        public SpeedMeter(double seconds = 10) => window = TimeSpan.FromSeconds(seconds);

        /// <summary>Takes the bytes that are there at @now; returns the bytes a second, or 0 until it knows.</summary>
        public double Add(long bytes, DateTime now)
        {
            // A download that starts anew, or a check that follows it: the count begins again.
            if (samples.Count > 0 && bytes < samples.Peek().Value)
                samples.Clear();
            samples.Enqueue(new KeyValuePair<DateTime, long>(now, bytes));
            while (samples.Count > 2 && now - samples.Peek().Key > window)
                samples.Dequeue();
            var first = samples.Peek();
            double seconds = (now - first.Key).TotalSeconds;
            return seconds >= 1 ? Math.Max(0, bytes - first.Value) / seconds : 0;
        }
    }

    /// <summary>The log of every run: %TEMP%\vMac-M-Setup.log, or the file /log names.</summary>
    static class SetupLog
    {
        const long MaxBytes = 1L << 20;
        static readonly object Gate = new object();
        static StreamWriter writer;

        public static string File { get; private set; }

        public static void Open(string file, string commandLine)
        {
            File = file ?? Path.Combine(Path.GetTempPath(), "vMac-M-Setup.log");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File));
                // The log of earlier runs stays until it has grown past 1 MB.
                var info = new FileInfo(File);
                bool append = info.Exists && info.Length < MaxBytes;
                writer = new StreamWriter(new FileStream(File, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
                    new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine();
                writer.WriteLine($"==== vMac-M Setup {Program.Version}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}: Setup.exe {commandLine}".TrimEnd());
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)
            {
                // Another Setup holds the file, or the folder takes no files: this run goes on without a log.
                writer = null;
            }
        }

        public static void Write(string text)
        {
            lock (Gate)
            {
                if (writer == null)
                    return;
                try
                {
                    foreach (string line in (text ?? "").Replace("\r", "").Split('\n'))
                        writer.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
                }
                catch (IOException)
                {
                    // The drive is full: Setup's work matters more than its log.
                }
            }
        }

        public static void Error(string what, Exception e)
        {
            Write(e is SetupException || e is UsageException ? $"{what}: {e.Message}" : $"{what}: {e}");
        }

        public static void Close()
        {
            lock (Gate)
            {
                writer?.Dispose();
                writer = null;
            }
        }
    }
}
