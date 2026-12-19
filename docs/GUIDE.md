# vMac-M guide

Each feature of vMac-M in detail. [README.md](../README.md) has the overview and the installation, [CLI.md](CLI.md) the commands of `vmacmctl` and `vmacmsrvctl`, the PowerShell module and the commands in WSL, and [CI.md](CI.md) vMac-M as a build runner: jobs in one-time VMs, runners for GitHub Actions and GitLab, templates from a file, and the control plane. The editors have guides of their own: [Visual Studio](VISUAL-STUDIO.md), [Visual Studio Code](VISUAL-STUDIO-CODE.md) and the [JetBrains IDEs](JETBRAINS.md).

- [The Control Center](#the-control-center)
- [Views: window, Coherence, no window](#views-window-coherence-no-window)
- [Coherence](#coherence)
- [Shortcuts of Windows in macOS](#shortcuts-of-windows-in-macos)
- [Drag and drop](#drag-and-drop)
- [Notifications](#notifications)
- [Mac apps in Windows' Open with](#mac-apps-in-windows-open-with)
- [Files of macOS in Windows' programs](#files-of-macos-in-windows-programs)
- [Clipboard](#clipboard)
- [Shared folders](#shared-folders)
- [Copying files, and pictures of the screen](#copying-files-and-pictures-of-the-screen)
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
- [Video and the graphics adapter](#video-and-the-graphics-adapter)
- [Where graphics time goes](#where-graphics-time-goes)
- [Disk cleanup](#disk-cleanup)
- [Free memory](#free-memory)
- [Media download and conversion](#media-download-and-conversion)
- [No window: build agents and the service](#no-window-build-agents-and-the-service)
- [VMs inside macOS](#vms-inside-macos)
- [Checking the installation](#checking-the-installation)
- [vMac-M's tools in macOS](#vmac-ms-tools-in-macos)
- [Where vMac-M keeps what](#where-vmac-m-keeps-what)

## The Control Center

**vMac-M** in the Start menu opens the Control Center. vMac-M stays in the notification area of the taskbar when you close it; its icon opens the Control Center again, and its menu starts and stops your VMs.

The Control Center shows each VM as a tile with its icon, its state and its hardware, grouped by the groups you give them, then the templates and the archived VMs. Double-click a VM to start it or to bring it to the front. Right-click it, or open the **VM** menu, for everything you can do with it. The search box finds VMs by name, group and description.

<p align="center"><img src="images/vm-menu.png" width="640" alt="The Control Center's VM menu: show, full screen, Coherence, shut down, restart, pause, reset, turn off, open a file in macOS, save a picture of the screen, permissions, tools, settings, snapshots, USB devices, clone, back up, archive, folder, delete"></p>

| Menu | |
|---|---|
| File | A new VM, a VM from a backup, closing the window, quitting vMac-M |
| VM | What the right-click menu of the selected VM has |
| Tools | Disk cleanup, free memory, media download and conversion |
| Settings | vMac-M at sign-in, macOS's menu bar in Coherence, the backup folder, the Windows service, `vmacmctl` in terminals |
| Help | This guide, the check of the installation, the log, the data folder |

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

**Full screen.** **Ctrl+Alt+Enter** makes macOS's window cover the screen it is on, and brings it back. The same is in the window's menu (right-click its title bar) and in the VM's menu of the Control Center; `vmacmctl window VM --full-screen on` does it from a command. **Settings > General > Full screen** opens the window so at each start. With nothing of Windows over it, the window's pictures go to the screen without Windows' desktop in between, which shortens the way from a key or a click to what you see.

**G-SYNC, FreeSync and Adaptive-Sync.** Where the screen can wait for a picture, macOS in full screen uses it: the screen shows each picture as macOS finishes it, in place of at its next fixed refresh, so 75 pictures a second run as evenly on a 240 Hz screen as 60 or 120. From the first time on, System Settings > Displays in macOS offers a variable rate beside the fixed ones: with it, full-screen games and video apps choose a rate of their own. For G-SYNC, turn it on for windowed and full-screen mode in NVIDIA's app or control panel. While macOS shows in a window, the screen keeps its own rate on most PCs, as Windows' desktop draws all windows at one. **Settings > Hardware > Variable refresh**, or `vmacmctl set VM --variable-refresh off`, turns it off; a range such as `48-144` names the rates of a screen that Windows does not tell them of.

**Colors and HDR.** macOS draws in Display P3 on most Macs, which holds more colors than sRGB. On a screen whose colors Windows manages (**Use HDR** or **Automatically manage color for apps** in Windows' Settings > System > Display), macOS's display is a Display P3 one and its colors reach the screen whole. With **Use HDR** on, macOS's display is an HDR one too: photos, videos and apps draw brighter than white, and white is as bright as Windows' own (**SDR content brightness** in Windows' settings). macOS draws for a screen five times as bright as white. Where yours gives less, vMac-M fits the brightest parts to it, so that nothing is cut off. HDR can be switched on and off while macOS runs. Elsewhere the display stays sRGB, as the screen shows every picture as sRGB. **Settings > Hardware > Colors**, or `vmacmctl set VM --display-colors p3`, gives a wide color screen that Windows does not manage the same colors. In Coherence, each window of macOS shows in the colors of the screen it is on. Pictures you take of macOS's screen are sRGB in any case.

<p align="center"><img src="images/settings-hardware.png" width="520" alt="The Hardware tab of a VM's settings: processors, memory, large pages, translated code, displays, window size, pictures a second and the display at rest; variable refresh, colors, the graphics adapter and SSH from Windows follow below"></p>

**Shaders.** Each Metal shader of macOS and its apps is translated and compiled for your graphics adapter the first time it draws. vMac-M keeps the results in `cache\graphics` of its data folder and has those of earlier starts ready in the background as a VM starts, so that windows and animations do not wait for them a second time. A new graphics driver compiles them anew.

**While you look elsewhere.** A window of macOS that nobody can see (minimized, covered by other windows, or the PC locked) rests at one picture a second after ten seconds, so the graphics adapter idles with it; a minimized one also gives back its buffers. Both are there again the moment it shows.

## Coherence

In Coherence the VM's window stays, hidden from the screen and as large as the screen it was on, and macOS draws on in it. vMac-M shows each window of macOS in a window of Windows of the same size and place, with a live picture of it, and passes the mouse and the keyboard on to macOS.

<p align="center"><img src="images/coherence.jpg" width="900" alt="Finder and Terminal of macOS on the Windows desktop, with their taskbar buttons and macOS's menu bar"></p>

- Each macOS window has its own button on the taskbar, with its app's icon. The buttons of one app group together, as Windows groups its own apps.
- **Pin to taskbar** on such a button pins the macOS app. The pinned button opens the app, and starts the VM in Coherence first where it is off.
- Each window has the rounded corners macOS gives it, in macOS's own shape, and macOS's shadow.
- macOS's menu bar shows at the top of the screen while one of its windows is in front. **Settings > Show macOS's menu bar in Coherence** in the Control Center turns it off.
- **Settings > Always show Finder's menu bar in Coherence** keeps the bar on screen all the time, also while no window of macOS is open or in front: Finder's menus, the Apple menu, Spotlight and the Control Center of macOS stay in reach without a Terminal. The bar then takes its row at the top of the screen as the taskbar takes its own at the bottom: Windows' maximized windows end below it. A program of Windows that fills the whole screen, such as a game or a video, covers it.
- Menus, pop-ups and notifications of macOS show above the other windows, where macOS puts them.
- The pointer takes macOS's look over macOS's windows.
- **Close window** on a taskbar button closes the macOS window, as its close button does. Minimizing a Coherence window hides it on Windows; macOS keeps it where it is.
- Snap layouts, **Win+arrow keys** and the window menu's **Move** move and size the macOS window too.
- macOS's own pieces between the windows, such as the handle between two tiled windows, show where macOS puts them, with no taskbar button.

**The keyboard and the mouse.** While a macOS window is in front, every key goes to macOS, as the shortcut the VM's keymap makes of it ([Shortcuts of Windows in macOS](#shortcuts-of-windows-in-macos)). The Windows key is Command. **Alt+Tab** switches between the windows of Windows and macOS alike, **Ctrl+Esc** opens the Start menu, and the volume and media keys stay with Windows. What Windows types without keys, from its emoji panel or an input method, doesn't reach macOS: use macOS's own there, **Control+Command+Space** for emoji and the input sources of System Settings > Keyboard. The wheel and the touchpad scroll as in Windows: Windows turns them as you set it, and vMac-M turns macOS's **Natural scrolling** off once for each account, so that macOS doesn't turn them round again. System Settings > Mouse turns it on where you prefer it.

**Each window whole.** Each macOS window shows from a picture of its own: whole, whatever covers it in macOS, with macOS's round corners, its shadow on the Windows desktop, and what is translucent in it, such as a Terminal window with a clear background. Windows' own windows lie between macOS's windows as between any others. macOS's window server draws the pictures, and they go from macOS's graphics memory to Windows' desktop without leaving the graphics card: a pixel of macOS is a pixel of Windows, unless Windows scales the picture.

macOS draws a window a second time for a picture of its own. So a window that lies open in macOS, with nothing of macOS's over it, takes its pixels from the picture of macOS's whole screen, which has them already: the window you work in is as fast as macOS's own screen. Only the windows behind it have macOS draw them once more, and only when something in them changes. Menus and popovers of macOS 27 are of glass, which mixes with what lies behind it, so they take their pixels from the whole screen too; a popover that another app's window covers in macOS is plain grey meanwhile.

macOS asks for the permission to record the screen for it, for **vMac-M Windows**, a small app of vMac-M's tools with no window and nothing in the Dock: see **Permissions** below. Until you allow it, and with **Show each macOS window from a picture of its own** turned off in the VM's **Settings > Coherence** (or `vmacmctl set VM --window-surfaces off`), vMac-M cuts each window out of the picture of macOS's whole screen: another macOS window that covers a part of it shows in it, and its shadow is Windows'.

**Permissions.** macOS lets vMac-M raise, move and close its windows, and read their titles, only with the permission **Accessibility**. Without it, Coherence shows the windows without titles, and a click on a window that another covers in macOS brings its app to the front first. To allow it: in the Control Center, right-click the running VM and choose **Ask macOS for permissions**. The VM switches to its window and macOS asks: choose **Open System Settings**, switch **vMac-M Agent** on under Device Control and Data Access (Accessibility before macOS 27), confirm with your macOS password, then choose **Coherence** again. vMac-M's agent notices the permission within seconds and starts again with it.

<p align="center"><img src="images/macos-accessibility.png" width="560" alt="macOS's System Settings, Device Control and Data Access: vMac-M Agent switched on"></p>

For each window whole, macOS asks for a second permission, **Screen & System Audio Recording**. **Ask macOS for permissions** asks for it too: choose **Open System Settings**, and switch **vMac-M Windows** on under Screen & System Audio Recording (Screen Recording before macOS 15). vMac-M Windows takes no sound. macOS looks at this permission as a program starts; vMac-M's agent starts vMac-M Windows again every few seconds for a while after you were asked, so Coherence takes the permission up within moments. At its first pictures macOS asks once more whether vMac-M Windows may "bypass the system private window picker": choose **Allow**. macOS repeats this question every 30 days, for every program that takes pictures of windows. vMac-M Windows hands the pictures to the VM's graphics driver and to nothing else: no picture leaves your PC, and none is written to a disk.

The permissions stay through updates of vMac-M's tools: each VM signs its agent and vMac-M Windows with a certificate of its own, made at the first installation, and macOS knows them by it. An entry **vmac-agent** in the list of Accessibility comes from an earlier build of the tools: remove it with **-**.

**What Coherence takes from macOS.** Coherence shows the main display of macOS. The Dock stays hidden: the taskbar takes its place. When macOS restarts or signs out, the VM switches to its window, and back to Coherence once you signed in.

## Shortcuts of Windows in macOS

A Mac's shortcuts use Command where Windows' use Ctrl, and differ in other places too. In Coherence, where macOS's windows sit among Windows' own, a VM's keymap decides what macOS gets for a shortcut. Choose it in the VM's **Settings > Coherence**, or with `vmacmctl set VM --keymap windows|mac`.

| Keymap | |
|---|---|
| Shortcuts of Windows | The default. vMac-M gives macOS the shortcut a Mac has for the same thing. |
| Shortcuts of the Mac | Every key goes to macOS as it is. The Windows key is Command, as with the other keymap. |

With the shortcuts of Windows:

| In Windows | In macOS | |
|---|---|---|
| Ctrl with a letter, a digit or another key that types | Command with that key | Copy, paste, cut, undo, save, find, select all, new, open, print and every other shortcut of this kind, with Shift and Alt too |
| Ctrl+Y | Command+Shift+Z | Redo |
| Alt+F4, Ctrl+F4 | Command+Q, Command+W | Quit the app; close the window or tab |
| F5, F11 | Command+R, Control+Command+F | Reload; full screen |
| Home, End | Command+Left, Command+Right | The ends of the line; with Shift, select to there |
| Ctrl+Home, Ctrl+End | Command+Up, Command+Down | The ends of the text |
| Ctrl+Left, Ctrl+Right | Option+Left, Option+Right | By words; with Shift, select them |
| Ctrl+Backspace, Ctrl+Delete | Option+Backspace, Option+Delete | Delete a word |
| Ctrl+Insert, Shift+Insert, Shift+Delete | Command+C, Command+V, Command+X | Copy, paste, cut |
| Ctrl+click | Command+click | Select one more item |
| Alt+Left, Alt+Right | Command+Left, Command+Right | Back and forward |
| PrintScreen, Alt+PrintScreen | Command+Shift+3, Command+Shift+4 | A picture of the screen, or of a part |
| Ctrl+Shift+Esc | Command+Option+Esc | Force Quit |
| In Finder: F2, Delete, Shift+Delete, Alt+Enter, Alt+Up | Enter, Command+Backspace, Command+Option+Backspace, Command+I, Command+Up | Rename, move to the Trash, delete at once, Get Info, the folder above |

Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+Space stay as they are: macOS uses them itself, for the tabs of a window and its input menu.

**Terminal apps.** In Terminal, iTerm and other terminal apps, Ctrl+C ends a command, so Ctrl with a key goes to macOS as it is. **Ctrl+Shift+C** and **Ctrl+Shift+V** copy and paste, as in Windows Terminal, and Ctrl+Shift+F, T, N and W find, open a tab or a window, and close the tab.

**Rules of your own.** **Shortcuts** under **Settings > Coherence** lists every rule, yours first, and **Add a rule** takes a shortcut of Windows, what macOS gets for it, and the app it holds in: every app, the terminal apps, or one app by its bundle ID. `vmacmctl keymap --add Ctrl+Shift+Z=Cmd+Shift+Z` does the same from a terminal. The first rule that fits a shortcut is taken. Your rules are in `keymap.json` in the data folder and hold for every VM; VMs in Coherence take a change at once.

The right Alt key of a keyboard with AltGr types its characters as before.

## Drag and drop

In Coherence, drag files, folders and text between Windows and macOS's windows.

**From Windows to macOS.** Drag from Explorer, the desktop or a program onto a window of macOS, and let go where the Mac app is to take it: a folder in Finder, a document, a message. macOS's pointer follows the drag, so the app shows what lies under it.

- A file in a folder you share with the VM arrives as that file: what the Mac app saves there is the file of Windows.
- Any other file or folder arrives as a copy. vMac-M brings it to the Mac's own disk first, and a note beside the pointer shows how far a large copy is, with **Cancel**. An app that keeps working on the copy, as an editor does, finds it for a day, and for good once you changed it.
- Text arrives as text.

**From macOS to Windows.** Drag out of a macOS window and on over the Windows desktop, an Explorer window or a program. Windows shows its own drag from there. Let go, and the files come out of macOS; Explorer copies them beside its own work, and a note shows how far a large one is. Move back over a macOS window before you let go, and the drag is macOS's own again. Esc gives it up.

**The first time**, macOS asks whether **vMac-M Agent** may access files on a network volume, because it counts the folders Windows shares as network volumes: choose **Allow**. For files in your Desktop, Documents or Downloads folder of macOS, it asks for that folder too. **Ask macOS for permissions** in the VM's menu asks ahead of time. Where you chose **Don't Allow**, switch **vMac-M Agent** on under System Settings > Privacy & Security > Files & Folders.

Drag and drop needs the **Accessibility** permission that Coherence asks for anyway. The VM's **Settings > Coherence**, or `vmacmctl set VM --drag-and-drop off`, turns it off.

## Notifications

macOS's notifications show in Windows' notification center, under **vMac-M**: the Mac app's name and icon, the notification's title and text, and its buttons, such as **Reply** or **Accept**. A click on the notification opens it in macOS, a click on a button presses that button there, and closing it in Windows closes it in macOS. A notification that macOS takes away leaves Windows too.

| Setting | |
|---|---|
| While in Coherence | The default: in the VM's own window, macOS shows them itself. |
| Always | Also while the VM shows in its window, or runs with none |
| Never | |

Choose it in the VM's **Settings > Coherence**, or with `vmacmctl set VM --notifications coherence|always|off`. Focus assist and the notification settings of Windows hold for them as for any program.

Windows lists a program's notifications under its name once the program is set up, which Setup, `Install.cmd` and `vmacmsrvctl setup` do. In a portable installation they show as notes of vMac-M's icon in the notification area, without buttons.

## Mac apps in Windows' Open with

Windows can offer Mac apps for files, in Explorer's **Open with** menu and in its dialog for the program a kind of file opens with.

1. In the VM's **Settings > Coherence**, under **Mac apps in Windows' "Open with"**, choose **Add**. vMac-M reads the apps of macOS, which takes some seconds the first time and needs the VM running.
2. Choose an app. The line below lists the file name extensions it says it opens; change them as you like. With none, Windows lists the app for every file under **Choose another app**.
3. In Explorer, right-click a file and choose **Open with > TextEdit (macOS)**. Each app shows under its name with the VM's after it, and with its own icon.

The file opens in the Mac app. A VM that is off starts in Coherence first, and the file opens once someone is signed in.

- A file in a folder you share with the VM opens where it lies.
- For any other file, vMac-M keeps a copy that macOS can reach, and carries what the Mac app saves back to the file of Windows within about two seconds. Where the file changed in Windows meanwhile too, it writes over neither: macOS's version goes beside the file, with "(from macOS)" in its name, and vMac-M says so. A folder opens only from a shared folder.
- **Open a file in macOS** in the VM's menu, and `vmacmctl open VM FILE`, open a file in the app macOS has for it; `vmacmctl open VM --app Preview FILE` in the one you name.

<p align="center"><img src="images/settings-open-with.png" width="520" alt="The lower part of the Coherence tab: macOS's files in programs of Windows, and the list of Mac apps in Windows' Open with, each with its Start menu shortcut, with Add, Change files, Start menu shortcut and Remove"></p>

**Start menu.** Each app you add also gets a shortcut in the Start menu, in the folder **vMac-M**, under the same name: **TextEdit (macOS)**. It opens the app alone: the app's windows on the Windows desktop and nothing else of the VM, also where the VM runs with no window ([CI.md](CI.md#one-mac-app-on-the-desktop)). Clear **A shortcut in the Start menu** as you add an app, or choose **Start menu shortcut** in the list, to have none.

`vmacmctl open-with VM --add APP` adds an app from a terminal, `--apps` lists the apps of macOS, and `--remove` takes one out ([CLI.md](CLI.md#open-open-with)). Each app is a small program in `openwith` in the data folder, which hands the file to vMac-M; Windows offers no app of a VM that is archived, deleted or a template.

## Files of macOS in Windows' programs

macOS opens its files in programs of Windows, three ways:

- In Finder, right-click a file and choose **Open With > Open in Windows**. Finder lists the app for documents of the kinds macOS knows: text, pictures, PDF, Office files, audio, video, archives. For any other file, choose **Open With > Other** and pick **Open in Windows**. **Get Info > Open with > Change All** makes Windows the place where a kind of file always opens.
- Drop files on the app **Open in Windows** in the Applications folder, or on its icon in the Dock.
- In Terminal, type `vmac-open FILE...`. With `--choose`, Windows asks which program opens the files.

Windows opens each file with the program it has for its type; where it has none, it asks for one.

- A file in a folder you share with the VM opens where it is, and so does a shared folder itself.
- For any other file, vMac-M's agent puts a copy where Windows can reach it, and carries what the program of Windows saves back to the file in macOS within about two seconds. The file keeps its permissions, its tags and its Finder comment. Where the file changed in macOS meanwhile too, it writes over neither: Windows' version goes beside the file, with "(from Windows)" in its name, vMac-M says so in Windows, and what the program saves after that goes to that version. A copy that nobody opened or changed for three days goes.
- A file macOS has from the internet stays marked as a download in Windows, so Windows' programs treat it with the same care.
- Windows opens documents for macOS, and no programs, scripts, shortcuts or other files that run when they open. vMac-M names the reason in macOS; open such a file in Windows yourself.

The first time a VM asks, vMac-M asks you in Windows whether the VM may open its files there. **Settings > Coherence > macOS opens its files in programs of Windows** holds the answer, and so does `vmacmctl set VM --open-in-windows on|off`. vMac-M's app must run on Windows for this; the VM can be in its window or in Coherence.

The first time, macOS may ask whether **vMac-M Agent** may access files in a folder of yours, such as Documents, and files on a network volume: choose **Allow** for both, as the agent reads the file and writes its copy where Windows shares it.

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
- What a program wrote is on its way to the drive when the program closes the file, as on a Mac. A program that asks macOS to wait until the drive holds its data for good gets that wait.

macOS reads a shared folder at about 110 MB/s and writes it at about 85. A large build is quicker on macOS's own disk.

## Copying files, and pictures of the screen

`vmacmctl copy` copies files and folders between Windows and a running macOS without a shared folder, which suits scripts and build agents. A path of macOS has `mac:` before it:

```powershell
vmacmctl copy macos C:\Build\Assets mac:/Users/Shared/
vmacmctl copy macos mac:~/Library/Logs/DiagnosticReports C:\Reports
```

Copies to macOS belong to the person signed in at the Mac, or to the user `--user` names. Out of macOS, the command reads as macOS's own guest agent does: a person's Desktop, Documents and Downloads folders are closed to it, and a copy from there says so.

`vmacmctl screenshot VM` saves a picture of the VM's screen as QEMU has it, also in Coherence, where the screen is hidden, and for a VM with no window. **Save a picture of its screen** in the VM's menu does the same and shows the file in Explorer.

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

<p align="center"><img src="images/settings-hardware-2.png" width="520" alt="The lower part of the Hardware tab: the display at rest, variable refresh, colors, the graphics adapter, and SSH from Windows"></p>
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

<p align="center"><img src="images/settings-general.png" width="520" alt="The General tab of a VM's settings: name, group, icon, how it starts, full screen, and starting with Windows"></p>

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
| Android phones | With **USB debugging** on, `adb` and Android Studio in macOS work with the phone as on a Mac: shell commands, installing and removing apps, the log, screenshots, forwarded connections, and files at 118 MB/s to the phone and 51 MB/s back in the test. A phone whose driver on Windows does not let go of it, as Samsung's, is set up for macOS at its first connection, which Windows asks administrator rights for, and stays so until you give it back. When adb restarts its server, the phone leaves USB for a second and vMac-M takes it back. |
| Bluetooth adapters | macOS for Apple silicon has no driver for them: the adapter shows on macOS's USB and stays unused. Leave it with Windows. |

Windows can't use a device while macOS has it. A device goes back to Windows as you disconnect it, as the VM stops, and as vMac-M updates its programs; vMac-M gives a running VM its checked devices again after an update. An iPhone or iPad that a VM takes at its start stays set up for macOS in between, and Windows' apps see it again once you give it back.

For a device that does not work in macOS, the environment variable `VMACM_USB_TRACE` names a file that vMac-M writes a line into for each request of macOS to the device and each answer, without the data they carry: set it before `vmacmctl usb-connect`.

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

## Video and the graphics adapter

The PC's graphics adapter draws macOS's screen, and decodes and encodes its video: macOS's own video framework, VideoToolbox, finds a hardware decoder and a hardware encoder, as on a Mac.

| | |
|---|---|
| Decoding | H.264, HEVC and AV1, in 8 and 10 bits, as the adapter decodes them. AV1 with film grain too. |
| Encoding | H.264 in the Constrained Baseline, Main and High profiles; HEVC in Main and Main 10 (10 bits); AV1 in Main, with 8 and 10 bits, where the adapter encodes it (GeForce RTX 40, Radeon RX 7000, Intel Arc and later). Tested up to 3840x2160. |
| The pictures' way | A picture goes from the decoder into macOS's textures, and from macOS's textures into the encoder, within the adapter's memory. The processor does not touch it, and it does not cross the bus. |
| What uses it | Every app that asks VideoToolbox for an encoder. Tested with macOS's `avconvert`, the recordings of Xcode's Simulator (`vmacmctl xcode-simulator record`) and a test program that decodes each picture again and compares it. |
| Adapters | NVIDIA and Intel, tested with a GeForce RTX 4080 SUPER and an Intel UHD Graphics 770. An AMD adapter goes the same way and is not tested. |

As a VM starts, vMac-M's graphics card tries each encoder profile with two small pictures and offers macOS those the driver codes; the VM's log says which (`logs` in the VM's folder, the line with "encoders"). An app that asks for a profile the adapter lacks gets macOS's software encoder, as before. macOS has no AV1 encoder of its own, so without one on the adapter, AV1 encoding is not there at all. Apps write AV1 into QuickTime movies (`.mov`): macOS refuses it in MP4 files.

In macOS on the RTX 4080 SUPER, a test program played AV1 at 181 pictures a second in 3840x2160 and 345 in 1920x1080, each picture taken into a Metal texture and drawn, and encoded 106 and 206.

Eight encoders run at once on an adapter; a ninth gets the software encoder. NVIDIA's driver allows 12 encoder sessions on a PC, counting those of other programs such as a screen recorder.

**Which adapter.** On a PC with a graphics card and a processor with graphics of its own, a VM takes the graphics card. **Settings > Hardware > Graphics adapter**, or `vmacmctl set VM --gpu NAME`, gives it the other one, from the VM's next start; `vmacmsrvctl info` lists the adapters. **Automatic: the one of the window's screen** (`--gpu monitor`) takes the adapter that drives the screen the VM's window opens on, so no picture crosses from one adapter to the other: that suits a laptop with two. The window opens on the screen it was last on. A running VM keeps its adapter: macOS's graphics memory lives on it.

## Where graphics time goes

When macOS draws slowly, `vmacmctl graphics-trace VM` shows what holds its pictures back. It times the graphics requests macOS sends while it runs. Use macOS while the command runs: move a window, scroll, or play what you want to look at.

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

A request passes five moments: macOS hands it over, QEMU has it, Reims has passed it to the graphics adapter, the GPU has finished it, and macOS takes the interrupt that says so. The command prints the four steps between them with their average times and their shares, and names the longest.

| The longest step | Look first at |
|---|---|
| macOS hands a request over -> QEMU has it | How fast macOS's processors run in the VM |
| QEMU has it -> Reims passed it on | The graphics card in QEMU and Reims, and how much a request asks for |
| Reims passed it on -> the GPU finished | Shaders, the work a request asks for, and the graphics adapter and its driver |
| the GPU finished -> macOS takes the interrupt | How the completion is handled, the interrupt, and how macOS schedules its threads |

The lines below the steps tell the rest:

- **Before the hand-over** is the time macOS itself spends on building a request. Where it outweighs the four steps, as in the example, macOS's processors hold a picture back and the graphics adapter does not: give the VM more processors, or close what else keeps the PC's fast cores busy. A faster graphics card changes nothing then.
- **Frames** counts the frames shown, how soon a finished frame is on its way to the screen, and when macOS hears of it. macOS hears of a frame at its screen's next refresh, so that time is half a refresh on average: 8 ms at 60 pictures a second.
- **Shaders** counts the pipelines the adapter's driver made during the trace, and the requests that waited for one. A wait shows as a stutter the first time an app draws something new; later starts take the shaders from the VM's cache.

`--parts` lists every part that was timed, with its count, its average, its usual time, the time 95 % of the requests stayed under, and the longest. `-j` prints everything as JSON for a script, and `Measure-VMacGraphics` returns it as objects in PowerShell. The trace changes nothing in the VM, and costs a few readings of the clock for each request while it runs. A screen that stands still sends no request: the command says so.

## Disk cleanup

**Tools > Disk cleanup** measures first, then deletes what you check. Checked by default is what nothing needs:

| Windows | macOS |
|---|---|
| Disk layers that no snapshot or clone needs: merged into the VM's disk | Caches of apps and of macOS |
| Shared disks that nothing reads through any longer | Logs and crash reports |
| What VMs in rollback mode wrote where they were cut off | Xcode's build data and simulator caches |
| Earlier logs | Time Machine's local snapshots |
| VMs of jobs that were cut off, and what the control plane's jobs left over 30 days ago | |

Unchecked by default: unfinished downloads, downloaded macOS installers, graphics caches, translated code, and the Trash of each user in macOS.

macOS's part reaches the running VMs. What macOS deletes, Windows gets back: macOS tells its disk which parts are free, and the disk's file on Windows shrinks. A shared disk, which linked clones and snapshots read through, keeps its size: only the VM's own disk on top of it shrinks, until the VM's disk merges into it. The list shows **?** for the merge: what it gives back shows once it is done.

<p align="center"><img src="images/disk-cleanup.png" width="560" alt="Disk cleanup: what there is to delete on Windows and in macOS, with sizes"></p>

## Translated code

macOS's programs are code for Apple's processor. QEMU translates each piece into code for your PC's processor before it runs it for the first time: 8 million pieces while macOS starts, and more as each app opens. That is why an app's first opening after a start takes longest.

QEMU keeps what it translated in a file of the VM, `code.tbs` in the VM's folder, and takes it from there the next time: at the VM's next start, and whenever macOS reads the same code into its memory again. On the test PC a start of macOS then spends 11 seconds of processor time on translation, not 40, and the first run of a program after a start takes about a fifth less time; the start itself takes as long as before. QEMU compares macOS's code byte for byte before it takes a piece, checks each piece's checksum, and translates one piece in 2048 anew to compare the two. Where they differ, it drops the file and translates everything itself.

The file grows to 4 GB, and only while its drive keeps 8 GB free; a drive with less than 16 GB free gets no new one. An update of vMac-M, or another processor in the PC, begins the file anew. Code that a program makes as it runs, as a browser does of a website's script, is other code each time and goes into the file all the same: five websites add about 50 MB. When the file is full and a quarter of it is code that macOS no longer runs, QEMU begins a new file at the VM's next start, takes over what is still in use, and deletes the old one, `code.tbs.old`, a start later.

Clones, snapshots, archives and backups leave the file out: each VM builds its own. The VMs of jobs, which go with their jobs, share one file for each template, so that a job starts with what the jobs before it translated.

**Settings > Hardware > Translated code**, or `vmacmctl set VM --keep-code off`, turns it off and deletes the file. **Disk cleanup** deletes the files of the VMs that are shut down where you check **Translated code**: QEMU then translates everything again, once.

## Large pages

Windows keeps memory in pages of 4 KB, and your PC's processor looks up where each page lies. It remembers a few thousand of these lookups; a VM with 16 GB of memory has four million pages, so the processor looks pages up again and again while macOS runs. A large page of 2 MB takes the place of 512 small ones.

QEMU takes large pages for a VM's memory, for the code it translated and for its jump tables where your Windows account has the right "Lock pages in memory". On the test PC, a build of an app of 13 source files then takes 4.4 seconds, not 4.7; a folder is copied and compared in 1.2 seconds, not 1.3; and 3000 small programs start in 4.2 seconds, not 4.6. Compressing files and work in a database take as long as before.

Your account gets the right from `vmacmsrvctl large-pages on`, which asks for administrator rights, or from Windows' Local Security Policy (**Local Policies > User Rights Assignment > Lock pages in memory**). Sign out of Windows and in again afterwards: only sessions that begin after the change have the right. `vmacmsrvctl large-pages` says whether your session has it and how much memory of each running VM lies in large pages; `vmacmsrvctl large-pages off` takes the right away again.

What to know about them:

- Windows gives a VM all of its large pages as it starts and never moves them to the page file. A VM of 16 GB then holds 16 GB of the PC's memory, and 3.75 GB more for translated code, from its start to its end.
- QEMU takes them only while that leaves Windows an eighth of the PC's memory, 4 GB at least. With less free, and where Windows finds no large pages, the VM starts in pages of 4 KB as before, and QEMU's log says so (`data\vms\NAME\logs\qemu.log`).
- A VM's start takes a second or two longer: Windows looks for the pages in that time.
- A VM that vMac-M's service starts runs in Windows' system account, which has the right.

**Settings > Hardware > Large pages**, or `vmacmctl set VM --large-pages off`, keeps one VM out of them. `vmacmctl list VM -i` shows how much of a running VM's memory lies in large pages.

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

vMac-M's Windows service starts the VMs set to **As Windows starts** before anyone signs in, and shuts them down before Windows shuts down. It runs them as the system account in Windows' session 0, with no sound. The graphics driver must offer Vulkan there, as current NVIDIA, AMD and Intel drivers do; where a VM doesn't start from the service, `data\logs\vmac-m.log` says why. `vmacmctl` sees and controls the service's VMs from your own account: `status`, `exec`, `stop`. The vMac-M app leaves the service's VMs to the service, with no Coherence view or clipboard for them, but for one thing: `vmacmctl launch-app VM APP`, and the Start menu shortcut of a Mac app, show that app's windows on your desktop while the VM runs on with no window.

A VM with no window rests its display: macOS draws one picture a second while nobody looks at its screen, and the processors and the graphics adapter are free for the work in macOS. **Settings > Hardware > Display at rest**, or `vmacmctl set VM --display-rest off`, keeps the display at its rate, for tests that drive a Mac app by its windows.

The service also hosts the runners for GitHub Actions and the control plane. [CI.md](CI.md) has them, with jobs in one-time VMs, signing certificates for one build, and templates built from a file.

## VMs inside macOS

macOS runs on an emulated Apple processor. A real Apple chip lets macOS run VMs of its own with its virtualization, which Docker Desktop for Mac, UTM's virtualization, Parallels and VMware Fusion need. The emulated processor has no such virtualization, and Windows' Hyper-V and its platform for emulators (WHPX) run only Intel and AMD code, not Apple's. So VMs inside macOS can't start.

| Instead of | vMac-M offers |
|---|---|
| Docker Desktop for Mac | [Docker through Docker Desktop on Windows](#docker), in Hyper-V |
| iOS and watchOS Simulators | They need no virtualization: they run, slowly. A real iPhone, connected by USB, is the better choice. |
| UTM | UTM's emulation without virtualization runs, very slowly |

## Checking the installation

**Help > Check this installation** in the Control Center, and `vmacmsrvctl check` in a terminal, look over the PC, vMac-M and each VM, and change nothing:

| It looks at | |
|---|---|
| Windows | Its version, the memory and the processors |
| Programs | QEMU, reims-ctl and vMac-M's tools for macOS |
| Data folder | The free room on its drive |
| Graphics | The graphics adapters VMs can draw with, and which one they take |
| Setup in Windows | The PATH, Tab completion, the PowerShell module, the Start menu, the notifications |
| App, service | Whether they run, and whether a VM set to start as Windows starts has the service |
| Developer tools | Whether they are on, the editors found, and the extensions this vMac-M came with |
| USB devices | usbipd-win |
| Each VM | Its disk, its shared folders, Docker, the Mac apps under Open with; for a running VM, whether macOS answers, vMac-M's tools are current and its agent runs |

Each line says `ok`, `note` for what works and could be better, or `problem`, with what to do under it. **Copy** puts the list on the clipboard, for a report of a problem.

## vMac-M's tools in macOS

vMac-M puts its tools into macOS at the installation, and anew where vMac-M brings newer ones:

| Tool | |
|---|---|
| vMac-M Agent | Runs in the session of the person signed in. Shares the clipboard, tells vMac-M where macOS's windows are for Coherence, passes on macOS's notifications, drops what you drag in from Windows and copies out what you drag to it, sets up the Docker context, and turns Natural scrolling off once for each account. Its log is `~/Library/Logs/vMac-M/agent.log`; the copies of dropped files are in `~/Library/Caches/vMac-M/Drops`. |
| vMac-M Windows | Takes the pictures of macOS's windows, one by one, while the VM is in Coherence, and hands them to the VM's graphics driver. An app, as macOS lets apps alone record the screen; macOS starts it as the agent asks for it, and it ends with Coherence. |
| vMac-M Shared Folders | Mounts the shared folders, and starts the agent where macOS puts its start off. Its log is `/Library/Logs/vMac-M-shares.log`. |
| vMac-M Docker | Passes the connections of the socket `/var/run/vmac-m-docker.sock` on to vMac-M's Docker bridge on Windows. macOS starts it for each connection. Its log is `/Library/Logs/vMac-M-docker.log`. |
| vmac-xcode | With the developer tools: builds, runs and debugs for Visual Studio, Visual Studio Code, the JetBrains IDEs and `vmacmctl xcode-...`. Its log is `/var/log/vmac-xcode.log`. |
| vmac-open, Open in Windows | `/usr/local/bin/vmac-open` and the app **Open in Windows** in Applications hand files of macOS to programs of Windows ([Files of macOS in Windows' programs](#files-of-macos-in-windows-programs)). |

They live in `/Library/Application Support/vMac-M`, and System Settings > General > Login Items & Extensions lists the first three. vMac-M talks to them through a serial line of the VM, and to macOS itself through macOS's own guest agent. The agent carries a signature of its own VM's certificate, which macOS keeps its permissions by.

<p align="center"><img src="images/macos-login-items.png" width="560" alt="macOS's Login Items: vMac-M Agent, vMac-M Docker and vMac-M Shared Folders under background activity"></p>

## Where vMac-M keeps what

In the data folder: `data` in vMac-M's folder, or the folder that `data.txt` names.

| Folder | |
|---|---|
| `vms` | A folder for each VM: its disk, its settings (`vm.toml` for QEMU, `vmac.json` for vMac-M), its logs, its [translated code](#translated-code) (`code.tbs`), and `transfer`, which drag and drop, `vmacmctl copy`, the files of Windows open in Mac apps and the files of macOS open in programs of Windows pass through. It empties at each start of the VM, but for the copies programs of Windows have open, which go three days after their last use. |
| `templates` | The templates, as the VMs |
| `bases` | Shared disks of linked clones and snapshots, and in `code` the translated code of jobs |
| `archives` | Archived VMs |
| `programs` | QEMU, Reims, reims-ctl |
| `bin` | vMac-M's programs for Windows, its PowerShell module, the extensions for the editors, and its tools for macOS |
| `openwith` | The programs of the Mac apps Windows offers under **Open with**, a folder for each VM |
| `keymap.json` | Your own rules for the shortcuts of Windows in macOS, once you made one |
| `media` | yt-dlp and FFmpeg, once downloaded |
| `logs` | `vmac-m.log`: what vMac-M's programs did; `jobs`: what each job of the control plane printed |
| `jobs` | The artifacts and results of the control plane's jobs that name no folder of their own |
| `config` | `runners.json`: the runners, each with its token encrypted by Windows for this PC; `api.json`: the control plane's settings and token |
| `installers`, `downloads`, `cache` | Downloads of macOS, and caches |
