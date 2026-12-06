// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace VMacM
{
    /// <summary>Downloads that go on where they stopped, and checks of what came.</summary>
    public static class Download
    {
        /// <summary>
        /// Downloads @url to @target through @target.part, which a later call continues. @size,
        /// where known, and @sha256, where given, must match, or the file is deleted.
        /// </summary>
        public static void File(string url, string target, long size = -1, string sha256 = null,
            Action<long, long> progress = null, CancellationToken cancel = default, Action<long, long> checking = null)
        {
            string part = target + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target)));
            int failures = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                long have = System.IO.File.Exists(part) ? new FileInfo(part).Length : 0;
                if (size >= 0 && have > size)
                {
                    System.IO.File.Delete(part);
                    have = 0;
                }
                if (size >= 0 && have == size)
                    break;
                try
                {
                    if (Fetch(url, part, have, size, progress, cancel))
                        break;
                    failures = 0;
                }
                catch (Exception e) when (cancel.IsCancellationRequested && (e is WebException || e is IOException))
                {
                    throw new OperationCanceledException(cancel);
                }
                catch (WebException e) when (!(e.Response is HttpWebResponse r) || (int)r.StatusCode >= 500 || r.StatusCode == (HttpStatusCode)429)
                {
                    // the connection broke, or the server is busy: go on after a pause
                    if (++failures >= 30)
                        throw new VMacException($"The download of {Path.GetFileName(target)} does not get on ({e.Message}). Check the internet connection and try again.");
                    Log.Warn($"{Path.GetFileName(target)}: {e.Message}; trying again");
                    if (cancel.WaitHandle.WaitOne(Math.Min(30, failures * 3) * 1000))
                        cancel.ThrowIfCancellationRequested();
                }
                catch (WebException e)
                {
                    throw new VMacException($"{url} cannot be downloaded: {e.Message}");
                }
                catch (IOException e) when (!(e is FileNotFoundException) && !(e is DirectoryNotFoundException))
                {
                    if (++failures >= 30)
                        throw new VMacException($"The download of {Path.GetFileName(target)} does not get on ({e.Message}).");
                    if (cancel.WaitHandle.WaitOne(Math.Min(30, failures * 3) * 1000))
                        cancel.ThrowIfCancellationRequested();
                }
            }
            if (sha256 != null)
            {
                string actual = Sha256(part, checking, cancel);
                if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                {
                    System.IO.File.Delete(part);
                    throw new VMacException($"The download of {Path.GetFileName(target)} was damaged; vMac-M deleted it. Try again.");
                }
            }
            if (System.IO.File.Exists(target))
                System.IO.File.Delete(target);
            System.IO.File.Move(part, target);
        }

        /// <summary>One request, from @have on. True where the file is whole.</summary>
        static bool Fetch(string url, string part, long have, long size, Action<long, long> progress, CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "vMac-M/" + typeof(Download).Assembly.GetName().Version;
            request.AllowAutoRedirect = true;
            request.Timeout = 60000;
            request.ReadWriteTimeout = 120000;
            request.AutomaticDecompression = DecompressionMethods.None;
            if (have > 0)
                request.AddRange(have);
            HttpWebResponse response;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException e) when (e.Response is HttpWebResponse r && r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0)
            {
                // The server has no byte after the ones here: they are all of it.
                r.Dispose();
                return size < 0 || have == size;
            }
            using (response)
            using (cancel.Register(() => request.Abort()))
            {
                bool partial = response.StatusCode == HttpStatusCode.PartialContent;
                if (!partial)
                    have = 0; // the server sends all of it again
                long total = response.ContentLength >= 0 ? have + response.ContentLength : size;
                if (size >= 0 && total >= 0 && total != size)
                    throw new VMacException($"{url} is {total} bytes, not {size}: it is not the file vMac-M expects.");
                using (Stream input = response.GetResponseStream())
                using (var output = new FileStream(part, partial ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20))
                {
                    var buffer = new byte[1 << 20];
                    var last = DateTime.MinValue;
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, n);
                        have += n;
                        if (progress != null && (DateTime.UtcNow - last).TotalMilliseconds >= 250)
                        {
                            last = DateTime.UtcNow;
                            progress(have, total);
                        }
                    }
                }
                progress?.Invoke(have, total);
                return total < 0 || have >= total;
            }
        }

        /// <summary>The SHA-256 of a file, as hexadecimal digits.</summary>
        public static string Sha256(string file, Action<long, long> progress = null, CancellationToken cancel = default)
        {
            using (var sha = new SHA256Cng())
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            {
                var buffer = new byte[4 << 20];
                long done = 0, total = input.Length;
                var last = DateTime.MinValue;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    done += n;
                    if (progress != null && (DateTime.UtcNow - last).TotalMilliseconds >= 250)
                    {
                        last = DateTime.UtcNow;
                        progress(done, total);
                    }
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>A small text file, such as a list of checksums.</summary>
        public static string Text(string url, CancellationToken cancel = default)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "vMac-M/" + typeof(Download).Assembly.GetName().Version;
            request.Timeout = 60000;
            request.ReadWriteTimeout = 60000;
            try
            {
                using (cancel.Register(() => request.Abort()))
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                    return reader.ReadToEnd();
            }
            catch (WebException e)
            {
                cancel.ThrowIfCancellationRequested();
                throw new VMacException($"{url} cannot be downloaded: {e.Message}");
            }
        }
    }
}
