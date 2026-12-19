# vmacmctl and vmacmsrvctl

`vmacmctl` controls vMac-M's VMs, and `vmacmsrvctl` vMac-M on the PC: its settings, its Windows service, the runners and the control plane for CI ([CI.md](CI.md)), the drives and smart card readers a VM can have, and the system tools. Both work in PowerShell, the Command Prompt and Windows Terminal, in the shells of WSL, in scripts and on build agents. The PowerShell module `vMacM` does the same with objects ([PowerShell module](#powershell-module)).

Setup and `Install.cmd` put them on the PATH of new terminals. They are in the folder `data\bin` of vMac-M, or in the folder that `data.txt` names.

- [Basics](#basics)
- [Tab completion](#tab-completion)
- [WSL](#wsl)
- [vmacmctl](#vmacmctl)
- [Xcode](#xcode)
- [vmacmsrvctl](#vmacmsrvctl)
- [PowerShell module](#powershell-module)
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
| Any other | `vmacmctl exec` and `vmacmctl run-job` pass on the exit code of the command in macOS; 124 means it ran out of time. |

`-j` gives JSON where a command lists something. Its characters beyond ASCII come escaped (`\u00fc`), so the output reads the same in any code page.

## Tab completion

**Tab** completes commands, options, VM names, snapshots, shared folders, smart card readers, drives and the values of options.

| Shell | |
|---|---|
| PowerShell 7 | Works after Setup or `Install.cmd`. |
| Windows PowerShell | Works once it may run scripts: `Set-ExecutionPolicy RemoteSigned CurrentUser` |
| Command Prompt | The Command Prompt completes only file names by itself. With [Clink](https://github.com/chrisant996/clink) installed, `vmacmsrvctl setup` adds the completion for it. |
| Windows Terminal | Completes as the shell in its tab does. |
| bash, zsh and fish in WSL | Work after `vmacmsrvctl wsl install` ([WSL](#wsl)). |

`vmacmsrvctl setup` adds a line to the PowerShell profiles of your user (`Documents\PowerShell\profile.ps1` and `Documents\WindowsPowerShell\profile.ps1`), between two comment lines that mark it. The same line lets PowerShell find the module `vMacM` ([PowerShell module](#powershell-module)). `vmacmsrvctl setup --remove` takes it out again. `vmacmsrvctl completion powershell` and `vmacmsrvctl completion clink` print the scripts.

## WSL
`vmacmctl` and `vmacmsrvctl` work in the shells of WSL 2 as they do in PowerShell: in bash, zsh and fish, in Debian, Ubuntu and other distributions. Put them there once, from Windows:

```powershell
vmacmsrvctl wsl install
```

Then, in a shell of the distribution:

```bash
vmacmctl list -a
cd /mnt/c/Projects/App && vmacmctl xcode-build .
vmacmctl xcode-build ~/src/Package
vm=$(vmacmctl list -H -o name | head -n 1)
vmacmctl exec "$vm" 'ls /Applications' | grep -i xcode
echo 'sw_vers' | vmacmctl exec "$vm" sh
```

| | In a shell of WSL |
|---|---|
| Files and folders | A command takes them as paths of Linux. `/mnt/c/Projects/App` is `C:\Projects\App`, and a path in the distribution's own file system, such as `/home/me/App`, reaches Windows as `\\wsl.localhost\Debian\home\me\App`. Links and mount folders count as the distribution has them. Relative paths and paths of Windows work as they are. What a command hands to macOS stays as it is: the command of `exec` and `xcode-shell`, and the arguments after `--` of `xcode-run`. |
| Output | Lines end with LF where the output goes to a pipe or a file, so `$(vmacmctl list -j)` and `vmacmctl list \| grep` work. What `exec`, `xcode-run` and `xcode-shell` pass on from macOS arrives byte for byte. A terminal shows text as UTF-8. |
| Paths in the output | JSON (`-j`) names files and folders as paths of Linux. So do a line that is a path alone, and the start of a build's message: `/mnt/c/Projects/App/main.swift(12,5): error : ...`. A path inside a sentence stays as Windows writes it, and so does a path on a drive the distribution has not mounted. |
| Input | What you pipe into `exec` goes to the command, as on Windows. Where only the output goes to a pipe, `exec` does not wait for the terminal. Keys typed while a command runs do not wait for the shell: WSL hands the terminal's input to a program of Windows for as long as it runs. |
| Ctrl+C | Stops a command as on Windows, and the command ends what it started in macOS, also where its output goes to a pipe or a file. `xcode-run` and `xcode-shell` pass each Ctrl+C on to their program in macOS. Where the output goes to a pipe or a file, Ctrl+\ ends a command at once. |
| Exit codes | As on Windows ([Basics](#basics)). A command that Ctrl+C stopped ends with 130, and a loop of the shell ends with it. |
| Variables | `VMACM_VM` and `VMACM_DATA` of the shell count. `VMACM_DATA` takes a path of Linux too. |
| Tab | Completes commands, options, VM names and values, and files where a command takes one. bash completes in every shell with the package `bash-completion`, and in its login shells without it. zsh needs `compinit` in its `.zshrc`, as for other commands. |

**Projects in the Linux file system.** The commands that work on a copy of the project in macOS take a project in the distribution's own file system, such as `~/src/Package`, as one on a drive of Windows: `xcode-build`, `xcode-test`, `xcode-clean`, `xcode-run`, `xcode-archive`, `xcode-schemes`, `xcode-sync` and `xcode-lsp`. Windows reads the project's files through WSL, which is slower than a drive of Windows. `xcode-tests` reads the project on this PC, and takes it too. `xcode-open`, `xcode-path` and `xcode-shell --cd` need a folder that macOS opens as a shared folder, and that is a folder on a drive of Windows alone. For a folder of the Linux file system they say so, and what to do: put such a project under `/mnt/c`.

**What `install` puts into a distribution.** The commands are small scripts that start the programs of this vMac-M on Windows: the programs themselves are not copied, and an update of vMac-M reaches WSL with it.

| File | |
|---|---|
| `/usr/local/bin/vmacmctl`, `/usr/local/bin/vmacmsrvctl` | the commands |
| `/usr/local/share/bash-completion/completions/vmacmctl`, `vmacmsrvctl` | Tab completion for bash |
| `/etc/profile.d/vmac-m.sh` | loads it in bash's login shells |
| `/usr/local/share/zsh/site-functions/_vmacmctl` | Tab completion for zsh |
| `/etc/fish/completions/vmacmctl.fish`, `vmacmsrvctl.fish` | Tab completion for fish |
| `/usr/local/share/vmac-m/manifest` | the list of these files, and of the folders made for them |

`vmacmsrvctl wsl remove` takes out the files of that list, and the folders where they are empty then. Nothing else in a distribution changes: no profile of a shell, no package, no `wsl.conf`.

**WSL 1.** `install` leaves WSL 1 distributions out. `vmacmsrvctl wsl install --distro NAME` puts the commands into one all the same: WSL 1 starts programs of Windows too, and names its files for Windows as WSL 2 does. vMac-M is tested with WSL 2.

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
vmacmctl window VM [--full-screen on|off]
```

`coherence` shows a running VM's windows on the Windows desktop, each on its own; `window` brings the VM's window back. Both need the vMac-M app, which they start where it doesn't run. With `--full-screen on` the window covers the screen it is on, and with `off` it comes back to its size and place, as **Ctrl+Alt+Enter** in it does.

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
| `--display-rest on\|off` | the display runs at one picture a second while nobody looks at it: the VM has no window, or Coherence shows no window of macOS (on). Off for a VM whose jobs test Mac apps by their windows. |
| `--keep-code on\|off` | QEMU keeps the code it translated for macOS's programs in a file of the VM, up to 4 GB, and takes it from there at the next start (on). `off` also deletes the file of a VM that is shut down. |
| `--large-pages on\|off` | the VM's memory, its translated code and its jump tables lie in large pages of Windows, where your account may lock pages in memory (`vmacmsrvctl large-pages on`): macOS runs faster, and that memory stays the VM's while it runs (on). `off` leaves the VM pages of 4 KB. |
| `--gpu ADAPTER` | the graphics adapter of this PC that draws macOS's screen and decodes and encodes its video: `auto`, `monitor`, `power-saving`, or its number or name from `vmacmsrvctl info`. `auto` takes the only one, or a graphics card before the processor's own; `monitor` takes the one that drives the screen the VM's window opens on; `power-saving` takes the processor's own first. |
| `--display-colors auto\|srgb\|p3` | the colors of macOS's display. `auto`: Display P3 on a screen whose colors Windows manages (HDR or automatic color management is on), else sRGB. `p3` suits a wide color screen that Windows does not manage. |
| `--variable-refresh auto\|off\|LOW-HIGH` | whether a G-SYNC, FreeSync or Adaptive-Sync screen that the VM's window covers refreshes as macOS's pictures come (`auto`). A range such as `48-144` names the rates of a screen that Windows does not tell them of. |
| `--ssh-port NUMBER` | SSH from Windows: `localhost:NUMBER` leads to macOS's SSH; 0 for none |
| `--startup-view window\|coherence\|headless` | how it starts |
| `--full-screen on\|off` | its window covers the whole screen as it opens. Ctrl+Alt+Enter in the window changes it at any time. |
| `--autostart off\|user-logon\|start-host` | start with Windows: as you sign in, or as Windows starts (needs the service) |
| `--autostart-delay SECONDS` | seconds to wait before it starts with Windows |
| `--shared-clipboard on\|off` | copy and paste between Windows and macOS |
| `--drag-and-drop on\|off` | drag files and text between Windows and macOS's windows in Coherence |
| `--window-surfaces on\|off` | Coherence shows each macOS window from a picture of its own, whole and with macOS's shadow (on), or cut out of the picture of macOS's whole screen. macOS asks once whether vMac-M Windows may record the screen |
| `--open-in-windows on\|off` | macOS opens its files in programs of Windows: **Open in Windows** in Finder's Open With, and `vmac-open FILE` in Terminal. Off, vMac-M asks in Windows at the first file. |
| `--notifications coherence\|always\|off` | macOS's notifications in Windows' notification center: while in Coherence, always, or never |
| `--keymap windows\|mac` | the shortcuts of macOS's windows in Coherence: those of Windows (Ctrl+C copies), or the Mac's own ([keymap](#keymap)) |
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
vmacmctl exec VM [--user NAME] [--timeout SECONDS] [-n] [--live] [--keychain-cert CERT]... COMMAND [ARG...]
vmacmctl enter VM [--user NAME]
```

`exec` runs a command in macOS and passes on what it prints and its exit code. One argument runs in the shell, so pipes and quotes work as in Terminal; more arguments run the program directly. It runs as root; `--user` runs it as that user, in a login shell with the user's PATH (Homebrew's too) and in the user's session of macOS, where the clipboard (`pbcopy`, `pbpaste`), `open` and the Simulator work as in Terminal.

What the command prints arrives whole and in order, whatever its size up to 1 GB, binary data too. In a Command Prompt, `vmacmctl exec VM tar -cf - FOLDER > folder.tar` copies a folder out of macOS; Windows PowerShell 5 rewrites binary data on its way into a file, so run such a line through `cmd /c` there. Have a command with more than 1 GB to say write a file.

What you pipe into `exec` goes to the command's input, once it ended. A script whose own input stays open, as on many CI systems and in background jobs, passes `-n`: the command gets no input, and `exec` doesn't wait for one. `--timeout` stops the command after that many seconds (3600). A stop, by `--timeout` or Ctrl+C, ends the command in macOS with every program it started.

`--live` shows what the command prints while it runs, as a build's log should; the output then counts as text, and a command with binary output runs without it. `--keychain-cert`, `--keychain-cert-password` and `--provisioning-profile` give the command signing certificates and profiles for this run alone ([CI.md](CI.md#signing-certificates-for-one-build)).

Options come before the command; a word that begins with `-` there is an option, and an unknown one is an error. A command that begins with `-` comes after `--`.

`enter` opens an interactive shell in macOS through SSH, with Windows' own SSH client. It needs `--ssh-port` and **Remote Login** in macOS's System Settings > General > Sharing.

### run-job

```
vmacmctl run-job TEMPLATE [OPTIONS] [--script FILE | COMMAND [ARG...]]
```

Runs a script or command in a new VM, a linked clone of a template or shut-down VM, shows what it prints while it runs, brings its artifacts to Windows and deletes the VM. Jobs of one template run side by side. The exit code is the job's ([CI.md](CI.md#jobs-in-one-time-vms)).

| Option | |
|---|---|
| `--script FILE` | a script file of Windows to run in macOS, in place of a command |
| `--user NAME` | the macOS user the job runs as (the one macOS signs in by itself, else root) |
| `--env NAME=VALUE` | a variable for the job; repeatable |
| `--pass-env NAME` | pass a variable of this terminal on to the job, such as a secret; repeatable |
| `--cd FOLDER` | the folder of macOS the job runs in (its own, `~/vmac-job`) |
| `--copy PATH[=MACPATH]` | a file or folder of Windows the job starts with, and where it goes (the job's folder); repeatable |
| `--artifact MACPATH` | a file or folder of macOS to bring back, with `*` and `?`; repeatable |
| `--out FOLDER` | where the artifacts go (`artifacts\JOB`) |
| `--results FOLDER` | a folder of Windows the job writes while it runs: macOS has it at `$VMACM_RESULTS` |
| `--timeout SECONDS` | seconds before the job is stopped (3600) |
| `--boot-timeout SECONDS` | seconds macOS may take to start (600) |
| `--cpus N`, `--memsize MB` | processors and memory of the job's VM (the template's) |
| `--keep never\|failed\|always` | keep the job's VM, shut down, to look at it |
| `--standby` | take a VM that stands by for the template, where one does |
| `--label TEXT` | a note for the job's VM, such as the build's number |
| `--keychain-cert`, `--keychain-cert-password`, `--provisioning-profile` | signing for this job alone, as for `exec` |
| `-q`, `--quiet` | no lines about the job's steps |
| `-j`, `--json` | the job's result as JSON, on the last lines |

### standby, standby-list, standby-remove, simulator-warm

```
vmacmctl standby TEMPLATE [--count N] [--simulator DEVICE]... [--user NAME] [--cpus N] [--memsize MB]
vmacmctl standby-list [-j]
vmacmctl standby-remove [TEMPLATE]
vmacmctl simulator-warm TEMPLATE --device DEVICE... [--user NAME] [--standby N] [--cpus N] [--memsize MB]
```

`standby` prepares VMs that stand by for jobs of a template: started, signed in, with the simulated devices of `--simulator` running, and paused. `run-job TEMPLATE --standby` takes one and runs within seconds. `standby-list` lists them, and `standby-remove` turns them off and deletes them: a template's, or all.

`simulator-warm` starts simulated devices once inside the template itself, so that its clones start them in a fraction of the first start's minutes; `--standby N` then prepares that many standby VMs with the devices running ([CI.md](CI.md#simulators-that-are-ready)).

### build

```
vmacmctl build [-f FILE] [--check] [--fresh] [--replace] [--template on|off] [--env NAME=VALUE]... [--pass-env NAME]... [-j]
```

Builds a template from a vmacfile (`vmacfile.yaml` in this folder, or `-f FILE`): macOS from an IPSW or a clone, an account, settings, Xcode, simulator runtimes, Homebrew packages, a CI runner, files and scripts ([CI.md](CI.md#templates-from-a-vmacfile) has the file's settings). A build that stopped goes on from its step when the command runs again.

| Option | |
|---|---|
| `--check` | read the vmacfile and list the steps, and build nothing |
| `--fresh` | discard a build of this name that stopped, and start over |
| `--replace` | put the new template in the place of one of the same name, once it is built |
| `--template on\|off` | seal the result as a template, or leave a VM (the vmacfile's `template`) |
| `--env NAME=VALUE`, `--pass-env NAME` | variables for the steps; repeatable |
| `-j`, `--json` | the result as JSON, on the last lines |

### runner-install, gitlab-executor

```
vmacmctl runner-install VM github|gitlab [--version VERSION] [--user NAME]
vmacmctl gitlab-executor config|prepare|run|cleanup [--template NAME] [--user NAME] [--cpus N] [--memsize MB] [--standby]
```

`runner-install` puts the runner program of GitHub Actions (into `~/actions-runner` of `--user`, or of the person signed in) or of GitLab (into `/usr/local/bin`) into a running VM. macOS downloads it from its maker and checks it against the maker's SHA-256 sum; `--version` names another version than the newest.

`gitlab-executor` is what GitLab Runner calls for each part of a job, once its `config.toml` has the lines `vmacmsrvctl runner gitlab-config` prints ([CI.md](CI.md#gitlab-runner)).

### launch-app

```
vmacmctl launch-app VM APP
```

Opens one Mac app on the Windows desktop, by its name or bundle ID, and nothing else of the VM. A VM that is off starts with its window off the screen; a VM that runs with no window, in vMac-M's service too, shows the app's windows through the vMac-M app. Once the app's last window is closed, nothing of the VM shows ([CI.md](CI.md#one-mac-app-on-the-desktop)).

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

### open, open-with

```
vmacmctl open VM [--app APP] FILE...
vmacmctl open-with VM [--apps] [--refresh] [--add APP [--types "EXT..."] [--no-shortcut]] [--remove APP] [--remove-all] [-j]
```

`open` opens files of Windows in macOS: in the Mac app `--app` names, by its name or bundle ID, or each in the app macOS has for it. A VM that is off starts first, and the files open once someone is signed in. A file in a shared folder opens where it lies. Of any other file, vMac-M keeps a copy for macOS and carries what the app saves back to the file of Windows. Where both changed, it writes over neither: macOS's version goes beside the file, with "(from macOS)" in its name.

`open-with` lists the Mac apps Windows offers under **Open with**, or changes them:

| Option | |
|---|---|
| `--apps` | the apps macOS has, with the kinds of files each opens |
| `--refresh` | read the apps from macOS anew; the VM must run |
| `--add APP` | have Windows offer a Mac app, by its name or bundle ID; repeatable |
| `--types "EXT..."` | with one `--add`: the file name extensions to offer it for, such as `"txt md"`; none: those the app names |
| `--no-shortcut` | with `--add`: no shortcut of the app in the Start menu |
| `--remove APP` | offer a Mac app no longer; repeatable |
| `--remove-all` | offer none of the VM's apps any longer |

Windows shows each app under its name with the VM's after it, such as **TextEdit (macOS)**, and with the app's own icon. An app with no extensions shows for every file under **Choose another app**. Each added app also gets a shortcut in the Start menu's folder **vMac-M**, which opens the app as `vmacmctl launch-app` does.

### copy

```
vmacmctl copy VM SOURCE... TARGET [--user NAME]
```

Copies files and folders between Windows and a running macOS. A path of macOS has `mac:` before it, and `mac:~/` is the home folder of the person signed in at the Mac. All sources are on one side.

```powershell
vmacmctl copy macos C:\Notes.txt C:\Pictures mac:/Users/Shared/
vmacmctl copy macos mac:/var/log/install.log mac:~/Reports C:\Logs
```

Copies to macOS belong to the person signed in at the Mac, or to `--user NAME`. macOS keeps a person's Desktop, Documents and Downloads folders from other programs, so a copy out of them fails with "Operation not permitted": move the file to another folder in macOS first.

### screenshot

```
vmacmctl screenshot VM [--out FILE]
```

Saves a picture of a running VM's screen as `.png`, `.jpg` or `.bmp`, also in Coherence and for a VM that runs with no window. Without `--out` it goes to `Pictures\vMac-M`, and the command prints the file's path. A display that rests, in a VM with no window, has twice its pixels each way, and so has its picture ([CI.md](CI.md#one-mac-app-on-the-desktop)).

### graphics-trace

```
vmacmctl graphics-trace VM [--seconds N] [--parts] [-j]
```

Times the graphics requests macOS sends on a running VM, and shows where their time goes: from macOS to QEMU, to Reims, to the GPU, and back to macOS. It runs for 5 seconds, or for `--seconds N`, up to 600. Use macOS meanwhile, since the trace times what macOS draws: move a window, scroll, or play a video.

```powershell
vmacmctl graphics-trace macos --seconds 10
```

```
macOS on macOS sent 372 graphics requests in 10.0 s, 37 a second.

  A request's way                                             average   share
  macOS hands a request over -> QEMU has it                  0.538 ms    12 %
  QEMU has it                -> Reims passed it on            2.56 ms    59 %
  Reims passed it on         -> the GPU finished             0.922 ms    21 %
  the GPU finished           -> macOS takes the interrupt    0.324 ms     7 %

Before the hand-over, macOS builds a request for 4.49 ms on average.
Most of the time is macOS's own work before the hand-over: look first at how fast macOS's processors run in the VM.
Frames: 239 shown, 23.9 a second. A finished frame is on its way to the screen 1.88 ms later (longest 4.06 ms); macOS hears of it 7.79 ms after that, at its screen's next refresh.
Shaders: no pipeline made; no request waited for one.
```

| The longest step | Look first at |
|---|---|
| macOS hands a request over -> QEMU has it | How fast macOS's processors run in the VM |
| QEMU has it -> Reims passed it on | The graphics card in QEMU and Reims, and how much a request asks for |
| Reims passed it on -> the GPU finished | Shaders, the work a request asks for, and the graphics adapter and its driver |
| the GPU finished -> macOS takes the interrupt | How the completion is handled, the interrupt, and how macOS schedules its threads |

*Before the hand-over* is the time macOS itself spends on a request. *Frames* says how soon a finished frame is on its way to the screen. *Shaders* counts the pipelines the adapter's driver made meanwhile, and the requests that waited for one.

| Option | |
|---|---|
| `--seconds N` | How long the trace runs: 1 to 600 seconds |
| `--parts` | Also every part that was timed, with its count, average, usual time, 95 % and longest |
| `-j` | JSON: the steps, the frames, the shaders and every part, times in milliseconds |

The trace changes nothing in the VM, and costs a few readings of the clock for each request while it runs ([GUIDE.md](GUIDE.md#where-graphics-time-goes)).

### keymap

```
vmacmctl keymap [--add FROM=TO [--app APP] [--note TEXT]] [--remove FROM [--app APP]] [--reset] [-j]
```

Lists the rules of the `windows` keymap, which gives macOS's windows the shortcuts of Windows in Coherence: the shortcut of Windows, what macOS gets for it, and where the rule holds. `vmacmctl set VM --keymap windows|mac` chooses a VM's keymap.

| Option | |
|---|---|
| `--add FROM=TO` | a rule of your own: `Ctrl+Shift+Z=Cmd+Shift+Z`. `FROM=` passes the keys on as they are. Rules of your own come first. |
| `--app APP` | the rule holds in one app, by its bundle ID, or in the terminal apps: `terminals` |
| `--note TEXT` | what the rule is for |
| `--remove FROM` | take away a rule of your own |
| `--reset` | take away all rules of your own |

Shortcuts name the modifier keys of either side: `Ctrl` or `Control`, `Alt` or `Option`, `Shift`, `Win` or `Cmd`. Your rules are in `keymap.json` in the data folder, and VMs in Coherence take a change at once.

## Xcode

These commands build, test, run and open Xcode projects, Xcode workspaces and Swift packages of Windows in a VM's Xcode. Visual Studio's extension uses them too ([VISUAL-STUDIO.md](VISUAL-STUDIO.md)). `PROJECT` is a `.xcodeproj`, a `.xcworkspace`, a `Package.swift`, or a folder with one of them. They need vMac-M's developer tools: `vmacmsrvctl set --developer-tools on`.

Before a build, they check that the Xcode in macOS is ready: its license accepted and its first launch done. Where not, they say what to run, such as `vmacmctl exec VM xcodebuild -license accept`; `xcode-info` shows both for each Xcode.

Each of them works with the VM of `--vm`, else of the environment variable `VMACM_VM`, else the default VM of Visual Studio's **Tools > Options > vMac-M**, else the only VM, the only running one, or the one named `macos`. A VM that is off starts without a window, or with one where `--window` asks for it. Xcode's tools run as the user at the Mac's screen: where macOS signs a user in by itself, a command that comes right after the VM's start waits for that user's desktop.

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
| `--results FILE` | `xcode-test`: each test's result as JSON, written anew as tests end and whole at the end |
| `--junit FILE` | `xcode-test`: a JUnit XML report, written anew as tests end and whole at the end |
| `--result-bundle FOLDER` | `xcode-test`: Xcode's result bundle (`.xcresult`) in this folder of Windows, while the tests run. A Swift package tested on the Mac runs through `swift test`, which writes none: `--junit` gives its report. |
| `--test-diagnostics` | `xcode-test`: Xcode collects the diagnostics of a simulated or real device after a test that failed, into the result bundle. Without it vMac-M leaves that out: it takes ten minutes and more on an emulated processor. |
| `--keychain-cert`, `--keychain-cert-password`, `--provisioning-profile` | `xcode-build`, `xcode-test`, `xcode-archive`: signing for this build alone ([CI.md](CI.md#signing-certificates-for-one-build)) |
| `--list` | `xcode-test`: list the tests instead of running them |

Errors and warnings name the files of Windows they are about. The exit code is 0 where the build or every test succeeded.

### xcode-tests

```
vmacmctl xcode-tests PROJECT [-j]
```

Lists the tests of a project as its sources on Windows declare them, XCTest and Swift Testing, with the file and line of each. It needs no VM and no build.

### xcode-archive

```
vmacmctl xcode-archive PROJECT [OPTIONS] [--method M] [--out FOLDER] [--export-options FILE] [-j]
```

Archives a scheme in macOS and brings what Xcode exports of it to Windows: an `.ipa` for a device, the app as a ZIP file or an installer package for the Mac. It takes the options of `xcode-build`, with Release as its configuration and `mac` or `generic:PLATFORM` as its destination, and:

| Option | |
|---|---|
| `--method M` | how Xcode exports the archive: `debugging` (the default), `release-testing`, `app-store-connect`, `enterprise`, `developer-id` or `mac-application` |
| `--out FOLDER` | the folder of Windows the exported files go to (`build\archive` in the project's folder, which the copy to macOS leaves out) |
| `--export-options FILE` | a property list of export options of your own, as Xcode's Organizer writes one |
| `-j`, `--json` | the archive and the exported files as JSON, on the last line |

Where Xcode can't sign the export, because no team is set, the command packs the archived app as it is and says so.

### xcode-simulator

```
vmacmctl xcode-simulator ACTION [DEVICE] [VALUE...] [--vm VM] [--out FILE] [--seconds N] [--codec h264|hevc] [-j]
```

Works with the simulated devices of Xcode's Simulator. `DEVICE` is a device's name or ID from `list`.

| Action | |
|---|---|
| `list` | the simulated devices, with their system and whether they run |
| `boot DEVICE`, `shutdown DEVICE` | start a device, or turn it off |
| `erase DEVICE` | set a device back to new: its apps, files and settings go. One that runs shuts down first. |
| `screenshot DEVICE` | a picture of its screen, to `--out` or `Pictures\vMac-M` |
| `record DEVICE --out FILE.mp4` | a video of its screen, until Ctrl+C or for `--seconds N`, as H.264 or with `--codec hevc`. The PC's graphics adapter encodes it. |
| `open-url DEVICE URL` | open a web page or an app's link |
| `install DEVICE APP` | install an `.app` folder built for the Simulator, or a ZIP file of one |
| `uninstall DEVICE BUNDLE-ID` | remove an app |
| `launch DEVICE BUNDLE-ID [ARG...]`, `terminate DEVICE BUNDLE-ID` | start or end an app |
| `push DEVICE BUNDLE-ID FILE` | send the app a test notification: the JSON a push service would deliver |
| `appearance DEVICE light\|dark` | the device's look |
| `location DEVICE LATITUDE,LONGITUDE` | where the device says it is; `clear` for nowhere |

A device that started a moment ago is slow for some minutes: an action that gets no answer in time tries again twice before it fails.

`push` takes a file such as `{"aps":{"alert":"Hello"}}`. The device shows the notification for an app that may notify, which an app asks its user for at its first start; for any other app the device refuses it, and the command ends with the device's reason.

### xcode-log

```
vmacmctl xcode-log [--vm VM] [--destination D] [--process NAME] [--predicate P] [--level default|info|debug]
```

Shows the log of macOS, or of a simulated device with `--destination simulator:NAME-OR-ID`, as it is written, until Ctrl+C. `--process` shows only what one program writes, and `--predicate` takes a filter as macOS's `log` command does, such as `'subsystem == "com.example.app"'`.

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

Shows vMac-M's state on this PC: its version, the data folder and its free space, the VMs, the service, the app, the developer tools, the backup folder and File History, Docker Desktop, the smart card readers, the media tools, the memory, whether your account may use large pages, the processors, and the graphics adapters with the numbers `vmacmctl set VM --gpu` takes.

### check

```
vmacmsrvctl check [-j]
```

Looks over this PC, vMac-M's programs, its setup in Windows, the developer tools and each VM, and says what doesn't work and what to do about it. It changes nothing. Each line is `ok`, a `note` for what works and could be better, or a `problem`; the command ends with 1 where it finds a problem. The Control Center shows the same under **Help > Check this installation**.

### set

```
vmacmsrvctl set [--backup-folder FOLDER] [--start-with-windows on|off] [--coherence-menu-bar on|off|always] [--developer-tools on|off]
```

| Option | |
|---|---|
| `--backup-folder FOLDER` | where backups of VMs go; the ones in the folder before stay there |
| `--start-with-windows on\|off` | the vMac-M app starts as you sign in, and starts the VMs set to `user-logon` |
| `--coherence-menu-bar on\|off\|always` | Coherence shows macOS's menu bar at the top of the screen: while a window of macOS is in front (`on`), all the time (`always`), or never (`off`) |
| `--developer-tools on\|off` | vMac-M's extensions in Visual Studio and Visual Studio Code, its plugin in the JetBrains IDEs and Android Studio you have started once, and Xcode's build service in the VMs for them and the `xcode-...` commands. `on` puts them in, `off` takes them out again: the extensions leave the editors, and the build service each running VM. |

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

### runner

```
vmacmsrvctl runner add NAME --repo OWNER/REPO --template TEMPLATE --token-env NAME [OPTIONS]
vmacmsrvctl runner set NAME [OPTIONS]
vmacmsrvctl runner remove NAME
vmacmsrvctl runner list [-j]
vmacmsrvctl runner status [-j]
vmacmsrvctl runner check NAME
vmacmsrvctl runner run
vmacmsrvctl runner gitlab-config --template TEMPLATE [--user NAME] [--cpus N] [--memsize MB] [--standby 1]
```

A runner watches a repository of GitHub Actions and gives each job that waits for its labels a VM of its own, a clone of the template that goes with the job ([CI.md](CI.md#runners-for-github-actions)). The runners work in vMac-M's service, or in a terminal with `runner run`. `gitlab-config` prints the settings with which GitLab Runner does the same ([CI.md](CI.md#gitlab-runner)).

| Option | |
|---|---|
| `--repo OWNER/REPO` | a repository whose jobs it takes; repeatable with `--org` |
| `--org NAME` | register the runners with an organization, for the repositories named |
| `--template NAME` | the template each job's VM is a clone of |
| `--vm VM`, `--mode persistent` | one VM that holds a runner you registered, and rests between jobs |
| `--labels LABELS` | the runner's labels, comma-separated (`self-hosted,macOS,ARM64,vmac-m`) |
| `--max N` | how many job VMs run at once (1) |
| `--user NAME` | the macOS user the runner runs as (the one the template signs in) |
| `--cpus N`, `--memsize MB` | processors and memory of each job's VM (the template's) |
| `--standby N` | how many VMs stand by for the next jobs (0) |
| `--idle pause\|stop`, `--idle-seconds SECONDS` | what a persistent VM does when no job is left, and after how long (pause, 300); for a job VM, how long its runner waits for a job |
| `--poll SECONDS` | seconds between looks at the queue (20) |
| `--runner-folder FOLDER` | where GitHub's runner lies in macOS, from the user's home (`actions-runner`) |
| `--runner-group ID` | with `--org`: the ID of the runner group the runners join (1, the default group) |
| `--api-url URL` | GitHub Enterprise Server's API: `https://HOST/api/v3` |
| `--token-env NAME`, `--token-stdin` | the access token: from a variable, or from the input |
| `--enabled on\|off` | `set`: whether the runner works |

### api

```
vmacmsrvctl api status [-j]
vmacmsrvctl api enable [--port N] [--address IP] [--max-jobs N]
vmacmsrvctl api disable
vmacmsrvctl api token [--new]
vmacmsrvctl api run
vmacmsrvctl api request METHOD PATH [--body JSON | --body-file FILE]
```

The control plane: an HTTP API on the pipe `\\.\pipe\vMac-M.api` and on a port of this PC (7310), through which other programs make VMs, run jobs and read logs ([CI.md](CI.md#the-control-plane) lists the requests). `enable` turns it on and makes its token; vMac-M's service hosts it, or `api run` in a terminal. `token` prints the token for the port, and `--new` makes another. `request` sends one request through the pipe and prints the answer: `vmacmsrvctl api request GET /v1/vms`.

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
| `jobs` | Windows: VMs of jobs that were cut off, standby VMs that stopped, and logs of the control plane's jobs from over 30 days ago | yes |
| `logs` | Windows: earlier logs of QEMU and of each VM | yes |
| `partial` | Windows: unfinished downloads | no |
| `installers` | Windows: downloaded macOS installers | no |
| `cache` | Windows: graphics caches | no |
| `code` | Windows: the translated code of the VMs that are shut down, and of jobs while none runs | no |
| `caches` | macOS: caches of apps and of macOS | yes |
| `logs` | macOS: logs and crash reports | yes |
| `xcode` | macOS: Xcode's build data and simulator caches | yes |
| `snapshots` | macOS: Time Machine's local snapshots | yes |
| `trash` | macOS: the Trash of every user | no |

`--include` adds parts, comma-separated, or `all`. `--measure` lists and deletes nothing. `--vm` cleans that VM's macOS alone, `--windows` Windows alone.

### large-pages

```
vmacmsrvctl large-pages [on|off]
```

With no word it says whether your Windows account may lock pages in memory, which large pages need, and how much memory of each running VM lies in them. `on` gives your account the right and `off` takes it away: Windows asks for administrator rights, and the change counts from your next sign-in to Windows. [GUIDE.md](GUIDE.md#large-pages) says what large pages are, what they gain and what they cost.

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

`setup` puts `vmacmctl` and `vmacmsrvctl` on the PATH of your user, sets up their Tab completion and the PowerShell module, puts vMac-M into the Start menu and starts it as you sign in (not with `--no-autostart`). It also tells Windows the name and icon of vMac-M's notifications, writes the programs of the Mac apps under **Open with** anew, and, with the developer tools on, puts the extensions into the editors. Setup and `Install.cmd` run it. `--remove` takes all of it away again. `completion` prints the script of Tab completion.

### wsl
```
vmacmsrvctl wsl status [--distro NAME] [-j]
vmacmsrvctl wsl install [--distro NAME]
vmacmsrvctl wsl remove [--distro NAME]
```

vMac-M's commands in the Linux distributions of WSL ([WSL](#wsl)).

`install` puts `vmacmctl` and `vmacmsrvctl` into every WSL 2 distribution with a shell, or into the one of `--distro`, with their Tab completion for bash, zsh and fish. It writes as root through `wsl.exe -d NAME -u root`, so it asks for no password, and starts a distribution that is off. A second `install` brings the files up to date. Where a file of another program has the name of one of its own, it changes nothing in that distribution and says so. It leaves the distributions of Docker Desktop, Rancher Desktop and Podman as they are, whatever is named.

`remove` takes out what `install` put in: from the distribution of `--distro`, or from every one. Both work from a shell of WSL too.

`vmacmsrvctl setup` brings the commands up to date in the distributions that have them, and `vmacmsrvctl setup --remove` takes them out.

`status` lists the distributions with their WSL version, whether they run, their shells, and vMac-M's commands in each. It starts each distribution for a moment to look into it.

| `status` says | |
|---|---|
| `current` | the commands of this vMac-M |
| `of another vMac-M` | those of another version, or of a vMac-M in another folder: `install` brings them up to date |
| `incomplete` | some of their files are gone: `install` puts them in again |
| `none` | no commands |

`-j` gives for each distribution `name`, `default`, `wsl` (1 or 2), `running`, `owner` (the tool whose own distribution it is, else empty), `commands` (`current`, `other`, `incomplete`, `none` or `unknown`), `tools` (the folder whose programs the commands start), `shells`, `bashCompletion` and `problem`.

## PowerShell module

The module `vMacM` has 105 cmdlets for what `vmacmctl` and `vmacmsrvctl` do. They return objects instead of text, so VMs go through the pipeline:

```powershell
Get-VMac | Where-Object State -eq running | Stop-VMac
```

It works in Windows PowerShell 5.1 and PowerShell 7, and an import takes about 50 ms. Setup and `Install.cmd` put it into `data\bin\PowerShell\vMacM`; new terminals load it at the first use of one of its cmdlets. A script that runs without your profile, as on a build agent, imports it first:

```powershell
Import-Module "$(Split-Path (Get-Command vmacmctl).Source)\PowerShell\vMacM"
```

`Get-Command -Module vMacM` lists the cmdlets, `Get-Help Start-VMac -Full` shows one's parameters and examples, and `Get-Help about_vMacM` the module as a whole.

| To do this | Cmdlets |
|---|---|
| List VMs, templates and archived VMs | `Get-VMac` |
| Start, shut down, restart, reset, pause, continue | `Start-VMac`, `Stop-VMac`, `Restart-VMac`, `Reset-VMac`, `Suspend-VMac`, `Resume-VMac` |
| Show a VM in its window or in Coherence | `Show-VMac` |
| Make, copy, delete | `New-VMac`, `Copy-VMac`, `Remove-VMac` |
| Change settings | `Set-VMac` |
| A picture of a VM's screen | `Save-VMacScreenshot` |
| Where the time of a VM's graphics requests goes | `Measure-VMacGraphics` |
| Copy files between Windows and macOS, open files of Windows in Mac apps | `Copy-VMacItem`, `Open-VMacFile` |
| Mac apps under **Open with**, and one Mac app alone on the desktop | `Get-VMacApp`, `Get-VMacOpenWith`, `Add-VMacOpenWith`, `Remove-VMacOpenWith`, `Start-VMacApp` |
| The shortcuts of Coherence | `Get-VMacKeymapRule`, `Add-VMacKeymapRule`, `Remove-VMacKeymapRule`, `Reset-VMacKeymap` |
| Shared folders, smart cards, drives | `Add-VMacSharedFolder`, `Set-VMacSharedFolder`, `Remove-VMacSharedFolder`, `Add-VMacSmartCard`, `Remove-VMacSmartCard`, `Add-VMacDrive`, `Remove-VMacDrive` |
| Run a command in macOS, open a shell, renew vMac-M's tools | `Invoke-VMacCommand`, `Enter-VMac`, `Install-VMacTools` |
| Snapshots | `Get-VMacSnapshot`, `New-VMacSnapshot`, `Restore-VMacSnapshot`, `Remove-VMacSnapshot` |
| Archives and backups | `Compress-VMac`, `Expand-VMac`, `Backup-VMac`, `Get-VMacBackup`, `Restore-VMac` |
| USB devices | `Get-VMacUsbDevice`, `Connect-VMacUsbDevice`, `Disconnect-VMacUsbDevice`, `Unregister-VMacUsbDevice` |
| vMac-M on this PC | `Get-VMacHost`, `Set-VMacHost`, `Test-VMacInstallation`, `Get-VMacDisk`, `Get-VMacSmartCardReader` |
| vMac-M's commands in WSL | `Get-VMacWsl`, `Install-VMacWsl`, `Uninstall-VMacWsl` |
| Disk cleanup, memory cleaner, media | `Clear-VMacDisk`, `Clear-VMacMemory`, `Save-VMacMedia`, `Convert-VMacMedia` |
| Build, test, run, clean and archive Xcode projects | `Invoke-VMacBuild`, `Test-VMacProject`, `Start-VMacProject`, `Clear-VMacBuild`, `Export-VMacArchive` |
| Schemes, tests, destinations, Xcodes | `Get-VMacScheme`, `Get-VMacTest`, `Get-VMacDestination`, `Get-VMacXcode` |
| New projects, Xcode, the project's copy in macOS | `New-VMacProject`, `Open-VMacProject`, `Sync-VMacProject` |
| Simulated devices | `Get-VMacSimulator`, `Start-VMacSimulator`, `Stop-VMacSimulator`, `Reset-VMacSimulator`, `Set-VMacSimulator`, `Save-VMacSimulatorScreenshot`, `Save-VMacSimulatorVideo` |
| Apps in a simulated device | `Install-VMacSimulatorApp`, `Uninstall-VMacSimulatorApp`, `Start-VMacSimulatorApp`, `Stop-VMacSimulatorApp`, `Open-VMacSimulatorUrl`, `Send-VMacSimulatorNotification` |
| The log of the Mac or a device | `Get-VMacLog` |
| A job in a one-time VM | `Invoke-VMacJob` |
| VMs that stand by for jobs, and simulated devices started once in a template | `Get-VMacStandby`, `New-VMacStandby`, `Remove-VMacStandby`, `Initialize-VMacSimulator` |
| A template from a vmacfile, a CI runner's program in a VM | `New-VMacTemplate`, `Install-VMacRunner` |
| Runners for GitHub Actions, the settings for GitLab Runner | `Get-VMacRunner`, `Add-VMacRunner`, `Set-VMacRunner`, `Remove-VMacRunner`, `Test-VMacRunner`, `New-VMacGitLabRunnerConfig` |
| The control plane | `Get-VMacApi`, `Enable-VMacApi`, `Disable-VMacApi`, `Get-VMacApiToken`, `New-VMacApiToken`, `Invoke-VMacApi` |

A cmdlet takes a VM by the name of its folder or the name Windows shows of it, as a value or from the pipeline. `Get-VMac` lists every VM, running or not. What belongs to a VM (snapshots, shared folders, drives, USB devices, Mac apps) carries the VM's name, so it goes into the cmdlets for it with nothing more to type. **Tab** completes VM names, snapshots, shared folders, smart card readers, drives, USB devices, graphics adapters, Mac apps, keymap rules, WSL distributions, destinations, simulated devices and tests.

| What a tool does | What the cmdlet makes of it |
|---|---|
| Lists something | Objects, such as `vMacM.VM` and `vMacM.Snapshot` |
| Prints a step, such as `Copying the disk: 40%` | PowerShell's progress display |
| Prints anything else | Information on the console, which stays out of the pipeline; `6>$null` hides it |
| Fails | An error with the tool's message that ends the cmdlet. Its ID says which kind: `VMNotFound`, `VMNotRunning`, `VMacUsage`, `VMacFailed` |

PowerShell asks before `Remove-VMac`, `Reset-VMac`, `Stop-VMac -Kill`, `Restore-VMacSnapshot`, `Remove-VMacSnapshot`, `Clear-VMacDisk`, `Reset-VMacSimulator`, `Remove-VMacOpenWith -All` and `Reset-VMacKeymap`, which lose data, unsaved work or settings of your own. `-Confirm:$false` answers for a script, and `-WhatIf` shows what a cmdlet would do. Windows asks for administrator rights where the tools do.

`Invoke-VMacCommand` returns the lines a command prints in macOS and puts its exit code into `$LASTEXITCODE`. `Invoke-VMacBuild` returns `Succeeded`, `Errors` and `Warnings`; `Test-VMacProject` returns each test's `Outcome`. `Test-VMacInstallation` returns each finding's `State`; a problem is its answer and no error. `Save-VMacSimulatorVideo` records for `-Seconds`, or until Ctrl+C in a console.

**A build agent.**

```powershell
Start-VMac ci-mac -View Headless -Wait
$build = Invoke-VMacBuild C:\Source\App -Configuration Release -Destination generic:iOS
Stop-VMac ci-mac
if (-not $build.Succeeded) { $build.Errors | Format-Table File, Line, Message; exit 1 }
```

**VMs from a template.**

```powershell
Copy-VMac macos -NewName base -Template
1..2 | ForEach-Object { Copy-VMac base -NewName "test-$_" -Linked }
Get-VMac test-* | Format-Table Name, State, DiskGB
```

**The tests that failed.**

```powershell
Test-VMacProject C:\Source\App -Quiet | Where-Object Outcome -eq failed | Format-List Id, Messages
```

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

**From WSL.** Build a package of the Linux file system, and count the compiler's errors:

```bash
cd ~/src/Package
vmacmctl xcode-build . | tee build.txt
grep -c ': error :' build.txt
```
