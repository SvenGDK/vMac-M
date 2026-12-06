# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

#requires -Version 7.0
# Connects the iPhone plugged into this PC to the running macOS, until you press Ctrl+C or close this window. Windows asks for
# approval because the phone needs a different USB driver meanwhile. connect.ps1 starts this.
param([string]$Vm)
. "$(Split-Path $PSScriptRoot)\scripts\common.ps1"
$Host.UI.RawUI.WindowTitle = 'iPhone in macOS'
$tools = "$data\iphone"

function Remove-Phone {
    foreach ($command in 'device_del', 'chardev-remove') {
        foreach ($attempt in 1..20) {
            try { Send-Qemu $Vm @{ execute = $command; arguments = @{ id = 'iphone' } }; break }
            catch { if ("$_" -notmatch 'busy') { break }; Start-Sleep -Milliseconds 250 }
        }
    }
}

# Apple Devices keeps the phone busy in the background, and Windows can't switch the driver of a busy device. Once that has
# failed, the device refuses further switches until the phone is plugged in again.
function Test-PhoneReady {
    $phone = Get-PnpDevice -PresentOnly | Where-Object InstanceId -Like 'USB\VID_05AC&PID_12A8\*' | Select-Object -First 1
    if ($phone -and $phone.ClassGuid -ne '{88bae032-5a81-49f0-bc3d-a4ff138216d6}') {
        throw 'Windows has no driver from Apple for this iPhone. Install the app Apple Devices from the Microsoft Store, and plug the phone in again.'
    }
    $phone -and -not (Get-PnpDeviceProperty -InstanceId $phone.InstanceId -KeyName DEVPKEY_Device_IsRebootRequired).Data
}

try {
    $qemu = Get-Qemu $Vm
    if (-not $qemu) { throw "Start macOS first: vMac start $Vm" }
    if (Get-Process AppleDevices -ErrorAction Ignore) { throw 'Close the Apple Devices app first.' }
    $background = Get-Process AppleMobileDeviceLauncher, AppleMobileDeviceProcess -ErrorAction Ignore
    if ($background) { $background | Stop-Process; Start-Sleep 8 } # Apple's driver reconnects the phone once after this.
    if (-not (Test-PhoneReady)) {
        Write-Host 'Plug in the iPhone. If it is already plugged in, unplug it first.'
        while (-not (Test-PhoneReady)) { Start-Sleep 1 }
    }

    $start = [Diagnostics.ProcessStartInfo]::new("$tools\python\python.exe")
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    foreach ($argument in "$PSScriptRoot\forward.py", '--driver-dir', "$tools\libusb\libusb-win32-bin-1.4.0.2\bin\amd64",
        '--qemu-pid', "$($qemu.Id)") { $start.ArgumentList.Add($argument) }

    Write-Host 'Unlock the iPhone and approve the Windows prompt.'
    $helper = [Diagnostics.Process]::Start($start)
    $errors = $helper.StandardError.ReadToEndAsync()
    $attached = $false
    try {
        $line = $helper.StandardOutput.ReadLineAsync()
        while (-not $line.Wait(300)) { }
        if ($line.Result) {
            Remove-Phone # left over if an earlier session was cut off
            Send-Qemu $Vm @{ execute = 'chardev-add'; arguments = @{ id = 'iphone'; backend = @{ type = 'socket'; data = @{ server = $false
                        addr = @{ type = 'inet'; data = @{ host = '127.0.0.1'; port = "$((ConvertFrom-Json $line.Result).port)" } } } } } }
            $attached = $true
            Send-Qemu $Vm @{ execute = 'device_add'; arguments = @{ driver = 'usb-redir'; chardev = 'iphone'; id = 'iphone'; bus = 'usb-bus.0' } }
            Write-Host 'The iPhone is connected to macOS. Press Ctrl+C to give it back to Windows.'
        }
        while (-not $helper.WaitForExit(300)) { }
    } finally {
        Write-Host 'Giving the iPhone back to Windows...'
        $helper.StandardInput.Close() # The helper then restores the driver. The same happens if this script is killed.
        if ($attached) { Remove-Phone }
        if (-not $helper.WaitForExit(130000)) { Write-Warning 'Windows is still restoring the driver.' }
        elseif ($helper.ExitCode) { throw $errors.Result.Trim() }
        else { Write-Host 'Done.' }
    }
} catch { Write-Host "`n$_" -ForegroundColor Red }
Read-Host "`nPress Enter to close this window"
