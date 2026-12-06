# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Settings for macOS in a VM. The installation runs this in macOS as root, before the first account exists.
set -e

# The VM can't wake up from sleep.
pmset -a sleep 0 displaysleep 0 disksleep 0

# The screen saver keeps several processors busy. This is for the login window and for new accounts.
defaults write /Library/Preferences/com.apple.screensaver loginWindowIdleTime -int 0
id=$(ioreg -rd1 -c IOPlatformExpertDevice | awk -F'"' '/IOPlatformUUID/ { print $4 }')
template="/Library/User Template/Non_localized/Library/Preferences/ByHost"
mkdir -p "$template"
defaults write "$template/com.apple.screensaver.$id" idleTime -int 0
chmod 644 "$template"/*.plist

# macOS can't update itself here, so it doesn't need to download updates of 10 GB and more. The setup of the
# first account turns the downloads on again; vMac-M's daemon in macOS turns them off once after it (vMac-M Shared Folders, guest/mount-shares.sh).
defaults write /Library/Preferences/com.apple.SoftwareUpdate AutomaticDownload -bool false
defaults write /Library/Preferences/com.apple.SoftwareUpdate AutomaticallyInstallMacOSUpdates -bool false

# QEMU's USB keyboard (vendor 1575, product 1) is one macOS can't identify by itself: it is an ANSI keyboard (40).
# Without this, the Keyboard Setup Assistant asks each new account to press keys next to Shift.
defaults write /Library/Preferences/com.apple.keyboardtype keyboardtype -dict-add "1-1575-0" -int 40
chmod 644 /Library/Preferences/com.apple.keyboardtype.plist
