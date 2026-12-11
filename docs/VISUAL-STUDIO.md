# Visual Studio: Swift and Objective-C projects for the Mac

vMac-M's extension of Visual Studio 2022 (17.14 or later) and Visual Studio 2026 builds, runs, tests and debugs apps for macOS and iOS from Windows. Xcode does the work in a vMac-M VM: Visual Studio gives you the editor, Solution Explorer, the Error List, the debugger, Test Explorer and code completion, and macOS gives you Xcode's compilers, simulators and LLDB.

<p align="center"><img src="images/visual-studio.jpg" width="900" alt="Visual Studio with the Swift project HelloTool: Xcode in macOS built it in 51 seconds, and the program's output came back to a console of Windows"></p>

- [Set up](#set-up)
- [Projects of the Mac](#projects-of-the-mac)
- [Virtual Macs](#virtual-macs)
- [Building](#building)
- [Where it runs: the Mac destination](#where-it-runs-the-mac-destination)
- [Running and debugging](#running-and-debugging)
- [Tests](#tests)
- [Code completion and navigation](#code-completion-and-navigation)
- [How your files get to macOS](#how-your-files-get-to-macos)
- [Settings](#settings)
- [From the command line](#from-the-command-line)
- [Troubleshooting](#troubleshooting)

## Set up

1. Install vMac-M with `Install.cmd`, and Xcode in macOS as [the README](../README.md#xcode-and-your-iphone) describes. Accept Xcode's license and let it set itself up once, by opening Xcode in macOS, or from Windows: `vmacmctl exec macos xcodebuild -license accept` and `vmacmctl exec macos xcodebuild -runFirstLaunch`.
2. Turn on vMac-M's developer tools, which are off at first: **Settings > Developer tools: Visual Studio and Xcode** in the Control Center, `vmacmsrvctl set --developer-tools on`, or `.\Install.cmd -DeveloperTools`. vMac-M puts the extension into every Visual Studio 2022 and 2026 of the PC, and Xcode's build service into the running VMs. If Visual Studio was open, close it and turn them on again.
3. Start Visual Studio. The **vMac-M** menu is under **Extensions**.

The extension finds vMac-M through the registration vMac-M makes for your Windows user as the developer tools come on (`HKEY_CURRENT_USER\Software\vMac-M`), so it always works with the vMac-M you installed last. Turning the developer tools off takes the extension out of Visual Studio and the build service out of the VMs.

## Projects of the Mac

A project of the Mac is a small file, `NAME.macproj`, next to an Xcode project (`.xcodeproj`), an Xcode workspace (`.xcworkspace`) or a Swift package (`Package.swift`). Solution Explorer shows the files of its folder. Xcode stays in charge of the project itself: targets, build settings, signing and packages live in the Xcode project as before, and you can open it in Xcode at any time.

**New project.** **File > New > Project**, then filter by the language **Swift** or **Objective-C**:

| Template | What you get |
|---|---|
| iOS App (SwiftUI) | An iPhone and iPad app with unit tests |
| macOS App (SwiftUI) | A Mac app with unit tests |
| iOS and macOS App (SwiftUI) | One app for both, with unit tests |
| iOS App (Objective-C) | A UIKit app in Objective-C that calls a class written in Swift, with unit tests |
| Command Line Tool (Swift) | A program for the Terminal |
| Command Line Tool (Objective-C) | The same in Objective-C |
| Swift Package (Library) | A library with Swift Testing tests |
| Swift Package (Executable) | A command line program as a package |

The templates make the same projects as `vmacmctl xcode-new` and Xcode 27's own templates. **Add > New Item** offers Swift files, SwiftUI views, Swift Testing suites, XCTest cases, Objective-C classes, headers and Metal files. Xcode 27's projects take new files of their folders into their targets by themselves.

**An existing Xcode project.** Make its `.macproj` from a terminal, then add it to a solution with **File > Add > Existing Project**:

```powershell
vmacmctl xcode-new MyApp --template ios-app --folder C:\Projects --no-macproj   # a new project, without .macproj
```

or write the file yourself next to the `.xcodeproj`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="Current" DefaultTargets="Build" InitialTargets="VMacMInstalled">
  <PropertyGroup Label="Globals">
    <ProjectGuid>{E3B6A1F0-0000-4000-8000-000000000001}</ProjectGuid>
    <MacProject>MyApp.xcodeproj</MacProject>
    <MacScheme>MyApp</MacScheme>
    <MacDestination>simulator:iPhone 17</MacDestination>
  </PropertyGroup>
  <PropertyGroup>
    <VMacMMSBuild Condition="'$(VMacMMSBuild)' == ''">$([MSBuild]::GetRegistryValue('HKEY_CURRENT_USER\Software\vMac-M', 'MSBuild'))</VMacMMSBuild>
  </PropertyGroup>
  <Import Project="$(VMacMMSBuild)\vMac-M.Mac.props" Condition="Exists('$(VMacMMSBuild)\vMac-M.Mac.props')" />
  <Import Project="$(VMacMMSBuild)\vMac-M.Mac.targets" Condition="Exists('$(VMacMMSBuild)\vMac-M.Mac.targets')" />
  <Target Name="VMacMInstalled">
    <Error Condition="!Exists('$(VMacMMSBuild)\vMac-M.Mac.targets')" Text="vMac-M is not installed for this Windows user: run Install.cmd of vMac-M." />
  </Target>
</Project>
```

`MacProject` is the Xcode project, the workspace, or `.` for a Swift package in the same folder. Any new GUID does for `ProjectGuid`.

**Properties.** Right-click the project > **Properties**:

| Page | Setting | What it does |
|---|---|---|
| Mac | Xcode project or package | What builds, relative to the `.macproj` |
| | Scheme | The scheme of the project or workspace, or a package's product. Empty: the first scheme. |
| | Xcode configuration | Empty: Visual Studio's configuration, Debug or Release |
| | Destination | Where it runs, for you alone (the toolbar's Mac destination box sets it) |
| | Folder copied to macOS | A folder above the project's, where it uses files next to its own folder |
| | Files not copied to macOS | Patterns such as `Assets/Video/` or `**/*.mov`, separated by semicolons |
| | VM | The VM that builds it. Empty: the default VM of **Tools > Options > vMac-M** |
| | Xcode | The Xcode in macOS, by path or version. Empty: the newest one. |
| Debugging | Arguments, Environment, Working folder, Stop at the start | What the program gets when you start it |

## Virtual Macs

**View > Other Windows > Virtual Macs**, or the button on the vMac-M toolbar, lists your VMs with their state, processors, memory, disk and tools. Its buttons start, pause, shut down and restart the selected VM, show it in its window or in Coherence, take a snapshot of a VM that is off, and open its settings. Double-click a VM to start it, or to show one that runs.

Its right-click menu has the rest: start with no window, turn off at once, reset, go back to a snapshot or delete one, install vMac-M's tools again, and back up now. Actions that lose unsaved work ask first.

**Extensions > vMac-M** also opens the Control Center, makes a new virtual Mac, and shows the VM of the current project.

## Building

**Build > Build Solution** (Ctrl+Shift+B) builds projects of the Mac like any other: vMac-M brings the project's copy in macOS up to date, Xcode builds it, and errors and warnings appear in the Error List with the files of Windows they are about. Double-click one to go to its line. The Output window shows what Xcode does, one line for each step, and `obj\CONFIGURATION\build.log` keeps Xcode's whole output.

A VM that is off starts without a window for the build; **Tools > Options > vMac-M > Start VMs with a window** changes that. Build > Cancel stops the build in macOS as well.

From a Developer PowerShell, `msbuild MyApp.macproj` builds the same way, and `msbuild MyApp.macproj -t:Test` runs the tests.

**Extensions > vMac-M > Archive**, also in the project's own menu, archives the project in Xcode for Release and brings what Xcode exports to `build\archive` beside the project file: an `.ipa` for iOS, or the app as a ZIP file or an installer package for the Mac. It asks how Xcode exports first: for debugging, release testing, App Store Connect, enterprise, Developer ID or as the Mac app itself. Explorer opens the folder when it is done.

## Where it runs: the Mac destination

The **Mac destination** box on the vMac-M toolbar sets where the startup project builds and runs:

| Entry | Where |
|---|---|
| My Mac | macOS itself: Mac apps and command line programs |
| A connected device | An iPhone or iPad that macOS has by USB (the VM's **USB devices**) |
| Any iOS Device (build only) | Builds for devices without running |
| Any iOS Simulator Device (build only) | Builds for the simulator without running |
| A simulated device | An iPhone or iPad of Xcode's Simulator |

The list comes from the running VM. Each person's choice is kept in the project's `.user` file.

## Running and debugging

**F5** builds the project, starts what it built under Xcode's debugger, LLDB, and connects Visual Studio to it:

- A Mac program or app starts in macOS. A Mac app shows on macOS's screen.
- An iOS app is installed into the simulated device, which starts first if it is off, and starts there.
- On a connected device, the app is installed and started through Xcode's device support.

Breakpoints, stepping, the call stack, Locals, Watch, DataTips and conditional breakpoints work in Swift, Objective-C, C and C++. **Debug > Windows > Exception Settings > Swift and Objective-C** stops where Swift throws an error or Objective-C raises an exception. The program's output and vMac-M's own messages appear in the **Immediate Window**, which Visual Studio uses as the debugger's console.

**Ctrl+F5** (Start Without Debugging) runs the program in a console window of Windows, with its input and output, and keeps the window open until you press a key.

The first debug session turns on macOS's developer mode, so that the debugger needs no password.

Three more commands of **Extensions > vMac-M** work with the project's Mac destination:

| Command | |
|---|---|
| Show the Log of the Mac Destination | What the Mac, or the simulated device, writes to its log, in the Output window's **vMac-M** pane, until you stop it in the task status center at the bottom left |
| Save a Picture of the Simulator's Screen | A PNG file in `Pictures\vMac-M`, shown in Explorer |
| Open a Link in the Simulator | Opens a web address, or a link of your app such as `myapp://item/1`, in the simulated device |

## Tests

After a build, **Test Explorer** lists the project's tests, grouped by target and suite: XCTest cases in Swift and Objective-C, including those of base classes of your own, and Swift Testing's `@Test` functions, in suites or on their own. The list comes from the sources and the Xcode project (or the package's `Tests` folder), so it needs no build in macOS and leaves the simulators alone while you debug. Double-click a test to go to it. A project without tests, such as a command line tool without a test target, stays out of the list.

Run all, run a selection, or run the failed ones: Xcode builds and runs exactly those tests, and each reports its result, its time and the message of a failure, which links to the line in the source file. iOS tests run in the destination's simulator.

Tests run without Visual Studio's debugger: to debug one, set a breakpoint in it and start the test scheme with F5.

## Code completion and navigation

Opening a Swift, Objective-C or C file starts Xcode's language server, `sourcekit-lsp`, in the VM of the solution's first project of the Mac. It gives:

- Completion as you type, with Xcode's documentation of each symbol
- Quick Info on hover
- Go To Definition, Peek Definition and Find All References, across Swift and Objective-C: Swift code sees the Objective-C headers of its target and bridging header, and Objective-C sees the `-Swift.h` interface of the Swift code
- Rename, and Xcode's quick fixes
- Errors and warnings as you type, in the Error List

Headers (`.h`) in folders with a project of the Mac open as Objective-C. **Extensions > vMac-M > Restart Code Completion** starts the language server again, for example after adding a project.

Visual Studio colors Swift and Objective-C with the grammars the extension brings.

## How your files get to macOS

Your project stays on Windows, where you edit it. Before each build, debug session, test run and code completion session, vMac-M brings a copy of the project's folder on the Mac's own disk up to date (`~/Library/Developer/vMac-M/Projects/` in macOS) and builds that copy:

- The first copy sends the whole folder. After that, only changed and deleted files go across, by their size and time.
- Version control folders, `obj`, `bin`, `.vs`, `DerivedData`, `.build`, `.swiftpm` and Xcode's state of each user stay out. **Files not copied to macOS** adds your own patterns.
- What a build writes into the project's folder, such as sources that tools generate, comes back to Windows.
- Xcode works on the Mac's own disk, as it was made for: asset catalogs, storyboards and packages build as on a Mac, and LLDB finds every file.

**Extensions > vMac-M > Copy to macOS Now** brings the copy up to date by hand. **Open in Xcode** opens the project in Xcode on macOS's screen; Xcode works there on your folder of Windows itself, through the VM's shared folders, so what you save in Xcode is on Windows at once.

## Settings

**Tools > Options > vMac-M > General**:

| Setting | What it does |
|---|---|
| Default VM | The VM of projects that name none. Visual Studio, MSBuild and `vmacmctl` all use it. |
| Start VMs with a window | A build or debug session starts a VM that is off with its window instead of without one |
| Language server log | Writes every message of code completion to `.vs\vmac-lsp.log` in the solution's folder |
| Debug adapter log | Writes every message of the debugger to `vmac-dap.log` in your temporary folder. With this off, the environment variable `VMACM_DAP_LOG` can name a log file instead. |
| vmacmctl.exe | Another vMac-M's `vmacmctl.exe`, instead of the one `Install.cmd` registered |

## From the command line

The extension uses `vmacmctl`'s Xcode commands, which also work by themselves, in any terminal or build script:

```powershell
vmacmctl xcode-build C:\Projects\MyApp --destination "simulator:iPhone 17"
vmacmctl xcode-test C:\Projects\MyApp --results results.json
vmacmctl xcode-run C:\Projects\MyTool -- --verbose input.txt
vmacmctl xcode-destinations
vmacmctl xcode-archive C:\Projects\MyApp --method app-store-connect
vmacmctl xcode-simulator record "iPhone 17" --out demo.mp4 --seconds 20
vmacmctl xcode-log --destination "simulator:iPhone 17" --process MyApp
```

[CLI.md](CLI.md#xcode) lists them all.

## Troubleshooting

| Problem | What to do |
|---|---|
| "vMac-M is not installed for this Windows user" | Run `Install.cmd` of vMac-M, and turn on its developer tools. |
| The project shows as unsupported or doesn't load | Close Visual Studio and turn vMac-M's developer tools on (`vmacmsrvctl set --developer-tools on`): that puts the extension into Visual Studio. |
| A build stops at once: Xcode "needs its license agreed first", or "lacks the components its first start installs" | Open Xcode once in macOS, or run the command the message names: `vmacmctl exec macos xcodebuild -license accept`, `vmacmctl exec macos xcodebuild -runFirstLaunch`. |
| "The 'VMacMPackage' package did not load correctly" | Visual Studio still looks for the extension where an older copy was. Close it, then run `devenv /updateconfiguration` in a Developer PowerShell. `Install.cmd` does this after each update of the extension. |
| The build waits a long time at first | The VM starts first, and the first build copies the project to macOS. Later builds copy only what changed. |
| No simulated devices in the Mac destination box | The list comes from the running VM: start it, then open the box again. |
| Code completion doesn't start | **Extensions > vMac-M > Restart Code Completion**. The vMac-M pane of the Output window says why it stopped. |
| A debug session doesn't start | The Immediate Window shows how far it got. Turn on **Debug adapter log** for every message. |
| Test Explorer shows no tests | Build the solution first: the build writes what Test Explorer looks at (`obj\CONFIGURATION\NAME.mactests`). Tests count where they are in a test target of the Xcode project, or in the package's `Tests` folder. The Tests pane of the Output window shows what Xcode said of a run. |
