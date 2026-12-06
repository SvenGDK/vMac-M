# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# What the other scripts share.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
# The programs, macOS and everything else that isn't part of the project. data.txt names the folder if it is somewhere else.
$data = "$root\data"
if (Test-Path "$root\data.txt") { $data = [IO.File]::ReadAllText("$root\data.txt").Trim() }
$programs = "$data\programs"
$env:REIMS_CTL_DATA_DIR = $data
$env:REIMS_CTL_CONFIG_DIR = "$data\config"
$env:XDG_CACHE_HOME = "$data\cache"
$env:REIMS_CTL_QEMU = "$programs\qemu-system-aarch64.exe"

# Runs reims-ctl, which makes and starts the VMs.
function Invoke-Reims {
    & "$programs\reims-ctl.exe" @args
    if ($LASTEXITCODE) { throw "reims-ctl $($args[0]) did not work. The reason is above." }
}

# The QEMU that runs this VM, if it runs.
function Get-Qemu([string]$Vm) {
    $id = Get-Content "$data\vms\$Vm\qemu.pid" -ErrorAction SilentlyContinue
    if ($id) { Get-Process -Id $id -ErrorAction SilentlyContinue | Where-Object ProcessName -eq 'qemu-system-aarch64' }
}

# reims-ctl has a list of where the VMs are. This writes it anew, as the folder may have been moved.
function Update-VmList {
    New-Item -ItemType Directory -Force "$data\config", "$data\vms" | Out-Null
    $list = foreach ($settings in Get-ChildItem "$data\vms\*\vm.toml") {
        "[[vm]]`nname = `"$($settings.Directory.Name)`"`ndir = `"$($settings.DirectoryName.Replace('\', '\\'))`"`n"
    }
    [IO.File]::WriteAllText("$data\config\vms.toml", $list -join "`n")
}

# Sends commands to the QEMU of a running VM.
function Send-Qemu([string]$Vm, [object[]]$Messages) {
    $command = (Get-CimInstance Win32_Process -Filter "ProcessId=$((Get-Qemu $Vm).Id)").CommandLine
    $file = [regex]::Match($command, 'unix:([^,"]+),server').Groups[1].Value
    if ('Net.Sockets.UnixDomainSocketEndPoint' -as [type]) {
        $address = New-Object Net.Sockets.UnixDomainSocketEndPoint $file
    } else {
        # Windows PowerShell has no address for this kind of socket, so this brings one.
        if (-not ('VMacM.SocketFile' -as [type])) {
            Add-Type -TypeDefinition @'
using System.Net;
using System.Net.Sockets;
using System.Text;
namespace VMacM {
    public class SocketFile : EndPoint {
        readonly byte[] path;
        public SocketFile(string path) { this.path = Encoding.UTF8.GetBytes(path); }
        public override AddressFamily AddressFamily { get { return AddressFamily.Unix; } }
        public override SocketAddress Serialize() {
            var address = new SocketAddress(AddressFamily.Unix, path.Length + 3);
            for (int i = 0; i < path.Length; i++) address[i + 2] = path[i];
            return address;
        }
    }
}
'@
        }
        $address = New-Object VMacM.SocketFile $file
    }
    $socket = New-Object Net.Sockets.Socket ([Net.Sockets.AddressFamily]::Unix), ([Net.Sockets.SocketType]::Stream), 0
    $socket.ReceiveTimeout = 10000
    $socket.Connect($address)
    $stream = New-Object Net.Sockets.NetworkStream $socket, $true
    try {
        $reader = New-Object IO.StreamReader $stream
        $writer = New-Object IO.StreamWriter $stream
        $writer.AutoFlush = $true
        [void]$reader.ReadLine()
        foreach ($message in @(@{ execute = 'qmp_capabilities' }) + $Messages) {
            $writer.WriteLine((ConvertTo-Json $message -Compress -Depth 9))
            do { $reply = ConvertFrom-Json $reader.ReadLine() } while ($reply.event)
            if ($reply.error) { throw $reply.error.desc }
        }
    } finally { $stream.Close() }
}
