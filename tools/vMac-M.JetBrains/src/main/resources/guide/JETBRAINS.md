# JetBrains IDEs: Swift and Objective-C projects for the Mac

vMac-M's plugin for Rider and the other IDEs of the IntelliJ Platform builds, runs, tests and debugs apps for macOS and iOS from Windows. Xcode does the work in a vMac-M VM: the IDE gives you the editor, the Run and Debug windows, the test tree and code completion, and macOS gives you Xcode's compilers, simulators and LLDB.

It works in Rider 2026.3, Android Studio 2026.2, IntelliJ IDEA 2026.3 and every other IDE of the IntelliJ Platform from version 2026.2 on. It needs Windows: on other systems it says so and does nothing.

- [Set up](#set-up)
- [Projects of the Mac](#projects-of-the-mac)
- [The vMac-M menu](#the-vmac-m-menu)
- [Virtual Macs](#virtual-macs)
- [Building](#building)
- [Running and debugging](#running-and-debugging)
- [Tests](#tests)
- [Code completion and navigation](#code-completion-and-navigation)
- [macOS, Xcode and the Simulator](#macos-xcode-and-the-simulator)
- [How your files get to macOS](#how-your-files-get-to-macos)
- [Settings](#settings)
- [Troubleshooting](#troubleshooting)

## Set up

1. Install vMac-M with `Install.cmd`, and Xcode in macOS as vMac-M's README describes. Accept Xcode's license and let it set itself up once, by opening Xcode in macOS, or from Windows: `vmacmctl exec macos xcodebuild -license accept` and `vmacmctl exec macos xcodebuild -runFirstLaunch`.
2. Turn on vMac-M's developer tools, which are off at first: **Settings > Developer tools** in the Control Center, `vmacmsrvctl set --developer-tools on`, or `.\Install.cmd -DeveloperTools`. vMac-M puts the plugin into each JetBrains IDE and Android Studio you have started at least once, and Xcode's build service into the running VMs. An IDE that was open takes the plugin at its next start. For an IDE you install later, run `Install.cmd` again.
3. Start the IDE and open the folder of your project. The **vMac-M** menu is under **Tools**.

To put the plugin into one IDE by hand: **Settings > Plugins > the gear > Install Plugin from Disk**, and pick `vMac-M.JetBrains.zip` in vMac-M's folder `data\bin`.

The plugin finds vMac-M through the registration vMac-M makes for your Windows user as the developer tools come on (`HKEY_CURRENT_USER\Software\vMac-M`), else on the PATH, so it works with the vMac-M you installed last. Turning the developer tools off takes the plugin out of the IDEs and the build service out of the VMs.

## Projects of the Mac

A project of the Mac is an Xcode project (`.xcodeproj`), an Xcode workspace (`.xcworkspace`) or a Swift package (`Package.swift`). The plugin finds them in the folder the IDE has open, a solution's folder in Rider, and up to 3 folders below it. They need no project file of the IDE: Xcode stays in charge of targets, build settings, signing and packages, and you can open the project in Xcode at any time.

| In a folder | The project is |
|---|---|
| An `.xcworkspace` | The workspace, not the Xcode projects beside it (CocoaPods makes one so) |
| One or more `.xcodeproj`, no workspace | Each Xcode project |
| A `Package.swift` | The Swift package |
| A `.macproj` of Visual Studio | What its `MacProject` names, with its scheme, destination and VM as the first choices |

Folders of tools stay out: `bin`, `obj`, `build`, `DerivedData`, `Pods`, `Carthage`, `node_modules`, and folders whose names start with a dot.

**New project.** **Tools > vMac-M > New Project of the Mac** makes one from a template, in a folder of its name:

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

The templates make the same projects as `vmacmctl xcode-new`. A project made in the IDE's folder becomes the active project; one made elsewhere opens from its notification.

## The vMac-M menu

**Tools > vMac-M** has the choices for the active project and every command. The same menu opens from the main toolbar and from the status bar, which both show the active project and where it runs, such as `MyApp | iPhone 17 (Simulator)`.

| Choice | What it sets |
|---|---|
| Project | The active project: the one the commands of the menu work on |
| Scheme | The scheme that builds and runs, or a package's product. **The First Scheme** takes Xcode's first one. |
| Configuration | Debug or Release |
| Destination | Where the project builds and runs |
| VM | The VM whose Xcode does the work. **The Default VM** is the one of the [settings](#settings). |

The choices are yours alone: the IDE keeps them for each project in its workspace file, which version control leaves out. A `.macproj` of Visual Studio gives a project its first choices.

The scheme list has the schemes the project keeps as files. **Ask Xcode for the Schemes** lists them all, which starts the VM where it is off.

The destination list:

| Entry | Where |
|---|---|
| My Mac | macOS itself: Mac apps and command line programs |
| A connected device | An iPhone or iPad that macOS has by USB (the VM's **USB devices**) |
| Any iOS Device (build only) | Builds for devices without running |
| Any iOS Simulator Device (build only) | Builds for the simulator without running |
| A simulated device | An iPhone or iPad of Xcode's Simulator |

The simulated and connected devices come from the running VM. A list never starts a VM: where the VM is off, the list has the first, third and fourth entry, and **Show macOS** starts it.

## Virtual Macs

The tool window **Virtual Macs**, on the right, lists your VMs with their state, processors and memory, and asks vMac-M again every 5 seconds while it shows. Double-click a VM to start it, or to show one that runs.

| To do this | Use |
|---|---|
| Start a VM | **Start**: in its window, in Coherence, or with no window |
| See a running VM | **Show Its Window**, **Switch to Coherence** |
| Hold and continue | **Pause**, **Resume** |
| End macOS | **Shut Down**, **Restart**; **Turn Off** and **Reset** in the right-click menu |
| Keep a state | **Take a Snapshot** of a VM that is off; **Go Back to a Snapshot**, **Delete a Snapshot** |
| Change a VM | **Settings** opens the VM's settings in vMac-M |
| Look after a VM | **Install vMac-M's Tools Again**, **Back Up Now** |
| Open vMac-M | **Control Center**, **New VM** |

Turn Off, Reset, going back to a snapshot and deleting one lose work, and ask first. A command that takes a while shows in the IDE's progress bar, and the line at the bottom of the window says how it ended.

## Building

**Tools > vMac-M > Build** builds the active project: vMac-M brings the project's copy in macOS up to date, Xcode builds it, and a console in the **Run** window shows what Xcode does. Errors and warnings name the files of Windows they are about, as links to their lines. **Clean** deletes what Xcode built.

**Stop** in the console ends the build in macOS as well. A VM that is off starts without a window for the build; **Start VMs with a window** in the settings changes that.

**Archive** archives the scheme with the Release configuration and brings what Xcode exports of it to Windows: an `.ipa` for iOS, the app or a package for the Mac. It asks what the export is for (your own devices, your team, App Store Connect and the others) and where the files go; without a folder they go to `build\archive` in the project's folder.

## Running and debugging

**Run > Edit Configurations > + > vMac-M > Run** makes a run configuration. **Tools > vMac-M > Run** and **Debug** make one for the active project and start it, and so does **Run** in the menu of a folder or source file of a project of the Mac.

| Setting | What it does |
|---|---|
| Project of the Mac | The Xcode project, workspace or package, relative to the IDE's folder. Empty: the active project. |
| Scheme, Configuration, Destination, VM | Empty: the choices of the vMac-M menu for the project |
| Arguments, Environment, Working folder | What the program gets when it starts. The working folder is a folder of Windows. |
| Build first | Off starts what the last build made |

**Run** builds the project and starts what it built, with the program's input and output in the console:

- A Mac program runs in macOS. A Mac app shows on macOS's screen.
- An iOS app is installed into the simulated device, which starts first if it is off, and starts there.
- On a connected device, the app is installed and started through Xcode's device support.

**Debug** builds the project, then starts what it built under Xcode's debugger, LLDB, and connects the IDE's debugger to it:

- Line breakpoints in Swift files, and in Objective-C, C and C++ files of a project of the Mac, with conditions and logged expressions
- Step Over, Step Into, Step Out, Run to Cursor, Pause and Resume
- The call stack of each thread; a frame opens its source file of Windows
- Variables with their parts, and new values for them
- Watches, Evaluate Expression, and the value of a name under the mouse
- The program's output in the debugger's console

The first debug session turns on macOS's developer mode, so that the debugger needs no password.

## Tests

**Tools > vMac-M > Test** runs the tests of the active project, and **Run > Edit Configurations > + > vMac-M > Tests** makes a configuration for them: all tests, or the ones it names as `Target/Suite/test`.

Xcode builds and runs the tests, the console shows what it says, and at the end of the run the IDE's test tree has each test by target and suite, with its result, its time and the message of a failure. A message links to the line in the source file. Double-click a test to go to it; a failed test opens at the line that failed. iOS tests run in the destination's simulator.

**Rerun Failed Tests** runs the failed ones again. In the editor, each test has a run marker beside its line, which runs that test.

Tests run without the debugger: to debug one, set a breakpoint in it and start the test scheme with **Debug**.

## Code completion and navigation

Opening a Swift or Objective-C file of a project of the Mac starts Xcode's language server, `sourcekit-lsp`, in the VM of the active project. It gives:

- Completion as you type
- Documentation on hover
- Go to Declaration and Find Usages, across Swift and Objective-C: Swift code sees the Objective-C headers of its target and bridging header, and Objective-C sees the `-Swift.h` interface of the Swift code
- Rename, and Xcode's quick fixes
- Errors and warnings as you type

Headers (`.h`) in the folder of a project of the Mac count as Objective-C. C and C++ files get Xcode's language server only where the IDE has no support of its own for them: Rider and Android Studio keep theirs.

**Tools > vMac-M > Restart Code Completion** starts the language server again. It also starts again by itself after you change the active project, a scheme, a destination or a VM.

The IDE colors Swift and Objective-C with the grammars of its **TextMate Bundles** plugin, which is on in every IDE.

## macOS, Xcode and the Simulator

| To do this | Use |
|---|---|
| Open the project in Xcode on macOS's screen | **Open in Xcode**. Xcode works there on your folder of Windows itself, through the VM's shared folders. |
| Bring the project's copy in macOS up to date by hand | **Copy to macOS Now** |
| See the VM of the active project | **Show macOS**, which starts it where it is off |
| Read the log of the Mac or a simulated device | **Show Device Log**: every line, or one program's, in a console until you stop it. For a connected iPhone or iPad, Xcode's **Devices and Simulators** window has the log. |
| Start, shut down or erase a simulated device | **Simulator > Boot**, **Shut Down**, **Erase** |
| Keep what a simulated device shows | **Simulator > Take Screenshot** saves a picture in `Pictures\vMac-M`; **Record Video** records into a file until you press Stop |
| Open a web page or an app's own link in a simulated device | **Simulator > Open URL** |
| Try a push notification | **Simulator > Send Push Notification**: the app's bundle identifier, and the notification as Apple's JSON |

Each Simulator command lists the VM's simulated devices first, with the one of the active destination picked.

## How your files get to macOS

Your project stays on Windows, where you edit it. Before each build, run, debug session, test run and code completion session, vMac-M brings a copy of the project's folder on the Mac's own disk up to date and builds that copy: only changed and deleted files go across, and what a build writes into the project's folder comes back to Windows. The IDE saves your open files first.

Version control folders, `obj`, `bin`, `.vs`, `DerivedData`, `.build`, `.swiftpm` and Xcode's state of each user stay out of the copy.

## Settings

**Settings > Tools > vMac-M**:

| Setting | What it does |
|---|---|
| vmacmctl.exe | Another vMac-M's `vmacmctl.exe`, instead of the one vMac-M registered. The page says which one the IDE uses. |
| Default VM | The VM of projects that name none. Empty: the default VM of Visual Studio's options where you set one, else the only VM, the only running one, or the one named `macos`. |
| Start VMs with a window | A build, a code completion session or a debug session starts a VM that is off with its window instead of without one |
| Xcode's language server | Off: no code completion from Xcode |
| Language server log | Writes every message of code completion to `vmac-lsp.log` in the IDE's log folder |
| Debug adapter log | Writes every message of the debugger to `vmac-dap.log` in the IDE's log folder |

**Help > Show Log in Explorer** opens the IDE's log folder.

## Troubleshooting

| Problem | What to do |
|---|---|
| "vMac-M is not set up" | Run `Install.cmd -DeveloperTools` of vMac-M, or turn on its developer tools in the Control Center. Another `vmacmctl.exe` goes into **Settings > Tools > vMac-M**. |
| "vMac-M's developer tools are off" | Turn them on: **Settings > Developer tools** in the Control Center, or `vmacmsrvctl set --developer-tools on`. |
| The vMac-M menu has no project | The folder the IDE has open holds no Xcode project, workspace or Swift package within 3 folders. Open the project's folder, or **Project > Look for Projects Again** after adding one. |
| A build stops at once: Xcode "needs its license agreed first", or "lacks the components its first start installs" | Open Xcode once in macOS, or run the command the message names: `vmacmctl exec macos xcodebuild -license accept`, `vmacmctl exec macos xcodebuild -runFirstLaunch`. |
| The build waits a long time at first | The VM starts first, and the first build copies the project to macOS. Later builds copy only what changed. |
| No simulated devices in the destination list | The list comes from the running VM: **Show macOS**, then open the list again. |
| Code completion doesn't start | **Tools > vMac-M > Restart Code Completion**. A notification says why it stopped; turn on **Language server log** for every message. |
| A debug session doesn't start | The debugger's console shows how far it got. Debug starts what the build made: leave **Build first** on. Turn on **Debug adapter log** for every message. |
| A breakpoint shows without its check mark while you debug | Xcode's debugger has no code for that line yet: the line holds none, or the build is older than the file. Build again. |
| The test tree stays empty | The console says what Xcode did. Tests count where they are in a test target of the Xcode project, or in the package's `Tests` folder. |
| No run markers beside the tests | They come from `vmacmctl xcode-tests`, which reads the project's sources. Save the file; the markers follow the saved file. |
