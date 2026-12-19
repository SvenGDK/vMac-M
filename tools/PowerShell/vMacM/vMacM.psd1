# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

@{
    RootModule           = 'vMacM.psm1'
    ModuleVersion        = '1.0.0'
    GUID                 = 'b31ef339-f519-4884-8261-d1429f4699a0'
    Author               = 'SvenGDK'
    CompanyName          = 'SvenGDK'
    Copyright            = 'Copyright (C) 2026 SvenGDK. Free software under the GNU General Public License, version 2 or later (GPL-2.0-or-later).'
    Description          = "vMac-M's macOS VMs as objects in PowerShell: list, start, stop and change them, run commands in macOS, copy files between Windows and macOS, take snapshots and backups, give VMs USB devices, run a build agent's jobs in one-time clones of a template, set up runners for CI, and build, test and run Xcode projects of Windows. The cmdlets work through vMac-M's tools vmacmctl.exe and vmacmsrvctl.exe."
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FormatsToProcess     = @('vMacM.Format.ps1xml')
    FunctionsToExport    = @(
        'Get-VMac', 'Start-VMac', 'Stop-VMac', 'Restart-VMac', 'Reset-VMac', 'Suspend-VMac', 'Resume-VMac', 'Show-VMac',
        'New-VMac', 'Copy-VMac', 'Remove-VMac', 'Set-VMac',
        'Add-VMacSharedFolder', 'Set-VMacSharedFolder', 'Remove-VMacSharedFolder',
        'Add-VMacSmartCard', 'Remove-VMacSmartCard', 'Add-VMacDrive', 'Remove-VMacDrive',
        'Invoke-VMacCommand', 'Enter-VMac', 'Install-VMacTools',
        'Save-VMacScreenshot', 'Measure-VMacGraphics', 'Copy-VMacItem', 'Open-VMacFile', 'Start-VMacApp',
        'Get-VMacOpenWith', 'Get-VMacApp', 'Add-VMacOpenWith', 'Remove-VMacOpenWith',
        'Get-VMacKeymapRule', 'Add-VMacKeymapRule', 'Remove-VMacKeymapRule', 'Reset-VMacKeymap',
        'Get-VMacSnapshot', 'New-VMacSnapshot', 'Restore-VMacSnapshot', 'Remove-VMacSnapshot',
        'Compress-VMac', 'Expand-VMac', 'Backup-VMac', 'Get-VMacBackup', 'Restore-VMac',
        'Get-VMacUsbDevice', 'Connect-VMacUsbDevice', 'Disconnect-VMacUsbDevice', 'Unregister-VMacUsbDevice',
        'Get-VMacHost', 'Get-VMacDisk', 'Get-VMacSmartCardReader', 'Set-VMacHost',
        'Clear-VMacDisk', 'Clear-VMacMemory', 'Save-VMacMedia', 'Convert-VMacMedia',
        'Test-VMacInstallation', 'Get-VMacWsl', 'Install-VMacWsl', 'Uninstall-VMacWsl',
        'Invoke-VMacJob', 'Get-VMacStandby', 'New-VMacStandby', 'Remove-VMacStandby', 'Initialize-VMacSimulator',
        'New-VMacTemplate', 'Install-VMacRunner',
        'Get-VMacRunner', 'Add-VMacRunner', 'Set-VMacRunner', 'Remove-VMacRunner', 'Test-VMacRunner', 'New-VMacGitLabRunnerConfig',
        'Get-VMacApi', 'Enable-VMacApi', 'Disable-VMacApi', 'Get-VMacApiToken', 'New-VMacApiToken', 'Invoke-VMacApi',
        'Invoke-VMacBuild', 'Test-VMacProject', 'Start-VMacProject', 'Clear-VMacBuild', 'Export-VMacArchive',
        'Get-VMacDestination', 'Get-VMacScheme', 'Get-VMacXcode', 'Get-VMacTest',
        'New-VMacProject', 'Open-VMacProject', 'Sync-VMacProject',
        'Get-VMacSimulator', 'Start-VMacSimulator', 'Stop-VMacSimulator', 'Reset-VMacSimulator', 'Save-VMacSimulatorScreenshot',
        'Send-VMacSimulatorNotification', 'Set-VMacSimulator', 'Save-VMacSimulatorVideo', 'Open-VMacSimulatorUrl',
        'Install-VMacSimulatorApp', 'Uninstall-VMacSimulatorApp', 'Start-VMacSimulatorApp', 'Stop-VMacSimulatorApp',
        'Get-VMacLog'
    )
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    FileList             = @('vMacM.psd1', 'vMacM.psm1', 'vMacM.Format.ps1xml', 'en-US\about_vMacM.help.txt')
    PrivateData          = @{
        PSData = @{
            Tags       = @('vMac-M', 'macOS', 'VM', 'QEMU', 'Xcode', 'CI', 'Windows')
            LicenseUri = 'https://www.gnu.org/licenses/old-licenses/gpl-2.0.html'
        }
    }
}
