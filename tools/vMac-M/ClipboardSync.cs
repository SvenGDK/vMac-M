// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// The clipboard that Windows and each macOS share: text, rich text, HTML, pictures and up
    /// to 8 files of 64 MB in all. What one VM copies, Windows and the other VMs paste.
    /// </summary>
    sealed class ClipboardSync : NativeWindow, IDisposable
    {
        const long Limit = 64L * 1024 * 1024;
        static readonly uint HtmlFormat = RegisterClipboardFormat("HTML Format");
        static readonly uint PngFormat = RegisterClipboardFormat("PNG");
        readonly AppHost host;
        uint ownSequence;
        VmSession ownOrigin;
        int fileBatch;

        public ClipboardSync(AppHost host)
        {
            this.host = host;
            CreateHandle(new CreateParams { Parent = (IntPtr)(-3) }); // a message-only window
            if (!Win32.AddClipboardFormatListener(Handle))
                Log.Warn("clipboard: Windows does not tell vMac-M of its changes");
            CleanOldFiles();
        }

        static string FilesRoot => Path.Combine(Path.GetTempPath(), "vMac-M Clipboard");

        static void CleanOldFiles()
        {
            try
            {
                if (Directory.Exists(FilesRoot))
                    Directory.Delete(FilesRoot, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // a file pasted earlier may still be open
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32.WM_CLIPBOARDUPDATE)
            {
                try
                {
                    OnWindowsChanged();
                }
                catch (Exception e)
                {
                    Log.Error("clipboard: what Windows copied", e);
                }
            }
            base.WndProc(ref m);
        }

        // ---------------------------------------------------- Windows to macOS

        long generation;
        readonly Dictionary<VmSession, long> sent = new Dictionary<VmSession, long>();
        int retries;

        void OnWindowsChanged()
        {
            uint sequence = Win32.GetClipboardSequenceNumber();
            VmSession origin = sequence == ownSequence ? ownOrigin : null;
            var targets = host.Sessions.All.Where(s => s.AgentReady && s.Vm.Settings.ShareClipboard && !ReferenceEquals(s, origin)).ToList();
            if (targets.Count == 0)
                return;
            var formats = new List<Dictionary<string, object>>();
            var parts = new List<byte[]>();
            if (!Read(formats, parts))
            {
                // The program that copied still holds the clipboard: a moment later it is free.
                if (retries++ < 10)
                {
                    var timer = new System.Windows.Forms.Timer { Interval = 200 };
                    timer.Tick += (s, e) =>
                    {
                        timer.Dispose();
                        if (Win32.GetClipboardSequenceNumber() == sequence)
                            OnWindowsChanged();
                    };
                    timer.Start();
                }
                else
                    Log.Warn("clipboard: Windows' clipboard stays busy; what was copied does not go to macOS");
                return;
            }
            retries = 0;
            // With no formats, macOS's clipboard empties as Windows' did (a password manager clearing
            // it, for one), or where Windows holds nothing macOS takes: no paste brings back what was
            // copied before.
            // Programs that copy in steps make Windows tell of two changes: one copy goes.
            string signature = Signature(formats, parts);
            if (signature == lastSignature && (DateTime.UtcNow - lastSent).TotalSeconds < 2)
                return;
            lastSignature = signature;
            lastSent = DateTime.UtcNow;
            var json = new Dictionary<string, object> { ["formats"] = formats };
            byte[][] data = parts.ToArray();
            long mine = ++generation;
            Log.Info($"clipboard: to {string.Join(", ", targets.Select(t => t.Vm.Name))}: " +
                     (formats.Count == 0 ? "empty" : string.Join(", ", formats.Select(f => f.Str("type") == "files"
                         ? $"files {(f.List("files") ?? new List<object>()).Count}" : f.Str("type") + " " + f.Get("size")).ToArray())));
            foreach (VmSession s in targets)
                Task.Run(() =>
                {
                    // One copy after the other, and none older than one that went already.
                    lock (sent)
                    {
                        if (sent.TryGetValue(s, out long last) && last > mine)
                            return;
                        try
                        {
                            s.Send(AgentMessage.Clipboard, json, data);
                            sent[s] = mine;
                        }
                        catch (Exception e) when (e is IOException || e is VMacException || e is ObjectDisposedException)
                        {
                            Log.Warn($"{s.Vm.Name}: clipboard: {e.Message}");
                        }
                    }
                });
        }

        string lastSignature;
        DateTime lastSent;

        static string Signature(List<Dictionary<string, object>> formats, List<byte[]> parts)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] head = Encoding.UTF8.GetBytes(Json.Write(formats));
                sha.TransformBlock(head, 0, head.Length, null, 0);
                foreach (byte[] p in parts)
                    sha.TransformBlock(p, 0, p.Length, null, 0);
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
        }

        bool Read(List<Dictionary<string, object>> formats, List<byte[]> parts)
        {
            IDataObject data = null;
            for (int i = 0; i < 5 && data == null; i++)
            {
                try
                {
                    data = Clipboard.GetDataObject();
                }
                catch (ExternalException)
                {
                    System.Threading.Thread.Sleep(50); // another program holds the clipboard
                }
            }
            if (data == null)
                return false;
            long total = 0;
            retries = 0;
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                var files = new List<Dictionary<string, object>>();
                foreach (string p in paths.Where(File.Exists).Take(8))
                {
                    long size = new FileInfo(p).Length;
                    if (total + size > Limit)
                    {
                        // Once: copies of large files within Windows would bring it up each time.
                        host.NotifyOnce("clipboard-size", "The files on the clipboard are larger than 64 MB: macOS does not get them. A shared folder takes files of any size.");
                        break;
                    }
                    files.Add(new Dictionary<string, object> { ["name"] = Path.GetFileName(p), ["size"] = size });
                    parts.Add(File.ReadAllBytes(p));
                    total += size;
                }
                if (files.Count > 0)
                    formats.Add(new Dictionary<string, object> { ["type"] = "files", ["files"] = files });
            }
            void Add(string type, byte[] bytes)
            {
                if (bytes == null || bytes.Length == 0 || total + bytes.Length > Limit)
                    return;
                formats.Add(new Dictionary<string, object> { ["type"] = type, ["size"] = bytes.Length });
                parts.Add(bytes);
                total += bytes.Length;
            }
            // Lines end as on the Mac: CR LF becomes LF, as editors and Terminal of macOS take it.
            if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text)
                Add("text", Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));
            if (data.GetDataPresent(DataFormats.Rtf) && data.GetData(DataFormats.Rtf) is string rtf)
                Add("rtf", Encoding.Default.GetBytes(rtf));
            byte[] html = Raw(HtmlFormat);
            if (html != null)
                Add("html", HtmlOfCfHtml(html));
            byte[] png = Raw(PngFormat);
            if (png == null && data.GetDataPresent(DataFormats.Bitmap))
            {
                try
                {
                    using (Image image = Clipboard.GetImage())
                    using (var ms = new MemoryStream())
                    {
                        if (image != null)
                        {
                            image.Save(ms, ImageFormat.Png);
                            png = ms.ToArray();
                        }
                    }
                }
                catch (ExternalException)
                {
                }
            }
            Add("png", png);
            return true;
        }

        /// <summary>The HTML of Windows' CF_HTML: the bytes between StartHTML and EndHTML, UTF-8.</summary>
        static byte[] HtmlOfCfHtml(byte[] cf)
        {
            string head = Encoding.ASCII.GetString(cf, 0, Math.Min(cf.Length, 512));
            int Offset(string key)
            {
                int i = head.IndexOf(key + ":", StringComparison.Ordinal);
                if (i < 0)
                    return -1;
                int s = i + key.Length + 1, e = s;
                while (e < head.Length && char.IsDigit(head[e]))
                    e++;
                return int.TryParse(head.Substring(s, e - s), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : -1;
            }
            int start = Offset("StartHTML"), end = Offset("EndHTML");
            if (start < 0 || end <= start || end > cf.Length)
            {
                start = Offset("StartFragment");
                end = Offset("EndFragment");
            }
            if (start < 0 || end <= start || end > cf.Length)
                return null;
            var r = new byte[end - start];
            Array.Copy(cf, start, r, 0, r.Length);
            return r;
        }

        // ---------------------------------------------------- macOS to Windows

        /// <summary>What a macOS copied: on Windows' clipboard, for Windows and the other VMs.</summary>
        public void FromMacos(VmSession origin, Dictionary<string, object> json, byte[] data)
        {
            if (!origin.Vm.Settings.ShareClipboard)
                return;
            var d = new DataObject();
            long offset = 0;
            bool any = false;
            data = data ?? new byte[0];
            var formats = (json.List("formats") ?? new List<object>()).OfType<Dictionary<string, object>>().ToList();
            if (formats.Count == 0)
            {
                // macOS emptied its pasteboard, or holds nothing Windows takes: Windows' clipboard empties too.
                try
                {
                    Clipboard.Clear();
                    ownSequence = Win32.GetClipboardSequenceNumber();
                    ownOrigin = origin;
                    Log.Info($"clipboard: {origin.Vm.Name} emptied it");
                }
                catch (ExternalException e)
                {
                    Log.Warn($"clipboard: Windows' clipboard is busy: {e.Message}");
                }
                return;
            }
            foreach (var f in formats)
            {
                string type = f.Str("type");
                if (type == "files")
                {
                    var list = new StringCollection();
                    string dir = Path.Combine(FilesRoot, (++fileBatch).ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(dir);
                    foreach (var file in (f.List("files") ?? new List<object>()).OfType<Dictionary<string, object>>())
                    {
                        long size = file.Long("size");
                        // macOS gives names decomposed (u and its dots apart); Windows composes them, as its own programs do.
                        string name = Path.GetFileName(file.Str("name") ?? "").Normalize(NormalizationForm.FormC);
                        if (offset + size > data.Length || name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                            return;
                        string path = Path.Combine(dir, name);
                        using (var o = new FileStream(path, FileMode.Create, FileAccess.Write))
                            o.Write(data, (int)offset, (int)size);
                        list.Add(path);
                        offset += size;
                    }
                    if (list.Count > 0)
                    {
                        d.SetFileDropList(list);
                        any = true;
                    }
                    continue;
                }
                long length = f.Long("size");
                if (offset + length > data.Length)
                    return;
                var bytes = new byte[length];
                Array.Copy(data, offset, bytes, 0, length);
                offset += length;
                switch (type)
                {
                    case "text":
                        // Lines end as on Windows: LF becomes CR LF, which every program of Windows takes.
                        string text = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n").Replace("\n", "\r\n");
                        d.SetData(DataFormats.UnicodeText, text);
                        any = true;
                        break;
                    case "rtf":
                        d.SetData(DataFormats.Rtf, Encoding.Default.GetString(bytes));
                        any = true;
                        break;
                    case "html":
                        d.SetData("HTML Format", new MemoryStream(CfHtml(bytes)));
                        any = true;
                        break;
                    case "png":
                        try
                        {
                            d.SetData("PNG", new MemoryStream(bytes));
                            using (var ms = new MemoryStream(bytes))
                            using (var image = Image.FromStream(ms))
                                d.SetImage(new Bitmap(image));
                            any = true;
                        }
                        catch (ArgumentException)
                        {
                        }
                        break;
                }
            }
            if (!any)
                return;
            try
            {
                Clipboard.SetDataObject(d, true, 10, 100);
                ownSequence = Win32.GetClipboardSequenceNumber();
                ownOrigin = origin;
                Log.Info($"clipboard: from {origin.Vm.Name}: " + string.Join(", ", formats.Select(f => f.Str("type") == "files"
                    ? $"files {(f.List("files") ?? new List<object>()).Count}" : f.Str("type")).ToArray()));
            }
            catch (ExternalException e)
            {
                Log.Warn($"clipboard: Windows' clipboard is busy: {e.Message}");
            }
        }

        /// <summary>HTML as Windows' CF_HTML: a header of byte offsets, then the HTML.</summary>
        static byte[] CfHtml(byte[] html)
        {
            const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            byte[] pre = Encoding.UTF8.GetBytes("<html><body>\r\n<!--StartFragment-->");
            byte[] post = Encoding.UTF8.GetBytes("<!--EndFragment-->\r\n</body></html>");
            int headerLength = Encoding.ASCII.GetByteCount(string.Format(CultureInfo.InvariantCulture, header, 0, 0, 0, 0));
            int startHtml = headerLength, startFragment = startHtml + pre.Length, endFragment = startFragment + html.Length;
            int endHtml = endFragment + post.Length;
            byte[] head = Encoding.ASCII.GetBytes(string.Format(CultureInfo.InvariantCulture, header, startHtml, endHtml, startFragment, endFragment));
            var r = new byte[endHtml + 1];
            Buffer.BlockCopy(head, 0, r, 0, head.Length);
            Buffer.BlockCopy(pre, 0, r, startHtml, pre.Length);
            Buffer.BlockCopy(html, 0, r, startFragment, html.Length);
            Buffer.BlockCopy(post, 0, r, endFragment, post.Length);
            return r; // the last byte is the terminating zero
        }

        // ------------------------------------------------- the raw clipboard

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint RegisterClipboardFormat(string name);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool OpenClipboard(IntPtr owner);

        [DllImport("user32.dll")]
        static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        static extern IntPtr GetClipboardData(uint format);

        [DllImport("kernel32.dll")]
        static extern IntPtr GlobalLock(IntPtr mem);

        [DllImport("kernel32.dll")]
        static extern bool GlobalUnlock(IntPtr mem);

        [DllImport("kernel32.dll")]
        static extern UIntPtr GlobalSize(IntPtr mem);

        /// <summary>A format's bytes as the program that copied put them, or null.</summary>
        byte[] Raw(uint format)
        {
            if (format == 0 || !IsClipboardFormatAvailable(format))
                return null;
            for (int i = 0; i < 5; i++)
            {
                if (OpenClipboard(Handle))
                {
                    try
                    {
                        IntPtr h = GetClipboardData(format);
                        if (h == IntPtr.Zero)
                            return null;
                        IntPtr p = GlobalLock(h);
                        if (p == IntPtr.Zero)
                            return null;
                        try
                        {
                            long size = (long)GlobalSize(h).ToUInt64();
                            if (size <= 0 || size > Limit)
                                return null;
                            var bytes = new byte[size];
                            Marshal.Copy(p, bytes, 0, (int)size);
                            // CF_HTML ends at its zero
                            int zero = format == HtmlFormat ? Array.IndexOf(bytes, (byte)0) : -1;
                            if (zero >= 0)
                                Array.Resize(ref bytes, zero);
                            return bytes;
                        }
                        finally
                        {
                            GlobalUnlock(h);
                        }
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }
                System.Threading.Thread.Sleep(30);
            }
            return null;
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                Win32.RemoveClipboardFormatListener(Handle);
                DestroyHandle();
            }
        }
    }
}
