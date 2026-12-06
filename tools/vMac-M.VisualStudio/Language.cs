// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using Task = System.Threading.Tasks.Task;

namespace VMacM.VisualStudio
{
    /// <summary>Swift and Objective-C in Visual Studio's editor: their content types and file extensions.</summary>
    public static class MacContentTypes
    {
        public const string Swift = "swift";
        public const string ObjectiveC = "objective-c";

        [Export]
        [Name(Swift)]
        [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
        internal static ContentTypeDefinition SwiftDefinition = null;

        [Export]
        [Name(ObjectiveC)]
        [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
        internal static ContentTypeDefinition ObjectiveCDefinition = null;

        [Export]
        [FileExtension(".swift")]
        [ContentType(Swift)]
        internal static FileExtensionToContentTypeDefinition SwiftFiles = null;

        [Export]
        [FileExtension(".m")]
        [ContentType(ObjectiveC)]
        internal static FileExtensionToContentTypeDefinition ObjectiveCFiles = null;

        [Export]
        [FileExtension(".mm")]
        [ContentType(ObjectiveC)]
        internal static FileExtensionToContentTypeDefinition ObjectiveCppFiles = null;
    }

    /// <summary>
    /// Headers (.h) of a folder with a project of the Mac are Objective-C, which Xcode's language
    /// server knows; headers elsewhere stay with C and C++.
    /// </summary>
    [Export(typeof(IFilePathToContentTypeProvider))]
    [Name("vMac-M headers")]
    [FileExtension(".h")]
    [Order(Before = "default")]
    internal sealed class MacHeaderContentType : IFilePathToContentTypeProvider
    {
        static readonly ConcurrentDictionary<string, bool> Folders = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        [Import]
        IContentTypeRegistryService registry = null;

        public bool TryGetContentTypeForFilePath(string filePath, out IContentType contentType)
        {
            contentType = null;
            if (string.IsNullOrEmpty(filePath) || !InMacProject(Path.GetDirectoryName(filePath)))
                return false;
            contentType = registry.GetContentType(MacContentTypes.ObjectiveC);
            return contentType != null;
        }

        /// <summary>Whether the folder or one above it holds a project of the Mac (.macproj).</summary>
        static bool InMacProject(string folder)
        {
            for (int depth = 0; !string.IsNullOrEmpty(folder) && depth < 12; depth++)
            {
                if (Folders.TryGetValue(folder, out bool known))
                    return known;
                bool has;
                try
                {
                    has = Directory.EnumerateFiles(folder, "*.macproj").Any();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
                {
                    has = false;
                }
                if (has)
                {
                    Folders[folder] = true;
                    return true;
                }
                folder = Path.GetDirectoryName(folder);
            }
            return false;
        }
    }

    /// <summary>
    /// Xcode's language server (sourcekit-lsp) in macOS, through vmacmctl xcode-lsp, for the Swift,
    /// Objective-C and C files of the solution's projects of the Mac: completion, quick info, go to
    /// definition, find all references, rename, code actions and diagnostics, across Swift and
    /// Objective-C as Xcode's index connects them.
    /// </summary>
    [Export(typeof(ILanguageClient))]
    [ContentType(MacContentTypes.Swift)]
    [ContentType(MacContentTypes.ObjectiveC)]
    public sealed class MacLanguageClient : ILanguageClient
    {
        static readonly List<MacLanguageClient> Clients = new List<MacLanguageClient>();
        Process server;

        public MacLanguageClient()
        {
            lock (Clients)
                Clients.Add(this);
        }

        public string Name => "Xcode (vMac-M)";
        public IEnumerable<string> ConfigurationSections => null;
        public object InitializationOptions => null;
        public IEnumerable<string> FilesToWatch => null;
        public bool ShowNotificationOnInitializeFailed => true;

        public event AsyncEventHandler<EventArgs> StartAsync;
        public event AsyncEventHandler<EventArgs> StopAsync;

        public async Task OnLoadedAsync()
        {
            if (StartAsync != null)
                await StartAsync.InvokeAsync(this, EventArgs.Empty);
        }

        public Task OnServerInitializedAsync() => Task.CompletedTask;

        public Task<InitializationFailureContext> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo initializationState)
        {
            string why = initializationState.InitializationException?.Message ?? initializationState.StatusMessage ?? "it did not start";
            VMacMPackage.Instance?.Say("Xcode's language server: " + why);
            return Task.FromResult(new InitializationFailureContext
            {
                FailureMessage = "Xcode's code completion in vMac-M's macOS did not start: " + why +
                                 " The vMac-M pane of the Output window has the details; vMac-M > Restart Code Completion tries again.",
            });
        }

        public async Task<Connection> ActivateAsync(CancellationToken token)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            List<MacProjectInfo> projects = MacProjects.All().Select(MacProjects.Read).Where(p => p?.MacProject != null).ToList();
            if (projects.Count == 0 || Vmac.Vmacmctl == null)
                return null;
            MacProjectInfo first = projects[0];
            var args = new List<string> { "xcode-lsp" };
            // One server for the solution, in the VM of its first project of the Mac; each project with its own scheme and destination
            foreach (MacProjectInfo p in projects.Where(p => string.Equals(p.Vm, first.Vm, StringComparison.OrdinalIgnoreCase)))
                args.AddRange(new[] { "--project", p.MacProject + "|" + (p.Scheme ?? "") + "|" + (p.Destination ?? "") });
            if (!string.IsNullOrWhiteSpace(first.Vm))
                args.AddRange(new[] { "--vm", first.Vm });
            if (!string.IsNullOrWhiteSpace(first.Xcode))
                args.AddRange(new[] { "--xcode", first.Xcode });
            if (first.SyncRoot != null)
                args.AddRange(new[] { "--sync-root", first.SyncRoot });
            foreach (string x in first.SyncExclude)
                args.AddRange(new[] { "--sync-exclude", x });
            OptionsPage options = VMacMPackage.Instance?.Options;
            if (options?.StartWithWindow == true)
                args.Add("--window");
            if (options?.LanguageServerLog == true && SolutionFolder() is string solution)
            {
                string vs = Path.Combine(solution, ".vs");
                Directory.CreateDirectory(vs);
                args.AddRange(new[] { "--log", Path.Combine(vs, "vmac-lsp.log") });
            }
            VMacMPackage.Instance?.Say($"> vmacmctl {Vmac.Quote(args)}");
            await TaskScheduler.Default;
            Process p2 = Vmac.StartStdio(args, line => VMacMPackage.Instance?.Say("[code completion] " + line));
            lock (Clients)
                server = p2;
            return new Connection(p2.StandardOutput.BaseStream, p2.StandardInput.BaseStream);
        }

        static string SolutionFolder()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(Microsoft.VisualStudio.Shell.Interop.SVsSolution)) is Microsoft.VisualStudio.Shell.Interop.IVsSolution s &&
                s.GetSolutionInfo(out string dir, out string _, out string _) == Microsoft.VisualStudio.VSConstants.S_OK && !string.IsNullOrEmpty(dir))
                return dir;
            return null;
        }

        /// <summary>Stops the language server and starts it again, with the solution's projects of the Mac as they are now.</summary>
        public async Task RestartAsync()
        {
            if (StopAsync != null)
                await StopAsync.InvokeAsync(this, EventArgs.Empty);
            Process old;
            lock (Clients)
            {
                old = server;
                server = null;
            }
            try
            {
                if (old != null && !old.HasExited)
                    old.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            if (StartAsync != null)
                await StartAsync.InvokeAsync(this, EventArgs.Empty);
        }

        public static void RestartAll()
        {
            List<MacLanguageClient> all;
            lock (Clients)
                all = Clients.ToList();
            if (all.Count == 0)
            {
                VMacMPackage.Tell("Code completion starts with the first Swift or Objective-C file you open.");
                return;
            }
            foreach (MacLanguageClient c in all)
                c.RestartAsync().FileAndForget("vMacM/LanguageServer/Restart");
        }
    }
}
