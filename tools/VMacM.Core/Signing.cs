// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// The signing certificates and provisioning profiles of one build, as a build agent hands
    /// them over: each is a file of Windows, or the name of an environment variable that holds
    /// the file in Base64, as CI systems keep secrets.
    /// </summary>
    public sealed class SigningOptions
    {
        /// <summary>Each: a .p12 file, NAME or env:NAME of a variable with its Base64, or "auto".</summary>
        public List<string> Certificates = new List<string>();
        /// <summary>The name of the variable with the certificates' password; null: looked for by name.</summary>
        public string Password;
        /// <summary>Each: a .mobileprovision or .provisionprofile file, or NAME or env:NAME of a variable with its Base64.</summary>
        public List<string> Profiles = new List<string>();

        /// <summary>Certificates and profiles a program hands over as they are, such as the control plane from a request's body.</summary>
        public List<Certificate> GivenCertificates = new List<Certificate>();
        public List<Profile> GivenProfiles = new List<Profile>();

        public bool Any => Certificates.Count > 0 || Profiles.Count > 0 || GivenCertificates.Count > 0 || GivenProfiles.Count > 0;

        /// <summary>The variables "auto" reads: VMACM_CERTIFICATE, VMACM_CERTIFICATE_2 and so on, with _PASSWORD after each.</summary>
        public const string AutoCertificate = "VMACM_CERTIFICATE";
        public const string AutoProfile = "VMACM_PROVISIONING_PROFILE";
        /// <summary>The name CI guides give the password's variable; read where no other names one.</summary>
        const string UsualPassword = "P12_PASSWORD";

        public sealed class Certificate
        {
            public byte[] Data;
            public string Password = "";
            /// <summary>Where it came from, for messages: a file's name or a variable's, never its content.</summary>
            public string From;
        }

        public sealed class Profile
        {
            public byte[] Data;
            public string From;
        }

        static string Variable(string name) => Environment.GetEnvironmentVariable(name);

        /// <summary>A file's bytes, or what a variable's Base64 holds; @fromVariable says which it was.</summary>
        static byte[] Read(string value, string what, out string variable)
        {
            variable = null;
            if (value.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
                variable = value.Substring(4).Trim();
            else if (File.Exists(value))
                return File.ReadAllBytes(value);
            else if (Variable(value) != null)
                variable = value;
            else
                throw new VMacException($"There is no file {value} and no environment variable {value} for {what}.");
            string text = Variable(variable);
            if (string.IsNullOrWhiteSpace(text))
                throw new VMacException($"The environment variable {variable} is empty or not set: it should hold {what} in Base64." + Wsl.VariableHint(variable));
            try
            {
                // Base64 with line breaks, as `base64` prints it, and without padding
                var clean = new StringBuilder(text.Length);
                foreach (char c in text)
                    if (!char.IsWhiteSpace(c))
                        clean.Append(c == '-' ? '+' : c == '_' ? '/' : c);
                while (clean.Length % 4 != 0)
                    clean.Append('=');
                return Convert.FromBase64String(clean.ToString());
            }
            catch (FormatException)
            {
                throw new VMacException($"The environment variable {variable} holds no Base64: it should hold {what} as `base64 FILE` prints it.");
            }
        }

        /// <summary>Reads the certificates and their passwords. Nothing of them reaches a log or a command line.</summary>
        public List<Certificate> ReadCertificates()
        {
            var list = new List<Certificate>(GivenCertificates);
            foreach (Certificate given in GivenCertificates)
                if (given.Data == null || given.Data.Length < 16 || given.Data[0] != 0x30)
                    throw new VMacException($"{given.From ?? "A certificate"} holds no .p12 file.");
            var values = new List<string>();
            foreach (string v in Certificates)
            {
                if (!string.Equals(v, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    values.Add(v);
                    continue;
                }
                bool any = Variable(AutoCertificate) != null || Variable(AutoProfile) != null;
                for (int i = 2; i <= 9 && !any; i++)
                    any = Variable(AutoCertificate + "_" + i) != null || Variable(AutoProfile + "_" + i) != null;
                if (!any)
                    throw new VMacException($"--keychain-cert auto reads the environment variables {AutoCertificate} (a .p12 file in Base64), " +
                                            $"{AutoCertificate}_PASSWORD and {AutoProfile}; further ones end in _2, _3 and so on. None of them is set.");
                if (Variable(AutoCertificate) != null)
                    values.Add("env:" + AutoCertificate);
                for (int i = 2; i <= 9; i++)
                    if (Variable(AutoCertificate + "_" + i) != null)
                        values.Add("env:" + AutoCertificate + "_" + i);
            }
            foreach (string v in values)
            {
                byte[] data = Read(v, "a certificate (.p12)", out string variable);
                // A PKCS #12 file is a DER sequence.
                if (data.Length < 16 || data[0] != 0x30)
                    throw new VMacException($"{variable ?? v} holds no .p12 file: export the certificate with its private key from Keychain Access as .p12.");
                string password = null;
                if (Password != null)
                {
                    string name = (Password.StartsWith("env:", StringComparison.OrdinalIgnoreCase) ? Password.Substring(4) : Password).Trim();
                    password = Variable(name) ?? throw new VMacException($"The environment variable {name}, for the certificate's password, is not set." + Wsl.VariableHint(name));
                }
                else if (variable != null && Variable(variable + "_PASSWORD") != null)
                    password = Variable(variable + "_PASSWORD");
                else if (Variable(UsualPassword) != null)
                    password = Variable(UsualPassword);
                list.Add(new Certificate { Data = data, Password = password ?? "", From = variable ?? Path.GetFileName(v) });
            }
            return list;
        }

        public List<Profile> ReadProfiles()
        {
            var values = new List<string>(Profiles);
            if (Certificates.Any(c => string.Equals(c, "auto", StringComparison.OrdinalIgnoreCase)))
            {
                if (Variable(AutoProfile) != null)
                    values.Add("env:" + AutoProfile);
                for (int i = 2; i <= 9; i++)
                    if (Variable(AutoProfile + "_" + i) != null)
                        values.Add("env:" + AutoProfile + "_" + i);
            }
            var list = new List<Profile>(GivenProfiles);
            foreach (string v in values)
            {
                byte[] data = Read(v, "a provisioning profile", out string variable);
                if (data.Length < 64)
                    throw new VMacException($"{variable ?? v} holds no provisioning profile.");
                list.Add(new Profile { Data = data, From = variable ?? Path.GetFileName(v) });
            }
            return list;
        }
    }

    /// <summary>
    /// A keychain of macOS for one job: made as the job starts, unlocked, with the job's signing
    /// certificates in it and first in the user's list of keychains, so that codesign and
    /// xcodebuild find the identities and ask nothing; the provisioning profiles go where Xcode
    /// looks for them. As the job ends, the keychain is deleted, the list is as before, and the
    /// profiles this put there are gone. The keychain's password is made in macOS and never
    /// leaves it.
    /// </summary>
    public sealed class SigningSession : IDisposable
    {
        readonly Vm vm;
        readonly string user;
        readonly string id;
        bool ended;

        /// <summary>The keychain's path in macOS.</summary>
        public string Keychain { get; private set; }
        /// <summary>The identities in it, as security names them, for the job's log.</summary>
        public List<string> Identities { get; } = new List<string>();
        public int Profiles { get; private set; }

        /// <summary>What a job's programs learn: where the keychain is.</summary>
        public Dictionary<string, string> Env => new Dictionary<string, string> { ["VMACM_KEYCHAIN"] = Keychain };

        SigningSession(Vm vm, string user, string id)
        {
            this.vm = vm;
            this.user = user;
            this.id = id;
        }

        /// <summary>
        /// $1: the folder with cert-N.p12, cert-N.pass and profile-N; $2: the job's ID. Prints the
        /// keychain's path, then "identity: NAME" and "profile: UUID" lines.
        /// </summary>
        const string BeginScript = @"set -e
in=$1; id=$2
state=""$HOME/Library/Caches/vMac-M/signing/$id""
kc=""$HOME/Library/Keychains/vmac-job-$id.keychain-db""
mkdir -p ""$state"" ""$HOME/Library/Keychains""
chmod 700 ""$state""
# What an earlier job left where its program was cut off: older than a day.
find ""$HOME/Library/Keychains"" -maxdepth 1 -name 'vmac-job-*.keychain-db' -mtime +1 2>/dev/null | while IFS= read -r old; do
  security delete-keychain ""$old"" 2>/dev/null || rm -f ""$old""
done
pw=$(openssl rand -hex 24)
security create-keychain -p ""$pw"" ""$kc""
# No lock after a time or at sleep: the job may run for hours.
security set-keychain-settings ""$kc""
security unlock-keychain -p ""$pw"" ""$kc""
n=0
for c in ""$in""/cert-*.p12; do
  [ -f ""$c"" ] || continue
  p=''
  [ -f ""${c%.p12}.pass"" ] && p=$(cat ""${c%.p12}.pass"")
  if ! security import ""$c"" -k ""$kc"" -P ""$p"" -f pkcs12 -T /usr/bin/codesign -T /usr/bin/security -T /usr/bin/productbuild -T /usr/bin/productsign >/dev/null 2>""$state/import.err""; then
    echo ""macOS did not take certificate $((n + 1)): $(tr '\n' ' ' < ""$state/import.err"")"" >&2
    security delete-keychain ""$kc"" 2>/dev/null || true
    rm -rf ""$state"" ""$in""
    exit 3
  fi
  n=$((n + 1))
done
if [ $n -gt 0 ]; then
  # codesign may use the keys without a question at the screen.
  security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k ""$pw"" ""$kc"" >/dev/null 2>&1 || true
fi
# First in the user's list, before the keychains that were there.
security list-keychains -d user | sed 's/^ *""//; s/""$//' > ""$state/list.before""
set --
while IFS= read -r k; do [ -n ""$k"" ] && [ ""$k"" != ""$kc"" ] && set -- ""$@"" ""$k""; done < ""$state/list.before""
security list-keychains -d user -s ""$kc"" ""$@""
echo ""$kc"" > ""$state/keychain""
echo ""$kc""
security find-identity -p codesigning ""$kc"" 2>/dev/null | sed -n 's/^ *[0-9]*) [0-9A-F]* ""\(.*\)"".*/identity: \1/p' | sort -u
: > ""$state/profiles""
for f in ""$in""/profile-*; do
  [ -f ""$f"" ] || continue
  plist=""$state/profile.plist""
  security cms -D -i ""$f"" -o ""$plist"" 2>/dev/null || { echo ""$(basename ""$f"") is no provisioning profile"" >&2; continue; }
  uuid=$(/usr/libexec/PlistBuddy -c 'Print :UUID' ""$plist"" 2>/dev/null) || continue
  # A profile for Mac apps names the platform OSX, and Xcode knows it by another ending.
  ext=mobileprovision
  /usr/libexec/PlistBuddy -c 'Print :Platform' ""$plist"" 2>/dev/null | grep -q OSX && ext=provisionprofile
  for dir in ""$HOME/Library/MobileDevice/Provisioning Profiles"" ""$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles""; do
    mkdir -p ""$dir""
    # One that was there before this job stays after it.
    [ -e ""$dir/$uuid.$ext"" ] || echo ""$dir/$uuid.$ext"" >> ""$state/profiles""
    cp ""$f"" ""$dir/$uuid.$ext""
  done
  echo ""profile: $uuid""
  rm -f ""$plist""
done
rm -rf ""$in""
";

        /// <summary>$1: the job's ID. Takes away what BeginScript made; it runs again without harm.</summary>
        const string EndScript = @"id=$1
state=""$HOME/Library/Caches/vMac-M/signing/$id""
kc=""$HOME/Library/Keychains/vmac-job-$id.keychain-db""
if [ -f ""$state/list.before"" ]; then
  set --
  while IFS= read -r k; do [ -n ""$k"" ] && [ ""$k"" != ""$kc"" ] && set -- ""$@"" ""$k""; done < ""$state/list.before""
  security list-keychains -d user -s ""$@"" >/dev/null 2>&1
fi
security delete-keychain ""$kc"" 2>/dev/null || rm -f ""$kc""
if [ -f ""$state/profiles"" ]; then
  while IFS= read -r f; do [ -n ""$f"" ] && rm -f ""$f""; done < ""$state/profiles""
fi
rm -rf ""$state""
[ ! -e ""$kc"" ]
";

        /// <summary>
        /// Puts the job's certificates and profiles into macOS for @user (null: root) and returns
        /// the session, whose Dispose takes them away again. The files travel through macOS's
        /// guest agent into a folder only that user reads, which the script removes.
        /// </summary>
        public static SigningSession Begin(Vm vm, string user, SigningOptions options, CancellationToken cancel = default)
        {
            List<SigningOptions.Certificate> certificates = options.ReadCertificates();
            List<SigningOptions.Profile> profiles = options.ReadProfiles();
            if (certificates.Count == 0 && profiles.Count == 0)
                throw new VMacException("Name a certificate (--keychain-cert) or a provisioning profile (--provisioning-profile).");
            bool root = string.IsNullOrEmpty(user) || user == "root";
            string id = Guid.NewGuid().ToString("n").Substring(0, 12);
            string folder = "/private/tmp/vmac-m-signing-" + id;
            using (var qga = new QgaClient(vm, 30000))
            {
                qga.MustShell($"/bin/mkdir -m 700 {folder}", "Making the folder for the certificates");
                for (int i = 0; i < certificates.Count; i++)
                {
                    qga.WriteFile($"{folder}/cert-{i + 1}.p12", certificates[i].Data, "0600");
                    if (certificates[i].Password.Length > 0)
                        qga.WriteFile($"{folder}/cert-{i + 1}.pass", Encoding.UTF8.GetBytes(certificates[i].Password), "0600");
                }
                for (int i = 0; i < profiles.Count; i++)
                    qga.WriteFile($"{folder}/profile-{i + 1}", profiles[i].Data, "0600");
                if (!root)
                    qga.MustShell($"/usr/sbin/chown -R {QgaClient.ShellQuote(user)} {folder}", "Handing the certificates to " + user);
            }
            var session = new SigningSession(vm, root ? null : user, id);
            GuestResult r;
            try
            {
                r = GuestRun.Run(vm, new GuestCommand("/bin/sh", "-c", BeginScript.Replace("\r\n", "\n"), "sh", folder, id) { User = session.user }, 300, cancel);
            }
            catch
            {
                session.RemoveInput(folder);
                session.Dispose();
                throw;
            }
            if (r.TimedOut || r.ExitCode != 0)
            {
                session.RemoveInput(folder);
                session.Dispose();
                string why = r.TimedOut ? "macOS took too long" : r.ErrorText.Trim();
                if (why.IndexOf("MAC verification failed", StringComparison.OrdinalIgnoreCase) >= 0 || why.IndexOf("passphrase", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    why.IndexOf("SecKeychainItemImport", StringComparison.OrdinalIgnoreCase) >= 0)
                    why = why.TrimEnd('.', ' ') + ". The password may be wrong: name its environment variable with --keychain-cert-password.";
                throw new VMacException($"The signing keychain could not be made in {vm.DisplayName}: {why}");
            }
            foreach (string line in r.Text.Replace("\r", "").Split('\n'))
            {
                if (line.StartsWith("identity: ", StringComparison.Ordinal))
                    session.Identities.Add(line.Substring(10).Trim());
                else if (line.StartsWith("profile: ", StringComparison.Ordinal))
                    session.Profiles++;
                else if (line.StartsWith("/", StringComparison.Ordinal) && session.Keychain == null)
                    session.Keychain = line.Trim();
            }
            Log.Info($"{vm.Name}: signing keychain for {(root ? "root" : user)}: {certificates.Count} certificates " +
                     $"({string.Join(", ", certificates.Select(c => c.From))}), {session.Identities.Count} identities, {session.Profiles} profiles");
            return session;
        }

        void RemoveInput(string folder)
        {
            try
            {
                using (var qga = new QgaClient(vm, 15000))
                    qga.Shell($"/bin/rm -rf {folder}", 30000);
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
            }
        }

        /// <summary>What the job's log says of the keychain: names of identities, no secrets.</summary>
        public string Summary =>
            (Identities.Count == 0 ? "no signing identity" : Identities.Count == 1 ? "1 signing identity (" + Identities[0] + ")" :
                Identities.Count + " signing identities (" + string.Join(", ", Identities) + ")") +
            (Profiles == 1 ? " and 1 provisioning profile" : Profiles > 1 ? $" and {Profiles} provisioning profiles" : "");

        /// <summary>Deletes the keychain and the profiles, and gives the user's list of keychains back as it was.</summary>
        public void Dispose()
        {
            if (ended)
                return;
            ended = true;
            if (!vm.IsRunning)
                return; // the VM is gone, and the keychain with it
            try
            {
                GuestResult r = GuestRun.Run(vm, new GuestCommand("/bin/sh", "-c", EndScript.Replace("\r\n", "\n"), "sh", id) { User = user }, 120);
                if (r.ExitCode != 0)
                    Log.Warn($"{vm.Name}: the signing keychain of job {id} may be left in macOS: {r.All}");
                else
                    Log.Info($"{vm.Name}: signing keychain of job {id} deleted");
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
                Log.Warn($"{vm.Name}: the signing keychain of job {id} may be left in macOS: {e.Message}");
            }
        }
    }
}
