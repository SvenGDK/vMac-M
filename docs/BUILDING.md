# Building vMac-M

`Install.cmd` uses the finished programs in the `dist` folder. Build them yourself if you want to change something.

The commands below take `D:\VM` for the folder of vMac-M. Put in yours.

- [With one file](#with-one-file)
- [What it builds](#what-it-builds)
- [By hand](#by-hand)
- [Set up macOS by hand](#set-up-macos-by-hand)
- [Change something](#change-something)

## With one file

Double-click `build\Build.cmd`. It needs 11 GB of free space and takes about 15 minutes on an Intel Core i9-13900K with an SSD.

The compilers and everything else go into the folder `vmac-build` on the same drive. Delete that folder when you're done. The programs land in `dist`, and the next `Install.cmd` installs them.

To build in another folder, name it. Its path can't have spaces:

```powershell
build\Build.cmd -Folder C:\vmac-build
```

To keep the build's messages in a file, for a build server or a report, redirect them. `< nul` skips the key press that `Build.cmd` waits for at its end:

```powershell
cmd /c "build\Build.cmd > build.log 2>&1 < nul"
```

Run it again after you changed something. It builds only what changed. After a change to vMac-M's programs for Windows or its tools for macOS alone, `build\Build.cmd -Tools` builds them and `dist\tools.zip` in seconds, with the compilers of the last whole build. From an empty folder, the whole build took 12 minutes on the PC of [How fast it is](../README.md#how-fast-it-is), with a fast internet connection for its downloads.

## What it builds

| Program | Source code | Changes | In |
|---|---|---|---|
| QEMU 11.1.90, which runs macOS; `qemu-img`, which copies and converts disk images; `qemu-storage-daemon`, which serves drives of the PC to VMs | [qemu-reims-vgpu](https://github.com/steelbrain/qemu-reims-vgpu), commit `445170b5c6f8` | `patches\qemu` | `dist\programs.zip` |
| Reims, the graphics card that QEMU gives macOS | [reims-vgpu](https://github.com/steelbrain/reims-vgpu), commit `fdc1ecbbb56d` | `patches\reims` | `dist\programs.zip` |
| metal2vulkan, a part of Reims: it translates Metal's shaders for the graphics card and draws with them | [metal2vulkan](https://github.com/steelbrain/metal2vulkan), commit `14c37cc76d97` | `patches\metal2vulkan` | `dist\programs.zip` |
| `reims-ctl` and `reims-restore`, which install and start macOS | the same | `patches\reims` | `dist\programs.zip` |
| Ambrosia 0.1.3+vmac-m.1, the firmware that starts macOS | [ambrosia](https://github.com/steelbrain/ambrosia), commit `1b924d95f077` (release 0.1.3) | `patches\ambrosia` | `dist\programs.zip` |
| vMac-M's tools for macOS: its agent (`vmac-agent`, in macOS **vMac-M Agent**), the app that takes the pictures of macOS's windows (`vmac-windows`, **vMac-M Windows**), Docker's relay (`vmac-docker`, **vMac-M Docker**), the build service of the developer tools (`vmac-xcode`), and the command `vmac-open` with the script of the app **Open in Windows** | `guest` | | `dist\tools.zip` |
| vMac-M's programs for Windows: `vMac-M.exe` (the Control Center, Coherence, the clipboard), `vmacmctl.exe`, `vmacmsrvctl.exe`, `vMacService.exe`, and `MacApp.exe`, which each Mac app under **Open with** gets a copy of | `tools` | | `dist\tools.zip` |
| The PowerShell module `vMacM` | `tools\PowerShell\vMacM` | | `dist\tools.zip` |
| The extensions for Visual Studio and Visual Studio Code, and the plugin for JetBrains IDEs | `tools\vMac-M.VisualStudio`, `tools\vMac-M.VSCode`, `tools\vMac-M.JetBrains` | | `dist\tools.zip` |
| Setup | `tools\vMac-M.Setup` | | `Setup.exe` beside `Install.cmd`, and `dist\vMac-M-Setup.exe`, the single download: Setup with vMac-M's files appended |

The drivers for macOS come finished, in the source code of Reims. Building them needs a Mac with Xcode: `make -C guest prebuilt-arm64e`

Ambrosia is built for the bare arm64 machine with the Rust toolchain its `rust-toolchain.toml` pins. `reims-ctl` runs only the image the same build made: the build gives it the image's version and SHA-256 as it compiles it, and puts the image beside it as `ambrosia-0.1.3+vmac-m.1.bin`.

The compilers are the exact versions in `build\packages.txt`. MSYS2 removes old versions after a year or two, and the build takes the current ones then.

The agent for macOS is Objective-C, Docker's relay and the build service plain C. The build's clang compiles them for macOS on Windows, without a Mac and without Apple's SDK: `guest\sdk.h` declares what the agent uses of macOS, and `guest\build.sh` writes stubs that tell the linker which of macOS's libraries hold it. The linker signs them, as macOS requires of programs for Apple silicon. In macOS, vMac-M signs the agent again with a certificate of the VM's own, which it makes at the first installation: macOS keeps the agent's permissions (Accessibility) by that signature, through every update.

vMac-M's programs for Windows are C# for the .NET Framework 4.8, which Windows 10 and 11 bring. The build downloads the .NET SDK 10.0.404 into its folder to compile them, and the reference assemblies of the .NET Framework from NuGet: they need no Visual Studio.

The extension of Visual Studio (`tools\vMac-M.VisualStudio`) is a VSIX, which only Visual Studio's own MSBuild builds. Where Visual Studio 2022 (17.14 or later) or 2026 is installed, the build finds its MSBuild and puts `vMac-M.vsix` into `tools.zip`; elsewhere `tools.zip` has no extension, and says so. The VSIX holds the extension, its test adapter (`tools\VMacM.TestAdapter`), the project and item templates, and the grammars of Swift and Objective-C. Two small assemblies in `tools\Refs` carry the names of Visual Studio's template wizard and Test Explorer interfaces at an old version, which every Visual Studio redirects to its own, so that one VSIX serves Visual Studio 2022 and 2026; they are compiled against and never shipped. `tools\MSBuild` holds the MSBuild files of projects of the Mac, which `tools.zip` carries as well.

The extension of Visual Studio Code (`tools\vMac-M.VSCode`) is TypeScript. The build downloads Node.js 26.15.0 into its folder (41 MB), gets the packages that `package-lock.json` names from npm, bundles the extension with its one library, vscode-languageclient, into one file, and puts `vmac-m-vscode.vsix` (137 KB) into `tools.zip`.

The plugin for JetBrains IDEs (`tools\vMac-M.JetBrains`) is Kotlin for the IntelliJ Platform, which Gradle 9.9.3 builds through its wrapper. The build downloads a JDK (Temurin 25.0.5.1) for Gradle, and Gradle downloads itself, the Kotlin compiler and IntelliJ IDEA 2026.3.1, which the plugin compiles against: 2 GB of downloads and 7 GB of the build folder. `vMac-M.JetBrains.zip` goes into `tools.zip`. In that folder, `gradlew verifyPlugin` checks the plugin against Rider and IntelliJ IDEA.

Setup (`tools\vMac-M.Setup`) is one program without a file beside it. `Setup.exe /pack FOLDER /out FILE` appends vMac-M's files to a copy of itself as a ZIP archive, which makes the single download.

## By hand

These are the steps of `build\build.sh`, to run one at a time.

1. Install [MSYS2](https://www.msys2.org) and open **MSYS2 CLANG64** from the Start menu. Install the compilers in it:

   ```bash
   pacman -Sy --needed git diffutils make unzip mingw-w64-clang-x86_64-{clang,lld,pkgconf,meson,ninja,cmake,python,glib2,pixman,libslirp,libusb,usbredir,gnutls,dtc,zstd,libva,mesa,egl-headers}
   ```

2. Install Rust:

   ```bash
   curl -O https://static.rust-lang.org/rustup/dist/x86_64-pc-windows-gnu/rustup-init.exe
   ./rustup-init.exe -y --profile minimal --default-host x86_64-pc-windows-gnullvm --default-toolchain none
   export PATH="$(cygpath -u "$USERPROFILE")/.cargo/bin:$PATH"
   export RUSTUP_TOOLCHAIN=nightly-2026-11-03-x86_64-pc-windows-gnullvm
   rustup toolchain install --profile minimal $RUSTUP_TOOLCHAIN
   ```

3. Say where vMac-M is, and make a folder for the build. Neither path can have spaces:

   ```bash
   VMAC=/d/VM
   WORK=/d/vmac-build
   mkdir -p $WORK
   ```

4. Get the source code and apply the patches:

   ```bash
   git clone --filter=blob:none https://github.com/steelbrain/reims-vgpu $WORK/reims
   git -C $WORK/reims checkout fdc1ecbbb56d438fa5326d4371f287feddca6b04
   git -C $WORK/reims apply --index $VMAC/patches/reims/*.patch
   git clone --filter=blob:none https://github.com/steelbrain/metal2vulkan $WORK/metal2vulkan
   git -C $WORK/metal2vulkan checkout 14c37cc76d97467b4ab896cd367cb4c080f404f8
   git -C $WORK/metal2vulkan apply --index $VMAC/patches/metal2vulkan/*.patch
   git clone --filter=blob:none https://github.com/steelbrain/qemu-reims-vgpu $WORK/qemu
   git -C $WORK/qemu checkout 445170b5c6f8a75815e6b42a18b4ec5657a71fb2
   git -C $WORK/qemu apply --index $VMAC/patches/qemu/*.patch
   git clone --filter=blob:none https://github.com/steelbrain/ambrosia $WORK/ambrosia
   git -C $WORK/ambrosia checkout 1b924d95f077b6e84f300f40fe1dbd1788772f69
   git -C $WORK/ambrosia apply --index $VMAC/patches/ambrosia/*.patch
   ```

5. Build Reims, Ambrosia, `reims-ctl` and `reims-restore`. `reims-ctl` needs the SHA-256 of Ambrosia's image:

   ```bash
   export CC=clang CXX=clang++ AR=llvm-ar CMAKE_GENERATOR="MSYS Makefiles"
   export CC_x86_64_pc_windows_gnullvm=clang CXX_x86_64_pc_windows_gnullvm=clang++
   export AR_x86_64_pc_windows_gnullvm=llvm-ar CMAKE_GENERATOR_x86_64_pc_windows_gnullvm="MSYS Makefiles"
   cd $WORK/reims
   CARGO_TARGET_DIR=$(cygpath -m $WORK/reims-build) cargo xtask dist --platform vulkan
   rustup toolchain install --profile minimal --component llvm-tools --target aarch64-unknown-none \
     1.99.1-x86_64-pc-windows-gnullvm
   cd $WORK/ambrosia/crates/firmware
   RUSTUP_TOOLCHAIN=1.99.1-x86_64-pc-windows-gnullvm CARGO_TARGET_DIR=$(cygpath -m $WORK/ambrosia-build) \
     cargo build --locked --release
   "$(cygpath -u "$(rustc +1.99.1-x86_64-pc-windows-gnullvm --print sysroot)")"/lib/rustlib/x86_64-pc-windows-gnullvm/bin/llvm-objcopy \
     -O binary $WORK/ambrosia-build/aarch64-unknown-none/release/ambrosia $WORK/ambrosia-build/ambrosia.bin
   export REIMS_CTL_AMBROSIA_VERSION=0.1.3+vmac-m.1
   export REIMS_CTL_AMBROSIA_SHA256=$(sha256sum $WORK/ambrosia-build/ambrosia.bin | cut -d' ' -f1)
   cd $WORK/reims
   for program in reims-ctl reims-restore; do
     CARGO_TARGET_DIR=$(cygpath -m $WORK/tools-build) cargo install --locked --path crates/$program --root $(cygpath -m $WORK/tools)
   done
   ```

6. Build QEMU. The build folder has to be next to the folder `qemu`, or the compiler can't use the profile:

   ```bash
   cp $VMAC/patches/qemu/qemu.profdata $WORK/
   echo 'void qemu_build_not_reached_always(void) { __builtin_trap(); }' | clang -O2 -c -xc -o $WORK/not-reached.o -
   mkdir -p $WORK/qemu-build
   cd $WORK/qemu-build
   PKG_CONFIG_PATH=$WORK/reims-build/dist-vulkan/lib/pkgconfig:$PKG_CONFIG_PATH \
     $WORK/qemu/configure --prefix=/vmac-m --bindir=bin --target-list=aarch64-softmmu --with-pkgversion=vMac-M \
       --disable-sdl --disable-gtk --enable-slirp --enable-libusb --enable-usb-redir --enable-gnutls --enable-reims-vgpu \
       --disable-guest-agent --disable-docs --disable-tests --disable-werror --disable-qom-cast-debug \
       --disable-debug-info --enable-lto -Db_lto_mode=thin \
       --extra-ldflags=$(cygpath -m $WORK/not-reached.o) \
       --extra-cflags="-O3 -fprofile-use=$(cygpath -m $WORK/qemu.profdata) -Wno-profile-instr-unprofiled -Wno-profile-instr-out-of-date -Wno-backend-plugin"
   ninja qemu-system-aarch64.exe qemu-img.exe storage-daemon/qemu-storage-daemon.exe
   ```

7. Build vMac-M's tools for macOS, the agent, Docker's relay and the build service:

   ```bash
   bash $VMAC/guest/build.sh $WORK/guest
   ```

8. Put the programs into one folder, with the libraries they load and the firmware:

   ```bash
   mkdir -p $WORK/programs
   cp qemu-system-aarch64.exe qemu-img.exe storage-daemon/qemu-storage-daemon.exe \
     $WORK/reims-build/dist-vulkan/bin/reims-vgpu-compile.exe $WORK/tools/bin/*.exe $WORK/programs/
   for file in $WORK/programs/*.exe /clang64/bin/{libva,libva_win32,vaon12_drv_video}.dll; do
     echo "x => $file"
     ldd $file
   done | awk '$3 ~ "^/clang64/" { print $3 }' | sort -u | xargs cp -t $WORK/programs
   llvm-strip $WORK/programs/*.exe $WORK/programs/*.dll
   cp $WORK/ambrosia-build/ambrosia.bin $WORK/programs/ambrosia-0.1.3+vmac-m.1.bin
   cp $WORK/qemu/pc-bios/keymaps/en-us $WORK/programs/en-us.keymap
   ```

   `en-us.keymap` is the keymap file QEMU's display server starts with. vMac-M shows a VM that runs with no window through that server (`vmacmctl launch-app`), and puts the file where QEMU looks for it as a VM starts.

`build\package.py` then collects the licenses and makes `dist\programs.zip`.

9. Build vMac-M's programs for Windows, in PowerShell, with the .NET SDK 8 or later:

   ```powershell
   foreach ($p in 'vMac-M', 'vmacmctl', 'vmacmsrvctl', 'vMacService', 'vMac-M.OpenWith', 'vMac-M.Setup') { dotnet build D:\VM\tools\$p\$p.csproj -c Release }
   ```

   They land in `tools\out\Release`. `build\build.ps1` packs them, with the PowerShell module, the extensions for the editors, the tools for macOS, the files of `guest` and `macos\settings.sh`, into `dist\tools.zip`, puts `Setup.exe` beside `Install.cmd` and makes `dist\vMac-M-Setup.exe`.

## Set up macOS by hand

`Install.cmd` does this. By hand, run it in PowerShell.

1. Unpack the programs into an empty folder on an SSD, and tell them to keep everything there:

   ```powershell
   mkdir C:\vMac-M
   cd C:\vMac-M
   Expand-Archive D:\VM\dist\programs.zip programs
   $env:REIMS_CTL_DATA_DIR = "$PWD"
   $env:REIMS_CTL_CONFIG_DIR = "$PWD\config"
   $env:REIMS_CTL_QEMU = "$PWD\programs\qemu-system-aarch64.exe"
   $env:PATH = "$PWD\programs;$env:PATH"
   ```

2. Download the current macOS from Apple and install it. This takes about 7 minutes after the download of 25 GB:

   ```powershell
   reims-ctl create macos --ipsw latest --cpus 12 --memory 16G --disk-size 256G
   ```

3. Start macOS for the first time. It prepares its disk, and QEMU ends once it wants to restart:

   ```powershell
   reims-ctl set macos --audio false --extra-args '-no-reboot'
   reims-ctl start macos --headless
   ```

4. Wait until `reims-ctl list` says that macOS is stopped, which takes a few minutes. Then make it ready for use. If this asks for one more first start, go back to `reims-ctl start`:

   ```powershell
   reims-restore finish-eacs vms\macos
   ```

5. Give macOS its sound devices and more USB sockets, then start it:

   ```powershell
   reims-ctl set macos --extra-args '-audiodev dsound,id=sound -device virtio-sound-pci,audiodev=sound,streams=1 -device virtio-sound-pci,audiodev=sound,streams=1,input-streams=1 -global qemu-xhci.p2=7 -global qemu-xhci.p3=7'
   reims-ctl start macos
   ```

6. Go through the setup of macOS. Then copy `macos\settings.sh` into it and run it in Terminal. It turns off sleep, the screen saver of new accounts and the download of updates:

   ```bash
   sudo sh settings.sh
   ```

vMac-M's programs do all of this in one go with `vmacmctl create`, and put vMac-M's tools into macOS: unpack `dist\tools.zip` into the folder `bin` next to `programs`, and run `bin\vmacmctl.exe create macos`.

## Change something

After a build, the source code with all patches is in `vmac-build\qemu`, `vmac-build\reims` and `vmac-build\metal2vulkan`. Change it there and run `build\Build.cmd` again. Save a change that works as a patch of its own:

```powershell
git -C D:\vmac-build\qemu diff --output=D:\VM\patches\qemu\0020-my-change.patch
```

vMac-M's programs for Windows build in seconds: change the source code in `tools` and run `dotnet build` as in step 9 of [By hand](#by-hand). `tools\VMacM.Core` holds what all of them share; `tools\vMac-M` the Control Center, Coherence and the clipboard; `tools\vmacmctl`, `tools\vmacmsrvctl` and `tools\vMacService` the others. A change to the tools for macOS takes `guest\build.sh`, which `build\Build.cmd -Tools` runs too; `vmacmctl installtools VM` then puts the new tools into a running macOS, as vMac-M does by itself where its own are newer.

Larger changes to QEMU deserve a new profile. It tells the compiler which parts matter. Build a QEMU that records one, after step 6 of [By hand](#by-hand):

```bash
mkdir -p $WORK/qemu-record
cd $WORK/qemu-record
PKG_CONFIG_PATH=$WORK/reims-build/dist-vulkan/lib/pkgconfig:$PKG_CONFIG_PATH \
  $WORK/qemu/configure --prefix=/vmac-m --bindir=bin --target-list=aarch64-softmmu \
    --disable-sdl --disable-gtk --enable-slirp --enable-libusb --enable-usb-redir --enable-gnutls --enable-reims-vgpu \
    --disable-guest-agent --disable-docs --disable-tests --disable-werror --disable-qom-cast-debug --disable-debug-info \
    --extra-cflags="-fprofile-generate=$(cygpath -m $WORK/recorded) -fprofile-update=atomic -DQEMU_PROFILE_RECORD" \
    --extra-ldflags="-fprofile-generate $(cygpath -m $WORK/not-reached.o)"
ninja qemu-system-aarch64.exe
```

Put it in place of `qemu-system-aarch64.exe`, start macOS, use it as usual for a few minutes and shut it down. It writes what it recorded into `$WORK/recorded` as it ends: `QEMU_PROFILE_RECORD` has it do so also where the graphics card ends QEMU itself, which it does after apps used the GPU. Then make the profile from what it recorded, and build again:

```bash
llvm-profdata merge -o $VMAC/patches/qemu/qemu.profdata $WORK/recorded/*.profraw
```
