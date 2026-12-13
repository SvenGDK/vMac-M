#!/usr/bin/env bash
# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Builds the programs of vMac-M and puts them into the dist folder. build.ps1 runs this in MSYS2's CLANG64 shell.
# Usage: build.sh BUILD_FOLDER
set -euo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
WORK=$(cygpath -u "$1")
say() { printf '\n\033[1m%s\033[0m\n' "$1"; }

if ! cmp -s "$HERE/build/packages.txt" "$WORK/packages.txt"; then
  say "Installing the compilers"
  # MSYS2 removes old packages after a year or two. The current ones have to do then.
  pacman -U --needed --noconfirm $(cat "$HERE/build/packages.txt") || {
    pacman -Syu --noconfirm
    pacman -S --needed --noconfirm git diffutils make \
      mingw-w64-clang-x86_64-{clang,lld,pkgconf,meson,ninja,cmake,python,glib2,pixman,libslirp,libusb,usbredir,gnutls,dtc,zstd,libva,mesa,egl-headers}
  }
  cp "$HERE/build/packages.txt" "$WORK/"
fi

# get NAME URL COMMIT: the source code at this commit, with the patches of vMac-M.
get() {
  local folder=$WORK/$1 patches=("$HERE/patches/$1"/*.patch) state
  state="$3 $(cat "${patches[@]}" | sha256sum)"
  [[ $(cat "$folder/.git/vmac-m" 2>/dev/null) != "$state" ]] || return 0
  say "Getting the source code of $1"
  [[ -d $folder/.git ]] || git init -q "$folder"
  git -C "$folder" config core.autocrlf false
  git -C "$folder" cat-file -e "$3^{commit}" 2>/dev/null || git -C "$folder" fetch -q --depth 1 "$2" "$3"
  git -C "$folder" reset -q --hard "$3"
  git -C "$folder" apply --index --whitespace=nowarn "${patches[@]}"
  echo "$state" >"$folder/.git/vmac-m"
}
get reims https://github.com/steelbrain/reims-vgpu fdc1ecbbb56d438fa5326d4371f287feddca6b04
# Reims' Cargo.toml takes the translator of Metal's shaders, and the runtime that draws with them, from the folder beside it.
get metal2vulkan https://github.com/steelbrain/metal2vulkan 14c37cc76d97467b4ab896cd367cb4c080f404f8
get qemu https://github.com/steelbrain/qemu-reims-vgpu 445170b5c6f8a75815e6b42a18b4ec5657a71fb2
get ambrosia https://github.com/steelbrain/ambrosia 1b924d95f077b6e84f300f40fe1dbd1788772f69

# The compilers, as Reims' own scripts/install-ctl.sh sets them up on Windows.
export PATH="$WORK/cargo/bin:$PATH" CC=clang CXX=clang++ AR=llvm-ar CMAKE_GENERATOR="MSYS Makefiles"
export CC_x86_64_pc_windows_gnullvm=clang CXX_x86_64_pc_windows_gnullvm=clang++ AR_x86_64_pc_windows_gnullvm=llvm-ar \
  CMAKE_GENERATOR_x86_64_pc_windows_gnullvm="MSYS Makefiles"
# toolchain NAME [--component C] [--target T]: installs a Rust toolchain, or what it lacks. The toolchains here are pinned (a
# version, a dated nightly) and never change: a complete one takes no download, and a later build works without the internet.
toolchain() {
  local name=$1 missing= i
  shift
  local wants=("$@")
  if rustup toolchain list | grep "^$name" >/dev/null; then
    for ((i = 0; i + 1 < ${#wants[@]}; i += 2)); do
      case ${wants[i]} in
        --component) rustup component list --toolchain "$name" --installed | grep "^${wants[i+1]}" >/dev/null || missing=1 ;;
        --target) rustup target list --toolchain "$name" --installed | grep -x "${wants[i+1]}" >/dev/null || missing=1 ;;
      esac
    done
    [[ $missing ]] || return 0
  fi
  rustup toolchain install --profile minimal --no-self-update "${wants[@]}" "$name"
}

export RUSTUP_TOOLCHAIN="$(sed -n 's/^channel *= *"\([^"]*\)".*/\1/p' "$WORK/reims/rust-toolchain.toml")-x86_64-pc-windows-gnullvm"
toolchain "$RUSTUP_TOOLCHAIN"

say "Building Reims, the virtual graphics card"
(cd "$WORK/reims" && CARGO_TARGET_DIR="$(cygpath -m "$WORK/reims-build")" cargo xtask dist --platform vulkan)
GRAPHICS=$WORK/reims-build/dist-vulkan

say "Building Ambrosia, the firmware that starts macOS"
# With the toolchain its rust-toolchain.toml pins, for the bare arm64 machine it runs on.
AMBROSIA_TOOLCHAIN="$(sed -n 's/^channel *= *"\([^"]*\)".*/\1/p' "$WORK/ambrosia/rust-toolchain.toml")-x86_64-pc-windows-gnullvm"
toolchain "$AMBROSIA_TOOLCHAIN" --component llvm-tools --target aarch64-unknown-none
# The source paths in its panic messages, as Ambrosia's Makefile maps them: the image is the same in any build folder.
REMAP="target.aarch64-unknown-none.rustflags=['--remap-path-prefix=$(cygpath -w "$WORK/ambrosia")=/ambrosia', \
'--remap-path-prefix=$(cygpath -w "$WORK/cargo")\\registry\\src=/cargo/registry/src']"
(cd "$WORK/ambrosia/crates/firmware" && RUSTUP_TOOLCHAIN="$AMBROSIA_TOOLCHAIN" \
  CARGO_TARGET_DIR="$(cygpath -m "$WORK/ambrosia-build")" cargo build --locked --release --config "$REMAP")
"$(cygpath -u "$(RUSTUP_TOOLCHAIN="$AMBROSIA_TOOLCHAIN" rustc --print sysroot)")/lib/rustlib/x86_64-pc-windows-gnullvm/bin/llvm-objcopy" \
  -O binary "$WORK/ambrosia-build/aarch64-unknown-none/release/ambrosia" "$WORK/ambrosia-build/ambrosia.bin"
AMBROSIA_VERSION=$(sed -n 's/^version *= *"\([^"]*\)".*/\1/p' "$WORK/ambrosia/Cargo.toml" | head -1)
# reims-ctl runs this image and no other: it gets its version, which names its file, and its SHA-256 as it is compiled.
REIMS_CTL_AMBROSIA_VERSION=$AMBROSIA_VERSION
REIMS_CTL_AMBROSIA_SHA256=$(sha256sum "$WORK/ambrosia-build/ambrosia.bin" | cut -d' ' -f1)
export REIMS_CTL_AMBROSIA_VERSION REIMS_CTL_AMBROSIA_SHA256

say "Building the programs that set up and start the VM"
for program in reims-ctl reims-restore; do
  (cd "$WORK/reims" && CARGO_TARGET_DIR="$(cygpath -m "$WORK/tools-build")" \
    cargo install --locked --force --path "crates/$program" --root "$(cygpath -m "$WORK/tools")")
done

say "Building QEMU"
# The profile tells the compiler which parts of QEMU matter. A compiler that can't read it builds without, a bit slower. What
# was built with another profile doesn't fit this one's.
cmp -s "$HERE/patches/qemu/qemu.profdata" "$WORK/qemu.profdata" || rm -rf "$WORK/qemu-build"
cp "$HERE/patches/qemu/qemu.profdata" "$WORK/"
PROFILE=()
if llvm-profdata show "$WORK/qemu.profdata" >/dev/null 2>&1; then
  PROFILE=(--extra-cflags="-O3 -fprofile-use=$(cygpath -m "$WORK/qemu.profdata") -Wno-profile-instr-unprofiled -Wno-profile-instr-out-of-date -Wno-backend-plugin")
fi
# QEMU marks code that the compiler must find to be dead with calls of a function that doesn't exist. With a profile the
# compiler leaves some of it in, so this gives it one that stops.
echo 'void qemu_build_not_reached_always(void) { __builtin_trap(); }' | clang -O2 -c -xc -o "$WORK/not-reached.o" -
mkdir -p "$WORK/qemu-build"
cd "$WORK/qemu-build"
# meson keeps what it found of each library: Reims' library may need more of Windows than when it last looked.
if [[ -x pyvenv/bin/meson ]]; then pyvenv/bin/meson configure --clearcache . >/dev/null; fi
PKG_CONFIG_PATH="$GRAPHICS/lib/pkgconfig${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}" \
  "$WORK/qemu/configure" --prefix=/vmac-m --bindir=bin --target-list=aarch64-softmmu --with-pkgversion=vMac-M \
    --disable-sdl --disable-gtk --enable-slirp --enable-libusb --enable-usb-redir --enable-gnutls --enable-reims-vgpu \
    --disable-guest-agent --disable-docs --disable-tests --disable-werror --disable-qom-cast-debug \
    --disable-debug-info --enable-lto -Db_lto_mode=thin \
    --extra-ldflags="$(cygpath -m "$WORK/not-reached.o")" "${PROFILE[@]}"
# QEMU, qemu-img for disk images, and qemu-storage-daemon, which serves drives of the PC to VMs
ninja qemu-system-aarch64.exe qemu-img.exe storage-daemon/qemu-storage-daemon.exe

say "Building vMac-M's agent for macOS"
bash "$HERE/guest/build.sh" "$WORK/guest"

say "Packing"
PACKAGE=$WORK/package
rm -rf "$PACKAGE"
mkdir -p "$PACKAGE"
cp qemu-system-aarch64.exe qemu-img.exe storage-daemon/qemu-storage-daemon.exe "$GRAPHICS/bin/reims-vgpu-compile.exe" \
  "$WORK"/tools/bin/reims-{ctl,restore}.exe "$PACKAGE/"
cp "$WORK/ambrosia-build/ambrosia.bin" "$PACKAGE/ambrosia-$AMBROSIA_VERSION.bin"
# QEMU's VNC server, through which vMac-M shows a VM that runs with no window, starts with a keymap file. vMac-M puts it
# where QEMU looks for it (share\keymaps\en-us) as a VM starts.
cp "$WORK/qemu/pc-bios/keymaps/en-us" "$PACKAGE/en-us.keymap"
# The libraries they load. Reims opens libva and its driver by name when macOS plays a video.
{
  ldd "$PACKAGE"/*.exe
  for library in libva libva_win32 vaon12_drv_video; do
    echo "x => /clang64/bin/$library.dll"
    ldd "/clang64/bin/$library.dll"
  done
} | awk '$3 ~ "^/clang64/" { print $3 }' | sort -u >"$WORK/libraries"
xargs cp -t "$PACKAGE" <"$WORK/libraries"
llvm-strip "$PACKAGE"/*.exe "$PACKAGE"/*.dll
python "$(cygpath -m "$HERE/build/package.py")" "$(cygpath -m "$WORK")" "$(cygpath -m "$HERE")"
