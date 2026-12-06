// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.TemplateWizard;

namespace VMacM.VisualStudio
{
    /// <summary>
    /// The wizard of vMac-M's project templates: it makes the Xcode project or Swift package through
    /// vmacmctl xcode-new, the same code as on the command line, into the folder Visual Studio chose,
    /// and gives the template's .macproj the project's path, scheme and destination.
    /// </summary>
    public sealed class MacProjectWizard : IWizard
    {
        public void RunStarted(object automationObject, Dictionary<string, string> replacements, WizardRunKind runKind, object[] customParams)
        {
            if (runKind != WizardRunKind.AsNewProject)
                return;
            // Visual Studio passes the WizardData element's content with the template file's namespace on each element.
            string template = Regex.Match(Get(replacements, "$wizarddata$"), @"<Template\b[^>]*>\s*([^<\s]+)\s*</Template>").Groups[1].Value;
            string destination = Get(replacements, "$destinationdirectory$").TrimEnd('\\', '/');
            if (template.Length == 0 || destination.Length == 0)
                Fail("The template names no kind of project.");
            if (Vmac.Vmacmctl == null)
                Fail(Vmac.NotInstalled);
            string name = Path.GetFileName(destination);
            bool existed = Directory.Exists(destination);
            bool done = false;
            // vmacmctl makes the project in a folder of its own inside the one Visual Studio chose, and its contents
            // then move up one level: every move stays on one volume, which Directory.Move needs.
            string work = Path.Combine(destination, ".vmac-m-new-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(work);
                // Visual Studio's wait dialog shows while vmacmctl works; the UI thread keeps its messages going.
                VmacmctlResult r = ThreadHelper.JoinableTaskFactory.Run("vMac-M", $"Making {name}...", async (progress, cancel) =>
                    await Vmac.RunAsync(new[] { "xcode-new", name, "--template", template, "--folder", work, "--no-macproj", "-j" }, cancel));
                if (!r.Ok)
                    Fail(r.Message);
                var made = Vmac.Obj(new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(r.Output));
                string folder = made.Str("Folder") ?? Path.Combine(work, name);
                string project = made.Str("Project") ?? folder;
                // The values go into the XML of the .macproj.
                replacements["$macproject$"] = Xml(RelativeTo(folder, project));
                replacements["$macscheme$"] = Xml(made.Str("Scheme") ?? "");
                replacements["$macdestination$"] = Xml(DefaultDestination(template));
                foreach (string dir in Directory.GetDirectories(folder))
                    Directory.Move(dir, Path.Combine(destination, Path.GetFileName(dir)));
                foreach (string file in Directory.GetFiles(folder))
                {
                    string to = Path.Combine(destination, Path.GetFileName(file));
                    if (File.Exists(to))
                        File.Delete(to);
                    File.Move(file, to);
                }
                done = true;
            }
            catch (OperationCanceledException)
            {
                // Cancel in the wait dialog: back to the New Project dialog without a message.
                throw new WizardBackoutException();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException ||
                                      e is ArgumentException || e is System.ComponentModel.Win32Exception)
            {
                Fail(e.Message);
            }
            finally
            {
                Delete(work, false);
                // A folder this wizard made and left empty goes too, so the same name works on the next try.
                if (!done && !existed)
                    Delete(destination, true);
            }
        }

        static void Delete(string folder, bool onlyIfEmpty)
        {
            try
            {
                if (Directory.Exists(folder) && !(onlyIfEmpty && Directory.EnumerateFileSystemEntries(folder).Any()))
                    Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        static string Get(Dictionary<string, string> d, string key) => d.TryGetValue(key, out string v) ? v ?? "" : "";

        static string Xml(string s) => System.Security.SecurityElement.Escape(s) ?? "";

        static void Fail(string message)
        {
            VMacMPackage.Tell(message, true);
            throw new WizardBackoutException(message);
        }

        static string RelativeTo(string folder, string path)
        {
            string f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            string p = Path.GetFullPath(path);
            if (string.Equals(p.TrimEnd('\\') + "\\", f, StringComparison.OrdinalIgnoreCase))
                return ".";
            return p.StartsWith(f, StringComparison.OrdinalIgnoreCase) ? p.Substring(f.Length) : p;
        }

        /// <summary>
        /// Where a new project runs: an iOS app in the first simulated iPhone of the VM where it runs
        /// now, else in the iPhone 17 simulator; everything else on this Mac.
        /// </summary>
        static string DefaultDestination(string template)
        {
            if (!template.StartsWith("ios", StringComparison.Ordinal))
                return "mac";
            try
            {
                object list = ThreadHelper.JoinableTaskFactory.Run("vMac-M", "Finding a simulated iPhone...", async (progress, cancel) =>
                    await Vmac.JsonAsync(new[] { "xcode-destinations", "--no-start", "-j" }, cancel));
                var all = Vmac.List(list).Select(Vmac.Obj);
                var phone = all.Where(d => (d.Str("simulator") ?? "").Equals("true", StringComparison.OrdinalIgnoreCase) &&
                                           d.Str("platform") == "iOS" && (d.Str("name") ?? "").StartsWith("iPhone", StringComparison.Ordinal))
                    .OrderByDescending(OsVersion).ThenByDescending(d => d.Str("name"), StringComparer.Ordinal)
                    .FirstOrDefault();
                if (phone != null)
                    return "simulator:" + phone.Str("name");
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException || e is OperationCanceledException)
            {
                // No VM to ask, or a cancel in the wait dialog: the project gets the usual simulator.
            }
            return "simulator:iPhone 17";
        }

        /// <summary>A device's system version as a number, so that 27.0 comes after 9.0; 0.0 where it has none.</summary>
        static Version OsVersion(Dictionary<string, object> device)
        {
            string s = (device.Str("os") ?? "").Trim();
            if (s.IndexOf('.') < 0)
                s += ".0";
            return Version.TryParse(s, out Version v) ? v : new Version(0, 0);
        }

        public void ProjectFinishedGenerating(EnvDTE.Project project)
        {
        }

        public void ProjectItemFinishedGenerating(EnvDTE.ProjectItem projectItem)
        {
        }

        public bool ShouldAddProjectItem(string filePath) => true;

        public void BeforeOpeningFile(EnvDTE.ProjectItem projectItem)
        {
        }

        public void RunFinished()
        {
        }
    }
}
