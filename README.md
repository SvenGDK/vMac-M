# vMac-M

macOS on your Windows PC: in a window, or with each of its apps in a window of its own on the Windows desktop and taskbar.

vMac-M is a virtual machine (VM), a Mac made of software. [QEMU](https://www.qemu.org) emulates the Apple processor, and [Reims](https://github.com/steelbrain/reims-vgpu) lets your graphics card draw the picture. `Install.cmd` downloads macOS from Apple and sets everything up. vMac-M's Control Center starts and manages your VMs, and `vmacmctl` does the same from any terminal.

<p align="center"><img src="docs/images/coherence.jpg" width="900" alt="macOS's Finder and Terminal in Coherence: two windows of the Windows desktop, each with its own taskbar button, and macOS's menu bar at the top"></p>

- [What you can use it for](#what-you-can-use-it-for)
- [What you need](#what-you-need)
- [Install](#install)
- [Everyday use](#everyday-use)
- [Coherence: macOS apps on the Windows desktop](#coherence-macos-apps-on-the-windows-desktop)
- [Sharing with Windows](#sharing-with-windows)
- [Managing VMs](#managing-vms)
- [USB devices, drives and smart cards](#usb-devices-drives-and-smart-cards)
- [System tools](#system-tools)
- [Developers: the command line, Docker and servers](#developers-the-command-line-docker-and-servers)
- [What works and what doesn't](#what-works-and-what-doesnt)
- [Xcode and your iPhone](#xcode-and-your-iphone)
- [Visual Studio](#visual-studio)
- [How fast it is](#how-fast-it-is)
- [What vMac-M changes](#what-vmac-m-changes)
- [Troubleshooting](#troubleshooting)
- [A newer macOS, or removing it](#a-newer-macos-or-removing-it)
- [Files](#files)
- [License](#license)

[docs/GUIDE.md](docs/GUIDE.md) explains each feature in detail, [docs/CLI.md](docs/CLI.md) lists every command of `vmacmctl` and `vmacmsrvctl`, and [docs/VISUAL-STUDIO.md](docs/VISUAL-STUDIO.md) covers Visual Studio.

## What you can use it for

- Write apps in Xcode 27 and run them on an iPhone connected by USB
- Write, build, test and debug Swift and Objective-C apps for the Mac and iOS in Visual Studio, with Xcode in the VM doing the work
- Test websites in Safari, next to the browsers of Windows
- Use Homebrew and other command line tools for the Mac, and Docker through Docker Desktop on Windows
- Use USB devices of your PC in macOS: drives, cameras, game controllers, disc drives, boards such as the Raspberry Pi Pico
- Run macOS without a window as part of an automated build
- Try out macOS and its programs

An emulated processor is much slower than a real one. Expect to wait a few seconds for a program to open. Games and video editing are too much for it.

## What you need

| | |
|---|---|
| Windows | Windows 11, or Windows 10 version 2004 or later |
| Processor | Intel or AMD. Fast cores matter most, and macOS uses up to 12. |
| Memory | 16 GB, better 32 GB |
| Drive | An SSD with 100 GB of free space. macOS takes 29 GB of it once it is set up. |
| Graphics card | NVIDIA, AMD or Intel, with its newest driver. Tested with a GeForce RTX 4080 SUPER and an Intel UHD Graphics 770. |

## Install

1. On GitHub, choose **Code > Download ZIP**, and unpack the file.
2. Double-click `Install.cmd`. It downloads macOS from Apple (23.8 GB) and sets it up, which takes about 15 minutes after the download.
3. macOS opens in its own window. Go through its setup. Skip the sign-in to an Apple Account, which doesn't work in a VM on a PC.

`Install.cmd` gives macOS as many processors and as much memory as suits your PC. If the folder is on a hard disk or in OneDrive, it puts macOS on an SSD instead and says where. It also puts **vMac-M** into the Start menu, starts it as you sign in to Windows, and makes `vmacmctl` and `vmacmsrvctl` work in every new terminal.

vMac-M's developer tools, its extension of Visual Studio and Xcode's build service in the VMs, come only where you ask for them: `.\Install.cmd -DeveloperTools`, or later **Settings > Developer tools** in the Control Center ([Visual Studio](#visual-studio)).

If the installation stops, run `Install.cmd` again. It goes on where it stopped. A newer version of vMac-M installs the same way: unpack it over the old folder and run `Install.cmd`.

## Everyday use

vMac-M runs in the notification area of the taskbar. Click its icon for the **Control Center**, or right-click it for a menu of your VMs.

<p align="center"><img src="docs/images/control-center.png" width="640" alt="vMac-M's Control Center with the running VM macOS"></p>

| To do this | Do that |
|---|---|
| Start macOS | Use the shortcut **macOS** on your desktop, or double-click the VM in the Control Center. It takes less than a minute, the first time two. |
| Shut it down | Apple menu > **Shut Down**, or **Shut down** in the Control Center |
| Show macOS's apps on the Windows desktop | **Coherence** in the Control Center. **Window** brings the window back. |
| Use the mouse and keyboard in macOS's window | Click into it |
| Get them back for Windows | Press **Ctrl+Alt+Windows** |
| Press the Command key | Press the Windows key |
| Copy and paste | As usual: what one copies, the other pastes |
| Open a folder of Windows in macOS | Share it in the VM's settings, then find it in Finder under its name |
| Connect your iPhone or iPad | **USB devices** in the VM's menu of the Control Center, or `vmacmctl usb-connect macos iPhone` |
| Change memory, processors, displays | The VM's **Settings**, or `vmacmctl set macos --memsize 24576` |
| Smoother or calmer motion | **Settings > Hardware > Pictures a second**: 60 by default, also on a faster screen |

macOS follows the size of its window. When you close the window, it asks whether to turn macOS off. That's like pulling the plug, so shut macOS down first.

At each start, macOS waits at its login window until you sign in; vMac-M's agent, which shares the clipboard and shows Coherence, starts then. To skip it, choose your account under **Automatically log in as** in macOS's System Settings > Users & Groups.

## Coherence: macOS apps on the Windows desktop

In Coherence, each window of macOS becomes a window of Windows: Safari, Finder, Messages and the others sit next to your Windows programs, each with its own button on the taskbar and its own icon, and with the rounded corners it has in macOS. macOS's menu bar shows at the top of the screen while one of its windows is in front.

| To do this | Do that |
|---|---|
| Switch to Coherence | **Coherence** in the Control Center or the menu of the taskbar icon, or `vmacmctl coherence macos` |
| Start a VM in Coherence | The VM's **Settings > General > Starts: In Coherence**, or `vmacmctl start macos --view coherence` |
| Pin a macOS app to the taskbar | Right-click its button and choose **Pin to taskbar**. The pinned button opens the app, and starts the VM first where it is off. |
| Close a window | Its own close button, or **Close window** on its taskbar button |
| Keep macOS's menu bar on screen | **Settings > Always show Finder's menu bar in Coherence** in the Control Center, or `vmacmsrvctl set --coherence-menu-bar always`. With no macOS window open, Finder's menus, the Apple menu and Spotlight stay in reach, and Windows keeps its own windows below the bar. |
| Leave Coherence | **Window** in the Control Center, or `vmacmctl window macos` |

The Windows key works as Command in macOS while one of its windows is in front. **Alt+Tab** and **Ctrl+Esc** stay with Windows, as do the volume keys.

macOS lets vMac-M raise, move and close its windows, and read their titles for the taskbar, only with permission. The first time, choose **Ask macOS for permissions** in the VM's menu of the Control Center, choose **Open System Settings** in macOS, and switch **vMac-M Agent** on under **Device Control and Data Access** (Accessibility before macOS 27). The permission stays through updates of vMac-M.

The mouse wheel and the touchpad scroll as in Windows: vMac-M turns macOS's **Natural scrolling** off once for each account, and System Settings > Mouse turns it on again where you prefer it.

## Sharing with Windows

| What | How |
|---|---|
| Clipboard | Text, formatted text, web content, pictures, and up to 8 files of 64 MB in all. On by default; the VM's **Settings > Sharing** turns it off. |
| Folders | **Settings > Sharing > Add**. macOS shows each folder at `/Volumes/NAME` and in Finder's sidebar. Xcode and Swift build in them as on the Mac's own disk: they map files to memory there too. |
| Docker | **Settings > Sharing > macOS's docker command uses Docker Desktop on Windows**. The `docker` command in macOS then works with Docker Desktop's containers, from Terminal and from every other program. |
| SSH | **Settings > Hardware > SSH from Windows**, then turn on **Remote Login** in macOS's System Settings > General > Sharing |
| Folders shared over the network | In Finder, press Command+K and enter `smb://10.0.2.2`; macOS asks for your user name and password of Windows |

<p align="center"><img src="docs/images/settings-sharing.png" width="560" alt="The Sharing tab of a VM's settings: the clipboard, Docker and a shared folder"></p>

## Managing VMs

| Feature | What it does | Control Center | vmacmctl |
|---|---|---|---|
| New VM | Installs macOS from Apple's download or an IPSW file, or copies a VM | **New VM** | `vmacmctl create NAME` |
| Clone | A full copy, with a disk of its own | **Clone** | `vmacmctl clone VM --name NEW` |
| Linked clone | A copy made in seconds that shares the disk of the original and keeps only its own changes | **Clone > Linked clone** | `vmacmctl clone VM --name NEW --linked` |
| Template | A VM that doesn't start; new VMs come from it | **Clone > Make a template of it** | `vmacmctl clone VM --name NEW --template` |
| Snapshots | Keep the state of a VM and go back to it later | **Snapshots** | `vmacmctl snapshot VM`, `snapshot-switch` |
| Rollback mode | macOS forgets every change to its disk as it shuts down | **Settings > Backup and rollback** | `vmacmctl set VM --rollback-mode on` |
| Archive | Packs a VM you don't use into one compressed file, and removes the VM until you unarchive it | **Archive** | `vmacmctl archive VM` |
| Backup | A copy for Windows' File History, after each shutdown or when you choose | **Back up now**, **Settings > Backup and rollback** | `vmacmctl backup VM` |
| Start with Windows | As you sign in, or as Windows starts before anyone signs in, each VM after its own delay | **Settings > General** | `vmacmctl set VM --autostart user-logon --autostart-delay 30` |
| Icon and group | A picture of your own for the VM's shortcuts and window, and groups in the Control Center | **Settings > General** | `vmacmctl set VM --icon FILE --group NAME` |

## USB devices, drives and smart cards

**USB devices.** A running macOS can have a USB device of your PC: a USB drive, a camera, a game controller, a disc drive, a board such as the Raspberry Pi Pico. Choose **USB devices** in the VM's menu of the Control Center, or `vmacmctl usb-connect macos DEVICE`. A checked device goes to macOS at each start, and as you plug it in while the VM runs. Windows can't use a device while macOS has it, and gets it back as you disconnect it or the VM stops. vMac-M passes the devices on through [usbipd-win](https://github.com/dorssel/usbipd-win), which it installs at the first use, with your approval.

<p align="center"><img src="docs/images/usb-devices.png" width="640" alt="The USB devices of a VM: macOS has an iPhone; a second one, unplugged, is kept for it"></p>

A USB drive that Windows has a drive letter of goes to macOS once Windows lets go of its volumes; while programs of Windows have files open on it, vMac-M says so and waits for you to close them. The mouse and keyboard you use on Windows stay Windows'.

An iPhone or iPad connects the same way, several at once too ([Xcode and your iPhone](#xcode-and-your-iphone)). It gets drivers of its own for macOS the first time, which Windows asks administrator rights for, and keeps them until you give it back: Windows' apps, such as Apple Devices and iTunes, see it again after **Give back to Windows** in the same window, or `vmacmctl usb-unshare iPhone`.

**Drives.** A drive of your PC can be macOS's own internal disk while the VM runs: an SSD formatted for a Mac (APFS), or any other drive. Check it in the VM's **Settings > Devices**. At each start of the VM, Windows asks for administrator rights, takes the drive offline and gives it to macOS; when the VM stops, the drive is Windows' again. The drive Windows starts from, and the drive with vMac-M's VMs, stay Windows'. While programs of Windows have files open on the drive, the VM doesn't start, and says so.

**Smart cards.** YubiKeys and other security keys, CAC and PIV cards, and tokens work in macOS: in its Keychain, in Safari and in apps that sign in with them. Check the reader in the VM's **Settings > Devices**. Windows' programs keep the card too, unless you choose that macOS has it alone.

## System tools

In the Control Center's **Tools** menu, and in the menu of the taskbar icon:

| Tool | What it does |
|---|---|
| Disk cleanup | Deletes what vMac-M leaves on Windows, and caches, logs and Xcode's build data in each running macOS. It shows the size of each part first. What macOS deletes, Windows gets back. |
| Free memory | Programs on Windows give back memory they hold but don't use; Windows' file cache empties with administrator rights; each running macOS empties its disk cache. |
| Download and convert media | Downloads videos and their sound from web pages, and converts video and sound files: MP4 (H.264 or HEVC), ProRes for Final Cut Pro, GIF, M4A, Apple Lossless, MP3, WAV. It downloads yt-dlp and FFmpeg from their projects at the first use. |

## Developers: the command line, Docker and servers

`vmacmctl` controls VMs and `vmacmsrvctl` vMac-M on the PC, from PowerShell, the Command Prompt and Windows Terminal. **Tab** completes commands, options, VM names and values. [docs/CLI.md](docs/CLI.md) lists all of them.

```powershell
vmacmctl list -a
vmacmctl start macos --view headless
vmacmctl exec macos 'sw_vers'
vmacmctl exec macos --user me 'cd /Volumes/Projects/app && swift build'
vmacmctl stop macos
```

**Without a window.** `vmacmctl start VM --view headless` runs a VM with no window, as a build agent needs it. vMac-M's Windows service starts VMs as Windows starts, before anyone signs in: install it with `vmacmsrvctl service install` in a terminal you opened as administrator, and set a VM to `vmacmctl set VM --autostart start-host`.

**Docker.** With Docker shared, `docker` in macOS runs its containers in Docker Desktop on Windows, which runs them in Windows' Hyper-V. Install the `docker` command in macOS, with Homebrew for one: `brew install docker`.

**VMs in macOS.** macOS runs on an emulated processor without the virtualization of a real Apple chip. Docker Desktop for Mac, UTM's virtualization and other VMs inside macOS can't start for that reason; Docker through Windows takes the place of Docker Desktop. The iOS and watchOS Simulators run, slowly: they need no virtualization.

## What works and what doesn't

| | Works | |
|---|---|---|
| Picture | Yes | Your graphics card draws it, with Metal 3. Up to four displays, each in a window. |
| Coherence | Yes | macOS's windows on the Windows desktop and taskbar |
| Keyboard and mouse | Yes | The wheel and the touchpad scroll as in Windows. |
| Sound | Yes | |
| Microphone | Not tested with an app | macOS finds the microphone that Windows uses. |
| Camera | Yes, by USB | A USB camera goes to macOS as a USB device. A 4K webcam delivered 1080p at about 30 frames a second. |
| Internet | Yes | macOS uses the connection of your PC and shows it as Ethernet. |
| Wi-Fi, Bluetooth, AirDrop, AirPlay, Handoff | No | macOS for Apple silicon has drivers for Apple's own Wi-Fi and Bluetooth chips only. A PC's Wi-Fi card can't go into a VM, and its Bluetooth adapter, given to macOS as a USB device, shows up there and stays unused: macOS keeps a Bluetooth of its own that is switched off. It needs neither for the internet: it uses the connection Windows has. |
| Clipboard with Windows | Yes | |
| Shared folders | Yes | A program that deletes a file it still has open can go on reading and writing it, but macOS no longer tells it the file's size. |
| Drives of the PC | Yes | APFS too |
| Smart cards and security keys | Yes | |
| SSH from Windows to macOS | Yes | |
| iPhone and iPad by USB | Yes | As USB devices of the VM, several at once. Xcode installs apps on them and runs them; its debugger attaches, Instruments records, and Device Hub shows their screen and takes screenshots. |
| Other USB devices | Yes | Through usbipd-win: USB drives, cameras, game controllers, disc drives, boards such as the Raspberry Pi Pico |
| Xcode 27, Swift, Homebrew | Yes | |
| iOS and watchOS Simulator | Yes, slowly | The first start of a simulated iPhone takes about 8 minutes, later ones 3. A real iPhone is the better choice. |
| Docker | Through Docker Desktop on Windows | From every program of macOS |
| VMs in macOS | No | See [above](#developers-the-command-line-docker-and-servers). |
| Videos | Yes | Your graphics card decodes H.264 and HEVC. macOS encodes videos without it, which is slow. |
| Apple Account: App Store, iCloud, iMessage, FaceTime | No | Apple gives a virtual Mac the identity for this only on a real Mac. |
| Push notifications | No | The same reason |
| Updates of macOS | No | Set up [a newer macOS](#a-newer-macos-or-removing-it) next to the old one instead. |
| Sleep | No | The installation turns it off. |

## Xcode and your iPhone

Download **Xcode 27.2** in Safari from [developer.apple.com/download/all](https://developer.apple.com/download/all/), and double-click it to unpack it.

Xcode can't sign in to your Apple Account here. With a paid developer account, you can still put apps on your iPhone. Copy `macos\signing.sh` into macOS and run it in Terminal:

```bash
sh signing.sh
```

It guides you through Apple's developer website, puts the certificate and the profile where Xcode finds them, and says what to set in Xcode. Run it again when they expire after a year.

To connect your iPhone or iPad:

1. Start macOS.
2. Plug in the iPhone and unlock it.
3. Choose **USB devices** in the VM's menu of the Control Center, select the iPhone and choose **Connect**. Or run `vmacmctl usb-connect macos iPhone`.
4. Approve the Windows prompt. It comes once for each iPhone: vMac-M puts a driver on that iPhone alone, which it downloads before the first one (1 MB).
5. On the iPhone, choose **Trust** the first time.

Check the iPhone in the list, and macOS takes it at each start and as you plug it in. Several iPhones and iPads connect at the same time. macOS switches an iPhone to the mode its developer tools need by itself; the iPhone leaves for a second and is back.

While an iPhone is set up for macOS, Windows' apps don't see it, also while no VM runs. **Give back to Windows** in the same window, or `vmacmctl usb-unshare iPhone`, gives it back to them.

## Visual Studio

vMac-M's developer tools put its extension into Visual Studio 2022 (17.14 or later) and Visual Studio 2026, and Xcode's build service into the VMs. They are off until you turn them on: **Settings > Developer tools** in the Control Center, `vmacmsrvctl set --developer-tools on`, or `.\Install.cmd -DeveloperTools`. With them, you write Swift and Objective-C apps for macOS and iOS in Visual Studio, and Xcode in the VM builds them:

- **Virtual Macs**: a window that starts, pauses, shuts down and restarts your VMs, shows them, takes snapshots and opens their settings
- **Projects of the Mac** (`.macproj`) for Xcode projects, workspaces and Swift packages, with templates for iOS and Mac apps, command line tools and packages
- **Build** with errors in the Error List, **F5** with Xcode's debugger on this Mac, in a simulated iPhone or iPad or on a connected device, and **Ctrl+F5**
- **Test Explorer** for XCTest and Swift Testing
- **Code completion**, Quick Info, Go To Definition, Find All References and rename from Xcode's language server, across Swift and Objective-C

<p align="center"><img src="docs/images/visual-studio.jpg" width="900" alt="Visual Studio with a Swift project of the Mac: Xcode in macOS built it, and its output came back to a console of Windows"></p>

[docs/VISUAL-STUDIO.md](docs/VISUAL-STUDIO.md) explains it all. The same works from any terminal with `vmacmctl xcode-build`, `xcode-test` and `xcode-run`.

## How fast it is

Measured on an Intel Core i9-13900K with a GeForce RTX 4080 SUPER, in the same VM with 12 processors and 16 GB of memory. *Before* is the QEMU of Reims without any of the changes below.

| Test | Before | vMac-M | Times as fast |
|---|---:|---:|---:|
| Start macOS, until its first screen shows | 161 s | 44 s | 3.7 |
| Load five websites at once | 57 s | 9.8 s | 5.8 |
| Run a JavaScript program | 1.2 s | 0.37 s | 3.2 |
| Run it 24 times at once | 6.3 s | 1.2 s | 5.3 |
| Start 3000 small programs | 74 s | 5.4 s | 14 |
| Unpack 24 archives at once | 26 s | 12 s | 2.2 |
| Copy a folder and compare it | 7.7 s | 1.7 s | 4.5 |
| Find out what a picture shows (machine learning) | 4.7 s | 1.9 s | 2.5 |

Safari opens in about 5 seconds, and a new window of a running Safari in 2. So when you're done in Safari, close its window but don't quit it.

## What vMac-M changes

### QEMU

The changes are in `patches\qemu`. Each number comes from the test that depends on the change the most. *Before* is without any changes, and *Now* is with all of them.

| Patch | What it changes | Test | Before | Now |
|---|---|---|---:|---:|
| `0001-code-generator-and-code-store` | QEMU keeps 3.75 GB of translated code instead of 1 GB. When it runs low, it empties the oldest parts while macOS runs on. Before, it threw everything away. Memory accesses and calls take fewer instructions. | Run a JavaScript program | 1.2 s | 0.37 s |
| `0002-memory-and-processors` | The processors no longer all stop when one of them changes the memory map. Switching between programs keeps what QEMU knows about their memory. | Wake another thread and wait for it | 235 µs | 22 µs |
| `0003-apple-processor` | Signed pointers, system calls and interrupts work without a detour through QEMU. | Start a program | 71 ms | 16 ms |
| `0004-vector-arithmetic` | The vector unit of your PC computes what macOS computes with vectors. | Multiply and add four numbers | 16 to 61 ns | 3.2 ns |
| `0005-virtual-mac` | The processor offers what an M1 has, with memory pages of 16 KB. macOS no longer hangs at the start with sound devices. | Start macOS | 161 s | 44 s |
| `0006-mouse` | macOS gets the next movement of the mouse once it followed the one before. Fast mice used to leave the pointer seconds behind. | Longest stop of the pointer while websites load | Seconds | 0.06 s |
| `0007-windows` | Each processor of macOS has a core of its own, the fast cores first. Windows no longer slows QEMU down to save power. Sound starts without a pause, and the microphone can change while macOS runs. | How late a short sleep ends | Up to 2 ms | 0.03 ms |
| `0008-disk-images` | What macOS deletes gives its room back to Windows. Disk images copy and convert without their empty parts. A VM's disk can read through a shared one, as a linked clone's does. | Room a deleted 2 GB file takes on Windows | 2,055 MB | 9 MB |
| `0009-shared-folders` | Folders of Windows in macOS, through virtio-fs, which macOS supports itself: owners, permissions, links, extended attributes, and files mapped to memory. | Read a large file | | 55 MB/s |
| `0010-disks-and-smart-cards` | macOS 27 sees disks given to it as internal ones. The card of a reader of the PC goes into macOS's smart card reader. | | | |
| `0011-storage-daemon` | qemu-storage-daemon starts Windows' sockets, so that it can serve a drive of the PC to a VM. | | | |
| `0012-processor-speed` | The SHA-1 and SHA-256 instructions, with which macOS checks code signatures, run on your PC's SHA instructions. The timers macOS sets at each switch between programs no longer wait for QEMU's global lock where the timer's interrupt stays as it is. *Before* is with patches 0001 to 0011. | Hash 256 MB with SHA-256 | 1.33 s | 0.78 s |
| `0013-project-folders` | The shared folder of projects holds links to project folders anywhere on Windows, which macOS sees as folders of one volume: Xcode opens a project of Visual Studio where it lies on Windows. | | | |
| `0014-fewer-exits` | An instruction that reads or writes a device in the middle of translated code used to stop it there, each time, and run again on its own. QEMU now remembers such an instruction and ends its translated code after it. Calls of the firmware that only get an answer, and the registers of the graphics card, no longer wait for QEMU's global lock. Each processor remembers four times as many jump targets. *Before* is with patches 0001 to 0013. | Run a database program (SQLite) | 3.03 s | 2.27 s |
| `0015-shorter-code` | Translated code does its routine steps in fewer instructions: the check at the start of each piece, the search for the next piece after a jump, the address check of each memory access, and the step to the next instruction. *Before* is with patches 0001 to 0014. | Run a JavaScript program 24 times at once | 1.5 s | 1.2 s |
| `0016-flags` | QEMU worked out the four condition flags of the processor after every comparison, and tested them again for the branch that follows. It now keeps what was compared, and works the flags out only where something reads them: a comparison and its branch are one comparison and one branch of your PC. *Before* is with patches 0001 to 0015. | Unpack 24 archives at once | 14 s | 12 s |
| `0017-halted-processors` | A processor of macOS with nothing to do sleeps, and Windows took up to half a millisecond to wake it. It now watches for new work for a moment before it sleeps, and wakes by itself for a timer that is due within 2 ms. It does so only where it has a processor core of its own. *Before* is with patches 0001 to 0016. | How late a sleep of a tenth of a millisecond ends | 0.48 ms | 0.03 ms |
| `0018-corrections` | Fixes. In a shared folder, a program no longer loses the folder it works in a second after something in it changed ("No such file or directory"); links that Windows made read and delete as links; names with accents delete and rename in either spelling; and a link made in macOS can no longer lead Windows out of the shared folder. The smart card reader also speaks the T=1 protocol, which most security keys use, and has macOS wait while a card takes long over a command. Programs with memory pages of 4 KB reach the right memory. VMs that a service starts and VMs on the desktop no longer take the same processor cores. | | | |

The compiler also optimizes QEMU as a whole, and with a profile recorded while macOS ran (`qemu.profdata`).

### Reims, the graphics card in the VM

The changes are in `patches\reims`.

| Patch | Before | Now |
|---|---|---|
| `0001-window` | After typing, the pointer stayed hidden for seconds. | It shows as soon as the mouse moves. |
| `0001-window` | When Windows shut down, it ended macOS without a word. | Windows says that macOS is running and waits. |
| `0002-display` | Once the display of macOS had been off, the picture stayed frozen. | It comes back. |
| `0003-vm-window` | The window was called Reims vGPU and had no icon of its own. | It carries the VM's name and icon, and hides for Coherence while macOS draws on in it. |
| `0004-vm-disks` | A VM's disk was a single image file, opened twice. | It can be a qcow2 image on top of another, as linked clones and snapshots need, and gives deleted room back. |
| `0005-video-in-surfaces` | A photo that macOS decodes tile by tile, such as the one in the setup of a new account, showed its first tile and solid green around it. | It shows whole: the graphics card's copy of the picture takes every tile your PC decodes. |
| `0006-ambrosia` | `reims-ctl` downloaded the release of Ambrosia, the firmware that starts macOS. | It runs vMac-M's build of Ambrosia, which comes with the programs, and no other. |
| `0007-shared-pool` | On Windows, macOS's processes kept their graphics data in a fixed region of the graphics card, and the graphics driver kept copies of the window surfaces it could not hand to the card, which the emulated processor made. | They take their data from the graphics card's shared pool, as on Linux and on a Mac, and the card keeps every surface itself: pictures reach the GPU almost eight times as fast, 2,400 MB/s instead of 315. |
| `0008-refill-after-copy` | When macOS gave a window's memory to the graphics card again, the card could take the window's pixels from before the GPU's last drawing reached that memory, and show them. | It takes them once the GPU's drawing is there. |
| `0009-tile-landing` | A picture that macOS decodes as a grid of tiles, such as a HEIC photo, showed its first tile in the top left corner and green everywhere else, as in the preview of System Settings' Appearance pane: Reims read the keys of each tile's place under other names than macOS sends. | Each tile lands where macOS asks. |
| `0010-no-cursor-in-coherence` | In Coherence, a second pointer followed Windows' pointer over a macOS window with a delay, and stayed in the window once the pointer had left it: the VM's hidden window drew macOS's pointer into its picture. | The hidden window draws no pointer. Windows' pointer is the only one. |
| `0011-display-rate-limit` | macOS's display ran as fast as the PC's screen. macOS draws a picture for each refresh while anything moves: on a 240 Hz screen that kept one of its processors busy all the time and still gave 75 pictures a second, so the pointer and windows moved unevenly. | The display runs at 60 pictures a second, or at what a VM's **Pictures a second** says: the screen's rate divided by a whole number, so each picture shows equally long. |
| `0012-metal-formats-validation-descriptions` | Xcode's Device Hub quit as it showed the screen of an iPhone that it draws in 3D: Metal held the two 8-bit sRGB formats as ones no shader writes on the graphics card, and Metal's image filters end a program that writes to one. An app that Xcode runs with its Metal validation, as it does unless told otherwise, ended at its first drawing. Printing a render pass or a pipeline descriptor in the debugger ended the app. With Xcode's Shader Validation turned on, shaders read zeros from every buffer, and nothing said why. | Metal holds the two formats as the card stores them, and Device Hub shows such an iPhone. Metal's validation runs an app as without it, and checks textures and heaps by the rules the card follows in macOS for Apple silicon. Every Metal object describes itself. Shader Validation needs shaders that Apple's compiler prepares, and the PC's graphics card compiles them here: an app that runs with it gets an error that says to turn it off. |
| `0013-display-corrections` | A picture that macOS showed just as its display woke could stay black, or stay the one from before, until macOS drew again. While the display slept, the window drew a black picture at every refresh. A 75 Hz screen ran macOS's display at 37.5 pictures a second, and a window moved to a screen of another rate kept the rate of the first. | The picture shows at once, a sleeping display draws nothing, a 75 Hz screen runs at 75, and the display follows the screen its window is on. |

### Ambrosia, the firmware that starts macOS

The changes are in `patches\ambrosia`. vMac-M builds Ambrosia from its source code, and `reims-ctl` runs only that image.

| Change | Test | Before | Now |
|---|---|---:|---:|
| macOS's kernel calls the firmware at each switch between programs, for its signed pointers. Ambrosia answers these calls in the kernel's own code. QEMU's patch 0014 makes each such call cheap where a firmware leaves them in, so the time the test takes stays within its spread. | Calls of the firmware while 400 small programs start one after another | 55,600 a second | None |
| Ambrosia's own LZFSE decoder unpacks the kernel straight to where it runs. | Unpack macOS's kernel | 1.16 s | 0.43 s |
| It reads the kernel's symbols once, for every name it looks up. | Prepare the graphics driver for the kernel | 0.73 s | under 0.1 s |
| All of the above | From QEMU's start to macOS's kernel | 3.0 s | 1.4 s |

### macOS

`Install.cmd` changes these settings before you start macOS for the first time, and puts vMac-M's tools into macOS: its agent, which shares the clipboard and the windows, a service that mounts the shared folders, and the relay through which macOS's programs reach Docker. macOS lists them in System Settings > General > Login Items & Extensions as **vMac-M Agent**, **vMac-M Shared Folders** and **vMac-M Docker**.

| Setting | Why |
|---|---|
| Sleep is off | The VM can't wake up. |
| The screen saver is off, for new accounts too | It keeps several processors busy. |
| macOS doesn't download its updates | It can't install them in the VM, and they take 10 GB and more. |

## Troubleshooting

| If this happens | Do this |
|---|---|
| Windows says it protected your PC, or asks whether to run the file | Click **More info** and **Run anyway**, or **Run**. Windows doesn't know the file yet. |
| Windows says Smart App Control blocked a program | Smart App Control blocks every program without a signature, and makes no exceptions. vMac-M only works with it turned off. |
| `Install.cmd` says the graphics card can't draw macOS | Install the newest driver from NVIDIA, AMD or Intel. |
| The installation or the download stops | Run `Install.cmd` again. |
| macOS doesn't start | Close other programs, because macOS needs all of its memory at once. `vmacmsrvctl info` and the log (**Help > Open the log** in the Control Center) show what went wrong. |
| macOS is slow after the installation | Give it 15 minutes. It indexes its files and prepares its programs the first time. |
| Your PC is slow while macOS runs | Give macOS fewer processors: `vmacmctl set macos --cpus 6` |
| Coherence shows no window titles, or can't close windows | Switch **vMac-M Agent** on in macOS's System Settings > Privacy & Security > Device Control and Data Access (Accessibility before macOS 27). An entry **vmac-agent** there comes from an earlier build of vMac-M's tools: remove it with **-**. |
| Copy and paste or Coherence don't work | Check that vMac-M runs in the notification area, and that you signed in to macOS: after a start, macOS waits at its login window. |
| `docker` says "Error response from daemon: Docker Desktop does not run on Windows" | Start Docker Desktop. |
| `docker` says "vMac-M does not share Docker with this VM now" | Turn on Docker in the VM's **Settings > Sharing**, and keep vMac-M running. |
| A USB device or a drive doesn't go to macOS: "Programs of Windows have files open" | Close the files on that drive in Windows, then connect it or start the VM again. |
| `vmacmctl exec` does nothing in a script or CI step | The script's own input stays open, and `exec` waits for it to end: add `-n`. |
| `vmacmctl` is not found | Open a new terminal. `Install.cmd` puts it on the PATH of new ones. |
| Tab doesn't complete `vmacmctl` in Windows PowerShell | Windows PowerShell runs no scripts until you allow them: `Set-ExecutionPolicy RemoteSigned CurrentUser`. PowerShell 7 completes it as it is. |
| macOS stands still and the drive is full | Free some space, then run `vmacmctl resume macos`. |
| The iPhone doesn't show up in Xcode | Unlock it, and look for it in the VM's **USB devices**: it shows **macOS in this VM** while macOS has it. Where it shows **Windows**, connect it. Where Windows has it without its drivers for macOS after an update of Windows or iOS, connecting it sets it up again. |
| The first debug session with an iPhone takes minutes to start | The debugger needs the symbols of the iPhone's system. Xcode copies them once for each version of iOS, and says so in its Devices window; let that finish. A debugger without the copy reads every system library from the iPhone as it attaches, which took 6.5 minutes here. |
| An app that Xcode runs draws nothing, and its error starts with "Shader validation is on" | Turn off **Shader Validation** in Xcode: **Product > Scheme > Edit Scheme > Run > Diagnostics**. It needs shaders that Apple's compiler prepares for a Mac's graphics chip, and your PC's graphics card compiles them here. **API Validation** in the same place works. |
| You want to report a problem | `.\vMac report` packs the logs into a ZIP file in your Downloads folder. |

## A newer macOS, or removing it

macOS can't update itself in a VM on a PC. Set up the newest one next to the old one, and copy your files over:

1. Run `.\Install.cmd new -Macos latest`. It sets up a second macOS with the name `new`.
2. Go through its setup, then show it the disk of the old one: `.\vMac disk new macos`
3. Copy your files in Finder.
4. Delete the old one when you no longer need it: `vmacmctl delete macos`

vMac-M was tested with macOS 27.2.1. Another version may need changes.

To remove vMac-M: delete your VMs (`vmacmctl delete NAME`), run `vmacmsrvctl service uninstall` as administrator where you installed the service, run `vmacmsrvctl setup --remove`, quit vMac-M in the notification area, and delete its folder. If there is a file `data.txt` in it, delete the folder that it names too. Backups stay in your user folder under `vMac-M Backups`.

## Files

| File | Purpose |
|---|---|
| `Install.cmd` | Installs vMac-M and macOS, and updates them |
| `vMac.cmd` | Starts macOS, as in earlier versions. `vMac help` lists what else it does. |
| `dist` | The finished programs: `programs.zip` (QEMU, Reims, Ambrosia) and `tools.zip` (vMac-M's programs for Windows, its extension of Visual Studio and its tools for macOS) |
| [`docs\GUIDE.md`](docs/GUIDE.md) | Each feature in detail |
| [`docs\CLI.md`](docs/CLI.md) | The commands of `vmacmctl` and `vmacmsrvctl` |
| [`docs\VISUAL-STUDIO.md`](docs/VISUAL-STUDIO.md) | Swift and Objective-C projects in Visual Studio |
| [`docs\BUILDING.md`](docs/BUILDING.md) | How to build the programs from their source code, and how to set up macOS by hand |
| `build` | Builds the programs |
| `patches` | The changes to QEMU, Reims and Ambrosia |
| `tools` | The source code of vMac-M's programs for Windows: the Control Center, `vmacmctl`, `vmacmsrvctl`, the service, the extension of Visual Studio and its MSBuild files |
| `guest` | The source code of vMac-M's tools for macOS |
| `scripts` | What the files above run |
| `macos` | Scripts that run in macOS |
| `data` | macOS itself, once you installed it |

## License

vMac-M is free software under the [GNU General Public License](LICENSE), version 2 or later. [THIRD-PARTY.md](THIRD-PARTY.md) lists the software it uses.

Apple's license allows macOS only on Apple hardware. vMac-M contains no part of macOS.
