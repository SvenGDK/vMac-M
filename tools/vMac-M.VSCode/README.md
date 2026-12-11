# vMac-M for Visual Studio Code

Write Swift and Objective-C apps for macOS and iOS in Visual Studio Code on Windows. Xcode in a vMac-M VM builds, runs, tests and debugs them: Visual Studio Code gives you the editor, the Problems list, the debugger, the Test Explorer and code completion, and macOS gives you Xcode's compilers, simulators and LLDB.

The extension runs on Windows, where vMac-M runs. It does all its work through vMac-M's command line tool, `vmacmctl.exe`.

- [Set up](#set-up)
- [Projects of the Mac](#projects-of-the-mac)
- [Building](#building)
- [Where it runs: the destination](#where-it-runs-the-destination)
- [Running and debugging](#running-and-debugging)
- [Tests](#tests)
- [Code completion and navigation](#code-completion-and-navigation)
- [Virtual Macs](#virtual-macs)
- [The Simulator and logs](#the-simulator-and-logs)
- [Keys](#keys)
- [Settings](#settings)
- [Troubleshooting](#troubleshooting)

## Set up

1. Install vMac-M with `Install.cmd`, and Xcode in macOS. Accept Xcode's license and let it set itself up once, by opening Xcode in macOS, or from Windows: `vmacmctl exec macos xcodebuild -license accept` and `vmacmctl exec macos xcodebuild -runFirstLaunch`.
2. Turn on vMac-M's developer tools, which are off at first: **Settings > Developer tools** in the Control Center, `vmacmsrvctl set --developer-tools on`, or `.\Install.cmd -DeveloperTools`. vMac-M puts this extension into Visual Studio Code and Xcode's build service into the running VMs. Turning them off takes both out again.
3. Open a folder with an Xcode project, an Xcode workspace or a `Package.swift`. The **vMac-M** icon in the activity bar opens the views **Virtual Macs** and **Destinations**, and the status bar shows the active project.

The extension looks for `vmacmctl.exe` in three places, in this order:

| Place | What it is |
|---|---|
| The setting `vmac-m.vmacmctlPath` | Another vMac-M's `vmacmctl.exe`, where you name one |
| `HKEY_CURRENT_USER\Software\vMac-M`, value `Bin` | The folder vMac-M registers as its developer tools come on |
| The `PATH` | The `vmacmctl.exe` that `Install.cmd` puts there for new terminals |

To install the extension by hand, run `code --install-extension vmac-m-vscode.vsix`. The file is in the folder `bin` of vMac-M's data folder.

## Projects of the Mac

The extension wakes up in a workspace that holds a project of the Mac in one of its folders, or up to three folders below it:

| File or folder | What it is |
|---|---|
| `NAME.xcworkspace` | An Xcode workspace. Where a folder has one, its `.xcodeproj` folders stay out of the list: the workspace is the one to build. |
| `NAME.xcodeproj` | An Xcode project |
| `Package.swift` | A Swift package |
| `NAME.macproj` | A project of Visual Studio. The extension takes the project its `MacProject` names, wherever that is, and its scheme, destination, VM, Xcode, copied folder and left-out files as the choices you start with. |

Folders of tools stay out: those whose name starts with a dot, `node_modules`, `DerivedData`, `Pods`, `Carthage`, `build`, `bin` and `obj`.

The status bar shows what commands work with. Click an item to choose:

| Item | What it is |
|---|---|
| Project | The active project: the one that builds, runs and tests |
| Scheme | The scheme of the project or workspace, or a package's product. **First Scheme** takes the one Xcode lists first. Listing the schemes starts the VM where it is off. |
| Configuration | Debug or Release |
| Destination | Where the project builds and runs |
| VM | The VM whose Xcode does the work. **Automatic** leaves the choice to `vmacmctl`: the default VM, the only VM, the only running one, or the one named `macos`. |

The choices are kept with the workspace, the scheme, configuration and destination for each project.

**vMac-M: New Project** makes a project from one of these templates in a folder you pick, and opens it:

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

Right-click an Xcode project, a workspace, a `Package.swift` or a `.macproj` in the Explorer for the **vMac-M** menu: it makes that project the active one, builds, cleans, archives, runs, debugs or tests it, opens it in Xcode, or copies it to macOS.

**vMac-M: Open in Xcode** opens the active project in Xcode on macOS's screen. **vMac-M: Copy to macOS Now** brings the project's copy on the Mac's disk up to date by hand; every build, test run and debug session does that by itself.

## Building

**vMac-M: Build** builds the active project, and **vMac-M: Clean** cleans it. vMac-M brings the project's copy in macOS up to date, Xcode builds it, and its errors and warnings appear in the Problems list with the files of Windows they are about. The terminal shows what Xcode does, one line for each step. A VM that is off starts without a window for the build.

Builds are tasks of the type `vmac-m`: **Terminal > Run Task > vMac-M** lists build, clean, test, run and archive for each project. The build tasks are in the build group, so **Terminal > Run Build Task** (Ctrl+Shift+B) offers them, and **Terminal > Configure Default Build Task** makes one the default. A task of your own in `tasks.json`:

```json
{
    "version": "2.0.0",
    "tasks": [
        {
            "type": "vmac-m",
            "action": "build",
            "project": "MyApp.xcodeproj",
            "scheme": "MyApp",
            "destination": "simulator:iPhone 17",
            "problemMatcher": ["$vmac-m", "$vmac-m-file"],
            "group": { "kind": "build", "isDefault": true }
        }
    ]
}
```

| Field | What it is |
|---|---|
| `action` | `build`, `clean`, `test`, `run` or `archive` |
| `project` | The Xcode project, the workspace or `Package.swift`, relative to the workspace folder. Without it: the active project. |
| `scheme`, `configuration`, `destination`, `vm` | Choices of the task's own. Without them: the active ones; an archive takes Release. |
| `method` | For `archive`: how Xcode exports it |
| `args` | For `run`: the program's arguments |

The problem matcher `$vmac-m` reads Xcode's messages about a place in a file, and `$vmac-m-file` those about a whole file.

**vMac-M: Archive** asks how Xcode exports the archive, archives the active scheme for Release, and offers to show the files in Explorer. They land in `build\archive` of the project's folder: an `.ipa` for iOS, the `.app` as a ZIP file or a `.pkg` for the Mac.

| Method | What it is for |
|---|---|
| Debugging | Your own devices, signed for development |
| Release Testing | The devices registered in your developer account |
| App Store Connect | TestFlight and the App Store |
| Enterprise | The people of your organization, with an enterprise account |
| Developer ID | A Mac app for download, signed with your Developer ID |
| Mac Application | A copy of the Mac app, as the archive holds it |

## Where it runs: the destination

| Entry | Where |
|---|---|
| My Mac | macOS itself: Mac apps and command line programs |
| A connected device | An iPhone or iPad that macOS has by USB (the VM's **USB devices**) |
| Any iOS Device (build only) | Builds for devices without running |
| Any iOS Simulator Device (build only) | Builds for the simulator without running |
| A simulated device | An iPhone or iPad of Xcode's Simulator |

The list comes from the running VM. While the VM is off, it has My Mac and the two build-only entries, and offers to start the VM for the rest. The **Destinations** view shows the same list, and looks again every 5 seconds while it shows, less often where macOS takes longer to answer. Click a destination to make it the active project's.

## Running and debugging

**vMac-M: Start Debugging** builds the active project, starts what it built under Xcode's debugger, LLDB, and connects Visual Studio Code to it:

- A Mac program or app starts in macOS. A Mac app shows on macOS's screen.
- An iOS app is installed into the simulated device, which starts first if it is off, and starts there.
- On a connected device, the app is installed and started through Xcode's device support.

Breakpoints, stepping, the call stack, variables, watches and conditional breakpoints work in Swift, Objective-C, C and C++. The program's output appears in the Debug Console. The first debug session turns on macOS's developer mode, so that the debugger needs no password.

**vMac-M: Run Without Debugging** builds the project and runs it in a terminal of its own, with its input and output. The terminal stays until you press a key.

A debug configuration in `launch.json` has the type `vmac-m`. All its fields but `type`, `request` and `name` can stay out: the active project, scheme, configuration and destination fill them.

```json
{
    "version": "0.2.0",
    "configurations": [
        {
            "type": "vmac-m",
            "request": "launch",
            "name": "Debug MyTool",
            "project": "${workspaceFolder}/MyTool.xcodeproj",
            "scheme": "MyTool",
            "destination": "mac",
            "args": ["--verbose", "input.txt"],
            "env": { "MODE": "test" },
            "stopOnEntry": false
        }
    ]
}
```

| Field | What it is |
|---|---|
| `project` | The Xcode project, the workspace or `Package.swift`, or the folder that holds one |
| `scheme`, `configuration`, `destination` | What to start, and where: `mac`, `simulator:NAME-OR-ID` or `device:ID` |
| `args`, `env`, `cwd` | The program's arguments, its environment variables, and the folder of Windows a Mac program runs in |
| `stopOnEntry` | Stops at the program's start |
| `noBuild` | Starts what the last build made, without building first. A configuration with a `preLaunchTask` builds with that task alone. |
| `vm`, `xcode` | The VM, and the Xcode in macOS by its path or version |
| `syncRoot`, `syncExclude` | The folder whose copy macOS builds from, and files the copy leaves out |
| `initCommands`, `preRunCommands`, `postRunCommands`, `stopCommands`, `exitCommands`, `terminateCommands` | LLDB commands for the points of a session their names say |
| `sourceMap`, `debuggerRoot`, `timeout` | What LLDB's debug adapter takes under these names |

A configuration with `"request": "attach"` attaches to a program that runs already, on this Mac or in a simulated device: `pid`, or `processName` with `waitFor`.

## Tests

The **Test Explorer** lists the tests of the workspace's projects, grouped by target and suite: XCTest cases in Swift and Objective-C, and Swift Testing's `@Test` functions. With more than one project in the workspace, each project's targets hang on the project. The list comes from the sources on Windows, so it needs no VM and no build. It is new 0.8 seconds after you save a source file, and as you choose **Refresh Tests**.

Run all, run a selection, or run one from the editor's margin: Xcode builds and runs exactly those tests, what it prints goes to **Test Results**, and each test gets its result, its time and the messages of a failure, which link to the line in the source file. **Cancel Test Run** ends the run. iOS tests run in the destination's simulator. **vMac-M: Test** runs every test of the active project.

Tests run without the debugger: to debug one, set a breakpoint in it and start the test scheme with **vMac-M: Start Debugging**.

## Code completion and navigation

Opening a Swift, Objective-C, C or C++ file in a project's folder starts Xcode's language server, `sourcekit-lsp`, in the VM. It gives:

- Completion as you type, with Xcode's documentation of each symbol
- Hover
- Go to Definition, Peek Definition and Find All References, across Swift and Objective-C
- Rename, and Xcode's quick fixes
- Errors and warnings as you type, in the Problems list

One server serves all projects of the workspace that build in the same VM, each with its own scheme and destination. It starts again 1.5 seconds after you choose another project, scheme, destination or VM. **vMac-M: Restart Language Server** starts it again by hand, and the output **vMac-M Language Server** shows what it says.

## Virtual Macs

The **Virtual Macs** view lists your VMs with their state, processors and memory, and looks again every 5 seconds while it shows. The buttons beside a VM start it and shut it down. Its menu has the rest:

| To do this | Choose |
|---|---|
| Start a VM as its settings say, in a window, in Coherence or with no window | **Start VM**, or one of **Start** |
| Show a running VM | **Show VM in Its Window**, **Show VM in Coherence** |
| Stop macOS where it is, and let it run on | **Pause VM**, **Resume VM** |
| Shut macOS down or restart it as its menu does | **Shut Down VM**, **Restart VM** |
| Turn a VM off at once, or reset it | **Turn Off VM**, **Reset VM**. Both lose what macOS has not saved, and ask first. |
| Keep the state of a VM that is off, go back to it, or delete it | **Snapshots** |
| Bring the VM's backup up to date | **Back Up VM Now** |
| Put vMac-M's tools into a running macOS again | **Install vMac-M's Tools Again** |
| Change a VM's hardware, sharing or devices | **VM Settings** |

The view's title has **New VM** and **Open Control Center**. The same commands are in the Command Palette, where they ask for the VM.

## The Simulator and logs

These commands work on the simulated device of the **Destinations** view's menu, else on the active destination where that is a simulated device, else on one you pick:

| Command | What it does |
|---|---|
| Simulator: Boot, Simulator: Shut Down | Starts a simulated device, or shuts it down |
| Simulator: Erase | Makes it as new: its apps, their data and its settings are gone. It asks first. |
| Simulator: Screenshot | Saves a picture of its screen in `Pictures\vMac-M` |
| Simulator: Record Video | Records its screen into an `.mp4` file you name, for a number of seconds or until you press Ctrl+C in the terminal |
| Simulator: Open URL | Opens a web address, or a URL one of its apps opens |
| Simulator: Send Push Notification | Sends a test notification to an app: a sample, or a JSON file of yours |

**vMac-M: Show Device Log** shows the log of the active destination in a terminal, until you press Ctrl+C: this Mac's or a simulated device's. For a connected iPhone or iPad, Xcode's **Devices and Simulators** window has the log, and what your app prints shows in the terminal that runs it.

## Keys

| Key | What it does |
|---|---|
| Ctrl+Shift+B | Builds the active project, while `tasks.json` names no default build task. With one, the key runs that task, as in any workspace. |
| F5 | Starts the active project in the debugger, while no `launch.json` holds a configuration and no other extension's debugger answers for the file in the editor. Else F5 does what it does in any workspace. |
| Ctrl+F5 | Runs the active project without the debugger, under the same conditions as F5 |
| F5 in the Virtual Macs or Destinations view | Looks again |

## Settings

| Setting | What it does |
|---|---|
| `vmac-m.vmacmctlPath` | Another vMac-M's `vmacmctl.exe`, instead of the one vMac-M registered. It counts in your user settings alone. |
| `vmac-m.defaultVm` | The VM of workspaces where you chose none |
| `vmac-m.startVmWithWindow` | A build, a test run or a debug session starts a VM that is off with its window instead of without one |
| `vmac-m.languageServer.enabled` | Code completion and navigation from Xcode's language server |
| `vmac-m.languageServer.log` | Writes every message of the language server to `vmac-lsp.log` in the extension's log folder |
| `vmac-m.debugAdapter.log` | Writes every message of the debugger to `vmac-dap.log` in the extension's log folder. With this off, the environment variable `VMACM_DAP_LOG` can name a log file instead. |
| `vmac-m.build.verbose` | Builds, test runs and archives show every line Xcode's tools print |

**Developer: Open Extension Logs Folder** opens the folder of the two log files.

## Troubleshooting

| Problem | What to do |
|---|---|
| "vMac-M's vmacmctl.exe was not found" | Turn on vMac-M's developer tools, then choose **Refresh Virtual Macs** in the title of the Virtual Macs view. Where vMac-M is in another place, name its `vmacmctl.exe` in the setting `vmac-m.vmacmctlPath`. |
| "... is one of vMac-M's developer tools, which are off" | Turn them on: **Settings > Developer tools** in the Control Center, or `vmacmsrvctl set --developer-tools on`. |
| "The vMac-M on this PC is older than this extension" | Install the current vMac-M: the extension uses commands of `vmacmctl` that came with it. |
| A build stops at once: Xcode "needs its license agreed first", or "lacks the components its first start installs" | Open Xcode once in macOS, or run the command the message names. |
| The build waits a long time at first | The VM starts first, and the first build copies the project to macOS. Later builds copy only what changed. |
| No simulated devices in the list of destinations | The list comes from the running VM: choose **Start the VM and List Its Devices** in the list, or start the VM in the Virtual Macs view. |
| Code completion doesn't start | **vMac-M: Restart Language Server**. The output **vMac-M Language Server** says why it stopped. |
| Two extensions answer for Swift files | Turn the other one off for this workspace, or turn off `vmac-m.languageServer.enabled`. |
| A debug session doesn't start | The terminal shows the build, and the Debug Console how far the start got. Turn on `vmac-m.debugAdapter.log` for every message. |
| The Test Explorer shows no tests | Tests count where they are in a test target of the Xcode project, or in the package's `Tests` folder. The output **vMac-M** says what the list failed with. |
