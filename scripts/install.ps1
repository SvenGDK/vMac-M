# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Sets up macOS Golden Gate in this folder. Install.cmd starts this. Run it again to go on where it stopped, or after a newer
# version of vMac-M replaced the files in this folder. For a second macOS next to the first: Install.cmd NAME
param(
    [ValidatePattern('^[A-Za-z0-9-]{1,30}$')][string]$Name = 'macos',
    [string]$Macos, # "latest", or the path of an IPSW file, instead of the version this was tested with
    [switch]$NoStart,
    [switch]$DeveloperTools # The extensions of Visual Studio, Visual Studio Code and the JetBrains IDEs, and Xcode in the VMs for them and vmacmctl's xcode commands
)
$root = Split-Path $PSScriptRoot

# How good a folder is for macOS: 2 if it's on a fast drive, 1 if it's on a slow one, 0 if it can't be there.
function Measure-Folder([string]$Folder) {
    if ($Folder -notmatch '^[A-Za-z]:[\x20-\x7e]{1,70}$' -or $Folder -match '[,;%!"\[\]]') { return 0 } # QEMU needs a plain path.
    foreach ($cloud in $env:OneDrive, $env:OneDriveConsumer, $env:OneDriveCommercial) {
        if ($cloud -and "$Folder\".StartsWith("$cloud\", 'OrdinalIgnoreCase')) { return 0 } # It would upload all of macOS.
    }
    $drive = New-Object IO.DriveInfo $Folder
    # 100 GB: the download, the disk of the VM, and a copy of it until macOS has started for the first time.
    if (-not $drive.IsReady -or $drive.DriveFormat -notin 'NTFS', 'ReFS' -or $drive.AvailableFreeSpace -lt 100GB) { return 0 }
    $number = (Get-Partition -DriveLetter $Folder[0] -ErrorAction SilentlyContinue).DiskNumber
    $disk = Get-PhysicalDisk -ErrorAction SilentlyContinue | Where-Object { $_.DeviceId -eq $number }
    if ($disk.MediaType -eq 'HDD') { 1 } else { 2 }
}

# macOS goes into this folder. If that's a bad place, it goes to the best drive of this PC, and data.txt remembers where. A data
# folder with no installation in it, as a program of vMac-M started from the project's own folder leaves with its log, decides nothing.
if (-not (Test-Path "$root\data.txt") -and -not (Test-Path "$root\data\programs") -and -not (Test-Path "$root\data\bin") -and
    -not (Test-Path "$root\data\vms")) {
    $drives = [IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq 'Fixed' -and $_.IsReady } |
        Sort-Object { $_.Name -ne "$env:SystemDrive\" }, { -$_.AvailableFreeSpace }
    $best = 0
    foreach ($folder in @("$root\data") + @($drives | ForEach-Object { "$($_.Name)vMac-M" })) {
        $score = Measure-Folder $folder
        if ($score -gt $best) { $best = $score; $place = $folder }
    }
    if (-not $best) {
        Write-Host "`nmacOS needs a drive with NTFS and 100 GB of free space. It gives half of that back once it is set up." -ForegroundColor Red
        exit 1
    }
    if ($place -ne "$root\data") {
        [IO.File]::WriteAllText("$root\data.txt", $place)
        Write-Host "macOS goes to $place, as this folder is not a good place for it."
    }
    if ($best -eq 1) { Write-Host 'This PC has no SSD with 100 GB of free space. macOS is slow on a hard disk.' -ForegroundColor Yellow }
}

. "$PSScriptRoot\common.ps1"
$bin = "$data\bin"

function Write-Step([string]$Text) { Write-Host "`n$Text" -ForegroundColor Cyan }

function Test-Computer {
    if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or [Environment]::OSVersion.Version.Build -lt 19041) {
        throw 'This needs a PC with an Intel or AMD processor and Windows 11, or Windows 10 version 2004 or later.'
    }
    $memory = [Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
    if ($memory -lt 15) { throw "macOS needs a PC with 16 GB of memory. This one has $memory GB." }
}

# A ZIP file of the dist folder, checked against its checksum. Returns the checksum, or nothing where it is installed already.
function Test-Zip([string]$Zip, [string]$Marker) {
    if (-not (Test-Path $Zip)) { throw "The dist folder has no $(Split-Path $Zip -Leaf). Build it first: build\Build.cmd" }
    $expected = ([IO.File]::ReadAllText("$Zip.sha256") -split ' ')[0]
    if ((Get-Content $Marker -ErrorAction SilentlyContinue) -eq $expected) { return }
    if ((Get-FileHash $Zip).Hash -ne $expected) { throw "dist\$(Split-Path $Zip -Leaf) is damaged. Download vMac-M again." }
    $expected
}

function Expand-Into([string]$Zip, [string]$Folder) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path "$Folder.new") { Remove-Item "$Folder.new" -Recurse }
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, "$Folder.new")
    if (Test-Path $Folder) { Remove-Item $Folder -Recurse }
    Move-Item "$Folder.new" $Folder
}

# Unpacks the programs if they aren't there yet or a newer version came.
function Install-Programs {
    $zip = "$root\dist\programs.zip"
    $expected = Test-Zip $zip "$programs\version.txt"
    if (-not $expected) { return }
    if (Get-Process qemu-system-aarch64 -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$programs\*" }) {
        throw 'macOS is running. Shut it down first.'
    }
    Expand-Into $zip $programs
    New-Item -ItemType Directory -Force "$data\ambrosia", "$data\installers" | Out-Null
    # The firmware of these programs, in place of any other build's.
    Get-ChildItem "$data\ambrosia" -Filter 'ambrosia-*.bin' | Remove-Item
    Copy-Item "$programs\ambrosia-*.bin" "$data\ambrosia"
    [IO.File]::WriteAllText("$programs\version.txt", $expected)
}

