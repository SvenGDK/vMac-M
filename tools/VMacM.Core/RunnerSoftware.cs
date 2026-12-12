// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// The runner programs of GitHub Actions and GitLab for macOS, put into a VM: macOS downloads
    /// the release from its maker and checks it against the SHA-256 sum the maker publishes,
    /// which this PC reads from the maker's release list.
    /// </summary>
    public static class RunnerSoftware
    {
        public sealed class Release
        {
            public string Version, Url, Sha256;
        }

        /// <summary>Where a GitHub Actions runner lives in macOS, from the user's home.</summary>
        public const string GitHubFolder = "actions-runner";
        public const string GitLabProgram = "/usr/local/bin/gitlab-runner";
        const string GitLabDownloads = "https://s3.dualstack.us-east-1.amazonaws.com/gitlab-runner-downloads";

        /// <summary>The release of GitHub's runner for macOS on Apple silicon: @version, or the newest for "latest".</summary>
        public static Release GitHub(string version, CancellationToken cancel = default)
        {
            bool latest = string.IsNullOrEmpty(version) || version == "latest";
            string url = "https://api.github.com/repos/actions/runner/releases/" + (latest ? "latest" : "tags/v" + version.TrimStart('v'));
            Dictionary<string, object> d;
            try
            {
                d = Json.Parse(Download.Text(url, cancel));
            }
            catch (VMacException e)
            {
                throw new VMacException($"GitHub's list of runner releases does not answer{(latest ? "" : $", or has no version {version}")}: {e.Message}");
            }
            string tag = (d.Str("tag_name") ?? "").TrimStart('v');
            string name = $"actions-runner-osx-arm64-{tag}.tar.gz";
            var asset = (d.List("assets") ?? new List<object>()).OfType<Dictionary<string, object>>().FirstOrDefault(a => a.Str("name") == name)
                        ?? throw new VMacException($"GitHub's runner release {tag} has no file {name}.");
            // The sum stands with the file, and in the release's notes of earlier releases.
            string sum = asset.Str("digest") is string digest && digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest.Substring(7) : null;
            if (sum == null)
            {
                Match m = Regex.Match(d.Str("body") ?? "", @"BEGIN SHA osx-arm64 -->([0-9a-f]{64})<!-- END SHA osx-arm64");
                sum = m.Success ? m.Groups[1].Value : null;
            }
            if (sum == null || !Regex.IsMatch(sum, "^[0-9a-f]{64}\\z"))
                throw new VMacException($"GitHub's runner release {tag} names no SHA-256 sum for {name}: vMac-M installs no file it can't check.");
            return new Release { Version = tag, Url = asset.Str("browser_download_url"), Sha256 = sum };
        }

        /// <summary>The release of GitLab Runner for macOS on Apple silicon: @version, or the newest for "latest".</summary>
        public static Release GitLab(string version, CancellationToken cancel = default)
        {
            bool latest = string.IsNullOrEmpty(version) || version == "latest";
            string folder = GitLabDownloads + "/" + (latest ? "latest" : "v" + version.TrimStart('v'));
            const string file = "binaries/gitlab-runner-darwin-arm64";
            string sums;
            try
            {
                sums = Download.Text(folder + "/release.sha256", cancel);
            }
            catch (VMacException e)
            {
                throw new VMacException($"GitLab Runner's downloads do not answer{(latest ? "" : $", or have no version {version}")}: {e.Message}");
            }
            string sum = null;
            foreach (string line in sums.Replace("\r", "").Split('\n'))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[1].TrimStart('*') == file && Regex.IsMatch(parts[0], "^[0-9a-f]{64}\\z"))
                    sum = parts[0];
            }
            if (sum == null)
                throw new VMacException($"GitLab Runner's list of sums names no {file}: vMac-M installs no file it can't check.");
            return new Release { Version = latest ? "latest" : version.TrimStart('v'), Url = folder + "/" + file, Sha256 = sum };
        }

        /// <summary>
        /// Puts GitHub's runner into @user's home (~/actions-runner). It is not registered: a runner
        /// of vMac-M's gets its registration for one job as the job starts, and one a person sets
        /// up registers with config.sh there. Returns the version.
        /// </summary>
        public static string InstallGitHub(Vm vm, string user, string version, Action<string> status = null, Action<byte[], int> output = null,
            CancellationToken cancel = default)
        {
            if (string.IsNullOrEmpty(user) || user == "root")
                throw new VMacException("GitHub's runner does not run as root: name the macOS user it belongs to.");
            Release r = GitHub(version, cancel);
            status?.Invoke($"GitHub Actions runner {r.Version}: macOS downloads and checks it");
            const string script =
                "set -e\n" +
                "d=\"$HOME/" + GitHubFolder + "\"\n" +
                "if [ -x \"$d/run.sh\" ] && [ \"$(cat \"$d/.vmac-version\" 2>/dev/null)\" = \"$1\" ]; then echo \"version $1 is there already\"; exit 0; fi\n" +
                "mkdir -p \"$d\"; cd \"$d\"\n" +
                "/usr/bin/curl -fL --retry 3 --silent --show-error -o runner.tar.gz \"$2\"\n" +
                "echo \"$3  runner.tar.gz\" | /usr/bin/shasum -a 256 -c - >/dev/null || { echo 'The download does not have the sum GitHub names for it.' >&2; rm -f runner.tar.gz; exit 1; }\n" +
                "/usr/bin/tar xzf runner.tar.gz\n" +
                "rm -f runner.tar.gz\n" +
                "echo \"$1\" > .vmac-version\n" +
                "echo \"installed in $d\"\n";
            var c = GuestCommand.Shell(script, r.Version, r.Url, r.Sha256);
            c.User = user;
            GuestResult g = GuestRun.Run(vm, c, 3600, cancel, output, output);
            if (g.TimedOut || g.ExitCode != 0)
                throw new VMacException($"GitHub's runner was not installed in {vm.DisplayName}: {(g.TimedOut ? "the download took over an hour" : g.All)}");
            Log.Info($"{vm.Name}: GitHub Actions runner {r.Version} for {user}");
            return r.Version;
        }

        /// <summary>Puts GitLab Runner into /usr/local/bin. Returns the version it reports.</summary>
        public static string InstallGitLab(Vm vm, string version, Action<string> status = null, Action<byte[], int> output = null, CancellationToken cancel = default)
        {
            Release r = GitLab(version, cancel);
            status?.Invoke($"GitLab Runner ({r.Version}): macOS downloads and checks it");
            const string script =
                "set -e\n" +
                "p=" + GitLabProgram + "\n" +
                "if [ -x \"$p\" ] && [ \"$(/usr/bin/shasum -a 256 \"$p\" | /usr/bin/awk '{print $1}')\" = \"$2\" ]; then \"$p\" --version | /usr/bin/sed -n 's/^Version: *//p'; exit 0; fi\n" +
                "mkdir -p /usr/local/bin\n" +
                "/usr/bin/curl -fL --retry 3 --silent --show-error -o \"$p.new\" \"$1\"\n" +
                "echo \"$2  $p.new\" | /usr/bin/shasum -a 256 -c - >/dev/null || { echo 'The download does not have the sum GitLab names for it.' >&2; rm -f \"$p.new\"; exit 1; }\n" +
                "chmod 755 \"$p.new\"; mv -f \"$p.new\" \"$p\"\n" +
                "\"$p\" --version | /usr/bin/sed -n 's/^Version: *//p'\n";
            GuestResult g = GuestRun.Run(vm, GuestCommand.Shell(script, r.Url, r.Sha256), 3600, cancel);
            if (g.TimedOut || g.ExitCode != 0)
                throw new VMacException($"GitLab Runner was not installed in {vm.DisplayName}: {(g.TimedOut ? "the download took over an hour" : g.All)}");
            string installed = g.Text.Trim().Split('\n').Last().Trim();
            Log.Info($"{vm.Name}: GitLab Runner {installed}");
            return installed.Length > 0 ? installed : r.Version;
        }
    }
}
