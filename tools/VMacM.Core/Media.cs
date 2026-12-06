// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace VMacM
{
    /// <summary>A format the converter makes.</summary>
    public sealed class MediaPreset
    {
        public string Id;
        public string Title;
        public string Extension;
        public bool AudioOnly;
        public string[] Arguments;
    }

    /// <summary>What the downloader keeps of a video.</summary>
    public enum MediaKind
    {
        /// <summary>H.264 and AAC in MP4: plays in macOS, iOS and Windows as it is.</summary>
        Video,
        /// <summary>The best video and sound the site has, whatever their formats, in MKV.</summary>
        BestVideo,
        /// <summary>The sound alone, as AAC in M4A.</summary>
        Audio,
        /// <summary>The sound alone, as MP3.</summary>
        Mp3,
    }

    /// <summary>
    /// Media download and conversion: yt-dlp downloads videos and sound from web sites, and FFmpeg
    /// converts files into formats macOS and iOS play and edit. vMac-M downloads both at their first
    /// use from their projects' releases on GitHub, and checks each file against the release's
    /// list of SHA-256 sums.
    /// </summary>
    public static class Media
    {
        public static string ToolsFolder => Path.Combine(Paths.Data, "media");
        public static string YtDlp => Path.Combine(ToolsFolder, "yt-dlp.exe");
        public static string Ffmpeg => Path.Combine(ToolsFolder, "ffmpeg.exe");
        public static string Ffprobe => Path.Combine(ToolsFolder, "ffprobe.exe");
        static string VersionsFile => Path.Combine(ToolsFolder, "versions.txt");

        const string YtDlpReleases = "https://github.com/yt-dlp/yt-dlp/releases";
        const string FfmpegReleases = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";

        public static bool HasTools => File.Exists(YtDlp) && File.Exists(Ffmpeg) && File.Exists(Ffprobe);

        public static readonly MediaPreset[] Presets =
        {
            new MediaPreset
            {
                Id = "mp4", Title = "MP4 video (H.264): plays everywhere", Extension = ".mp4",
                Arguments = new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k",
                    "-movflags", "+faststart", "-sn", "-dn" },
            },
            new MediaPreset
            {
                Id = "hevc", Title = "MP4 video (HEVC): half the size, for Apple devices", Extension = ".mp4",
                Arguments = new[] { "-c:v", "libx265", "-preset", "medium", "-crf", "24", "-tag:v", "hvc1", "-pix_fmt", "yuv420p", "-c:a", "aac",
                    "-b:a", "192k", "-movflags", "+faststart", "-sn", "-dn" },
            },
            new MediaPreset
            {
                Id = "prores", Title = "MOV video (ProRes 422): for Final Cut Pro and iMovie", Extension = ".mov",
                Arguments = new[] { "-c:v", "prores_ks", "-profile:v", "2", "-vendor", "apl0", "-pix_fmt", "yuv422p10le", "-c:a", "pcm_s16le",
                    "-sn", "-dn" },
            },
            new MediaPreset
            {
                Id = "gif", Title = "Animated GIF, 640 pixels wide at most", Extension = ".gif",
                Arguments = new[] { "-an", "-sn", "-dn", "-vf",
                    "fps=12,scale='min(640,iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4",
                    "-loop", "0" },
            },
            new MediaPreset
            {
                Id = "m4a", Title = "M4A sound (AAC)", Extension = ".m4a", AudioOnly = true,
                Arguments = new[] { "-vn", "-sn", "-dn", "-c:a", "aac", "-b:a", "256k", "-movflags", "+faststart" },
            },
            new MediaPreset
            {
                Id = "alac", Title = "M4A sound (Apple Lossless)", Extension = ".m4a", AudioOnly = true,
                Arguments = new[] { "-vn", "-sn", "-dn", "-c:a", "alac" },
            },
            new MediaPreset
            {
                Id = "mp3", Title = "MP3 sound", Extension = ".mp3", AudioOnly = true,
                Arguments = new[] { "-vn", "-sn", "-dn", "-c:a", "libmp3lame", "-q:a", "2" },
            },
            new MediaPreset
            {
                Id = "wav", Title = "WAV sound", Extension = ".wav", AudioOnly = true,
                Arguments = new[] { "-vn", "-sn", "-dn", "-c:a", "pcm_s16le" },
            },
        };

        public static MediaPreset Preset(string id) =>
            Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ??
            throw new VMacException($"The converter has no format {id}. These are: {string.Join(", ", Presets.Select(p => p.Id))}.");

        /// <summary>yt-dlp's and FFmpeg's versions here, or null where they are not here yet.</summary>
        public static Dictionary<string, string> Versions()
        {
            var d = new Dictionary<string, string>();
            if (File.Exists(VersionsFile))
                foreach (string line in File.ReadAllLines(VersionsFile))
                {
                    int sp = line.IndexOf(' ');
                    if (sp > 0)
                        d[line.Substring(0, sp)] = line.Substring(sp + 1).Trim();
                }
            return d;
        }

        static void SaveVersions(Dictionary<string, string> d) =>
            File.WriteAllLines(VersionsFile, d.OrderBy(kv => kv.Key).Select(kv => kv.Key + " " + kv.Value));

        /// <summary>
        /// Downloads yt-dlp and FFmpeg where they are not here, or their newer releases with
        /// @update. Returns whether something changed.
        /// </summary>
        public static bool InstallTools(bool update = false, Action<string, double> progress = null, CancellationToken cancel = default)
        {
            Directory.CreateDirectory(ToolsFolder);
            var versions = Versions();
            bool changed = false;

            if (!File.Exists(YtDlp) || update)
            {
                progress?.Invoke("Looking for yt-dlp's newest release", -1);
                string tag = LatestYtDlpTag(cancel);
                if (!File.Exists(YtDlp) || !versions.TryGetValue("yt-dlp", out string have) || have != tag)
                {
                    string base_ = $"{YtDlpReleases}/download/{tag}/";
                    string sum = Sum(Download.Text(base_ + "SHA2-256SUMS", cancel), "yt-dlp.exe") ??
                                 throw new VMacException($"yt-dlp's release {tag} lists no yt-dlp.exe.");
                    string next = YtDlp + ".new";
                    Download.File(base_ + "yt-dlp.exe", next, -1, sum,
                        (done, total) => progress?.Invoke($"Downloading yt-dlp {tag}", total > 0 ? done * 100.0 / total : -1), cancel);
                    Replace(next, YtDlp);
                    versions["yt-dlp"] = tag;
                    SaveVersions(versions);
                    changed = true;
                    Log.Info($"yt-dlp {tag} is here");
                }
            }

            if (!File.Exists(Ffmpeg) || !File.Exists(Ffprobe) || update)
            {
                for (int attempt = 1; ; attempt++)
                {
                    progress?.Invoke("Looking for FFmpeg's newest release", -1);
                    string sums = Download.Text(FfmpegReleases + "checksums.sha256", cancel);
                    (string zipName, string sum) = NewestFfmpeg(sums);
                    if (File.Exists(Ffmpeg) && File.Exists(Ffprobe) && versions.TryGetValue("ffmpeg-zip", out string had) && had == sum)
                        break;
                    string zip = Path.Combine(ToolsFolder, zipName);
                    try
                    {
                        Download.File(FfmpegReleases + zipName, zip, -1, sum,
                            (done, total) => progress?.Invoke($"Downloading FFmpeg ({zipName})", total > 0 ? done * 100.0 / total : -1), cancel);
                    }
                    catch (VMacException) when (attempt < 3)
                    {
                        // The project replaces its builds each day: the list and the file may have
                        // been of two builds. The next round reads the list again.
                        continue;
                    }
                    progress?.Invoke("Unpacking FFmpeg", -1);
                    using (ZipArchive archive = ZipFile.OpenRead(zip))
                    {
                        foreach (string name in new[] { "ffmpeg.exe", "ffprobe.exe", "LICENSE.txt" })
                        {
                            ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e =>
                                string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) && (name == "LICENSE.txt" || e.FullName.Contains("/bin/")));
                            if (entry == null)
                            {
                                if (name == "LICENSE.txt")
                                    continue;
                                throw new VMacException($"{zipName} holds no {name}.");
                            }
                            string target = Path.Combine(ToolsFolder, name == "LICENSE.txt" ? "FFmpeg-LICENSE.txt" : name);
                            entry.ExtractToFile(target + ".new", true);
                            Replace(target + ".new", target);
                        }
                    }
                    File.Delete(zip);
                    versions["ffmpeg"] = FfmpegVersion() ?? zipName;
                    versions["ffmpeg-zip"] = sum;
                    SaveVersions(versions);
                    changed = true;
                    Log.Info($"FFmpeg {versions["ffmpeg"]} is here");
                    break;
                }
            }
            return changed;
        }

        static void Replace(string next, string target)
        {
            if (File.Exists(target))
                File.Delete(target);
            File.Move(next, target);
        }

        /// <summary>The newest release's tag, which github.com names where it sends the request for "latest".</summary>
        static string LatestYtDlpTag(CancellationToken cancel)
        {
            var request = (HttpWebRequest)WebRequest.Create(YtDlpReleases + "/latest");
            request.AllowAutoRedirect = false;
            request.Method = "HEAD";
            request.UserAgent = "vMac-M";
            request.Timeout = 60000;
            try
            {
                using (cancel.Register(() => request.Abort()))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    string location = response.Headers[HttpResponseHeader.Location] ?? "";
                    Match m = Regex.Match(location, @"/releases/tag/([A-Za-z0-9._-]+)$");
                    if (!m.Success)
                        throw new VMacException("GitHub names no newest release of yt-dlp.");
                    return m.Groups[1].Value;
                }
            }
            catch (WebException e)
            {
                cancel.ThrowIfCancellationRequested();
                throw new VMacException("GitHub does not answer: " + e.Message);
            }
        }

        /// <summary>The checksum a list of SHA-256 sums gives a file.</summary>
        static string Sum(string sums, string file)
        {
            foreach (string line in sums.Split('\n'))
            {
                Match m = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
                if (m.Success && m.Groups[2].Value.Trim() == file)
                    return m.Groups[1].Value.ToLowerInvariant();
            }
            return null;
        }

        /// <summary>The newest release build of FFmpeg for 64-bit Windows, static, or the newest of all.</summary>
        static (string name, string sum) NewestFfmpeg(string sums)
        {
            var release = new Regex(@"^ffmpeg-n(\d+)\.(\d+)-latest-win64-gpl-\d+\.\d+\.zip$");
            (string name, string sum) best = (null, null);
            Version bestVersion = null;
            foreach (string line in sums.Split('\n'))
            {
                Match m = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(\S+)$");
                if (!m.Success)
                    continue;
                Match r = release.Match(m.Groups[2].Value);
                if (!r.Success)
                    continue;
                var v = new Version(int.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(r.Groups[2].Value, CultureInfo.InvariantCulture));
                if (bestVersion == null || v > bestVersion)
                {
                    bestVersion = v;
                    best = (m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant());
                }
            }
            if (best.name != null)
                return best;
            string master = Sum(sums, "ffmpeg-master-latest-win64-gpl.zip");
            return master != null ? ("ffmpeg-master-latest-win64-gpl.zip", master) : throw new VMacException("FFmpeg's builds list no build for 64-bit Windows.");
        }

        static string FfmpegVersion()
        {
            try
            {
                RunResult r = Run.Program(Ffmpeg, new[] { "-hide_banner", "-version" }, timeout: TimeSpan.FromSeconds(30));
                Match m = Regex.Match(r.Output, @"ffmpeg version (\S+)");
                return m.Success ? m.Groups[1].Value : null;
            }
            catch (Exception e) when (e is VMacException || e is System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        static void NeedTools()
        {
            if (!HasTools)
                throw new VMacException("yt-dlp and FFmpeg are not here yet: \"vmacmsrvctl media-tools\" downloads them.");
        }

        // ------------------------------------------------------------ download

        /// <summary>Downloads a video or its sound into @folder; the files it made.</summary>
        public static List<string> DownloadMedia(string url, string folder, MediaKind kind, bool playlist = false,
            Action<string, double> progress = null, CancellationToken cancel = default)
        {
            NeedTools();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new VMacException("Give the address of a web page, starting with https://.");
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
            // yt-dlp takes a file of the folder with the name it would give for its own download, and
            // deletes it after taking the sound out: an earlier download was gone. Each download goes
            // through a hidden folder of its own beside them; the same address and kind take the same
            // one, so that a download that broke off goes on where it stopped.
            string work;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                work = Path.Combine(folder, ".vMac-M " + BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    $"{url}\n{kind}\n{playlist}"))).Replace("-", "").Substring(0, 12));
            Directory.CreateDirectory(work);
            File.SetAttributes(work, File.GetAttributes(work) | FileAttributes.Hidden);
            var args = new List<string>
            {
                "--ignore-config", "--color", "never", "--newline", "--progress", "--no-mtime", "--windows-filenames",
                playlist ? "--yes-playlist" : "--no-playlist",
                "--ffmpeg-location", ToolsFolder,
                "--progress-template", "download:vmac-progress %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s",
                "--print", "after_move:vmac-file %(filepath)s",
                "-P", work, "-o", "%(title).150B [%(id)s].%(ext)s",
            };
            switch (kind)
            {
                case MediaKind.Video:
                    // H.264 and AAC where the site has them; else the best, which FFmpeg converts.
                    args.AddRange(new[] { "-f", "bv*[vcodec^=avc1]+ba[acodec^=mp4a]/b[vcodec^=avc1][acodec^=mp4a]/bv*+ba/b", "--merge-output-format", "mp4",
                        "--recode-video", "mp4" });
                    break;
                case MediaKind.BestVideo:
                    args.AddRange(new[] { "-f", "bv*+ba/b", "--merge-output-format", "mkv" });
                    break;
                case MediaKind.Audio:
                    args.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "m4a", "--audio-quality", "0" });
                    break;
                case MediaKind.Mp3:
                    args.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
                    break;
            }
            args.Add("--");
            args.Add(url);
            var files = new List<string>();
            string lastError = null;
            int part = 0;
            double lastPercent = -1;
            // yt-dlp prints file names as UTF-8 only where Python is told so.
            var env = new Dictionary<string, string> { ["PYTHONUTF8"] = "1", ["PYTHONIOENCODING"] = "utf-8" };
            RunResult r = Run.Program(YtDlp, args, env, line =>
            {
                if (line.StartsWith("vmac-progress ", StringComparison.Ordinal))
                {
                    string[] p = line.Split(' ');
                    long done = ParseLong(p.ElementAtOrDefault(1)), total = ParseLong(p.ElementAtOrDefault(2));
                    if (total <= 0)
                        total = ParseLong(p.ElementAtOrDefault(3));
                    double percent = total > 0 ? Math.Min(100, done * 100.0 / total) : -1;
                    if (percent >= 0 && percent + 1 < lastPercent)
                        part++; // the next file: the sound after the video
                    lastPercent = percent;
                    progress?.Invoke(part == 0 ? "Downloading" : $"Downloading part {part + 1}", percent);
                }
                else if (line.StartsWith("vmac-file ", StringComparison.Ordinal))
                {
                    files.Add(line.Substring(10).Trim());
                }
                else if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                {
                    lastError = line.Substring(6).Trim();
                }
                else if (line.Contains("[Merger]") || line.Contains("[ExtractAudio]") || line.Contains("[VideoConvertor]"))
                {
                    progress?.Invoke("Putting the file together", -1);
                }
            }, cancel: cancel, workingDir: work);
            if (r.ExitCode != 0 || files.Count == 0)
                throw new VMacException("The download did not work: " + (lastError ?? Reims.Clean(r.Errors).Split('\n').LastOrDefault() ?? "yt-dlp ended with " + r.ExitCode));
            // Into the folder, under names no file there has yet
            var placed = new List<string>();
            foreach (string file in files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
                string target = Path.Combine(folder, name + ext);
                for (int i = 2; File.Exists(target); i++)
                    target = Path.Combine(folder, $"{name} ({i}){ext}");
                File.Move(file, target);
                placed.Add(target);
            }
            try
            {
                Directory.Delete(work, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"download: {work} stays: {e.Message}");
            }
            Log.Info($"downloaded {string.Join(", ", placed)}");
            return placed;
        }

        static long ParseLong(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n :
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? (long)d : -1;

        // ------------------------------------------------------------- convert

        /// <summary>The file a conversion writes: beside @input, under a name no file has yet.</summary>
        public static string OutputFor(string input, MediaPreset preset)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(input));
            string name = Path.GetFileNameWithoutExtension(input);
            string target = Path.Combine(dir, name + preset.Extension);
            for (int i = 2; File.Exists(target) || string.Equals(target, Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase); i++)
                target = Path.Combine(dir, $"{name} ({i}){preset.Extension}");
            return target;
        }

        /// <summary>Converts a video or sound file; the file it wrote.</summary>
        public static string Convert(string input, string presetId, string output = null, Action<string, double> progress = null,
            CancellationToken cancel = default)
        {
            NeedTools();
            if (!File.Exists(input))
                throw new VMacException($"There is no file {input}.");
            MediaPreset preset = Preset(presetId);
            output = string.IsNullOrWhiteSpace(output) ? OutputFor(input, preset) : Path.GetFullPath(output);
            if (string.Equals(Path.GetFullPath(input), output, StringComparison.OrdinalIgnoreCase))
                throw new VMacException("The converted file needs a name of its own.");
            double seconds = Duration(input);
            var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", Path.GetFullPath(input) };
            args.AddRange(preset.Arguments);
            args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
            var errors = new List<string>();
            RunResult r = Run.Program(Ffmpeg, args, null, line =>
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) || line.StartsWith("out_time_ms=", StringComparison.Ordinal))
                {
                    // Both count microseconds.
                    long us = ParseLong(line.Substring(line.IndexOf('=') + 1));
                    if (us >= 0)
                        progress?.Invoke("Converting", seconds > 0 ? Math.Min(100, us / 10000.0 / seconds) : -1);
                }
                else if (line.StartsWith("progress=end", StringComparison.Ordinal))
                    progress?.Invoke("Converting", 100);
                else if (!line.Contains("=") && line.Trim().Length > 0)
                    errors.Add(line.Trim());
            }, cancel: cancel);
            if (r.ExitCode != 0)
            {
                try
                {
                    if (File.Exists(output))
                        File.Delete(output);
                }
                catch (IOException)
                {
                }
                throw new VMacException("FFmpeg could not convert the file: " + (errors.LastOrDefault() ?? "it ended with " + r.ExitCode));
            }
            Log.Info($"converted {input} to {output}");
            return output;
        }

        /// <summary>A file's length in seconds, or 0 where FFmpeg does not know it.</summary>
        public static double Duration(string input)
        {
            RunResult r = Run.Program(Ffprobe, new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1",
                Path.GetFullPath(input) }, timeout: TimeSpan.FromMinutes(2));
            return double.TryParse(r.Output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : 0;
        }
    }
}