# vMac-M's programs for Windows (the Control Center, vmacmctl, vmacmsrvctl, the service) and its tools for macOS.
function Install-Tools {
    $zip = "$root\dist\tools.zip"
    $expected = Test-Zip $zip "$bin\version.txt"
    if (-not $expected) { return $false }
    $service = Get-Service vMacM -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Stopped') {
        throw "vMac-M's service runs. Stop it first, in a terminal you opened as administrator: vmacmsrvctl service stop"
    }
    # Programs of data\bin that the update would have to stop (Visual Studio's language server, a terminal's command)
    # are named before anything stops: the app and its USB devices' bridges go and come back on their own.
    $busy = @(Get-CimInstance Win32_Process -Filter "Name='vmacmctl.exe' or Name='vmacmsrvctl.exe' or Name='vMacService.exe'" |
        Where-Object { $_.ExecutablePath -like "$bin\*" -and $_.CommandLine -notmatch '\susb-bridge\s' })
    if ($busy) {
        throw "Programs of vMac-M still run: $(($busy | ForEach-Object { "$([IO.Path]::GetFileNameWithoutExtension($_.Name)) ($($_.ProcessId))" }) -join ', '). " +
            'Close Visual Studio and the terminals that use vmacmctl, or wait until they are done, then run Install.cmd again.'
    }
    # The app runs from data\bin: it quits, and starts again after the update. VMs run on.
    $apps = @(Get-Process vMac-M -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$bin\*" })
    if ($apps) {
        Send-App @{ command = 'quit'; force = $true }
        foreach ($app in $apps) { if (-not $app.WaitForExit(15000)) { $app | Stop-Process -Force } }
    }
    # USB devices in VMs pass through programs of data\bin: they go back to Windows first. The app gives running VMs
    # the devices they take at their start again, once it runs anew.
    if (Get-Process vmacmctl -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$bin\*" }) {
        & "$bin\vmacmctl.exe" usb-release 2>$null
        Start-Sleep -Milliseconds 500
    }
    $busy = @(Get-Process vmacmctl, vmacmsrvctl, vMacService -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$bin\*" })
    if ($busy) {
        # One started meanwhile: the app comes back as it was, and the update waits for another run.
        if ($apps) { Start-Process "$bin\vMac-M.exe" -ArgumentList '--tray' }
        throw "Programs of vMac-M still run: $(($busy | ForEach-Object { "$($_.ProcessName) ($($_.Id))" }) -join ', '). " +
            'Close Visual Studio and the terminals that use vmacmctl, or wait until they are done, then run Install.cmd again.'
    }
    Expand-Into $zip $bin
    [IO.File]::WriteAllText("$bin\version.txt", $expected)
    $true
}

# A request to the running vMac-M app, through its pipe.
function Send-App([hashtable]$Request) {
    $pipe = New-Object IO.Pipes.NamedPipeClientStream '.', "vMac-M.app.$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)", 'InOut'
    try {
        $pipe.Connect(2000)
        $writer = New-Object IO.StreamWriter $pipe
        $writer.WriteLine((ConvertTo-Json $Request -Compress))
        $writer.Flush()
        [void](New-Object IO.StreamReader $pipe).ReadLine()
    } catch {
        # no app runs
    } finally { $pipe.Dispose() }
}

try {
    Write-Step 'Checking this PC'
    Test-Computer
    Install-Programs
    $updated = Install-Tools
    [IO.File]::WriteAllText("$data\root.txt", $root)
    # vmacmctl, vmacmsrvctl and the PowerShell module in every terminal, with Tab completion; the app in the Start menu and at sign-in
    & "$bin\vmacmsrvctl.exe" setup
    if ($LASTEXITCODE) { throw 'vMac-M could not set itself up. The reason is above.' }
    if ($DeveloperTools) {
        Write-Step 'Setting up the developer tools'
        & "$bin\vmacmsrvctl.exe" set --developer-tools on
        if ($LASTEXITCODE) { throw 'vMac-M could not set up its developer tools. The reason is above.' }
    }
    Update-VmList

    if (Test-Path "$data\vms\$Name\ready.txt") {
        Write-Host "`nmacOS is installed and has the current programs." -ForegroundColor Green
        if ($updated) { Start-Process "$bin\vMac-M.exe" -ArgumentList '--tray' }
        exit
    }
    Write-Step 'Installing macOS'
    $create = @('create', $Name)
    if ($Macos) { $create += @('--ipsw', $Macos) }
    & "$bin\vmacmctl.exe" @create
    if ($LASTEXITCODE) { throw 'The installation stopped. The reason is above. Run Install.cmd again to go on from there.' }

    # vmacmctl create said that macOS is ready, and what to skip in its setup.
    if ($NoStart) {
        Write-Host "`nStart it with the new shortcut on your desktop, or in vMac-M's Control Center." -ForegroundColor Green
    } else {
        Write-Host "`nmacOS starts in its own window. Later, start it with the new shortcut on your desktop, or in vMac-M's Control Center." -ForegroundColor Green
        Start-Process "$bin\vMac-M.exe" -ArgumentList 'start', $Name
    }
} catch {
    Write-Host "`n$_" -ForegroundColor Red
    exit 1
}
