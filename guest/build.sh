#!/usr/bin/env bash
# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Builds vMac-M's agent for macOS with the build's clang, on Windows: no Mac and no Apple SDK. The
# agent declares what it uses of macOS in sdk.h; the linker learns which libraries hold those
# functions from stubs this writes (text-based stubs, symbol names alone).
# Usage: guest/build.sh OUTPUT_FOLDER
set -euo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
OUT=$1
SDK=$OUT/sdk
mkdir -p "$SDK/usr/lib"

# stub FILE INSTALL_NAME SYMBOL...: a library as the linker sees it.
stub() {
  local file=$1 name=$2
  shift 2
  mkdir -p "$(dirname "$file")"
  {
    printf -- "--- !tapi-tbd\ntbd-version:     4\ntargets:         [ arm64-macos, arm64e-macos ]\n"
    printf "install-name:    '%s'\ncurrent-version: 1\nexports:\n" "$name"
    printf "  - targets:         [ arm64-macos, arm64e-macos ]\n    symbols:         [ "
    local first=1 symbol
    for symbol in "$@"; do
      [[ $first ]] || printf ", "
      printf "%s" "$symbol"
      first=
    done
    printf " ]\n...\n"
  } >"$file"
}
framework() { # NAME VERSION SYMBOL...
  local name=$1 version=$2
  shift 2
  stub "$SDK/System/Library/Frameworks/$name.framework/$name.tbd" \
    "/System/Library/Frameworks/$name.framework/Versions/$version/$name" "$@"
}

stub "$SDK/usr/lib/libSystem.tbd" /usr/lib/libSystem.B.dylib \
  _open _close _read _write _fcntl _poll _tcgetattr _tcsetattr _tcflush _cfmakeraw _mkdir _unlink \
  _rmdir _rename _usleep _nanosleep _getuid _getpid _getenv _malloc _calloc _realloc _free _memcpy \
  _memmove _memset _memcmp _bzero _strlen _strcmp _strncmp _strchr _strrchr _strdup _snprintf \
  _vsnprintf _exit _signal _time _pthread_create _pthread_detach \
  _pthread_mutex_init _pthread_mutex_lock _pthread_mutex_unlock _mach_absolute_time \
  _mach_timebase_info _CC_SHA256 _posix_spawn _waitpid __NSGetEnviron \
  ___error ___stack_chk_fail ___stack_chk_guard \
  _pipe _dup2 _chmod _chdir _stat _lstat _futimes _fork _setsid _execve _execvp __exit _kill _killpg _geteuid _clock_gettime_nsec_np \
  _setuid _setgid _initgroups _getpwuid _getpwnam _socket _setsockopt _bind _listen _accept _connect \
  _shutdown _arc4random_buf _confstr _setenv _strerror _strtol _sleep _localtime_r _strftime \
  _clock_gettime _dlopen _dlsym _sysctlbyname _getxattr _listxattr _setxattr \
  _dprintf _mach_task_self_ __NSConcreteStackBlock __NSConcreteGlobalBlock __Block_object_assign \
  __Block_object_dispose __dispatch_queue_attr_concurrent _dispatch_queue_create \
  "'_dispatch_queue_create_with_target\$V2'" _dispatch_async _dispatch_sync _dispatch_after \
  _dispatch_time _dispatch_release _dispatch_semaphore_create _dispatch_semaphore_wait \
  _dispatch_semaphore_signal _dispatch_main __xpc_type_connection __xpc_type_dictionary \
  _xpc_connection_create_mach_service _xpc_connection_set_event_handler _xpc_connection_resume \
  _xpc_connection_cancel _xpc_connection_get_euid _xpc_connection_send_message _xpc_get_type \
  _xpc_retain _xpc_release _xpc_dictionary_create _xpc_dictionary_get_bool \
  _xpc_dictionary_get_value _xpc_dictionary_set_bool _xpc_dictionary_set_value _xpc_array_create \
  _xpc_array_get_count _xpc_array_get_uint64 _xpc_array_set_uint64
stub "$SDK/usr/lib/libobjc.tbd" /usr/lib/libobjc.A.dylib \
  _objc_msgSend _objc_getClass _objc_retain _objc_release _objc_autorelease \
  _objc_autoreleasePoolPush _objc_autoreleasePoolPop _objc_retainAutoreleasedReturnValue \
  _objc_autoreleaseReturnValue _objc_retainAutoreleaseReturnValue _objc_retainAutorelease \
  _objc_storeStrong _objc_alloc _objc_alloc_init _objc_opt_new _objc_opt_class \
  _objc_claimAutoreleasedReturnValue _objc_unsafeClaimAutoreleasedReturnValue \
  _objc_allocateClassPair _objc_registerClassPair _class_addMethod _sel_registerName
