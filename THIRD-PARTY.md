# Software in vMac-M

vMac-M is free software under the [GNU General Public License](LICENSE), version 2 or later.

| Software | Where | License |
|---|---|---|
| [QEMU](https://github.com/steelbrain/qemu-reims-vgpu) | `patches\qemu`, `dist` | GPL 2.0, with parts under other licenses |
| [Reims](https://github.com/steelbrain/reims-vgpu) | `patches\reims`, `dist` | GPL 2.0 or later, or LGPL 3.0 or later |
| [metal2vulkan](https://github.com/steelbrain/metal2vulkan) | `patches\metal2vulkan`, `dist` | GPL 2.0 or later, or LGPL 3.0 or later |
| [Ambrosia](https://github.com/steelbrain/ambrosia) | `patches\ambrosia`, `dist` | GPL 2.0 or later, or LGPL 3.0 or later |
| The libraries these use | `dist` | `licenses.txt` in `dist\programs.zip` has them all |
| vMac-M's programs for Windows and its tools for macOS | `tools`, `guest`, `dist\tools.zip` | GPL 2.0 or later, as vMac-M. They use only the .NET Framework 4.8, which is part of Windows, and macOS's own libraries. |
| [vscode-languageclient](https://github.com/microsoft/vscode-languageserver-node) 9.0.1 with vscode-languageserver-protocol, vscode-languageserver-types and vscode-jsonrpc, by Microsoft; minimatch, semver, brace-expansion, balanced-match | `vmac-m-vscode.vsix` in `dist\tools.zip` | MIT and ISC; `dist\THIRD-PARTY.txt` in the VSIX has their texts |

`dist\programs.zip` is built from the source code that [docs/BUILDING.md](docs/BUILDING.md#what-it-builds) names, with the patches in this project. `dist\tools.zip` is built from `tools` and `guest`.

The build uses these, and ships none of them:

| Software | Purpose | License |
|---|---|---|
| [.NET SDK](https://github.com/dotnet/sdk) | Compiles vMac-M's programs for Windows | MIT |
| [Microsoft.NETFramework.ReferenceAssemblies](https://www.nuget.org/packages/Microsoft.NETFramework.ReferenceAssemblies) | What the .NET Framework 4.8 offers, for the compiler | MIT |
| [MSYS2](https://www.msys2.org), [LLVM](https://llvm.org), [Rust](https://www.rust-lang.org) | Compile QEMU, Reims, Ambrosia and the agent for macOS | Their own licenses |
| [Node.js](https://nodejs.org), TypeScript, esbuild, vsce, mocha, @vscode/test-electron | Build, pack and test the extension of Visual Studio Code | MIT, Apache 2.0 |
| [Eclipse Temurin](https://adoptium.net) JDK, [Gradle](https://gradle.org), the Kotlin compiler and the IntelliJ Platform Gradle Plugin | Build and check the plugin for JetBrains IDEs | GPL 2.0 with the Classpath Exception, Apache 2.0 |
| IntelliJ IDEA, from JetBrains | The plugin compiles against it; Gradle downloads it | JetBrains' own license |

These are not part of vMac-M. It downloads them when you need them:

| Software | Purpose | License |
|---|---|---|
| macOS, from Apple | Runs in the VM | Apple's license, which allows macOS only on Apple hardware |
| [usbipd-win](https://github.com/dorssel/usbipd-win), by Frans van Dorsselaer | Passes USB devices of the PC on to macOS: installed at their first use, with your approval | GPL 3.0 |
| [libusb-win32](https://github.com/mcuee/libusb-win32), its driver `libusb0.sys` alone | Passes iPhones and iPads on to macOS: installed as the first one is connected, with your approval | GPL 3.0 |
| [yt-dlp](https://github.com/yt-dlp/yt-dlp) | Downloads videos and sound: **Tools > Download and convert media** | Unlicense |
| [FFmpeg](https://ffmpeg.org), as built by [BtbN](https://github.com/BtbN/FFmpeg-Builds) | Converts videos and sound | GPL 3.0, with the codecs it includes; its license text lands next to it as `FFmpeg-LICENSE.txt` |

vMac-M works with [Docker Desktop](https://www.docker.com/products/docker-desktop/) where you installed it, under Docker's own terms; it neither downloads nor contains Docker, nor the `docker` command for macOS, which you install in macOS yourself.
