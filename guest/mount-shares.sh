#!/bin/sh
# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# vMac-M's daemon in macOS, which launchd runs as root at each start of macOS and every 20 seconds
# after it. It mounts the folders vMac-M shares from Windows at /Volumes/NAME, so a folder shows up
# even where macOS's driver comes after the daemon. And it starts vMac-M's agent in the session at
# the screen: on a busy Mac launchd puts off the start of a LaunchAgent for a long time.
ioreg -r -c AppleVirtIOFS -l 2>/dev/null | sed -n 's/.*"AppleVirtIOFSTag" = "\(.*\)"/\1/p' |
while IFS= read -r tag; do
  [ -n "$tag" ] || continue
  dir="/Volumes/$tag"
  # The transfer folder of drag and drop is no volume of the person's: it lies with vMac-M's tools,
  # and Finder does not list it.
  if [ "$tag" = vMacTransfer ]; then
    dir="/Library/Application Support/vMac-M/Transfer"
    mount | grep -F " on $dir (" >/dev/null && continue
    mkdir -p "$dir"
    if /sbin/mount -t virtiofs -o nobrowse "$tag" "$dir" 2>/dev/null || /sbin/mount_virtiofs "$tag" "$dir"; then
      echo "mounted the transfer folder"
    fi
    continue
  fi
  mount | grep -F " on $dir (" >/dev/null && continue
  if mkdir -p "$dir" && /sbin/mount_virtiofs "$tag" "$dir"; then
    echo "mounted $tag at $dir"
  else
    rmdir "$dir" 2>/dev/null
  fi
done

agent=/Library/LaunchAgents/com.vmac-m.agent.plist
user=$(stat -f %u /dev/console 2>/dev/null)
if [ -f "$agent" ] && [ "$user" -ge 501 ] 2>/dev/null; then
  if ! launchctl print "gui/$user/com.vmac-m.agent" 2>/dev/null | grep -q 'state = running'; then
    launchctl bootstrap "gui/$user" "$agent" 2>/dev/null
    launchctl kickstart "gui/$user/com.vmac-m.agent" 2>/dev/null && echo "started the agent for user $user"
  fi
fi

# The setup of each account of macOS turns the download of updates on again, which the installation had turned
# off: macOS can't install them in the VM. Once an account's setup has ended, with it signed in, they go off again,
# once for that account: the file lists the accounts this was done for, so a choice made later in System Settings stays.
done="/Library/Application Support/vMac-M/updates-off"
if [ -e /var/db/.AppleSetupDone ] && [ "$user" -ge 501 ] 2>/dev/null &&
  ! grep -qx "$user" "$done" 2>/dev/null && ! pgrep -x 'Setup Assistant' >/dev/null 2>&1; then
  # An empty file is the mark of vMac-M's tools before these, which turned them off for the first account alone.
  if [ -e "$done" ] && [ ! -s "$done" ] && [ "$user" -eq 501 ]; then
    echo "$user" >>"$done"
  else
    defaults write /Library/Preferences/com.apple.SoftwareUpdate AutomaticDownload -bool false &&
      defaults write /Library/Preferences/com.apple.SoftwareUpdate AutomaticallyInstallMacOSUpdates -bool false &&
      echo "$user" >>"$done" && echo "turned the download of macOS updates off after the setup of user $user"
  fi
fi
exit 0
