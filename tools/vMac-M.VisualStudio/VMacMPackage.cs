// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace VMacM.VisualStudio
{
    static class Guids
    {
        public const string Package = "7B1C3A52-6F0E-4D7E-9A3B-2F9A8D4C1E01";
        public const string CommandSet = "2C9D7E41-8A35-4F6B-B1D2-6E7F9C0A4B28";
        public const string ToolWindow = "9A4E2B7C-3D18-4C5F-A6E9-1B8D0F2C7E35";
        public const string ProjectType = "5E8F3C2A-1B7D-4A96-8C4E-0D2F6A9B3E17";
        public const string DebugEngine = "4F2A8C6E-9B13-4D7A-8E5C-3A1B7D9F0C62";
        public const string AdapterLauncher = "8D3B5F1A-2C7E-4A9D-B6F0-5E4C3A2B1D98";
        public const string MacProjectContext = "E2F4A6C8-0B1D-4E3F-A5C7-9E1F3B5D7A90";
        public const string SolutionContext = "1D3F5B7A-9C2E-4A6B-8D0F-2B4D6F8A0C13";
        public const string OutputPane = "3B5D7F9A-1C3E-4B5D-9F7A-3C5E7A9B1D46";

        public static readonly Guid CommandSetGuid = new Guid(CommandSet);
        public static readonly Guid DebugEngineGuid = new Guid(DebugEngine);
    }

    static class CommandIds
    {
        public const int ShowVirtualMacs = 0x0100;
        public const int OpenInXcode = 0x0101;
        public const int SyncToMac = 0x0102;
        public const int ShowVmWindow = 0x0103;
        public const int ControlCenter = 0x0105;
        public const int NewVm = 0x0106;
        public const int RestartLanguageServer = 0x0107;
        public const int Options = 0x0108;
        public const int ToolbarVirtualMacs = 0x0109;
        public const int ContextOpenInXcode = 0x010A;
        public const int ContextSyncToMac = 0x010B;
        public const int Archive = 0x010C;
        public const int ContextArchive = 0x010D;
        public const int DeviceLog = 0x010E;
        public const int SimulatorScreenshot = 0x010F;
        public const int SimulatorOpenUrl = 0x0112;
        public const int Destination = 0x0110;
        public const int DestinationList = 0x0111;
    }

    /// <summary>
    /// vMac-M in Visual Studio: the Virtual Macs window, the commands of projects of the Mac, and the
    /// options. The project system, the debugger and the language server are MEF parts and
    /// registrations of their own; they all work through vMac-M's vmacmctl.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(Guids.Package)]
    [InstalledProductRegistration("vMac-M", "Virtual Macs, and Swift and Objective-C projects that build and debug in them", "1.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(VirtualMacsWindow), Style = VsDockStyle.Tabbed, Window = "3ae79031-e1bc-11d0-8f78-00a0c9110057", Orientation = ToolWindowOrientation.Right)]
    [ProvideOptionPage(typeof(OptionsPage), "vMac-M", "General", 0, 0, true)]
    [ProvideUIContextRule(Guids.MacProjectContext, name: "A project of the Mac is selected",
        expression: "MacProject", termNames: new[] { "MacProject" }, termValues: new[] { "ActiveProjectCapability:VMacMMac" })]
    [ProvideUIContextRule(Guids.SolutionContext, name: "The solution has a project of the Mac",
        expression: "MacProject", termNames: new[] { "MacProject" }, termValues: new[] { "SolutionHasProjectCapability:VMacMMac" })]
    [ProvideAutoLoad(Guids.SolutionContext, PackageAutoLoadFlags.BackgroundLoad)]
    // Projects of the Mac (.macproj): Visual Studio's Common Project System loads them, with vMac-M's MSBuild files.
    [Microsoft.VisualStudio.ProjectSystem.VS.ProjectTypeRegistration(Guids.ProjectType, "Mac (vMac-M)", "Mac Projects (*.macproj);*.macproj",
        "macproj", "MacProject", Guids.Package,
        PossibleProjectExtensions = "macproj",
        Capabilities = "VMacMMac",
        DisableAsynchronousProjectTreeLoad = true,
        NewProjectRequireNewFolderVsTemplate = true)]
    public sealed class VMacMPackage : AsyncPackage
    {
        public static VMacMPackage Instance { get; private set; }
        IVsOutputWindowPane pane;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            Instance = this;
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (await GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow output)
            {
                var id = new Guid(Guids.OutputPane);
                output.CreatePane(ref id, "vMac-M", 1, 1);
                output.GetPane(ref id, out pane);
            }
            ApplyOptions();
            await Commands.InitializeAsync(this);
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            MacTestContainerDiscoverer.Follow();
        }

        public OptionsPage Options => (OptionsPage)GetDialogPage(typeof(OptionsPage));

        public void ApplyOptions()
        {
            Vmac.OverridePath = Options.VmacmctlPath;
        }

        /// <summary>A line in the vMac-M pane of the Output window, from any thread.</summary>
        public void Say(string text)
        {
            pane?.OutputStringThreadSafe(text.EndsWith("\n") ? text : text + Environment.NewLine);
        }

        /// <summary>
        /// Shows the Output window with its vMac-M pane in front; the keyboard stays where it is. Activating
        /// the pane alone leaves a closed Output window closed, and what a command writes unseen.
        /// </summary>
        public void ShowOutput()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            pane?.Activate();
            if (GetService(typeof(SVsUIShell)) is IVsUIShell shell)
            {
                Guid output = VSConstants.StandardToolWindows.Output;
                if (ErrorHandler.Succeeded(shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref output, out IVsWindowFrame frame)) && frame != null)
                    frame.ShowNoActivate();
            }
        }

        /// <summary>A message box of Visual Studio's own, for what the person has to know now.</summary>
        public static void Tell(string text, bool error = false)
        {
            ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                VsShellUtilities.ShowMessageBox(Instance, text, "vMac-M",
                    error ? OLEMSGICON.OLEMSGICON_WARNING : OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK,
                    OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            });
        }
    }

    /// <summary>Tools > Options > vMac-M.</summary>
    public sealed class OptionsPage : DialogPage
    {
        const string VmacKey = @"Software\vMac-M";
        const string DefaultVmValue = "DefaultVm";

        /// <summary>
        /// Kept in vMac-M's own registry key, not in Visual Studio's settings: MSBuild builds and vmacmctl
        /// read it there too, so all three agree on the VM.
        /// </summary>
        [Category("Virtual Macs")]
        [DisplayName("Default VM")]
        [Description("The VM that projects of the Mac build in where their own settings name none, for Visual Studio, MSBuild and vmacmctl. Empty: the only VM, the only running one, or the one named macos.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string DefaultVm { get; set; } = "";

        public override void LoadSettingsFromStorage()
        {
            base.LoadSettingsFromStorage();
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(VmacKey))
                DefaultVm = key?.GetValue(DefaultVmValue) as string ?? "";
        }

        public override void SaveSettingsToStorage()
        {
            base.SaveSettingsToStorage();
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(VmacKey))
            {
                if (string.IsNullOrWhiteSpace(DefaultVm))
                    key.DeleteValue(DefaultVmValue, false);
                else
                    key.SetValue(DefaultVmValue, DefaultVm.Trim());
            }
        }

        [Category("Virtual Macs")]
        [DisplayName("Start VMs with a window")]
        [Description("A build or a debug session starts a VM that is off: with its window, or with no window.")]
        public bool StartWithWindow { get; set; }

        [Category("Code completion")]
        [DisplayName("Language server log")]
        [Description("Writes every message between Visual Studio and Xcode's language server to vmac-lsp.log in the solution's .vs folder.")]
        public bool LanguageServerLog { get; set; }

        [Category("Debugging")]
        [DisplayName("Debug adapter log")]
        [Description("Writes every message between Visual Studio and Xcode's debugger to vmac-dap.log in the user's temporary folder.")]
        public bool DebugAdapterLog { get; set; }

        [Category("vMac-M")]
        [DisplayName("vmacmctl.exe")]
        [Description("vMac-M's vmacmctl.exe. Empty: the one of the vMac-M Install.cmd set up for this Windows user.")]
        public string VmacmctlPath { get; set; } = "";

        protected override void OnApply(PageApplyEventArgs e)
        {
            base.OnApply(e);
            VMacMPackage.Instance?.ApplyOptions();
        }
    }
}
