# vMac-M guide

Each feature of vMac-M in detail. [README.md](../README.md) has the overview and the installation, and [CLI.md](CLI.md) the commands of `vmacmctl` and `vmacmsrvctl`.

- [The Control Center](#the-control-center)
- [Views: window, Coherence, no window](#views-window-coherence-no-window)
- [Coherence](#coherence)
- [Clipboard](#clipboard)
- [Shared folders](#shared-folders)
- [Docker](#docker)
- [SSH and the network](#ssh-and-the-network)
- [New VMs](#new-vms)
- [Clones, linked clones and templates](#clones-linked-clones-and-templates)
- [Snapshots](#snapshots)
- [Rollback mode](#rollback-mode)
- [Archives](#archives)
- [Backups and File History](#backups-and-file-history)
- [Starting with Windows](#starting-with-windows)
- [Icons and groups](#icons-and-groups)
- [USB devices](#usb-devices)
- [Drives of the PC](#drives-of-the-pc)
- [Smart cards and security keys](#smart-cards-and-security-keys)
- [Disk cleanup](#disk-cleanup)
- [Free memory](#free-memory)
- [Media download and conversion](#media-download-and-conversion)
- [No window: build agents and the service](#no-window-build-agents-and-the-service)
- [VMs inside macOS](#vms-inside-macos)
- [vMac-M's tools in macOS](#vmac-ms-tools-in-macos)
- [Where vMac-M keeps what](#where-vmac-m-keeps-what)

## The Control Center

**vMac-M** in the Start menu opens the Control Center. vMac-M stays in the notification area of the taskbar when you close it; its icon opens the Control Center again, and its menu starts and stops your VMs.

The Control Center shows each VM as a tile with its icon, its state and its hardware, grouped by the groups you give them, then the templates and the archived VMs. Double-click a VM to start it or to bring it to the front. Right-click it, or open the **VM** menu, for everything you can do with it. The search box finds VMs by name, group and description.

<p align="center"><img src="images/vm-menu.png" width="640" alt="The Control Center's VM menu: show, Coherence, shut down, restart, pause, reset, permissions, tools, settings, snapshots, USB devices, clone, back up, archive, folder, delete"></p>

| Menu | |
|---|---|
| File | A new VM, a VM from a backup, closing the window, quitting vMac-M |
| VM | What the right-click menu of the selected VM has |
| Tools | Disk cleanup, free memory, media download and conversion |
| Settings | vMac-M at sign-in, macOS's menu bar in Coherence, the backup folder, the Windows service, `vmacmctl` in terminals |
| Help | This guide, the log, the data folder |

Quitting vMac-M leaves running VMs running, with no Coherence and no shared clipboard until vMac-M starts again. VMs in Coherence show in their windows then.

## Views: window, Coherence, no window

| View | |
|---|---|
| Window | macOS in a window of its own, a window for each display. macOS follows the window's size. |
| Coherence | Each window of macOS in a window of Windows, on the desktop and the taskbar |
| No window (headless) | macOS runs with no window: for build agents, the service, and VMs you reach through SSH or `vmacmctl exec` |

Each VM starts in the view of its settings (**Settings > General > Starts**). A running VM switches between window and Coherence at any time; a VM that runs with no window shows no window until its next start.

<p align="center"><img src="images/window-view.jpg" width="900" alt="macOS in its window on Windows: Finder on a shared folder, and Terminal"></p>

In its window, macOS takes the mouse and the keyboard once you click into it. **Ctrl+Alt+Windows** gives them back to Windows; the window's title says so while macOS has them.

At each start, macOS waits at its login window until you sign in. vMac-M's agent, and with it the clipboard and Coherence, starts as you sign in. **Automatically log in as** in macOS's System Settings > Users & Groups skips the login window.

**Pictures a second.** macOS draws a picture for each refresh of its display while anything on it moves, and its emulated processor needs about 10 ms for one. So macOS's display runs at 60 pictures a second by default, also on a 144 or 240 Hz screen, where it used to keep one processor busy all the time and still reach only 75. **Settings > Hardware > Pictures a second** offers 120, and as many as the PC's screen shows; `vmacmctl set VM --display-refresh` takes any number from 24 to 480. On a screen whose rate is no multiple of the number, the display takes the nearest whole part of the screen's rate: 72 on a 144 Hz screen, 55 on 165 Hz. The setting counts from the VM's next start.

## Coherence

In Coherence the VM's window stays, hidden from the screen and as large as the screen it was on, and macOS draws on in it. vMac-M shows each window of macOS in a window of Windows of the same size and place, with a live picture of that part of macOS's screen, and passes the mouse and the keyboard on to macOS.

<p align="center"><img src="images/coherence.jpg" width="900" alt="Finder and Terminal of macOS on the Windows desktop, with their taskbar buttons and macOS's menu bar"></p>

- Each macOS window has its own button on the taskbar, with its app's icon. The buttons of one app group together, as Windows groups its own apps.
- **Pin to taskbar** on such a button pins the macOS app. The pinned button opens the app, and starts the VM in Coherence first where it is off.
- Each window has the rounded corners macOS gives it, in macOS's own shape, and Windows' shadow.
- macOS's menu bar shows at the top of the screen while one of its windows is in front. **Settings > Show macOS's menu bar in Coherence** in the Control Center turns it off.
- **Settings > Always show Finder's menu bar in Coherence** keeps the bar on screen all the time, also while no window of macOS is open or in front: Finder's menus, the Apple menu, Spotlight and the Control Center of macOS stay in reach without a Terminal. The bar then takes its row at the top of the screen as the taskbar takes its own at the bottom: Windows' maximized windows end below it. A program of Windows that fills the whole screen, such as a game or a video, covers it.
- Menus, pop-ups and notifications of macOS show above the other windows, where macOS puts them.
- The pointer takes macOS's look over macOS's windows.
- **Close window** on a taskbar button closes the macOS window, as its close button does. Minimizing a Coherence window hides it on Windows; macOS keeps it where it is.
- Snap layouts, **Win+arrow keys** and the window menu's **Move** move and size the macOS window too.
- macOS's own pieces between the windows, such as the handle between two tiled windows, show where macOS puts them, with no taskbar button.

**The keyboard and the mouse.** While a macOS window is in front, every key goes to macOS. The Windows key is Command. **Alt+Tab** switches between the windows of Windows and macOS alike, **Ctrl+Esc** opens the Start menu, and the volume and media keys stay with Windows. What Windows types without keys, from its emoji panel or an input method, doesn't reach macOS: use macOS's own there, **Control+Command+Space** for emoji and the input sources of System Settings > Keyboard. The wheel and the touchpad scroll as in Windows: Windows turns them as you set it, and vMac-M turns macOS's **Natural scrolling** off once for each account, so that macOS doesn't turn them round again. System Settings > Mouse turns it on where you prefer it.

**Permissions.** macOS lets vMac-M raise, move and close its windows, and read their titles, only with the permission **Accessibility**. Without it, Coherence shows the windows without titles, and a click on a window that another covers in macOS brings its app to the front first. To allow it: in the Control Center, right-click the running VM and choose **Ask macOS for permissions**. The VM switches to its window and macOS asks: choose **Open System Settings**, switch **vMac-M Agent** on under Device Control and Data Access (Accessibility before macOS 27), confirm with your macOS password, then choose **Coherence** again. vMac-M's agent notices the permission within seconds and starts again with it.

<p align="center"><img src="images/macos-accessibility.png" width="560" alt="macOS's System Settings, Device Control and Data Access: vMac-M Agent switched on"></p>

The permission stays through updates of vMac-M's tools: each VM signs its agent with a certificate of its own, made at the first installation, and macOS knows the agent by it. An entry **vmac-agent** in that list comes from an earlier build of the tools: remove it with **-**.

**What Coherence takes from macOS.** Coherence shows the main display of macOS. The Dock stays hidden: the taskbar takes its place. When macOS restarts or signs out, the VM switches to its window, and back to Coherence once you signed in.

## Clipboard

What you copy in Windows, macOS pastes, and the other way round, in every running VM whose **Settings > Sharing > Copy and paste between Windows and macOS** is on.

| What | |
|---|---|
| Text | In all languages and scripts, emoji too |
| Formatted text | RTF, as Word, TextEdit and Pages copy it |
| Web content | HTML, as browsers copy it |
| Pictures | PNG; macOS gets TIFF too, Windows a bitmap |
| Files | Up to 8 files of 64 MB in all. They go into a folder of their own on the other side, from which you paste them. Folders don't go. |

- Lines of text end as each side expects them: CR LF on Windows, LF on macOS, so pasted code stays clean in Terminal and Xcode.
- When one side empties its clipboard, or copies what the other can't take, the other side's clipboard empties too: a paste never brings back what was copied before, such as a password that a password manager cleared.
- Files larger than 64 MB in all stay on their side. vMac-M says so once each time it runs; shared folders take files of any size.

## Shared folders

**Settings > Sharing > Add** shares a folder of Windows with macOS. macOS shows it at `/Volumes/NAME` and in Finder's sidebar, as long as the VM runs. A folder shared read only can't change from macOS.

- Files keep their owners and permissions as macOS sets them; vMac-M keeps them where Windows Subsystem for Linux keeps its own, in the NTFS metadata of each file. Files that macOS didn't make belong to the user who looks at them.
- Extended attributes, symbolic links and hard links work. Symbolic links that Windows made (and junctions) show as links in macOS, and lead to their target where it lies in the shared folder. A link that macOS makes is a link for Windows' programs too where Windows lets you make links (its Developer Mode) and the target stays in the shared folder; one that leads out of it is a link for macOS alone. Through one name of a hard link, macOS sees a change made through another name within a second, as it sees Windows' changes.
- Names compare without regard to case, as on Windows. A name with accented letters is found in either spelling: composed, as Windows writes it, or decomposed, as some programs of macOS do.
- A program that deletes a file it still has open can go on reading and writing it. macOS no longer tells it the file's size: its driver asks for that by the file's name.
- Programs map files to memory, as Xcode, Swift and databases do. Builds in shared folders work as on the Mac's own disk.
- Changes in macOS show in Windows at once; changes in Windows show in macOS within a second, as long as macOS keeps what it knows of a file.

macOS reads and writes a shared folder at about 50 MB/s. A large build is quicker on macOS's own disk.

## Docker

macOS can't run Docker Desktop for Mac in a VM on a PC (see [VMs inside macOS](#vms-inside-macos)). vMac-M lets the `docker` command of macOS use Docker Desktop on Windows instead:

1. Install and start [Docker Desktop](https://www.docker.com/products/docker-desktop/) on Windows.
2. In the VM's **Settings > Sharing**, check **macOS's docker command uses Docker Desktop on Windows**.
3. Start the VM, and install the `docker` command in macOS, with Homebrew for one: `brew install docker`.

vMac-M gives macOS the Docker context `vmac-m`, the current one where macOS has none. `docker run`, `docker build` and `docker compose` then work with Docker Desktop's containers, which Windows runs in Hyper-V. Paths in `-v` options are paths of Windows' Docker: share a folder with both and mount it in the container by its Windows path.

Every program of macOS reaches Docker this way: Terminal, editors, build tools, and commands that `vmacmctl exec` runs. The context points at the socket `/var/run/vmac-m-docker.sock`, on which vMac-M's relay in macOS (**vMac-M Docker**) passes each connection on to vMac-M on Windows. macOS's Local Network privacy, which asks before a program reaches the local network, leaves the relay alone. The end of a command's input reaches the container as such, as with Docker on a Mac: `echo hi | docker run -i alpine cat` ends.

The connection reaches Docker Desktop only from the VM it belongs to: vMac-M accepts it from that VM's process alone. Where Docker can't be reached, `docker` says why: `Error response from daemon: Docker Desktop does not run on Windows`, or that vMac-M doesn't share Docker with the VM now.

## SSH and the network

macOS uses the internet connection of the PC, whichever Windows has, and shows it as Ethernet. It has no Wi-Fi and no Bluetooth of its own: macOS for Apple silicon drives Apple's chips alone, so it lists no Wi-Fi device, and its Bluetooth controller stays off. Windows reaches macOS only through what you open:

- **SSH:** set a number in **Settings > Hardware > SSH from Windows**, such as 2222, and turn on **Remote Login** in macOS's System Settings > General > Sharing. `ssh -p 2222 you@localhost` then reaches macOS; `vmacmctl enter VM` opens the same shell. Each VM needs a number of its own: a clone gets none until you give it one.

<p align="center"><img src="images/settings-hardware.png" width="520" alt="The Hardware tab of a VM's settings: processors, memory, displays, window size and the port for SSH"></p>
- **Folders shared over the network:** in Finder, Command+K and `smb://10.0.2.2` reach the folders that Windows shares; macOS asks for your user name and password of Windows. Shared folders of the VM's settings are quicker.

## New VMs

**File > New VM** in the Control Center, or `vmacmctl create`:

| From | |
|---|---|
| Apple | Downloads macOS 27.2.1 (23.8 GB), installs it, starts it for the first time, sets what matters in a VM and puts vMac-M's tools into it. About 15 minutes after the download. The download goes after the installation. |
| An IPSW file | The same, with a restore image of macOS you have |
| A VM or template | A copy, or a linked clone made in seconds |

An installation that stopped goes on where it stopped: choose the VM in the Control Center (it says **Not installed yet**), or run `vmacmctl create NAME` again.

<p align="center"><img src="images/new-vm.png" width="480" alt="The New VM dialog: macOS from Apple, from an IPSW file, or a copy of a VM or template"></p>

## Clones, linked clones and templates

A **clone** is a full copy of a shut-down VM, with a disk of its own. Only the parts of the disk that hold data are copied; a disk of 256 GB with 30 GB in it takes 30 GB.

A **linked clone** is ready in seconds. The original's disk becomes a shared disk that nothing writes again (in `data\bases`); the original and the clone both read through it, and each keeps what it changes in a disk of its own. When one of the two is deleted, the other's own disk merges into the shared disk while it is shut down: one file again.

A **template** is a VM that doesn't start. New VMs come from it as linked clones or clones. **Turn it into a template** makes a VM a template, and **Make it a VM again** the other way round.

A clone takes the original's settings, with a network address of its own and no SSH port, so that both run at once. It is the same Mac as the original to Apple's services: macOS's start is tied to the VM's hardware identity, which a clone keeps. While vMac-M copies a VM's disk for a clone, the VM doesn't start.

## Snapshots

A snapshot keeps the state of a shut-down VM: its disk and its settings. **Go back to it** in **Snapshots** returns the VM to that state; what changed since is gone. Deleting a snapshot keeps the VM as it is.

A snapshot costs no time: like a linked clone, the disk at that moment becomes a shared disk, and the VM writes its changes into a new one. Deleting the snapshot merges the VM's changes into that shared disk where no other snapshot or clone reads through it, so the VM keeps its disk in one file. That takes a few seconds for each GB the VM changed since the snapshot. While the VM runs, the merge waits for **Disk cleanup**.

## Rollback mode

In rollback mode, macOS starts each time as it was when rollback mode came on: QEMU writes macOS's changes into a temporary file in the VM's folder, and deletes it as the VM stops. For tests, training, and build agents that need the same Mac for each run.

Turn rollback mode off to keep changes again; it takes effect at the next start.

## Archives

**Archive** packs a shut-down VM into a compressed disk image in `data\archives` and removes the VM. macOS's own files are compressed already, so a fresh macOS of 35 GB packs into about 28 GB; documents, apps and caches shrink more. A VM with a linked clone's disk packs whole, with what it reads through. **Unarchive** makes it a VM again. Snapshots don't go into an archive: delete them first. While vMac-M archives a VM, it doesn't start.

## Backups and File History

Windows' File History backs up libraries and folders to another drive, every hour or as often as you set. A VM's disk is a single large file, which File History would copy whole each time. vMac-M keeps a copy of each VM in the backup folder instead, in compressed pieces of 64 MB, and writes only the pieces that changed. File History keeps that folder, through the library **vMac-M Backups**.

1. Turn on File History in Control Panel > File History, with a drive to keep its copies on.
2. In a VM's **Settings > Backup and rollback**, check **Back the VM up after each shutdown**. Or back it up when you choose: **Back up now**, or `vmacmctl backup VM`.

After each backup, vMac-M asks File History to back up at once. A backup reads the whole disk and writes the pieces that changed: a fresh macOS of 35 GB took 2 minutes the first time, 41 seconds the next. While a backup runs, the VM doesn't start.

<p align="center"><img src="images/settings-backup.png" width="520" alt="The Backup and rollback tab of a VM's settings"></p>

**To restore:** get the VM's folder back with File History (**Restore personal files**, the library **vMac-M Backups**), or take it from the backup folder. Then **File > Restore from a backup** in the Control Center, or `vmacmctl restore FOLDER`, makes a new VM of it.

The backup folder is `vMac-M Backups` in your user folder. **Settings > Backup folder** in the Control Center, or `vmacmsrvctl set --backup-folder`, moves new backups elsewhere.

## Starting with Windows

**Settings > General > Starts with Windows:**

| | |
|---|---|
| When I sign in to Windows | vMac-M starts in the notification area as you sign in, and starts the VM. |
| As Windows starts | vMac-M's Windows service starts the VM before anyone signs in, with no window. Install the service first: **Settings > Windows service > Install** in the Control Center, or `vmacmsrvctl service install` as administrator. |

Each VM waits its delay first, counted from the start of vMac-M or the service. Different delays start VMs one after another, so that Windows starts quickly.

<p align="center"><img src="images/settings-general.png" width="520" alt="The General tab of a VM's settings: name, group, icon, how it starts, and starting with Windows"></p>

## Icons and groups

**Settings > General > Icon** gives a VM a picture of its own: an .ico, .png, .jpg, .bmp or .gif file. Its shortcuts, its window, its taskbar button and the Control Center show it. **vMac-M's** brings the standard icon back.

**Group** puts VMs together in the Control Center.

## USB devices

A running macOS can have a USB device of the PC, as a Mac has a device plugged into it: USB drives and memory cards, cameras, game controllers, disc drives, development boards. macOS uses its own drivers for them.

1. In the Control Center, choose **USB devices** in the VM's menu. The first time, vMac-M downloads the installer of [usbipd-win](https://github.com/dorssel/usbipd-win) (4.5 MB), which passes USB devices on, checks it, and installs it; Windows asks for administrator rights. `vmacmsrvctl usb-setup` does the same.
2. Select a device and choose **Connect**, or `vmacmctl usb-connect VM DEVICE` with its bus ID, `VID:PID` or name from `vmacmctl usb-list`. **Disconnect** or `vmacmctl usb-disconnect` gives it back to Windows.
3. Checked devices (`usb-connect --always`, `vmacmctl set VM --usb-add DEVICE`) go to the VM at each start, and as you plug them in while it runs.

Two devices of one name, as two iPhones, show what tells them apart: their port while they are plugged in (`iPhone (port 1-19)`), the end of their ID while they are not (`(ID A1B2)`). Both name the device in a command ([vmacmctl](CLI.md#usb-list-usb-connect-usb-disconnect-usb-unshare)).

<p align="center"><img src="images/usb-devices.png" width="640" alt="The USB devices of a VM"></p>

| Device | |
|---|---|
| USB drives and memory cards | macOS mounts them as on a Mac. Windows lets go of their volumes first: its programs must have closed the files they had open there, or vMac-M says so and the drive stays with Windows. After the device comes back, Windows mounts the volumes as macOS left them. |
| Cameras | Apps of macOS see the camera, at its resolutions: a 4K webcam delivered 1080p at about 30 frames a second. |
| Game controllers | macOS's game controller support takes a DualSense controller, for one. |
| Disc drives | macOS takes them as its own: a Blu-ray writer showed in `drutil` as a BD, DVD and CD writer. |
| Boards | A Raspberry Pi Pico in its boot mode shows in Finder as the drive `RPI-RP2`. |
| The mouse and keyboard of Windows | Windows can't use them while macOS has them: vMac-M warns before. |
| iPhones and iPads | macOS has them as a Mac has them by cable, several at once: Xcode installs and runs apps, its debugger attaches, Instruments records, Device Hub shows the screen, and Finder sees the device. macOS switches an iPhone to the mode its developer tools need; the iPhone leaves USB for a second and is back. Each one gets drivers of its own for macOS the first time, which Windows asks administrator rights for, and keeps them until you choose **Give back to Windows** ([README](../README.md#xcode-and-your-iphone)). |
| Bluetooth adapters | macOS for Apple silicon has no driver for them: the adapter shows on macOS's USB and stays unused. Leave it with Windows. |

Windows can't use a device while macOS has it. A device goes back to Windows as you disconnect it, as the VM stops, and as vMac-M updates its programs; vMac-M gives a running VM its checked devices again after an update. An iPhone or iPad that a VM takes at its start stays set up for macOS in between, and Windows' apps see it again once you give it back.

## Drives of the PC

A drive of the PC can be a VM's own internal disk while the VM runs: an SSD that a Mac formatted (APFS or HFS+), or any other drive, which macOS can format.

1. `vmacmsrvctl disk-list` or the VM's **Settings > Devices** lists the drives, what they hold, their drive letters, and whether a VM can have each. Those drive letters are gone from Windows while the VM runs.
2. Check the drive in **Settings > Devices**, or `vmacmctl set VM --device-add hdd --device N`.
3. At each start of the VM, Windows asks for administrator rights. vMac-M takes the drive offline in Windows, so that Windows and macOS don't write to it at once, and macOS gets it as an internal disk. Windows takes no USB stick or memory card offline: vMac-M locks and dismounts their volumes instead, which keeps Windows off them just the same. While programs of Windows have files open on the drive, it stays theirs and the VM doesn't start: the message names the drive letters.
4. When the VM stops, the drive comes back online in Windows as it was.

<p align="center"><img src="images/settings-devices.png" width="520" alt="The Devices tab of a VM's settings: smart card readers and the drives of the PC"></p>

The drive Windows starts from, a drive with Windows' page file, and the drives with vMac-M and its VMs stay Windows'. A drive is one VM's alone. Don't unplug a drive while its VM runs. A drive that BitLocker encrypts shows to macOS as unreadable data.

## Smart cards and security keys

macOS gets the card of a reader of the PC: a YubiKey or another security key, a CAC or PIV card, a token. macOS's own smart card support (CryptoTokenKit) reads it, so the Keychain, Safari's client certificates, and apps that sign in with smart cards use it as on a Mac.

1. `vmacmsrvctl smartcard-list` or the VM's **Settings > Devices** lists the readers that Windows knows.
2. Check the reader, or **Every reader**, in **Settings > Devices**, or `vmacmctl set VM --smart-card-add "READER"`.
3. Start the VM. A reader plugged in later, and a card put in later, reach macOS when they reach Windows.

Windows' programs keep the card too. **Windows does not use the cards while macOS has them** gives the card to macOS alone while the VM runs.

## Disk cleanup

**Tools > Disk cleanup** measures first, then deletes what you check. Checked by default is what nothing needs:

| Windows | macOS |
|---|---|
| Disk layers that no snapshot or clone needs: merged into the VM's disk | Caches of apps and of macOS |
| Shared disks that nothing reads through any longer | Logs and crash reports |
| What VMs in rollback mode wrote where they were cut off | Xcode's build data and simulator caches |
| Earlier logs | Time Machine's local snapshots |

Unchecked by default: unfinished downloads, downloaded macOS installers, graphics caches, and the Trash of each user in macOS.

macOS's part reaches the running VMs. What macOS deletes, Windows gets back: macOS tells its disk which parts are free, and the disk's file on Windows shrinks. A shared disk, which linked clones and snapshots read through, keeps its size: only the VM's own disk on top of it shrinks, until the VM's disk merges into it. The list shows **?** for the merge: what it gives back shows once it is done.

<p align="center"><img src="images/disk-cleanup.png" width="560" alt="Disk cleanup: what there is to delete on Windows and in macOS, with sizes"></p>

## Free memory

**Tools > Free memory:**

- Programs on Windows give back memory they hold but don't use. Running VMs keep theirs: macOS would wait for each page as Windows read it back.
- Windows' standby list, its cache of files, empties. Windows asks for administrator rights for it.
- Each running macOS empties its disk cache (`purge`), so its apps have more free memory.

Windows and macOS fill their caches again as they need them.

## Media download and conversion

**Tools > Download and convert media.** At the first use, vMac-M downloads [yt-dlp](https://github.com/yt-dlp/yt-dlp) and [FFmpeg](https://ffmpeg.org) from their releases on GitHub, and checks each file against the release's list of SHA-256 sums. **Update tools** gets newer releases; sites change, and yt-dlp follows them.

**Download** takes the address of a page with a video or sound, and keeps it as MP4 that plays everywhere, in the best quality the site has (MKV), or as sound (M4A, MP3). **Into** offers Downloads, the shared folders of your VMs, which put it right into macOS, or another folder. A download never replaces a file: where the folder has one of the same name, the new one gets a number, such as `(2)`. A download that broke off goes on where it stopped when you start it again. Respect the rights of the people who made what you download.

<p align="center"><img src="images/media.png" width="480" alt="Download and convert media"></p>

**Convert** takes video and sound files (drop them into the list) and makes new ones beside them:

| Format | For |
|---|---|
| MP4 (H.264) | Everything |
| MP4 (HEVC) | Apple devices, at half the size |
| MOV (ProRes 422) | Final Cut Pro and iMovie |
| Animated GIF | Messages and websites, 640 pixels wide at most |
| M4A (AAC), M4A (Apple Lossless), MP3, WAV | Sound |

## No window: build agents and the service

`vmacmctl start VM --view headless` starts a VM with no window. `vmacmctl exec` runs commands in it; a single argument runs in the shell, `--user` runs as a user with their PATH and in their session of macOS, and the exit code comes back. Commands need no one signed in to macOS; vMac-M's agent (clipboard, Docker's context for a new account) starts only with a session, so set up automatic login for a build agent that needs it. In a script whose own input stays open, as on many CI systems, add `-n`. [CLI.md](CLI.md#examples) has a complete script for a build agent.

vMac-M's Windows service starts the VMs set to **As Windows starts** before anyone signs in, and shuts them down before Windows shuts down. It runs them as the system account in Windows' session 0, with no sound. The graphics driver must offer Vulkan there, as current NVIDIA, AMD and Intel drivers do; where a VM doesn't start from the service, `data\logs\vmac-m.log` says why. `vmacmctl` sees and controls the service's VMs from your own account: `status`, `exec`, `stop`. The vMac-M app leaves the service's VMs to the service: no Coherence or clipboard for them.

## VMs inside macOS

macOS runs on an emulated Apple processor. A real Apple chip lets macOS run VMs of its own with its virtualization, which Docker Desktop for Mac, UTM's virtualization, Parallels and VMware Fusion need. The emulated processor has no such virtualization, and Windows' Hyper-V and its platform for emulators (WHPX) run only Intel and AMD code, not Apple's. So VMs inside macOS can't start.

| Instead of | vMac-M offers |
|---|---|
| Docker Desktop for Mac | [Docker through Docker Desktop on Windows](#docker), in Hyper-V |
| iOS and watchOS Simulators | They need no virtualization: they run, slowly. A real iPhone, connected by USB, is the better choice. |
| UTM | UTM's emulation without virtualization runs, very slowly |

## vMac-M's tools in macOS

vMac-M puts its tools into macOS at the installation, and anew where vMac-M brings newer ones:

| Tool | |
|---|---|
| vMac-M Agent | Runs in the session of the person signed in. Shares the clipboard, tells vMac-M where macOS's windows are for Coherence, sets up the Docker context, and turns Natural scrolling off once for each account. Its log is `~/Library/Logs/vMac-M/agent.log`. |
| vMac-M Shared Folders | Mounts the shared folders, and starts the agent where macOS puts its start off. Its log is `/Library/Logs/vMac-M-shares.log`. |
| vMac-M Docker | Passes the connections of the socket `/var/run/vmac-m-docker.sock` on to vMac-M's Docker bridge on Windows. macOS starts it for each connection. Its log is `/Library/Logs/vMac-M-docker.log`. |
| vmac-xcode | With the developer tools: builds, runs and debugs for Visual Studio and `vmacmctl xcode-...`. Its log is `/var/log/vmac-xcode.log`. |

They live in `/Library/Application Support/vMac-M`, and System Settings > General > Login Items & Extensions lists the first three. vMac-M talks to them through a serial line of the VM, and to macOS itself through macOS's own guest agent. The agent carries a signature of its own VM's certificate, which macOS keeps its permissions by.

<p align="center"><img src="images/macos-login-items.png" width="560" alt="macOS's Login Items: vMac-M Agent, vMac-M Docker and vMac-M Shared Folders under background activity"></p>

## Where vMac-M keeps what

In the data folder: `data` in vMac-M's folder, or the folder that `data.txt` names.

| Folder | |
|---|---|
| `vms` | A folder for each VM: its disk, its settings (`vm.toml` for QEMU, `vmac.json` for vMac-M), its logs |
| `templates` | The templates, as the VMs |
| `bases` | Shared disks of linked clones and snapshots |
| `archives` | Archived VMs |
| `programs` | QEMU, Reims, reims-ctl |
| `bin` | vMac-M's programs for Windows, and its tools for macOS |
| `media` | yt-dlp and FFmpeg, once downloaded |
| `logs` | `vmac-m.log`: what vMac-M's programs did |
| `installers`, `downloads`, `cache` | Downloads of macOS, and caches |
