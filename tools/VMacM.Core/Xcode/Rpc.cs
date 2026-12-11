// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM.Xcode
{
    /// <summary>
    /// Messages framed as the Language Server Protocol and the Debug Adapter Protocol frame them:
    /// "Content-Length: N", an empty line, and N bytes of JSON.
    /// </summary>
    public sealed class RpcReader
    {
        readonly Stream stream;
        readonly byte[] buffer = new byte[64 * 1024];
        int start, end;

        public RpcReader(Stream stream) { this.stream = stream; }

        async Task<bool> Fill(CancellationToken ct)
        {
            if (start > 0 && start == end)
                start = end = 0;
            if (end == buffer.Length)
            {
                if (start == 0)
                    throw new InvalidDataException("a message header is too long");
                Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
                end -= start;
                start = 0;
            }
            int n = await stream.ReadAsync(buffer, end, buffer.Length - end, ct).ConfigureAwait(false);
            if (n <= 0)
                return false;
            end += n;
            return true;
        }

        async Task<string> ReadHeaderLine(CancellationToken ct)
        {
            while (true)
            {
                for (int i = start; i < end; i++)
                {
                    if (buffer[i] != '\n')
                        continue;
                    string line = Encoding.ASCII.GetString(buffer, start, i - start).TrimEnd('\r');
                    start = i + 1;
                    return line;
                }
                if (!await Fill(ct).ConfigureAwait(false))
                    return null;
            }
        }

        /// <summary>The next message's JSON, or null at the end of the stream.</summary>
        public async Task<string> Read(CancellationToken ct = default)
        {
            int length = -1;
            while (true)
            {
                string line = await ReadHeaderLine(ct).ConfigureAwait(false);
                if (line == null)
                    return null;
                if (line.Length == 0)
                {
                    if (length >= 0)
                        break;
                    continue; // blank lines between messages
                }
                int colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line.Substring(colon + 1).Trim(), CultureInfo.InvariantCulture);
            }
            if (length > 512 * 1024 * 1024)
                throw new InvalidDataException("a message of " + length + " bytes");
            var body = new byte[length];
            int got = 0;
            while (got < length)
            {
                if (start == end && !await Fill(ct).ConfigureAwait(false))
                    return null;
                int take = Math.Min(length - got, end - start);
                Buffer.BlockCopy(buffer, start, body, got, take);
                start += take;
                got += take;
            }
            return Encoding.UTF8.GetString(body);
        }
    }

    public sealed class RpcWriter
    {
        readonly Stream stream;
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

        public RpcWriter(Stream stream) { this.stream = stream; }

        public async Task Write(string json, CancellationToken ct = default)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(header, 0, header.Length, ct).ConfigureAwait(false);
                await stream.WriteAsync(body, 0, body.Length, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    /// <summary>
    /// Rewrites the strings of a JSON text, keys among them, without parsing the rest: a mapping
    /// returns a string's new value, or null to leave it. Fast enough for the language server's
    /// largest answers, and exact: every other byte stays as it was.
    /// </summary>
    public static class JsonStrings
    {
        public static string Rewrite(string json, Func<string, string> map, Func<char, bool> mayMatch)
        {
            StringBuilder sb = null;
            int copied = 0;
            int i = 0;
            int n = json.Length;
            while (i < n)
            {
                char c = json[i];
                if (c != '"')
                {
                    i++;
                    continue;
                }
                int tokenStart = i;
                i++;
                bool escaped = false;
                int contentStart = i;
                while (i < n)
                {
                    char d = json[i];
                    if (d == '\\')
                    {
                        escaped = true;
                        i += 2;
                        continue;
                    }
                    if (d == '"')
                        break;
                    i++;
                }
                int contentEnd = Math.Min(i, n);
                i++; // past the closing quote
                if (contentEnd == contentStart || !mayMatch(json[contentStart]))
                    continue;
                string value = escaped ? Decode(json, contentStart, contentEnd) : json.Substring(contentStart, contentEnd - contentStart);
                string replaced = map(value);
                if (replaced == null || replaced == value)
                    continue;
                if (sb == null)
                    sb = new StringBuilder(json.Length + 256);
                sb.Append(json, copied, tokenStart - copied);
                Encode(sb, replaced);
                copied = Math.Min(i, n);
            }
            if (sb == null)
                return json;
            sb.Append(json, copied, n - copied);
            return sb.ToString();
        }

        /// <summary>
        /// Rewrites the string values of a JSON text by the key they belong to and the key of the
        /// object that holds them (@map gets parent key, key, value): a value in an array belongs to
        /// the array's key. Keys themselves stay.
        /// </summary>
        public static string RewriteValues(string json, Func<string, string, string, string> map)
        {
            StringBuilder sb = null;
            int copied = 0;
            int i = 0;
            int n = json.Length;
            var keys = new Stack<string>();
            string key = null;      // the key of the value that comes next, at this level
            while (i < n)
            {
                char c = json[i];
                if (c == '{' || c == '[')
                {
                    keys.Push(key);
                    i++;
                    if (c == '{')
                        key = null;
                    continue;
                }
                if (c == '}' || c == ']')
                {
                    key = keys.Count > 0 ? keys.Pop() : null;
                    i++;
                    continue;
                }
                if (c != '"')
                {
                    i++;
                    continue;
                }
                int tokenStart = i;
                i++;
                bool escaped = false;
                int contentStart = i;
                while (i < n)
                {
                    char d = json[i];
                    if (d == '\\')
                    {
                        escaped = true;
                        i += 2;
                        continue;
                    }
                    if (d == '"')
                        break;
                    i++;
                }
                int contentEnd = Math.Min(i, n);
                i++;
                int k = i;
                while (k < n && char.IsWhiteSpace(json[k]))
                    k++;
                string value = escaped ? Decode(json, contentStart, contentEnd) : json.Substring(contentStart, contentEnd - contentStart);
                if (k < n && json[k] == ':')
                {
                    key = value; // a key: the next value belongs to it
                    continue;
                }
                string replaced = map(keys.Count > 0 ? keys.Peek() : null, key, value);
                if (replaced == null || replaced == value)
                    continue;
                if (sb == null)
                    sb = new StringBuilder(json.Length + 256);
                sb.Append(json, copied, tokenStart - copied);
                Encode(sb, replaced);
                copied = Math.Min(i, n);
            }
            if (sb == null)
                return json;
            sb.Append(json, copied, n - copied);
            return sb.ToString();
        }

        static string Decode(string json, int from, int to)
        {
            var sb = new StringBuilder(to - from);
            for (int i = from; i < to; i++)
            {
                char c = json[i];
                if (c != '\\' || i + 1 >= to)
                {
                    sb.Append(c);
                    continue;
                }
                char e = json[++i];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 < to && int.TryParse(json.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                        {
                            sb.Append((char)cp);
                            i += 4;
                        }
                        break;
                    default: sb.Append(e); break;
                }
            }
            return sb.ToString();
        }

        public static void Encode(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            Encode(sb, s);
            return sb.ToString();
        }
    }

    /// <summary>
    /// Paths and file URIs of Windows and of macOS, for the language server's and the debugger's
    /// messages. A file of macOS that Windows doesn't share, such as a header of the macOS SDK or
    /// a generated interface, gets a copy on Windows (the mirror) that Visual Studio opens; the
    /// copy's path stands for the file of macOS in both directions.
    /// </summary>
    public sealed class PathTranslator
    {
        readonly MacPathMap map;
        readonly MacBridge bridge;
        /// <summary>Where copies of macOS's files go: a folder of this user's, one for each VM.</summary>
        public string MirrorRoot { get; }
        readonly HashSet<string> fetched = new HashSet<string>(StringComparer.Ordinal);
        readonly object gate = new object();

        public PathTranslator(MacPathMap map, MacBridge bridge)
        {
            this.map = map;
            this.bridge = bridge;
            MirrorRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vMac-M", "mac", map.Vm.Name);
        }

        // ------------------------------------------------------------------ plain paths

        /// <summary>A path of Windows as macOS has it: a shared or linked file, or a copy of macOS's.</summary>
        public string ToMac(string windowsPath)
        {
            string mac = map.ToMac(windowsPath);
            if (mac != null)
                return mac;
            string full = SafeFull(windowsPath);
            if (full != null && full.StartsWith(MirrorRoot + "\\", StringComparison.OrdinalIgnoreCase))
                return full.Substring(MirrorRoot.Length).Replace('\\', '/');
            return null;
        }

        /// <summary>A path of macOS as Windows has it; @mirror makes a copy's path for files Windows lacks.</summary>
        public string ToWindows(string macPath, bool mirror)
        {
            string win = map.ToWindows(macPath);
            if (win != null || !mirror || string.IsNullOrEmpty(macPath) || macPath[0] != '/' || macPath.Length < 2)
                return win;
            if (macPath.IndexOfAny(new[] { '\\', ':', '*', '?', '"', '<', '>', '|', '\0' }) >= 0 || macPath.Contains("/../"))
                return null;
            return MirrorRoot + macPath.Replace('/', '\\');
        }

        static string SafeFull(string p)
        {
            try
            {
                return Path.GetFullPath(p);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ file URIs

        public static bool IsFileUri(string s) => s.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

        /// <summary>A file URI of Windows as macOS's, or null where it is none of the files macOS sees.</summary>
        public string UriToMac(string uri)
        {
            if (!IsFileUri(uri))
                return null;
            // Visual Studio Code and other editors write a drive's colon as %3A (file:///c%3A/Users/...).
            if (uri.Length > 12 && uri[9] == '%' && uri[10] == '3' && (uri[11] == 'A' || uri[11] == 'a') && char.IsLetter(uri[8]) &&
                uri.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                uri = uri.Substring(0, 9) + ":" + uri.Substring(12);
            Uri u;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out u) || !u.IsFile)
                return null;
            string local;
            try
            {
                local = u.LocalPath;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
            if (local.StartsWith("/", StringComparison.Ordinal))
                return null; // already macOS's
            string mac = ToMac(local);
            return mac == null ? null : MacUri(mac);
        }

        /// <summary>A file URI of macOS as Windows', or null where it is none of macOS's paths.</summary>
        public string UriToWindows(string uri, bool mirror, List<string> mirrored = null)
        {
            if (!uri.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) || uri.Length < 9)
                return null;
            string path = Uri.UnescapeDataString(uri.Substring(7));
            int hash = path.IndexOf('#');
            if (hash >= 0)
                path = path.Substring(0, hash);
            if (path.Length > 2 && path[2] == ':')
                return null; // file:///C:/... is Windows' own
            bool mapped = map.ToWindows(path) != null;
            string win = ToWindows(path, mirror);
            if (win == null)
                return null;
            if (!mapped)
                mirrored?.Add(path);
            return new Uri(win).AbsoluteUri;
        }

        public static string MacUri(string macPath)
        {
            var sb = new StringBuilder("file://");
            foreach (byte b in Encoding.UTF8.GetBytes(macPath))
            {
                char c = (char)b;
                bool plain = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '/' || c == '-' || c == '_' ||
                             c == '.' || c == '~' || c == '+' || c == '@' || c == '!' || c == '$' || c == '&' || c == '\'' || c == '(' ||
                             c == ')' || c == '*' || c == ',' || c == ';' || c == '=';
                if (plain)
                    sb.Append(c);
                else
                    sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ copies of macOS's files

        readonly Queue<string> later = new Queue<string>();
        bool fetching;

        /// <summary>Copies files of macOS into the mirror one after another, in the background.</summary>
        public void FetchLater(IEnumerable<string> macPaths)
        {
            lock (later)
            {
                foreach (string p in macPaths)
                    later.Enqueue(p);
                if (fetching || later.Count == 0)
                    return;
                fetching = true;
            }
            System.Threading.Tasks.Task.Run(() =>
            {
                while (true)
                {
                    string next;
                    lock (later)
                    {
                        if (later.Count == 0)
                        {
                            fetching = false;
                            return;
                        }
                        next = later.Dequeue();
                    }
                    Fetch(new[] { next });
                }
            });
        }

        /// <summary>Copies the files of macOS that messages named into the mirror, so Visual Studio finds them.</summary>
        public void Fetch(IEnumerable<string> macPaths)
        {
            var wanted = new List<string>();
            lock (gate)
            {
                foreach (string p in macPaths)
                    if (fetched.Add(p))
                        wanted.Add(p);
            }
            foreach (string mac in wanted)
            {
                string win = ToWindows(mac, true);
                if (win == null)
                    continue;
                try
                {
                    RemoteResult r = bridge.Run(new RemoteCommand("/bin/cat", "--", mac), 120000);
                    if (!r.Ok)
                    {
                        lock (gate)
                            fetched.Remove(mac);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(win));
                    if (File.Exists(win))
                        File.SetAttributes(win, FileAttributes.Normal);
                    File.WriteAllBytes(win, r.Output);
                    // A copy: changes to it would go nowhere.
                    File.SetAttributes(win, FileAttributes.ReadOnly);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is VMacException)
                {
                    Log.Warn($"copying {mac} from macOS: {e.Message}");
                    lock (gate)
                        fetched.Remove(mac);
                }
            }
        }
    }
}
