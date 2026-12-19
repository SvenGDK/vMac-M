# vMac-M

macOS on your Windows PC: in a window, or with each of its apps in a window of its own on the Windows desktop and taskbar.

vMac-M is a virtual machine (VM), a Mac made of software. [QEMU](https://www.qemu.org) emulates the Apple processor, and [Reims](https://github.com/steelbrain/reims-vgpu) lets your graphics card draw the picture. `Setup.exe` downloads macOS from Apple and sets everything up. vMac-M's Control Center starts and manages your VMs, and `vmacmctl` does the same from any terminal.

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
- [Build agents and CI](#build-agents-and-ci)
- [What works and what doesn't](#what-works-and-what-doesnt)
- [Xcode and your iPhone](#xcode-and-your-iphone)
- [Android phones](#android-phones)
- [Visual Studio](#visual-studio)
- [Visual Studio Code](#visual-studio-code)
- [JetBrains IDEs](#jetbrains-ides)
- [PowerShell and WSL](#powershell-and-wsl)
- [How fast it is](#how-fast-it-is)
- [What vMac-M changes](#what-vmac-m-changes)
- [Troubleshooting](#troubleshooting)
- [A newer macOS, or removing it](#a-newer-macos-or-removing-it)
- [Files](#files)
- [License](#license)

[docs/GUIDE.md](docs/GUIDE.md) explains each feature in detail, and [docs/CLI.md](docs/CLI.md) lists every command of `vmacmctl` and `vmacmsrvctl` and the PowerShell module. [docs/VISUAL-STUDIO.md](docs/VISUAL-STUDIO.md), [docs/VISUAL-STUDIO-CODE.md](docs/VISUAL-STUDIO-CODE.md) and [docs/JETBRAINS.md](docs/JETBRAINS.md) cover the editors.

> vMac-M was optimized and improved with Claude Fable, and tested end to end by Fable and by SvenGDK before its public release on GitHub, to catch and fix most problems and give you the best experience.

## What you can use it for

- Write apps in Xcode 27 and run them on an iPhone connected by USB
- Write, build, test and debug Swift and Objective-C apps for the Mac and iOS in Visual Studio, Visual Studio Code, Rider and other JetBrains IDEs, with Xcode in the VM doing the work
- Use an Android phone with `adb` and Android Studio in macOS
- Test websites in Safari, next to the browsers of Windows
- Open files of Windows in Mac apps from Explorer's **Open with** menu, files of macOS in programs of Windows, and drag files between the two
- Use Homebrew and other command line tools for the Mac, and Docker through Docker Desktop on Windows
- Use USB devices of your PC in macOS: drives, cameras, game controllers, disc drives, boards such as the Raspberry Pi Pico
- Run builds and tests for GitHub Actions, GitLab and other CI systems, each job in a VM of its own that goes when the job is done
- Open a single Mac app, such as Xcode or the Simulator, from the Start menu, while the VM itself runs with no window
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

1. On GitHub, choose **Code > Download ZIP**, and unpack the file. Or download `vMac-M-Setup.exe` (43 MB) from the releases: it brings vMac-M's files with it and asks where to put them.
2. Double-click `Setup.exe`, or the `vMac-M-Setup.exe` you downloaded. It checks your PC, asks where macOS goes, downloads macOS from Apple (23.8 GB) and sets it up, which takes about 15 minutes after the download. `Install.cmd` does the same in a console window, without questions.
3. macOS opens in its own window. Go through its setup. Skip the sign-in to an Apple Account, which doesn't work in a VM on a PC.

<p align="center"><img src="docs/images/setup.png" width="560" alt="Setup's page for macOS: the VM's name, and whether macOS comes from Apple's download, an IPSW file, or later"></p>

| Setup asks | |
|---|---|
| Where macOS goes | The folder for macOS, your VMs and vMac-M's programs. Setup lists your drives with their free space and picks the best one: an SSD with 100 GB free. |
| macOS | The VM's name, and where macOS comes from: Apple's download, an IPSW file you have, or none for now. **More** sets processors, memory, disk and window size. |
| Options | vMac-M at sign-in, shortcuts for the VM, the developer tools, starting macOS when done, and **Portable**: nothing in Windows changes, and the tools run by their paths from `data\bin`. |

Setup and `Install.cmd` give macOS as many processors and as much memory as suits your PC. If the folder is on a hard disk or in OneDrive, they put macOS on an SSD instead and say where. Unless you chose **Portable**, they put **vMac-M** into the Start menu, start it as you sign in to Windows, and make `vmacmctl`, `vmacmsrvctl` and the PowerShell module work in every new terminal. Setup also lists vMac-M under **Installed apps**.

vMac-M's developer tools come only where you ask for them: its extensions of Visual Studio, Visual Studio Code and the JetBrains IDEs, and Xcode's build service in the VMs. Choose **Developer tools** in Setup, run `.\Install.cmd -DeveloperTools`, or turn them on later under **Settings > Developer tools** in the Control Center ([Visual Studio](#visual-studio)).

If the installation stops, run Setup or `Install.cmd` again. It goes on where it stopped. A newer version of vMac-M installs the same way: unpack it over the old folder and run it, or run the newer `vMac-M-Setup.exe` and give it the same folder.

**Without a window.** `Setup.exe /quiet` installs with what Setup would propose:

| To do this | Run |
|---|---|
| Install vMac-M and macOS | `Setup.exe /quiet` |
| Put macOS into a folder you choose | `Setup.exe /quiet /data D:\vMac-M` |
| Install the programs only | `Setup.exe /quiet /novm` |
| Take macOS from an IPSW file | `Setup.exe /quiet /ipsw C:\Downloads\macOS.ipsw` |
| Change nothing in Windows | `Setup.exe /quiet /portable` |
| See every option | `Setup.exe /?` |

It ends with 0 when it is done, 1 when it failed, 2 for options it can't follow, and 3 on a PC that can't run vMac-M. The reason is on its error output and in `%TEMP%\vMac-M-Setup.log`.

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
| Show macOS on the whole screen | Press **Ctrl+Alt+Enter** in its window, and again to leave |
| Press the Command key | Press the Windows key |
| Copy and paste | As usual: what one copies, the other pastes |
| Open a folder of Windows in macOS | Share it in the VM's settings, then find it in Finder under its name |
| Connect your iPhone or iPad | **USB devices** in the VM's menu of the Control Center, or `vmacmctl usb-connect macos iPhone` |
| Change memory, processors, displays | The VM's **Settings**, or `vmacmctl set macos --memsize 24576` |
| Make macOS faster with large pages | `vmacmsrvctl large-pages on`, then sign out of Windows and in again ([Large pages](docs/GUIDE.md#large-pages)) |
| Open a file of Windows in a Mac app | **Open with** in Explorer, once you added the app under the VM's **Settings > Coherence**; **Open a file in macOS** in the VM's menu; or `vmacmctl open macos FILE` |
| Copy files to macOS and back | Drag them in Coherence, or `vmacmctl copy macos C:\Notes.txt mac:/Users/Shared/` |
| Save a picture of macOS's screen | **Save a picture of its screen** in the VM's menu, or `vmacmctl screenshot macos` |
| Find out why macOS draws slowly | `vmacmctl graphics-trace macos` shows where the time of its graphics requests goes ([Where graphics time goes](docs/GUIDE.md#where-graphics-time-goes)) |
| Choose the graphics adapter on a PC with two | **Settings > Hardware > Graphics adapter**, or `vmacmctl set macos --gpu NAME` |
| Smoother or calmer motion | **Settings > Hardware > Pictures a second**: 60 by default, also on a faster screen |
| Use a G-SYNC, FreeSync or Adaptive-Sync screen | Show macOS on the whole screen. **Settings > Hardware > Variable refresh** turns it off or names the screen's rates. |

macOS follows the size of its window. When you close the window, it asks whether to turn macOS off. That's like pulling the plug, so shut macOS down first.

At each start, macOS waits at its login window until you sign in; vMac-M's agent, which shares the clipboard and shows Coherence, starts then. To skip it, choose your account under **Automatically log in as** in macOS's System Settings > Users & Groups.

## Coherence: macOS apps on the Windows desktop

In Coherence, each window of macOS becomes a window of Windows: Safari, Finder, Messages and the others sit next to your Windows programs, each with its own button on the taskbar and its own icon, and with the rounded corners it has in macOS. macOS's menu bar shows at the top of the screen while one of its windows is in front.

| To do this | Do that |
|---|---|
| Switch to Coherence | **Coherence** in the Control Center or the menu of the taskbar icon, or `vmacmctl coherence macos` |
| Start a VM in Coherence | The VM's **Settings > General > Starts: In Coherence**, or `vmacmctl start macos --view coherence` |
| Show each window whole, with its shadow | Allow **vMac-M Windows** in macOS's System Settings > Privacy & Security > Screen & System Audio Recording, and choose **Allow** when macOS asks once more. Until then, what covers a window in macOS covers it on Windows too. |
| Pin a macOS app to the taskbar | Right-click its button and choose **Pin to taskbar**. The pinned button opens the app, and starts the VM first where it is off. |
| Close a window | Its own close button, or **Close window** on its taskbar button |
| Keep macOS's menu bar on screen | **Settings > Always show Finder's menu bar in Coherence** in the Control Center, or `vmacmsrvctl set --coherence-menu-bar always`. With no macOS window open, Finder's menus, the Apple menu and Spotlight stay in reach, and Windows keeps its own windows below the bar. |
| Leave Coherence | **Window** in the Control Center, or `vmacmctl window macos` |

**Shortcuts.** The VM's **Settings > Coherence** chooses the shortcuts of macOS's windows. With the shortcuts of Windows, the default, **Ctrl+C**, **Ctrl+V**, **Ctrl+S**, **Ctrl+Z** and the others reach macOS as Command+C and so on. **Ctrl+Y** redoes, **Alt+F4** quits the app, **F5** reloads, **Home** and **End** go to the ends of the line, **Ctrl** with the arrow keys moves by words, and in Finder **F2** renames and **Delete** moves to the Trash. Terminal apps keep **Ctrl+C** for ending a command: **Ctrl+Shift+C** and **Ctrl+Shift+V** copy and paste there, as in Windows Terminal. With the shortcuts of the Mac, every key goes to macOS as it is. Either way the Windows key is Command, and **Alt+Tab**, **Ctrl+Esc** and the volume keys stay with Windows. **Shortcuts** in the same place lists every rule and takes rules of your own, as `vmacmctl keymap` does.

**Drag and drop.** Drag files, folders and text from Windows onto a window of macOS, and out of one onto the desktop, into Explorer or into a program of Windows. A file in a folder you share with the VM arrives as that file. Any other arrives as a copy, and a note beside the pointer shows how far a large copy is, with a button to stop it. The first time, macOS asks whether vMac-M Agent may access files on a network volume: choose **Allow**.

**Notifications.** macOS's notifications show in Windows' notification center under vMac-M, with the Mac app's name and icon and the notification's own buttons. A click opens the notification in macOS, and closing it in Windows closes it there. **Settings > Coherence** shows them while in Coherence, always, or never.

<p align="center"><img src="docs/images/settings-coherence.png" width="560" alt="The Coherence tab of a VM's settings: the shortcuts, the windows' own pictures, the notifications, and drag and drop; macOS's files in programs of Windows and the Mac apps Windows offers under Open with follow below"></p>

**Open with.** Windows can offer Mac apps for files. Add an app under the VM's **Settings > Coherence > Mac apps in Windows' "Open with"**, or with `vmacmctl open-with macos --add TextEdit`: Explorer then lists **TextEdit (macOS)** under **Open with** for the files the app opens, with the app's own icon. The file opens in the Mac app, and the VM starts first where it is off. What the app saves reaches the file of Windows, also where the file lies in no shared folder: vMac-M keeps a copy for macOS in step with it.

**Open in Windows.** The other way round, macOS opens its files in programs of Windows. In Finder, choose **Open With > Open in Windows**, or drop files on the app **Open in Windows** in Applications; in Terminal, type `vmac-open report.docx`. Windows opens each file with the program it has for its type, and `vmac-open --choose` lets you pick one. A file in a shared folder opens where it is. Of any other, what you save in Windows comes back to the file in macOS. The first time, Windows asks whether the VM may do this; **Settings > Coherence**, or `vmacmctl set macos --open-in-windows on`, allows it beforehand. Windows opens documents this way, and no programs or scripts.

macOS lets vMac-M raise, move and close its windows, and read their titles for the taskbar, only with permission. The first time, choose **Ask macOS for permissions** in the VM's menu of the Control Center, choose **Open System Settings** in macOS, and switch **vMac-M Agent** on under **Device Control and Data Access** (Accessibility before macOS 27). The permission stays through updates of vMac-M.

The mouse wheel and the touchpad scroll as in Windows: vMac-M turns macOS's **Natural scrolling** off once for each account, and System Settings > Mouse turns it on again where you prefer it.

## Sharing with Windows

| What | How |
|---|---|
| Clipboard | Text, formatted text, web content, pictures, and up to 8 files of 64 MB in all. On by default; the VM's **Settings > Sharing** turns it off. |
| Folders | **Settings > Sharing > Add**. macOS shows each folder at `/Volumes/NAME` and in Finder's sidebar. Xcode and Swift build in them as on the Mac's own disk: they map files to memory there too. |
| Docker | **Settings > Sharing > macOS's docker command uses Docker Desktop on Windows**. The `docker` command in macOS then works with Docker Desktop's containers, from Terminal and from every other program. |
| Drag and drop | In [Coherence](#coherence-macos-apps-on-the-windows-desktop): files, folders and text, both ways. The VM's **Settings > Coherence** turns it off. |
| Files of Windows in Mac apps | **Open with** in Explorer, or `vmacmctl open macos FILE`. The Mac app's changes reach the file of Windows. |
| Files of macOS in programs of Windows | **Open With > Open in Windows** in Finder, or `vmac-open FILE` in Terminal. What the program of Windows saves reaches the file in macOS. |
| Copies from a terminal | `vmacmctl copy macos SOURCE... TARGET`, with `mac:` before the paths of macOS: `vmacmctl copy macos mac:~/Desktop/Report.pdf C:\Reports` |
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

An Android phone connects the same way, for `adb` and Android Studio in macOS ([Android phones](#android-phones)).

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

**Help > Check this installation** looks over your PC, vMac-M's programs, its setup in Windows, the developer tools and each VM, and says what doesn't work and what to do about it. `vmacmsrvctl check` prints the same.

## Developers: the command line, Docker and servers

`vmacmctl` controls VMs and `vmacmsrvctl` vMac-M on the PC, from PowerShell, the Command Prompt and Windows Terminal, and from the shells of WSL. **Tab** completes commands, options, VM names and values. [docs/CLI.md](docs/CLI.md) lists all of them.

```powershell
vmacmctl list -a
vmacmctl start macos --view headless
vmacmctl exec macos 'sw_vers'
vmacmctl exec macos --user me 'cd /Volumes/Projects/app && swift build'
vmacmctl copy macos mac:/Users/me/app/build/App.zip C:\Builds
vmacmctl screenshot macos --out C:\Builds\screen.png
vmacmctl stop macos
```

The PowerShell module `vMacM` does the same with objects, and the tools work from WSL too ([PowerShell and WSL](#powershell-and-wsl)).

**Without a window.** `vmacmctl start VM --view headless` runs a VM with no window. vMac-M's Windows service starts VMs as Windows starts, before anyone signs in: install it with `vmacmsrvctl service install` in a terminal you opened as administrator, and set a VM to `vmacmctl set VM --autostart start-host`. While nobody looks at such a VM's screen, its display refreshes once a second, and the processors and the graphics card are free for the work in macOS.

**Docker.** With Docker shared, `docker` in macOS runs its containers in Docker Desktop on Windows, which runs them in Windows' Hyper-V. Install the `docker` command in macOS, with Homebrew for one: `brew install docker`.

**VMs in macOS.** macOS runs on an emulated processor without the virtualization of a real Apple chip. Docker Desktop for Mac, UTM's virtualization and other VMs inside macOS can't start for that reason; Docker through Windows takes the place of Docker Desktop. The iOS and watchOS Simulators run, slowly: they need no virtualization.

## Build agents and CI

vMac-M runs builds and tests of macOS for a CI system on a Windows PC. [docs/CI.md](docs/CI.md) is the guide.

```powershell
vmacmctl build -f vmacfile.yaml
vmacmctl run-job xcode-27 --script build.sh --copy . --artifact "build/*.ipa" --out artifacts --keychain-cert auto
vmacmsrvctl runner add ios --repo my-org/my-app --template xcode-27 --max 2 --token-env GH_TOKEN
vmacmctl launch-app macos Xcode
```

- **A template from a file.** `vmacmctl build` makes a template from a `vmacfile.yaml`: macOS from Apple's installer with no Setup Assistant to click through, an account, Xcode from its `.xip` archive, simulator runtimes, Homebrew packages, a CI runner, and scripts of your own. A build that stopped goes on where it was.
- **Each job in its own VM.** `vmacmctl run-job` makes a linked clone of the template in under a second, runs a script in it, brings the artifacts to Windows and deletes the clone. Jobs run side by side and leave nothing behind.
- **Runners.** `vmacmsrvctl runner add` watches a repository of GitHub Actions and gives each waiting job a VM of its own with GitHub's runner in it; VMs start when jobs arrive and go when the queue is empty. GitLab Runner does the same through `vmacmctl gitlab-executor`.
- **Signing.** `--keychain-cert` puts a `.p12` certificate and provisioning profiles from the CI system's secrets into a keychain that lasts for one build.
- **Test reports while the tests run.** `vmacmctl xcode-test --junit FILE --result-bundle FOLDER` writes JUnit XML and Xcode's result bundle to Windows during the run.
- **Simulators that are ready.** `vmacmctl simulator-warm` starts a simulated device once in the template, and standby VMs wait, paused, with the device running: a UI test begins within seconds.
- **A control plane.** `vmacmsrvctl api enable` turns on an HTTP API, on a named pipe and on a port with a token, through which other programs make VMs, run jobs and follow their logs.
- **One app, no desktop.** `vmacmctl launch-app VM APP`, and a shortcut in the Start menu for each Mac app you add to **Open with**, open a single Mac app on the Windows desktop while the VM runs with no window. When the app's last window closes, nothing of the VM shows.

A job's first minutes go to macOS's start and sign-in, on an emulated processor: about a minute from a clone to a signed-in user on a PC that does nothing else, and two to five minutes while other VMs work. Standby VMs take that out of the job. A VM's running state cannot be saved to a file and loaded later, because its graphics card keeps state in the PC's graphics adapter; standby VMs stay in memory for that reason.

## What works and what doesn't

| | Works | |
|---|---|---|
| Picture | Yes | Your graphics card draws it, with Metal 3. Up to four displays, each in a window. |
| Ray tracing and mesh shaders | Where the graphics card has them | GeForce RTX, Radeon RX 6000, Intel Arc and later. Tested with a GeForce RTX 4080 SUPER. |
| Xcode's API Validation and Shader Validation | Yes | A shader that reads or writes where it may not shows in Xcode, with its line. |
| HDR and wide colors | Yes | Display P3 and HDR where Windows has them on for the screen. Tested with an HDR monitor: macOS's colors reach it exactly. |
| G-SYNC, FreeSync, Adaptive-Sync | In full screen | The screen shows each picture as macOS finishes it. Tested with a G-SYNC Compatible monitor of 48 to 240 Hz. |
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
| Drag and drop with Windows | Yes | In Coherence: files, folders and text, both ways |
| Notifications in Windows | Yes | macOS's notifications in Windows' notification center, with their buttons |
| Mac apps in Explorer's Open with | Yes | The Mac app's changes reach the file of Windows. |
| Files of macOS in programs of Windows | Yes | **Open in Windows** in Finder's Open With, and `vmac-open`. Documents open; programs and scripts do not. |
| iPhone and iPad by USB | Yes | As USB devices of the VM, several at once. Xcode installs apps on them and runs them; its debugger attaches, Instruments records, and Device Hub shows their screen and takes screenshots. |
| Android phones by USB | Yes | As USB devices of the VM. `adb` and Android Studio in macOS install apps, show the log and copy files: 118 MB/s to the phone and 51 MB/s back in the test. |
| Other USB devices | Yes | Through usbipd-win: USB drives, cameras, game controllers, disc drives, boards such as the Raspberry Pi Pico |
| Xcode 27, Swift, Homebrew | Yes | |
| iOS and watchOS Simulator | Yes, slowly | The first start of a simulated iPhone takes about 8 minutes, later ones 3. A real iPhone is the better choice. |
| Docker | Through Docker Desktop on Windows | From every program of macOS |
| Build agent for CI | Yes | Each job in a VM of its own, runners for GitHub Actions and GitLab, signing for one build, an HTTP API ([Build agents and CI](#build-agents-and-ci)). The runners were tested against stand-ins of GitHub's and GitLab's services on this PC, not with the services themselves. |
| Template from a vmacfile | Yes | Built from Apple's installer and as a clone of a template: an account, settings, Homebrew, both runner programs, files and scripts. The steps that unpack Xcode's `.xip` archive and add simulator runtimes were not run in tests: Apple gives those files to a signed-in developer account. |
| A running VM saved to a file | No | A VM's graphics card keeps its state in the PC's graphics adapter. Standby VMs, started ahead and paused in memory, take the place of saved ones. |
| VMs in macOS | No | See [above](#developers-the-command-line-docker-and-servers). |
| Videos | Yes | Your graphics card decodes and encodes H.264, HEVC and, where it has AV1, AV1 too: a GeForce RTX 4080 SUPER plays 4K AV1 in macOS at 180 pictures a second. The pictures stay in the card's memory. Recordings of the Simulator, exports and conversions that use macOS's encoders run many times as fast as on the emulated processor ([How fast it is](#how-fast-it-is)). |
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

## Android phones

An Android phone goes to macOS as a USB device: **USB devices** in the VM's menu of the Control Center, or `vmacmctl usb-connect macos NAME`. Android Studio and `adb` in macOS then work with it as on a Mac.

1. On the phone, turn on **Developer options** and **USB debugging**.
2. Plug the phone in and connect it to the VM.
3. On the phone, allow USB debugging for this Mac the first time.
4. In macOS, `adb devices` lists it.

Tested with a Samsung phone with Android 17 and adb 37: shell commands, `adb install` and `adb uninstall`, `adb logcat`, screenshots, `adb forward` and `adb reverse`, and files at 118 MB/s to the phone and 51 MB/s back.

Windows' own driver holds some phones, Samsung's among them, so that a plain connection fails. vMac-M then sets the phone up for macOS, which Windows asks administrator rights for, and keeps it for macOS between starts, as it does an iPhone. Windows' programs, such as Android Studio on Windows, see the phone again after **Give back to Windows** in the same window, or `vmacmctl usb-unshare NAME`.

After `adb kill-server`, adb finds the phone again: the phone leaves USB for a second, and vMac-M takes it back. After `adb reconnect`, adb itself leaves the phone out of its list until `adb kill-server`.

## Visual Studio

vMac-M's developer tools put its extension into Visual Studio 2022 (17.14 or later) and Visual Studio 2026, its extension into Visual Studio Code, its plugin into the JetBrains IDEs, and Xcode's build service into the VMs. They are off until you turn them on: **Developer tools** in Setup, **Settings > Developer tools** in the Control Center, `vmacmsrvctl set --developer-tools on`, or `.\Install.cmd -DeveloperTools`. With them, you write Swift and Objective-C apps for macOS and iOS in Visual Studio, and Xcode in the VM builds them:

- **Virtual Macs**: a window that starts, pauses, shuts down and restarts your VMs, shows them, takes snapshots and opens their settings
- **Projects of the Mac** (`.macproj`) for Xcode projects, workspaces and Swift packages, with templates for iOS and Mac apps, command line tools and packages
- **Build** with errors in the Error List, **F5** with Xcode's debugger on this Mac, in a simulated iPhone or iPad or on a connected device, and **Ctrl+F5**
- **Test Explorer** for XCTest and Swift Testing
- **Code completion**, Quick Info, Go To Definition, Find All References and rename from Xcode's language server, across Swift and Objective-C

<p align="center"><img src="docs/images/visual-studio.jpg" width="900" alt="Visual Studio with a Swift project of the Mac: Xcode in macOS built it, and its output came back to a console of Windows"></p>

[docs/VISUAL-STUDIO.md](docs/VISUAL-STUDIO.md) explains it all. The same works from any terminal with `vmacmctl xcode-build`, `xcode-test`, `xcode-run`, `xcode-archive`, `xcode-simulator` and `xcode-log`.

## Visual Studio Code

The developer tools also put vMac-M's extension into Visual Studio Code (1.90 or later):

- **Virtual Macs** and **Destinations**: two views that start, pause and shut down your VMs, take snapshots, and list where a project can run
- **Projects of the Mac**: the Xcode projects, workspaces and Swift packages of the open folder, with the active project, scheme, configuration, destination and VM in the status bar
- **Build** as a task, with errors in the Problems list, **F5** with Xcode's debugger on this Mac, in a simulated iPhone or iPad or on a connected device, and **Ctrl+F5** in a terminal
- **Test Explorer** for XCTest and Swift Testing
- **Code completion**, hover, Go to Definition, Find All References and rename from Xcode's language server
- Commands for Xcode's Simulator: boot, shut down, erase, screenshot, video, open a URL, send a test push notification
- **Archive**: an `.ipa` for iOS, or the app or an installer package for the Mac, exported to the project's folder on Windows

[docs/VISUAL-STUDIO-CODE.md](docs/VISUAL-STUDIO-CODE.md) explains it all.

## JetBrains IDEs

The developer tools also put vMac-M's plugin into Rider, IntelliJ IDEA, Android Studio and the other IDEs of the IntelliJ Platform from version 2026.2 on, once you started the IDE:

- **Virtual Macs**: a tool window that starts, pauses, shuts down and restarts your VMs, shows them, takes snapshots and opens their settings
- **Projects of the Mac**: the Xcode projects, workspaces and Swift packages of the open folder, with the active project, scheme, configuration, destination and VM in the status bar and the main toolbar
- **Run configurations** for Run, Debug and Tests, with Xcode's debugger on this Mac, in a simulated iPhone or iPad or on a connected device
- **Tests** in the IDE's test tree, for XCTest and Swift Testing
- **Code completion**, documentation, Go to Declaration, Find Usages and rename from Xcode's language server, across Swift and Objective-C

[docs/JETBRAINS.md](docs/JETBRAINS.md) explains it all.

## PowerShell and WSL

**PowerShell.** The module `vMacM` has 105 cmdlets for what `vmacmctl` and `vmacmsrvctl` do. They return objects, so VMs go through the pipeline, in Windows PowerShell 5.1 and PowerShell 7:

```powershell
Get-VMac | Where-Object State -eq running | Stop-VMac
$build = Invoke-VMacBuild C:\Source\App -Configuration Release -Destination generic:iOS
```

New terminals find the module by themselves. [docs/CLI.md](docs/CLI.md#powershell-module) lists the cmdlets.

**WSL.** `vmacmsrvctl wsl install` puts `vmacmctl` and `vmacmsrvctl` into your WSL 2 distributions, with Tab completion for bash, zsh and fish. There they take paths of Linux (`/mnt/c/Projects/App`, `~/src/App`), end their lines as Linux does, so `$(vmacmctl list -j)` and pipes work, and stop on Ctrl+C as in PowerShell. `vmacmsrvctl wsl remove` takes them out again. [docs/CLI.md](docs/CLI.md#wsl) has the details.

```bash
cd /mnt/c/Projects/App && vmacmctl xcode-build .
vmacmctl exec macos 'sw_vers' | grep ProductVersion
```

## How fast it is

Measured on an Intel Core i9-13900K with a GeForce RTX 4080 SUPER, in the same VM with 12 processors and 16 GB of memory. *Before* is the QEMU of Reims without any of the changes below.

| Test | Before | vMac-M | Times as fast |
|---|---:|---:|---:|
| Start macOS, until its first screen shows | 161 s | 44 s | 3.7 |
| Load five websites at once | 57 s | 9.8 s | 5.8 |
| Run a JavaScript program | 1.2 s | 0.32 s | 3.8 |
| Run it 24 times at once | 6.3 s | 1.0 s | 6.3 |
| Start 3000 small programs | 74 s | 4.6 s | 16 |
| Unpack 24 archives at once | 26 s | 12 s | 2.2 |
| Copy a folder and compare it | 7.7 s | 1.3 s | 5.9 |
| Find out what a picture shows (machine learning) | 4.7 s | 1.0 s | 4.7 |

Safari opens in about 5 seconds, and a new window of a running Safari in 2. So when you're done in Safari, close its window but don't quit it.

A program takes longest the first time it runs after a start of the VM, because QEMU translates its code first. vMac-M keeps the translated code of each VM on the drive, up to 4 GB, and takes it from there the next time. A start of macOS then spends 11 seconds of processor time on translation, not 40, and the first run of a JavaScript program takes 0.55 seconds, not 0.68. The start itself takes as long as before, 36 seconds until the Dock: macOS's processors have other work in that time ([Translated code](docs/GUIDE.md#translated-code)).

**Disk.** macOS reads 4 KB from its disk 12,400 times a second, and 51,500 times with eight programs at once. A database that keeps each of 1,500 changes safe takes 7.2 seconds. A file of 3 GB that Windows doesn't hold in memory reads at 1,550 MB/s from an NVMe drive and at 460 MB/s from a SATA SSD.

**Shared folders.** macOS reads a large file from a folder of Windows at 109 MB/s and writes one at 86 MB/s. Copying 4,568 small files into the folder takes 54 seconds.

**Large pages.** Where your Windows account may lock pages in memory, a build of an app of 13 source files takes 4.4 seconds, not 4.7; a folder is copied and compared in 1.2 seconds, not 1.3; and 3000 programs start in 4.2 seconds, not 4.6. Compressing files and work in a database take the same time. `vmacmsrvctl large-pages on` gives your account that right ([Large pages](docs/GUIDE.md#large-pages)). The table above is without it.

**Floating point and vectors.** A program that computes with floating-point numbers runs about three times as fast as before patch 0030. A step of a simulation of nine bodies takes 3.4 ms, not 9.5; a picture of the Mandelbrot set 2.2 ms, not 9.2; a filter over 100,000 samples 7.3 ms, not 34.4. Core Graphics draws 144 pictures in the time it drew 86. A table lookup on 16 bytes, which text and picture code is full of, takes 1.2 ns, not 14.8. macOS zeroes 64 MB of memory in 4.5 ms, not 9.6, and copies 4 KB in 193 ns, not 282.

**Graphics requests.** A request that an app waits for goes from macOS to the graphics card and back in 0.16 ms. A compute pass takes 184 µs, not 239, and 1 MiB goes into a texture and back in 347 µs, not 415. While apps open and windows move, macOS sends 20 to 40 requests a second and spends 4 to 9 ms on building each; QEMU and Reims pass one on in 1 to 3 ms, and a finished frame is on its way to the screen 0.5 to 2 ms later. The time of macOS's drawing is the time its processors take. `vmacmctl graphics-trace macos` shows these times for your own VM ([Where graphics time goes](docs/GUIDE.md#where-graphics-time-goes)).

**Video encoding.** macOS's encoders for H.264 and HEVC run on the PC's graphics adapter. Measured in the same VM with macOS's own encoder (VideoToolbox), 150 frames each, every picture decoded again and compared with its source:

| Video | On the emulated processor | GeForce RTX 4080 SUPER | Intel UHD Graphics 770 |
|---|---:|---:|---:|
| H.264, 1920x1080 | 10 pictures a second | 165 | 137 |
| HEVC, 1920x1080 | 1.7 | 169 | 131 |
| HEVC with 10 bits, 1920x1080 | | 204 | 112 |
| H.264, 3840x2160 | | 83 | 57 |
| HEVC, 3840x2160 | | 109 | 61 |

AV1, for which macOS has no encoder of its own, runs at 206 pictures a second in 1920x1080 and 106 in 3840x2160 on the RTX 4080 SUPER. The UHD Graphics 770 has no AV1 encoder; GeForce RTX 40, Radeon RX 7000, Intel Arc and later have one.

**Video playback.** The adapter also decodes the videos, and a picture stays in its memory until it shows. Pictures a second that a test program in macOS decoded and drew on the RTX 4080 SUPER, in a VM with 6 processors:

| Video | 1920x1080 | 3840x2160 |
|---|---:|---:|
| H.264 | 274 | 141 |
| HEVC with 10 bits | 291 | 199 |
| AV1 | 345 | 181 |
| AV1 with 10 bits | 383 | 228 |

A VM on a PC with two graphics adapters uses the one its **Settings > Hardware > Graphics adapter** names.

## What vMac-M changes

### QEMU

The changes are in `patches\qemu`. Each number comes from the test that depends on the change the most. *Before* is without any changes, and *Now* is with all of them.

| Patch | What it changes | Test | Before | Now |
|---|---|---|---:|---:|
| `0001-code-generator-and-code-store` | QEMU keeps 3.75 GB of translated code instead of 1 GB. When it runs low, it empties the oldest parts while macOS runs on. Before, it threw everything away. Memory accesses and calls take fewer instructions. | Run a JavaScript program | 1.2 s | 0.32 s |
| `0002-memory-and-processors` | The processors no longer all stop when one of them changes the memory map. Switching between programs keeps what QEMU knows about their memory. | Wake another thread and wait for it | 235 µs | 22 µs |
| `0003-apple-processor` | Signed pointers, system calls and interrupts work without a detour through QEMU. | Start a program | 71 ms | 16 ms |
| `0004-vector-arithmetic` | The vector unit of your PC computes what macOS computes with vectors. | Multiply and add four numbers | 16 to 61 ns | 1.7 ns |
| `0005-virtual-mac` | The processor offers what an M1 has, with memory pages of 16 KB. macOS no longer hangs at the start with sound devices. | Start macOS | 161 s | 44 s |
| `0006-mouse` | macOS gets the next movement of the mouse once it followed the one before. Fast mice used to leave the pointer seconds behind. | Longest stop of the pointer while websites load | Seconds | 0.06 s |
| `0007-windows` | Each processor of macOS has a core of its own, the fast cores first. Windows no longer slows QEMU down to save power. Sound starts without a pause, and the microphone can change while macOS runs. | How late a short sleep ends | Up to 2 ms | 0.03 ms |
| `0008-disk-images` | What macOS deletes gives its room back to Windows. Disk images copy and convert without their empty parts. A VM's disk can read through a shared one, as a linked clone's does. | Room a deleted 2 GB file takes on Windows | 2,055 MB | 9 MB |
| `0009-shared-folders` | Folders of Windows in macOS, through virtio-fs, which macOS supports itself: owners, permissions, links, extended attributes, and files mapped to memory. | Read a large file | | 109 MB/s |
| `0010-disks-and-smart-cards` | macOS 27 sees disks given to it as internal ones. The card of a reader of the PC goes into macOS's smart card reader. | | | |
| `0011-storage-daemon` | qemu-storage-daemon starts Windows' sockets, so that it can serve a drive of the PC to a VM. | | | |
| `0012-processor-speed` | The SHA-1 and SHA-256 instructions, with which macOS checks code signatures, run on your PC's SHA instructions. The timers macOS sets at each switch between programs no longer wait for QEMU's global lock where the timer's interrupt stays as it is. *Before* is with patches 0001 to 0011. | Hash 256 MB with SHA-256 | 1.33 s | 0.73 s |
| `0013-project-folders` | The shared folder of projects holds links to project folders anywhere on Windows, which macOS sees as folders of one volume: Xcode opens a project of Visual Studio where it lies on Windows. | | | |
| `0014-fewer-exits` | An instruction that reads or writes a device in the middle of translated code used to stop it there, each time, and run again on its own. QEMU now remembers such an instruction and ends its translated code after it. Calls of the firmware that only get an answer, and the registers of the graphics card, no longer wait for QEMU's global lock. Each processor remembers four times as many jump targets. *Before* is with patches 0001 to 0013. | Run a database program (SQLite) | 3.03 s | 2.2 s |
| `0015-shorter-code` | Translated code does its routine steps in fewer instructions: the check at the start of each piece, the search for the next piece after a jump, the address check of each memory access, and the step to the next instruction. *Before* is with patches 0001 to 0014. | Run a JavaScript program 24 times at once | 1.5 s | 1.1 s |
| `0016-flags` | QEMU worked out the four condition flags of the processor after every comparison, and tested them again for the branch that follows. It now keeps what was compared, and works the flags out only where something reads them: a comparison and its branch are one comparison and one branch of your PC. *Before* is with patches 0001 to 0015. | Unpack 24 archives at once | 14 s | 12 s |
| `0017-halted-processors` | A processor of macOS with nothing to do sleeps, and Windows took up to half a millisecond to wake it. It now watches for new work for a moment before it sleeps, and wakes by itself for a timer that is due within 2 ms. It does so only where it has a processor core of its own. *Before* is with patches 0001 to 0016. | How late a sleep of a tenth of a millisecond ends | 0.48 ms | 0.03 ms |
| `0018-corrections` | Fixes. In a shared folder, a program no longer loses the folder it works in a second after something in it changed ("No such file or directory"); links that Windows made read and delete as links; names with accents delete and rename in either spelling; and a link made in macOS can no longer lead Windows out of the shared folder. The smart card reader also speaks the T=1 protocol, which most security keys use, and has macOS wait while a card takes long over a command. Programs with memory pages of 4 KB reach the right memory. VMs that a service starts and VMs on the desktop no longer take the same processor cores. QEMU gives back what each connection to it took: every `vmacmctl exec` left ten handles of Windows open. Translated code that goes out of use while another processor runs it leaves in a way processors guarantee, and a fault in translated code is described in the VM's log. | | | |
| `0019-viewer-size` | A program that shows a VM's screen through QEMU's own display server can ask for another size and scale, and macOS's display takes them: the viewer of `vmacmctl launch-app` gives a VM with no window the size and the scale of the PC's screen. That server carries a screen of up to 8192 by 4320 pixels, where it cut one off at 5120 by 2160. | | | |
| `0020-kept-code` | QEMU keeps the code it translated in a file of the VM, and takes it from there when the VM starts again or macOS reads the same program into its memory again: it translates nothing twice. For that, translated code no longer holds addresses that change with each start of QEMU. Before QEMU takes a piece from the file, it compares macOS's code byte for byte and checks the piece's checksum, and it translates one piece in 2048 anew to compare the two. *Before* is with patches 0001 to 0019. | Run a JavaScript program for the first time after a start of the VM | 0.68 s | 0.55 s |
| `0021-runs-of-accesses` | A function saves and restores its registers with rows of memory accesses through one register, and each access had an address check of eight instructions. The first access now checks for the whole row, and each one is a single instruction of your PC. *Before* is with patches 0001 to 0020. | Start 3000 small programs | 5.4 s | 4.2 s |
| `0022-jump-cache-pages` | When macOS maps one memory page anew, QEMU forgets the jump targets in that page alone. It used to forget those of every 128th page with it, and looked each of them up again. | | | |
| `0023-vector-arithmetic-inline` | Translated code computes with vectors of floating-point numbers itself: additions, multiplications and multiply-adds, which machine learning consists of. Before, it called a function of QEMU for each such instruction. A result that could differ from an Apple processor's still takes that way. *Before* is with patches 0001 to 0022. | Find out what a picture shows (machine learning) | 1.9 s | 1.5 s |
| `0024-half-precision` | macOS computes much of its machine learning with numbers of 16 bits, eight to a vector. QEMU computed each number on its own. The vector unit of your PC now computes the eight together, and every result and every status bit is the one QEMU computed before. While macOS's media analysis ran in the background, QEMU spent 63 % of its time on one such instruction. *Before* is with patches 0001 to 0023. | Multiply and add eight numbers of 16 bits | 54 ns | 6.0 ns |
| `0025-flushes-where-needed` | When macOS changes the memory map of a program, every processor of the VM stopped what it ran to forget the addresses concerned, although most of them ran another program. Now the processors that use those addresses stop, and nobody else: 1.3 million stops in a start of macOS, where there were 26.7 million. Starting programs and running many at once gain from it. *Before* is with patches 0001 to 0024. | Start 3000 small programs | 4.9 s | 4.2 s |
| `0026-large-pages` | Your PC's processor remembers where a few thousand pages of memory lie and looks every other one up in Windows' tables. With pages of 4 KB that covers a fraction of what macOS and QEMU use. macOS's memory, QEMU's translated code and its jump tables now lie in pages of 2 MB where your Windows account may lock pages in memory, which `vmacmsrvctl large-pages on` gives it ([Large pages](docs/GUIDE.md#large-pages)). *Before* is the same build without that right. | Build an app of 13 source files | 5.0 s | 4.5 s |
| `0027-release-and-acquire` | Programs keep their threads in step with two instructions that Arm calls Load-Acquire and Store-Release. An Intel or AMD processor keeps the order they ask for by itself in every case but one, and for that one QEMU ran a slow instruction before every Load-Acquire: 1,890 million times in a start of macOS. It now runs after each Store-Release, which programs use an eighth as often. *Before* is with patches 0001 to 0026. | Read a variable that threads share | 4.6 ns | 0.9 ns |
| `0028-disk-thread` | Each request of macOS to its disk waited three times for QEMU's main thread, which also serves the display, the network and USB, and Windows got the requests one after another. The disk now has a thread of its own, which hands Windows the requests as they come and tells macOS itself when one is done. A file that Windows doesn't hold in memory reads at 1,550 MB/s from an NVMe drive, where it read at 660. *Before* is with patches 0001 to 0027. | Read 4 KB from the disk, eight programs at once | 23,900 a second | 51,500 a second |
| `0029-shared-folder-requests` | macOS asks a shared folder for 16 KB at a time and waits for each answer, so a shared folder is as fast as one request goes round. Each request waited twice for QEMU's main thread. Threads of the shared folder's own now take a request to Windows and give macOS the answer. When a program of macOS closes a file it wrote, Windows writes the file to the drive without waiting for the drive to empty its own cache, as a Mac does; a program that asks for that wait gets it as before. *Before* is with patches 0001 to 0028. | Read a large file from a shared folder | 71 MB/s | 109 MB/s |
| `0030-floating-point-inline` | Arithmetic on single floating-point numbers ran through a function of QEMU for every instruction: additions, multiplications, divisions, square roots, roundings, comparisons, and conversions to and from whole numbers. Translated code now computes them with your PC's vector unit, keeps the numbers in its registers from one instruction to the next, and makes a comparison and the branch behind it one comparison and one branch of your PC. A result that could differ from an Apple processor's still takes the old way. *Before* is with patches 0001 to 0029, for this patch and the five after it. | A step of a simulation of nine bodies | 9.5 ms | 3.4 ms |
| `0031-vector-integers-inline` | Pictures, text and compressed data are worked on with vectors of whole numbers. QEMU called a function for the instructions that make numbers half as wide, look bytes up in a table, count bits, and sum up or compare the elements of a vector, and the function took one element after the other. Your PC's vector unit now computes each of them at once. | Look 16 bytes up in a table | 14.8 ns | 1.2 ns |
| `0032-whole-registers-and-zeroing` | A vector register went to and from memory in two halves, and your PC's processor makes the instruction that reads the whole register next wait for both: every loop over an array does that. It now moves in one piece. Zeroing memory, for which macOS has an instruction that clears 64 bytes, and divisions are instructions of your PC instead of calls. | Zero 64 MB of memory | 9.6 ms | 4.5 ms |
| `0033-blocks-by-place` | When a program jumps to code that QEMU has translated but this program has not run yet, QEMU searched its table of all translated code. macOS runs the same code in many programs, so each new program searched for what the processor had run a moment before. Each processor of the VM now remembers the code it ran by its place in memory, whichever program it belongs to. | Searches of the table while 3000 programs start | 21.9 million | 2.2 million |
| `0034-graphics-interrupt` | When the graphics card had finished a request, macOS heard of it through QEMU's main thread, which had to wake up first. The thread that has the result now tells macOS itself. QEMU also times how long macOS takes to notice, for `vmacmctl graphics-trace` ([Where graphics time goes](docs/GUIDE.md#where-graphics-time-goes)). | A compute pass that an app waits for | 239 µs | 184 µs |
| `0035-runs-at-page-ends` | macOS copies memory with a loop that reads two vector registers at a time, and what it reads comes to the end of a memory page at any byte. QEMU left its translated code there each time, and once a program had copied from one place often enough, the loop took a slower way for every program. QEMU now reads the bytes on both sides of a page's end in one go and stays in its translated code, and gives the fast way up only where it fails many times within a few microseconds. | Copy 4 KB of memory | 282 ns | 193 ns |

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
| `0012-metal-formats-validation-descriptions` | Xcode's Device Hub quit as it showed the screen of an iPhone that it draws in 3D: Metal held the two 8-bit sRGB formats as ones no shader writes on the graphics card, and Metal's image filters end a program that writes to one. An app that Xcode runs with its Metal validation, as it does unless told otherwise, ended at its first drawing. Printing a render pass or a pipeline descriptor in the debugger ended the app. | Metal holds the two formats as the card stores them, and Device Hub shows such an iPhone. Metal's validation runs an app as without it, and checks textures and heaps by the rules the card follows in macOS for Apple silicon. Every Metal object describes itself. |
| `0013-display-corrections` | A picture that macOS showed just as its display woke could stay black, or stay the one from before, until macOS drew again. While the display slept, the window drew a black picture at every refresh. A 75 Hz screen ran macOS's display at 37.5 pictures a second, and a window moved to a screen of another rate kept the rate of the first. | The picture shows at once, a sleeping display draws nothing, a 75 Hz screen runs at 75, and the display follows the screen its window is on. |
| `0014-video-encoding` | macOS encoded H.264 and HEVC on its emulated processor: Reims offered it no encoder on Windows. | The graphics adapter encodes them through Direct3D 12 Video Encode: H.264 in the Constrained Baseline, Main and High profiles, and HEVC in Main and Main 10. Reims tries each with two small pictures as the VM starts and offers macOS what the driver codes; VA-API stands in for a profile Direct3D 12 leaves out. 1920x1080 H.264 runs at 165 pictures a second in place of 10. |
| `0015-display-rest` | A VM with no window refreshed its display 60 times a second, and so did one whose windows Coherence had all hidden: macOS drew a picture for each refresh, for nobody. | The display runs at one refresh a second while nobody looks at it, and at its own rate again within moments of a window or a viewer. A VM can start with its window off the screen, and a program can give its display another size and scale while it runs. |
| `0016-presentation` | Every picture of the VM's window went whole through Windows' desktop compositor, or to another graphics adapter's screen, though a blinking cursor had changed a few pixels. A G-SYNC or FreeSync screen ran at its full rate, whatever macOS drew. macOS's display had the colors of an ordinary screen (sRGB) on every screen. A window nobody could see drew on. | On the whole screen, macOS's pictures go to the screen directly, and a G-SYNC, FreeSync or Adaptive-Sync screen refreshes with each of them. In a window, only the pixels that changed go to Windows, or to the other adapter: 3 to 4 % of them while something small moves, which takes the graphics card a tenth of the work. macOS's display shows Display P3 and HDR where Windows has them on for the screen. A minimized or covered window lets the graphics card rest. |
| `0017-shader-cache` | macOS waited while the graphics driver compiled the shaders of an app's first drawing, up to 0.19 s for one, which windows and animations showed as a stutter. What was kept for the next start was thrown away once it had grown too large. | The shaders of earlier starts are ready 0.2 s after a VM starts, and macOS waits 0.6 ms at most for one. A new graphics driver compiles them anew. |
| `0018-coherence-windows` | Coherence cut each window out of a picture of macOS's whole screen: what lay over it in macOS showed in it, and it had no shadow. | Each window has a picture of its own, with its round corners and its shadow, in the colors of the screen it lies on. Windows of Windows fit between macOS's. |
| `0019-ray-tracing` | Metal's ray tracing was closed to macOS's apps. | It runs on the graphics card's ray tracing units: 11.3 billion rays a second through a million triangles on a GeForce RTX 4080 SUPER. |
| `0020-video-av1` | AV1 videos showed wrong pictures at 1920x1080 and 3840x2160. Each decoded picture went from the graphics card to the PC's memory and back. macOS has no AV1 encoder. | AV1 plays right, film grain included. A picture stays in the graphics card's memory from the decoder to the screen, and from macOS's drawing to the encoder: 3840x2160 HEVC with 10 bits plays 2.5 times as fast. A card with an AV1 encoder gives macOS one. |
| `0021-mesh-shaders` | An app that asked for a mesh shader got an error. | Object and mesh shaders draw on graphics cards that have them. |
| `0022-shader-validation` | An app that Xcode ran with **Shader Validation** drew nothing: that tool reads tables that only shaders for Apple's own graphics chips have. | It works. A shader that reads or writes past a buffer's end, or through a wrong pointer, goes on without harm, and Xcode shows the line. |
| `0023-disk-thread` | A macOS VM's disk shared QEMU's main thread with the display, the network and USB. A linked clone or a snapshot kept the table of where its data lies for 256 GB of its disk, and read the rest of it again and again on a larger disk. | The disk has a thread of its own, which QEMU's patch `0028-disk-thread` builds on, and the table covers the whole disk, up to the 4,096 GB that vMac-M makes. |
| `0024-request-trace` | Where the time of macOS's drawing went could only be read from Reims' log, and only where the log was asked for before the VM started. | `vmacmctl graphics-trace` times the graphics requests of a running VM: from macOS to QEMU, to Reims, to the GPU and back, with the frames shown and the shaders made meanwhile. |

### metal2vulkan, the translator of Metal's shaders

Reims translates Metal's shaders to Vulkan's with metal2vulkan. The changes are in `patches\metal2vulkan`, and each belongs to one of Reims' patches above.

| Patch | What it adds |
|---|---|
| `0001-external-drawables` | Pictures that Windows' DXGI shows, and which pixels of a picture a drawing reached |
| `0002-pipeline-cache` | Compiled shaders that stay from one start to the next, also as the graphics driver changes or the store is full |
| `0003-ray-tracing` | Metal's ray tracing over Vulkan's ray queries: triangles, boxes, curves, motion, and functions that decide about a hit |
| `0004-direct3d-11-planes` | Word of each video picture that Direct3D shares, at the moment Windows needs it |
| `0005-mesh-shaders` | Object and mesh shaders as Vulkan's task and mesh shaders |
| `0006-shader-validation` | The checks of Metal's Shader Validation, built into each shader that asks for them |

### Ambrosia, the firmware that starts macOS

The changes are in `patches\ambrosia`. vMac-M builds Ambrosia from its source code, and `reims-ctl` runs only that image.

| Change | Test | Before | Now |
|---|---|---:|---:|
| macOS's kernel calls the firmware at each switch between programs, for its signed pointers. Ambrosia answers these calls in the kernel's own code. QEMU's patch 0014 makes each such call cheap where a firmware leaves them in, so the time the test takes stays within its spread. | Calls of the firmware while 400 small programs start one after another | 55,600 a second | None |
| Ambrosia's own LZFSE decoder unpacks the kernel straight to where it runs. | Unpack macOS's kernel | 1.16 s | 0.43 s |
| It reads the kernel's symbols once, for every name it looks up. | Prepare the graphics driver for the kernel | 0.73 s | under 0.1 s |
| All of the above | From QEMU's start to macOS's kernel | 3.0 s | 1.4 s |

### macOS

Setup and `Install.cmd` change these settings before you start macOS for the first time, and put vMac-M's tools into macOS: its agent, which shares the clipboard and the windows, a service that mounts the shared folders, and the relay through which macOS's programs reach Docker. macOS lists them in System Settings > General > Login Items & Extensions as **vMac-M Agent**, **vMac-M Shared Folders** and **vMac-M Docker**.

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
| Setup or `Install.cmd` says the graphics card can't draw macOS | Install the newest driver from NVIDIA, AMD or Intel. |
| The installation or the download stops | Run Setup or `Install.cmd` again. |
| macOS doesn't start | Close other programs, because macOS needs all of its memory at once. `vmacmsrvctl info` and the log (**Help > Open the log** in the Control Center) show what went wrong. |
| macOS is slow after the installation | Give it 15 minutes. It indexes its files and prepares its programs the first time. |
| Your PC is slow while macOS runs | Give macOS fewer processors: `vmacmctl set macos --cpus 6` |
| Coherence shows no window titles, or can't close windows | Switch **vMac-M Agent** on in macOS's System Settings > Privacy & Security > Device Control and Data Access (Accessibility before macOS 27). An entry **vmac-agent** there comes from an earlier build of vMac-M's tools: remove it with **-**. |
| Copy and paste or Coherence don't work | Check that vMac-M runs in the notification area, and that you signed in to macOS: after a start, macOS waits at its login window. |
| `docker` says "Error response from daemon: Docker Desktop does not run on Windows" | Start Docker Desktop. |
| `docker` says "vMac-M does not share Docker with this VM now" | Turn on Docker in the VM's **Settings > Sharing**, and keep vMac-M running. |
| A USB device or a drive doesn't go to macOS: "Programs of Windows have files open" | Close the files on that drive in Windows, then connect it or start the VM again. |
| `vmacmctl exec` does nothing in a script or CI step | The script's own input stays open, and `exec` waits for it to end: add `-n`. |
| `vmacmctl` is not found | Open a new terminal. Setup and `Install.cmd` put it on the PATH of new ones. |
| `vmacmctl` is not found in a shell of WSL | Run `vmacmsrvctl wsl install` on Windows. |
| In WSL, `vmacmctl` says "there is no /mnt/c/.../vmacmctl.exe" | vMac-M's folder moved, or the distribution does not mount its drive. Run `vmacmsrvctl wsl install` on Windows again. |
| A file dropped on a Mac app doesn't arrive, and vMac-M says macOS did not let vMac-M Agent read the files | In macOS, open System Settings > Privacy & Security > Files & Folders and switch **Network Volumes** on for **vMac-M Agent**. macOS asks for this once, at the first drop. |
| A file dragged out of macOS doesn't arrive | Where macOS asked whether vMac-M Agent may access your Desktop, Documents or Downloads folder and you chose **Don't Allow**, switch the folder on in the same place. |
| macOS's notifications show as notes of vMac-M's icon, not in the notification center | Windows lists a program's notifications once the program is set up: run Setup, or `vmacmsrvctl setup`. A portable installation leaves that out. |
| **Open with** doesn't list a Mac app you added | Windows refreshes the list at the next right-click; where it stays out, choose **Choose another app**, which lists every program. `vmacmctl open-with macos` shows what is added. |
| You don't know what is wrong | **Help > Check this installation** in the Control Center, or `vmacmsrvctl check` |
| Tab doesn't complete `vmacmctl` in Windows PowerShell | Windows PowerShell runs no scripts until you allow them: `Set-ExecutionPolicy RemoteSigned CurrentUser`. PowerShell 7 completes it as it is. |
| macOS stands still and the drive is full | Free some space, then run `vmacmctl resume macos`. |
| The iPhone doesn't show up in Xcode | Unlock it, and look for it in the VM's **USB devices**: it shows **macOS in this VM** while macOS has it. Where it shows **Windows**, connect it. Where Windows has it without its drivers for macOS after an update of Windows or iOS, connecting it sets it up again. |
| `adb devices` in macOS lists no phone | Look for the phone in the VM's **USB devices**: it shows **macOS in this VM** while macOS has it. On the phone, turn on **USB debugging** and allow it for this Mac. After `adb reconnect`, run `adb kill-server`: adb leaves a phone out of its list until then. |
| The first debug session with an iPhone takes minutes to start | The debugger needs the symbols of the iPhone's system. Xcode copies them once for each version of iOS, and says so in its Devices window; let that finish. A debugger without the copy reads every system library from the iPhone as it attaches, which took 6.5 minutes here. |
| An app that Xcode runs with **Shader Validation** is slow | Each access of a shader is checked then. Turn it off again in **Product > Scheme > Edit Scheme > Run > Diagnostics** once you have found the fault. |
| A VM ends by itself, now and then, and its log has a line `fault ... in generated code` | Test the PC's memory, for example with Windows Memory Diagnostic or MemTest86 over a night. Memory that runs faster than the processor's maker allows, with XMP or EXPO turned on in the BIOS, can change a bit once in hours. macOS's translated code takes gigabytes and runs all the time, so it notices first. Turn XMP or EXPO off, or choose a lower speed. |
| You want to report a problem | `.\vMac report` packs the logs into a ZIP file in your Downloads folder. |

## A newer macOS, or removing it

macOS can't update itself in a VM on a PC. Set up the newest one next to the old one, and copy your files over:

1. Run `.\Install.cmd new -Macos latest`, or `Setup.exe /name new /ipsw latest`. It sets up a second macOS with the name `new`.
2. Go through its setup, then show it the disk of the old one: `.\vMac disk new macos`
3. Copy your files in Finder.
4. Delete the old one when you no longer need it: `vmacmctl delete macos`

vMac-M was tested with macOS 27.2.1. Another version may need changes.

To remove vMac-M, choose **vMac-M** under **Settings > Apps > Installed apps** in Windows, or run `Setup.exe /uninstall` in vMac-M's folder. Setup lists what it is about to do: turn the developer tools off, remove the Windows service where you installed it (Windows asks for administrator rights), take vMac-M out of the Start menu, the PATH and the start at sign-in, quit vMac-M, and delete its programs. It deletes your VMs and the downloads of macOS only if you check that, and shows how much room they take. Backups stay in your user folder under `vMac-M Backups`. `Setup.exe /uninstall /quiet` does the same without a window; `/delete-vms` deletes the VMs with it.

By hand: delete your VMs (`vmacmctl delete NAME`), run `vmacmsrvctl service uninstall` as administrator where you installed the service, run `vmacmsrvctl setup --remove`, quit vMac-M in the notification area, and delete its folder. If there is a file `data.txt` in it, delete the folder that it names too.

## Files

| File | Purpose |
|---|---|
| `Setup.exe` | Installs, updates and removes vMac-M in a window, or without one: `Setup.exe /?` |
| `Install.cmd` | Installs vMac-M and macOS, and updates them, in a console window |
| `vMac.cmd` | Starts macOS, as in earlier versions. `vMac help` lists what else it does. |
| `dist` | The finished programs: `programs.zip` (QEMU, Reims, Ambrosia) and `tools.zip` (vMac-M's programs for Windows, its extensions of Visual Studio and Visual Studio Code, its plugin for JetBrains IDEs, its PowerShell module and its tools for macOS) |
| [`docs\GUIDE.md`](docs/GUIDE.md) | Each feature in detail |
| [`docs\CLI.md`](docs/CLI.md) | The commands of `vmacmctl` and `vmacmsrvctl` |
| [`docs\CI.md`](docs/CI.md) | Build agents and CI: jobs in one-time VMs, runners, signing, templates from a vmacfile, the control plane |
| [`docs\VISUAL-STUDIO.md`](docs/VISUAL-STUDIO.md) | Swift and Objective-C projects in Visual Studio |
| [`docs\VISUAL-STUDIO-CODE.md`](docs/VISUAL-STUDIO-CODE.md) | The same in Visual Studio Code |
| [`docs\JETBRAINS.md`](docs/JETBRAINS.md) | The same in Rider, IntelliJ IDEA, Android Studio and the other JetBrains IDEs |
| [`docs\BUILDING.md`](docs/BUILDING.md) | How to build the programs from their source code, and how to set up macOS by hand |
| `build` | Builds the programs |
| `patches` | The changes to QEMU, Reims, metal2vulkan and Ambrosia |
| `tools` | The source code of vMac-M's programs for Windows: the Control Center, Setup, `vmacmctl`, `vmacmsrvctl`, the service, the PowerShell module, the extensions of Visual Studio and Visual Studio Code with their MSBuild files, and the plugin for JetBrains IDEs |
| `guest` | The source code of vMac-M's tools for macOS |
| `scripts` | What the files above run |
| `macos` | Scripts that run in macOS |
| `data` | macOS itself, once you installed it |

## License

vMac-M is free software under the [GNU General Public License](LICENSE), version 2 or later. [THIRD-PARTY.md](THIRD-PARTY.md) lists the software it uses.

Apple's license allows macOS only on Apple hardware. vMac-M contains no part of macOS.
