#!/bin/sh
# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Lets Xcode put apps on your iPhone without an Apple Account signed in, with a certificate and a profile from Apple's developer
# website. That needs a paid membership. Run it again for another profile, or when they expire after a year.
keychain="$HOME/Library/Keychains/login.keychain-db"
profiles="$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles"
request="Signing request.certSigningRequest"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$HOME/Downloads" && ls >/dev/null 2>&1 || { echo "Allow Terminal to open your Downloads folder, then run this again."; exit 1; }

say() { printf '\n\033[1m%s\033[0m\n' "$1"; }

# download EXTENSION: waits for a file of this kind in Downloads, and prints its name.
download() {
  touch "$work/start"
  until file=$(find . -maxdepth 1 -name "*.$1" -newer "$work/start" | head -1) && [ -n "$file" ]; do sleep 1; done
  sleep 1
  echo "$file"
}

# The newest certificate that apps can be signed with: its fingerprint and its name.
certificate() {
  security find-identity -v -p codesigning "$keychain" | sed -n 's/^ *[0-9]*) \([0-9A-F]*\) "\(Apple Development.*\)"$/\1 \2/p' | tail -1
}

if [ -z "$(certificate)" ]; then
  if [ ! -f "$request" ]; then
    openssl genrsa -out "$work/key.pem" 2048 2>/dev/null
    openssl req -new -key "$work/key.pem" -subj "/CN=iPhone apps" -out "$request"
    security import "$work/key.pem" -k "$keychain" -T /usr/bin/codesign >/dev/null || exit 1
  fi
  say "1. Get your certificate in Safari:"
  echo "   - Choose Apple Development, then Continue."
  echo "   - Choose the file \"Signing request\" from your Downloads folder, then Continue and Download."
  open https://developer.apple.com/account/resources/certificates/add
  file=$(download cer)
  # Apple's certificate that issued it, which a new Mac may not have yet.
  issuer=$(openssl x509 -inform DER -in "$file" -noout -issuer | sed -n 's/.*OU *= *\(G[0-9]\).*/\1/p')
  curl -s -o "$work/issuer.cer" "https://www.apple.com/certificateauthority/AppleWWDRCA$issuer.cer"
  security import "$work/issuer.cer" -k "$keychain" >/dev/null 2>&1
  security import "$file" -k "$keychain" >/dev/null 2>&1
  [ -n "$(certificate)" ] || { say "macOS can't use this certificate. Run this again, and choose the signing request from Downloads."; exit 1; }
  rm -f "$request"
fi
echo "Certificate: $(certificate | cut -d' ' -f2-)"

say "2. Get your profile in Safari:"
echo "   - Choose iOS App Development, then Continue."
echo "   - App ID: choose the one with a * at the end. It covers all your apps."
echo "     If there is none, make it first: Identifiers, +, App IDs, App, then Wildcard and * as the Bundle ID."
echo "   - Tick your newest certificate and your iPhone, name the profile, then Generate and Download."
echo "     If your iPhone isn't listed, add it first: Devices, +, and the identifier that Xcode's Device Hub shows for it."
open https://developer.apple.com/account/resources/profiles/add
file=$(download mobileprovision)
security cms -D -i "$file" -o "$work/profile.plist" 2>/dev/null
value() { plutil -extract "$1" raw -o - "$work/profile.plist" 2>/dev/null; }

fingerprint=$(certificate | cut -d' ' -f1)
i=0 found=
while data=$(value "DeveloperCertificates.$i") && [ -n "$data" ]; do
  [ "$(echo "$data" | base64 -d | openssl dgst -sha1 | sed 's/.*= *//' | tr a-f A-F)" = "$fingerprint" ] && found=yes
  i=$((i + 1))
done
[ "$found" ] || { say "This profile doesn't include your certificate. Run this again and tick the newest certificate."; exit 1; }
mkdir -p "$profiles"
cp "$file" "$profiles/$(value UUID).mobileprovision"

say "Done. Now in Xcode, for each of your apps:"
echo "   - Click the project, then Signing & Capabilities, and turn off \"Automatically manage signing\"."
echo "   - Provisioning Profile: choose $(value Name)."
echo "   - Choose your iPhone at the top and press Run."
echo "   - macOS asks once for your Mac's password, so that Xcode can sign apps. Click Always Allow."
