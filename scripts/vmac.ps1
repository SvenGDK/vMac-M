# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Starts macOS and does what else there is to do with it. vMac.cmd runs this. "vMac help" lists the commands.
# vMac-M's Control Center and vmacmctl do all of this and more; vMac.cmd stays for the shortcuts and habits of earlier versions.
param([string]$Command = 'start', [Parameter(ValueFromRemainingArguments)][string[]]$Options = @())
. "$PSScriptRoot\common.ps1"
$bin = "$data\bin"

# The options may start with the name of the VM. Without it, this takes the only one, or the first that Install.cmd made.
$names = @((Get-ChildItem "$data\vms\*\ready.txt" -ErrorAction SilentlyContinue).Directory.Name)
$name = if ($names.Count -eq 1 -and $names[0]) { $names[0] } else { 'macos' }
if ($Options -and (Test-Path "$data\vms\$($Options[0])\vm.toml")) { $name, $Options = $Options }
$Options = @($Options | Where-Object { $_ })

function Invoke-Tool([string]$Tool) {
    if (-not (Test-Path "$bin\$Tool")) { throw "vMac-M's programs are not installed yet. Run Install.cmd first." }
    & "$bin\$Tool" @args
    if ($LASTEXITCODE) { throw "$Tool $($args[0]) did not work. The reason is above." }
}

# Lets macOS read the disk of another VM, to copy files from it. It's gone again at the next start.
function Show-Disk([string]$Other) {
    if (-not $Other -or -not (Test-Path "$data\vms\$Other\vm.toml")) { throw 'Name both VMs, the one that reads first: vMac disk NEW OLD' }
    if (-not (Get-Qemu $name)) { throw "Start the macOS that reads the disk first: vMac start $name" }
    if (Get-Qemu $Other) { throw "Shut the other macOS down first: vMac stop $Other" }
    $disk = (Get-Content "$data\vms\$Other\vm.toml" | Select-String '^disk = "(.+)"').Matches[0].Groups[1].Value
    $format = if ($disk -like '*.qcow2') { 'qcow2' } else { 'raw' }
    try {
        Send-Qemu $name @(
            @{ execute = 'blockdev-add'; arguments = @{ driver = $format; 'node-name' = "disk-$Other"; 'read-only' = $true
                    file = @{ driver = 'file'; filename = "$data\vms\$Other\$disk"; 'read-only' = $true } } },
            @{ execute = 'device_add'; arguments = @{ driver = 'usb-storage'; id = "disk-$Other"; drive = "disk-$Other"; bus = 'usb-bus.0' } })
    } catch { if ("$_" -notlike '*uplicate*') { throw } }
    Write-Host "macOS now shows the disk of $Other in Finder."
}

# A copy of the VM's folder in another one, its disk with holes kept.
function Copy-Macos([string]$Folder) {
    if (-not $Folder) { throw 'Name the folder for the copy: vMac backup D:\Backup. For backups that File History keeps: vmacmctl backup' }
    if (Get-Qemu $name) { throw "Shut macOS down first: vMac stop $name" }
    robocopy "$data\vms\$name" "$Folder\$name" /E /SPARSE:Y /NFL /NDL /NJH
    if ($LASTEXITCODE -ge 8) { throw 'The copy is not complete. The reason is above.' }
}

try {
    if ($Command -ne 'help' -and -not (Test-Path "$data\vms\$name\ready.txt")) { throw 'macOS is not installed yet. Run Install.cmd first.' }
    Update-VmList
    switch ($Command) {
        'start' { Start-Process "$bin\vMac-M.exe" -ArgumentList (@('start', $name) + $Options) }
        'stop' { Invoke-Tool vmacmctl.exe stop $name @Options }
        'iphone' {
            # iPhones and iPads are USB devices of the VM like any other: each one that is plugged in goes to macOS.
            if (-not (Test-Path "$bin\vmacmctl.exe")) { throw "vMac-M's programs are not installed yet. Run Install.cmd first." }
            $phones = @((& "$bin\vmacmctl.exe" usb-list -j | ConvertFrom-Json) | Where-Object { $_.busId -and $_.vidPid -match '^05ac:12[9a][0-9a-f]$' })
            if (-not $phones) { throw 'No iPhone or iPad is plugged into this PC.' }
            foreach ($phone in $phones) {
                if ($phone.vm -ne $name) { Invoke-Tool vmacmctl.exe usb-connect $name $phone.busId }
            }
        }
        'disk' { Show-Disk $Options[0] }
        'backup' { Copy-Macos $Options[0] }
        'list' { Invoke-Tool vmacmctl.exe list -a }
        'delete' { Invoke-Tool vmacmctl.exe delete $name @Options }
        'help' {
            Write-Host @'
vMac                       starts macOS
vMac stop                  shuts it down
vMac iphone                connects the iPhones and iPads plugged into this PC
vMac set --memory 24G      changes the memory. Others: --cpus 8, --displays 2, --resolution 1920x1080
vMac logs                  shows what went wrong
vMac report                packs everything that helps to find an error into a ZIP file
vMac backup D:\Backup      copies macOS to another folder
vMac list                  lists the VMs
vMac delete                deletes macOS and everything in it

With more than one VM, its name comes second, as in: vMac start new
vMac disk new macos        lets the VM "new" read the disk of the VM "macos"

vMac-M's Control Center (in the Start menu) and vmacmctl in any terminal do all of this and more:
vmacmctl help                lists vmacmctl's commands
'@
        }
        default { Invoke-Reims $Command $name @Options }
    }
} catch {
    Write-Host "`n$_" -ForegroundColor Red
    exit 1
}