framework CoreFoundation A \
  _CFArrayGetCount _CFArrayGetValueAtIndex _CFDictionaryGetValue _CFNumberGetValue \
  _CFBooleanGetValue _CFStringGetCString _CFStringGetLength _CFStringGetMaximumSizeForEncoding \
  _CFGetTypeID _CFStringGetTypeID _CFNumberGetTypeID _CFBooleanGetTypeID _CFArrayGetTypeID \
  _CFRetain _CFRelease _kCFBooleanTrue _kCFBooleanFalse ___CFConstantStringClassReference \
  _CFRunLoopRunInMode _kCFRunLoopDefaultMode _CFPreferencesCopyAppValue _CFPreferencesSetAppValue \
  _CFPreferencesAppSynchronize _kCFPreferencesAnyApplication _CFDictionaryCreate \
  _CFStringCreateWithCString _CFNumberCreate _kCFTypeDictionaryKeyCallBacks \
  _kCFTypeDictionaryValueCallBacks
framework CoreGraphics A \
  _CGWindowListCopyWindowInfo _CGRectMakeWithDictionaryRepresentation _CGMainDisplayID \
  _CGDisplayBounds _CGDisplayCopyDisplayMode _CGDisplayModeGetPixelWidth \
  _CGDisplayModeGetPixelHeight _CGDisplayModeRelease _CGSessionCopyCurrentDictionary \
  _CGPreflightScreenCaptureAccess _CGRequestScreenCaptureAccess _CGImageGetWidth _CGImageGetHeight \
  _CGEventSourceSecondsSinceLastEventType _CGEventSourceButtonState _CGEventCreateMouseEvent \
  _CGEventPost _CGDisplayModeGetWidth _CGDisplayHideCursor _CGDisplayShowCursor \
  _CGDisplayCopyColorSpace _CGColorSpaceIsWideGamutRGB _kCGDisplayStreamShowCursor
framework IOSurface A \
  _IOSurfaceGetID _IOSurfaceGetWidth _IOSurfaceGetHeight _IOSurfaceGetBytesPerRow \
  _IOSurfaceGetPixelFormat _IOSurfaceGetBaseAddress _IOSurfaceLock _IOSurfaceUnlock
framework Metal A \
  _MTLCreateSystemDefaultDevice
framework IOKit A \
  _IOServiceMatching _IOServiceGetMatchingService _IOServiceOpen _IOServiceClose _IOObjectRelease \
  _IOConnectCallScalarMethod
framework ApplicationServices A \
  _AXUIElementCreateApplication _AXUIElementCopyElementAtPosition \
  _AXUIElementCopyAttributeValue _AXUIElementSetAttributeValue \
  _AXUIElementPerformAction _AXUIElementCopyActionNames _AXUIElementSetMessagingTimeout \
  _AXValueCreate _AXValueGetValue \
  _AXIsProcessTrusted _AXIsProcessTrustedWithOptions
# Linked for their classes, which the agent looks up by name as it runs
framework Foundation C _NSLog
framework AppKit C _NSApplicationLoad

clang --target=arm64-apple-macos13.0 -fobjc-arc -fno-objc-msgsend-selector-stubs -O2 -Wall \
  -Wno-objc-root-class -fstack-protector-strong -nostdlib -isysroot "$SDK" -fuse-ld=lld \
  -Wl,-platform_version,macos,13.0,27.0 -Wl,-dead_strip -Wl,-x \
  -o "$OUT/vmac-agent" "$HERE/agent.m" \
  -lSystem -lobjc -framework Foundation -framework AppKit -framework CoreFoundation \
  -framework CoreGraphics -framework ApplicationServices
echo "$OUT/vmac-agent"

# The pictures of macOS's windows, one by one, for Coherence: plain C, the program of the app
# "vMac-M Windows", which GuestTools.cs puts together in macOS with windows.plist.
clang --target=arm64-apple-macos13.0 -fblocks -O2 -Wall -Wextra -fstack-protector-strong \
  -nostdlib -isysroot "$SDK" -fuse-ld=lld -Wl,-platform_version,macos,13.0,27.0 -Wl,-dead_strip -Wl,-x \
  -o "$OUT/vmac-windows" "$HERE/windows.c" -lSystem -framework CoreFoundation -framework CoreGraphics \
  -framework IOSurface -framework IOKit -framework Metal -lobjc
echo "$OUT/vmac-windows"

# Docker of Windows for every program of macOS, past Local Network privacy: plain C on libSystem.
clang --target=arm64-apple-macos13.0 -O2 -Wall -Wextra -fstack-protector-strong \
  -nostdlib -isysroot "$SDK" -fuse-ld=lld -Wl,-platform_version,macos,13.0,27.0 -Wl,-dead_strip -Wl,-x \
  -o "$OUT/vmac-docker" "$HERE/docker.c" -lSystem
echo "$OUT/vmac-docker"

# vMac-M's build and debug service for Visual Studio and vmacmctl's xcode commands: plain C on libSystem.
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$HERE/../tools/Directory.Build.props")
clang --target=arm64-apple-macos13.0 -O2 -Wall -Wextra -Wno-unused-parameter -fstack-protector-strong \
  -nostdlib -isysroot "$SDK" -fuse-ld=lld -Wl,-platform_version,macos,13.0,27.0 -Wl,-dead_strip -Wl,-x \
  -DVMAC_VERSION="\"$VERSION\"" -o "$OUT/vmac-xcode" "$HERE/xcode.c" -lSystem
echo "$OUT/vmac-xcode"
