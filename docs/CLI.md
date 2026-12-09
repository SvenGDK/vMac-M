# vmacmctl and vmacmsrvctl

`vmacmctl` controls vMac-M's VMs, and `vmacmsrvctl` vMac-M on the PC: its settings, its Windows service, the drives and smart card readers a VM can have, and the system tools. Both work in PowerShell, the Command Prompt and Windows Terminal, in scripts and on build agents.

`Install.cmd` puts them on the PATH of new terminals. They are in the folder `data\bin` of vMac-M, or in the folder that `data.txt` names.

- [Basics](#basics)
- [Tab completion](#tab-completion)
- [vmacmctl](#vmacmctl)
- [Xcode](#xcode)
- [vmacmsrvctl](#vmacmsrvctl)
- [Examples](#examples)

## Basics

```powershell
vmacmctl help              # the commands
vmacmctl help set          # a command's options
vmacmctl list -a           # every VM, by the name of its folder
vmacmctl --version         # the version, and the license
```

A VM goes by the name of its folder, as `vmacmctl list -a` shows it, or by the name Windows shows of it. Options take their value as `--name value` or `--name=value`. A switch takes `on` or `off`.

| Exit code | Meaning |
|---|---|
| 0 | It worked. |
| 1 | It did not work; the reason is on the error output. |
| 2 | The command line is wrong; the right one is on the error output. |
| 130 | Ctrl+C stopped it; a command of `vmacmctl exec` ended in macOS too. |
| Any other | `vmacmctl exec` passes on the exit code of the command in macOS; 124 means it ran out of time. |

`-j` gives JSON where a command lists something. Its characters beyond ASCII come escaped (`\u00fc`), so the output reads the same in any code page.

## Tab completion

**Tab** completes commands, options, VM names, snapshots, shared folders, smart card readers, drives and the values of options.

| Shell | |
|---|---|
| PowerShell 7 | Works after `Install.cmd`. |
| Windows PowerShell | Works once it may run scripts: `Set-ExecutionPolicy RemoteSigned CurrentUser` |
| Command Prompt | The Command Prompt completes only file names by itself. With [Clink](https://github.com/chrisant996/clink) installed, `vmacmsrvctl setup` adds the completion for it. |
| Windows Terminal | Completes as the shell in its tab does. |

`vmacmsrvctl setup` adds a line to the PowerShell profiles of your user (`Documents\PowerShell\profile.ps1` and `Documents\WindowsPowerShell\profile.ps1`), between two comment lines that mark it. `vmacmsrvctl setup --remove` takes it out again. `vmacmsrvctl completion powershell` and `vmacmsrvctl completion clink` print the scripts.

## vmacmctl

### list

```
vmacmctl list [VM] [-a] [-t] [--archived] [-i] [-o FIELDS] [-j] [-H]
```

Lists the running VMs; `-a` every VM, `-t` the templates, `--archived` the archived VMs. `-i` shows all there is to know of each VM.

| Option | |
|---|---|
| `-a`, `--all` | every VM, running or not |
| `-t`, `--template` | the templates |
| `--archived` | the archived VMs |
| `-i`, `--info` | everything of each VM |
| `-o`, `--output FIELDS` | the columns, comma-separated: `name`, `status`, `display`, `group`, `description`, `cpus`, `memory`, `disk`, `view`, `autostart`, `rollback`, `tools` |
| `-j`, `--json` | JSON |
| `-H`, `--no-header` | no line of column names |

### status

```
vmacmctl status VM
```

Says whether a VM is `running`, `paused` or `stopped`, or a `template`.

### start, stop, restart, reset, pause, resume

```
vmacmctl start VM [--view window|coherence|headless] [--no-app]
vmacmctl stop VM [--kill] [--timeout SECONDS]
vmacmctl restart VM
vmacmctl reset VM
vmacmctl pause VM
vmacmctl resume VM
```

`start` starts a VM in its window, in Coherence, or with no window (`headless`); without `--view`, as its settings say. It starts the vMac-M app in the notification area where it doesn't run, for the clipboard and Coherence; `--no-app` leaves it out. A VM with drives of the PC makes Windows ask for administrator rights.

`stop` shuts macOS down as its menu does and waits until it is off, 300 seconds at most (`--timeout`). `--kill` turns the VM off at once, as a power cut does. Where the VM backs itself up after each shutdown and the app doesn't run, `stop` makes the backup.

`restart` restarts macOS as its menu does. `reset` resets the VM as the reset button of a PC does: macOS does not shut down first. `pause` stops macOS where it is, and `resume` lets it run on; `resume` also continues a VM that QEMU paused because the drive was full.

### coherence, window

```
vmacmctl coherence VM
vmacmctl window VM
```

`coherence` shows a running VM's windows on the Windows desktop, each on its own; `window` brings the VM's window back. Both need the vMac-M app, which they start where it doesn't run.

### create

```
vmacmctl create NAME [--display-name TEXT] [--ipsw FILE|latest] [--cpus N] [--memsize MB] [--disk-size GB] [--resolution WxH] [--no-shortcuts]
```

Installs macOS in a new VM: the same installation as `Install.cmd` and the Control Center's **New VM**. Without `--ipsw`, it downloads macOS 27.2.1 from Apple (23.8 GB) where it isn't downloaded yet. `NAME` has up to 30 letters, digits and hyphens. An installation that stopped goes on where it stopped when you run the same command again. **Ctrl+C** stops it.

| Option | |
|---|---|
| `--display-name TEXT` | what Windows shows of it |
| `--ipsw FILE` | an IPSW file of macOS, or `latest` |
| `--cpus N` | processors; without it, as many as suit this PC |
| `--memsize MB` | memory; without it, as much as suits this PC |
| `--disk-size GB` | the most the disk takes (256) |
| `--resolution WxH` | the size the window opens at, such as `1920x1080` |
| `--no-shortcuts` | no shortcuts on the desktop and in the Start menu |

### clone, delete

```
vmacmctl clone VM --name NEW [--linked] [--template]
vmacmctl delete VM [--yes]
```

`clone` copies a VM or template, which must be shut down. `--linked` makes a linked clone in seconds: it shares the disk of the original and keeps only what it changes. `--template` makes a template, which doesn't start; new VMs come from it with `vmacmctl clone TEMPLATE --name NEW`.

`delete` deletes a VM or template and everything in it, its snapshots too. It asks first, unless `--yes`. Shared disks that nothing reads any longer go with it, and a VM that shared a disk with it alone, such as the original of a linked clone, merges its own disk into that one while it is shut down.

### set

```
vmacmctl set VM [OPTIONS]
```

Changes a VM's settings. Changes to the hardware, the shared folders, the drives and the smart cards take effect at the VM's next start.

| Option | |
|---|---|
| `--name TEXT` | what Windows shows of it |
| `--description TEXT` | a note about it |
| `--group TEXT` | its group in the Control Center; empty for none |
| `--cpus N` | processors |
| `--memsize MB` | memory in MB |
| `--displays N` | displays, 1 to 4, each in a window |
| `--resolution WxH` | the size each window opens at, such as `1920x1080` |
| `--display-refresh HZ\|screen` | the most pictures a second macOS's display shows: a number from 24 to 480, 60 by default, or `screen` for as many as the PC's screen shows. macOS draws one for each while anything moves; more than 60 take an emulated processor longer than there is time. |
| `--ssh-port NUMBER` | SSH from Windows: `localhost:NUMBER` leads to macOS's SSH; 0 for none |
| `--startup-view window\|coherence\|headless` | how it starts |
| `--autostart off\|user-logon\|start-host` | start with Windows: as you sign in, or as Windows starts (needs the service) |
| `--autostart-delay SECONDS` | seconds to wait before it starts with Windows |
| `--shared-clipboard on\|off` | copy and paste between Windows and macOS |
| `--docker on\|off` | macOS's `docker` command uses Docker Desktop on Windows |
| `--rollback-mode on\|off` | forget every change to the disk at shutdown |
| `--undo-disks off\|discard` | the same as `--rollback-mode` |
| `--file-history on\|off` | back the VM up after each shutdown, for File History |
| `--icon FILE` | a picture for its shortcuts and windows (.ico, .png, .jpg, .bmp, .gif), or `default` |
| `--template on\|off` | make it a template, or a VM again |
| `--shf-host-add NAME --path FOLDER [--mode rw\|ro]` | share a folder of Windows; macOS shows it at `/Volumes/NAME` |
| `--shf-host-set NAME [--path FOLDER] [--mode rw\|ro]` | change a shared folder |
| `--shf-host-del NAME` | share a folder no longer |
| `--smart-card-add READER` | give macOS the card in a reader (its name, or part of it); `*` for every reader |
| `--smart-card-del READER` | give macOS a reader's card no longer |
| `--smart-card-exclusive on\|off` | Windows does not use the cards while macOS has them |
| `--usb-add DEVICE` | macOS takes a USB device of this PC at each start, and as it is plugged in: its bus ID, `VID:PID` or name |
| `--usb-del DEVICE` | macOS takes a USB device no longer: named the same way, or by the end of its ID ([USB devices](#usb-list-usb-connect-usb-disconnect-usb-unshare)) |
| `--device-add hdd --device N` | give macOS a whole drive of this PC: its number from `vmacmsrvctl disk-list` |
| `--device-del N` | give a drive back to Windows |
| `--qemu-args ARGS` | more QEMU arguments of your own, in one string quoted as a POSIX shell quotes; empty for none |

### exec, enter

```
vmacmctl exec VM [--user NAME] [--timeout SECONDS] [-n] COMMAND [ARG...]
vmacmctl enter VM [--user NAME]
```

`exec` runs a command in macOS and passes on what it prints and its exit code. One argument runs in the shell, so pipes and quotes work as in Terminal; more arguments run the program directly. It runs as root; `--user` runs it as that user, in a login shell with the user's PATH (Homebrew's too) and in the user's session of macOS, where the clipboard (`pbcopy`, `pbpaste`), `open` and the Simulator work as in Terminal.

What the command prints arrives whole and in order, whatever its size up to 1 GB, binary data too. In a Command Prompt, `vmacmctl exec VM tar -cf - FOLDER > folder.tar` copies a folder out of macOS; Windows PowerShell 5 rewrites binary data on its way into a file, so run such a line through `cmd /c` there. Have a command with more than 1 GB to say write a file.

What you pipe into `exec` goes to the command's input, once it ended. A script whose own input stays open, as on many CI systems and in background jobs, passes `-n`: the command gets no input, and `exec` doesn't wait for one. `--timeout` stops the command after that many seconds (3600). A stop, by `--timeout` or Ctrl+C, ends the command in macOS with every program it started.

Options come before the command; a word that begins with `-` there is an option, and an unknown one is an error. A command that begins with `-` comes after `--`.

`enter` opens an interactive shell in macOS through SSH, with Windows' own SSH client. It needs `--ssh-port` and **Remote Login** in macOS's System Settings > General > Sharing.

### snapshot, snapshot-list, snapshot-switch, snapshot-delete

```
vmacmctl snapshot VM [-n NAME] [-d TEXT]
vmacmctl snapshot-list VM [-j]
vmacmctl snapshot-switch VM -i ID
vmacmctl snapshot-delete VM -i ID
```

A snapshot keeps the state of a shut-down VM. `snapshot-switch` takes the VM back to it: what changed since is gone. `-i` takes the snapshot's ID or its name. Two snapshots taken in the same second get IDs such as `20261206-212052` and `20261206-212052-2`.

`snapshot-delete` merges what the VM changed since into the snapshot's disk where no other snapshot or clone reads through it, while the VM is shut down: its disk is one file again, with a progress line. For a running VM, `vmacmsrvctl cleanup` merges it later.

### archive, unarchive

```
vmacmctl archive VM
vmacmctl unarchive NAME
```

`archive` packs a shut-down VM into a compressed archive in `data\archives`, and removes the VM: a fresh macOS of 35 GB takes about 28 GB, as macOS's own files are compressed already. `unarchive` makes it a VM again. `vmacmctl list --archived` lists the archives. While an archive, a backup or the copy of a clone works on a VM's disk, the VM doesn't start.

### backup, backup-list, restore

```
vmacmctl backup VM
vmacmctl backup-list [VM] [-j]
vmacmctl restore BACKUP [--name NEW]
```

`backup` brings the VM's copy in the backup folder up to date (`vMac-M Backups` in your user folder, or what `vmacmsrvctl set --backup-folder` set). The copy is in pieces of 64 MB, compressed, of which only the changed ones are written again. Windows' File History keeps the folder, through the library **vMac-M Backups**, and `backup` asks File History to back up at once where it is on.

`restore` makes a new VM of a backup: a VM's name in the backup folder, or a folder that File History gave back.

### installtools

```
vmacmctl installtools VM
```

Puts vMac-M's tools into a running macOS again. vMac-M does that by itself where they are older than its own.

### usb-list, usb-connect, usb-disconnect, usb-unshare

```
vmacmctl usb-list [VM] [-j]
vmacmctl usb-connect VM DEVICE [--always]
vmacmctl usb-disconnect VM DEVICE [--forget]
vmacmctl usb-unshare DEVICE
```

`usb-list` lists this PC's USB devices: their bus IDs, `VID:PID` and names, which VM has each, and why no VM can have some, such as a device with the drive vMac-M runs from. `usb-connect` gives a running VM a device, by its bus ID, `VID:PID` or name; `--always` also at each start of the VM, and as it is plugged in. `usb-disconnect` gives it back to Windows; `--forget` also ends `--always`. They need [usbipd-win](https://github.com/dorssel/usbipd-win): `vmacmsrvctl usb-setup` installs it.

A USB drive goes to macOS once Windows lets go of its volumes; while programs of Windows have files open on it, `usb-connect` says so and the drive stays with Windows.

An iPhone or iPad gets drivers of its own for macOS as it is first connected, which Windows asks administrator rights for, and keeps them: while no VM has it, `usb-list` shows it as **shared, kept for macOS**, and Windows' apps don't see it. `usb-disconnect` gives it back to Windows where no VM takes it at its start; `usb-unshare` gives it back in any case, and ends the sharing of any other device too.

A device that is not plugged in is listed under Windows' name for it, which for an iPhone is `Apple Mobile Device USB Composite Device`. The name the device gives itself, `iPhone`, names it all the same.

Devices of one name, as two iPhones, take more than the name:

| The device is | Name it by | `usb-list` shows it as |
|---|---|---|
| plugged in | its bus ID | `iPhone (port 1-19)` |
| not plugged in | the end of its ID | `Apple Mobile Device USB Composite Device (ID A1B2)` |

`vmacmctl usb-unshare A1B2` gives that second one back to Windows. The ID is the device's serial number, which for an iPhone is the identifier that Finder and Xcode show; more of it, or all of it, names the device too, plugged in or not. `vmacmctl list VM -i` shows the same IDs for two devices of one name that a VM takes at its start, for `usb-disconnect --forget` and `set --usb-del`. Where `DEVICE` fits several devices, the command changes nothing and says how to name each.

## Xcode

These commands build, test, run and open Xcode projects, Xcode workspaces and Swift packages of Windows in a VM's Xcode. Visual Studio's extension uses them too ([VISUAL-STUDIO.md](VISUAL-STUDIO.md)). `PROJECT` is a `.xcodeproj`, a `.xcworkspace`, a `Package.swift`, or a folder with one of them. They need vMac-M's developer tools: `vmacmsrvctl set --developer-tools on`.

Before a build, they check that the Xcode in macOS is ready: its license accepted and its first launch done. Where not, they say what to run, such as `vmacmctl exec VM xcodebuild -license accept`; `xcode-info` shows both for each Xcode.

Each of them works with the VM of `--vm`, else of the environment variable `VMACM_VM`, else the default VM of Visual Studio's **Tools > Options > vMac-M**, else the only VM, the only running one, or the one named `macos`. A VM that is off starts without a window, or with one where `--window` asks for it.

Before it works on a project, a command brings a copy of the project's folder on the Mac's disk up to date, and Xcode works on that copy: only changed files go across, and what a build writes into the project's folder comes back to Windows. Version control folders, `bin`, `obj`, `.vs`, `DerivedData`, `.build` and `.swiftpm` stay out.

### xcode-build, xcode-test, xcode-clean

```
vmacmctl xcode-build PROJECT [OPTIONS]
vmacmctl xcode-test PROJECT [OPTIONS] [--only TEST]... [--results FILE] [--list]
vmacmctl xcode-clean PROJECT [OPTIONS]
```

| Option | |
|---|---|
| `--vm VM` | the VM |
| `--window` | start a VM that is off with its window |
| `--scheme S` | the scheme (the first one), or a package's product |
| `--configuration C` | Debug or Release (Debug) |
| `--destination D` | `mac`, `simulator:NAME-OR-ID`, `device:ID` or `generic:PLATFORM` such as `generic:iOS` (`mac`) |
| `--xcode X` | the Xcode in macOS, by its path or version (the newest) |
| `--xcode-arg ARG` | one more argument for xcodebuild or swift; repeatable |
| `--sync-root FOLDER` | the folder whose copy macOS builds from, where the project uses files next to its own folder |
| `--sync-exclude PATTERN` | files the copy leaves out: `name/` for folders, `*` and `**`; repeatable |
| `--msbuild` | messages in the form of MSBuild and Visual Studio |
| `-v`, `--verbose` | every line the tools print |
| `--log FILE` | the tools' whole output into FILE |
| `--only TEST` | `xcode-test`: only this test, as `Target/Suite/test`, or a package's filter; repeatable |
| `--results FILE` | `xcode-test`: each test's result as JSON |
| `--list` | `xcode-test`: list the tests instead of running them |

Errors and warnings name the files of Windows they are about. The exit code is 0 where the build or every test succeeded.

### xcode-run

```
vmacmctl xcode-run PROJECT [OPTIONS] [--no-build] [--env NAME=VALUE]... [--cd FOLDER] [--pause] [-- ARG...]
```

Builds the project and starts what it built, with the arguments after `--`: a command line program here in the terminal, with its input and output; a Mac app on macOS's screen; an iOS app in a simulated device or on a connected one. Ctrl+C ends it. It takes the options of `xcode-build` and:

| Option | |
|---|---|
| `--no-build` | start what the last build made |
| `--env NAME=VALUE` | an environment variable for the program; repeatable |
| `--cd FOLDER` | the folder of Windows a Mac program runs in (the project's folder) |
| `--pause` | wait for a key at the end, for a console window of its own |

### xcode-destinations, xcode-info, xcode-show

```
vmacmctl xcode-destinations [--vm VM] [--no-start] [-j]
vmacmctl xcode-info [--vm VM] [--no-start] [-j]
vmacmctl xcode-show [--vm VM] [-j]
```

`xcode-destinations` lists where projects can run: this Mac, the simulated devices of Xcode's Simulator, and devices connected to the Mac. `xcode-info` shows the Xcodes of macOS, the one builds use, and whether the debugger's developer mode is on. `--no-start` fails where the VM is off instead of starting it. `xcode-show` shows the VM in its window, starting it where it is off; with `-j` it prints the VM's name and state instead.

### xcode-schemes, xcode-sync, xcode-open, xcode-path

```
vmacmctl xcode-schemes PROJECT [--vm VM] [-j]
vmacmctl xcode-sync PROJECT [--vm VM] [--back]
vmacmctl xcode-open PROJECT [--vm VM] [--xcode X]
vmacmctl xcode-path PATH [--vm VM]
```

`xcode-schemes` lists a project's schemes. `xcode-sync` brings the project's copy in macOS up to date; `--back` also brings back what builds wrote into it. `xcode-open` opens the project in Xcode on macOS's screen, on the folder of Windows itself through the shared folders, and starts a VM that is off with its window. `xcode-path` prints where a file or folder of Windows is in macOS.

### xcode-shell

```
vmacmctl xcode-shell [--vm VM] [--xcode X] [--cd FOLDER] COMMAND...
```

Runs a command in macOS as the user at its screen, with Xcode's tools on the PATH, and passes on its input, output and exit code. One argument is a line for the shell; more are a program and its arguments. `--cd` takes a folder of Windows.

### xcode-new, xcode-projects

```
vmacmctl xcode-new NAME --template T [--folder F] [--organization ID] [--no-macproj] [-j]
vmacmctl xcode-projects [--remove NAME] [--prune] [-j]
```

`xcode-new` makes a new project in the folder `F\NAME`: `ios-app`, `macos-app`, `multiplatform-app`, `ios-app-objc`, `macos-tool`, `macos-tool-objc`, `swift-package` or `swift-executable`. Its bundle identifiers start with `--organization` (`com.example`). It adds Visual Studio's project file, `NAME.macproj`, unless `--no-macproj`.

`xcode-projects` lists the project folders linked into macOS's `/Volumes/WindowsProjects`, which Xcode on macOS's screen works in. `--remove` unlinks one (its files stay), `--prune` those whose folder is gone.

## vmacmsrvctl

### info

```
vmacmsrvctl info [-j]
```

Shows vMac-M's state on this PC: its version, the data folder and its free space, the VMs, the service, the app, the backup folder and File History, Docker Desktop, the smart card readers, the media tools, the memory and the processors.

### set

```
vmacmsrvctl set [--backup-folder FOLDER] [--start-with-windows on|off] [--coherence-menu-bar on|off|always] [--developer-tools on|off]
```

| Option | |
|---|---|
| `--backup-folder FOLDER` | where backups of VMs go; the ones in the folder before stay there |
| `--start-with-windows on\|off` | the vMac-M app starts as you sign in, and starts the VMs set to `user-logon` |
| `--coherence-menu-bar on\|off\|always` | Coherence shows macOS's menu bar at the top of the screen: while a window of macOS is in front (`on`), all the time (`always`), or never (`off`) |
| `--developer-tools on\|off` | vMac-M's extension in Visual Studio, and Xcode's build service in the VMs for it and the `xcode-...` commands. `on` puts them in, `off` takes them out again: the extension leaves Visual Studio, and the build service each running VM. |

### usb-setup

```
vmacmsrvctl usb-setup
```

Downloads the installer of usbipd-win 5.3.0 from its release on GitHub, checks it against its SHA-256 sum, and installs it; Windows asks for administrator rights. USB devices of this PC reach macOS through it. Where it is installed already, `usb-setup` says so.

### disk-list, smartcard-list

```
vmacmsrvctl disk-list [-j]
vmacmsrvctl smartcard-list [-j]
```

`disk-list` lists this PC's drives: their numbers, sizes, kinds, what they hold (APFS, HFS+, NTFS, exFAT, FAT32) with their drive letters, and whether a VM can have each. The drive Windows starts from, a drive with Windows' page file, and the drives with vMac-M and its VMs stay Windows'. `smartcard-list` lists the smart card readers Windows knows, security keys such as YubiKeys too.

### service

```
vmacmsrvctl service install|uninstall|start|stop|status
```

vMac-M's Windows service starts the VMs set to `start-host` as Windows starts, before anyone signs in, with no window and no sound, each after its delay. It sets macOS's clock after Windows slept, and shuts its VMs down before Windows shuts down: Windows waits up to 3 minutes for them. All but `status` need administrator rights; from a terminal without them, Windows asks.

The service runs the VMs as the system account, in Windows' session 0. The graphics driver must offer Vulkan there; where a VM does not start from the service, the log says why (`data\logs\vmac-m.log`).

### cleanup

```
vmacmsrvctl cleanup [--vm VM] [--windows] [--measure] [--include IDS] [--yes]
```

Disk cleanup: what vMac-M leaves on Windows, and caches, logs and build data in each running macOS. It lists what it would delete with sizes, and asks first unless `--yes`.

| Part | Where | By default |
|---|---|---|
| `layers` | Windows: disk layers no snapshot or clone needs, merged into the VM's disk; its size shows as `?` | yes |
| `bases` | Windows: disks that deleted linked clones and snapshots read through | yes |
| `rollback` | Windows: what VMs in rollback mode wrote where they were cut off | yes |
| `logs` | Windows: earlier logs of QEMU and of each VM | yes |
| `partial` | Windows: unfinished downloads | no |
| `installers` | Windows: downloaded macOS installers | no |
| `cache` | Windows: graphics caches | no |
| `caches` | macOS: caches of apps and of macOS | yes |
| `logs` | macOS: logs and crash reports | yes |
| `xcode` | macOS: Xcode's build data and simulator caches | yes |
| `snapshots` | macOS: Time Machine's local snapshots | yes |
| `trash` | macOS: the Trash of every user | no |

`--include` adds parts, comma-separated, or `all`. `--measure` lists and deletes nothing. `--vm` cleans that VM's macOS alone, `--windows` Windows alone.

### free-memory

```
vmacmsrvctl free-memory [--vm VM] [--standby]
```

Programs on Windows give back memory they hold but don't use, and each running macOS empties its disk cache (`purge`). `--standby` also empties Windows' standby list, its cache of files; Windows asks for administrator rights for it. Running VMs keep their memory on Windows.

### media-tools, download, convert

```
vmacmsrvctl media-tools [--update]
vmacmsrvctl download URL [--kind video|best|audio|mp3] [--to FOLDER] [--playlist]
vmacmsrvctl convert FILE... --to FORMAT [--out FILE]
```

`media-tools` downloads yt-dlp and FFmpeg from their releases on GitHub and checks each file against the release's list of SHA-256 sums; `--update` looks for newer releases. `download` and `convert` download them at their first use too.

`download` downloads a video or its sound from a web page into Downloads, or `--to` another folder (a shared folder puts it right into macOS). Respect the rights of the people who made it.

| `--kind` | |
|---|---|
| `video` | MP4 with H.264 and AAC, which plays in macOS, iOS and Windows (the default) |
| `best` | the best quality the site has, in MKV |
| `audio` | the sound, as AAC in M4A |
| `mp3` | the sound, as MP3 |

`convert` converts video and sound files. The new file goes beside the old one, under a name no file has yet, or to `--out`.

| `--to` | |
|---|---|
| `mp4` | MP4 video (H.264): plays everywhere |
| `hevc` | MP4 video (HEVC): half the size, for Apple devices |
| `prores` | MOV video (ProRes 422): for Final Cut Pro and iMovie |
| `gif` | animated GIF, 640 pixels wide at most |
| `m4a` | M4A sound (AAC) |
| `alac` | M4A sound (Apple Lossless) |
| `mp3` | MP3 sound |
| `wav` | WAV sound |

### setup, completion

```
vmacmsrvctl setup [--remove] [--no-autostart]
vmacmsrvctl completion [powershell|clink]
```

`setup` puts `vmacmctl` and `vmacmsrvctl` on the PATH of your user, sets up their Tab completion, puts vMac-M into the Start menu and starts it as you sign in (not with `--no-autostart`). `Install.cmd` runs it. `--remove` takes all of it away again. `completion` prints the script of Tab completion.

## Examples

**A build agent.** Start a VM with no window, build in a shared folder, and shut it down:

```powershell
vmacmctl start ci-mac --view headless
do { Start-Sleep 5; vmacmctl exec ci-mac -n 'true' 2>$null } until ($LASTEXITCODE -eq 0)
vmacmctl exec ci-mac --user builder -n 'cd /Volumes/Source/app && xcodebuild -scheme App -destination "generic/platform=iOS" build'
$result = $LASTEXITCODE
vmacmctl stop ci-mac
exit $result
```

`-n` keeps `exec` from waiting for the script's own input, which a CI system often leaves open.

**A fresh Mac for each run.** Rollback mode forgets each run's changes:

```powershell
vmacmctl set ci-mac --rollback-mode on
```

**VMs from a template.**

```powershell
vmacmctl clone macos --name base --template
vmacmctl clone base --name test-1 --linked
vmacmctl clone base --name test-2 --linked
vmacmctl list -a -o name,status,disk
```

**A shared folder and Docker.**

```powershell
vmacmctl set macos --shf-host-add Projects --path C:\Users\me\Projects --mode rw --docker on
vmacmctl start macos
vmacmctl exec macos --user me 'docker run --rm hello-world'
```

**What a VM is set to, as JSON.**

```powershell
vmacmctl list -i macos -j | ConvertFrom-Json
```
