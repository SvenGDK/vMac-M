# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Connects the iPhone plugged into this PC to macOS. vMac.cmd iphone runs this. The first time it gets the tools for it.
param([string]$Vm = 'macos')
. "$(Split-Path $PSScriptRoot)\scripts\common.ps1"
$tools = "$data\iphone"

# Downloads a ZIP file and unpacks it into a folder.
function Install-Tool([string]$Folder, [string]$Url, [string]$Sha256) {
    if (Test-Path "$tools\$Folder") { return }
    $file = [IO.Path]::GetFileName($Url)
    Write-Host "Downloading $file"
    New-Item -ItemType Directory -Force $tools | Out-Null
    & "$env:SystemRoot\System32\curl.exe" --fail --location --silent --show-error --retry 5 --output "$tools\$file" $Url
    if ($LASTEXITCODE -or (Get-FileHash "$tools\$file").Hash -ne $Sha256) { throw "$file could not be downloaded. Run this again." }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory("$tools\$file", "$tools\$Folder.new")
    Remove-Item "$tools\$file"
    Move-Item "$tools\$Folder.new" "$tools\$Folder"
}

if (-not (Get-Qemu $Vm)) { throw "Start macOS first: vMac start $Vm" }
Install-Tool powershell https://github.com/PowerShell/PowerShell/releases/download/v7.6.10/PowerShell-7.6.10-win-x64.zip `
    7d871531806eb1646264e4bbabd9f0c30c23355591bc756bb9909448c29ae166
Install-Tool python https://www.python.org/ftp/python/3.13.17/python-3.13.17-embed-amd64.zip `
    9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38
Install-Tool pyusb https://files.pythonhosted.org/packages/28/b8/27e6312e86408a44fe16bd28ee12dd98608b39f7e7e57884a24e8f29b573/pyusb-1.3.1-py3-none-any.whl `
    bf9b754557af4717fe80c2b07cc2b923a9151f5c08d17bdb5345dac09d6a0430
Install-Tool libusb https://github.com/mcuee/libusb-win32/releases/download/release_1.4.0.2/libusb-win32-bin-1.4.0.2.zip `
    00004c92cdb99be36e17fb2377165eb97e63b48ba895bfc04a642ea9c3e26d94

# Python looks only into these folders, and not into those of another Python on this PC.
[IO.File]::WriteAllLines("$tools\python\python313._pth", @('python313.zip', '.', '..\pyusb', $PSScriptRoot))

# A window of its own, so that Ctrl+C and closing it give the phone back to Windows.
$env:PATH = "$tools\powershell;$env:PATH"
$env:PSModulePath = $null
Start-Process "$tools\powershell\pwsh.exe" "-NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\session.ps1`" $Vm"
