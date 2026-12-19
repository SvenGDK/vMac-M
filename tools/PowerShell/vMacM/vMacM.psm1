# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# vMacM: vMac-M's VMs as objects in PowerShell's pipeline. The cmdlets run vmacmctl.exe and
# vmacmsrvctl.exe and make objects, progress, warnings and errors of what those say. They work
# in Windows PowerShell 5.1 and PowerShell 7 alike.
#
# One file, as an import reads it in a fifth of the time that parts in folders take. Its
# sections, in this order: running the tools; objects of their JSON; what the cmdlets share; the
# cmdlets for VMs, their devices, macOS, snapshots, archives and backups, USB devices, this PC,
# build agents and Xcode projects; Tab completion; the list of what the module exports.

Set-StrictMode -Version 2.0

# Where the module is: the tools are two folders above it where Install.cmd put both.
$script:VMacModuleRoot = $PSScriptRoot

# ==================================================================================================
# Finds vmacmctl.exe and vmacmsrvctl.exe, runs them, and turns what they say into PowerShell's
# output, progress, warnings and errors. Every cmdlet of the module works through this section.
# ==================================================================================================

$script:VMacUtf8 = New-Object System.Text.UTF8Encoding $false
$script:VMacBin = $null

# ---------------------------------------------------------------------------- finding the tools

function Find-VMacBin {
    # The folder with vMac-M's tools, from the first of four places that has vmacmctl.exe:
    # VMACM_BIN, the folder two above the module (where Install.cmd puts both), the folder
    # vMac-M's developer tools register, the PATH. VMACM_BIN is a decision: a folder without
    # the tools is an error there, not a reason to look further.
    param(
        [string]$EnvironmentBin,
        [string]$ModuleFolder,
        [string]$RegisteredBin,
        [string[]]$PathFolders
    )
    if (-not [string]::IsNullOrWhiteSpace($EnvironmentBin)) {
        $folder = $EnvironmentBin.Trim().Trim('"')
        return [pscustomobject]@{
            Folder = $folder
            Source = 'VMACM_BIN'
            Found  = [System.IO.File]::Exists((Join-Path $folder 'vmacmctl.exe'))
        }
    }
    $candidates = New-Object System.Collections.Generic.List[object]
    if ($ModuleFolder) {
        $parent = Split-Path -Path $ModuleFolder -Parent
        if ($parent) {
            $above = Split-Path -Path $parent -Parent
            if ($above) { $candidates.Add(@($above, 'module')) }
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($RegisteredBin)) { $candidates.Add(@($RegisteredBin.Trim(), 'registry')) }
    foreach ($folder in @($PathFolders)) {
        if (-not [string]::IsNullOrWhiteSpace($folder)) { $candidates.Add(@($folder.Trim().Trim('"'), 'PATH')) }
    }
    foreach ($candidate in $candidates) {
        $exists = $false
        try { $exists = [System.IO.File]::Exists((Join-Path $candidate[0] 'vmacmctl.exe')) } catch { $exists = $false }
        if ($exists) {
            return [pscustomobject]@{ Folder = $candidate[0]; Source = $candidate[1]; Found = $true }
        }
    }
    return $null
}

function Get-VMacBin {
    # VMACM_BIN is read at each call, as tests and scripts change it; the other places are looked
    # through once, and again when the tools left the folder found then.
    if (-not [string]::IsNullOrWhiteSpace($env:VMACM_BIN)) {
        return Find-VMacBin -EnvironmentBin $env:VMACM_BIN
    }
    if ($script:VMacBin -and [System.IO.File]::Exists((Join-Path $script:VMacBin.Folder 'vmacmctl.exe'))) {
        return $script:VMacBin
    }
    # Beside the module first, where Install.cmd put both: then nothing else is asked.
    $script:VMacBin = Find-VMacBin -ModuleFolder $script:VMacModuleRoot
    if ($null -eq $script:VMacBin) {
        $registered = $null
        try { $registered = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\vMac-M', 'Bin', $null) } catch { $registered = $null }
        $script:VMacBin = Find-VMacBin -RegisteredBin ([string]$registered) -PathFolders ("$env:PATH" -split ';')
    }
    return $script:VMacBin
}

function Get-VMacToolPath {
    # The whole path of vmacmctl.exe or vmacmsrvctl.exe; an error of the calling cmdlet where it is missing.
    param($Cmdlet, [string]$Tool, $Bin = (Get-VMacBin))
    $message = $null
    if ($null -eq $Bin) {
        $message = "The module can't find $Tool.exe. Run vMac-M's Install.cmd, or set the environment variable VMACM_BIN to the folder with vMac-M's tools."
    }
    elseif (-not $Bin.Found) {
        $message = "VMACM_BIN names $($Bin.Folder), which has no vmacmctl.exe. Set it to the folder with vMac-M's tools, or remove it."
    }
    else {
        $path = Join-Path $Bin.Folder "$Tool.exe"
        if ([System.IO.File]::Exists($path)) { return $path }
        $message = "$($Bin.Folder) has no $Tool.exe. Run vMac-M's Install.cmd again: it puts both tools there."
    }
    $Cmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId 'VMacToolNotFound' -Category ObjectNotFound -Target "$Tool.exe"))
}

# ---------------------------------------------------------------------------------------- errors

function New-VMacError {
    # An error record with the message a person reads and an ID a script tests.
    param(
        [string]$Message,
        [string]$ErrorId,
        [System.Management.Automation.ErrorCategory]$Category = [System.Management.Automation.ErrorCategory]::InvalidOperation,
        $Target,
        [string]$Tool,
        [string[]]$Arguments,
        $ExitCode
    )
    $type = switch ($Category) {
        'ObjectNotFound'   { 'System.Management.Automation.ItemNotFoundException' }
        'InvalidArgument'  { 'System.ArgumentException' }
        'OperationTimeout' { 'System.TimeoutException' }
        'OperationStopped' { 'System.OperationCanceledException' }
        default            { 'System.InvalidOperationException' }
    }
    $exception = New-Object $type $Message
    if ($Tool) { $exception.Data['Tool'] = $Tool }
    if ($null -ne $Arguments) { $exception.Data['Arguments'] = $Arguments }
    if ($null -ne $ExitCode) { $exception.Data['ExitCode'] = [int]$ExitCode }
    New-Object System.Management.Automation.ErrorRecord $exception, $ErrorId, $Category, $Target
}

function Get-VMacFailure {
    # What kind of failure an exit code and the tool's words are: the ID and category of its error.
    # The patterns are the tools' own sentences (Vm.cs, vmacmctl\Program.cs); where they don't fit,
    # the failure is the plain kind.
    param([int]$ExitCode, [string]$Message)
    if ($Message -match '(^|\n)There is no (VM|VM or template|template or VM|template|archived VM) named ') {
        return [pscustomobject]@{ ErrorId = 'VMNotFound'; Category = [System.Management.Automation.ErrorCategory]::ObjectNotFound }
    }
    if ($Message -match '(^|\n)There is no runner named ') {
        return [pscustomobject]@{ ErrorId = 'VMacRunnerNotFound'; Category = [System.Management.Automation.ErrorCategory]::ObjectNotFound }
    }
    if ($Message -match ' is not running[.:]') {
        return [pscustomobject]@{ ErrorId = 'VMNotRunning'; Category = [System.Management.Automation.ErrorCategory]::InvalidOperation }
    }
    if ($ExitCode -eq 2) {
        return [pscustomobject]@{ ErrorId = 'VMacUsage'; Category = [System.Management.Automation.ErrorCategory]::InvalidArgument }
    }
    if ($ExitCode -eq 130) {
        return [pscustomobject]@{ ErrorId = 'VMacStopped'; Category = [System.Management.Automation.ErrorCategory]::OperationStopped }
    }
    return [pscustomobject]@{ ErrorId = 'VMacFailed'; Category = [System.Management.Automation.ErrorCategory]::InvalidOperation }
}

function Get-VMacFailureMessage {
    # The tool's own words about a failure: its error lines without the line of usage, which
    # shows the command line of the tool and not of the cmdlet, and without the steps it took
    # before it failed ("Starting macOS...").
    param([string]$Tool, [string[]]$Arguments, [int]$ExitCode, [string[]]$ErrorLines, [string[]]$OutputLines)
    $lines = @($ErrorLines | Where-Object { $_ -and $_.Trim() -and $_ -notmatch '^Usage: vmacm(srv)?ctl ' } |
        ForEach-Object { $_ -replace '^vmacm(srv)?ctl : error : ', '' })
    $words = @($lines | Where-Object { -not $_.EndsWith('...') })
    if ($words.Count -gt 0) { return ($words -join [Environment]::NewLine) }
    if ($lines.Count -gt 0) { return ($lines -join [Environment]::NewLine) }
    $command = if ($Arguments) { "$Tool $($Arguments[0])" } else { $Tool }
    $last = @($OutputLines | Where-Object { $_ -and $_.Trim() }) | Select-Object -Last 1
    if ($last) { return "$command ended with exit code $ExitCode. Its last line: $last" }
    return "$command ended with exit code $ExitCode and said nothing."
}

# ------------------------------------------------------------------------------ command lines

function ConvertTo-VMacArgument {
    # One argument as Windows' programs read their command line: in quotes where it has spaces or
    # quotes or is empty, with backslashes before a quote doubled.
    param([string]$Argument)
    if ($Argument -ne '' -and $Argument -notmatch '[\s"]') { return $Argument }
    return '"' + (($Argument -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

function ConvertTo-VMacCommandLine {
    param([string[]]$Arguments)
    return (@($Arguments | ForEach-Object { ConvertTo-VMacArgument $_ }) -join ' ')
}

function Resolve-VMacPath {
    # A path as the tools read it: whole, counted from PowerShell's current folder, which is not
    # always the current folder of its process.
    param($Cmdlet, [string]$Path)
    try {
        $provider = $null
        $drive = $null
        $full = $Cmdlet.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path, [ref]$provider, [ref]$drive)
        if ($provider.Name -eq 'FileSystem') { return $full }
    }
    catch {
        # A path PowerShell can't read as one of its own goes to .NET below.
        $full = $null
    }
    $base = $Cmdlet.SessionState.Path.CurrentFileSystemLocation.ProviderPath
    return [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($base, $Path))
}

function Get-VMacWorkingFolder {
    param($Cmdlet)
    $folder = $null
    try { $folder = $Cmdlet.SessionState.Path.CurrentFileSystemLocation.ProviderPath } catch { $folder = $null }
    if ($folder -and [System.IO.Directory]::Exists($folder)) { return $folder }
    return [Environment]::CurrentDirectory
}

function Test-VMacConsole {
    # Whether this PowerShell has a console the tools can share. Through it Ctrl+C reaches a tool,
    # which then ends what it started in macOS. Without one, a tool gets no window of its own.
    if ($Host.Name -eq 'ConsoleHost') { return $true }
    try {
        $null = [Console]::Title
        return $true
    }
    catch {
        return $false
    }
}

# --------------------------------------------------------------------------- running the tools

function Write-VMacStep {
    # Moves PowerShell's progress display where a line a tool printed is a step: "Copying the
    # disk: 40%", "Starting macOS...". With -Phrases, for a command whose steps are phrases
    # ("Putting the files in place") and whose last words are a sentence, every line that does
    # not end as a sentence is a step too. Returns whether the line was one.
    param([string]$Line, [string]$Activity, [switch]$Phrases)
    if ($Line -match '^(?<text>.*\S): (?<percent>\d{1,3})%$') {
        Write-Progress -Activity $Activity -Status $Matches['text'] -PercentComplete ([Math]::Min(100, [int]$Matches['percent']))
        return $true
    }
    if ($Line.EndsWith('...')) {
        Write-Progress -Activity $Activity -Status $Line.Substring(0, $Line.Length - 3)
        return $true
    }
    if ($Phrases -and $Line.Trim() -and $Line -notmatch '[.!?]\s*$') {
        Write-Progress -Activity $Activity -Status $Line.Trim()
        return $true
    }
    return $false
}

function Invoke-VMacTool {
    # Runs vmacmctl or vmacmsrvctl to its end and returns its exit code and its lines.
    #
    #   -Cmdlet     the calling cmdlet's $PSCmdlet: errors are that cmdlet's errors
    #   -Activity   shows the lines as they come: steps in the progress display, the others as
    #               information; without it the lines are only collected (lists as JSON)
    #   -Phrases    with -Activity: the tool's steps are phrases without dots or percent, and
    #               only its sentences are information ("vmacmctl copy")
    #   -Take       a script block that says of a line whether the cmdlet makes something of it
    #               itself; such a line is collected and not shown
    #   -Note       a script block that says of a line of the tool's error output whether it is a
    #               note about what the tool does: such a line shows at once as information, and
    #               is no warning after the tool succeeded and no part of an error's message
    #   -Step       with -Activity: a script block that says of a line of the tool's error output
    #               whether it is a step in words that end with no dots ("Starting job-1a2b3c"):
    #               such a line moves the progress display, as a step that ends with dots does
    #   -OnOutput   a script block that gets each line of output as it comes, instead of the
    #               above; it must print nothing itself
    #   -OnError    a script block that gets each line of the tool's error output as it comes,
    #               instead of the above, for a tool that passes on what a job prints as errors;
    #               it must print nothing itself
    #   -InputBytes what the tool reads as its input
    #   -NoThrow    the caller reads the exit code and the error lines itself
    #
    # The script blocks run inside this function: they use variables of the cmdlet only under
    # names this function has none of.
    #
    # A failure (exit code not 0) is a terminating error with the tool's own message.
    #
    # The tool gets pipes of its own and this module reads them, not PowerShell: its arguments
    # arrive as written whatever PowerShell's version does to quotes, its UTF-8 is read as UTF-8,
    # and a program it leaves behind (QEMU) can hold the pipes open without holding the cmdlet.
    param(
        $Cmdlet,
        [string]$Tool = 'vmacmctl',
        [string[]]$Arguments,
        [byte[]]$InputBytes,
        [string]$Activity,
        [switch]$Phrases,
        [scriptblock]$Take,
        [scriptblock]$Note,
        [scriptblock]$Step,
        [scriptblock]$OnOutput,
        [scriptblock]$OnError,
        [switch]$NoThrow,
        $Target,
        [int]$StopWaitMilliseconds = 5000
    )
    $path = Get-VMacToolPath -Cmdlet $Cmdlet -Tool $Tool
    $commandLine = ConvertTo-VMacCommandLine $Arguments
    Write-Verbose "$Tool $commandLine"

    $shareConsole = Test-VMacConsole
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $path
    $start.Arguments = $commandLine
    $start.WorkingDirectory = Get-VMacWorkingFolder $Cmdlet
    $start.UseShellExecute = $false
    $start.CreateNoWindow = -not $shareConsole
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $script:VMacUtf8
    $start.StandardErrorEncoding = $script:VMacUtf8

    $output = New-Object System.Collections.Generic.List[string]
    $errors = New-Object System.Collections.Generic.List[string]
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $start
    $finished = $false
    $showed = $false
    try {
        $null = $process.Start()
    }
    catch {
        $process.Dispose()
        $Cmdlet.ThrowTerminatingError((New-VMacError -Message "$path did not start: $($_.Exception.GetBaseException().Message)" `
                    -ErrorId 'VMacToolNotStarted' -Category ResourceUnavailable -Target $path -Tool $Tool -Arguments $Arguments))
    }
    try {
        # The input goes in beside the reading: a tool that prints before it reads holds neither.
        $writing = $null
        if ($null -ne $InputBytes -and $InputBytes.Length -gt 0) {
            $writing = $process.StandardInput.BaseStream.WriteAsync($InputBytes, 0, $InputBytes.Length)
        }
        else {
            $process.StandardInput.Close()
        }

        $readers = @($process.StandardOutput, $process.StandardError)
        $never = (New-Object 'System.Threading.Tasks.TaskCompletionSource[string]').Task
        $tasks = [System.Threading.Tasks.Task[]]@($readers[0].ReadLineAsync(), $readers[1].ReadLineAsync())
        $open = 2
        $quietSince = $null
        while ($open -gt 0) {
            if ($null -ne $writing -and $writing.IsCompleted) {
                # The tool may have ended without reading all of it: then there is nobody to close for.
                try { $process.StandardInput.Close() } catch { $writing = $null }
                $writing = $null
            }
            # A wait in short pieces, so that Ctrl+C and a stop of the pipeline get through.
            $index = [System.Threading.Tasks.Task]::WaitAny($tasks, 100)
            if ($index -lt 0) {
                if ($process.HasExited) {
                    # The tool ended and nothing more comes, yet a pipe is open: a program the tool
                    # started holds it, as QEMU does after "vmacmctl start". What the tool itself
                    # printed has arrived by now.
                    if ($null -eq $quietSince) { $quietSince = [DateTime]::UtcNow }
                    elseif (([DateTime]::UtcNow - $quietSince).TotalMilliseconds -ge 100) { break }
                }
                continue
            }
            $quietSince = $null
            $line = $null
            try { $line = $tasks[$index].Result } catch { $line = $null }
            if ($null -eq $line) {
                $open--
                $tasks[$index] = $never
                continue
            }
            $tasks[$index] = $readers[$index].ReadLineAsync()
            if ($index -eq 0) {
                if ($OnOutput) { & $OnOutput $line }
                else {
                    $output.Add($line)
                    if ($Activity) {
                        if (Write-VMacStep -Line $line -Activity $Activity -Phrases:$Phrases) { $showed = $true }
                        elseif ($line.Trim() -and -not ($Take -and (& $Take $line))) { Write-Host $line }
                    }
                }
            }
            elseif ($OnError) {
                & $OnError $line
            }
            elseif ($Activity -and (Write-VMacStep -Line $line -Activity $Activity)) {
                $showed = $true
            }
            elseif ($Activity -and $Step -and (& $Step $line)) {
                Write-Progress -Activity $Activity -Status $line.Trim()
                $showed = $true
            }
            elseif ($Note -and (& $Note $line)) {
                Write-Host $line
            }
            else {
                $errors.Add($line)
            }
        }
        $process.WaitForExit()
        $exitCode = $process.ExitCode
        $finished = $true
    }
    finally {
        if (-not $finished) {
            # Ctrl+C, or a later command of the pipeline has all it wants. Through a shared console
            # Ctrl+C reached the tool too: it gets a moment to end what it started in macOS.
            try {
                if (-not $process.HasExited) {
                    if ($shareConsole -and $StopWaitMilliseconds -gt 0) { $null = $process.WaitForExit($StopWaitMilliseconds) }
                    if (-not $process.HasExited) { $process.Kill() }
                }
            }
            catch {
                # It ended by itself between the two lines above.
                $finished = $true
            }
        }
        if ($showed) { Write-Progress -Activity $Activity -Completed }
        $process.Dispose()
    }

    $result = [pscustomobject]@{
        ExitCode    = $exitCode
        Output      = $output.ToArray()
        ErrorOutput = $errors.ToArray()
    }
    if ($NoThrow) { return $result }
    if ($exitCode -ne 0) {
        $message = Get-VMacFailureMessage -Tool $Tool -Arguments $Arguments -ExitCode $exitCode -ErrorLines $result.ErrorOutput -OutputLines $result.Output
        $failure = Get-VMacFailure -ExitCode $exitCode -Message $message
        $Cmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                    -Target $Target -Tool $Tool -Arguments $Arguments -ExitCode $exitCode))
    }
    # What a tool that succeeded says on its error output is a note for the person: Coherence
    # that needs the app, a device that can't come.
    foreach ($line in $result.ErrorOutput) {
        if ($line.Trim()) { Write-Warning $line }
    }
    return $result
}

function Invoke-VMacConsoleTool {
    # Runs a tool that needs the console itself: the SSH shell of "enter", a program of
    # "xcode-run" that reads the keyboard. PowerShell starts it, so the tool has the console
    # where the cmdlet's output goes to the console, and its lines are the cmdlet's output where
    # a script collects them. The exit code is in $LASTEXITCODE.
    param($Cmdlet, [string]$Tool = 'vmacmctl', [string[]]$Arguments, [switch]$ReadAsUtf8)
    $path = Get-VMacToolPath -Cmdlet $Cmdlet -Tool $Tool
    Write-Verbose "$Tool $(ConvertTo-VMacCommandLine $Arguments)"
    # The program's exit code is the program's to give: PowerShell, which from 7.4 on can be set
    # to make an error of each exit code but 0, makes none of it here.
    $PSNativeCommandUseErrorActionPreference = $false
    # Windows PowerShell, and PowerShell 7 where it is set to, paste arguments into the command
    # line as they are and put quotes around those with spaces only. The quotes go on here, in
    # the form each of the two leaves alone.
    $passing = Get-Variable -Name PSNativeCommandArgumentPassing -ValueOnly -ErrorAction Ignore
    $words = $Arguments
    if (-not $passing -or "$passing" -eq 'Legacy') {
        $quote = if ($PSVersionTable.PSVersion.Major -ge 6) { '\"' } else { '""' }
        $words = @($Arguments | ForEach-Object {
                if ($_ -ne '' -and $_ -notmatch '[\s"]') { $_ }
                else { '"' + (($_ -replace '(\\*)"', ('$1$1' + $quote)) -replace '(\\+)$', '$1$1') + '"' }
            })
    }
    $previousEncoding = $null
    try {
        if ($ReadAsUtf8) {
            # Where PowerShell reads the tool's output, it reads it as UTF-8, which the tools print.
            try {
                $previousEncoding = [Console]::OutputEncoding
                [Console]::OutputEncoding = $script:VMacUtf8
            }
            catch {
                $previousEncoding = $null
            }
        }
        & $path @words
    }
    finally {
        if ($null -ne $previousEncoding) {
            try { [Console]::OutputEncoding = $previousEncoding } catch { $previousEncoding = $null }
        }
    }
}

# ------------------------------------------------------------------------------------- JSON

$script:VMacJsonKeepsText = $null

function ConvertFrom-VMacJsonText {
    # The objects of JSON, one by one. Windows PowerShell hands a JSON list on as one object and
    # PowerShell 7 item by item; read into a variable first, both give the items.
    #
    # PowerShell 7 reads a text that is a time ("2026-12-06T21:20:52") as a date, which a name
    # or a note may be by chance. From 7.5 on it can be told not to; Get-Text sees to the others.
    param([string]$Text)
    if ($null -eq $script:VMacJsonKeepsText) {
        $script:VMacJsonKeepsText = (Get-Command -Name ConvertFrom-Json -CommandType Cmdlet).Parameters.ContainsKey('DateKind')
    }
    if ($script:VMacJsonKeepsText) { $data = ConvertFrom-Json -InputObject $Text -DateKind String -ErrorAction Stop }
    else { $data = ConvertFrom-Json -InputObject $Text -ErrorAction Stop }
    foreach ($item in $data) { $item }
}

# The form of JSON, for texts that may be JSON or lines of a job or a log. Only a text of this
# form is read as JSON: an error that is caught still stays in a person's $Error and
# -ErrorVariable, so a text such as "[3/12] Xcode" is not tried.
#
# A line: an object that begins with a name, or a list that begins with a value.
$script:VMacJsonLine = New-Object regex ('^\s*(?:\{\s*(?:\}|"(?>(?:[^"\\]+|\\.)*)"\s*:.*\})|' +
    '\[\s*(?:\]|(?:[{\["]|(?:-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null)(?=\s*[,\]])).*\]))\s*$')
# Several lines: one object from the first brace to the last, with the braces and brackets
# between them in pairs, and texts in quotes left alone.
$script:VMacJsonObject = New-Object regex '\A\s*\{(?>(?:(?>[^"{}\[\]]+)|"(?>(?:[^"\\]+|\\.)*)"|(?<open>[{\[])|(?<-open>[}\]]))*)(?(open)(?!))\}\s*\z'

function ConvertFrom-VMacJson {
    # The objects of a tool's JSON; an error of the calling cmdlet where the tool printed none.
    param($Cmdlet, [string]$Tool, [string[]]$Arguments, [string[]]$Lines)
    $text = (@($Lines) -join "`n").Trim()
    if (-not $text) { return }
    try {
        $items = @(ConvertFrom-VMacJsonText $text)
    }
    catch {
        $command = if ($Arguments) { "$Tool $($Arguments[0])" } else { $Tool }
        $Cmdlet.ThrowTerminatingError((New-VMacError -Message "$command did not print JSON, so its answer can't be read: $($_.Exception.Message)" `
                    -ErrorId 'VMacBadAnswer' -Category InvalidData -Target $command -Tool $Tool -Arguments $Arguments))
    }
    $items
}

function Get-VMacJson {
    # Runs a command that lists something with -j and returns the objects of its JSON.
    param($Cmdlet, [string]$Tool = 'vmacmctl', [string[]]$Arguments, $Target)
    $result = Invoke-VMacTool -Cmdlet $Cmdlet -Tool $Tool -Arguments $Arguments -Target $Target
    ConvertFrom-VMacJson -Cmdlet $Cmdlet -Tool $Tool -Arguments $Arguments -Lines $result.Output
}

function Get-Field {
    # A value of a tool's JSON by its name, or the fallback where this version of the tool
    # doesn't print it.
    param($Object, [string]$Name, $Default = $null)
    if ($null -eq $Object) { return $Default }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -ne $property -and $null -ne $property.Value) { return $property.Value }
    return $Default
}

function Get-Text {
    # A text of a tool's JSON by its name; "" where the tool prints none. Where PowerShell 7 has
    # made a date of a text that is a time, the text is written out again as the tools write times.
    param($Object, [string]$Name)
    $value = Get-Field $Object $Name
    if ($null -eq $value) { return '' }
    if ($value -is [datetime]) { return $value.ToString('s', [System.Globalization.CultureInfo]::InvariantCulture) }
    return [string]$value
}

function Get-FieldList {
    # A list of a tool's JSON by its name, as an array: empty where the tool prints none.
    param($Object, [string]$Name)
    $value = Get-Field $Object $Name
    if ($null -eq $value) { return , @() }
    return , @($value)
}

function ConvertTo-VMacDate {
    # "2026-12-06T22:54:32" as a date; PowerShell 7 has made one of it already. Nothing for "".
    param($Value)
    if ($Value -is [datetime]) { return $Value }
    if ($Value -is [string] -and $Value.Trim()) {
        $date = [datetime]::MinValue
        if ([datetime]::TryParse($Value, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$date)) {
            return $date
        }
    }
    return $null
}

function ConvertTo-VMacUtcDate {
    # A time the tools write in UTC, "2026-12-12T09:30:00" or "2026-12-12T09:30:00Z", as a date
    # of this PC's clock. PowerShell 7 before 7.5 has made a date of it already. Nothing for "".
    param($Value)
    $date = $null
    if ($Value -is [datetime]) { $date = $Value }
    elseif ($Value -is [string] -and $Value.Trim()) {
        $read = [datetime]::MinValue
        $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
        if ([datetime]::TryParse($Value, [System.Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$read)) { $date = $read }
    }
    if ($null -eq $date) { return $null }
    if ($date.Kind -eq [System.DateTimeKind]::Local) { return $date }
    return [datetime]::SpecifyKind($date, [System.DateTimeKind]::Utc).ToLocalTime()
}

function ConvertTo-VMacOnOff {
    param([bool]$Value)
    if ($Value) { 'on' } else { 'off' }
}

function ConvertTo-VMacShellWord {
    # A word in single quotes, as the shell of macOS reads it whole.
    param([string]$Word)
    return "'" + $Word.Replace("'", "'\''") + "'"
}

# ==================================================================================================
# Makes the module's objects of the tools' JSON. Each object has a type name (vMacM.VM, ...),
# which vMacM.Format.ps1xml gives a table, and names its VM in VMName where it belongs to one,
# so that it goes down the pipeline into the cmdlets for that VM.
# ==================================================================================================

function ConvertTo-VMacGB {
    # Bytes as GB with one decimal, as the Control Center shows sizes; nothing where the size is unknown (-1).
    param($Bytes)
    if ($null -eq $Bytes -or [long]$Bytes -lt 0) { return $null }
    return [Math]::Round([long]$Bytes / 1GB, 1)
}

function ConvertFrom-VMacSize {
    # "1.2 GB", "512 MB" or "12 KB", as the tools print sizes, in bytes; -1 for "?".
    param([string]$Text)
    if ($Text -match '^\s*(?<number>\d+(\.\d+)?)\s*(?<unit>KB|MB|GB|TB)\s*$') {
        $factor = switch ($Matches['unit']) { 'KB' { 1KB } 'MB' { 1MB } 'GB' { 1GB } 'TB' { 1TB } }
        return [long]([double]::Parse($Matches['number'], [System.Globalization.CultureInfo]::InvariantCulture) * $factor)
    }
    return [long]-1
}

function ConvertTo-VMacVM {
    # A VM or template, from "vmacmctl list -i -j".
    param($Json)
    $name = Get-Text $Json 'name'
    $bytes = [long](Get-Field $Json 'diskBytesOnWindows' -1)
    $folders = foreach ($folder in (Get-FieldList $Json 'sharedFolders')) {
        [pscustomobject]@{
            PSTypeName = 'vMacM.SharedFolder'
            VMName     = $name
            ShareName  = Get-Text $folder 'name'
            Path       = Get-Text $folder 'path'
            Access     = if ((Get-Field $folder 'mode') -eq 'ro') { 'ReadOnly' } else { 'ReadWrite' }
        }
    }
    $drives = foreach ($drive in (Get-FieldList $Json 'physicalDrives')) {
        $size = [long](Get-Field $drive 'size' -1)
        [pscustomobject]@{
            PSTypeName = 'vMacM.Drive'
            VMName     = $name
            Id         = Get-Text $drive 'id'
            Name       = Get-Text $drive 'name'
            Size       = $size
            SizeGB     = ConvertTo-VMacGB $size
        }
    }
    $usb = foreach ($device in (Get-FieldList $Json 'usbDevices')) {
        [pscustomobject]@{
            PSTypeName = 'vMacM.UsbDeviceAtStart'
            VMName     = $name
            InstanceId = Get-Text $device 'instanceId'
            VidPid     = Get-Text $device 'vidPid'
            Name       = Get-Text $device 'name'
        }
    }
    [pscustomobject]@{
        PSTypeName         = 'vMacM.VM'
        Name               = $name
        DisplayName        = Get-Text $Json 'displayName'
        State              = Get-Text $Json 'status'
        Cpus               = [int](Get-Field $Json 'cpus' 0)
        MemoryMB           = [int](Get-Field $Json 'memoryMB' 0)
        DiskGB             = ConvertTo-VMacGB $bytes
        View               = Get-Text $Json 'startupView'
        Group              = Get-Text $Json 'group'
        Description        = Get-Text $Json 'description'
        Autostart          = Get-Text $Json 'autostart'
        Rollback           = [bool](Get-Field $Json 'rollbackMode' $false)
        ToolsVersion       = Get-Text $Json 'toolsVersion'
        Template           = [bool](Get-Field $Json 'template' $false)
        Folder             = Get-Text $Json 'folder'
        Created            = ConvertTo-VMacDate (Get-Field $Json 'created')
        CreatedFrom        = Get-Text $Json 'createdFrom'
        Displays           = [int](Get-Field $Json 'displays' 1)
        Resolution         = Get-Text $Json 'resolution'
        DisplayRefresh     = [int](Get-Field $Json 'displayRefresh' 0)
        DisplayRest        = [bool](Get-Field $Json 'displayRest' $false)
        FullScreen         = [bool](Get-Field $Json 'fullScreen' $false)
        GraphicsAdapter    = Get-Text $Json 'graphicsAdapter'
        DisplayColors      = Get-Text $Json 'displayColors'
        VariableRefresh    = Get-Text $Json 'variableRefresh'
        Disk               = Get-Text $Json 'disk'
        DiskFormat         = Get-Text $Json 'diskFormat'
        DiskBytes          = $bytes
        KeepCode           = [bool](Get-Field $Json 'keepCode' $false)
        CodeBytes          = [long](Get-Field $Json 'codeBytesOnWindows' 0)
        LargePages         = [bool](Get-Field $Json 'largePages' $false)
        LargePagesBytes    = [long](Get-Field $Json 'largePagesBytes' 0)
        SshPort            = [int](Get-Field $Json 'sshPort' 0)
        AutostartDelay     = [int](Get-Field $Json 'autostartDelay' 0)
        SharedClipboard    = [bool](Get-Field $Json 'sharedClipboard' $false)
        DragAndDrop        = [bool](Get-Field $Json 'dragAndDrop' $false)
        WindowSurfaces     = [bool](Get-Field $Json 'windowSurfaces' $false)
        OpenInWindows      = [bool](Get-Field $Json 'openInWindows' $false)
        Notifications      = Get-Text $Json 'notifications'
        Keymap             = Get-Text $Json 'keymap'
        Docker             = [bool](Get-Field $Json 'docker' $false)
        FileHistory        = [bool](Get-Field $Json 'fileHistory' $false)
        LastBackup         = ConvertTo-VMacDate (Get-Field $Json 'lastBackup')
        SharedFolders      = @($folders)
        SmartCardReaders   = [string[]](Get-FieldList $Json 'smartCardReaders')
        SmartCardExclusive = [bool](Get-Field $Json 'smartCardExclusive' $false)
        PhysicalDrives     = @($drives)
        UsbDevices         = @($usb)
        UsbConnected       = [string[]](Get-FieldList $Json 'usbConnected')
        Snapshots          = [int](Get-Field $Json 'snapshots' 0)
        Icon               = Get-Text $Json 'icon'
    }
}

function ConvertTo-VMacArchivedVM {
    # An archived VM, from "vmacmctl list --archived -j".
    param($Json)
    $disk = [long](Get-Field $Json 'diskBytes' -1)
    $archive = [long](Get-Field $Json 'archiveBytes' -1)
    [pscustomobject]@{
        PSTypeName   = 'vMacM.ArchivedVM'
        Name         = Get-Text $Json 'name'
        DisplayName  = Get-Text $Json 'display'
        Archived     = ConvertTo-VMacDate (Get-Field $Json 'archived')
        ArchiveGB    = ConvertTo-VMacGB $archive
        DiskGB       = ConvertTo-VMacGB $disk
        ArchiveBytes = $archive
        DiskBytes    = $disk
    }
}

function ConvertTo-VMacSnapshot {
    # A snapshot, from "vmacmctl snapshot-list VM -j".
    param($Json, [string]$VMName)
    [pscustomobject]@{
        PSTypeName  = 'vMacM.Snapshot'
        VMName      = $VMName
        Id          = Get-Text $Json 'id'
        Name        = Get-Text $Json 'name'
        Description = Get-Text $Json 'description'
        Created     = ConvertTo-VMacDate (Get-Field $Json 'created')
    }
}

function ConvertTo-VMacGraphicsTrace {
    # A trace of a VM's graphics requests, from "vmacmctl graphics-trace VM -j". A step that the
    # VM does not measure has no time and no share.
    param($Json, [string]$VMName)
    # Each list in a variable first: Get-FieldList hands a list over whole, as one object.
    $steps = Get-FieldList $Json 'steps'
    $parts = Get-FieldList $Json 'parts'
    $measured = 0.0
    foreach ($step in $steps) {
        $ms = Get-Field $step 'meanMs'
        if ($null -ne $ms) { $measured += [double]$ms }
    }
    $seconds = [double](Get-Field $Json 'seconds' 0)
    $requests = [long](Get-Field $Json 'requests' 0)
    $frames = Get-Field $Json 'frames'
    $shaders = Get-Field $Json 'shaders'
    $time = { param($Object, $Name) $value = Get-Field $Object $Name; if ($null -ne $value) { [double]$value } }
    # Before the object: Windows PowerShell reads no "if" without "else" as a value inside one.
    $perSecond = 0.0
    if ($seconds -gt 0) { $perSecond = [math]::Round($requests / $seconds, 1) }
    $pipelines = $null
    $shaderWaits = $null
    if ($null -ne $shaders) {
        $pipelines = [long](Get-Field $shaders 'pipelines' 0)
        $shaderWaits = [long](Get-Field $shaders 'waits' 0)
    }
    [pscustomobject]@{
        PSTypeName        = 'vMacM.GraphicsTrace'
        VMName            = $VMName
        Seconds           = $seconds
        Requests          = $requests
        RequestsPerSecond = $perSecond
        OneAtATime        = [long](Get-Field $Json 'oneAtATime' 0)
        BuildMilliseconds = & $time $Json 'buildMs'
        LongestStep       = Get-Text $Json 'longestStep'
        InterruptTimed    = [bool](Get-Field $Json 'interruptTimed' $false)
        Steps             = @($steps | ForEach-Object {
                $ms = & $time $_ 'meanMs'
                $share = $null
                if ($null -ne $ms -and $measured -gt 0) { $share = [int][math]::Round(100 * $ms / $measured) }
                [pscustomobject]@{
                    PSTypeName   = 'vMacM.GraphicsStep'
                    Step         = Get-Text $_ 'step'
                    From         = Get-Text $_ 'from'
                    To           = Get-Text $_ 'to'
                    Milliseconds = $ms
                    Share        = $share
                }
            })
        FramesShown             = [long](Get-Field $frames 'shown' 0)
        ShowMilliseconds        = & $time $frames 'showMs'
        ShowLongestMilliseconds = & $time $frames 'showLongestMs'
        AnswerMilliseconds      = & $time $frames 'answerMs'
        Pipelines               = $pipelines
        PipelineMilliseconds    = & $time $shaders 'pipelineMs'
        ShaderWaits             = $shaderWaits
        ShaderWaitMilliseconds  = & $time $shaders 'waitMs'
        Parts                   = @($parts | ForEach-Object {
                [pscustomobject]@{
                    PSTypeName   = 'vMacM.GraphicsPart'
                    Part         = Get-Text $_ 'part'
                    What         = Get-Text $_ 'what'
                    Count        = [long](Get-Field $_ 'count' 0)
                    Milliseconds = & $time $_ 'meanMs'
                    Median       = & $time $_ 'medianMs'
                    P95          = & $time $_ 'p95Ms'
                    Longest      = & $time $_ 'longestMs'
                }
            })
    }
}

function ConvertTo-VMacBackup {
    # A backup in the backup folder, from "vmacmctl backup-list -j".
    param($Json)
    $bytes = [long](Get-Field $Json 'diskBytes' -1)
    [pscustomobject]@{
        PSTypeName  = 'vMacM.Backup'
        Name        = Get-Text $Json 'name'
        DisplayName = Get-Text $Json 'display'
        Saved       = ConvertTo-VMacDate (Get-Field $Json 'saved')
        DiskGB      = ConvertTo-VMacGB $bytes
        DiskBytes   = $bytes
        Folder      = Get-Text $Json 'folder'
    }
}

function ConvertTo-VMacUsbDevice {
    # A USB device of this PC, from "vmacmctl usb-list -j".
    param($Json)
    $vm = Get-Text $Json 'vm'
    $client = Get-Text $Json 'client'
    $shared = [bool](Get-Field $Json 'shared' $false)
    $kept = [bool](Get-Field $Json 'kept' $false)
    # Where the device is, in the words of "vmacmctl usb-list".
    $usedBy = if ($vm) { "VM $vm" }
    elseif ($client) { "USB/IP client $client" }
    elseif ($shared -and $kept) { 'shared, kept for macOS' }
    elseif ($shared) { 'Windows (shared)' }
    else { 'Windows' }
    [pscustomobject]@{
        PSTypeName = 'vMacM.UsbDevice'
        BusId      = Get-Text $Json 'busId'
        VidPid     = Get-Text $Json 'vidPid'
        Name       = Get-Text $Json 'name'
        UsedBy     = $usedBy
        VMName     = $vm
        Available  = [bool](Get-Field $Json 'available' $true)
        Refusal    = Get-Text $Json 'refusal'
        Warning    = Get-Text $Json 'warning'
        Shared     = $shared
        Kept       = $kept
        Client     = $client
        AtStart    = [string[]](Get-FieldList $Json 'atStart')
        InstanceId = Get-Text $Json 'instanceId'
    }
}

function ConvertTo-VMacHost {
    # vMac-M's state on this PC, from "vmacmsrvctl info -j".
    param($Json)
    $free = [long](Get-Field $Json 'freeBytes' -1)
    $memory = [long](Get-Field $Json 'memoryBytes' -1)
    $available = [long](Get-Field $Json 'availableMemoryBytes' -1)
    # The graphics adapters a VM can draw with: Set-VMac -Gpu takes one by its number or name.
    $adapters = @(foreach ($adapter in (Get-FieldList $Json 'graphicsAdapters')) {
            [pscustomobject]@{
                PSTypeName = 'vMacM.GraphicsAdapter'
                Number     = [int](Get-Field $adapter 'number' 0)
                Name       = Get-Text $adapter 'name'
                Id         = Get-Text $adapter 'id'
            }
        })
    [pscustomobject]@{
        PSTypeName           = 'vMacM.Host'
        Version              = Get-Text $Json 'version'
        DataFolder           = Get-Text $Json 'dataFolder'
        FreeGB               = ConvertTo-VMacGB $free
        VMs                  = [int](Get-Field $Json 'vms' 0)
        Running              = [int](Get-Field $Json 'running' 0)
        Templates            = [int](Get-Field $Json 'templates' 0)
        Archived             = [int](Get-Field $Json 'archived' 0)
        Service              = Get-Text $Json 'service'
        App                  = Get-Text $Json 'app'
        StartWithWindows     = [bool](Get-Field $Json 'startWithWindows' $false)
        OnPath               = [bool](Get-Field $Json 'onPath' $false)
        DeveloperTools       = [bool](Get-Field $Json 'developerTools' $false)
        LargePages           = [bool](Get-Field $Json 'largePages' $false)
        BackupFolder         = Get-Text $Json 'backupFolder'
        FileHistory          = [bool](Get-Field $Json 'fileHistory' $false)
        Docker               = [bool](Get-Field $Json 'docker' $false)
        SmartCardReaders     = [int](Get-Field $Json 'smartCardReaders' 0)
        Usbipd               = Get-Text $Json 'usbipd'
        YtDlp                = Get-Text $Json 'ytDlp'
        Ffmpeg               = Get-Text $Json 'ffmpeg'
        MemoryGB             = ConvertTo-VMacGB $memory
        AvailableMemoryGB    = ConvertTo-VMacGB $available
        Processors           = [int](Get-Field $Json 'processors' 0)
        WindowsBuild         = [int](Get-Field $Json 'windowsBuild' 0)
        GraphicsAdapters     = $adapters
        Programs             = Get-Text $Json 'programs'
        ProgramsInstalled    = [bool](Get-Field $Json 'programsInstalled' $false)
        ToolsForMacOS        = Get-Text $Json 'toolsForMacos'
        FreeBytes            = $free
        MemoryBytes          = $memory
        AvailableMemoryBytes = $available
    }
}

function ConvertTo-VMacDisk {
    # A drive of this PC, from "vmacmsrvctl disk-list -j".
    param($Json)
    $size = [long](Get-Field $Json 'size' -1)
    [pscustomobject]@{
        PSTypeName = 'vMacM.Disk'
        Number     = [int](Get-Field $Json 'number' 0)
        Name       = Get-Text $Json 'name'
        Bus        = Get-Text $Json 'bus'
        SizeGB     = ConvertTo-VMacGB $size
        Formats    = Get-Text $Json 'formats'
        Letters    = Get-Text $Json 'letters'
        Available  = [bool](Get-Field $Json 'available' $false)
        Refusal    = Get-Text $Json 'refusal'
        VMName     = Get-Text $Json 'vm'
        Size       = $size
        Id         = Get-Text $Json 'id'
    }
}

function ConvertTo-VMacDestination {
    # A place a project runs at, from "vmacmctl xcode-destinations -j".
    param($Json, [string]$VMName)
    [pscustomobject]@{
        PSTypeName  = 'vMacM.Destination'
        Destination = Get-Text $Json 'destination'
        Name        = Get-Text $Json 'name'
        Platform    = Get-Text $Json 'platform'
        OS          = Get-Text $Json 'os'
        State       = Get-Text $Json 'state'
        Simulator   = [bool](Get-Field $Json 'simulator' $false)
        Id          = Get-Text $Json 'id'
        VMName      = $VMName
    }
}

function ConvertTo-VMacSimulator {
    # A simulated device, from "vmacmctl xcode-simulator list -j".
    param($Json, [string]$VMName)
    [pscustomobject]@{
        PSTypeName  = 'vMacM.Simulator'
        Name        = Get-Text $Json 'name'
        Platform    = Get-Text $Json 'platform'
        OS          = Get-Text $Json 'os'
        State       = Get-Text $Json 'state'
        Destination = Get-Text $Json 'destination'
        Id          = Get-Text $Json 'id'
        VMName      = $VMName
    }
}

function ConvertTo-VMacXcode {
    # The Xcodes of a VM's macOS, from "vmacmctl xcode-info -j".
    param($Json)
    $used = Get-Text $Json 'developerDir'
    $xcodes = foreach ($xcode in (Get-FieldList $Json 'xcodes')) {
        $path = Get-Text $xcode 'path'
        [pscustomobject]@{
            PSTypeName      = 'vMacM.XcodeInstall'
            Version         = Get-Text $xcode 'version'
            Build           = Get-Text $xcode 'build'
            Path            = $path
            LicenseAgreed   = [bool](Get-Field $xcode 'licenseAgreed' $false)
            FirstLaunchDone = [bool](Get-Field $xcode 'firstLaunchDone' $false)
            # The one builds use where no -Xcode names another.
            Used            = [bool]($path -and $used.StartsWith($path, [StringComparison]::Ordinal))
        }
    }
    $shares = foreach ($share in (Get-FieldList $Json 'shares')) {
        [pscustomobject]@{
            PSTypeName = 'vMacM.XcodeShare'
            Windows    = Get-Text $share 'windows'
            Mac        = Get-Text $share 'mac'
            Project    = [bool](Get-Field $share 'project' $false)
        }
    }
    [pscustomobject]@{
        PSTypeName           = 'vMacM.Xcode'
        VMName               = Get-Text $Json 'vm'
        MacOS                = Get-Text $Json 'macos'
        User                 = Get-Text $Json 'user'
        Home                 = Get-Text $Json 'home'
        DeveloperDir         = $used
        SelectedDeveloperDir = Get-Text $Json 'selectedDeveloperDir'
        CommandLineTools     = Get-Text $Json 'commandLineTools'
        DeveloperMode        = [bool](Get-Field $Json 'developerMode' $false)
        Xcodes               = @($xcodes)
        ProjectFolders       = [bool](Get-Field $Json 'projectFolders' $false)
        Shares               = @($shares)
    }
}

function ConvertTo-VMacTest {
    # A test of a project, from "vmacmctl xcode-tests PROJECT -j".
    param($Json, [string]$Project)
    [pscustomobject]@{
        PSTypeName = 'vMacM.Test'
        Id         = Get-Text $Json 'id'
        Target     = Get-Text $Json 'target'
        Suite      = Get-Text $Json 'suite'
        Name       = Get-Text $Json 'name'
        File       = Get-Text $Json 'file'
        Line       = [int](Get-Field $Json 'line' 0)
        Project    = $Project
    }
}

function ConvertTo-VMacTestResult {
    # A test's result, from the file "vmacmctl xcode-test --results" writes.
    param($Json, [string]$Project)
    [pscustomobject]@{
        PSTypeName = 'vMacM.TestResult'
        Outcome    = Get-Text $Json 'Outcome'
        Id         = Get-Text $Json 'Id'
        Seconds    = [double](Get-Field $Json 'Seconds' 0)
        Messages   = [string[]](Get-FieldList $Json 'Messages')
        Target     = Get-Text $Json 'Target'
        Suite      = Get-Text $Json 'Suite'
        Name       = Get-Text $Json 'Name'
        Project    = $Project
    }
}

function ConvertTo-VMacBuildMessage {
    # An error or warning of a build, from a line in MSBuild's form:
    #   C:\App\Main.swift(12,5): error : message      xcodebuild : warning : message
    # Nothing for any other line.
    param([string]$Line)
    if ($Line -notmatch '^(?<origin>.*?)(\((?<line>\d+)(,(?<column>\d+))?\))?\s*: (?<severity>error|warning) : (?<message>.*)$') { return }
    $found = $Matches
    $origin = $found['origin'].Trim()
    # A message of the tools themselves has their name where a file's would be.
    $isTool = @('xcodebuild', 'vmacmctl') -contains $origin
    [pscustomobject]@{
        PSTypeName = 'vMacM.BuildMessage'
        Severity   = $found['severity']
        File       = if ($isTool -or -not $origin) { $null } else { $origin }
        Line       = if ($found['line']) { [int]$found['line'] } else { 0 }
        Column     = if ($found['column']) { [int]$found['column'] } else { 0 }
        Message    = $found['message']
        Text       = $Line
    }
}

function ConvertTo-VMacFinding {
    # What a check of this installation found in one area, from "vmacmsrvctl check -j".
    param($Json)
    [pscustomobject]@{
        PSTypeName = 'vMacM.Finding'
        Area       = Get-Text $Json 'area'
        State      = Get-Text $Json 'state'
        Text       = Get-Text $Json 'text'
        Fix        = Get-Text $Json 'fix'
    }
}

function ConvertTo-VMacOpenWith {
    # A Mac app Windows offers under "Open with", from "vmacmctl open-with VM -j".
    param($Json, [string]$VMName)
    [pscustomobject]@{
        PSTypeName = 'vMacM.OpenWith'
        VMName     = $VMName
        Name       = Get-Text $Json 'name'
        ShownAs    = Get-Text $Json 'shownAs'
        Bundle     = Get-Text $Json 'bundle'
        Extensions = [string[]](Get-FieldList $Json 'extensions')
        Program    = Get-Text $Json 'program'
        # The app's shortcut in the Start menu; "" where it has none.
        Shortcut   = Get-Text $Json 'shortcut'
    }
}

function ConvertTo-VMacApp {
    # An app macOS has, from "vmacmctl open-with VM --apps -j".
    param($Json, [string]$VMName)
    [pscustomobject]@{
        PSTypeName = 'vMacM.App'
        VMName     = $VMName
        Name       = Get-Text $Json 'name'
        Bundle     = Get-Text $Json 'bundle'
        Offered    = [bool](Get-Field $Json 'offered' $false)
        AnyFile    = [bool](Get-Field $Json 'anyFile' $false)
        Extensions = [string[]](Get-FieldList $Json 'extensions')
        Path       = Get-Text $Json 'path'
    }
}

function ConvertTo-VMacKeymapRule {
    # A rule of the "windows" keymap, from "vmacmctl keymap -j".
    param($Json)
    [pscustomobject]@{
        PSTypeName = 'vMacM.KeymapRule'
        From       = Get-Text $Json 'from'
        To         = Get-Text $Json 'to'
        App        = Get-Text $Json 'app'
        Own        = [bool](Get-Field $Json 'own' $false)
        Note       = Get-Text $Json 'note'
    }
}

function ConvertTo-VMacWslDistribution {
    # A Linux distribution of WSL and vMac-M's commands in it, from "vmacmsrvctl wsl status -j".
    param($Json)
    [pscustomobject]@{
        PSTypeName     = 'vMacM.WslDistribution'
        Name           = Get-Text $Json 'name'
        Default        = [bool](Get-Field $Json 'default' $false)
        Wsl            = [int](Get-Field $Json 'wsl' 0)
        Running        = [bool](Get-Field $Json 'running' $false)
        Commands       = Get-Text $Json 'commands'
        Shells         = [string[]](Get-FieldList $Json 'shells')
        BashCompletion = [bool](Get-Field $Json 'bashCompletion' $false)
        Owner          = Get-Text $Json 'owner'
        Tools          = Get-Text $Json 'tools'
        Problem        = Get-Text $Json 'problem'
    }
}

function ConvertTo-VMacJobResult {
    # A job's result, from the JSON "vmacmctl run-job -j" prints on its last lines, with the
    # lines the job printed before it.
    param($Json, [string[]]$Output, [string[]]$ErrorOutput)
    $exitCode = [int](Get-Field $Json 'exitCode' -1)
    $seconds = Get-Field $Json 'seconds'
    $total = [double](Get-Field $seconds 'total' 0)
    [pscustomobject]@{
        PSTypeName  = 'vMacM.JobResult'
        Succeeded   = $exitCode -eq 0
        ExitCode    = $exitCode
        TimedOut    = [bool](Get-Field $Json 'timedOut' $false)
        # The job's VM: gone with the job, unless Kept.
        Job         = Get-Text $Json 'job'
        Template    = Get-Text $Json 'template'
        User        = Get-Text $Json 'user'
        Kept        = [bool](Get-Field $Json 'kept' $false)
        FromStandby = [bool](Get-Field $Json 'fromStandby' $false)
        Duration    = [timespan]::FromSeconds($total)
        Seconds     = [pscustomobject]@{
            Clone     = [double](Get-Field $seconds 'clone' 0)
            Start     = [double](Get-Field $seconds 'start' 0)
            Prepare   = [double](Get-Field $seconds 'prepare' 0)
            Run       = [double](Get-Field $seconds 'run' 0)
            Artifacts = [double](Get-Field $seconds 'artifacts' 0)
            Total     = $total
        }
        OutputPath  = Get-Text $Json 'out'
        Artifacts   = [string[]](Get-FieldList $Json 'artifacts')
        Output      = $Output
        ErrorOutput = $ErrorOutput
    }
}

function ConvertTo-VMacStandby {
    # A VM that stands by for jobs, from "vmacmctl standby-list -j".
    param($Json)
    [pscustomobject]@{
        PSTypeName = 'vMacM.Standby'
        Name       = Get-Text $Json 'name'
        Template   = Get-Text $Json 'template'
        State      = Get-Text $Json 'state'
        User       = Get-Text $Json 'user'
        Simulators = [string[]](Get-FieldList $Json 'simulators')
        Ready      = ConvertTo-VMacUtcDate (Get-Field $Json 'ready')
        MemoryMB   = [int](Get-Field $Json 'memoryMB' 0)
        Cpus       = [int](Get-Field $Json 'cpus' 0)
    }
}

function ConvertFrom-VMacPlan {
    # What "vmacmctl build --check" prints, as objects: a line that says what the vmacfile
    # builds, then a numbered line for each step.
    param([string[]]$Lines, [string]$File)
    $name = ''
    $template = $true
    foreach ($line in @($Lines)) {
        if ($line -match '^.+ builds the (?<kind>template|VM) (?<name>\S+):\s*$') {
            $name = $Matches['name']
            $template = $Matches['kind'] -eq 'template'
        }
        elseif ($line -match '^\s*(?<number>\d+)\. (?<step>.+)$') {
            [pscustomobject]@{
                PSTypeName = 'vMacM.TemplateStep'
                Number     = [int]$Matches['number']
                Step       = $Matches['step'].TrimEnd()
                Name       = $name
                Template   = $template
                File       = $File
            }
        }
    }
}

function ConvertTo-VMacRunner {
    # A runner for CI, from "vmacmsrvctl runner list -j".
    param($Json)
    [pscustomobject]@{
        PSTypeName   = 'vMacM.Runner'
        Name         = Get-Text $Json 'name'
        Enabled      = [bool](Get-Field $Json 'enabled' $false)
        Kind         = Get-Text $Json 'kind'
        Mode         = Get-Text $Json 'mode'
        Repositories = [string[]](Get-FieldList $Json 'repositories')
        Organization = Get-Text $Json 'organization'
        Template     = Get-Text $Json 'template'
        VMName       = Get-Text $Json 'vm'
        Labels       = [string[]](Get-FieldList $Json 'labels')
        Max          = [int](Get-Field $Json 'max' 0)
        Standby      = [int](Get-Field $Json 'standby' 0)
        User         = Get-Text $Json 'user'
        Cpus         = [int](Get-Field $Json 'cpus' 0)
        MemoryMB     = [int](Get-Field $Json 'memoryMB' 0)
        Idle         = Get-Text $Json 'idle'
        IdleSeconds  = [int](Get-Field $Json 'idleSeconds' 0)
        PollSeconds  = [int](Get-Field $Json 'pollSeconds' 0)
        ApiUrl       = Get-Text $Json 'apiUrl'
        # A vmacmsrvctl that prints neither has GitHub's runner in ~/actions-runner, and its
        # runners in the default group.
        RunnerFolder = [string](Get-Field $Json 'runnerFolder' 'actions-runner')
        RunnerGroup  = [int](Get-Field $Json 'runnerGroup' 1)
        HasToken     = [bool](Get-Field $Json 'hasToken' $false)
    }
}

function ConvertTo-VMacRunnerStatus {
    # A runner at work, from "vmacmsrvctl runner status -j".
    param($Json)
    $name = Get-Text $Json 'name'
    $vms = foreach ($vm in (Get-FieldList $Json 'vms')) {
        [pscustomobject]@{
            PSTypeName = 'vMacM.RunnerVM'
            Runner     = $name
            # Nothing while the VM is being made.
            VMName     = Get-Text $vm 'vm'
            State      = Get-Text $vm 'state'
            Since      = ConvertTo-VMacUtcDate (Get-Field $vm 'since')
        }
    }
    [pscustomobject]@{
        PSTypeName   = 'vMacM.RunnerStatus'
        Name         = $name
        State        = Get-Text $Json 'state'
        Queued       = [int](Get-Field $Json 'queued' 0)
        VMs          = @($vms)
        Max          = [int](Get-Field $Json 'max' 0)
        Done         = [int](Get-Field $Json 'done' 0)
        Failed       = [int](Get-Field $Json 'failed' 0)
        LastPoll     = ConvertTo-VMacUtcDate (Get-Field $Json 'lastPoll')
        Error        = Get-Text $Json 'error'
        Kind         = Get-Text $Json 'kind'
        Mode         = Get-Text $Json 'mode'
        Repositories = [string[]](Get-FieldList $Json 'repositories')
        Labels       = [string[]](Get-FieldList $Json 'labels')
        Template     = Get-Text $Json 'template'
        VMName       = Get-Text $Json 'vm'
    }
}

function ConvertTo-VMacApi {
    # The control plane's state, from "vmacmsrvctl api status -j".
    param($Json)
    $address = Get-Text $Json 'address'
    $number = [int](Get-Field $Json 'port' 0)
    # Where requests over TCP go; "" where the control plane answers on its pipe alone.
    $url = ''
    if ($number -gt 0 -and $address) {
        $url = if ($address.Contains(':')) { "http://[$address]:$number" } else { "http://${address}:$number" }
    }
    [pscustomobject]@{
        PSTypeName = 'vMacM.Api'
        Enabled    = [bool](Get-Field $Json 'enabled' $false)
        Answers    = [bool](Get-Field $Json 'answers' $false)
        Pipe       = Get-Text $Json 'pipe'
        Address    = $address
        Port       = $number
        Url        = $url
        MaxJobs    = [int](Get-Field $Json 'maxJobs' 0)
    }
}

# ==================================================================================================
# What the cmdlets for VMs share: reading a VM as an object, waiting for macOS, and building
# the options of "vmacmctl set".
# ==================================================================================================

function Get-VMacObject {
    # The VM or template of a name, as an object: for -PassThru and for checks before a command.
    param($Cmdlet, [string]$Name)
    foreach ($json in (Get-VMacJson -Cmdlet $Cmdlet -Arguments @('list', $Name, '-i', '-j') -Target $Name)) {
        ConvertTo-VMacVM $json
    }
}

# A line that ends with "... : vmacmctl start NAME" tells how to start the VM a command made, in
# the tool's own language. The cmdlets read the name from it and return the VM instead.
$script:VMacTakeStartHint = { param($text) $text -match ': vmacmctl start \S+\s*$' }

function Get-VMacNamedInOutput {
    # The name of the VM a command made, from its last words ("... : vmacmctl start NAME"), or
    # the fallback. The tools shorten and change a name that can't be a folder's.
    param([string[]]$Lines, [string]$Fallback)
    foreach ($line in @($Lines)) {
        if ($line -match 'vmacmctl start (?<name>\S+)\s*$') { return $Matches['name'] }
    }
    return $Fallback
}

function Wait-VMacAnswer {
    # Waits until macOS answers: until a command runs in it. A start returns as QEMU runs, which
    # is well before macOS does.
    param($Cmdlet, [string]$Name, [int]$TimeoutSeconds)
    $activity = "Starting $Name"
    $until = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    try {
        while ($true) {
            Write-Progress -Activity $activity -Status 'Waiting for macOS to answer'
            $answer = Invoke-VMacTool -Cmdlet $Cmdlet -Arguments @('exec', $Name, '-n', '--', 'true') -NoThrow -Target $Name
            if ($answer.ExitCode -eq 0) { return }
            $message = Get-VMacFailureMessage -Tool 'vmacmctl' -Arguments @('exec') -ExitCode $answer.ExitCode -ErrorLines $answer.ErrorOutput -OutputLines $answer.Output
            $failure = Get-VMacFailure -ExitCode $answer.ExitCode -Message $message
            if ($failure.ErrorId -eq 'VMNotFound' -or $failure.ErrorId -eq 'VMNotRunning') {
                # It went off again while it started: waiting longer brings nothing.
                $Cmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                            -Target $Name -Tool 'vmacmctl' -ExitCode $answer.ExitCode))
            }
            if ([DateTime]::UtcNow -ge $until) {
                $Cmdlet.ThrowTerminatingError((New-VMacError -Message ("macOS in $Name did not answer within $TimeoutSeconds seconds. " +
                            "It may still be starting: Show-VMac $Name shows its screen. The last answer: $message") `
                            -ErrorId 'VMacWaitTimedOut' -Category OperationTimeout -Target $Name -Tool 'vmacmctl' -ExitCode $answer.ExitCode))
            }
            Start-Sleep -Milliseconds 2000
        }
    }
    finally {
        Write-Progress -Activity $activity -Completed
    }
}

function Add-VMacOption {
    # Adds "--name value" to a command line under construction.
    param([System.Collections.Generic.List[string]]$List, [string]$Option, [string]$Value)
    $List.Add($Option)
    $List.Add($Value)
}

function Invoke-VMacSet {
    # "vmacmctl set VM OPTIONS" for one VM, with -WhatIf, -Confirm and -PassThru of the calling cmdlet.
    param($Cmdlet, [string]$Name, [string[]]$Options, [string]$Action, [bool]$PassThru)
    if (-not $Cmdlet.ShouldProcess($Name, $Action)) { return }
    $null = Invoke-VMacTool -Cmdlet $Cmdlet -Arguments (@('set', $Name) + $Options) -Activity "Changing $Name" -Target $Name
    if ($PassThru) { Get-VMacObject -Cmdlet $Cmdlet -Name $Name }
}

# ==================================================================================================
# What the cmdlets for commands, jobs and builds in macOS share: the signing options, the
# variables of a job, a token that goes to a tool through its input, the steps a tool says
# while it makes a VM for a job, and an answer as JSON on a command's last lines.
# ==================================================================================================

# What a tool says about the keychain it makes for the signing certificates of one run ("A
# keychain for this command holds 1 signing identity (...)."): a line for the person, and no
# warning.
$script:VMacKeychainNote = { param($text) $text -match '^A keychain for this (command|job|build|archive) holds .+$' }

function Resolve-VMacSigningValue {
    # A signing certificate or provisioning profile as the tools take it: a file of Windows by
    # its whole path; anything else as it is, which is the name of an environment variable,
    # env:NAME, or auto.
    param($Cmdlet, [string]$Value)
    if ($Value -eq 'auto' -or $Value -match '^env:') { return $Value }
    $full = $null
    try { $full = Resolve-VMacPath $Cmdlet $Value } catch { $full = $null }
    if ($full -and [System.IO.File]::Exists($full)) { return $full }
    return $Value
}

function Add-VMacSigningOption {
    # Adds the signing options, which exec, run-job and the xcode commands share, to a command
    # line under construction, from the parameters a person gave a cmdlet. The password is never
    # among them: the tools read it from the environment variable named.
    param($Cmdlet, [System.Collections.Generic.List[string]]$List, [System.Collections.IDictionary]$Bound)
    foreach ($certificate in @($Bound['KeychainCertificate'])) {
        if ($certificate) { Add-VMacOption $List '--keychain-cert' (Resolve-VMacSigningValue $Cmdlet ([string]$certificate)) }
    }
    if ($Bound['KeychainCertificatePasswordVariable']) {
        Add-VMacOption $List '--keychain-cert-password' ([string]$Bound['KeychainCertificatePasswordVariable'])
    }
    foreach ($provisioning in @($Bound['ProvisioningProfile'])) {
        if ($provisioning) { Add-VMacOption $List '--provisioning-profile' (Resolve-VMacSigningValue $Cmdlet ([string]$provisioning)) }
    }
}

function Add-VMacEnvironmentOption {
    # Adds --env NAME=VALUE for each variable of a hashtable, and --pass-env NAME for each
    # variable of this PowerShell that goes on by its name, to a command line under construction.
    param([System.Collections.Generic.List[string]]$List, [System.Collections.IDictionary]$Environment, [string[]]$PassEnvironment)
    if ($Environment) {
        foreach ($name in $Environment.Keys) { Add-VMacOption $List '--env' "$name=$($Environment[$name])" }
    }
    foreach ($name in @($PassEnvironment)) {
        if ($name) { Add-VMacOption $List '--pass-env' $name }
    }
}

function ConvertFrom-VMacSecureText {
    # A secure string as the line a tool reads from its input: UTF-8 with a line end. A token
    # goes to a tool this way, and never on its command line.
    param([securestring]$Text)
    $pointer = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Text)
    try { $plain = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
    return , $script:VMacUtf8.GetBytes($plain + "`n")
}

# The steps a tool says on its error output, in words that end with no dots, while it makes a VM
# for a job, starts it, waits for macOS and prepares simulated devices or a runner. The patterns
# are the tools' own sentences (Jobs.cs, VmControl.cs, HostDevices.cs, Provisioner.cs,
# RunnerSoftware.cs). A line that fits none of them is a note or an error, as with every other
# command.
$script:VMacJobStepPattern = '^(' + (@(
        'Making a (VM for the job|standby VM) from .+'
        'Windows asks to let vMac-M give the drives to macOS'
        'Starting \S.*'
        '.+: waiting (for macOS|until .+ is signed in|until macOS has settled after its start)'
        '.+ is not signed in at the Mac after \d+ seconds: the job runs without the user''s session\.'
        '.+: starting .+; a first start takes minutes'
        '.+: macOS settled after \d+ seconds, \d+ % idle'
        '.+ stands by, paused\.'
        '.+: (a standby VM that stopped|the VM of a job that was cut off) is deleted\.'
        '\d+ standby VMs? of .+ from before (is|are) deleted\.'
        'The devices started once and are off again; macOS .+'
        '.+: shutting macOS down'
        '(GitHub Actions runner \S+|GitLab Runner \(\S+\)): macOS downloads and checks it'
    ) -join '|') + ')$'
$script:VMacJobStep = { param($text) $text -match $script:VMacJobStepPattern }

# What "vmacmctl run-job" itself says on its error output about a job, between the lines the
# job prints as errors: how the job began, what it copied, how it ended and what became of its VM.
$script:VMacJobStatusPattern = '^(' + (@(
        '.+ is ready after \d+ seconds; the job runs as .+'
        'Copying .+ to /.*'
        'A keychain for this job holds .+'
        'Bringing the artifacts to .+'
        'The job left nothing that matches .+\.'
        'The job''s VM .+'
        '.+ stood by for .+ and runs on\.'
        'The job ran longer than \d+ seconds and was stopped\.'
        'The job ended with -?\d+ after \d+ seconds \(.+\).*'
    ) -join '|') + ')$'
# Those of its lines after which the job's own lines may follow on the error output: the job
# runs from the first of them on, until the tool's next own line.
$script:VMacJobRunsPattern = '^(.+ is ready after \d+ seconds; the job runs as .+|Copying .+ to /.*|A keychain for this job holds .+)$'

function Add-VMacAnswerLine {
    # Takes a line of a command that passes on what a job prints and then prints its own answer
    # as JSON on the last lines (-j). Returns the lines that are none of the answer for sure, to
    # show them as they come: a line that ends with "{" may begin the answer, and stays in
    # $Held with the indented lines after it until a line that is not of JSON's form follows.
    param([System.Collections.Generic.List[string]]$Held, [string]$Line)
    if ($Held.Count -gt 0) {
        if ($Line -eq '' -or $Line -match '^[\s}]') {
            $Held.Add($Line)
            return
        }
        $Held.ToArray()
        $Held.Clear()
    }
    if ($Line.EndsWith('{')) {
        $Held.Add($Line)
        return
    }
    $Line
}

function Get-VMacAnswer {
    # What Add-VMacAnswerLine kept when the command has ended: the answer as an object, where
    # the last of the lines are JSON with the fields every such answer has, and the lines that
    # were the job's after all. The answer begins where a line ends with "{": on a line of its
    # own, or behind a last line of the job that has no line end ("tail{", or "}{" after JSON of
    # the job's own). It is looked for from the end, where it stands, and in a few places only:
    # each object inside the answer is one more place before its beginning.
    param([System.Collections.Generic.List[string]]$Held, [string[]]$Field)
    $kept = $Held.ToArray()
    $Held.Clear()
    $lines = New-Object System.Collections.Generic.List[string]
    $answer = $null
    $first = -1
    $tried = 0
    for ($index = $kept.Count - 1; $index -ge 0 -and $tried -lt 32; $index--) {
        if (-not $kept[$index].EndsWith('{')) { continue }
        $tried++
        $after = if ($index + 1 -lt $kept.Count) { $kept[($index + 1)..($kept.Count - 1)] -join "`n" } else { '' }
        $text = '{' + "`n" + $after
        # Read as JSON only what is one object to the last line and names every field: an
        # object inside the answer, or a block of the job in braces, is neither.
        if (-not $script:VMacJsonObject.IsMatch($text)) { continue }
        if (@($Field | Where-Object { $text -notmatch ('"' + [regex]::Escape($_) + '"\s*:') }).Count -gt 0) { continue }
        try {
            $read = @(ConvertFrom-VMacJsonText $text)
        }
        catch {
            # No JSON after all: lines of the job that have its form.
            continue
        }
        if ($read.Count -eq 1 -and $null -ne $read[0] -and @($Field | Where-Object { $null -eq $read[0].PSObject.Properties[$_] }).Count -eq 0) {
            $answer = $read[0]
            $first = $index
            break
        }
    }
    if ($null -eq $answer) {
        foreach ($line in $kept) { $lines.Add($line) }
    }
    else {
        for ($index = 0; $index -lt $first; $index++) { $lines.Add($kept[$index]) }
        if ($kept[$first].Length -gt 1) { $lines.Add($kept[$first].Substring(0, $kept[$first].Length - 1)) }
    }
    return [pscustomobject]@{ Answer = $answer; Lines = $lines.ToArray() }
}

# ==================================================================================================
# What the cmdlets for Xcode projects share: the command line of an xcode command from a
# cmdlet's parameters, and a build whose lines are read as they come.
# ==================================================================================================

function Get-VMacXcodeArguments {
    # The command line of "vmacmctl xcode-..." from the parameters a person gave a cmdlet. Each
    # cmdlet has the ones of these its command takes; the others are never among them.
    param($Cmdlet, [string]$Command, [string]$Project, [System.Collections.IDictionary]$Bound)
    $arguments = New-Object System.Collections.Generic.List[string]
    foreach ($word in ($Command -split ' ')) { $arguments.Add($word) }
    if ($Project) { $arguments.Add((Resolve-VMacPath $Cmdlet $Project)) }
    if ($Bound['VM']) { Add-VMacOption $arguments '--vm' ([string]$Bound['VM']) }
    if ($Bound['Window']) { $arguments.Add('--window') }
    if ($Bound['NoStart']) { $arguments.Add('--no-start') }
    if ($Bound['Scheme']) { Add-VMacOption $arguments '--scheme' ([string]$Bound['Scheme']) }
    if ($Bound['Configuration']) { Add-VMacOption $arguments '--configuration' ([string]$Bound['Configuration']) }
    if ($Bound['Destination']) { Add-VMacOption $arguments '--destination' ([string]$Bound['Destination']) }
    if ($Bound['Xcode']) { Add-VMacOption $arguments '--xcode' ([string]$Bound['Xcode']) }
    foreach ($argument in @($Bound['XcodeArgument'])) {
        if ($null -ne $argument) { Add-VMacOption $arguments '--xcode-arg' ([string]$argument) }
    }
    if ($Bound['SyncRoot']) { Add-VMacOption $arguments '--sync-root' (Resolve-VMacPath $Cmdlet ([string]$Bound['SyncRoot'])) }
    foreach ($pattern in @($Bound['SyncExclude'])) {
        if ($pattern) { Add-VMacOption $arguments '--sync-exclude' ([string]$pattern) }
    }
    if ($Bound['Detailed']) { $arguments.Add('--verbose') }
    if ($Bound['LogPath']) { Add-VMacOption $arguments '--log' (Resolve-VMacPath $Cmdlet ([string]$Bound['LogPath'])) }
    Add-VMacSigningOption $Cmdlet $arguments $Bound
    return , $arguments
}

function Invoke-VMacXcode {
    # Runs a build command (xcode-build, -test, -clean, -archive) and reads its lines as they
    # come: errors and warnings, which --msbuild gives the form of MSBuild, become objects;
    # steps move the progress display; the lines go on to the console unless -Quiet.
    #
    # Returns the exit code, the lines, the errors and warnings and the time it took. Where the
    # tool itself failed (no such project, a VM that does not start), that is an error of the
    # cmdlet; a build that failed is the caller's to judge.
    param($Cmdlet, [string[]]$Arguments, [string]$Activity, [bool]$Quiet)
    $xcode = @{
        Lines    = New-Object System.Collections.Generic.List[string]
        Errors   = New-Object System.Collections.Generic.List[object]
        Warnings = New-Object System.Collections.Generic.List[object]
        Quiet    = $Quiet
        Activity = $Activity
    }
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $result = Invoke-VMacTool -Cmdlet $Cmdlet -Arguments $Arguments -Activity $Activity -NoThrow -OnOutput {
            param($text)
            $xcode.Lines.Add($text)
            $found = ConvertTo-VMacBuildMessage $text
            if ($found) {
                if ($found.Severity -eq 'error') { $xcode.Errors.Add($found) } else { $xcode.Warnings.Add($found) }
                if (-not $xcode.Quiet) {
                    $color = if ($found.Severity -eq 'error') { 'Red' } else { 'Yellow' }
                    Write-Host $text -ForegroundColor $color
                }
            }
            elseif (Write-VMacStep -Line $text -Activity $xcode.Activity) { return }
            elseif ($text.StartsWith('{')) { $xcode.Answer = $text }
            elseif (-not $xcode.Quiet -and $text.Trim()) { Write-Host $text }
        }
    }
    finally {
        Write-Progress -Activity $Activity -Completed
    }
    $said = @($result.ErrorOutput | Where-Object { $_.Trim() })
    $toolFailed = $result.ExitCode -eq 2 -or ($result.ExitCode -ne 0 -and @($said | Where-Object { $_ -match '^vmacmctl : error : ' }).Count -gt 0)
    if ($toolFailed) {
        $message = Get-VMacFailureMessage -Tool 'vmacmctl' -Arguments $Arguments -ExitCode $result.ExitCode -ErrorLines $said -OutputLines $xcode.Lines.ToArray()
        $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
        $Cmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                    -Target $Arguments[1] -Tool 'vmacmctl' -Arguments $Arguments -ExitCode $result.ExitCode))
    }
    # Anything else the tool said beside its output is a note: a VM it had to start, a stop by Ctrl+C.
    foreach ($line in $said) { Write-Warning $line }
    return [pscustomobject]@{
        ExitCode = $result.ExitCode
        Lines    = $xcode.Lines.ToArray()
        Errors   = $xcode.Errors.ToArray()
        Warnings = $xcode.Warnings.ToArray()
        Answer   = $xcode['Answer']
        Duration = $watch.Elapsed
    }
}

function New-VMacBuildError {
    # The error of a cmdlet whose build failed: the compilers' errors, ten at most, are its message.
    param($Run, [string]$What, $Target)
    $errors = @($Run.Errors)
    if ($errors.Count -gt 0) {
        $shown = @($errors | Select-Object -First 10 | ForEach-Object { $_.Text })
        $more = if ($errors.Count -gt $shown.Count) { [Environment]::NewLine + "and $($errors.Count - $shown.Count) more errors." } else { '' }
        $message = "$What failed:" + [Environment]::NewLine + ($shown -join [Environment]::NewLine) + $more
    }
    else {
        $last = @($Run.Lines | Where-Object { $_.Trim() }) | Select-Object -Last 1
        $message = if ($last) { "$What failed with exit code $($Run.ExitCode). The last line: $last" } else { "$What failed with exit code $($Run.ExitCode)." }
    }
    New-VMacError -Message $message -ErrorId 'VMacBuildFailed' -Category InvalidResult -Target $Target -Tool 'vmacmctl' -ExitCode $Run.ExitCode
}

# ==================================================================================================
# The cmdlets for VMs: list, start, stop, show, make, copy, delete and change them.
# ==================================================================================================

function Get-VMac {
    <#
    .SYNOPSIS
    Lists vMac-M's VMs.
    .DESCRIPTION
    Lists every VM, running or not, with all there is to know of each: its state, processors,
    memory, disk, view, settings, shared folders and devices. -Template lists the templates and
    -Archived the archived VMs.

    A table shows the columns that say the most, and Format-List every value. The values are
    the tools' own: GraphicsAdapter is auto, monitor, power-saving, or the ID or name of the
    adapter set for the VM; DisplayColors is auto, srgb or p3; VariableRefresh is auto, off or a
    range of rates; Notifications is coherence, always or off; Keymap is windows or mac.

    The objects go down the pipeline into the other cmdlets of the module, which take a VM by
    its Name.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it. Wildcards find several.
    A name without wildcards finds a template too.
    .PARAMETER All
    Lists the templates too.
    .PARAMETER Template
    Lists the templates alone.
    .PARAMETER Archived
    Lists the archived VMs, which Expand-VMac makes VMs again.
    .EXAMPLE
    Get-VMac

    Lists every VM.
    .EXAMPLE
    Get-VMac | Where-Object State -eq running | Stop-VMac

    Shuts down every VM that runs.
    .EXAMPLE
    Get-VMac macos | Format-List *

    Shows everything of the VM macos.
    .EXAMPLE
    Get-VMac -Archived | Sort-Object ArchiveGB -Descending

    Lists the archived VMs, the largest archive first.
    .OUTPUTS
    vMacM.VM for VMs and templates, vMacM.ArchivedVM with -Archived.
    .LINK
    Start-VMac
    .LINK
    Set-VMac
    .LINK
    about_vMacM
    #>
    [CmdletBinding(DefaultParameterSetName = 'VM')]
    [OutputType('vMacM.VM', ParameterSetName = ('VM', 'Template'))]
    [OutputType('vMacM.ArchivedVM', ParameterSetName = 'Archived')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [SupportsWildcards()]
        [string[]]$Name,

        [Parameter(ParameterSetName = 'VM')]
        [switch]$All,

        [Parameter(ParameterSetName = 'Template', Mandatory)]
        [switch]$Template,

        [Parameter(ParameterSetName = 'Archived', Mandatory)]
        [switch]$Archived
    )
    process {
        $names = @($Name | Where-Object { $_ })
        if ($Archived) {
            $archives = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('list', '--archived', '-j') | ForEach-Object { ConvertTo-VMacArchivedVM $_ })
            if ($names.Count -eq 0) { return $archives }
            foreach ($wanted in $names) {
                $found = @($archives | Where-Object { $_.Name -like $wanted -or $_.DisplayName -like $wanted })
                if ($found.Count -eq 0 -and -not [System.Management.Automation.WildcardPattern]::ContainsWildcardCharacters($wanted)) {
                    $PSCmdlet.ThrowTerminatingError((New-VMacError -Message "There is no archived VM named $wanted. Get-VMac -Archived lists them." `
                                -ErrorId 'VMNotFound' -Category ObjectNotFound -Target $wanted))
                }
                $found
            }
            return
        }

        # Every VM, or every template, or both: what a pattern is matched against, read once.
        $listed = $null
        $list = {
            $lists = @()
            if (-not $Template) { $lists += , @('list', '-a', '-i', '-j') }
            if ($Template -or $All) { $lists += , @('list', '-t', '-i', '-j') }
            foreach ($arguments in $lists) {
                Get-VMacJson -Cmdlet $PSCmdlet -Arguments $arguments | ForEach-Object { ConvertTo-VMacVM $_ }
            }
        }
        if ($names.Count -eq 0) { return (& $list) }
        foreach ($wanted in $names) {
            if ([System.Management.Automation.WildcardPattern]::ContainsWildcardCharacters($wanted)) {
                if ($null -eq $listed) { $listed = @(& $list) }
                $listed | Where-Object { $_.Name -like $wanted -or $_.DisplayName -like $wanted }
            }
            else {
                $arguments = @('list', $wanted)
                if ($Template) { $arguments += '-t' }
                Get-VMacJson -Cmdlet $PSCmdlet -Arguments ($arguments + @('-i', '-j')) -Target $wanted | ForEach-Object { ConvertTo-VMacVM $_ }
            }
        }
    }
}

function Start-VMac {
    <#
    .SYNOPSIS
    Starts a VM.
    .DESCRIPTION
    Starts a VM in its window, in Coherence or with no window; without -View, as its settings
    say. A VM that runs already stays as it is. The vMac-M app starts with it in the
    notification area, for the clipboard and Coherence, unless -NoApp.

    The cmdlet returns as the VM runs. -Wait returns when macOS answers, which a script needs
    before its first Invoke-VMacCommand.

    A VM with drives of this PC makes Windows ask for administrator rights.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER View
    How to show it: Window, Coherence (macOS's windows on the Windows desktop) or Headless (no window).
    .PARAMETER NoApp
    The vMac-M app does not start with the VM: no clipboard and no Coherence.
    .PARAMETER Wait
    Waits until macOS answers.
    .PARAMETER TimeoutSeconds
    How long -Wait waits for macOS: 900 seconds unless you say otherwise. An error ends the wait after that.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Start-VMac macos

    Starts the VM macos as its settings say.
    .EXAMPLE
    Start-VMac ci-mac -View Headless -Wait
    Invoke-VMacCommand ci-mac 'sw_vers'

    Starts a VM with no window, waits for macOS, and runs a command in it.
    .EXAMPLE
    Get-VMac | Where-Object Group -eq Build | Start-VMac -View Headless

    Starts every VM of the group Build with no window.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Stop-VMac
    .LINK
    Show-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [ValidateSet('Window', 'Coherence', 'Headless')]
        [string]$View,

        [switch]$NoApp,

        [switch]$Wait,

        [ValidateRange(1, 86400)]
        [int]$TimeoutSeconds = 900,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Start')) { continue }
            $arguments = @('start', $vm)
            if ($View) { $arguments += '--view', $View.ToLowerInvariant() }
            if ($NoApp) { $arguments += '--no-app' }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Starting $vm" -Target $vm
            if ($Wait) { Wait-VMacAnswer -Cmdlet $PSCmdlet -Name $vm -TimeoutSeconds $TimeoutSeconds }
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Stop-VMac {
    <#
    .SYNOPSIS
    Shuts a VM down.
    .DESCRIPTION
    Shuts macOS down as its menu does and waits until it is off, 300 seconds at most unless
    -TimeoutSeconds says otherwise. A VM that is off stays off.

    -Kill turns the VM off at once, as a power cut does: what macOS did not save is lost.
    PowerShell asks before it does that; -Confirm:$false answers for a script.

    Where the VM backs itself up after each shutdown and the vMac-M app doesn't run, the
    cmdlet makes the backup.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Kill
    Turns the VM off at once, as a power cut does.
    .PARAMETER TimeoutSeconds
    How long to wait for macOS to shut down, 5 seconds or more.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Stop-VMac macos

    Shuts macOS down in the VM macos.
    .EXAMPLE
    Get-VMac | Where-Object State -eq running | Stop-VMac

    Shuts down every VM that runs.
    .EXAMPLE
    Stop-VMac ci-mac -Kill -Confirm:$false

    Turns a VM off at once, without a question.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Start-VMac
    .LINK
    Restart-VMac
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$Kill,

        [ValidateRange(5, 86400)]
        [int]$TimeoutSeconds,

        [switch]$PassThru
    )
    begin {
        # A power cut loses unsaved work, a shutdown does not: with -Kill PowerShell asks as it
        # asks for a cmdlet of high impact, which this one otherwise is not.
        if ($Kill -and $ConfirmPreference -eq 'High') { $ConfirmPreference = 'Medium' }
    }
    process {
        foreach ($vm in $Name) {
            $action = if ($Kill) { 'Turn off at once, as a power cut does' } else { 'Shut down' }
            if (-not $PSCmdlet.ShouldProcess($vm, $action)) { continue }
            $arguments = @('stop', $vm)
            if ($Kill) { $arguments += '--kill' }
            if ($PSBoundParameters.ContainsKey('TimeoutSeconds')) { $arguments += '--timeout', "$TimeoutSeconds" }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Stopping $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Restart-VMac {
    <#
    .SYNOPSIS
    Restarts macOS in a VM.
    .DESCRIPTION
    Restarts macOS as its menu does: its apps close first. The VM must run.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Restart-VMac macos

    Restarts macOS in the VM macos.
    .EXAMPLE
    Get-VMac | Where-Object State -eq running | Restart-VMac

    Restarts macOS in every VM that runs.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Reset-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Restart macOS')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('restart', $vm) -Activity "Restarting $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Reset-VMac {
    <#
    .SYNOPSIS
    Resets a VM, as the reset button of a PC does.
    .DESCRIPTION
    Resets a running VM: macOS does not shut down first, and what it did not save is lost. Use
    it where macOS no longer reacts; Restart-VMac restarts a macOS that does. PowerShell asks
    before the reset; -Confirm:$false answers for a script.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Reset-VMac macos

    Asks, then resets the VM macos.
    .EXAMPLE
    Reset-VMac ci-mac -Confirm:$false

    Resets a VM without a question.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Restart-VMac
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Reset without a shutdown')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('reset', $vm) -Activity "Resetting $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Suspend-VMac {
    <#
    .SYNOPSIS
    Pauses a VM.
    .DESCRIPTION
    Stops macOS where it is: it stands still and its processors rest, while the VM keeps its
    memory. Resume-VMac lets it run on.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Suspend-VMac macos

    Pauses the VM macos.
    .EXAMPLE
    Get-VMac | Where-Object State -eq running | Suspend-VMac -PassThru

    Pauses every VM that runs, and lists them.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Resume-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Pause')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('pause', $vm) -Activity "Pausing $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Resume-VMac {
    <#
    .SYNOPSIS
    Lets a paused VM run on.
    .DESCRIPTION
    Continues a VM that Suspend-VMac paused, and one that QEMU paused because the drive of
    Windows was full.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Resume-VMac macos

    Lets the VM macos run on.
    .EXAMPLE
    Get-VMac | Where-Object State -eq paused | Resume-VMac

    Lets every paused VM run on.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Suspend-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Let it run on')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('resume', $vm) -Activity "Resuming $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Show-VMac {
    <#
    .SYNOPSIS
    Shows a running VM in its window, in full screen or in Coherence.
    .DESCRIPTION
    Brings a running VM's window back, or with -Coherence shows macOS's windows on the Windows
    desktop, each on its own. Both need the vMac-M app, which starts where it doesn't run.
    -FullScreen makes the window cover the whole screen.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Coherence
    Shows macOS's windows on the Windows desktop instead of the VM's window.
    .PARAMETER FullScreen
    The window covers the screen it is on: $true, or the switch alone. $false brings it back to
    its size and place, as Ctrl+Alt+Enter in the window does.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Show-VMac macos

    Shows the VM macos in its window.
    .EXAMPLE
    Show-VMac macos -Coherence

    Shows the windows of macOS on the Windows desktop.
    .EXAMPLE
    Show-VMac macos -FullScreen

    Shows macOS in a window that covers the whole screen.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Start-VMac
    #>
    [CmdletBinding(DefaultParameterSetName = 'Window')]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [Parameter(ParameterSetName = 'Coherence')]
        [switch]$Coherence,

        [Parameter(ParameterSetName = 'Window')]
        [switch]$FullScreen,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            $arguments = if ($Coherence) { @('coherence', $vm) } else { @('window', $vm) }
            if ($PSBoundParameters.ContainsKey('FullScreen')) { $arguments += '--full-screen', (ConvertTo-VMacOnOff $FullScreen) }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Showing $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function New-VMac {
    <#
    .SYNOPSIS
    Installs macOS in a new VM.
    .DESCRIPTION
    Makes a new VM and installs macOS in it: the same installation as Install.cmd and the
    Control Center's New VM. Without -Ipsw it downloads macOS from Apple (23.8 GB) where it
    isn't downloaded yet. The progress display shows the steps.

    An installation that stopped goes on where it stopped when you run the same command again.
    Ctrl+C stops it.
    .PARAMETER Name
    The new VM's name: up to 30 letters, digits and hyphens.
    .PARAMETER DisplayName
    What Windows shows of it.
    .PARAMETER Ipsw
    An IPSW file of macOS, or latest for the newest macOS Apple offers.
    .PARAMETER Cpus
    Its processors; without it, as many as suit this PC.
    .PARAMETER MemoryMB
    Its memory in MB; without it, as much as suits this PC.
    .PARAMETER DiskGB
    The most its disk takes, in GB: 256 unless you say otherwise.
    .PARAMETER Resolution
    The size its window opens at, such as 1920x1080.
    .PARAMETER NoShortcuts
    Makes no shortcuts on the desktop and in the Start menu.
    .EXAMPLE
    New-VMac test

    Installs macOS in a new VM named test, with the processors and memory that suit this PC.
    .EXAMPLE
    New-VMac ci-mac -DisplayName 'Build agent' -Cpus 8 -MemoryMB 16384 -DiskGB 128 -NoShortcuts

    Installs macOS in a VM for builds.
    .EXAMPLE
    New-VMac beta -Ipsw D:\Downloads\macOS.ipsw | Start-VMac

    Installs the macOS of an IPSW file and starts the new VM.
    .OUTPUTS
    vMacM.VM: the new VM.
    .LINK
    Copy-VMac
    .LINK
    Remove-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string]$Name,

        [string]$DisplayName,

        [string]$Ipsw,

        [int]$Cpus,

        [int]$MemoryMB,

        [int]$DiskGB,

        [string]$Resolution,

        [switch]$NoShortcuts
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($Name, 'Install macOS in a new VM')) { return }
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('create')
        $arguments.Add($Name)
        if ($PSBoundParameters.ContainsKey('DisplayName')) { Add-VMacOption $arguments '--display-name' $DisplayName }
        if ($Ipsw) {
            # "latest" is a word of the tool; anything else is a file.
            $file = if ($Ipsw -eq 'latest') { 'latest' } else { Resolve-VMacPath $PSCmdlet $Ipsw }
            Add-VMacOption $arguments '--ipsw' $file
        }
        if ($PSBoundParameters.ContainsKey('Cpus')) { Add-VMacOption $arguments '--cpus' "$Cpus" }
        if ($PSBoundParameters.ContainsKey('MemoryMB')) { Add-VMacOption $arguments '--memsize' "$MemoryMB" }
        if ($PSBoundParameters.ContainsKey('DiskGB')) { Add-VMacOption $arguments '--disk-size' "$DiskGB" }
        if ($Resolution) { Add-VMacOption $arguments '--resolution' $Resolution }
        if ($NoShortcuts) { $arguments.Add('--no-shortcuts') }
        $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Installing macOS in $Name" -Target $Name -Take $script:VMacTakeStartHint
        Get-VMacObject -Cmdlet $PSCmdlet -Name (Get-VMacNamedInOutput -Lines $result.Output -Fallback $Name)
    }
}

function Copy-VMac {
    <#
    .SYNOPSIS
    Copies a VM or template.
    .DESCRIPTION
    Copies a VM or template, which must be shut down. -Linked makes a linked clone in seconds:
    it shares the disk of the original and keeps only what it changes. -Template makes a
    template, which doesn't start; new VMs come from it with Copy-VMac again.
    .PARAMETER Name
    The VM or template to copy: the name of its folder, or the name Windows shows of it.
    .PARAMETER NewName
    The name of the copy.
    .PARAMETER Linked
    Makes a linked clone.
    .PARAMETER Template
    Makes a template instead of a VM.
    .PARAMETER PassThru
    Returns the copy.
    .EXAMPLE
    Copy-VMac macos -NewName base -Template

    Makes a template of the VM macos.
    .EXAMPLE
    1..3 | ForEach-Object { Copy-VMac base -NewName "test-$_" -Linked -PassThru } | Start-VMac -View Headless

    Makes three linked clones of a template and starts them with no window.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM: the copy.
    .LINK
    New-VMac
    .LINK
    Remove-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string]$Name,

        [Parameter(Mandatory, Position = 1)]
        [string]$NewName,

        [switch]$Linked,

        [switch]$Template,

        [switch]$PassThru
    )
    process {
        $what = if ($Linked) { "Make the linked clone $NewName" } else { "Copy to $NewName" }
        if (-not $PSCmdlet.ShouldProcess($Name, $what)) { return }
        $arguments = @('clone', $Name, '--name', $NewName)
        if ($Linked) { $arguments += '--linked' }
        if ($Template) { $arguments += '--template' }
        $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Copying $Name" -Target $Name
        if ($PassThru) {
            # "VM NAME is a copy of ...": the name as the tool made it.
            $made = $NewName
            foreach ($line in $result.Output) {
                if ($line -match '^(VM|Template) (?<name>\S+) is a (linked clone|copy) of ') { $made = $Matches['name'] }
            }
            Get-VMacObject -Cmdlet $PSCmdlet -Name $made
        }
    }
}

function Remove-VMac {
    <#
    .SYNOPSIS
    Deletes a VM or template.
    .DESCRIPTION
    Deletes a VM or template and everything in it, its snapshots too. It cannot be undone, so
    PowerShell asks first; -Confirm:$false answers for a script.

    Shared disks that nothing reads any longer go with it, and a VM that shared a disk with it
    alone, such as the original of a linked clone, gets its disk in one file again.
    .PARAMETER Name
    The VM or template: the name of its folder, or the name Windows shows of it.
    .EXAMPLE
    Remove-VMac test-1

    Asks, then deletes the VM test-1.
    .EXAMPLE
    Get-VMac test-* | Remove-VMac -Confirm:$false

    Deletes every VM whose name starts with test-, without a question.
    .EXAMPLE
    Remove-VMac test-1 -WhatIf

    Shows what would be deleted, and deletes nothing.
    .LINK
    Compress-VMac
    .LINK
    Backup-VMac
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Delete the VM and everything in it')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('delete', $vm, '--yes') -Activity "Deleting $vm" -Target $vm
        }
    }
}

function Set-VMac {
    <#
    .SYNOPSIS
    Changes a VM's settings.
    .DESCRIPTION
    Changes one or more settings of a VM. Changes to the hardware (processors, memory,
    displays, the graphics adapter, SSH, rollback mode) take effect at the VM's next start; the
    cmdlet says so where the VM runs.

    Shared folders, smart cards, drives and USB devices have cmdlets of their own:
    Add-VMacSharedFolder, Add-VMacSmartCard, Add-VMacDrive, Connect-VMacUsbDevice.
    .PARAMETER Name
    The VM or template: the name of its folder, or the name Windows shows of it.
    .PARAMETER DisplayName
    What Windows shows of it.
    .PARAMETER Description
    A note about it; empty for none.
    .PARAMETER Group
    Its group in the Control Center; empty for none.
    .PARAMETER Cpus
    Its processors.
    .PARAMETER MemoryMB
    Its memory in MB.
    .PARAMETER Displays
    Its displays, 1 to 4, each in a window.
    .PARAMETER Resolution
    The size each window opens at, such as 1920x1080; one for each display.
    .PARAMETER DisplayRefresh
    The most pictures a second macOS's display shows: a number from 24 to 480, or screen for as
    many as the PC's screen shows. More than 60 take an emulated processor longer than there is time.
    .PARAMETER DisplayRest
    The display rests at one picture a second while nobody looks at it, which leaves the
    processors and the graphics adapter to builds: with no window, or in Coherence with no window
    of macOS open. $true or $false; $false keeps the display at its rate, as tests that drive a
    Mac app by its windows need it in a VM with no window.
    .PARAMETER KeepCode
    QEMU keeps the code it translated of macOS's programs in the VM's folder, up to 4 GB, and
    takes it from there instead of translating it again: a program's first run after a start of
    the VM takes less time. $true or $false; $false deletes what was kept.
    .PARAMETER LargePages
    QEMU keeps the VM's memory in large pages of Windows, where your account may lock pages in
    memory (Set-VMacHost -LargePages $true): macOS runs faster, and the memory stays the VM's
    while it runs. $true or $false; $false leaves the VM pages of 4 KB.
    .PARAMETER Gpu
    The graphics adapter of this PC that draws macOS's screen and decodes and encodes its video:
    auto, monitor, power-saving, or its number or name, as Get-VMacHost shows them in
    GraphicsAdapters. auto takes the only one, or a graphics card before the processor's own;
    monitor takes the one that drives the screen the VM's window opens on; power-saving takes the
    processor's own before a graphics card. Get-VMac shows what a VM is set to in GraphicsAdapter.
    .PARAMETER DisplayColors
    The colors of macOS's display: Auto (Display P3's on a screen whose colors Windows manages, as
    with HDR on, else sRGB's), SRGB or P3.
    .PARAMETER VariableRefresh
    Whether a G-SYNC, FreeSync or Adaptive-Sync screen that the VM's window covers refreshes as
    macOS's pictures come: auto, off, or the screen's range of rates in hertz, such as 48-144,
    where Windows does not tell it.
    .PARAMETER SshPort
    SSH from Windows: localhost and this number lead to macOS's SSH; 0 for none.
    .PARAMETER StartupView
    How it starts: Window, Coherence or Headless.
    .PARAMETER FullScreen
    Its window covers the whole screen as it opens: $true or $false. Ctrl+Alt+Enter in the window
    changes it at any time.
    .PARAMETER Autostart
    Starts it with Windows: UserLogon as you sign in, StartHost as Windows starts (needs
    vMac-M's service), or Off.
    .PARAMETER AutostartDelay
    Seconds to wait before it starts with Windows.
    .PARAMETER SharedClipboard
    Copy and paste between Windows and macOS: $true or $false.
    .PARAMETER DragAndDrop
    Drag files and text between Windows and macOS's windows in Coherence: $true or $false.
    .PARAMETER WindowSurfaces
    Coherence shows each macOS window from a picture of its own, whole and with macOS's shadow:
    $true or $false. macOS asks once whether vMac-M Windows may record the screen. With $false,
    and until macOS allows it, each window is cut out of the picture of macOS's whole screen.
    .PARAMETER OpenInWindows
    macOS opens its files in programs of Windows, with "Open in Windows" in Finder's Open With
    and with vmac-open in Terminal: $true or $false. With $false, vMac-M asks in Windows at the
    first file.
    .PARAMETER Notifications
    macOS's notifications in Windows' notification center: Coherence (while the VM shows in
    Coherence), Always or Off.
    .PARAMETER Keymap
    The shortcuts of macOS's windows in Coherence: Windows (Ctrl+C copies) or Mac (the Mac's
    own, with the Windows key as Command). Get-VMacKeymapRule lists the rules of the first.
    .PARAMETER Docker
    macOS's docker command uses Docker Desktop on Windows: $true or $false.
    .PARAMETER RollbackMode
    Forgets every change to the disk at shutdown: $true or $false.
    .PARAMETER FileHistory
    Backs the VM up after each shutdown, for File History: $true or $false.
    .PARAMETER Icon
    A picture for its shortcuts and windows (.ico, .png, .jpg, .bmp, .gif), or default.
    .PARAMETER Template
    Makes it a template ($true), or a VM again ($false).
    .PARAMETER SmartCardExclusive
    Windows does not use the smart cards while macOS has them: $true or $false.
    .PARAMETER QemuArgs
    More QEMU arguments of your own, in one string quoted as a POSIX shell quotes; empty for none.
    .PARAMETER PassThru
    Returns the VM with its new settings.
    .EXAMPLE
    Set-VMac macos -Cpus 8 -MemoryMB 16384

    Gives the VM macos 8 processors and 16 GB of memory from its next start.
    .EXAMPLE
    Set-VMac ci-mac -RollbackMode $true -StartupView Headless -Autostart StartHost

    Makes a build agent of a VM: it forgets each run's changes and starts with Windows, with no window.
    .EXAMPLE
    Get-VMac test-* | Set-VMac -Group Tests -PassThru

    Puts every VM whose name starts with test- into the group Tests, and lists them.
    .EXAMPLE
    Set-VMac macos -Gpu 'RTX 4080' -Keymap Mac -Notifications Always

    Draws macOS with the graphics card that has RTX 4080 in its name, gives its windows the
    Mac's own shortcuts in Coherence, and shows its notifications in Windows all the time.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Get-VMac
    .LINK
    Add-VMacSharedFolder
    .LINK
    Get-VMacHost
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [string]$DisplayName,

        [AllowEmptyString()]
        [string]$Description,

        [AllowEmptyString()]
        [string]$Group,

        [int]$Cpus,

        [int]$MemoryMB,

        [int]$Displays,

        [string[]]$Resolution,

        [string]$DisplayRefresh,

        [bool]$DisplayRest,

        [bool]$KeepCode,

        [bool]$LargePages,

        [Alias('GraphicsAdapter')]
        [string]$Gpu,

        [ValidateSet('Auto', 'SRGB', 'P3')]
        [string]$DisplayColors,

        [ValidatePattern('^\s*(auto|off|\d{1,4}\s*-\s*\d{1,4})\s*$')]
        [string]$VariableRefresh,

        [int]$SshPort,

        [ValidateSet('Window', 'Coherence', 'Headless')]
        [string]$StartupView,

        [bool]$FullScreen,

        [ValidateSet('Off', 'UserLogon', 'StartHost', 'user-logon', 'start-host')]
        [string]$Autostart,

        [int]$AutostartDelay,

        [bool]$SharedClipboard,

        [bool]$DragAndDrop,

        [bool]$WindowSurfaces,

        [bool]$OpenInWindows,

        [ValidateSet('Coherence', 'Always', 'Off')]
        [string]$Notifications,

        [ValidateSet('Windows', 'Mac')]
        [string]$Keymap,

        [bool]$Docker,

        [bool]$RollbackMode,

        [bool]$FileHistory,

        [string]$Icon,

        [bool]$Template,

        [bool]$SmartCardExclusive,

        [AllowEmptyString()]
        [string]$QemuArgs,

        [switch]$PassThru
    )
    begin {
        $options = New-Object System.Collections.Generic.List[string]
        $changed = New-Object System.Collections.Generic.List[string]
        # The options in the order of the tool's help: the order makes no difference to the tool.
        $texts = [ordered]@{
            DisplayName = '--name'; Description = '--description'; Group = '--group'; DisplayRefresh = '--display-refresh'; Gpu = '--gpu'
            VariableRefresh = '--variable-refresh'; QemuArgs = '--qemu-args'
        }
        $numbers = [ordered]@{
            Cpus = '--cpus'; MemoryMB = '--memsize'; Displays = '--displays'; SshPort = '--ssh-port'; AutostartDelay = '--autostart-delay'
        }
        $switches = [ordered]@{
            DisplayRest = '--display-rest'; FullScreen = '--full-screen'
            SharedClipboard = '--shared-clipboard'; DragAndDrop = '--drag-and-drop'; WindowSurfaces = '--window-surfaces'
            OpenInWindows = '--open-in-windows'; Docker = '--docker'
            RollbackMode = '--rollback-mode'; FileHistory = '--file-history'; Template = '--template'; SmartCardExclusive = '--smart-card-exclusive'
            KeepCode = '--keep-code'; LargePages = '--large-pages'
        }
        foreach ($parameter in $texts.Keys) {
            if ($PSBoundParameters.ContainsKey($parameter)) { Add-VMacOption $options $texts[$parameter] ([string]$PSBoundParameters[$parameter]); $changed.Add($parameter) }
        }
        foreach ($parameter in $numbers.Keys) {
            if ($PSBoundParameters.ContainsKey($parameter)) { Add-VMacOption $options $numbers[$parameter] ([string]$PSBoundParameters[$parameter]); $changed.Add($parameter) }
        }
        foreach ($parameter in $switches.Keys) {
            if ($PSBoundParameters.ContainsKey($parameter)) { Add-VMacOption $options $switches[$parameter] (ConvertTo-VMacOnOff $PSBoundParameters[$parameter]); $changed.Add($parameter) }
        }
        if ($PSBoundParameters.ContainsKey('Resolution')) { Add-VMacOption $options '--resolution' ($Resolution -join ','); $changed.Add('Resolution') }
        if ($PSBoundParameters.ContainsKey('DisplayColors')) { Add-VMacOption $options '--display-colors' $DisplayColors.ToLowerInvariant(); $changed.Add('DisplayColors') }
        if ($PSBoundParameters.ContainsKey('StartupView')) { Add-VMacOption $options '--startup-view' $StartupView.ToLowerInvariant(); $changed.Add('StartupView') }
        if ($PSBoundParameters.ContainsKey('Notifications')) { Add-VMacOption $options '--notifications' $Notifications.ToLowerInvariant(); $changed.Add('Notifications') }
        if ($PSBoundParameters.ContainsKey('Keymap')) { Add-VMacOption $options '--keymap' $Keymap.ToLowerInvariant(); $changed.Add('Keymap') }
        if ($PSBoundParameters.ContainsKey('Autostart')) {
            $value = switch ($Autostart) { 'UserLogon' { 'user-logon' } 'StartHost' { 'start-host' } default { $Autostart.ToLowerInvariant() } }
            Add-VMacOption $options '--autostart' $value
            $changed.Add('Autostart')
        }
        if ($PSBoundParameters.ContainsKey('Icon')) {
            $file = if ($Icon -eq 'default') { 'default' } else { Resolve-VMacPath $PSCmdlet $Icon }
            Add-VMacOption $options '--icon' $file
            $changed.Add('Icon')
        }
        if ($options.Count -eq 0) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Give a setting to change, such as -Cpus 8. Get-Help Set-VMac lists them.' `
                        -ErrorId 'VMacNoSetting' -Category InvalidArgument -Target $null))
        }
    }
    process {
        foreach ($vm in $Name) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options $options.ToArray() -Action ('Change ' + ($changed -join ', ')) -PassThru $PassThru
        }
    }
}

# ==================================================================================================
# The cmdlets for what a VM has of this PC: shared folders, smart card readers and whole drives.
# They change the VM's settings; the changes take effect at the VM's next start.
# ==================================================================================================

function Add-VMacSharedFolder {
    <#
    .SYNOPSIS
    Shares a folder of Windows with a VM.
    .DESCRIPTION
    Shares a folder of Windows with macOS, which shows it at /Volumes/NAME from the VM's next
    start. macOS reads and writes in it unless -Access ReadOnly.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER ShareName
    The name macOS shows the folder by.
    .PARAMETER Path
    The folder of Windows.
    .PARAMETER Access
    ReadWrite: macOS writes in it. ReadOnly: it only reads.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Add-VMacSharedFolder macos Projects C:\Users\me\Projects

    Shares a folder with the VM macos; macOS shows it at /Volumes/Projects.
    .EXAMPLE
    (Get-VMac macos).SharedFolders | Add-VMacSharedFolder -VMName test-1

    Gives the VM test-1 the shared folders of the VM macos.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Set-VMacSharedFolder
    .LINK
    Remove-VMacSharedFolder
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [string]$ShareName,

        [Parameter(Mandatory, Position = 2, ValueFromPipelineByPropertyName)]
        [string]$Path,

        [Parameter(ValueFromPipelineByPropertyName)]
        [ValidateSet('ReadWrite', 'ReadOnly')]
        [string]$Access = 'ReadWrite',

        [switch]$PassThru
    )
    process {
        $mode = if ($Access -eq 'ReadOnly') { 'ro' } else { 'rw' }
        $options = @('--shf-host-add', $ShareName, '--path', (Resolve-VMacPath $PSCmdlet $Path), '--mode', $mode)
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options $options -Action "Share $Path as $ShareName" -PassThru $PassThru
        }
    }
}

function Set-VMacSharedFolder {
    <#
    .SYNOPSIS
    Changes a shared folder of a VM.
    .DESCRIPTION
    Changes the folder of Windows a shared folder leads to, or whether macOS writes in it. The
    change takes effect at the VM's next start.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER ShareName
    The shared folder's name, as Get-VMac shows it in SharedFolders.
    .PARAMETER Path
    Another folder of Windows.
    .PARAMETER Access
    ReadWrite: macOS writes in it. ReadOnly: it only reads.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Set-VMacSharedFolder macos Projects -Access ReadOnly

    macOS only reads in the shared folder Projects from the VM's next start.
    .EXAMPLE
    Set-VMacSharedFolder macos Projects -Path D:\Projects -PassThru

    Points the shared folder at another folder of Windows, and returns the VM.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Add-VMacSharedFolder
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [string]$ShareName,

        [string]$Path,

        [ValidateSet('ReadWrite', 'ReadOnly')]
        [string]$Access,

        [switch]$PassThru
    )
    process {
        $options = @('--shf-host-set', $ShareName)
        if ($Path) { $options += '--path', (Resolve-VMacPath $PSCmdlet $Path) }
        if ($Access) { $options += '--mode', $(if ($Access -eq 'ReadOnly') { 'ro' } else { 'rw' }) }
        if ($options.Count -eq 2) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Give what to change: -Path, -Access or both.' `
                        -ErrorId 'VMacNoSetting' -Category InvalidArgument -Target $ShareName))
        }
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options $options -Action "Change the shared folder $ShareName" -PassThru $PassThru
        }
    }
}

function Remove-VMacSharedFolder {
    <#
    .SYNOPSIS
    Shares a folder with a VM no longer.
    .DESCRIPTION
    Takes a shared folder out of a VM's settings. The folder of Windows and its files stay.
    macOS no longer shows it from the VM's next start.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER ShareName
    The shared folder's name, as Get-VMac shows it in SharedFolders.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Remove-VMacSharedFolder macos Projects

    Shares the folder Projects with the VM macos no longer.
    .EXAMPLE
    (Get-VMac macos).SharedFolders | Where-Object Access -eq ReadWrite | Remove-VMacSharedFolder

    Takes away every shared folder of the VM macos that macOS writes in.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Add-VMacSharedFolder
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [string]$ShareName,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options @('--shf-host-del', $ShareName) -Action "Share $ShareName no longer" -PassThru $PassThru
        }
    }
}

function Add-VMacSmartCard {
    <#
    .SYNOPSIS
    Gives a VM the smart card in a reader of this PC.
    .DESCRIPTION
    macOS gets the card in a smart card reader, or a security key such as a YubiKey, from the
    VM's next start. A reader that is not plugged in now counts once it is.
    Get-VMacSmartCardReader lists the readers Windows knows.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Reader
    The reader's name, or part of it; * for every reader.
    .PARAMETER Exclusive
    Windows does not use the cards while macOS has them. Set-VMac -SmartCardExclusive $false ends that.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Add-VMacSmartCard macos YubiKey

    Gives the VM macos the security key whose reader has YubiKey in its name.
    .EXAMPLE
    Get-VMacSmartCardReader | Add-VMacSmartCard -VMName macos -Exclusive

    Gives the VM every reader Windows knows now, for macOS alone.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Remove-VMacSmartCard
    .LINK
    Get-VMacSmartCardReader
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [string]$Reader,

        [switch]$Exclusive,

        [switch]$PassThru
    )
    process {
        $options = @('--smart-card-add', $Reader)
        if ($Exclusive) { $options += '--smart-card-exclusive', 'on' }
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options $options -Action "Give macOS the smart card reader $Reader" -PassThru $PassThru
        }
    }
}

function Remove-VMacSmartCard {
    <#
    .SYNOPSIS
    Gives a VM a reader's smart card no longer.
    .DESCRIPTION
    Takes a smart card reader out of a VM's settings: macOS no longer gets its card from the
    VM's next start.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Reader
    The reader as the VM's settings name it: Get-VMac shows it in SmartCardReaders.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Remove-VMacSmartCard macos YubiKey

    The VM macos gets the reader YubiKey no longer.
    .EXAMPLE
    (Get-VMac macos).SmartCardReaders | ForEach-Object { Remove-VMacSmartCard macos $_ }

    Takes every reader out of the VM's settings.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Add-VMacSmartCard
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [string]$Reader,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options @('--smart-card-del', $Reader) -Action "Give macOS the smart card reader $Reader no longer" -PassThru $PassThru
        }
    }
}

function Add-VMacDrive {
    <#
    .SYNOPSIS
    Gives a VM a whole drive of this PC.
    .DESCRIPTION
    macOS gets a drive of this PC as an internal disk, APFS and HFS+ too. While the VM runs
    the drive is macOS's alone: Windows takes it offline, and asks for administrator rights at
    each start of the VM. Get-VMacDisk lists the drives and whether a VM can have each.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Drive
    The drive's number, as Get-VMacDisk shows it, or its ID.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Add-VMacDrive macos 2

    Gives the VM macos drive 2 from its next start.
    .EXAMPLE
    Get-VMacDisk | Where-Object { $_.Available -and $_.Formats -match 'APFS' } | Add-VMacDrive -VMName macos

    Gives the VM every drive with APFS on it that a VM can have.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Remove-VMacDrive
    .LINK
    Get-VMacDisk
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('Number', 'Id')]
        [string]$Drive,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options @('--device-add', 'hdd', '--device', $Drive) -Action "Give macOS drive $Drive" -PassThru $PassThru
        }
    }
}

function Remove-VMacDrive {
    <#
    .SYNOPSIS
    Gives a drive back to Windows.
    .DESCRIPTION
    Takes a drive of this PC out of a VM's settings: Windows keeps it from the VM's next start.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Drive
    The drive's number, as Get-VMacDisk shows it, or its ID, as Get-VMac shows it in PhysicalDrives.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Remove-VMacDrive macos 2

    The VM macos gets drive 2 no longer.
    .EXAMPLE
    (Get-VMac macos).PhysicalDrives | Remove-VMacDrive

    Gives every drive of the VM macos back to Windows.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Add-VMacDrive
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('Number', 'Id')]
        [string]$Drive,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $VMName) {
            Invoke-VMacSet -Cmdlet $PSCmdlet -Name $vm -Options @('--device-del', $Drive) -Action "Give drive $Drive back to Windows" -PassThru $PassThru
        }
    }
}

# ==================================================================================================
# The cmdlets that work inside a running macOS: run a command, open a shell, renew vMac-M's tools.
# ==================================================================================================

function Test-VMacCommandToolFailure {
    # Whether "vmacmctl exec" itself failed, as opposed to the command it ran: exec passes on
    # the command's exit code and errors, so only the tool's own sentences tell the two apart.
    param([int]$ExitCode, [string]$Message)
    if ($ExitCode -eq 2 -and $Message -match '^vmacmctl exec: ') { return $true }
    if ($ExitCode -ne 1) { return $false }
    return ($Message -match ' is not running\. "vmacmctl start .+" starts it\.\s*$' -or
        $Message -match '^There is no VM named .+\. "vmacmctl list -a" lists them\.\s*$' -or
        $Message -match ' is a template, not a VM\. ' -or
        $Message -match $script:VMacSigningFailure)
}

# What a tool says where it can't read a signing certificate or provisioning profile, or can't
# make the keychain for them in macOS: the command did not run. The tool's own sentences
# (Signing.cs).
$script:VMacSigningFailure = '^(' + (@(
        'There is no file .+ and no environment variable .+ for a (certificate \(\.p12\)|provisioning profile)\.'
        'The environment variable .+ (is empty or not set|holds no Base64): it should hold a (certificate \(\.p12\)|provisioning profile) '
        'The environment variable .+, for the certificate''s password, is not set\.'
        '--keychain-cert auto reads the environment variables '
        '.+ holds no (\.p12 file: export the certificate|provisioning profile\.)'
        'Name a certificate \(--keychain-cert\) or a provisioning profile \(--provisioning-profile\)\.'
        'The signing keychain could not be made in .+: '
    ) -join '|') + ')'

function Invoke-VMacCommand {
    <#
    .SYNOPSIS
    Runs a command in macOS.
    .DESCRIPTION
    Runs a command in a running VM's macOS and returns the lines it prints. Its exit code is in
    $LASTEXITCODE, as after a program of Windows.

    -Command is a line for the shell of macOS, so pipes and quotes work as in Terminal.
    -FilePath with -ArgumentList runs a program directly, each argument as it is.

    The command runs as root. -User runs it as that user, in a login shell with the user's PATH
    (Homebrew's too) and in the user's session of macOS, where the clipboard, open and the
    Simulator work as in Terminal.

    What comes down the pipeline goes to the command's input: strings as lines of UTF-8, byte
    arrays as they are.

    What the command prints as errors: where it succeeded, they are warnings. Where it failed,
    they are the message of an error that does not end a script; -ErrorAction Stop makes it
    end one. With -PassThru there is neither: the object has the exit code, the output and the
    errors. An error always ends the cmdlet where the VM does not run or does not exist, or
    where a signing certificate can't be read.

    Everything comes when the command has ended. -Live passes the lines on as the command
    prints them, as a build's log should come: down the pipeline, or with -PassThru to the
    console. What the command prints as errors then shows at once, as warnings.

    -KeychainCertificate gives the command signing certificates for this run alone. vMac-M
    makes a keychain for them in macOS, where codesign and xcodebuild find the identities and
    ask nothing, and deletes it when the command has ended. With -Live the command finds the
    keychain's path in $VMACM_KEYCHAIN.

    The lines are text. Binary data, such as tar's, keeps its bytes through a shared folder or
    through "cmd /c vmacmctl exec ... > file".

    Ctrl+C stops the command in macOS with every program it started.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER Command
    A line for the shell of macOS.
    .PARAMETER FilePath
    A program of macOS to run directly: its path, or its name on the PATH.
    .PARAMETER ArgumentList
    The program's arguments.
    .PARAMETER User
    The macOS user to run it as; root without it.
    .PARAMETER TimeoutSeconds
    Seconds before the command is stopped: 3600 unless you say otherwise. A stopped command has exit code 124.
    .PARAMETER NoInput
    The command gets no input, whatever comes down the pipeline.
    .PARAMETER Live
    Passes on what the command prints while it runs; without it, when the command has ended.
    .PARAMETER KeychainCertificate
    Signing certificates for this run alone: each a .p12 file of Windows, the name of an
    environment variable that holds the file in Base64, or auto for VMACM_CERTIFICATE. They go
    into a keychain that vMac-M makes in macOS for the run and deletes after it.
    .PARAMETER KeychainCertificatePasswordVariable
    The name of the environment variable with the certificates' password, never the password
    itself. Without it: NAME_PASSWORD after a certificate's variable, else P12_PASSWORD.
    .PARAMETER ProvisioningProfile
    Provisioning profiles for this run alone: each a file of Windows, or the name of an
    environment variable that holds it in Base64.
    .PARAMETER InputObject
    What the command reads as its input.
    .PARAMETER PassThru
    Returns one object with ExitCode, Output and ErrorOutput instead of the lines.
    .EXAMPLE
    Invoke-VMacCommand macos 'sw_vers -productVersion'

    Prints the version of macOS in the VM macos.
    .EXAMPLE
    Invoke-VMacCommand ci-mac -User builder 'cd /Volumes/Source/app && xcodebuild -scheme App build'
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

    Builds as the user builder, and stops the script where the build failed.
    .EXAMPLE
    Get-Content notes.txt | Invoke-VMacCommand macos -User me 'pbcopy'

    Puts a file of Windows on macOS's clipboard.
    .EXAMPLE
    $r = Invoke-VMacCommand macos -FilePath /usr/bin/defaults -ArgumentList read, com.apple.dock, autohide -PassThru
    $r.ExitCode

    Runs a program with its arguments and keeps exit code, output and errors in one object.
    .EXAMPLE
    Invoke-VMacCommand ci-mac -User builder -Live 'cd ~/app && ./archive.sh' -KeychainCertificate BUILD_CERTIFICATE -ProvisioningProfile C:\ci\App.mobileprovision

    Shows a build's lines as they come. The build signs with the certificate that the
    environment variable BUILD_CERTIFICATE holds in Base64, and with a provisioning profile of Windows.
    .OUTPUTS
    The lines the command printed, or with -PassThru a vMacM.CommandResult.
    .LINK
    Enter-VMac
    .LINK
    Start-VMac
    .LINK
    Invoke-VMacJob
    #>
    [CmdletBinding(DefaultParameterSetName = 'Command', SupportsShouldProcess)]
    [OutputType('System.String', 'vMacM.CommandResult')]
    param(
        [Parameter(Mandatory, Position = 0)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ParameterSetName = 'Command')]
        [string]$Command,

        [Parameter(Mandatory, ParameterSetName = 'File')]
        [string]$FilePath,

        [Parameter(ParameterSetName = 'File')]
        [Alias('Args')]
        [string[]]$ArgumentList,

        [string]$User,

        [ValidateRange(1, 604800)]
        [int]$TimeoutSeconds,

        [switch]$NoInput,

        [switch]$Live,

        [Alias('KeychainCert')]
        [string[]]$KeychainCertificate,

        [string]$KeychainCertificatePasswordVariable,

        [string[]]$ProvisioningProfile,

        [Parameter(ValueFromPipeline)]
        [object]$InputObject,

        [switch]$PassThru
    )
    begin {
        $incoming = New-Object System.IO.MemoryStream
    }
    process {
        if ($NoInput -or -not $PSBoundParameters.ContainsKey('InputObject')) { return }
        # A byte array is one piece of data; anything else is lines, ended as macOS ends them.
        if ($InputObject -is [byte[]]) {
            $incoming.Write($InputObject, 0, $InputObject.Length)
            return
        }
        foreach ($item in @($InputObject)) {
            if ($item -is [byte[]]) { $incoming.Write($item, 0, $item.Length) }
            elseif ($item -is [byte]) { $incoming.WriteByte($item) }
            else {
                $bytes = $script:VMacUtf8.GetBytes([string]$item + "`n")
                $incoming.Write($bytes, 0, $bytes.Length)
            }
        }
    }
    end {
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('exec')
        $arguments.Add($VMName)
        if ($User) { Add-VMacOption $arguments '--user' $User }
        if ($PSBoundParameters.ContainsKey('TimeoutSeconds')) { Add-VMacOption $arguments '--timeout' "$TimeoutSeconds" }
        if ($NoInput) { $arguments.Add('-n') }
        if ($Live) { $arguments.Add('--live') }
        Add-VMacSigningOption $PSCmdlet $arguments $PSBoundParameters
        # After "--" nothing is an option of the tool, so a command may begin with a dash.
        $arguments.Add('--')
        if ($PSCmdlet.ParameterSetName -eq 'File') {
            # A list nobody gave is nothing, not a list: asked for as such.
            if ($null -eq $ArgumentList -or $ArgumentList.Length -eq 0) {
                # One word is a line for the shell: in quotes, the shell runs the file of that name.
                $arguments.Add((ConvertTo-VMacShellWord $FilePath))
                $shown = $FilePath
            }
            else {
                $arguments.Add($FilePath)
                $arguments.AddRange($ArgumentList)
                $shown = "$FilePath $($ArgumentList -join ' ')"
            }
        }
        else {
            $arguments.Add($Command)
            $shown = $Command
        }
        if (-not $PSCmdlet.ShouldProcess($VMName, "Run in macOS: $shown")) { return }

        if ($Live) {
            # The tool passes on what the command prints while it runs, and the lines go on as
            # they come: down the pipeline, or with -PassThru to the console. What the command
            # prints as errors shows at once; the tool's own words about a command that did not
            # run are the error's alone.
            $flow = @{
                PassThru = [bool]$PassThru
                Lines    = New-Object System.Collections.Generic.List[string]
                Errors   = New-Object System.Collections.Generic.List[string]
            }
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -InputBytes $incoming.ToArray() -NoThrow -Target $VMName `
                -OnOutput {
                    param($text)
                    $flow.Lines.Add($text)
                    if ($flow.PassThru) { Write-Host $text } else { $Cmdlet.WriteObject($text) }
                } `
                -OnError {
                    param($text)
                    if (& $script:VMacKeychainNote $text) {
                        Write-Host $text
                        return
                    }
                    $flow.Errors.Add($text)
                    if (-not $text.Trim() -or $text -match '^Usage: vmacmctl ' -or (Test-VMacCommandToolFailure -ExitCode 1 -Message $text) -or
                        (Test-VMacCommandToolFailure -ExitCode 2 -Message $text)) { return }
                    if ($flow.PassThru) { Write-Host $text } else { Write-Warning $text }
                }
            $printed = $flow.Lines.ToArray()
            $printedErrors = $flow.Errors.ToArray()
        }
        else {
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -InputBytes $incoming.ToArray() -NoThrow -Target $VMName `
                -Note $script:VMacKeychainNote
            $printed = $result.Output
            $printedErrors = $result.ErrorOutput
        }
        $global:LASTEXITCODE = $result.ExitCode
        $said = (@($printedErrors | Where-Object { $_ -notmatch '^Usage: vmacmctl ' }) -join [Environment]::NewLine).Trim()
        if (Test-VMacCommandToolFailure -ExitCode $result.ExitCode -Message $said) {
            $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $said
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $said -ErrorId $failure.ErrorId -Category $failure.Category `
                        -Target $VMName -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode))
        }
        if ($PassThru) {
            return [pscustomobject]@{
                PSTypeName  = 'vMacM.CommandResult'
                VMName      = $VMName
                ExitCode    = $result.ExitCode
                Output      = $printed
                ErrorOutput = $printedErrors
            }
        }
        # With -Live the lines went down the pipeline as they came, and the errors showed as warnings.
        if (-not $Live) { $printed }
        if ($result.ExitCode -eq 0) {
            if (-not $Live) {
                foreach ($line in $printedErrors) {
                    if ($line.Trim()) { Write-Warning $line }
                }
            }
            return
        }
        $message = if ($said) { $said } else { "The command ended with exit code $($result.ExitCode)." }
        $errorId = 'VMacCommandFailed'
        $category = [System.Management.Automation.ErrorCategory]::InvalidResult
        if ($result.ExitCode -eq 124) { $errorId = 'VMacCommandTimedOut'; $category = [System.Management.Automation.ErrorCategory]::OperationTimeout }
        elseif ($result.ExitCode -eq 130) { $errorId = 'VMacCommandStopped'; $category = [System.Management.Automation.ErrorCategory]::OperationStopped }
        $PSCmdlet.WriteError((New-VMacError -Message $message -ErrorId $errorId -Category $category -Target $VMName `
                    -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode))
    }
}

function Enter-VMac {
    <#
    .SYNOPSIS
    Opens a shell in macOS.
    .DESCRIPTION
    Opens an interactive shell in a running VM's macOS through SSH, with Windows' own SSH
    client, in this console. exit ends it; its exit code is in $LASTEXITCODE.

    It needs SSH from Windows (Set-VMac -SshPort) and Remote Login in macOS: System Settings >
    General > Sharing.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER User
    The macOS user to sign in as; without it, the name of your Windows user.
    .EXAMPLE
    Enter-VMac macos -User me

    Opens a shell in the VM macos as the user me.
    .EXAMPLE
    Set-VMac macos -SshPort 2222
    Restart-VMac macos
    Enter-VMac macos

    Gives a VM SSH from Windows, which takes effect at its next start, and opens a shell.
    .LINK
    Invoke-VMacCommand
    .LINK
    Set-VMac
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [string]$User
    )
    process {
        # The shell has the console, so the tool's own words would pass by unread: what it
        # checks first is checked here, and is an error of the cmdlet.
        $vm = Get-VMacObject -Cmdlet $PSCmdlet -Name $VMName | Select-Object -First 1
        if ($null -ne $vm -and $vm.Template) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message "$($vm.DisplayName) is a template, not a VM. Copy-VMac $($vm.Name) -NewName NAME makes a VM of it." `
                        -ErrorId 'VMNotRunning' -Category InvalidOperation -Target $VMName))
        }
        if ($null -eq $vm -or $vm.State -eq 'stopped') {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message "$VMName is not running. Start-VMac $VMName starts it." `
                        -ErrorId 'VMNotRunning' -Category InvalidOperation -Target $VMName))
        }
        if ($vm.SshPort -eq 0) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message ("$($vm.DisplayName) has no SSH from Windows yet. Set-VMac $($vm.Name) -SshPort 2222 " +
                        'gives it from its next start; turn on Remote Login in macOS too (System Settings > General > Sharing).') `
                        -ErrorId 'VMacNoSsh' -Category InvalidOperation -Target $VMName))
        }
        $arguments = @('enter', $vm.Name)
        if ($User) { $arguments += '--user', $User }
        Invoke-VMacConsoleTool -Cmdlet $PSCmdlet -Arguments $arguments
        if ($LASTEXITCODE -eq 255) {
            # SSH's own exit code for a connection that did not come about; its reason is on the console.
            $PSCmdlet.WriteError((New-VMacError -Message ("SSH did not reach macOS in $($vm.DisplayName). Turn on Remote Login in macOS: " +
                        'System Settings > General > Sharing.') -ErrorId 'VMacSshFailed' -Category ConnectionError -Target $VMName -ExitCode 255))
        }
    }
}

function Install-VMacTools {
    <#
    .SYNOPSIS
    Puts vMac-M's tools into a running macOS again.
    .DESCRIPTION
    Installs vMac-M's tools for macOS in a running VM: the agent for the clipboard, Coherence
    and shared folders. vMac-M does that by itself where they are older than its own; this
    cmdlet does it at once, for a macOS whose tools were removed or damaged.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Install-VMacTools macos

    Puts the tools into the VM macos again.
    .EXAMPLE
    Get-VMac | Where-Object { $_.State -eq 'running' -and -not $_.ToolsVersion } | Install-VMacTools -PassThru

    Puts the tools into every running VM that has none yet, and lists those VMs.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Get-VMacHost
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, "Install vMac-M's tools in macOS")) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('installtools', $vm) -Activity "Installing vMac-M's tools in $vm" -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

# ==================================================================================================
# The cmdlets for what Windows and macOS share on the desktop: pictures of a VM's screen, files
# copied between the two, files of Windows opened in Mac apps, one Mac app on the Windows
# desktop, the Mac apps under "Open with", and the shortcuts of Coherence.
# ==================================================================================================

function Resolve-VMacItemPath {
    # The files and folders of Windows a path names, each whole: the path itself where something
    # has that name, else what it fits as a pattern (*.zip), as PowerShell's own cmdlets read
    # one. A path that names nothing and fits nothing stays as it is, and the tool says so.
    param($Cmdlet, [string]$Path)
    $full = Resolve-VMacPath $Cmdlet $Path
    if ([System.IO.File]::Exists($full) -or [System.IO.Directory]::Exists($full)) { return $full }
    if ([System.Management.Automation.WildcardPattern]::ContainsWildcardCharacters($Path)) {
        try {
            $provider = $null
            $found = @($Cmdlet.SessionState.Path.GetResolvedProviderPathFromPSPath($Path, [ref]$provider))
            if ($found.Count -gt 0 -and $provider.Name -eq 'FileSystem') { return $found }
        }
        catch {
            # No pattern PowerShell reads: the tool gets the path as it is.
            $found = @()
        }
    }
    return $full
}

function Test-VMacMacPath {
    # Whether a path of "vmacmctl copy" is one of macOS: it has mac: before it.
    param([string]$Path)
    return $Path -match '^mac:.'
}

function Find-VMacOpenWith {
    # The entries of "Open with" a word names, as the tools read the word: a bundle ID, an
    # app's name, or a part of a name.
    param([object[]]$Entries, [string]$Key)
    $found = @($Entries | Where-Object { $_.Bundle -eq $Key })
    if ($found.Count -eq 0) { $found = @($Entries | Where-Object { $_.Name -eq $Key }) }
    if ($found.Count -eq 0) { $found = @($Entries | Where-Object { $_.Name.IndexOf($Key, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 }) }
    return $found
}

function Save-VMacScreenshot {
    <#
    .SYNOPSIS
    Saves a picture of a VM's screen.
    .DESCRIPTION
    Saves a picture of a running VM's screen and returns the file. It works in Coherence and
    for a VM that runs with no window too. Without -Path the picture goes to Pictures\vMac-M as
    a PNG file, under the VM's name and the time.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER Path
    The picture's file: its name ends in .png, .jpg or .bmp. It goes with one VM.
    .EXAMPLE
    Save-VMacScreenshot macos

    Saves a picture of the screen of the VM macos into Pictures\vMac-M.
    .EXAMPLE
    Get-VMac | Where-Object State -eq running | Save-VMacScreenshot | Invoke-Item

    Saves a picture of every running VM's screen, and opens the pictures.
    .EXAMPLE
    Save-VMacScreenshot ci-mac C:\Logs\ci-mac.jpg

    Saves the picture as a JPEG file of your choice.
    .OUTPUTS
    System.IO.FileInfo: the picture.
    .LINK
    Show-VMac
    .LINK
    Save-VMacSimulatorScreenshot
    #>
    [CmdletBinding()]
    [OutputType([System.IO.FileInfo])]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [Parameter(Position = 1)]
        [Alias('Out', 'OutFile')]
        [string]$Path
    )
    begin {
        $saved = 0
    }
    process {
        foreach ($vm in $Name) {
            $saved++
            if ($Path -and $saved -gt 1) {
                $PSCmdlet.ThrowTerminatingError((New-VMacError -Message '-Path goes with one VM: the pictures of several would all become that file.' `
                            -ErrorId 'VMacOneOutFile' -Category InvalidArgument -Target $Path))
            }
            $arguments = @('screenshot', $vm)
            if ($Path) { $arguments += '--out', (Resolve-VMacPath $PSCmdlet $Path) }
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Taking a picture of $vm" -Target $vm -Take $script:VMacTakePath
            ConvertTo-VMacFile $result.Output
        }
    }
}

function Measure-VMacGraphics {
    <#
    .SYNOPSIS
    Shows where the time of a VM's graphics requests goes.
    .DESCRIPTION
    Times the graphics requests macOS sends on a running VM for some seconds, and returns their
    way step by step: from macOS to QEMU, to Reims, to the GPU and back to macOS, each step with
    its average time and its share. The longest step says where to look first when macOS draws
    slowly. Use macOS meanwhile: the trace times what it draws. It changes nothing in the VM.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER Seconds
    How long to time the requests: 1 to 600 seconds, 5 without it.
    .EXAMPLE
    Measure-VMacGraphics macos

    Times the graphics requests of the VM macos for five seconds.
    .EXAMPLE
    (Measure-VMacGraphics macos -Seconds 20).Steps | Sort-Object Milliseconds -Descending

    Lists the steps of a request's way, the longest first.
    .EXAMPLE
    (Measure-VMacGraphics macos).Parts | Where-Object P95 -gt 1

    Lists every part that was timed and took more than a millisecond for one request in twenty.
    .OUTPUTS
    vMacM.GraphicsTrace
    .LINK
    Save-VMacScreenshot
    .LINK
    Get-VMacHost
    #>
    [CmdletBinding()]
    [OutputType('vMacM.GraphicsTrace')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [Parameter(Position = 1)]
        [ValidateRange(1, 600)]
        [int]$Seconds = 5
    )
    process {
        foreach ($vm in $Name) {
            $arguments = @('graphics-trace', $vm, '-j')
            if ($PSBoundParameters.ContainsKey('Seconds')) { $arguments += '--seconds', "$Seconds" }
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Timing the graphics requests of $vm" -Target $vm -Take { $true }
            ConvertFrom-VMacJson -Cmdlet $PSCmdlet -Tool vmacmctl -Arguments $arguments -Lines $result.Output | ForEach-Object { ConvertTo-VMacGraphicsTrace $_ $vm }
        }
    }
}

function Copy-VMacItem {
    <#
    .SYNOPSIS
    Copies files and folders between Windows and macOS.
    .DESCRIPTION
    Copies files and folders into a running VM's macOS, or out of it. A path of macOS has mac:
    before it. All of -Path is on one side: files of Windows go to a mac: path, and mac: paths
    go to a folder or file of Windows.

    A place in macOS to copy to is a whole path, such as mac:/Users/Shared/. In what comes out
    of macOS, mac:~/ is the home folder of the person signed in at the Mac, or of -User.

    In macOS, a file or folder of the same name is replaced as a whole. On Windows, files of
    the same name are replaced, and a folder of the same name takes the new files in. Copies to
    macOS belong to the person signed in at the Mac, or to -User. macOS keeps a person's
    Desktop, Documents and Downloads folders from other programs, so a copy out of them fails:
    move the file to another folder in macOS first.

    Files that come down the pipeline are copied in one go. The progress display shows the
    copy, and Ctrl+C stops it.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER Path
    What to copy: files and folders of Windows, where * and ? find several, or paths of macOS
    with mac: before them.
    .PARAMETER Destination
    Where to: a path of macOS with mac: before it, or a folder or file of Windows. A separator
    at its end says that it is a folder.
    .PARAMETER User
    The macOS user the copies to macOS belong to, and whose home mac:~/ is; without it, the
    person signed in at the Mac.
    .EXAMPLE
    Copy-VMacItem macos C:\Notes.txt, C:\Pictures mac:/Users/Shared/

    Copies a file and a folder of Windows into /Users/Shared of the VM macos.
    .EXAMPLE
    Copy-VMacItem macos mac:/var/log/install.log, mac:~/Reports C:\Logs

    Copies a file and a folder of macOS into C:\Logs.
    .EXAMPLE
    Get-ChildItem C:\Builds -Filter *.zip | Copy-VMacItem -VMName ci-mac -Destination mac:/Users/Shared/Builds/ -User builder

    Copies every ZIP file of a folder to macOS in one go, as files of the user builder.
    .LINK
    Open-VMacFile
    .LINK
    Add-VMacSharedFolder
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [SupportsWildcards()]
        [Alias('FullName', 'Source')]
        [string[]]$Path,

        [Parameter(Mandatory, Position = 2)]
        [Alias('Target')]
        [string]$Destination,

        [string]$User
    )
    begin {
        # What comes down the pipeline is one copy: the tool takes every source at once.
        $sources = New-Object System.Collections.Generic.List[string]
    }
    process {
        foreach ($source in $Path) {
            if (-not $source) { continue }
            if (Test-VMacMacPath $source) { $sources.Add($source); continue }
            foreach ($item in (Resolve-VMacItemPath $PSCmdlet $source)) { $sources.Add($item) }
        }
    }
    end {
        if ($sources.Count -eq 0) { return }
        $target = $Destination
        if (-not (Test-VMacMacPath $Destination)) {
            $target = Resolve-VMacPath $PSCmdlet $Destination
            # A separator at the end says "a folder", which the tool reads too.
            if ($Destination -match '[\\/]$' -and $target -notmatch '[\\/]$') { $target += '\' }
        }
        $what = if ($sources.Count -le 3) { $sources -join ', ' } else { "$($sources.Count) files and folders" }
        if (-not $PSCmdlet.ShouldProcess($target, "Copy $what between Windows and $VMName")) { return }
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('copy')
        $arguments.Add($VMName)
        if ($User) { Add-VMacOption $arguments '--user' $User }
        # "--" ends the tool's options: what follows is paths, whatever they look like.
        $arguments.Add('--')
        $arguments.AddRange($sources)
        $arguments.Add($target)
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Copying between Windows and $VMName" -Phrases -Target $VMName
    }
}

function Open-VMacFile {
    <#
    .SYNOPSIS
    Opens files of Windows in a Mac app.
    .DESCRIPTION
    Opens files of Windows in macOS: in the Mac app -App names, or each in the app macOS has
    for it. -App without a file opens the app. A VM that is off starts first, and the files
    open once someone is signed in.

    A file in a shared folder opens where it lies. Of any other file, vMac-M keeps a copy for
    macOS and carries what the app saves back to the file of Windows. Where both changed, it
    writes over neither: macOS's version goes beside the file, with "(from macOS)" in its name.

    Files that come down the pipeline open together. The cmdlet works through the vMac-M app,
    which starts where it doesn't run.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Path
    The files of Windows to open; * and ? find several.
    .PARAMETER App
    The Mac app: its name, such as TextEdit, or its bundle ID. Get-VMacApp lists the apps.
    .EXAMPLE
    Open-VMacFile macos C:\Notes\Plan.md -App TextEdit

    Opens a file of Windows in TextEdit.
    .EXAMPLE
    Get-ChildItem C:\Scans -Filter *.pdf | Open-VMacFile -VMName macos

    Opens every PDF file of a folder in the app macOS has for PDF files.
    .EXAMPLE
    Open-VMacFile macos -App com.apple.Safari

    Opens Safari.
    .LINK
    Get-VMacApp
    .LINK
    Add-VMacOpenWith
    .LINK
    Copy-VMacItem
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Position = 1, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [SupportsWildcards()]
        [Alias('FullName')]
        [string[]]$Path,

        [string]$App
    )
    begin {
        # What comes down the pipeline opens together: the tool takes every file at once.
        $files = New-Object System.Collections.Generic.List[string]
    }
    process {
        foreach ($file in $Path) {
            if (-not $file) { continue }
            foreach ($item in (Resolve-VMacItemPath $PSCmdlet $file)) { $files.Add($item) }
        }
    }
    end {
        if ($files.Count -eq 0 -and -not $App) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Name the files to open, an app with -App, or both.' `
                        -ErrorId 'VMacNothingToOpen' -Category InvalidArgument -Target $VMName))
        }
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('open')
        $arguments.Add($VMName)
        if ($App) { Add-VMacOption $arguments '--app' $App }
        if ($files.Count -gt 0) {
            # "--" ends the tool's options: what follows is files, whatever they look like.
            $arguments.Add('--')
            $arguments.AddRange($files)
        }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Opening in $VMName" -Target $VMName
    }
}

function Start-VMacApp {
    <#
    .SYNOPSIS
    Opens one Mac app on the Windows desktop.
    .DESCRIPTION
    Opens a Mac app of a VM on the Windows desktop, and nothing else of the VM: the app's
    windows, each on its own, as in Coherence. A VM that is off starts with no window. A VM
    that runs with none, also one that vMac-M's service started, shows the app's windows
    alone. Once the app's last window is closed, the VM runs on with no window.

    macOS must have a user signed in for an app to open. The cmdlet works through the vMac-M
    app, which starts where it doesn't run.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER App
    The Mac apps: each by its name, such as Xcode, or its bundle ID. Get-VMacApp lists the apps.
    .EXAMPLE
    Start-VMacApp macos Xcode

    Opens Xcode of the VM macos on the Windows desktop.
    .EXAMPLE
    Get-VMacApp macos | Where-Object Name -in Safari, Mail | Start-VMacApp

    Opens Safari and Mail of the VM macos.
    .LINK
    Open-VMacFile
    .LINK
    Get-VMacApp
    .LINK
    Add-VMacOpenWith
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('Bundle')]
        [string[]]$App
    )
    process {
        foreach ($one in $App) {
            if (-not $PSCmdlet.ShouldProcess($VMName, "Open $one on the Windows desktop")) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('launch-app', $VMName, $one) -Activity "Opening $one of $VMName" -Target $VMName
        }
    }
}

function Get-VMacOpenWith {
    <#
    .SYNOPSIS
    Lists the Mac apps Windows offers under "Open with".
    .DESCRIPTION
    Lists the apps of a VM that Windows offers under "Open with": each with its name, the name
    Windows shows it under, such as "TextEdit (macOS)", its bundle ID, the file name extensions
    it is offered for, the program of Windows that stands for it, and its shortcut in the Start
    menu where it has one. An app with no extensions shows for every file, under "Choose
    another app". The objects go down the pipeline into Remove-VMacOpenWith.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .EXAMPLE
    Get-VMacOpenWith macos

    Lists the Mac apps of the VM macos under "Open with".
    .EXAMPLE
    Get-VMac | Get-VMacOpenWith | Where-Object Extensions -contains pdf

    Lists the Mac apps of every VM that Windows offers for PDF files.
    .OUTPUTS
    vMacM.OpenWith
    .LINK
    Add-VMacOpenWith
    .LINK
    Remove-VMacOpenWith
    .LINK
    Get-VMacApp
    #>
    [CmdletBinding()]
    [OutputType('vMacM.OpenWith')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName
    )
    process {
        foreach ($vm in $VMName) {
            Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('open-with', $vm, '-j') -Target $vm | ForEach-Object { ConvertTo-VMacOpenWith $_ $vm }
        }
    }
}

function Get-VMacApp {
    <#
    .SYNOPSIS
    Lists the apps macOS has.
    .DESCRIPTION
    Lists the apps of a VM's macOS as vMac-M last read them: each with its name, its bundle ID,
    its path in macOS, the file name extensions it opens, whether it opens any file, and
    whether Windows offers it under "Open with". vMac-M reads the apps while the VM runs;
    -Refresh reads them anew. The objects go down the pipeline into Add-VMacOpenWith.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Refresh
    Reads the apps from macOS anew. The VM must run.
    .EXAMPLE
    Get-VMacApp macos

    Lists the apps of the VM macos.
    .EXAMPLE
    Get-VMacApp macos -Refresh | Where-Object Extensions -contains md

    Reads the apps anew and lists those that open Markdown files.
    .EXAMPLE
    Get-VMacApp macos | Where-Object Name -in TextEdit, Preview | Add-VMacOpenWith

    Has Windows offer TextEdit and Preview under "Open with".
    .OUTPUTS
    vMacM.App
    .LINK
    Add-VMacOpenWith
    .LINK
    Open-VMacFile
    #>
    [CmdletBinding()]
    [OutputType('vMacM.App')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [switch]$Refresh
    )
    process {
        foreach ($vm in $VMName) {
            $arguments = @('open-with', $vm, '--apps')
            if ($Refresh) { $arguments += '--refresh' }
            Get-VMacJson -Cmdlet $PSCmdlet -Arguments ($arguments + '-j') -Target $vm | ForEach-Object { ConvertTo-VMacApp $_ $vm }
        }
    }
}

function Add-VMacOpenWith {
    <#
    .SYNOPSIS
    Has Windows offer a Mac app under "Open with".
    .DESCRIPTION
    Adds a Mac app of a VM to the apps Windows offers under "Open with". Windows shows it under
    its name with the VM's after it, such as "TextEdit (macOS)", and with the app's own icon. A
    file opened with it opens in macOS, as with Open-VMacFile.

    Without -Extension an app is offered for the file name extensions it names itself. An app
    with none shows for every file, under "Choose another app". An app that Windows offers
    already gets its extensions anew.

    Each app also gets a shortcut in the Start menu, in the folder vMac-M, such as "Xcode
    (macOS)": Windows' search finds it by the app's name, and it opens the app as Start-VMacApp
    does. -NoShortcut adds an app without one.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER App
    The Mac apps: each by its name, or its bundle ID. Get-VMacApp lists the apps.
    .PARAMETER Extension
    The file name extensions to offer each app named for, such as txt, md.
    .PARAMETER NoShortcut
    Makes no shortcut of the apps in the Start menu.
    .PARAMETER PassThru
    Returns what Windows offers of the apps named.
    .EXAMPLE
    Add-VMacOpenWith macos TextEdit

    Has Windows offer TextEdit of the VM macos for the files TextEdit opens.
    .EXAMPLE
    Add-VMacOpenWith macos Xcode -Extension swift, plist, xcconfig -NoShortcut -PassThru

    Has Windows offer Xcode for three kinds of files, with no shortcut in the Start menu, and
    returns the entry.
    .EXAMPLE
    Get-VMacApp macos | Where-Object { $_.Extensions -contains 'pdf' -and -not $_.Offered } | Add-VMacOpenWith

    Has Windows offer every app that opens PDF files and is not offered yet.
    .OUTPUTS
    Nothing, or with -PassThru vMacM.OpenWith.
    .LINK
    Get-VMacOpenWith
    .LINK
    Remove-VMacOpenWith
    .LINK
    Get-VMacApp
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.OpenWith')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('Bundle')]
        [string[]]$App,

        [Alias('Types')]
        [string[]]$Extension,

        [switch]$NoShortcut,

        [switch]$PassThru
    )
    process {
        # "*.txt" and ".txt" are txt to the tool.
        $types = @($Extension | Where-Object { $_ } | ForEach-Object { $_.Trim().TrimStart('*').TrimStart('.') } | Where-Object { $_ })
        if (-not $PSCmdlet.ShouldProcess($VMName, "Offer $($App -join ', ') under Open with")) { return }
        $runs = New-Object 'System.Collections.Generic.List[string[]]'
        if ($types.Count -gt 0) {
            # The tool takes extensions for one app in a run: each app named gets them.
            foreach ($one in $App) { $runs.Add([string[]]@('--add', $one, '--types', ($types -join ' '))) }
        }
        else {
            $runs.Add([string[]]@($App | ForEach-Object { '--add'; $_ }))
        }
        foreach ($run in $runs) {
            $words = @('open-with', $VMName) + $run
            if ($NoShortcut) { $words += '--no-shortcut' }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $words -Activity "Changing Open with of $VMName" -Target $VMName
        }
        if ($PassThru) {
            $offered = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('open-with', $VMName, '-j') -Target $VMName | ForEach-Object { ConvertTo-VMacOpenWith $_ $VMName })
            foreach ($one in $App) { Find-VMacOpenWith -Entries $offered -Key $one }
        }
    }
}

function Remove-VMacOpenWith {
    <#
    .SYNOPSIS
    Has Windows offer a Mac app under "Open with" no longer.
    .DESCRIPTION
    Takes a Mac app of a VM out of the apps Windows offers under "Open with", or with -All every
    app of the VM. The apps stay in macOS, and Add-VMacOpenWith offers one again.

    -All takes away every choice of apps and extensions made for the VM, so PowerShell asks
    first; -Confirm:$false answers for a script.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER App
    The Mac apps: each by its name, or its bundle ID. Get-VMacOpenWith lists the apps Windows offers.
    .PARAMETER All
    Takes out every app of the VM.
    .EXAMPLE
    Remove-VMacOpenWith macos TextEdit

    Windows offers TextEdit of the VM macos no longer.
    .EXAMPLE
    Get-VMacOpenWith macos | Where-Object Extensions -contains txt | Remove-VMacOpenWith

    Takes out every Mac app that Windows offers for text files.
    .EXAMPLE
    Remove-VMacOpenWith macos -All -Confirm:$false

    Windows offers none of the VM's apps any longer; no question comes first.
    .LINK
    Get-VMacOpenWith
    .LINK
    Add-VMacOpenWith
    #>
    [CmdletBinding(SupportsShouldProcess, DefaultParameterSetName = 'App')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName, ParameterSetName = 'App')]
        [Alias('Bundle')]
        [string[]]$App,

        [Parameter(Mandatory, ParameterSetName = 'All')]
        [switch]$All
    )
    begin {
        # Every app at once is every choice made for the VM: PowerShell asks before it, as before
        # a cmdlet of high impact. One app is back with one Add-VMacOpenWith.
        if ($All -and $ConfirmPreference -eq 'High') { $ConfirmPreference = 'Medium' }
    }
    process {
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('open-with')
        $arguments.Add($VMName)
        if ($All) {
            if (-not $PSCmdlet.ShouldProcess($VMName, 'Offer none of its apps under Open with any longer')) { return }
            $arguments.Add('--remove-all')
        }
        else {
            if (-not $PSCmdlet.ShouldProcess($VMName, "Offer $($App -join ', ') under Open with no longer")) { return }
            foreach ($one in $App) { Add-VMacOption $arguments '--remove' $one }
        }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Changing Open with of $VMName" -Target $VMName
    }
}

function Get-VMacKeymapRule {
    <#
    .SYNOPSIS
    Lists the rules of the "windows" keymap.
    .DESCRIPTION
    Lists the rules that give macOS's windows the shortcuts of Windows in Coherence: the
    shortcut of Windows (From), what macOS gets for it (To; nothing where the keys go on as
    they are), the app the rule holds in (App: nothing for every app, terminals for the
    terminal apps, else a bundle ID), what it is for, and whether it is a rule of your own.
    The first rule that fits a shortcut is taken, and your own rules come first.

    Set-VMac -Keymap chooses a VM's keymap: Windows, with these rules, or Mac.
    .EXAMPLE
    Get-VMacKeymapRule

    Lists every rule.
    .EXAMPLE
    Get-VMacKeymapRule | Where-Object Own | Export-Csv rules.csv -NoTypeInformation

    Saves your own rules in a file. Import-Csv rules.csv | Add-VMacKeymapRule adds them again,
    in the same order.
    .OUTPUTS
    vMacM.KeymapRule
    .LINK
    Add-VMacKeymapRule
    .LINK
    Remove-VMacKeymapRule
    .LINK
    Set-VMac
    #>
    [CmdletBinding()]
    [OutputType('vMacM.KeymapRule')]
    param()
    Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('keymap', '-j') | ForEach-Object { ConvertTo-VMacKeymapRule $_ }
}

function Add-VMacKeymapRule {
    <#
    .SYNOPSIS
    Adds a rule of your own to the "windows" keymap.
    .DESCRIPTION
    Adds a rule for a shortcut of Windows: what macOS gets for it in Coherence. Without -To
    the keys go to macOS as they are. Your own rules come before vMac-M's, a new one before
    your earlier ones, and a new rule for a shortcut takes the place of your earlier one for
    it. VMs in Coherence take a rule at once.

    Rules that come down the pipeline keep their order: the first of them is the first the
    keymap tries. They are added when the last one has come.

    Shortcuts name the modifier keys of either side: Ctrl or Control, Alt or Option, Shift, Win
    or Cmd. Keys are letters, digits, F1 to F12, and names such as Left, Home, Delete, Enter,
    Tab, Space, Plus, Minus, Comma and Period.
    .PARAMETER From
    The shortcut of Windows, such as Ctrl+Shift+Z.
    .PARAMETER To
    What macOS gets, such as Cmd+Shift+Z; without it, the same keys.
    .PARAMETER App
    The rule holds in one app: its bundle ID, or terminals for the terminal apps. Without it,
    in every app.
    .PARAMETER Note
    What the rule is for.
    .PARAMETER PassThru
    Returns the rules as the keymap has them.
    .EXAMPLE
    Add-VMacKeymapRule Ctrl+Shift+Z Cmd+Shift+Z -Note 'Redo'

    Ctrl+Shift+Z in a window of macOS is Cmd+Shift+Z in macOS.
    .EXAMPLE
    Add-VMacKeymapRule Ctrl+C -App com.googlecode.iterm2 -PassThru

    Ctrl+C goes to iTerm as it is, where it stops a command. The cmdlet returns the rule.
    .EXAMPLE
    Import-Csv rules.csv | Add-VMacKeymapRule

    Adds the rules of a file with the columns From, To, App and Note, as
    Get-VMacKeymapRule | Export-Csv writes one.
    .OUTPUTS
    Nothing, or with -PassThru vMacM.KeymapRule.
    .LINK
    Get-VMacKeymapRule
    .LINK
    Remove-VMacKeymapRule
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.KeymapRule')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [string]$From,

        [Parameter(Position = 1, ValueFromPipelineByPropertyName)]
        [AllowEmptyString()]
        [string]$To,

        [Parameter(ValueFromPipelineByPropertyName)]
        [AllowEmptyString()]
        [string]$App,

        [Parameter(ValueFromPipelineByPropertyName)]
        [AllowEmptyString()]
        [string]$Note,

        [switch]$PassThru
    )
    begin {
        $rules = New-Object System.Collections.Generic.List[object]
    }
    process {
        $what = if ($To) { "$From is $To in macOS" } else { "$From goes to macOS as it is" }
        if ($App) { $what += ", in $App" }
        if ($PSCmdlet.ShouldProcess('the windows keymap', "Add the rule: $what")) {
            $rules.Add([pscustomobject]@{ From = $From; To = $To; App = $App; Note = $Note })
        }
    }
    end {
        # The tool puts each new rule before all others. The last one goes in first, so that the
        # rules of one pipeline end in the order they came in.
        $added = @{}
        for ($index = $rules.Count - 1; $index -ge 0; $index--) {
            $rule = $rules[$index]
            $arguments = New-Object System.Collections.Generic.List[string]
            $arguments.Add('keymap')
            Add-VMacOption $arguments '--add' "$($rule.From)=$($rule.To)"
            if ($rule.App) { Add-VMacOption $arguments '--app' $rule.App }
            if ($rule.Note) { Add-VMacOption $arguments '--note' $rule.Note }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity 'Changing the keymap' -Target $rule.From
            $added["$($rule.From)|$($rule.App)"] = $true
        }
        if ($PassThru -and $added.Count -gt 0) {
            # Your own rules are the first of the list, the newest first: these are the ones added.
            Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('keymap', '-j') | ForEach-Object { ConvertTo-VMacKeymapRule $_ } |
                Where-Object { $_.Own } | Select-Object -First $added.Count
        }
    }
}

function Remove-VMacKeymapRule {
    <#
    .SYNOPSIS
    Takes a rule of your own out of the "windows" keymap.
    .DESCRIPTION
    Takes away your own rule for a shortcut. vMac-M's rule for the shortcut, where it has one,
    holds again. Without -App, your rules for the shortcut go in every app and in each single
    app; with -App, only the one of that app.
    .PARAMETER From
    The rule's shortcut of Windows, such as Ctrl+Shift+Z.
    .PARAMETER App
    Only the rule that holds in this app: its bundle ID, or terminals.
    .EXAMPLE
    Remove-VMacKeymapRule Ctrl+Shift+Z

    Takes away your rules for Ctrl+Shift+Z.
    .EXAMPLE
    Get-VMacKeymapRule | Where-Object { $_.Own -and $_.App -eq 'terminals' } | Remove-VMacKeymapRule

    Takes away your own rules for the terminal apps.
    .LINK
    Add-VMacKeymapRule
    .LINK
    Reset-VMacKeymap
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [string[]]$From,

        [Parameter(ValueFromPipelineByPropertyName)]
        [AllowEmptyString()]
        [string]$App
    )
    begin {
        # The shortcuts whose rules went in every app: a rule of one app that comes down the
        # pipeline after is gone already, and the tool would call that an error.
        $gone = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    }
    process {
        $shortcuts = New-Object System.Collections.Generic.List[string]
        foreach ($shortcut in $From) {
            if (-not $shortcut -or $shortcuts.Contains($shortcut)) { continue }
            if ($App -and $gone.Contains($shortcut)) { continue }
            $shortcuts.Add($shortcut)
        }
        if ($shortcuts.Count -eq 0) { return }
        $where = if ($App) { " in $App" } else { '' }
        if (-not $PSCmdlet.ShouldProcess('the windows keymap', "Take away your rule for $($shortcuts -join ', ')$where")) { return }
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('keymap')
        foreach ($shortcut in $shortcuts) { Add-VMacOption $arguments '--remove' $shortcut }
        if ($App) { Add-VMacOption $arguments '--app' $App }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity 'Changing the keymap' -Target ($shortcuts -join ', ')
        if (-not $App) {
            foreach ($shortcut in $shortcuts) { $null = $gone.Add($shortcut) }
        }
    }
}

function Reset-VMacKeymap {
    <#
    .SYNOPSIS
    Takes all rules of your own out of the "windows" keymap.
    .DESCRIPTION
    Takes away every rule you added: vMac-M's own rules hold alone again. Your rules are gone
    with it, so PowerShell asks first; -Confirm:$false answers for a script.
    Get-VMacKeymapRule | Where-Object Own | Export-Csv keeps them in a file before, and
    Import-Csv | Add-VMacKeymapRule adds them again.
    .EXAMPLE
    Reset-VMacKeymap

    Asks, then takes away all rules of your own.
    .EXAMPLE
    Reset-VMacKeymap -Confirm:$false

    Takes them away without a question.
    .LINK
    Get-VMacKeymapRule
    .LINK
    Remove-VMacKeymapRule
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param()
    if (-not $PSCmdlet.ShouldProcess('the windows keymap', 'Take away all rules of your own')) { return }
    $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('keymap', '--reset') -Activity 'Changing the keymap'
}

# ==================================================================================================
# The cmdlets for snapshots: the states of a shut-down VM to go back to.
# ==================================================================================================

function Get-VMacSnapshot {
    <#
    .SYNOPSIS
    Lists a VM's snapshots.
    .DESCRIPTION
    Lists the snapshots of a VM with their IDs, names, notes and the time each was taken. The
    objects name their VM, so they go down the pipeline into Restore-VMacSnapshot and
    Remove-VMacSnapshot.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .EXAMPLE
    Get-VMacSnapshot macos

    Lists the snapshots of the VM macos.
    .EXAMPLE
    Get-VMac | Get-VMacSnapshot | Where-Object Created -lt (Get-Date).AddMonths(-3)

    Lists the snapshots of every VM that are older than three months.
    .OUTPUTS
    vMacM.Snapshot
    .LINK
    New-VMacSnapshot
    .LINK
    Restore-VMacSnapshot
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Snapshot')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName
    )
    process {
        foreach ($vm in $VMName) {
            Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('snapshot-list', $vm, '-j') -Target $vm | ForEach-Object { ConvertTo-VMacSnapshot $_ $vm }
        }
    }
}

function New-VMacSnapshot {
    <#
    .SYNOPSIS
    Takes a snapshot of a VM.
    .DESCRIPTION
    Keeps the state of a shut-down VM, to go back to later with Restore-VMacSnapshot. A
    snapshot takes no room at first: the VM's disk then keeps only what changes after it.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it. It must be shut down.
    .PARAMETER SnapshotName
    A name for the snapshot; without it, the time it was taken.
    .PARAMETER Description
    A note about it.
    .EXAMPLE
    New-VMacSnapshot macos 'Before the update'

    Takes a snapshot of the VM macos and returns it.
    .EXAMPLE
    Get-VMac | Where-Object State -eq stopped | New-VMacSnapshot -Description 'Weekly'

    Takes a snapshot of every VM that is shut down.
    .OUTPUTS
    vMacM.Snapshot: the new snapshot.
    .LINK
    Get-VMacSnapshot
    .LINK
    Restore-VMacSnapshot
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.Snapshot')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Position = 1)]
        [string]$SnapshotName,

        [string]$Description
    )
    process {
        foreach ($vm in $VMName) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Take a snapshot')) { continue }
            $arguments = @('snapshot', $vm)
            if ($SnapshotName) { $arguments += '-n', $SnapshotName }
            if ($Description) { $arguments += '-d', $Description }
            # "Snapshot ID (NAME) of VM." is all the tool says: the cmdlet returns the snapshot instead.
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Taking a snapshot of $vm" -Target $vm -Take { param($text) $text -match '^Snapshot \S+ \(' }
            $id = $null
            foreach ($line in $result.Output) {
                if ($line -match '^Snapshot (?<id>\S+) \(') { $id = $Matches['id'] }
            }
            $snapshots = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('snapshot-list', $vm, '-j') -Target $vm | ForEach-Object { ConvertTo-VMacSnapshot $_ $vm })
            $taken = @($snapshots | Where-Object { $_.Id -eq $id })
            if ($taken.Count -eq 0) { $taken = @($snapshots | Sort-Object Created | Select-Object -Last 1) }
            $taken
        }
    }
}

function Restore-VMacSnapshot {
    <#
    .SYNOPSIS
    Takes a VM back to a snapshot.
    .DESCRIPTION
    Takes a shut-down VM back to the state of a snapshot: what changed since is gone. PowerShell
    asks first; -Confirm:$false answers for a script.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it. It must be shut down.
    .PARAMETER Id
    The snapshot: its ID, or its name.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Restore-VMacSnapshot macos 'Before the update'

    Asks, then takes the VM macos back to the snapshot of that name.
    .EXAMPLE
    Get-VMacSnapshot ci-mac | Sort-Object Created | Select-Object -Last 1 | Restore-VMacSnapshot -Confirm:$false

    Takes a VM back to its newest snapshot, without a question.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    New-VMacSnapshot
    .LINK
    Get-VMacSnapshot
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('Snapshot')]
        [string]$Id,

        [switch]$PassThru
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($VMName, "Go back to snapshot $Id and lose what changed since")) { return }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('snapshot-switch', $VMName, '-i', $Id) -Activity "Taking $VMName back to snapshot $Id" -Target $VMName
        if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $VMName }
    }
}

function Remove-VMacSnapshot {
    <#
    .SYNOPSIS
    Deletes a snapshot.
    .DESCRIPTION
    Deletes a snapshot of a VM: the state it kept is gone, the VM stays as it is now. PowerShell
    asks first; -Confirm:$false answers for a script.

    Where no other snapshot or clone needs the snapshot's disk and the VM is shut down, the
    VM's disk becomes one file again. For a running VM, Clear-VMacDisk does that later.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Id
    The snapshot: its ID, or its name.
    .EXAMPLE
    Remove-VMacSnapshot macos 20261206-212052

    Asks, then deletes that snapshot of the VM macos.
    .EXAMPLE
    Get-VMacSnapshot macos | Where-Object Name -like 'Weekly*' | Remove-VMacSnapshot -Confirm:$false

    Deletes every snapshot of the VM whose name starts with Weekly, without a question.
    .LINK
    Get-VMacSnapshot
    .LINK
    Clear-VMacDisk
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('Snapshot')]
        [string]$Id
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($VMName, "Delete snapshot $Id")) { return }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('snapshot-delete', $VMName, '-i', $Id) -Activity "Deleting snapshot $Id of $VMName" -Target $VMName
    }
}

# ==================================================================================================
# The cmdlets for archives and backups: pack a VM away, unpack it, back it up, restore it.
# ==================================================================================================

function Compress-VMac {
    <#
    .SYNOPSIS
    Packs a VM into a compressed archive.
    .DESCRIPTION
    Packs a shut-down VM into a compressed archive in vMac-M's data folder and removes the VM:
    a fresh macOS of 35 GB takes about 28 GB, as macOS's own files are compressed already.
    Expand-VMac makes it a VM again, and Get-VMac -Archived lists the archives.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it. It must be shut down.
    .PARAMETER PassThru
    Returns the archived VM.
    .EXAMPLE
    Compress-VMac test-1

    Packs the VM test-1 into an archive.
    .EXAMPLE
    Get-VMac | Where-Object Group -eq Old | Compress-VMac -PassThru

    Archives every VM of the group Old, and lists the archives.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.ArchivedVM.
    .LINK
    Expand-VMac
    .LINK
    Get-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.ArchivedVM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Pack into an archive')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('archive', $vm) -Activity "Archiving $vm" -Target $vm
            if ($PassThru) {
                Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('list', '--archived', '-j') | ForEach-Object { ConvertTo-VMacArchivedVM $_ } |
                    Where-Object { $_.Name -eq $vm -or $_.DisplayName -eq $vm }
            }
        }
    }
}

function Expand-VMac {
    <#
    .SYNOPSIS
    Makes an archived VM a VM again.
    .DESCRIPTION
    Unpacks an archive that Compress-VMac made, and removes the archive. Get-VMac -Archived
    lists the archived VMs.
    .PARAMETER Name
    The archived VM's name.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Expand-VMac test-1

    Makes the archived VM test-1 a VM again.
    .EXAMPLE
    Get-VMac -Archived | Expand-VMac -PassThru | Start-VMac

    Unpacks every archived VM and starts it.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Compress-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Unpack the archive into a VM')) { continue }
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('unarchive', $vm) -Activity "Unpacking $vm" -Target $vm -Take $script:VMacTakeStartHint
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name (Get-VMacNamedInOutput -Lines $result.Output -Fallback $vm) }
        }
    }
}

function Backup-VMac {
    <#
    .SYNOPSIS
    Backs a VM up.
    .DESCRIPTION
    Brings the VM's copy in the backup folder up to date: "vMac-M Backups" in your user folder,
    or the folder Set-VMacHost -BackupFolder set. The copy is in compressed pieces of 64 MB, of
    which only the changed ones are written again. Windows' File History keeps the folder, and
    backs it up at once where it is on.
    .PARAMETER Name
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER PassThru
    Returns the backup.
    .EXAMPLE
    Backup-VMac macos

    Backs the VM macos up.
    .EXAMPLE
    Get-VMac | Where-Object State -eq stopped | Backup-VMac -PassThru

    Backs up every VM that is shut down, and lists the backups.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.Backup.
    .LINK
    Get-VMacBackup
    .LINK
    Restore-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.Backup')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [string[]]$Name,

        [switch]$PassThru
    )
    process {
        foreach ($vm in $Name) {
            if (-not $PSCmdlet.ShouldProcess($vm, 'Back up')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('backup', $vm) -Activity "Backing up $vm" -Target $vm
            if ($PassThru) {
                Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('backup-list', '-j') | ForEach-Object { ConvertTo-VMacBackup $_ } |
                    Where-Object { $_.Name -eq $vm -or $_.DisplayName -eq $vm }
            }
        }
    }
}

function Get-VMacBackup {
    <#
    .SYNOPSIS
    Lists the backups of VMs.
    .DESCRIPTION
    Lists the backups in the backup folder: the VM each is of, when it was saved, the size of
    its disk and its folder. The objects go down the pipeline into Restore-VMac.
    .PARAMETER Name
    The VM whose backup to list: its name, or the name Windows shows of it. Wildcards find several.
    .EXAMPLE
    Get-VMacBackup

    Lists every backup.
    .EXAMPLE
    Get-VMacBackup macos | Restore-VMac -NewName macos-restored

    Makes a new VM of the backup of the VM macos.
    .OUTPUTS
    vMacM.Backup
    .LINK
    Backup-VMac
    .LINK
    Restore-VMac
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Backup')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('VMName', 'VM')]
        [SupportsWildcards()]
        [string[]]$Name
    )
    process {
        $backups = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('backup-list', '-j') | ForEach-Object { ConvertTo-VMacBackup $_ })
        $names = @($Name | Where-Object { $_ })
        if ($names.Count -eq 0) { return $backups }
        foreach ($wanted in $names) {
            $found = @($backups | Where-Object { $_.Name -like $wanted -or $_.DisplayName -like $wanted })
            if ($found.Count -eq 0 -and -not [System.Management.Automation.WildcardPattern]::ContainsWildcardCharacters($wanted)) {
                $PSCmdlet.ThrowTerminatingError((New-VMacError -Message "There is no backup of a VM named $wanted. Get-VMacBackup lists them, Backup-VMac makes one." `
                            -ErrorId 'VMacBackupNotFound' -Category ObjectNotFound -Target $wanted))
            }
            $found
        }
    }
}

function Restore-VMac {
    <#
    .SYNOPSIS
    Makes a new VM of a backup.
    .DESCRIPTION
    Makes a VM of a backup: of a VM's backup in the backup folder, or of a folder that File
    History gave back. The VM the backup is of stays as it is; the new VM gets another name
    where that one is taken.
    .PARAMETER Name
    The backup: the name of the VM it is of, or the path of a backup's folder.
    .PARAMETER NewName
    The new VM's name.
    .PARAMETER PassThru
    Returns the new VM.
    .EXAMPLE
    Restore-VMac macos -NewName macos-restored

    Makes the VM macos-restored of the backup of the VM macos.
    .EXAMPLE
    Restore-VMac 'D:\Restored\vMac-M Backups\macos' -PassThru | Start-VMac

    Makes a VM of a folder that File History gave back, and starts it.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Get-VMacBackup
    .LINK
    Backup-VMac
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Backup')]
        [string]$Name,

        [Parameter(Position = 1)]
        [string]$NewName,

        [switch]$PassThru
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($Name, 'Make a new VM of the backup')) { return }
        $arguments = @('restore', $Name)
        if ($NewName) { $arguments += '--name', $NewName }
        $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Restoring $Name" -Target $Name -Take $script:VMacTakeStartHint
        if ($PassThru) {
            $fallback = if ($NewName) { $NewName } else { Split-Path -Path $Name -Leaf }
            Get-VMacObject -Cmdlet $PSCmdlet -Name (Get-VMacNamedInOutput -Lines $result.Output -Fallback $fallback)
        }
    }
}

# ==================================================================================================
# The cmdlets for USB devices of this PC in macOS, which reach it through usbipd-win.
# ==================================================================================================

function Find-VMacUsbDevice {
    # The devices of a list that a word names as the tools read it: its bus ID, its ID, VID:PID,
    # its whole name, or a part of its name.
    param([object[]]$Devices, [string]$Key)
    foreach ($property in 'BusId', 'InstanceId', 'VidPid', 'Name') {
        $found = @($Devices | Where-Object { $_.$property -eq $Key })
        if ($found.Count -gt 0) { return $found }
    }
    return @($Devices | Where-Object { $_.Name -like "*$Key*" })
}

function Get-VMacUsbDevice {
    <#
    .SYNOPSIS
    Lists this PC's USB devices.
    .DESCRIPTION
    Lists the USB devices of this PC: their bus IDs, VID:PID and names, which VM has each, which
    VMs take it at their start, and why no VM can have some, such as the device with the drive
    vMac-M runs from. With a VM, it lists the devices that VM has or takes at its start.

    It needs usbipd-win, which "vmacmsrvctl usb-setup" installs. Listing the devices needs no
    administrator rights. Windows may ask for them where a device is connected, given back or
    no longer shared: Connect-VMacUsbDevice, Disconnect-VMacUsbDevice, Unregister-VMacUsbDevice.

    A device that is not plugged in is listed under Windows' name for it and has no bus ID. Its
    InstanceId names it in the other cmdlets, as it does down the pipeline.
    .PARAMETER VMName
    Lists the devices of this VM alone: the name of its folder, or the name Windows shows of it.
    .EXAMPLE
    Get-VMacUsbDevice

    Lists every USB device of this PC.
    .EXAMPLE
    Get-VMacUsbDevice | Where-Object { $_.Available -and -not $_.VMName }

    Lists the devices a VM can have and none has now.
    .EXAMPLE
    Get-VMacUsbDevice -VMName macos | Disconnect-VMacUsbDevice -VMName macos

    Gives every USB device of the VM macos back to Windows.
    .OUTPUTS
    vMacM.UsbDevice
    .LINK
    Connect-VMacUsbDevice
    .LINK
    Disconnect-VMacUsbDevice
    #>
    [CmdletBinding()]
    [OutputType('vMacM.UsbDevice')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName
    )
    process {
        $arguments = @('usb-list')
        if ($VMName) { $arguments += $VMName }
        Get-VMacJson -Cmdlet $PSCmdlet -Arguments ($arguments + '-j') -Target $VMName | ForEach-Object { ConvertTo-VMacUsbDevice $_ }
    }
}

function Connect-VMacUsbDevice {
    <#
    .SYNOPSIS
    Gives a VM a USB device of this PC.
    .DESCRIPTION
    Gives a running VM a USB device. Windows can't use the device while macOS has it.
    -Always also gives it to the VM at each start, and as it is plugged in; with -Always the VM
    need not run.

    Windows may ask for administrator rights: for the first connection of a device, and for
    each iPhone or iPad, which gets drivers of its own for macOS.

    A USB drive goes to macOS once Windows lets go of its volumes. While programs of Windows
    have files open on it, the cmdlet says so and the drive stays with Windows.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Device
    The device: its bus ID, VID:PID or name, as Get-VMacUsbDevice shows them, or its InstanceId.
    .PARAMETER Always
    The VM also takes the device at each start, and as it is plugged in.
    .PARAMETER PassThru
    Returns the device.
    .EXAMPLE
    Connect-VMacUsbDevice macos 1-19

    Gives the VM macos the device at bus ID 1-19. Windows may ask for administrator rights.
    .EXAMPLE
    Get-VMacUsbDevice | Where-Object Name -like '*iPhone*' | Connect-VMacUsbDevice -VMName macos -Always

    Gives the VM every iPhone of this PC, now and at each start.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.UsbDevice.
    .LINK
    Disconnect-VMacUsbDevice
    .LINK
    Get-VMacUsbDevice
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.UsbDevice')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('InstanceId', 'BusId')]
        [string]$Device,

        [switch]$Always,

        [switch]$PassThru
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($VMName, "Give macOS the USB device $Device")) { return }
        $arguments = @('usb-connect', $VMName, $Device)
        if ($Always) { $arguments += '--always' }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Connecting $Device to $VMName" -Target $Device
        if ($PassThru) {
            $devices = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('usb-list', '-j') | ForEach-Object { ConvertTo-VMacUsbDevice $_ })
            Find-VMacUsbDevice -Devices $devices -Key $Device
        }
    }
}

function Disconnect-VMacUsbDevice {
    <#
    .SYNOPSIS
    Gives a USB device back to Windows.
    .DESCRIPTION
    Takes a USB device from a VM and gives it back to Windows. -Forget also ends -Always: the
    VM no longer takes the device at its start.

    Windows may ask for administrator rights: an iPhone or iPad is kept for macOS, and gets
    Windows' own drivers back as it returns. A device that a VM still takes at its start stays
    shared; Unregister-VMacUsbDevice gives it back to Windows' apps in any case.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it.
    .PARAMETER Device
    The device: its bus ID, VID:PID or name, as Get-VMacUsbDevice shows them, or its InstanceId.
    .PARAMETER Forget
    The VM no longer takes the device at its start.
    .PARAMETER PassThru
    Returns the device.
    .EXAMPLE
    Disconnect-VMacUsbDevice macos 1-19

    Gives the device at bus ID 1-19 back to Windows. Windows may ask for administrator rights.
    .EXAMPLE
    Get-VMacUsbDevice -VMName macos | Disconnect-VMacUsbDevice -VMName macos -Forget

    Gives every USB device of the VM macos back to Windows, for good.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.UsbDevice.
    .LINK
    Connect-VMacUsbDevice
    .LINK
    Unregister-VMacUsbDevice
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.UsbDevice')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [Parameter(Mandatory, Position = 1, ValueFromPipelineByPropertyName)]
        [Alias('InstanceId', 'BusId')]
        [string]$Device,

        [switch]$Forget,

        [switch]$PassThru
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($VMName, "Give the USB device $Device back to Windows")) { return }
        $arguments = @('usb-disconnect', $VMName, $Device)
        if ($Forget) { $arguments += '--forget' }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Disconnecting $Device from $VMName" -Target $Device
        if ($PassThru) {
            $devices = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('usb-list', '-j') | ForEach-Object { ConvertTo-VMacUsbDevice $_ })
            Find-VMacUsbDevice -Devices $devices -Key $Device
        }
    }
}

function Unregister-VMacUsbDevice {
    <#
    .SYNOPSIS
    Ends the sharing of a USB device with vMac-M's VMs.
    .DESCRIPTION
    Gives a shared USB device back to Windows and its apps: no VM takes it until it is connected
    to one again. An iPhone or iPad, which vMac-M keeps for macOS while no VM has it, is
    Windows' again only then.

    Windows may ask for administrator rights.

    A device that is not plugged in goes by its name, by the end of its ID, or down the
    pipeline from Get-VMacUsbDevice.
    .PARAMETER Device
    The device: its bus ID, VID:PID or name, as Get-VMacUsbDevice shows them, the end of its
    ID, or its InstanceId.
    .PARAMETER PassThru
    Returns the device.
    .EXAMPLE
    Unregister-VMacUsbDevice 1-19

    Ends the sharing of the device at bus ID 1-19. Windows may ask for administrator rights.
    .EXAMPLE
    Get-VMacUsbDevice | Where-Object { $_.Shared -and -not $_.VMName } | Unregister-VMacUsbDevice

    Gives every shared device that no VM has now back to Windows.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.UsbDevice.
    .LINK
    Disconnect-VMacUsbDevice
    .LINK
    Get-VMacUsbDevice
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.UsbDevice')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('InstanceId', 'BusId')]
        [string]$Device,

        [switch]$PassThru
    )
    process {
        if (-not $PSCmdlet.ShouldProcess($Device, 'End the sharing with VMs and give it back to Windows')) { return }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('usb-unshare', $Device) -Activity "Giving $Device back to Windows" -Target $Device
        if ($PassThru) {
            $devices = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('usb-list', '-j') | ForEach-Object { ConvertTo-VMacUsbDevice $_ })
            Find-VMacUsbDevice -Devices $devices -Key $Device
        }
    }
}

# ==================================================================================================
# The cmdlets for vMac-M on this PC: its state and settings, the drives and smart card readers a
# VM can have, disk cleanup, the memory cleaner, media download and conversion, the check of
# this installation, and vMac-M's commands in the Linux distributions of WSL.
# ==================================================================================================

# A line that is a file's whole path: what the tools print for each file they made, as
# "download", "convert" and "screenshot" do.
$script:VMacTakePath = { param($text) $text -match '^([A-Za-z]:\\|\\\\)' }

# What a recording says on its error output while it works: that it began and how it ends, and
# the size of the video. These lines are for the person, and no warnings.
$script:VMacRecordingNote = { param($text) $text -match '^Recording .+ screen( for \d+ seconds)?; Ctrl\+C ends it( sooner)?\.$|^The video has .+\.$' }

function ConvertTo-VMacFile {
    # The files a tool printed the paths of, as PowerShell's file objects.
    param([string[]]$Lines)
    foreach ($line in @($Lines)) {
        if ($line -notmatch '^([A-Za-z]:\\|\\\\)') { continue }
        $path = $line.Trim()
        if ([System.IO.File]::Exists($path)) { Get-Item -LiteralPath $path }
        else { New-Object System.IO.FileInfo $path }
    }
}

function ConvertFrom-VMacCleanup {
    # What "vmacmsrvctl cleanup" prints, as objects: a line for each part under the name of its
    # place (Windows, or a VM), and after a cleanup a line for what each place freed.
    param([string[]]$Lines)
    $place = ''
    foreach ($line in @($Lines)) {
        if ($line -match '^  \[(?<mark>[x ])\] (?<id>\S+)\s+(?<size>\?|\d+(\.\d+)? [KMGT]B)  (?<title>.*?): (?<detail>.*)$') {
            [pscustomobject]@{
                PSTypeName = 'vMacM.CleanupItem'
                Place      = $place
                Id         = $Matches['id']
                Selected   = $Matches['mark'] -eq 'x'
                Size       = $Matches['size']
                Title      = $Matches['title']
                Detail     = $Matches['detail']
                Bytes      = ConvertFrom-VMacSize $Matches['size']
            }
        }
        elseif ($line -match '^(?<place>.+): (?<size>\?|\d+(\.\d+)? [KMGT]B) freed$') {
            [pscustomobject]@{
                PSTypeName = 'vMacM.CleanupResult'
                Place      = $Matches['place']
                Freed      = $Matches['size']
                FreedBytes = ConvertFrom-VMacSize $Matches['size']
            }
        }
        elseif ($line.Trim() -and $line -notmatch '^\s' -and $line -notmatch '^(Disk cleanup |Nothing was deleted)' -and
            $line -notmatch '(\.\.\.|: \d{1,3}%)$') {
            # Neither a part, nor a result, nor a step: the name of the place the next parts are in.
            $place = $line.Trim()
        }
    }
}

function Get-VMacHost {
    <#
    .SYNOPSIS
    Shows vMac-M's state on this PC.
    .DESCRIPTION
    Returns one object with vMac-M's version, its data folder and the free space there, the
    number of VMs, the service, the app, the developer tools, the backup folder and File
    History, Docker Desktop, the smart card readers, usbipd-win, the media tools, and this PC's
    memory, processors and graphics adapters. GraphicsAdapters has the number, name and ID of
    each adapter a VM can draw with: Set-VMac -Gpu takes the number or the name.
    .EXAMPLE
    Get-VMacHost

    Shows vMac-M's state on this PC.
    .EXAMPLE
    (Get-VMacHost).GraphicsAdapters

    Lists this PC's graphics adapters with their numbers.
    .EXAMPLE
    if (-not (Get-VMacHost).DeveloperTools) { Set-VMacHost -DeveloperTools $true }

    Turns vMac-M's developer tools on where they are off.
    .OUTPUTS
    vMacM.Host
    .LINK
    Set-VMacHost
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Host')]
    param()
    Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('info', '-j') | ForEach-Object { ConvertTo-VMacHost $_ }
}

function Get-VMacDisk {
    <#
    .SYNOPSIS
    Lists this PC's drives.
    .DESCRIPTION
    Lists the drives of this PC: their numbers, sizes, kinds, what they hold (APFS, HFS+, NTFS,
    exFAT, FAT32) with their drive letters, and whether a VM can have each. The drive Windows
    starts from, a drive with Windows' page file, and the drives with vMac-M and its VMs stay
    Windows'; Refusal says why.
    .EXAMPLE
    Get-VMacDisk

    Lists the drives of this PC.
    .EXAMPLE
    Get-VMacDisk | Where-Object Available | Add-VMacDrive -VMName macos

    Gives the VM macos every drive a VM can have.
    .OUTPUTS
    vMacM.Disk
    .LINK
    Add-VMacDrive
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Disk')]
    param()
    Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('disk-list', '-j') | ForEach-Object { ConvertTo-VMacDisk $_ }
}

function Get-VMacSmartCardReader {
    <#
    .SYNOPSIS
    Lists the smart card readers Windows knows.
    .DESCRIPTION
    Lists the smart card readers of this PC, security keys such as YubiKeys too. The objects go
    down the pipeline into Add-VMacSmartCard.
    .EXAMPLE
    Get-VMacSmartCardReader

    Lists the readers.
    .EXAMPLE
    Get-VMacSmartCardReader | Where-Object Reader -like '*YubiKey*' | Add-VMacSmartCard -VMName macos

    Gives the VM macos the security key.
    .OUTPUTS
    vMacM.SmartCardReader
    .LINK
    Add-VMacSmartCard
    #>
    [CmdletBinding()]
    [OutputType('vMacM.SmartCardReader')]
    param()
    Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('smartcard-list', '-j') | ForEach-Object {
        [pscustomobject]@{ PSTypeName = 'vMacM.SmartCardReader'; Reader = [string]$_ }
    }
}

function Set-VMacHost {
    <#
    .SYNOPSIS
    Changes vMac-M's settings on this PC.
    .DESCRIPTION
    Changes where backups go, whether the vMac-M app starts as you sign in, when Coherence
    shows macOS's menu bar, and whether vMac-M's developer tools are on.

    The developer tools are vMac-M's extension in Visual Studio and Xcode's build service in
    the VMs, which the cmdlets for Xcode projects work through. Turning them off takes both
    out again.
    .PARAMETER BackupFolder
    Where backups of VMs go. The ones in the folder before stay there.
    .PARAMETER StartWithWindows
    The vMac-M app starts as you sign in, and starts the VMs set to start then: $true or $false.
    .PARAMETER CoherenceMenuBar
    Coherence shows macOS's menu bar at the top of the screen: On while a window of macOS is in
    front, Always, or Off.
    .PARAMETER DeveloperTools
    vMac-M's developer tools: $true or $false.
    .PARAMETER LargePages
    Gives your Windows account the right to lock pages in memory ($true), which large pages need,
    or takes it away ($false). A VM with its memory in large pages runs faster. Windows asks for
    administrator rights, and your next sign-in to Windows has the change.
    .PARAMETER PassThru
    Returns vMac-M's state, as Get-VMacHost does.
    .EXAMPLE
    Set-VMacHost -DeveloperTools $true

    Turns vMac-M's developer tools on.
    .EXAMPLE
    Set-VMacHost -BackupFolder E:\Backups -StartWithWindows $true -PassThru

    Sends backups to another drive, starts the app as you sign in, and shows the new state.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.Host.
    .LINK
    Get-VMacHost
    #>
    [CmdletBinding(SupportsShouldProcess, PositionalBinding = $false)]
    [OutputType('vMacM.Host')]
    param(
        [string]$BackupFolder,

        [bool]$StartWithWindows,

        [ValidateSet('On', 'Off', 'Always')]
        [string]$CoherenceMenuBar,

        [bool]$DeveloperTools,

        [bool]$LargePages,

        [switch]$PassThru
    )
    $options = New-Object System.Collections.Generic.List[string]
    $changed = New-Object System.Collections.Generic.List[string]
    if ($PSBoundParameters.ContainsKey('LargePages')) { $changed.Add('LargePages') }
    if ($PSBoundParameters.ContainsKey('BackupFolder')) { Add-VMacOption $options '--backup-folder' (Resolve-VMacPath $PSCmdlet $BackupFolder); $changed.Add('BackupFolder') }
    if ($PSBoundParameters.ContainsKey('StartWithWindows')) { Add-VMacOption $options '--start-with-windows' (ConvertTo-VMacOnOff $StartWithWindows); $changed.Add('StartWithWindows') }
    if ($PSBoundParameters.ContainsKey('CoherenceMenuBar')) { Add-VMacOption $options '--coherence-menu-bar' $CoherenceMenuBar.ToLowerInvariant(); $changed.Add('CoherenceMenuBar') }
    if ($PSBoundParameters.ContainsKey('DeveloperTools')) { Add-VMacOption $options '--developer-tools' (ConvertTo-VMacOnOff $DeveloperTools); $changed.Add('DeveloperTools') }
    if ($changed.Count -eq 0) {
        $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Give a setting to change, such as -DeveloperTools $true. Get-Help Set-VMacHost lists them.' `
                    -ErrorId 'VMacNoSetting' -Category InvalidArgument -Target $null))
    }
    if (-not $PSCmdlet.ShouldProcess('vMac-M on this PC', 'Change ' + ($changed -join ', '))) { return }
    if ($options.Count -gt 0) {
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('set') + $options.ToArray()) -Activity "Changing vMac-M's settings" `
            -Take { param($text) $text -eq 'Changed.' }
    }
    if ($PSBoundParameters.ContainsKey('LargePages')) {
        # What it says shows as information: whether the right is new, and that the next sign-in has it.
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('large-pages', (ConvertTo-VMacOnOff $LargePages)) `
            -Activity 'Changing the right to lock pages in memory'
    }
    if ($PassThru) {
        Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('info', '-j') | ForEach-Object { ConvertTo-VMacHost $_ }
    }
}

function Clear-VMacDisk {
    <#
    .SYNOPSIS
    Disk cleanup: frees room on Windows' drive and in each running macOS.
    .DESCRIPTION
    Deletes what vMac-M leaves on Windows (disk layers and disks nothing needs any longer, what
    rollback mode left, what jobs left behind, earlier logs) and caches, logs, Xcode's build
    data and Time Machine's local snapshots in each running macOS. What jobs left behind is the
    VMs of jobs whose program ended before it deleted them, and the logs, artifacts and results
    of the control plane's jobs from over 30 days ago. -Include adds what it leaves alone by
    itself. It returns what each place freed.

    -Measure deletes nothing and returns the parts with their sizes; Selected says which of them
    a cleanup with the same parameters would delete.

    PowerShell asks before it deletes; -Confirm:$false answers for a script.
    .PARAMETER VMName
    Cleans this VM's macOS alone: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER WindowsOnly
    Cleans Windows alone.
    .PARAMETER Measure
    Lists what there is to delete, and deletes nothing.
    .PARAMETER Include
    What to delete beyond the parts it deletes by itself: trash (the Trash of every macOS user),
    installers (downloaded macOS installers), partial (unfinished downloads), cache (graphics
    caches), code (the translated code kept for VMs that are off), or all. It takes jobs (what
    jobs left behind) too, which it deletes by itself in any case.
    .EXAMPLE
    Clear-VMacDisk -Measure | Format-Table Place, Id, Selected, Size, Title

    Lists what a cleanup would delete, and deletes nothing.
    .EXAMPLE
    Clear-VMacDisk -Include trash, partial -Confirm:$false

    Cleans Windows and every running macOS, the Trash and unfinished downloads too, without a question.
    .EXAMPLE
    Clear-VMacDisk -VMName macos

    Asks, then cleans the macOS of the VM macos alone.
    .OUTPUTS
    vMacM.CleanupResult for each place cleaned, or with -Measure a vMacM.CleanupItem for each part.
    .LINK
    Clear-VMacMemory
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    [OutputType('vMacM.CleanupResult', 'vMacM.CleanupItem')]
    param(
        [Parameter(Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [switch]$WindowsOnly,

        [switch]$Measure,

        [ValidateSet('all', 'trash', 'installers', 'partial', 'cache', 'code', 'jobs')]
        [string[]]$Include
    )
    process {
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('cleanup')
        if ($VMName) { Add-VMacOption $arguments '--vm' $VMName }
        if ($WindowsOnly) { $arguments.Add('--windows') }
        if ($Include) { Add-VMacOption $arguments '--include' (($Include | ForEach-Object { $_.ToLowerInvariant() }) -join ',') }
        $where = if ($VMName) { "the macOS of $VMName" } elseif ($WindowsOnly) { 'Windows' } else { 'Windows and each running macOS' }
        if ($Measure) {
            $arguments.Add('--measure')
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments.ToArray() -Activity 'Measuring for disk cleanup' -Target $VMName -Take { $true }
            return (ConvertFrom-VMacCleanup $result.Output | Where-Object { $_.PSObject.TypeNames -contains 'vMacM.CleanupItem' })
        }
        if (-not $PSCmdlet.ShouldProcess($where, 'Delete caches, logs and what nothing needs any longer')) { return }
        # The tool's own question is PowerShell's here.
        $arguments.Add('--yes')
        $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments.ToArray() -Activity 'Disk cleanup' -Target $VMName `
            -Take { param($text) $text -notmatch '^Disk cleanup freed ' }
        ConvertFrom-VMacCleanup $result.Output | Where-Object { $_.PSObject.TypeNames -contains 'vMacM.CleanupResult' }
    }
}

function Clear-VMacMemory {
    <#
    .SYNOPSIS
    Memory cleaner: frees memory on Windows and in each running macOS.
    .DESCRIPTION
    Programs on Windows give back memory they hold but don't use, and each running macOS
    empties its disk cache. Running VMs keep their memory on Windows. The cmdlet says what
    each gave back.

    -Standby also empties Windows' standby list, its cache of files. Windows asks for
    administrator rights for that.
    .PARAMETER VMName
    Cleans this VM's macOS alone: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER Standby
    Empties Windows' standby list too. Windows asks for administrator rights.
    .EXAMPLE
    Clear-VMacMemory

    Frees memory on Windows and in every running macOS.
    .EXAMPLE
    Clear-VMacMemory -VMName macos

    Empties the disk cache of the VM macos alone.
    .LINK
    Clear-VMacDisk
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string]$VMName,

        [switch]$Standby
    )
    process {
        $arguments = @('free-memory')
        if ($VMName) { $arguments += '--vm', $VMName }
        if ($Standby) { $arguments += '--standby' }
        $where = if ($VMName) { "the macOS of $VMName" } else { 'Windows and each running macOS' }
        if (-not $PSCmdlet.ShouldProcess($where, 'Free memory')) { return }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments -Activity 'Freeing memory' -Target $VMName
    }
}

function Save-VMacMedia {
    <#
    .SYNOPSIS
    Downloads a video or its sound from a web page.
    .DESCRIPTION
    Downloads a video, or its sound alone, into Downloads or another folder, and returns the
    files. A shared folder puts it right into macOS. At their first use the cmdlet downloads
    yt-dlp and FFmpeg from their releases on GitHub.

    Respect the rights of the people who made it.
    .PARAMETER Url
    The web page with the video.
    .PARAMETER Kind
    Video: MP4 with H.264 and AAC, which plays in macOS, iOS and Windows (without -Kind).
    Best: the best quality the site has, in MKV. Audio: the sound, as AAC in M4A. Mp3: the
    sound, as MP3.
    .PARAMETER Folder
    The folder the files go to; Downloads without it.
    .PARAMETER Playlist
    Downloads the whole playlist where the page has one.
    .EXAMPLE
    Save-VMacMedia https://example.com/watch?v=1

    Downloads the video into Downloads as MP4.
    .EXAMPLE
    Save-VMacMedia https://example.com/talk -Kind Audio -Folder C:\Users\me\Projects | Convert-VMacMedia -Format mp3

    Downloads the sound of a talk into a folder and converts it to MP3.
    .OUTPUTS
    System.IO.FileInfo: the files it downloaded.
    .LINK
    Convert-VMacMedia
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([System.IO.FileInfo])]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Uri')]
        [string[]]$Url,

        [ValidateSet('Video', 'Best', 'Audio', 'Mp3')]
        [string]$Kind,

        [Alias('To')]
        [string]$Folder,

        [switch]$Playlist
    )
    process {
        foreach ($page in $Url) {
            if (-not $PSCmdlet.ShouldProcess($page, 'Download')) { continue }
            $arguments = @('download', $page)
            if ($Kind) { $arguments += '--kind', $Kind.ToLowerInvariant() }
            if ($Folder) { $arguments += '--to', (Resolve-VMacPath $PSCmdlet $Folder) }
            if ($Playlist) { $arguments += '--playlist' }
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments -Activity "Downloading $page" -Target $page -Take $script:VMacTakePath
            ConvertTo-VMacFile $result.Output
        }
    }
}

function Convert-VMacMedia {
    <#
    .SYNOPSIS
    Converts video and sound files.
    .DESCRIPTION
    Converts a video or sound file to another format with FFmpeg and returns the new file. It
    goes beside the old one, under a name no file has yet, or to -OutFile. At its first use the
    cmdlet downloads yt-dlp and FFmpeg from their releases on GitHub.
    .PARAMETER Path
    The file to convert.
    .PARAMETER Format
    mp4: MP4 video (H.264), plays everywhere. hevc: MP4 video (HEVC), half the size, for Apple
    devices. prores: MOV video (ProRes 422), for Final Cut Pro and iMovie. gif: animated GIF,
    640 pixels wide at most. m4a: M4A sound (AAC). alac: M4A sound (Apple Lossless). mp3: MP3
    sound. wav: WAV sound.
    .PARAMETER OutFile
    The new file. It goes with one file to convert.
    .EXAMPLE
    Convert-VMacMedia .\talk.mkv -Format mp4

    Converts a video to MP4, beside the old file.
    .EXAMPLE
    Get-ChildItem *.wav | Convert-VMacMedia -Format alac

    Converts every WAV file of the folder to Apple Lossless.
    .OUTPUTS
    System.IO.FileInfo: the new files.
    .LINK
    Save-VMacMedia
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([System.IO.FileInfo])]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'LiteralPath')]
        [string[]]$Path,

        [Parameter(Mandatory, Position = 1)]
        [Alias('To')]
        [ValidateSet('mp4', 'hevc', 'prores', 'gif', 'm4a', 'alac', 'mp3', 'wav')]
        [string]$Format,

        [string]$OutFile
    )
    begin {
        $converted = 0
    }
    process {
        foreach ($file in $Path) {
            $converted++
            if ($OutFile -and $converted -gt 1) {
                $PSCmdlet.ThrowTerminatingError((New-VMacError -Message '-OutFile goes with one file: several files would all become that one.' `
                            -ErrorId 'VMacOneOutFile' -Category InvalidArgument -Target $OutFile))
            }
            $source = Resolve-VMacPath $PSCmdlet $file
            if (-not $PSCmdlet.ShouldProcess($source, "Convert to $Format")) { continue }
            $arguments = @('convert', $source, '--to', $Format.ToLowerInvariant())
            if ($OutFile) { $arguments += '--out', (Resolve-VMacPath $PSCmdlet $OutFile) }
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments -Activity "Converting $(Split-Path -Path $source -Leaf)" -Target $source -Take $script:VMacTakePath
            ConvertTo-VMacFile $result.Output
        }
    }
}

function Test-VMacInstallation {
    <#
    .SYNOPSIS
    Checks this installation of vMac-M.
    .DESCRIPTION
    Looks over this PC, vMac-M's programs, its setup in Windows, the developer tools and each
    VM, and returns what it found in each area: State is ok, note for what works and could be
    better, or problem. Text says what it found, and Fix what to do about it. The check changes
    nothing. The Control Center shows the same under Help > Check this installation.

    A problem is an answer of the check, not an error of the cmdlet.
    .EXAMPLE
    Test-VMacInstallation

    Checks this installation and lists what it found.
    .EXAMPLE
    $problems = Test-VMacInstallation | Where-Object State -eq problem
    if ($problems) { $problems | Format-List Area, Text, Fix; exit 1 }

    Ends a script with 1, and with the problems and what to do, where the check finds any.
    .OUTPUTS
    vMacM.Finding
    .LINK
    Get-VMacHost
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Finding')]
    param()
    $arguments = @('check', '-j')
    $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments -NoThrow
    # The tool ends with 1 where it found a problem, and its list says which: that is its answer.
    # Without a list, or with another exit code, it failed.
    $answered = [bool](($result.Output -join '').Trim())
    if (-not $answered -or ($result.ExitCode -ne 0 -and $result.ExitCode -ne 1)) {
        $message = Get-VMacFailureMessage -Tool 'vmacmsrvctl' -Arguments $arguments -ExitCode $result.ExitCode -ErrorLines $result.ErrorOutput -OutputLines $result.Output
        $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
        $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                    -Tool 'vmacmsrvctl' -Arguments $arguments -ExitCode $result.ExitCode))
    }
    foreach ($line in $result.ErrorOutput) {
        if ($line.Trim()) { Write-Warning $line }
    }
    ConvertFrom-VMacJson -Cmdlet $PSCmdlet -Tool 'vmacmsrvctl' -Arguments $arguments -Lines $result.Output | ForEach-Object { ConvertTo-VMacFinding $_ }
}

function Get-VMacWslRuns {
    # The runs of "vmacmsrvctl wsl install|remove" for the names a cmdlet got: one for each name,
    # as the tool takes one name, or one without a name for every distribution.
    param([string[]]$Names)
    $runs = New-Object 'System.Collections.Generic.List[string[]]'
    foreach ($name in $Names) {
        if ($name) { $runs.Add([string[]]@('--distro', $name)) }
    }
    if ($runs.Count -eq 0) { $runs.Add([string[]]@()) }
    return , $runs
}

function Get-VMacWsl {
    <#
    .SYNOPSIS
    Lists the Linux distributions of WSL and vMac-M's commands in each.
    .DESCRIPTION
    Lists this PC's WSL distributions: their WSL version, whether they run, their shells, and
    whether vmacmctl and vmacmsrvctl are in them. Commands is current (those of this vMac-M),
    other (those of another version or folder: Install-VMacWsl brings them up to date),
    incomplete (some files are gone: Install-VMacWsl puts them in again), none or unknown.
    Owner names the tool whose own distribution it is, as Docker Desktop: vMac-M leaves those
    as they are.

    The cmdlet starts each distribution for a moment to look into it.
    .PARAMETER Distribution
    This distribution alone, by its name.
    .EXAMPLE
    Get-VMacWsl

    Lists the distributions.
    .EXAMPLE
    Get-VMacWsl | Where-Object { $_.Commands -in 'other', 'incomplete' } | Install-VMacWsl

    Brings vMac-M's commands up to date where they are of another version, or incomplete.
    .OUTPUTS
    vMacM.WslDistribution
    .LINK
    Install-VMacWsl
    .LINK
    Uninstall-VMacWsl
    #>
    [CmdletBinding()]
    [OutputType('vMacM.WslDistribution')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Distro', 'Name')]
        [string[]]$Distribution
    )
    process {
        $names = @($Distribution | Where-Object { $_ })
        if ($names.Count -eq 0) {
            return (Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('wsl', 'status', '-j') | ForEach-Object { ConvertTo-VMacWslDistribution $_ })
        }
        foreach ($name in $names) {
            Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('wsl', 'status', '--distro', $name, '-j') -Target $name |
                ForEach-Object { ConvertTo-VMacWslDistribution $_ }
        }
    }
}

function Install-VMacWsl {
    <#
    .SYNOPSIS
    Puts vmacmctl and vmacmsrvctl into the Linux distributions of WSL.
    .DESCRIPTION
    Puts vMac-M's commands into every WSL 2 distribution with a shell, or into the ones named,
    with their Tab completion for bash, zsh and fish. The commands are small scripts that start
    the programs of this vMac-M on Windows. A second run brings them up to date.

    It writes as root through wsl.exe, so it asks for no password, and starts a distribution
    that is off. Where a file of another program has the name of one of its own, it changes
    nothing in that distribution and says so. It leaves the distributions of Docker Desktop,
    Rancher Desktop and Podman as they are. A WSL 1 distribution takes the commands only by
    its name.
    .PARAMETER Distribution
    These distributions alone, by their names.
    .PARAMETER PassThru
    Returns the distributions, as Get-VMacWsl does.
    .EXAMPLE
    Install-VMacWsl

    Puts the commands into every WSL 2 distribution with a shell.
    .EXAMPLE
    Install-VMacWsl Debian -PassThru

    Puts them into the distribution Debian, and returns its state.
    .OUTPUTS
    Nothing, or with -PassThru vMacM.WslDistribution.
    .LINK
    Get-VMacWsl
    .LINK
    Uninstall-VMacWsl
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.WslDistribution')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Distro', 'Name')]
        [string[]]$Distribution,

        [switch]$PassThru
    )
    process {
        foreach ($run in (Get-VMacWslRuns $Distribution)) {
            $where = if ($run.Length -gt 0) { $run[1] } else { 'every WSL 2 distribution with a shell' }
            if (-not $PSCmdlet.ShouldProcess($where, 'Put in vmacmctl, vmacmsrvctl and their Tab completion')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('wsl', 'install') + $run) -Activity "Putting vMac-M's commands into WSL" -Target $where
            if ($PassThru) {
                Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('wsl', 'status') + $run + '-j') | ForEach-Object { ConvertTo-VMacWslDistribution $_ }
            }
        }
    }
}

function Uninstall-VMacWsl {
    <#
    .SYNOPSIS
    Takes vmacmctl and vmacmsrvctl out of the Linux distributions of WSL.
    .DESCRIPTION
    Takes out what Install-VMacWsl put in: the commands, their Tab completion, and the folders
    made for them where they are empty then. It takes them out of every distribution, or of the
    ones named. Nothing else in a distribution changes.
    .PARAMETER Distribution
    These distributions alone, by their names.
    .PARAMETER PassThru
    Returns the distributions, as Get-VMacWsl does.
    .EXAMPLE
    Uninstall-VMacWsl

    Takes the commands out of every distribution.
    .EXAMPLE
    Get-VMacWsl | Where-Object Wsl -eq 1 | Uninstall-VMacWsl

    Takes them out of the WSL 1 distributions.
    .OUTPUTS
    Nothing, or with -PassThru vMacM.WslDistribution.
    .LINK
    Get-VMacWsl
    .LINK
    Install-VMacWsl
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.WslDistribution')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Distro', 'Name')]
        [string[]]$Distribution,

        [switch]$PassThru
    )
    process {
        foreach ($run in (Get-VMacWslRuns $Distribution)) {
            $where = if ($run.Length -gt 0) { $run[1] } else { 'every WSL distribution' }
            if (-not $PSCmdlet.ShouldProcess($where, 'Take out vmacmctl, vmacmsrvctl and their Tab completion')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('wsl', 'remove') + $run) -Activity "Taking vMac-M's commands out of WSL" -Target $where
            if ($PassThru) {
                Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('wsl', 'status') + $run + '-j') | ForEach-Object { ConvertTo-VMacWslDistribution $_ }
            }
        }
    }
}

# ==================================================================================================
# The cmdlets for build agents: a job in a one-time clone of a template, the VMs that stand by
# for jobs, simulated devices made ready in a template, templates built from a vmacfile, the
# runner programs of GitHub Actions and GitLab, the runners that give each job of a repository
# a VM, and the control plane, vMac-M's HTTP API for other programs.
# ==================================================================================================

function Resolve-VMacJobCopy {
    # What a job starts with, as "vmacmctl run-job --copy" takes it: PATH, or PATH=MACPATH for a
    # place in macOS of its own, with the path of Windows whole. As the tool does, it takes a
    # text that names a file or folder for a path, whether it has an equals sign or not.
    param($Cmdlet, [string]$Copy)
    $full = Resolve-VMacPath $Cmdlet $Copy
    if ([System.IO.File]::Exists($full) -or [System.IO.Directory]::Exists($full)) { return $full }
    $at = $Copy.LastIndexOf('=')
    if ($at -le 0) { return $full }
    return (Resolve-VMacPath $Cmdlet $Copy.Substring(0, $at)) + '=' + $Copy.Substring($at + 1)
}

function Invoke-VMacJob {
    <#
    .SYNOPSIS
    Runs a script or command in a one-time clone of a template.
    .DESCRIPTION
    Makes a linked clone of a template, starts it with no window, runs a script or command in
    its macOS, brings the artifacts to Windows, and deletes the clone. The clone takes under a
    second to make and holds only what the job writes. Nothing a job does reaches the template
    or another job, so jobs of one template run side by side.

    It returns one object: the job's exit code, whether it ran out of time, the seconds each
    step took, the files it left on Windows, and every line it printed. The lines also go to
    the console as they come, with vMac-M's own lines about the job's steps, unless -Quiet.
    The exit code is in $LASTEXITCODE too: 124 where the job ran out of time.

    A job that fails is no error of the cmdlet: Succeeded and ExitCode say so. An error ends
    the cmdlet where the job cannot run, as with a template that is not there.

    -Command is a line for the shell of macOS. -FilePath with -ArgumentList runs a program
    directly, each argument as it is. -ScriptPath runs a script file of Windows.

    The job runs as the user macOS signs in by itself, so that the Simulator and the keychain
    work as at the Mac; a template that signs no one in runs it as root. It runs in a folder
    of its own, ~/vmac-job, where -Copy puts files of Windows and -Artifact finds what to
    bring back. CI=true, VMACM_JOB and VMACM_JOB_DIR are set for it.

    Ctrl+C stops the job. Its clone goes in every case, also after a failure or Ctrl+C,
    unless -Keep says otherwise.
    .PARAMETER Template
    The template, or a VM that is shut down: the name of its folder, or the name Windows shows of it.
    .PARAMETER Command
    A line for the shell of macOS.
    .PARAMETER FilePath
    A program of macOS to run directly: its path, or its name on the PATH.
    .PARAMETER ArgumentList
    The program's arguments.
    .PARAMETER ScriptPath
    A script file of Windows to run in macOS. Its line ends become macOS's.
    .PARAMETER User
    The macOS user the job runs as; without it, the one macOS signs in by itself, else root.
    .PARAMETER Environment
    Environment variables for the job, as a hashtable of names and values. They stand on the
    tool's command line: a secret goes through -PassEnvironment.
    .PARAMETER PassEnvironment
    Environment variables of this PowerShell that go on to the job, by their names: a secret
    of the build agent goes this way, as its value stays off the command line.
    .PARAMETER WorkingDirectory
    The folder of macOS the job runs in; its own folder, ~/vmac-job, without it.
    .PARAMETER Copy
    Files and folders of Windows the job starts with, in its own folder. PATH=MACPATH puts one
    at another place in macOS.
    .PARAMETER Artifact
    Files and folders of macOS to bring back, with * and ? where wanted: whole paths, or paths
    from the job's folder.
    .PARAMETER OutputPath
    The folder of Windows the artifacts go to; artifacts\JOB in the current folder without it.
    .PARAMETER ResultsPath
    A folder of Windows the job writes while it runs: macOS has it at $VMACM_RESULTS, and a log
    or report written there is on Windows at once; with a VM that stood by, within seconds.
    .PARAMETER TimeoutSeconds
    Seconds before the job is stopped: 3600 unless you say otherwise. A stopped job has exit code 124.
    .PARAMETER BootTimeoutSeconds
    Seconds macOS may take to start: 600 unless you say otherwise.
    .PARAMETER Cpus
    Processors for the job's VM; the template's without it.
    .PARAMETER MemoryMB
    Memory for the job's VM in MB; the template's without it.
    .PARAMETER Keep
    Keeps the job's VM, shut down, to look at it: Never (without -Keep), Failed where the job
    failed, or Always. Job in the result names it: Start-VMac shows what went wrong, and
    Remove-VMac deletes it.
    .PARAMETER Standby
    Takes a VM that stands by for the template, where one does: the job then begins within
    seconds. New-VMacStandby prepares such VMs.
    .PARAMETER Label
    A note for the job's VM, such as the build's number.
    .PARAMETER KeychainCertificate
    Signing certificates for this job alone: each a .p12 file of Windows, the name of an
    environment variable that holds the file in Base64, or auto for VMACM_CERTIFICATE. They go
    into a keychain that vMac-M makes in macOS for the job, whose path the job finds in
    $VMACM_KEYCHAIN.
    .PARAMETER KeychainCertificatePasswordVariable
    The name of the environment variable with the certificates' password, never the password
    itself. Without it: NAME_PASSWORD after a certificate's variable, else P12_PASSWORD.
    .PARAMETER ProvisioningProfile
    Provisioning profiles for this job alone: each a file of Windows, or the name of an
    environment variable that holds it in Base64.
    .PARAMETER Quiet
    Passes no lines on to the console, and has vMac-M say nothing about the job's steps.
    .EXAMPLE
    Invoke-VMacJob xcode-27 'xcodebuild -version'

    Runs a command in a clone of the template xcode-27, shows what it prints, and returns the
    job's result.
    .EXAMPLE
    $job = Invoke-VMacJob xcode-27 -ScriptPath .\build.sh -Copy . -Artifact 'build/*.ipa' -OutputPath .\artifacts
    if (-not $job.Succeeded) { exit $job.ExitCode }
    $job.Artifacts

    Runs a script of Windows on the files of the current folder, ends the build agent's script
    with the job's exit code where it failed, and lists the files the job left.
    .EXAMPLE
    Invoke-VMacJob xcode-27 -ScriptPath .\release.sh -PassEnvironment API_KEY -KeychainCertificate BUILD_CERTIFICATE -ProvisioningProfile BUILD_PROFILE -Keep Failed

    Passes a secret of the build agent on to the job, signs with a certificate and a
    provisioning profile that environment variables hold in Base64, and keeps the clone where
    the job failed.
    .EXAMPLE
    Invoke-VMacJob xcode-27 -Standby -User ci -FilePath /usr/bin/xcrun -ArgumentList simctl, list, devices -Quiet | Select-Object -ExpandProperty Output

    Takes a VM that stands by, runs a program with its arguments as the user ci, and returns
    the lines it printed alone.
    .OUTPUTS
    vMacM.JobResult
    .LINK
    New-VMacTemplate
    .LINK
    New-VMacStandby
    .LINK
    Invoke-VMacCommand
    #>
    [CmdletBinding(DefaultParameterSetName = 'Command', SupportsShouldProcess)]
    [OutputType('vMacM.JobResult')]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Template,

        [Parameter(Mandatory, Position = 1, ParameterSetName = 'Command')]
        [string]$Command,

        [Parameter(Mandatory, ParameterSetName = 'File')]
        [string]$FilePath,

        [Parameter(ParameterSetName = 'File')]
        [Alias('Args')]
        [string[]]$ArgumentList,

        [Parameter(Mandatory, ParameterSetName = 'Script')]
        [Alias('Script')]
        [string]$ScriptPath,

        [string]$User,

        [System.Collections.IDictionary]$Environment,

        [string[]]$PassEnvironment,

        [string]$WorkingDirectory,

        [string[]]$Copy,

        [string[]]$Artifact,

        [Alias('Out')]
        [string]$OutputPath,

        [Alias('Results')]
        [string]$ResultsPath,

        [ValidateRange(1, 604800)]
        [int]$TimeoutSeconds,

        [ValidateRange(30, 7200)]
        [int]$BootTimeoutSeconds,

        [int]$Cpus,

        [int]$MemoryMB,

        [ValidateSet('Never', 'Failed', 'Always')]
        [string]$Keep,

        [switch]$Standby,

        [string]$Label,

        [Alias('KeychainCert')]
        [string[]]$KeychainCertificate,

        [string]$KeychainCertificatePasswordVariable,

        [string[]]$ProvisioningProfile,

        [switch]$Quiet
    )
    $arguments = New-Object System.Collections.Generic.List[string]
    $arguments.Add('run-job')
    $arguments.Add($Template)
    if ($ScriptPath) { Add-VMacOption $arguments '--script' (Resolve-VMacPath $PSCmdlet $ScriptPath) }
    if ($User) { Add-VMacOption $arguments '--user' $User }
    Add-VMacEnvironmentOption $arguments $Environment $PassEnvironment
    if ($WorkingDirectory) { Add-VMacOption $arguments '--cd' $WorkingDirectory }
    foreach ($item in @($Copy)) {
        if ($item) { Add-VMacOption $arguments '--copy' (Resolve-VMacJobCopy $PSCmdlet $item) }
    }
    foreach ($item in @($Artifact)) {
        if ($item) { Add-VMacOption $arguments '--artifact' $item }
    }
    if ($OutputPath) { Add-VMacOption $arguments '--out' (Resolve-VMacPath $PSCmdlet $OutputPath) }
    if ($ResultsPath) { Add-VMacOption $arguments '--results' (Resolve-VMacPath $PSCmdlet $ResultsPath) }
    if ($PSBoundParameters.ContainsKey('TimeoutSeconds')) { Add-VMacOption $arguments '--timeout' "$TimeoutSeconds" }
    if ($PSBoundParameters.ContainsKey('BootTimeoutSeconds')) { Add-VMacOption $arguments '--boot-timeout' "$BootTimeoutSeconds" }
    if ($PSBoundParameters.ContainsKey('Cpus')) { Add-VMacOption $arguments '--cpus' "$Cpus" }
    if ($PSBoundParameters.ContainsKey('MemoryMB')) { Add-VMacOption $arguments '--memsize' "$MemoryMB" }
    if ($Keep) { Add-VMacOption $arguments '--keep' $Keep.ToLowerInvariant() }
    if ($Standby) { $arguments.Add('--standby') }
    if ($Label) { Add-VMacOption $arguments '--label' $Label }
    if ($Quiet) { $arguments.Add('--quiet') }
    Add-VMacSigningOption $PSCmdlet $arguments $PSBoundParameters
    # The job's result comes as JSON on the tool's last lines.
    $arguments.Add('-j')
    if ($PSCmdlet.ParameterSetName -eq 'Script') {
        $shown = $ScriptPath
    }
    else {
        # After "--" nothing is an option of the tool, so a command may begin with a dash.
        $arguments.Add('--')
        if ($PSCmdlet.ParameterSetName -eq 'File') {
            if ($null -eq $ArgumentList -or $ArgumentList.Length -eq 0) {
                # One word is a line for the shell: in quotes, the shell runs the file of that name.
                $arguments.Add((ConvertTo-VMacShellWord $FilePath))
                $shown = $FilePath
            }
            else {
                $arguments.Add($FilePath)
                $arguments.AddRange($ArgumentList)
                $shown = "$FilePath $($ArgumentList -join ' ')"
            }
        }
        else {
            $arguments.Add($Command)
            $shown = $Command
        }
    }
    if (-not $PSCmdlet.ShouldProcess($Template, "Run in a one-time clone: $shown")) { return }

    # What the job prints goes on as it comes. The tool's own lines about the job's steps go
    # with it, and are none of the job's. A line that may begin the result is kept until the
    # tool has ended.
    $job = @{
        Quiet  = [bool]$Quiet
        Held   = New-Object System.Collections.Generic.List[string]
        Lines  = New-Object System.Collections.Generic.List[string]
        Errors = New-Object System.Collections.Generic.List[string]
        # What came as errors since the tool's last own line: its words where it fails.
        Tail   = New-Object System.Collections.Generic.List[string]
        # Whether lines of the job may be among them: while the job runs, and throughout where
        # the tool says nothing of the job's steps.
        Mixed  = [bool]$Quiet
    }
    # After Ctrl+C the tool ends the job in macOS and deletes its VM, which takes longer than
    # the tools' other last steps: it gets two minutes before it is ended.
    $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -NoThrow -Target $Template -StopWaitMilliseconds 120000 `
        -OnOutput {
            param($text)
            foreach ($passed in (Add-VMacAnswerLine $job.Held $text)) {
                $job.Lines.Add($passed)
                if (-not $job.Quiet) { Write-Host $passed }
            }
        } `
        -OnError {
            param($text)
            if ($text -match $script:VMacJobStepPattern -or $text -match $script:VMacJobStatusPattern) {
                $job.Tail.Clear()
                $job.Mixed = $text -match $script:VMacJobRunsPattern
                if (-not $job.Quiet) { Write-Host $text }
                return
            }
            $job.Errors.Add($text)
            $job.Tail.Add($text)
            if (-not $job.Quiet -and $text.Trim()) { Write-Host $text }
        }
    $answer = Get-VMacAnswer -Held $job.Held -Field 'job', 'exitCode', 'seconds'
    foreach ($passed in $answer.Lines) {
        $job.Lines.Add($passed)
        if (-not $Quiet) { Write-Host $passed }
    }
    $global:LASTEXITCODE = $result.ExitCode
    # The tool ends with the job's exit code, which the result names too.
    if ($null -eq $answer.Answer -or [string](Get-Field $answer.Answer 'exitCode') -ne [string]$result.ExitCode) {
        # No result: the tool failed, or was stopped, before the job's end. Its words are the
        # last of what came as errors. Lines of the job may stand before them: where there are
        # many, the last line alone is the tool's for sure.
        $said = $job.Tail.ToArray()
        if ($job.Mixed) {
            $own = @($said | Where-Object { $_.Trim() -and $_ -notmatch '^Usage: vmacmctl ' })
            if ($own.Count -gt 10) { $said = @($own[-1]) }
        }
        $message = Get-VMacFailureMessage -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode `
            -ErrorLines $said -OutputLines $job.Lines.ToArray()
        $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
        $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                    -Target $Template -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode))
    }
    ConvertTo-VMacJobResult $answer.Answer $job.Lines.ToArray() $job.Errors.ToArray()
}

function Get-VMacStandby {
    <#
    .SYNOPSIS
    Lists the VMs that stand by for jobs.
    .DESCRIPTION
    Lists the VMs that stand by: clones of a template that were started ahead, with their user
    signed in and, where asked, simulated devices running, and then paused. Each has its name,
    its template, its state (ready, preparing or stopped), the user that is signed in, its
    simulated devices, the time since which it is ready, and its memory and processors. A VM
    that stands by holds its memory on Windows while it waits.
    .PARAMETER Template
    The VMs of these templates alone, by the names of the templates' folders. Wildcards find several.
    .EXAMPLE
    Get-VMacStandby

    Lists every VM that stands by.
    .EXAMPLE
    (Get-VMacStandby xcode-27 | Where-Object State -eq ready | Measure-Object MemoryMB -Sum).Sum

    Adds up the memory that the ready VMs of the template xcode-27 hold.
    .OUTPUTS
    vMacM.Standby
    .LINK
    New-VMacStandby
    .LINK
    Remove-VMacStandby
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Standby')]
    param(
        [Parameter(Position = 0)]
        [SupportsWildcards()]
        [string[]]$Template
    )
    $standing = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('standby-list', '-j') | ForEach-Object { ConvertTo-VMacStandby $_ })
    $names = @($Template | Where-Object { $_ })
    if ($names.Count -eq 0) { return $standing }
    foreach ($one in $standing) {
        if (@($names | Where-Object { $one.Template -like $_ }).Count -gt 0) { $one }
    }
}

function New-VMacStandby {
    <#
    .SYNOPSIS
    Prepares VMs that stand by for jobs of a template.
    .DESCRIPTION
    Makes clones of a template that stand by for jobs: each is started ahead, its user signed
    in, its simulated devices running, and then paused. A paused VM keeps its memory on Windows
    and uses no processor time. Invoke-VMacJob -Standby takes one, and the job's script runs
    within seconds, with the devices up.

    The cmdlet prepares as many as are missing of -Count, and returns the VMs that stand by for
    the template. Each serves one job and goes with it. They last until a job takes them,
    Remove-VMacStandby removes them, or Windows restarts.

    Preparing one takes minutes: macOS starts, its user signs in, and a simulated device's
    first start takes long. The progress display shows the steps.
    .PARAMETER Template
    The template, or a VM that is shut down: the name of its folder, or the name Windows shows of it.
    .PARAMETER Count
    How many should stand by: 1 unless you say otherwise, 16 at most.
    .PARAMETER Simulator
    Simulated devices that run in each: each by its name, such as iPhone 17, or its ID.
    .PARAMETER User
    The macOS user that is signed in; without it, the one macOS signs in by itself.
    .PARAMETER Cpus
    Processors for each; the template's without it.
    .PARAMETER MemoryMB
    Memory for each in MB; the template's without it.
    .EXAMPLE
    New-VMacStandby xcode-27

    Prepares one VM that stands by for jobs of the template xcode-27, and returns it.
    .EXAMPLE
    New-VMacStandby xcode-27 -Count 2 -Simulator 'iPhone 17' -MemoryMB 8192

    Has two VMs of 8 GB stand by, each with the simulated iPhone 17 running.
    .OUTPUTS
    vMacM.Standby: the VMs that stand by for the template.
    .LINK
    Get-VMacStandby
    .LINK
    Invoke-VMacJob
    .LINK
    Initialize-VMacSimulator
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.Standby')]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Template,

        [ValidateRange(1, 16)]
        [int]$Count,

        [string[]]$Simulator,

        [string]$User,

        [int]$Cpus,

        [int]$MemoryMB
    )
    $arguments = New-Object System.Collections.Generic.List[string]
    $arguments.Add('standby')
    $arguments.Add($Template)
    if ($PSBoundParameters.ContainsKey('Count')) { Add-VMacOption $arguments '--count' "$Count" }
    foreach ($device in @($Simulator)) {
        if ($device) { Add-VMacOption $arguments '--simulator' $device }
    }
    if ($User) { Add-VMacOption $arguments '--user' $User }
    if ($PSBoundParameters.ContainsKey('Cpus')) { Add-VMacOption $arguments '--cpus' "$Cpus" }
    if ($PSBoundParameters.ContainsKey('MemoryMB')) { Add-VMacOption $arguments '--memsize' "$MemoryMB" }
    $many = if ($PSBoundParameters.ContainsKey('Count') -and $Count -ne 1) { "$Count VMs" } else { 'a VM' }
    if (-not $PSCmdlet.ShouldProcess($Template, "Prepare $many to stand by for jobs")) { return }
    # The tool's last sentence says how many stand by: the cmdlet returns them instead. After
    # Ctrl+C the tool deletes the VM it was preparing, and gets two minutes for it.
    $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Preparing VMs that stand by for $Template" `
        -Step $script:VMacJobStep -Take { param($text) $text -match '^\d+ VMs? stands? by for ' } -Target $Template -StopWaitMilliseconds 120000
    $standing = @(Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('standby-list', '-j') | ForEach-Object { ConvertTo-VMacStandby $_ })
    $mine = @($standing | Where-Object { $_.Template -eq $Template })
    if ($mine.Count -eq 0 -and $standing.Count -gt 0) {
        # The template went by the name Windows shows of it: the list has the name of its folder.
        $source = Get-VMacObject -Cmdlet $PSCmdlet -Name $Template | Select-Object -First 1
        if ($source) { $mine = @($standing | Where-Object { $_.Template -eq $source.Name }) }
    }
    $mine
}

function Remove-VMacStandby {
    <#
    .SYNOPSIS
    Turns off and deletes the VMs that stand by for jobs.
    .DESCRIPTION
    Turns off and deletes the VMs that stand by: those of a template, or all. The memory they
    held is free again. A VM that a job has taken is the job's, and stays.
    .PARAMETER Template
    The templates whose VMs go: each by the name of its folder, or the name Windows shows of
    it. Without it, every VM that stands by goes.
    .EXAMPLE
    Remove-VMacStandby xcode-27

    Turns off and deletes the VMs that stand by for the template xcode-27.
    .EXAMPLE
    Remove-VMacStandby -WhatIf

    Shows that every VM that stands by would go, and removes none.
    .LINK
    Get-VMacStandby
    .LINK
    New-VMacStandby
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Position = 0)]
        [string[]]$Template
    )
    $names = @($Template | Where-Object { $_ })
    if ($names.Count -eq 0) {
        if (-not $PSCmdlet.ShouldProcess('every template', 'Turn off and delete the VMs that stand by for jobs')) { return }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('standby-remove') -Activity 'Removing the VMs that stand by'
        return
    }
    foreach ($name in $names) {
        if (-not $PSCmdlet.ShouldProcess($name, 'Turn off and delete the VMs that stand by for its jobs')) { continue }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments @('standby-remove', $name) -Activity "Removing the VMs that stand by for $name" -Target $name
    }
}

function Initialize-VMacSimulator {
    <#
    .SYNOPSIS
    Starts simulated devices once inside a template, so that its clones start them quickly.
    .DESCRIPTION
    A simulated device's first start prepares its data for several minutes. This cmdlet starts
    the devices once inside the template itself and shuts them down again: every clone made
    from then on starts them in a fraction of that time. The template is a VM for the time this
    takes, and a template again after it. The VMs that stood by for it are from before the
    change, and go.

    -Standby goes further: that many VMs stand by afterwards with the devices running, and a
    job's UI tests begin within seconds. The progress display shows the steps.
    .PARAMETER Template
    The template, or a VM that is shut down: the name of its folder, or the name Windows shows of it.
    .PARAMETER Device
    The simulated devices to start once: each by its name, such as iPhone 17, or its ID.
    .PARAMETER User
    The macOS user whose devices they are; without it, the one macOS signs in by itself.
    .PARAMETER Standby
    How many VMs stand by afterwards, with the devices running: none unless you say otherwise.
    .PARAMETER Cpus
    Processors for each VM that stands by; the template's without it.
    .PARAMETER MemoryMB
    Memory for each VM that stands by, in MB; the template's without it.
    .PARAMETER PassThru
    Returns the template.
    .EXAMPLE
    Initialize-VMacSimulator xcode-27 'iPhone 17'

    Starts the simulated iPhone 17 once inside the template xcode-27.
    .EXAMPLE
    Initialize-VMacSimulator xcode-27 -Device 'iPhone 17', 'iPad Pro' -Standby 1

    Starts two simulated devices once, and has one VM stand by with both running.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM: the template.
    .LINK
    New-VMacStandby
    .LINK
    Invoke-VMacJob
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Template,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Simulator')]
        [string[]]$Device,

        [string]$User,

        [ValidateRange(0, 16)]
        [int]$Standby,

        [int]$Cpus,

        [int]$MemoryMB,

        [switch]$PassThru
    )
    $arguments = New-Object System.Collections.Generic.List[string]
    $arguments.Add('simulator-warm')
    $arguments.Add($Template)
    foreach ($one in $Device) {
        if ($one) { Add-VMacOption $arguments '--device' $one }
    }
    if ($User) { Add-VMacOption $arguments '--user' $User }
    if ($PSBoundParameters.ContainsKey('Standby')) { Add-VMacOption $arguments '--standby' "$Standby" }
    if ($PSBoundParameters.ContainsKey('Cpus')) { Add-VMacOption $arguments '--cpus' "$Cpus" }
    if ($PSBoundParameters.ContainsKey('MemoryMB')) { Add-VMacOption $arguments '--memsize' "$MemoryMB" }
    if (-not $PSCmdlet.ShouldProcess($Template, "Start $($Device -join ', ') once inside it")) { return }
    # After Ctrl+C the tool turns the VM off and makes it a template again, and gets two minutes for it.
    $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Preparing $($Device -join ', ') in $Template" `
        -Step $script:VMacJobStep -Target $Template -StopWaitMilliseconds 120000
    if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $Template }
}

function New-VMacTemplate {
    <#
    .SYNOPSIS
    Builds a template from a vmacfile.
    .DESCRIPTION
    A vmacfile describes a template, as a YAML file. This cmdlet makes the template: macOS from
    Apple's installer or a clone of another template, an account, settings, Xcode, simulator
    runtimes, Homebrew packages, a CI runner, files, and scripts of your own. It returns the
    template, ready for Invoke-VMacJob, the runners and Copy-VMac.

    The lines of the build go to the console as they come, unless -Quiet, and the progress
    display shows the step. A build takes long: an hour and more where macOS unpacks Xcode.

    A build that stopped goes on: after a failed step, or Ctrl+C, the same command goes on
    from that step. -Fresh discards the unfinished VM and starts over.

    -Check reads the vmacfile, builds nothing, and returns the steps a build would take. A
    mistake in the file is an error that names its line.

    -Replace puts the new template in the place of one of the same name once it is built. The
    earlier one is gone then, so PowerShell asks first; -Confirm:$false answers for a script.
    .PARAMETER Path
    The vmacfile, or the folder it is in; vmacfile.yaml in the current folder without it.
    .PARAMETER Check
    Reads the vmacfile and returns the steps, and builds nothing.
    .PARAMETER Fresh
    Discards a build of this name that stopped, and starts over.
    .PARAMETER Replace
    Puts the new template in the place of one of the same name, once it is built.
    .PARAMETER Template
    Seals the result as a template ($true), or leaves a VM ($false); as the vmacfile says
    without it.
    .PARAMETER Environment
    Environment variables for the steps, as a hashtable of names and values. They stand on the
    tool's command line: a secret goes through -PassEnvironment.
    .PARAMETER PassEnvironment
    Environment variables of this PowerShell that go on to the steps, by their names: a secret
    goes this way, as its value stays off the command line.
    .PARAMETER Quiet
    Passes no lines on to the console.
    .EXAMPLE
    New-VMacTemplate C:\ci\vmacfile.yaml

    Builds the template the vmacfile describes, and returns it.
    .EXAMPLE
    New-VMacTemplate -Check | Format-Table Number, Step

    Lists the steps of vmacfile.yaml in the current folder, and builds nothing.
    .EXAMPLE
    New-VMacTemplate .\xcode-27.yaml -Replace -PassEnvironment CI_PASSWORD -Confirm:$false -Quiet | Initialize-VMacSimulator -Device 'iPhone 17'

    Builds the template anew with no lines on the console, puts it in the place of the earlier
    one without a question, and starts a simulated device once inside it.
    .OUTPUTS
    vMacM.VM: the template, or the VM where the result is one. With -Check, a
    vMacM.TemplateStep for each step.
    .LINK
    Invoke-VMacJob
    .LINK
    Copy-VMac
    .LINK
    Install-VMacRunner
    #>
    [CmdletBinding(DefaultParameterSetName = 'Build', SupportsShouldProcess)]
    [OutputType('vMacM.VM', ParameterSetName = 'Build')]
    [OutputType('vMacM.TemplateStep', ParameterSetName = 'Check')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'File')]
        [string]$Path,

        [Parameter(Mandatory, ParameterSetName = 'Check')]
        [switch]$Check,

        [Parameter(ParameterSetName = 'Build')]
        [switch]$Fresh,

        [Parameter(ParameterSetName = 'Build')]
        [switch]$Replace,

        [bool]$Template,

        [Parameter(ParameterSetName = 'Build')]
        [System.Collections.IDictionary]$Environment,

        [Parameter(ParameterSetName = 'Build')]
        [string[]]$PassEnvironment,

        [Parameter(ParameterSetName = 'Build')]
        [switch]$Quiet
    )
    begin {
        # The earlier template goes once the new one is built: PowerShell asks before such a
        # build, as it asks for a cmdlet of high impact, which this one otherwise is not.
        if ($Replace -and $ConfirmPreference -eq 'High') { $ConfirmPreference = 'Medium' }
    }
    process {
        # The vmacfile as the tool finds it: the one named, or vmacfile.yaml in the current folder.
        $file = Resolve-VMacPath $PSCmdlet $(if ($Path) { $Path } else { 'vmacfile.yaml' })
        if ([System.IO.Directory]::Exists($file)) { $file = Join-Path $file 'vmacfile.yaml' }
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.Add('build')
        if ($Path) { Add-VMacOption $arguments '-f' $file }
        if ($Check) { $arguments.Add('--check') }
        if ($Fresh) { $arguments.Add('--fresh') }
        if ($Replace) { $arguments.Add('--replace') }
        if ($PSBoundParameters.ContainsKey('Template')) { Add-VMacOption $arguments '--template' (ConvertTo-VMacOnOff $Template) }
        if ($Check) {
            $listed = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Target $file
            ConvertFrom-VMacPlan -Lines $listed.Output -File $file
            return
        }
        Add-VMacEnvironmentOption $arguments $Environment $PassEnvironment
        # The result comes as JSON on the tool's last lines.
        $arguments.Add('-j')
        $what = if ($Replace) { 'Build a template, and put it in the place of the one of the same name' } else { 'Build a template' }
        if (-not $PSCmdlet.ShouldProcess($file, $what)) { return }

        # The tool says its steps and passes on what the steps' scripts print, line by line. A
        # line that may begin the result is kept until the tool has ended.
        $build = @{
            Quiet    = [bool]$Quiet
            Held     = New-Object System.Collections.Generic.List[string]
            Lines    = New-Object System.Collections.Generic.List[string]
            Activity = "Building a template from $(Split-Path -Path $file -Leaf)"
            Show     = {
                param($passed)
                $build.Lines.Add($passed)
                # "Downloading macOS: 40%" is progress alone, and so is no line of the log.
                if ($passed -match '^(?<text>.*\S): (?<percent>\d{1,3})%$') {
                    Write-Progress -Activity $build.Activity -Status $Matches['text'] -PercentComplete ([Math]::Min(100, [int]$Matches['percent']))
                    return
                }
                # "[3/12] Xcode" begins a step: the progress display says which, and the log keeps the line.
                if ($passed -match '^\[(?<step>\d+)/(?<steps>\d+)\] (?<title>.+)$') {
                    $done = [Math]::Min(100, [int](100 * ([int]$Matches['step'] - 1) / [Math]::Max(1, [int]$Matches['steps'])))
                    Write-Progress -Activity $build.Activity -Status $Matches['title'] -PercentComplete $done
                }
                # The tool's hint for its own command line: the cmdlet returns the template instead.
                if ($passed -match '^The (template|VM) \S+ is ready: ') { return }
                if (-not $build.Quiet -and $passed.Trim()) { Write-Host $passed }
            }
        }
        try {
            # After Ctrl+C the tool shuts macOS down as its menu does, so that the VM's disk is
            # whole for the next try: it gets six minutes before it is ended.
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -NoThrow -Target $file -StopWaitMilliseconds 360000 -OnOutput {
                param($text)
                foreach ($passed in (Add-VMacAnswerLine $build.Held $text)) { & $build.Show $passed }
            }
        }
        finally {
            Write-Progress -Activity $build.Activity -Completed
        }
        $answer = Get-VMacAnswer -Held $build.Held -Field 'name', 'template', 'folder'
        foreach ($passed in $answer.Lines) { & $build.Show $passed }
        Write-Progress -Activity $build.Activity -Completed
        if ($result.ExitCode -ne 0 -or $null -eq $answer.Answer) {
            $message = Get-VMacFailureMessage -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode `
                -ErrorLines $result.ErrorOutput -OutputLines $build.Lines.ToArray()
            $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                        -Target $file -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode))
        }
        foreach ($line in $result.ErrorOutput) {
            if ($line.Trim()) { Write-Warning $line }
        }
        Get-VMacObject -Cmdlet $PSCmdlet -Name (Get-Text $answer.Answer 'name')
    }
}

function Install-VMacRunner {
    <#
    .SYNOPSIS
    Puts the runner program of GitHub Actions or GitLab into a running macOS.
    .DESCRIPTION
    Installs the runner program in a running VM, before the VM becomes a template for jobs:
    the runner of GitHub Actions into ~/actions-runner of a user, or GitLab Runner into
    /usr/local/bin. macOS downloads it from its maker and checks it against the maker's
    SHA-256 sum. A vmacfile's "runner" does the same while New-VMacTemplate builds a template.
    .PARAMETER VMName
    The VM: the name of its folder, or the name Windows shows of it. It must run.
    .PARAMETER Kind
    GitHub: the runner of GitHub Actions. GitLab: GitLab Runner.
    .PARAMETER Version
    The version, such as 2.339.0; the newest without it.
    .PARAMETER User
    GitHub: the macOS user the runner belongs to; without it, the one signed in at the Mac.
    .PARAMETER PassThru
    Returns the VM.
    .EXAMPLE
    Install-VMacRunner macos GitHub

    Puts the newest runner of GitHub Actions into the VM macos, for the user signed in at the Mac.
    .EXAMPLE
    Install-VMacRunner ci-mac GitLab -Version 18.6.0 -PassThru | Stop-VMac

    Puts GitLab Runner 18.6.0 into a VM, and shuts the VM down.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.VM.
    .LINK
    Add-VMacRunner
    .LINK
    New-VMacGitLabRunnerConfig
    .LINK
    New-VMacTemplate
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.VM')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Name', 'VM')]
        [string[]]$VMName,

        [Parameter(Mandatory, Position = 1)]
        [ValidateSet('GitHub', 'GitLab')]
        [string]$Kind,

        [string]$Version,

        [string]$User,

        [switch]$PassThru
    )
    process {
        $what = if ($Kind -eq 'GitHub') { 'the runner of GitHub Actions' } else { 'GitLab Runner' }
        foreach ($vm in $VMName) {
            if (-not $PSCmdlet.ShouldProcess($vm, "Install $what in macOS")) { continue }
            $arguments = @('runner-install', $vm, $Kind.ToLowerInvariant())
            if ($Version) { $arguments += '--version', $Version }
            if ($User) { $arguments += '--user', $User }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Installing $what in $vm" -Step $script:VMacJobStep -Target $vm
            if ($PassThru) { Get-VMacObject -Cmdlet $PSCmdlet -Name $vm }
        }
    }
}

function Get-VMacRunnerOptions {
    # The options of "vmacmsrvctl runner add" and "runner set" from the parameters a person
    # gave Add-VMacRunner or Set-VMacRunner, in the order of the tool's help, with the names of
    # what they change. The labels go as one word with commas between them, which is how the
    # tool takes them. The token is never among the options: the name of its variable is, or
    # --token-stdin for one that comes through the tool's input.
    param([System.Collections.IDictionary]$Bound)
    $options = New-Object System.Collections.Generic.List[string]
    $changed = New-Object System.Collections.Generic.List[string]
    if ($Bound.ContainsKey('Repository')) {
        foreach ($repository in @($Bound['Repository'])) {
            if ($repository) { Add-VMacOption $options '--repo' ([string]$repository) }
        }
        $changed.Add('Repository')
    }
    $settings = [ordered]@{
        Organization = '--org'; Template = '--template'; VMName = '--vm'; Mode = '--mode'; Label = '--labels'; Max = '--max'; User = '--user'
        Cpus = '--cpus'; MemoryMB = '--memsize'; Standby = '--standby'; Idle = '--idle'; IdleSeconds = '--idle-seconds'; PollSeconds = '--poll'
        RunnerFolder = '--runner-folder'; RunnerGroup = '--runner-group'; ApiUrl = '--api-url'
    }
    foreach ($parameter in $settings.Keys) {
        if (-not $Bound.ContainsKey($parameter)) { continue }
        $value = switch ($parameter) {
            'Label' { (@($Bound['Label']) | Where-Object { $_ }) -join ',' }
            { $_ -eq 'Mode' -or $_ -eq 'Idle' } { ([string]$Bound[$parameter]).ToLowerInvariant() }
            default { [string]$Bound[$parameter] }
        }
        Add-VMacOption $options $settings[$parameter] $value
        $changed.Add($parameter)
    }
    if ($Bound.ContainsKey('TokenVariable')) {
        Add-VMacOption $options '--token-env' ([string]$Bound['TokenVariable'])
        $changed.Add('Token')
    }
    elseif ($Bound.ContainsKey('Token')) {
        $options.Add('--token-stdin')
        $changed.Add('Token')
    }
    if ($Bound.ContainsKey('Enabled')) {
        Add-VMacOption $options '--enabled' (ConvertTo-VMacOnOff $Bound['Enabled'])
        $changed.Add('Enabled')
    }
    return [pscustomobject]@{ Options = $options.ToArray(); Changed = $changed.ToArray() }
}

function Get-VMacTokenBytes {
    # A runner's access token as the tool reads it from its input, where it came as a secure
    # string; nothing where an environment variable holds it. An error of the calling cmdlet
    # where it came both ways, or not at all though the cmdlet needs one.
    param($Cmdlet, [System.Collections.IDictionary]$Bound, [switch]$Required)
    if ($Bound.ContainsKey('Token') -and $Bound.ContainsKey('TokenVariable')) {
        $Cmdlet.ThrowTerminatingError((New-VMacError -Message 'Give the access token one way: -TokenVariable with the name of an environment variable, or -Token with a secure string.' `
                    -ErrorId 'VMacOneToken' -Category InvalidArgument -Target $null))
    }
    if ($Bound.ContainsKey('Token') -and $null -ne $Bound['Token']) { return , (ConvertFrom-VMacSecureText $Bound['Token']) }
    if ($Required -and -not $Bound['TokenVariable']) {
        $Cmdlet.ThrowTerminatingError((New-VMacError -Message ('Give the access token: -TokenVariable with the name of an environment variable that holds it, ' +
                    'or -Token with a secure string, as Read-Host -AsSecureString returns one. It never stands on a command line.') `
                    -ErrorId 'VMacNoToken' -Category InvalidArgument -Target $null))
    }
    return $null
}

function Get-VMacRunner {
    <#
    .SYNOPSIS
    Lists the runners for CI.
    .DESCRIPTION
    Lists the runners. A runner watches the queue of a repository of GitHub Actions and gives
    each job that waits for its labels a VM of its own, a clone of a template that goes with
    the job; or it has one VM, which rests between jobs, run on. Each runner has its name, its
    repositories, its labels, the template or VM it runs in, its limits, the folder of GitHub's
    runner in macOS, its runner group, and whether it has a token. The token itself is never
    shown.

    -Status returns the live state instead: whether each runner watches, the jobs that wait,
    the VMs at work, the jobs done and failed, and what went wrong last. The runners work
    inside vMac-M's Windows service, or in a terminal with "vmacmsrvctl runner run". Where
    neither runs, -Status returns nothing, and a warning says so.
    .PARAMETER Name
    The runner's name. Wildcards find several.
    .PARAMETER Status
    Returns the live state of the runners at work.
    .EXAMPLE
    Get-VMacRunner

    Lists every runner.
    .EXAMPLE
    Get-VMacRunner -Status | Where-Object Error | Format-List Name, State, Error

    Shows the runners at work that something went wrong for, and what it was.
    .OUTPUTS
    vMacM.Runner, or with -Status vMacM.RunnerStatus.
    .LINK
    Add-VMacRunner
    .LINK
    Test-VMacRunner
    #>
    [CmdletBinding(DefaultParameterSetName = 'Runner')]
    [OutputType('vMacM.Runner', ParameterSetName = 'Runner')]
    [OutputType('vMacM.RunnerStatus', ParameterSetName = 'Status')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [SupportsWildcards()]
        [string[]]$Name,

        [Parameter(Mandatory, ParameterSetName = 'Status')]
        [switch]$Status
    )
    process {
        if ($Status) {
            $state = Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('runner', 'status', '-j') | Select-Object -First 1
            if (-not [bool](Get-Field $state 'hostRuns' $false)) {
                Write-Warning 'The runners do not work now: vMac-M''s service is not running, and no "vmacmsrvctl runner run" in a terminal.'
            }
            $found = @(foreach ($one in (Get-FieldList $state 'runners')) { ConvertTo-VMacRunnerStatus $one })
        }
        else {
            $found = @(Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('runner', 'list', '-j') | ForEach-Object { ConvertTo-VMacRunner $_ })
        }
        $names = @($Name | Where-Object { $_ })
        if ($names.Count -eq 0) { return $found }
        foreach ($wanted in $names) {
            $fits = @($found | Where-Object { $_.Name -like $wanted })
            # A runner that is not at work has no state to show; one that is not there is an error.
            if ($fits.Count -eq 0 -and -not $Status -and -not [System.Management.Automation.WildcardPattern]::ContainsWildcardCharacters($wanted)) {
                $PSCmdlet.ThrowTerminatingError((New-VMacError -Message "There is no runner named $wanted. Get-VMacRunner lists them, Add-VMacRunner adds one." `
                            -ErrorId 'VMacRunnerNotFound' -Category ObjectNotFound -Target $wanted))
            }
            $fits
        }
    }
}

function Add-VMacRunner {
    <#
    .SYNOPSIS
    Adds a runner for the jobs of a repository of GitHub Actions.
    .DESCRIPTION
    Adds a runner that watches a repository's queue. With -Template it makes a clone of the
    template for each job that waits for its labels, registers GitHub's runner in it for that
    one job, and lets it run; the clone goes with the job. With -VMName it watches the queue
    for one VM in which you registered GitHub's runner yourself: vMac-M starts the VM, or lets
    a paused one run on, while jobs wait, and pauses or stops it once none is left.

    The access token comes from an environment variable (-TokenVariable) or as a secure string
    (-Token), which the tool reads from its input: it never stands on a command line. Windows
    keeps it encrypted for this PC. The token is a fine-grained one with Administration (read
    and write) and Actions (read) on the repository, or a classic one with repo; for
    -Organization, admin:org.

    GitHub is asked once, so a token or a repository that is not right is an error before the
    runner is kept. The runners work inside vMac-M's Windows service, or in a terminal with
    "vmacmsrvctl runner run", and take a change within seconds.
    .PARAMETER Name
    The runner's name: up to 32 letters, digits, - and _.
    .PARAMETER Repository
    The repositories whose jobs it takes, each as OWNER/REPO. Several need -Organization.
    .PARAMETER Template
    The template each job's VM is a clone of. It has GitHub's runner in ~/actions-runner of the
    user macOS signs in: Install-VMacRunner puts it there, as does a vmacfile's "runner".
    -RunnerFolder names another folder.
    .PARAMETER VMName
    The VM that holds a runner you registered: one VM for every job, which rests between jobs.
    .PARAMETER Organization
    Registers the runners with an organization, for the repositories named.
    .PARAMETER Label
    The runner's labels, which a workflow's runs-on names, as a list: -Label self-hosted, macOS.
    Without it: self-hosted, macOS, ARM64 and vmac-m. A job is the runner's where all labels of
    its runs-on are among them.
    .PARAMETER Max
    How many job VMs run at once: 1 unless you say otherwise.
    .PARAMETER User
    The macOS user the runner runs as; without it, the one the template signs in by itself.
    .PARAMETER Cpus
    Processors for each job's VM; the template's without it.
    .PARAMETER MemoryMB
    Memory for each job's VM in MB; the template's without it.
    .PARAMETER Standby
    How many VMs stand by, started and paused, for the next jobs: none unless you say
    otherwise. A job then begins within seconds.
    .PARAMETER Idle
    With -VMName: what the VM does once no job is left: Pause (without -Idle) or Stop.
    .PARAMETER IdleSeconds
    Seconds without a job before a runner's VM goes, or the VM of -VMName rests: 300 unless you
    say otherwise.
    .PARAMETER PollSeconds
    Seconds between looks at the queue: 20 unless you say otherwise.
    .PARAMETER RunnerFolder
    Where GitHub's runner lies in the template's macOS, counted from the home folder of the
    user: actions-runner unless you say otherwise.
    .PARAMETER RunnerGroup
    With -Organization: the ID of the runner group the runners join: 1, the default group,
    unless you say otherwise.
    .PARAMETER ApiUrl
    GitHub's API, for GitHub Enterprise Server: https://HOST/api/v3.
    .PARAMETER TokenVariable
    The name of the environment variable that holds the access token.
    .PARAMETER Token
    The access token as a secure string, as Read-Host -AsSecureString returns one.
    .PARAMETER PassThru
    Returns the runner.
    .EXAMPLE
    Add-VMacRunner ios my-org/my-app -Template xcode-27 -Max 2 -TokenVariable GH_TOKEN

    Adds a runner that gives each job of the repository a clone of the template xcode-27, two
    at once. The environment variable GH_TOKEN holds the token.
    .EXAMPLE
    Add-VMacRunner mac my-org/my-app -VMName buildmac -Idle Stop -Token (Read-Host 'Token' -AsSecureString) -PassThru

    Asks for the token, adds a runner for a VM that is shut down between jobs, and returns the runner.
    .EXAMPLE
    Add-VMacRunner farm my-org/app, my-org/lib -Organization my-org -RunnerGroup 3 -Template xcode-27 -Label self-hosted, macOS, xcode -TokenVariable GH_TOKEN

    Adds a runner for two repositories of an organization, in the organization's runner group
    3, for jobs whose runs-on names the three labels.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.Runner.
    .LINK
    Get-VMacRunner
    .LINK
    Set-VMacRunner
    .LINK
    Test-VMacRunner
    .LINK
    Install-VMacRunner
    #>
    [CmdletBinding(DefaultParameterSetName = 'Template', SupportsShouldProcess)]
    [OutputType('vMacM.Runner')]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Name,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Repo')]
        [string[]]$Repository,

        [Parameter(Mandatory, ParameterSetName = 'Template')]
        [string]$Template,

        [Parameter(Mandatory, ParameterSetName = 'VM')]
        [Alias('VM')]
        [string]$VMName,

        [Alias('Org')]
        [string]$Organization,

        [Alias('Labels')]
        [string[]]$Label,

        [ValidateRange(1, 64)]
        [int]$Max,

        [string]$User,

        [int]$Cpus,

        [int]$MemoryMB,

        [ValidateRange(0, 16)]
        [int]$Standby,

        [ValidateSet('Pause', 'Stop')]
        [string]$Idle,

        [ValidateRange(30, 86400)]
        [int]$IdleSeconds,

        [ValidateRange(5, 3600)]
        [int]$PollSeconds,

        [string]$RunnerFolder,

        [ValidateRange(1, 2147483647)]
        [int]$RunnerGroup,

        [string]$ApiUrl,

        [string]$TokenVariable,

        [securestring]$Token,

        [switch]$PassThru
    )
    $secret = Get-VMacTokenBytes -Cmdlet $PSCmdlet -Bound $PSBoundParameters -Required
    $runner = Get-VMacRunnerOptions $PSBoundParameters
    if (-not $PSCmdlet.ShouldProcess($Name, "Add a runner for the jobs of $($Repository -join ', ')")) { return }
    $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('runner', 'add', $Name) + $runner.Options) -InputBytes $secret `
        -Activity "Adding the runner $Name" -Target $Name
    if ($PassThru) {
        Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('runner', 'list', '-j') | ForEach-Object { ConvertTo-VMacRunner $_ } |
            Where-Object { $_.Name -eq $Name }
    }
}

function Set-VMacRunner {
    <#
    .SYNOPSIS
    Changes a runner.
    .DESCRIPTION
    Changes one or more settings of a runner: its repositories, its labels, the template or VM
    it runs in, its limits, or its token. -Enabled $false has it rest: it watches no queue
    until -Enabled $true. vMac-M's service takes a change within seconds.

    A new token comes from an environment variable (-TokenVariable) or as a secure string
    (-Token), which the tool reads from its input: it never stands on a command line.
    .PARAMETER Name
    The runner's name.
    .PARAMETER Repository
    The repositories whose jobs it takes, each as OWNER/REPO, in place of those it had.
    .PARAMETER Organization
    Registers the runners with an organization, for the repositories named; empty for none.
    .PARAMETER Template
    The template each job's VM is a clone of.
    .PARAMETER VMName
    With -Mode Persistent: the VM that holds a runner you registered.
    .PARAMETER Mode
    Ephemeral: a new VM for each job, a clone of -Template. Persistent: one VM, that of
    -VMName, which rests between jobs.
    .PARAMETER Label
    The runner's labels, which a workflow's runs-on names, as a list, in place of those it had.
    .PARAMETER Max
    How many job VMs run at once.
    .PARAMETER User
    The macOS user the runner runs as.
    .PARAMETER Cpus
    Processors for each job's VM.
    .PARAMETER MemoryMB
    Memory for each job's VM in MB.
    .PARAMETER Standby
    How many VMs stand by, started and paused, for the next jobs.
    .PARAMETER Idle
    With -Mode Persistent: what the VM does once no job is left: Pause or Stop.
    .PARAMETER IdleSeconds
    Seconds without a job before a runner's VM goes, or a VM that rests between jobs rests.
    .PARAMETER PollSeconds
    Seconds between looks at the queue.
    .PARAMETER RunnerFolder
    Where GitHub's runner lies in the template's macOS, counted from the home folder of the
    user, such as actions-runner.
    .PARAMETER RunnerGroup
    With -Organization: the ID of the runner group the runners join; 1 is the default group.
    .PARAMETER ApiUrl
    GitHub's API, for GitHub Enterprise Server: https://HOST/api/v3.
    .PARAMETER Enabled
    Whether the runner works: $true or $false.
    .PARAMETER TokenVariable
    The name of the environment variable that holds a new access token.
    .PARAMETER Token
    A new access token as a secure string, as Read-Host -AsSecureString returns one.
    .PARAMETER PassThru
    Returns the runner with its new settings.
    .EXAMPLE
    Set-VMacRunner ios -Max 4 -Standby 1

    Lets the runner ios run four job VMs at once, and keeps one VM that stands by.
    .EXAMPLE
    Get-VMacRunner | Set-VMacRunner -Enabled $false -PassThru

    Has every runner rest, and lists them.
    .EXAMPLE
    Set-VMacRunner ios -TokenVariable GH_TOKEN

    Saves a new token for the runner, from the environment variable GH_TOKEN.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.Runner.
    .LINK
    Get-VMacRunner
    .LINK
    Add-VMacRunner
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.Runner')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [string[]]$Name,

        [Alias('Repo')]
        [string[]]$Repository,

        [Alias('Org')]
        [AllowEmptyString()]
        [string]$Organization,

        [string]$Template,

        [Alias('VM')]
        [string]$VMName,

        [ValidateSet('Ephemeral', 'Persistent')]
        [string]$Mode,

        [Alias('Labels')]
        [string[]]$Label,

        [ValidateRange(1, 64)]
        [int]$Max,

        [string]$User,

        [int]$Cpus,

        [int]$MemoryMB,

        [ValidateRange(0, 16)]
        [int]$Standby,

        [ValidateSet('Pause', 'Stop')]
        [string]$Idle,

        [ValidateRange(30, 86400)]
        [int]$IdleSeconds,

        [ValidateRange(5, 3600)]
        [int]$PollSeconds,

        [string]$RunnerFolder,

        [ValidateRange(1, 2147483647)]
        [int]$RunnerGroup,

        [string]$ApiUrl,

        [bool]$Enabled,

        [string]$TokenVariable,

        [securestring]$Token,

        [switch]$PassThru
    )
    begin {
        $secret = Get-VMacTokenBytes -Cmdlet $PSCmdlet -Bound $PSBoundParameters
        $runner = Get-VMacRunnerOptions $PSBoundParameters
        if ($runner.Options.Count -eq 0) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Give a setting to change, such as -Max 2. Get-Help Set-VMacRunner lists them.' `
                        -ErrorId 'VMacNoSetting' -Category InvalidArgument -Target $null))
        }
    }
    process {
        foreach ($one in $Name) {
            if (-not $PSCmdlet.ShouldProcess($one, 'Change ' + ($runner.Changed -join ', '))) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments (@('runner', 'set', $one) + $runner.Options) -InputBytes $secret `
                -Activity "Changing the runner $one" -Target $one
            if ($PassThru) {
                Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('runner', 'list', '-j') | ForEach-Object { ConvertTo-VMacRunner $_ } |
                    Where-Object { $_.Name -eq $one }
            }
        }
    }
}

function Remove-VMacRunner {
    <#
    .SYNOPSIS
    Removes a runner.
    .DESCRIPTION
    Takes a runner away: it watches no queue any longer, and its token is gone from this PC.
    Job VMs of it that still run finish their jobs. Its template or VM stays.
    .PARAMETER Name
    The runner's name.
    .EXAMPLE
    Remove-VMacRunner ios

    Removes the runner ios.
    .EXAMPLE
    Get-VMacRunner | Where-Object { -not $_.Enabled } | Remove-VMacRunner -WhatIf

    Shows which runners that rest would go, and removes none.
    .LINK
    Get-VMacRunner
    .LINK
    Add-VMacRunner
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [string[]]$Name
    )
    process {
        foreach ($one in $Name) {
            if (-not $PSCmdlet.ShouldProcess($one, 'Remove the runner and its token')) { continue }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('runner', 'remove', $one) -Activity "Removing the runner $one" -Target $one
        }
    }
}

function Test-VMacRunner {
    <#
    .SYNOPSIS
    Checks a runner: asks GitHub once, and looks at its template or VM.
    .DESCRIPTION
    Asks GitHub once with the runner's token, for each of its repositories, and looks whether
    its template or VM is there. It returns one object for each runner: State is ok or
    problem, and Text says what the check found: the jobs that wait for the runner's labels,
    or what GitHub answered and what is missing. The check changes nothing.

    A problem is an answer of the check, not an error of the cmdlet. A runner that is not
    there is an error.
    .PARAMETER Name
    The runner's name; every runner without it.
    .EXAMPLE
    Test-VMacRunner ios

    Checks the runner ios.
    .EXAMPLE
    $problems = Test-VMacRunner | Where-Object State -eq problem
    if ($problems) { $problems | Format-List Name, Text; exit 1 }

    Ends a script with 1, and with what is wrong, where a runner has a problem.
    .OUTPUTS
    vMacM.RunnerCheck
    .LINK
    Get-VMacRunner
    .LINK
    Set-VMacRunner
    #>
    [CmdletBinding()]
    [OutputType('vMacM.RunnerCheck')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [string[]]$Name
    )
    process {
        $names = @($Name | Where-Object { $_ })
        if ($names.Count -eq 0) {
            $names = @(Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('runner', 'list', '-j') | ForEach-Object { Get-Text $_ 'name' })
        }
        foreach ($one in $names) {
            $arguments = @('runner', 'check', $one)
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments -NoThrow -Target $one
            $found = @($result.Output | Where-Object { $_.Trim() })
            $state = 'ok'
            if ($result.ExitCode -ne 0) {
                $message = Get-VMacFailureMessage -Tool 'vmacmsrvctl' -Arguments $arguments -ExitCode $result.ExitCode -ErrorLines $result.ErrorOutput -OutputLines $result.Output
                $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
                # The tool ends with 1 where GitHub does not answer, the token is not right or the
                # template is gone: that is the check's answer. Anything else is a failure.
                if ($result.ExitCode -ne 1 -or $failure.ErrorId -eq 'VMacRunnerNotFound') {
                    $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                                -Target $one -Tool 'vmacmsrvctl' -Arguments $arguments -ExitCode $result.ExitCode))
                }
                $state = 'problem'
                $found += $message
            }
            else {
                foreach ($line in $result.ErrorOutput) {
                    if ($line.Trim()) { Write-Warning $line }
                }
            }
            [pscustomobject]@{
                PSTypeName = 'vMacM.RunnerCheck'
                Name       = $one
                State      = $state
                Text       = $found -join [Environment]::NewLine
            }
        }
    }
}

function New-VMacGitLabRunnerConfig {
    <#
    .SYNOPSIS
    Writes the settings with which GitLab Runner gives each job a VM of vMac-M.
    .DESCRIPTION
    GitLab Runner starts the VMs itself, through its custom executor. This cmdlet returns the
    lines for the [[runners]] section that "gitlab-runner register" wrote in GitLab Runner's
    config.toml, in place of its executor line. From then on GitLab Runner calls vmacmctl for
    each job: a clone of the template for the job, each of the job's scripts in macOS, and the
    clone's end. It changes nothing itself.

    The template needs GitLab Runner in macOS too: Install-VMacRunner puts it there, as does a
    vmacfile's "runner".
    .PARAMETER Template
    The template the job VMs are clones of: the name of its folder, or the name Windows shows
    of it. A job chooses another with the variable VMACM_TEMPLATE in .gitlab-ci.yml.
    .PARAMETER User
    The macOS user the jobs run as; without it, the one the template signs in by itself.
    .PARAMETER Cpus
    Processors for each job's VM; the template's without it.
    .PARAMETER MemoryMB
    Memory for each job's VM in MB; the template's without it.
    .PARAMETER Standby
    A job takes a VM that stands by for the template, where one does.
    .EXAMPLE
    New-VMacGitLabRunnerConfig xcode-27

    Returns the lines for GitLab Runner's config.toml.
    .EXAMPLE
    New-VMacGitLabRunnerConfig xcode-27 -User ci -MemoryMB 8192 -Standby | Set-Content vmac-runner.toml

    Writes the lines for jobs that run as the user ci in VMs of 8 GB, and take a VM that
    stands by, into a file.
    .OUTPUTS
    System.String: the lines of the settings.
    .LINK
    Install-VMacRunner
    .LINK
    New-VMacStandby
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Template,

        [string]$User,

        [int]$Cpus,

        [int]$MemoryMB,

        [switch]$Standby
    )
    $arguments = New-Object System.Collections.Generic.List[string]
    $arguments.AddRange([string[]]@('runner', 'gitlab-config', '--template', $Template))
    if ($User) { Add-VMacOption $arguments '--user' $User }
    if ($PSBoundParameters.ContainsKey('Cpus')) { Add-VMacOption $arguments '--cpus' "$Cpus" }
    if ($PSBoundParameters.ContainsKey('MemoryMB')) { Add-VMacOption $arguments '--memsize' "$MemoryMB" }
    # The tool's option is the runners' number of VMs that stand by: any number above 0 says "take one".
    if ($Standby) { Add-VMacOption $arguments '--standby' '1' }
    $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments.ToArray() -Target $Template
    $result.Output
}

function Get-VMacApi {
    <#
    .SYNOPSIS
    Shows the state of the control plane, vMac-M's HTTP API.
    .DESCRIPTION
    The control plane is an HTTP API for programs that make VMs, run jobs and read logs: build
    farms, the plugins of CI servers, scripts. This cmdlet returns one object: whether the
    control plane is on, whether it answers now, its named pipe, the address and TCP port it
    listens on with the URL of both, and how many jobs it runs at once.

    It answers while vMac-M's Windows service runs, or "vmacmsrvctl api run" in a terminal.
    .EXAMPLE
    Get-VMacApi

    Shows the control plane's state.
    .EXAMPLE
    if (-not (Get-VMacApi).Answers) { Write-Warning 'The control plane does not answer.' }

    Warns where the control plane is off, or nothing hosts it.
    .OUTPUTS
    vMacM.Api
    .LINK
    Enable-VMacApi
    .LINK
    Invoke-VMacApi
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Api')]
    param()
    Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('api', 'status', '-j') | ForEach-Object { ConvertTo-VMacApi $_ }
}

function Enable-VMacApi {
    <#
    .SYNOPSIS
    Turns the control plane on.
    .DESCRIPTION
    Turns vMac-M's HTTP API on. It answers on a named pipe, which Windows lets administrators
    and the account that turned it on open, with no token; and on a TCP port of this PC, where
    every request brings the token as "Authorization: Bearer TOKEN". Get-VMacApiToken returns
    the token.

    vMac-M's Windows service hosts the control plane and takes the change within seconds;
    without the service, "vmacmsrvctl api run" hosts it in a terminal.

    -Address lets other computers reach the port. It carries plain HTTP: keep it to a network
    you trust, or put a TLS proxy before it.
    .PARAMETER Port
    The TCP port: 7310 unless you say otherwise; 0 for the pipe alone.
    .PARAMETER Address
    The address the port listens on: 127.0.0.1, this PC alone, unless you say otherwise.
    .PARAMETER MaxJobs
    How many jobs run at once: 2 unless you say otherwise. More wait their turn.
    .PARAMETER PassThru
    Returns the control plane's state, as Get-VMacApi does.
    .EXAMPLE
    Enable-VMacApi

    Turns the control plane on, with its pipe and the port 7310 of this PC.
    .EXAMPLE
    Enable-VMacApi -Port 0 -MaxJobs 4 -PassThru

    Turns it on with the pipe alone and four jobs at once, and shows its state.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.Api.
    .LINK
    Disable-VMacApi
    .LINK
    Get-VMacApiToken
    .LINK
    Invoke-VMacApi
    #>
    [CmdletBinding(SupportsShouldProcess, PositionalBinding = $false)]
    [OutputType('vMacM.Api')]
    param(
        [ValidateRange(0, 65535)]
        [int]$Port,

        [string]$Address,

        [ValidateRange(1, 64)]
        [int]$MaxJobs,

        [switch]$PassThru
    )
    $arguments = New-Object System.Collections.Generic.List[string]
    $arguments.AddRange([string[]]@('api', 'enable'))
    if ($PSBoundParameters.ContainsKey('Port')) { Add-VMacOption $arguments '--port' "$Port" }
    if ($Address) { Add-VMacOption $arguments '--address' $Address }
    if ($PSBoundParameters.ContainsKey('MaxJobs')) { Add-VMacOption $arguments '--max-jobs' "$MaxJobs" }
    if (-not $PSCmdlet.ShouldProcess('vMac-M on this PC', 'Turn the control plane on')) { return }
    $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments.ToArray() -Activity 'Turning the control plane on'
    if ($PassThru) {
        Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('api', 'status', '-j') | ForEach-Object { ConvertTo-VMacApi $_ }
    }
}

function Disable-VMacApi {
    <#
    .SYNOPSIS
    Turns the control plane off.
    .DESCRIPTION
    Turns vMac-M's HTTP API off: it answers no longer, on its pipe or its port. Its token and
    its settings stay for the next Enable-VMacApi.
    .PARAMETER PassThru
    Returns the control plane's state, as Get-VMacApi does.
    .EXAMPLE
    Disable-VMacApi

    Turns the control plane off.
    .EXAMPLE
    Disable-VMacApi -PassThru

    Turns it off, and shows its state.
    .OUTPUTS
    Nothing, or with -PassThru a vMacM.Api.
    .LINK
    Enable-VMacApi
    .LINK
    Get-VMacApi
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.Api')]
    param(
        [switch]$PassThru
    )
    if (-not $PSCmdlet.ShouldProcess('vMac-M on this PC', 'Turn the control plane off')) { return }
    $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('api', 'disable') -Activity 'Turning the control plane off'
    if ($PassThru) {
        Get-VMacJson -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('api', 'status', '-j') | ForEach-Object { ConvertTo-VMacApi $_ }
    }
}

function Get-VMacApiToken {
    <#
    .SYNOPSIS
    Returns the token of the control plane.
    .DESCRIPTION
    Returns the token that a request to the control plane's TCP port brings as "Authorization:
    Bearer TOKEN". Requests through its pipe, as Invoke-VMacApi sends them, need none. Where
    the control plane has no token yet, one is made. New-VMacApiToken makes another.

    The token lets a program make and delete VMs and run jobs: keep it as a secret.
    .EXAMPLE
    Get-VMacApiToken

    Returns the token.
    .EXAMPLE
    $head = @{ Authorization = "Bearer $(Get-VMacApiToken)" }
    Invoke-RestMethod "$((Get-VMacApi).Url)/v1/vms" -Headers $head

    Lists the VMs through the control plane's TCP port.
    .OUTPUTS
    System.String: the token.
    .LINK
    New-VMacApiToken
    .LINK
    Get-VMacApi
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('api', 'token')
    $result.Output | Where-Object { $_.Trim() } | Select-Object -Last 1
}

function New-VMacApiToken {
    <#
    .SYNOPSIS
    Makes a new token for the control plane.
    .DESCRIPTION
    Makes a new token for requests to the control plane's TCP port, and returns it. The old
    token stops working: every program that used it needs the new one. PowerShell asks first;
    -Confirm:$false answers for a script.
    .EXAMPLE
    New-VMacApiToken

    Asks, then makes a new token and returns it.
    .EXAMPLE
    $token = New-VMacApiToken -Confirm:$false

    Makes a new token without a question, and keeps it in a variable.
    .OUTPUTS
    System.String: the new token.
    .LINK
    Get-VMacApiToken
    .LINK
    Enable-VMacApi
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    [OutputType([string])]
    param()
    if (-not $PSCmdlet.ShouldProcess('the control plane', 'Make a new token; the old one stops working')) { return }
    $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments @('api', 'token', '--new')
    $result.Output | Where-Object { $_.Trim() } | Select-Object -Last 1
}

function Invoke-VMacApi {
    <#
    .SYNOPSIS
    Sends a request to the control plane, vMac-M's HTTP API.
    .DESCRIPTION
    Sends a request to the control plane through its named pipe, which needs no token, and
    returns the answer. An answer in JSON becomes objects: one for an answer of one line, and
    one for each line of an answer that comes in lines, as a command's output does. Any other
    answer, such as a log, comes as lines of text, as they are written: a log with ?follow=1
    stays open until its job has ended, Ctrl+C, or a later command of the pipeline has all it
    wants. -Raw returns every answer as text.

    Paths begin with /v1: /v1/info, /v1/vms, /v1/templates, /v1/jobs, /v1/builds,
    /v1/runners and /v1/log. A request that the control plane refuses is an error with the
    control plane's own message.

    A body goes to the tool in a file of its own that is deleted again, not on the tool's
    command line: it may hold secrets, as a job's variables and certificates.

    A request that changes something takes -WhatIf and -Confirm. PowerShell asks before a
    Delete, which deletes a VM or stops a job; -Confirm:$false answers for a script.
    .PARAMETER Path
    The path of the request, with its query where it has one: /v1/jobs/ID/log?follow=1.
    .PARAMETER Method
    Get, Post or Delete. Without it: Post where a body goes with the request, else Get.
    .PARAMETER Body
    What to send: a hashtable or an object, which becomes JSON, or a text of JSON.
    .PARAMETER BodyFile
    A file with the JSON to send.
    .PARAMETER Raw
    Returns the answer as lines of text, as they come, also where it is JSON.
    .EXAMPLE
    (Invoke-VMacApi /v1/vms).vms | Format-Table name, state, cpus, memoryMB

    Lists the VMs as the control plane knows them.
    .EXAMPLE
    $job = Invoke-VMacApi /v1/jobs -Body @{ template = 'xcode-27'; script = "xcodebuild -version`nsw_vers"; artifacts = @('build/*.log'); out = 'C:\ci\out' }
    Invoke-VMacApi "/v1/jobs/$($job.id)/log?follow=1"
    (Invoke-VMacApi "/v1/jobs/$($job.id)").result

    Runs a job, shows its log as it is written, and returns its result.
    .EXAMPLE
    Invoke-VMacApi /v1/vms/test-1 -Method Delete -Confirm:$false

    Deletes the VM test-1 without a question.
    .OUTPUTS
    Objects of the answer's JSON, or lines of text.
    .LINK
    Get-VMacApi
    .LINK
    Enable-VMacApi
    .LINK
    Invoke-VMacJob
    #>
    [CmdletBinding(DefaultParameterSetName = 'Body', SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Path,

        [ValidateSet('Get', 'Post', 'Delete')]
        [string]$Method,

        [Parameter(ParameterSetName = 'Body')]
        [object]$Body,

        [Parameter(Mandatory, ParameterSetName = 'BodyFile')]
        [string]$BodyFile,

        [switch]$Raw
    )
    begin {
        # A Delete takes a VM or a job away: PowerShell asks before it, as it asks for a cmdlet
        # of high impact, which this one otherwise is not.
        if ($Method -eq 'Delete' -and $ConfirmPreference -eq 'High') { $ConfirmPreference = 'Medium' }
    }
    process {
        $json = $null
        if ($PSBoundParameters.ContainsKey('Body') -and $null -ne $Body) {
            $json = if ($Body -is [string]) { $Body } else { ConvertTo-Json -InputObject $Body -Depth 20 -Compress }
        }
        $verb = if ($Method) { $Method.ToUpperInvariant() } elseif ($null -ne $json -or $BodyFile) { 'POST' } else { 'GET' }
        # A Get reads, and runs with -WhatIf too.
        if ($verb -ne 'GET' -and -not $PSCmdlet.ShouldProcess('the control plane', "$verb $Path")) { return }
        $arguments = New-Object System.Collections.Generic.List[string]
        $arguments.AddRange([string[]]@('api', 'request', $verb, $Path))
        $api = @{
            Raw  = [bool]$Raw
            # Whether the answer is JSON: its first line says.
            Json = $null
            # Lines that say what is wrong with the request: the error's message where the tool ends with 1.
            Held = New-Object System.Collections.Generic.List[string]
            # The last line that went on, for the message of a failure that says nothing else.
            Last = $null
        }
        $file = $null
        try {
            if ($null -ne $json) {
                $file = Join-Path ([System.IO.Path]::GetTempPath()) ('vMacM-api-' + [guid]::NewGuid().ToString('n') + '.json')
                [System.IO.File]::WriteAllText($file, $json, $script:VMacUtf8)
                Add-VMacOption $arguments '--body-file' $file
            }
            elseif ($BodyFile) {
                Add-VMacOption $arguments '--body-file' (Resolve-VMacPath $PSCmdlet $BodyFile)
            }
            # The lines go on as they come. A stop of the pipeline ends the tool at once: it has
            # nothing to end in macOS.
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Tool vmacmsrvctl -Arguments $arguments.ToArray() -NoThrow -Target $Path -StopWaitMilliseconds 300 -OnOutput {
                param($text)
                if ($text.StartsWith('{"error":')) {
                    $api.Held.Add($text)
                    return
                }
                $api.Last = $text
                if (-not $api.Raw -and ($null -eq $api.Json -or $api.Json)) {
                    $items = $null
                    if ($script:VMacJsonLine.IsMatch($text)) {
                        try { $items = @(ConvertFrom-VMacJsonText $text) } catch { $items = $null }
                    }
                    if ($null -eq $api.Json) { $api.Json = $null -ne $items }
                    if ($null -ne $items) {
                        foreach ($item in $items) { $Cmdlet.WriteObject($item) }
                        return
                    }
                }
                $Cmdlet.WriteObject($text)
            }
        }
        finally {
            if ($file -and [System.IO.File]::Exists($file)) { [System.IO.File]::Delete($file) }
        }
        if ($result.ExitCode -ne 0) {
            # The tool's own words where it reached no control plane; else what the control plane answered.
            $message = $null
            if (@($result.ErrorOutput | Where-Object { $_.Trim() }).Count -eq 0 -and $api.Held.Count -gt 0) {
                try { $message = Get-Text (@(ConvertFrom-VMacJsonText $api.Held[$api.Held.Count - 1])[0]) 'error' } catch { $message = $null }
            }
            if (-not $message) {
                $message = Get-VMacFailureMessage -Tool 'vmacmsrvctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode `
                    -ErrorLines $result.ErrorOutput -OutputLines (@($api.Last) + $api.Held.ToArray())
            }
            $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                        -Target $Path -Tool 'vmacmsrvctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode))
        }
        # A line with "error" alone in an answer that succeeded is a part of it, as the last line
        # of a command's output where the VM went off.
        foreach ($text in $api.Held) {
            $items = $null
            if (-not $Raw) {
                try { $items = @(ConvertFrom-VMacJsonText $text) } catch { $items = $null }
            }
            if ($null -ne $items) { $items } else { $text }
        }
        foreach ($line in $result.ErrorOutput) {
            if ($line.Trim()) { Write-Warning $line }
        }
    }
}

# ==================================================================================================
# The cmdlets for Xcode projects, workspaces and Swift packages of Windows: build, test, run,
# clean and archive them in a VM's Xcode, and what belongs to that. They need vMac-M's
# developer tools: Set-VMacHost -DeveloperTools $true.
# ==================================================================================================

function Invoke-VMacBuild {
    <#
    .SYNOPSIS
    Builds an Xcode project, workspace or Swift package in a VM's Xcode.
    .DESCRIPTION
    Builds a project of Windows in macOS and returns one object: Succeeded, the Errors and
    Warnings with the files of Windows they are about, the time it took, and every line. The
    lines also go to the console as they come, unless -Quiet.

    A build that fails is no error of the cmdlet: Succeeded says so. An error ends the cmdlet
    where the build cannot begin, as with a project that is not there.

    Before the build, a copy of the project's folder on the Mac's disk is brought up to date,
    and Xcode works on that copy. A VM that is off starts with no window. The cmdlet needs
    vMac-M's developer tools: Set-VMacHost -DeveloperTools $true.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER Scheme
    The scheme, or a package's product; the first scheme without it.
    .PARAMETER Configuration
    Debug or Release; Debug without it.
    .PARAMETER Destination
    Where it is built for: mac, simulator:NAME-OR-ID, device:ID or generic:PLATFORM such as
    generic:iOS; mac without it. Get-VMacDestination lists them.
    .PARAMETER VM
    The VM whose Xcode builds. Without it: the VM of the environment variable VMACM_VM, the
    default VM of Visual Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER Xcode
    The Xcode in macOS, by its path or version; the newest without it.
    .PARAMETER XcodeArgument
    More arguments for xcodebuild or swift.
    .PARAMETER SyncRoot
    The folder whose copy macOS builds from, where the project uses files next to its own folder.
    .PARAMETER SyncExclude
    Files the copy leaves out, as patterns: name/ for folders, * and **.
    .PARAMETER Window
    Starts a VM that is off with its window.
    .PARAMETER Detailed
    Every line the tools print, not the short form.
    .PARAMETER LogPath
    A file for the tools' whole output.
    .PARAMETER KeychainCertificate
    Signing certificates for this build alone: each a .p12 file of Windows, the name of an
    environment variable that holds the file in Base64, or auto for VMACM_CERTIFICATE. They go
    into a keychain that vMac-M makes in macOS for the build and deletes after it.
    .PARAMETER KeychainCertificatePasswordVariable
    The name of the environment variable with the certificates' password, never the password
    itself. Without it: NAME_PASSWORD after a certificate's variable, else P12_PASSWORD.
    .PARAMETER ProvisioningProfile
    Provisioning profiles for this build alone: each a file of Windows, or the name of an
    environment variable that holds it in Base64.
    .PARAMETER Quiet
    Passes no lines on to the console.
    .EXAMPLE
    Invoke-VMacBuild C:\Projects\App

    Builds the project in that folder for the Mac, in Debug.
    .EXAMPLE
    $build = Invoke-VMacBuild .\App.xcodeproj -Scheme App -Configuration Release -Destination generic:iOS -Quiet
    if (-not $build.Succeeded) { $build.Errors | Format-Table File, Line, Message; exit 1 }

    Builds for iOS without lines on the console, and shows the errors where it failed.
    .EXAMPLE
    Get-VMacScheme .\App.xcworkspace | Invoke-VMacBuild | Where-Object { -not $_.Succeeded }

    Builds every scheme of a workspace and returns the builds that failed.
    .EXAMPLE
    Invoke-VMacBuild .\App.xcodeproj -Configuration Release -Destination generic:iOS -KeychainCertificate C:\ci\dist.p12 -KeychainCertificatePasswordVariable DIST_PASSWORD -ProvisioningProfile C:\ci\App.mobileprovision

    Builds for iOS and signs with a certificate file, whose password the environment variable
    DIST_PASSWORD holds, and a provisioning profile.
    .OUTPUTS
    vMacM.BuildResult
    .LINK
    Test-VMacProject
    .LINK
    Start-VMacProject
    .LINK
    Clear-VMacBuild
    #>
    [CmdletBinding()]
    [OutputType('vMacM.BuildResult')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Parameter(ValueFromPipelineByPropertyName)]
        [string]$Scheme,

        [string]$Configuration,

        [string]$Destination,

        [Alias('VMName')]
        [string]$VM,

        [string]$Xcode,

        [string[]]$XcodeArgument,

        [string]$SyncRoot,

        [string[]]$SyncExclude,

        [switch]$Window,

        [switch]$Detailed,

        [Alias('Log')]
        [string]$LogPath,

        [Alias('KeychainCert')]
        [string[]]$KeychainCertificate,

        [string]$KeychainCertificatePasswordVariable,

        [string[]]$ProvisioningProfile,

        [switch]$Quiet
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-build' -Project $Project -Bound $PSBoundParameters
        $arguments.Add('--msbuild')
        $run = Invoke-VMacXcode -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Building $(Split-Path -Path $arguments[1] -Leaf)" -Quiet $Quiet
        [pscustomobject]@{
            PSTypeName = 'vMacM.BuildResult'
            Succeeded  = $run.ExitCode -eq 0
            Errors     = $run.Errors
            Warnings   = $run.Warnings
            Duration   = $run.Duration
            Project    = $arguments[1]
            Scheme     = $Scheme
            ExitCode   = $run.ExitCode
            Output     = $run.Lines
        }
    }
}

function Test-VMacProject {
    <#
    .SYNOPSIS
    Builds and tests an Xcode project, workspace or Swift package in a VM's Xcode.
    .DESCRIPTION
    Builds a project of Windows in macOS, runs its tests, and returns each test's result as an
    object: its Outcome (passed, failed, skipped or expected-failure), its ID, the seconds it
    took and its messages. A message of a failure starts with the file of Windows and the line
    where the tools know them. The lines of the build and the tests go to the console as they
    come, unless -Quiet.

    A test that fails is no error of the cmdlet: its Outcome says so. An error ends the cmdlet
    where the tests cannot run, as with a build that fails.

    -Only runs single tests. Tests that come down the pipeline from Get-VMacTest run in one go.

    -JUnit writes a JUnit XML report, the form CI servers read, and -ResultBundle brings
    Xcode's result bundle (.xcresult) to a folder of Windows. Both come about while the tests
    run, so a build's page shows results during the run.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER Only
    Only these tests: Target/Suite/test for Xcode projects, Module.Suite/test for packages, as
    Get-VMacTest shows them in Id.
    .PARAMETER Scheme
    The scheme, or a package's product; the first scheme without it.
    .PARAMETER Configuration
    Debug or Release; Debug without it.
    .PARAMETER Destination
    Where the tests run: mac, simulator:NAME-OR-ID or device:ID; mac without it.
    Get-VMacDestination lists them.
    .PARAMETER VM
    The VM whose Xcode tests. Without it: the VM of the environment variable VMACM_VM, the
    default VM of Visual Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER Xcode
    The Xcode in macOS, by its path or version; the newest without it.
    .PARAMETER XcodeArgument
    More arguments for xcodebuild or swift.
    .PARAMETER SyncRoot
    The folder whose copy macOS builds from, where the project uses files next to its own folder.
    .PARAMETER SyncExclude
    Files the copy leaves out, as patterns: name/ for folders, * and **.
    .PARAMETER Window
    Starts a VM that is off with its window.
    .PARAMETER Detailed
    Every line the tools print, not the short form.
    .PARAMETER LogPath
    A file for the tools' whole output.
    .PARAMETER JUnit
    A file for a JUnit XML report. It is written anew after each test that ends, and at the
    end it holds what Xcode's result bundle says, with each failure's message. It goes with
    one project.
    .PARAMETER ResultBundle
    A folder of Windows for Xcode's result bundle (.xcresult), whose files come there while
    the tests run. A Swift package tested on the Mac writes none.
    .PARAMETER TestDiagnostics
    Lets Xcode collect the diagnostics of the simulated or real device after a test that
    failed, into the result bundle. That takes ten minutes and more on an emulated processor,
    so vMac-M leaves it out without this switch.
    .PARAMETER KeychainCertificate
    Signing certificates for this run alone: each a .p12 file of Windows, the name of an
    environment variable that holds the file in Base64, or auto for VMACM_CERTIFICATE. They go
    into a keychain that vMac-M makes in macOS for the run and deletes after it.
    .PARAMETER KeychainCertificatePasswordVariable
    The name of the environment variable with the certificates' password, never the password
    itself. Without it: NAME_PASSWORD after a certificate's variable, else P12_PASSWORD.
    .PARAMETER ProvisioningProfile
    Provisioning profiles for this run alone: each a file of Windows, or the name of an
    environment variable that holds it in Base64.
    .PARAMETER Quiet
    Passes no lines on to the console.
    .EXAMPLE
    Test-VMacProject C:\Projects\App

    Runs every test of the project and lists the results.
    .EXAMPLE
    $failed = Test-VMacProject . -Destination 'simulator:iPhone 17' -Quiet | Where-Object Outcome -eq failed
    if ($failed) { $failed | Format-List Id, Messages; exit 1 }

    Runs the tests in a simulated iPhone and shows the ones that failed.
    .EXAMPLE
    Get-VMacTest . | Where-Object Suite -eq LoginTests | Test-VMacProject

    Runs the tests of one suite.
    .EXAMPLE
    Test-VMacProject . -Destination 'simulator:iPhone 17' -JUnit reports\junit.xml -ResultBundle reports -Quiet

    Runs the tests in a simulated iPhone, and writes a JUnit report and Xcode's result bundle
    into the folder reports while they run.
    .OUTPUTS
    vMacM.TestResult
    .LINK
    Get-VMacTest
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding()]
    [OutputType('vMacM.TestResult')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('Id')]
        [string[]]$Only,

        [string]$Scheme,

        [string]$Configuration,

        [string]$Destination,

        [Alias('VMName')]
        [string]$VM,

        [string]$Xcode,

        [string[]]$XcodeArgument,

        [string]$SyncRoot,

        [string[]]$SyncExclude,

        [switch]$Window,

        [switch]$Detailed,

        [Alias('Log')]
        [string]$LogPath,

        [string]$JUnit,

        [string]$ResultBundle,

        [switch]$TestDiagnostics,

        [Alias('KeychainCert')]
        [string[]]$KeychainCertificate,

        [string]$KeychainCertificatePasswordVariable,

        [string[]]$ProvisioningProfile,

        [switch]$Quiet
    )
    begin {
        # Tests from the pipeline are collected for each project and run in one go at the end.
        $wanted = [ordered]@{}
    }
    process {
        $folder = Resolve-VMacPath $PSCmdlet $Project
        if (-not $wanted.Contains($folder)) { $wanted[$folder] = New-Object System.Collections.Generic.List[string] }
        foreach ($test in @($Only)) {
            if ($test -and -not $wanted[$folder].Contains($test)) { $wanted[$folder].Add($test) }
        }
    }
    end {
        if ($JUnit -and $wanted.Count -gt 1) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message '-JUnit goes with one project: the reports of several would all become that file.' `
                        -ErrorId 'VMacOneOutFile' -Category InvalidArgument -Target $JUnit))
        }
        foreach ($folder in @($wanted.Keys)) {
            $file = Join-Path ([System.IO.Path]::GetTempPath()) ('vMacM-tests-' + [guid]::NewGuid().ToString('n') + '.json')
            try {
                $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-test' -Project $folder -Bound $PSBoundParameters
                foreach ($test in $wanted[$folder]) { Add-VMacOption $arguments '--only' $test }
                Add-VMacOption $arguments '--results' $file
                if ($JUnit) { Add-VMacOption $arguments '--junit' (Resolve-VMacPath $PSCmdlet $JUnit) }
                if ($ResultBundle) { Add-VMacOption $arguments '--result-bundle' (Resolve-VMacPath $PSCmdlet $ResultBundle) }
                if ($TestDiagnostics) { $arguments.Add('--test-diagnostics') }
                $arguments.Add('--msbuild')
                $run = Invoke-VMacXcode -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Testing $(Split-Path -Path $folder -Leaf)" -Quiet $Quiet
                $results = @()
                if ([System.IO.File]::Exists($file)) {
                    $text = [System.IO.File]::ReadAllText($file, $script:VMacUtf8)
                    $data = ConvertFrom-VMacJson -Cmdlet $PSCmdlet -Tool 'vmacmctl' -Arguments @('xcode-test') -Lines $text
                    $results = @(foreach ($item in (Get-FieldList $data 'Results')) { ConvertTo-VMacTestResult $item $folder })
                }
            }
            finally {
                if ([System.IO.File]::Exists($file)) { [System.IO.File]::Delete($file) }
            }
            if ($run.ExitCode -ne 0 -and $results.Count -eq 0) {
                $PSCmdlet.ThrowTerminatingError((New-VMacBuildError -Run $run -What 'The build for the tests' -Target $folder))
            }
            $results
            if ($run.ExitCode -ne 0 -and @($results | Where-Object { $_.Outcome -eq 'failed' }).Count -eq 0) {
                # No test failed, yet the run did: a crash, or a build step after the tests.
                $PSCmdlet.WriteError((New-VMacBuildError -Run $run -What 'The run of the tests' -Target $folder))
            }
        }
    }
}

function Start-VMacProject {
    <#
    .SYNOPSIS
    Builds a project and starts what it built.
    .DESCRIPTION
    Builds a project of Windows in macOS and starts its product: a command line program here in
    the console, with its input and output; a Mac app on macOS's screen; an iOS app in a
    simulated device or on a connected one. Ctrl+C ends it.

    What the program prints goes to the console, or down the pipeline where a script collects
    it; what comes down the pipeline goes to the program's input. The program's exit code is
    in $LASTEXITCODE. Where it is not 0, as after a build that failed, the cmdlet writes an
    error that does not end a script.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER ArgumentList
    The program's arguments.
    .PARAMETER NoBuild
    Starts what the last build made.
    .PARAMETER Environment
    Environment variables for the program, as a hashtable of names and values.
    .PARAMETER WorkingDirectory
    The folder of Windows a Mac program runs in; the project's folder without it.
    .PARAMETER Scheme
    The scheme, or a package's product; the first scheme without it.
    .PARAMETER Configuration
    Debug or Release; Debug without it.
    .PARAMETER Destination
    Where it runs: mac, simulator:NAME-OR-ID or device:ID; mac without it.
    Get-VMacDestination lists them.
    .PARAMETER VM
    The VM whose Xcode builds and runs it. Without it: the VM of the environment variable
    VMACM_VM, the default VM of Visual Studio's options, the only VM, the only running one, or
    the one named macos.
    .PARAMETER Xcode
    The Xcode in macOS, by its path or version; the newest without it.
    .PARAMETER XcodeArgument
    More arguments for xcodebuild or swift.
    .PARAMETER SyncRoot
    The folder whose copy macOS builds from, where the project uses files next to its own folder.
    .PARAMETER SyncExclude
    Files the copy leaves out, as patterns: name/ for folders, * and **.
    .PARAMETER Window
    Starts a VM that is off with its window.
    .PARAMETER Detailed
    Every line the tools print, not the short form.
    .PARAMETER LogPath
    A file for the tools' whole output.
    .PARAMETER InputObject
    What the program reads as its input: strings as lines of UTF-8, byte arrays as they are.
    .EXAMPLE
    Start-VMacProject C:\Projects\Tool -ArgumentList --count, 3

    Builds a command line program and runs it with two arguments.
    .EXAMPLE
    Start-VMacProject .\App.xcodeproj -Destination 'simulator:iPhone 17' -Environment @{ API_URL = 'http://localhost:8080' }

    Builds an iOS app and starts it in a simulated iPhone, with an environment variable.
    .EXAMPLE
    $lines = Get-Content input.txt | Start-VMacProject .\Filter -NoBuild

    Runs the program the last build made on a file of Windows, and keeps what it prints.
    .OUTPUTS
    The lines the build and the program print, where a script collects them.
    .LINK
    Invoke-VMacBuild
    .LINK
    Get-VMacDestination
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Alias('Args')]
        [string[]]$ArgumentList,

        [switch]$NoBuild,

        [System.Collections.IDictionary]$Environment,

        [string]$WorkingDirectory,

        [string]$Scheme,

        [string]$Configuration,

        [string]$Destination,

        [Alias('VMName')]
        [string]$VM,

        [string]$Xcode,

        [string[]]$XcodeArgument,

        [string]$SyncRoot,

        [string[]]$SyncExclude,

        [switch]$Window,

        [switch]$Detailed,

        [Alias('Log')]
        [string]$LogPath,

        [Parameter(ValueFromPipeline)]
        [object]$InputObject
    )
    begin {
        $incoming = New-Object System.IO.MemoryStream
        $piped = $false
    }
    process {
        if (-not $PSBoundParameters.ContainsKey('InputObject')) { return }
        $piped = $true
        if ($InputObject -is [byte[]]) {
            $incoming.Write($InputObject, 0, $InputObject.Length)
            return
        }
        foreach ($item in @($InputObject)) {
            if ($item -is [byte[]]) { $incoming.Write($item, 0, $item.Length) }
            elseif ($item -is [byte]) { $incoming.WriteByte($item) }
            else {
                $bytes = $script:VMacUtf8.GetBytes([string]$item + "`n")
                $incoming.Write($bytes, 0, $bytes.Length)
            }
        }
    }
    end {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-run' -Project $Project -Bound $PSBoundParameters
        if ($NoBuild) { $arguments.Add('--no-build') }
        if ($Environment) {
            foreach ($name in $Environment.Keys) { Add-VMacOption $arguments '--env' "$name=$($Environment[$name])" }
        }
        if ($WorkingDirectory) { Add-VMacOption $arguments '--cd' (Resolve-VMacPath $PSCmdlet $WorkingDirectory) }
        if ($null -ne $ArgumentList -and $ArgumentList.Length -gt 0) {
            # After "--" every word is the program's.
            $arguments.Add('--')
            $arguments.AddRange($ArgumentList)
        }
        $said = ''
        if ($piped -or $PSCmdlet.MyInvocation.ExpectingInput) {
            # With input from the pipeline nobody types: the module feeds the program and passes on its lines.
            $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -InputBytes $incoming.ToArray() -NoThrow `
                -Activity "Running $(Split-Path -Path $arguments[1] -Leaf)" -OnOutput { param($text) $Cmdlet.WriteObject($text) }
            $global:LASTEXITCODE = $result.ExitCode
            $notes = @($result.ErrorOutput | Where-Object { $_.Trim() })
            if ($result.ExitCode -eq 0) { foreach ($line in $notes) { Write-Warning $line } }
            else { $said = $notes -join [Environment]::NewLine }
        }
        else {
            Invoke-VMacConsoleTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -ReadAsUtf8
        }
        if ($LASTEXITCODE -ne 0) {
            $message = if ($said) { $said } else { "It ended with exit code $LASTEXITCODE`: the build failed, or the program returned that code. The lines above say which." }
            $PSCmdlet.WriteError((New-VMacError -Message $message -ErrorId 'VMacRunFailed' -Category InvalidResult -Target $arguments[1] `
                        -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $LASTEXITCODE))
        }
    }
}

function Clear-VMacBuild {
    <#
    .SYNOPSIS
    Cleans what builds of a project made.
    .DESCRIPTION
    Removes the build products and intermediate files of a project in macOS, so the next build
    builds everything anew. The project's sources stay. The lines go to the console as they
    come, unless -Quiet.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER Scheme
    The scheme, or a package's product; the first scheme without it.
    .PARAMETER Configuration
    Debug or Release; Debug without it.
    .PARAMETER Destination
    What it was built for: mac, simulator:NAME-OR-ID, device:ID or generic:PLATFORM; mac without it.
    .PARAMETER VM
    The VM whose Xcode cleans. Without it: the VM of the environment variable VMACM_VM, the
    default VM of Visual Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER Xcode
    The Xcode in macOS, by its path or version; the newest without it.
    .PARAMETER XcodeArgument
    More arguments for xcodebuild or swift.
    .PARAMETER SyncRoot
    The folder whose copy macOS builds from, where the project uses files next to its own folder.
    .PARAMETER SyncExclude
    Files the copy leaves out, as patterns: name/ for folders, * and **.
    .PARAMETER Window
    Starts a VM that is off with its window.
    .PARAMETER Detailed
    Every line the tools print, not the short form.
    .PARAMETER LogPath
    A file for the tools' whole output.
    .PARAMETER Quiet
    Passes no lines on to the console.
    .EXAMPLE
    Clear-VMacBuild C:\Projects\App

    Cleans the Debug build of the project.
    .EXAMPLE
    Clear-VMacBuild . -Configuration Release -Quiet; Invoke-VMacBuild . -Configuration Release

    Cleans the Release build and builds it anew.
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Parameter(ValueFromPipelineByPropertyName)]
        [string]$Scheme,

        [string]$Configuration,

        [string]$Destination,

        [Alias('VMName')]
        [string]$VM,

        [string]$Xcode,

        [string[]]$XcodeArgument,

        [string]$SyncRoot,

        [string[]]$SyncExclude,

        [switch]$Window,

        [switch]$Detailed,

        [Alias('Log')]
        [string]$LogPath,

        [switch]$Quiet
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-clean' -Project $Project -Bound $PSBoundParameters
        if (-not $PSCmdlet.ShouldProcess($arguments[1], 'Remove what builds made')) { return }
        $arguments.Add('--msbuild')
        $run = Invoke-VMacXcode -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Cleaning $(Split-Path -Path $arguments[1] -Leaf)" -Quiet $Quiet
        if ($run.ExitCode -ne 0) {
            $PSCmdlet.ThrowTerminatingError((New-VMacBuildError -Run $run -What 'Cleaning' -Target $arguments[1]))
        }
    }
}

function Export-VMacArchive {
    <#
    .SYNOPSIS
    Archives a project and exports what Xcode makes of it to Windows.
    .DESCRIPTION
    Archives a scheme in a VM's Xcode, in Release unless -Configuration says otherwise, and
    exports the result into a folder of Windows: an .ipa for iOS, the .app (zipped) or .pkg
    for the Mac. It returns the archive's path in macOS and the files of Windows. The lines go
    to the console as they come, unless -Quiet.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), or a folder with one of them; the
    current folder without it.
    .PARAMETER Scheme
    The scheme; the first one without it.
    .PARAMETER Configuration
    The configuration; Release without it.
    .PARAMETER Method
    How Xcode exports it: debugging (without -Method), release-testing, app-store-connect,
    enterprise, developer-id or mac-application.
    .PARAMETER OutputPath
    The folder of Windows the files go to; build\archive in the project's folder without it.
    .PARAMETER ExportOptions
    An export options file (.plist) of your own for Xcode.
    .PARAMETER VM
    The VM whose Xcode archives. Without it: the VM of the environment variable VMACM_VM, the
    default VM of Visual Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER Xcode
    The Xcode in macOS, by its path or version; the newest without it.
    .PARAMETER XcodeArgument
    More arguments for xcodebuild.
    .PARAMETER Detailed
    Every line the tools print, not the short form.
    .PARAMETER LogPath
    A file for the tools' whole output.
    .PARAMETER KeychainCertificate
    Signing certificates for this archive alone: each a .p12 file of Windows, the name of an
    environment variable that holds the file in Base64, or auto for VMACM_CERTIFICATE. They go
    into a keychain that vMac-M makes in macOS for the archive and deletes once it is exported.
    .PARAMETER KeychainCertificatePasswordVariable
    The name of the environment variable with the certificates' password, never the password
    itself. Without it: NAME_PASSWORD after a certificate's variable, else P12_PASSWORD.
    .PARAMETER ProvisioningProfile
    Provisioning profiles for this archive alone: each a file of Windows, or the name of an
    environment variable that holds it in Base64.
    .PARAMETER Quiet
    Passes no lines on to the console.
    .EXAMPLE
    Export-VMacArchive C:\Projects\App -Scheme App

    Archives the scheme App and exports an .ipa for debugging into C:\Projects\App\build\archive.
    .EXAMPLE
    (Export-VMacArchive . -Method app-store-connect -OutputPath D:\Release -Quiet).Files

    Exports for App Store Connect into another folder and returns the files alone.
    .EXAMPLE
    Export-VMacArchive .\App.xcodeproj -Scheme App -Method app-store-connect -KeychainCertificate BUILD_CERTIFICATE -ProvisioningProfile BUILD_PROFILE

    Signs the archive with the certificate and the provisioning profile that two environment
    variables hold in Base64, as CI systems keep secrets. The certificate's password is in
    BUILD_CERTIFICATE_PASSWORD.
    .OUTPUTS
    vMacM.ExportedArchive
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding()]
    [OutputType('vMacM.ExportedArchive')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Parameter(ValueFromPipelineByPropertyName)]
        [string]$Scheme,

        [string]$Configuration,

        [ValidateSet('debugging', 'release-testing', 'app-store-connect', 'enterprise', 'developer-id', 'mac-application')]
        [string]$Method,

        [Alias('Out')]
        [string]$OutputPath,

        [string]$ExportOptions,

        [Alias('VMName')]
        [string]$VM,

        [string]$Xcode,

        [string[]]$XcodeArgument,

        [switch]$Detailed,

        [Alias('Log')]
        [string]$LogPath,

        [Alias('KeychainCert')]
        [string[]]$KeychainCertificate,

        [string]$KeychainCertificatePasswordVariable,

        [string[]]$ProvisioningProfile,

        [switch]$Quiet
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-archive' -Project $Project -Bound $PSBoundParameters
        if ($Method) { Add-VMacOption $arguments '--method' $Method.ToLowerInvariant() }
        if ($OutputPath) { Add-VMacOption $arguments '--out' (Resolve-VMacPath $PSCmdlet $OutputPath) }
        if ($ExportOptions) { Add-VMacOption $arguments '--export-options' (Resolve-VMacPath $PSCmdlet $ExportOptions) }
        $arguments.Add('--msbuild')
        $arguments.Add('-j')
        $run = Invoke-VMacXcode -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Archiving $(Split-Path -Path $arguments[1] -Leaf)" -Quiet $Quiet
        if ($run.ExitCode -ne 0) {
            $PSCmdlet.ThrowTerminatingError((New-VMacBuildError -Run $run -What 'Archiving' -Target $arguments[1]))
        }
        # The last line is the answer of -j: where the archive is, and the files it exported.
        $answer = ConvertFrom-VMacJson -Cmdlet $PSCmdlet -Tool 'vmacmctl' -Arguments @('xcode-archive') -Lines $run.Answer
        [pscustomobject]@{
            PSTypeName = 'vMacM.ExportedArchive'
            Project    = $arguments[1]
            Archive    = Get-Text $answer 'archive'
            Files      = [string[]](Get-FieldList $answer 'files')
            Warnings   = $run.Warnings
            Duration   = $run.Duration
        }
    }
}

function Get-VMacDestination {
    <#
    .SYNOPSIS
    Lists where projects can run.
    .DESCRIPTION
    Lists the destinations of a VM: this Mac, the simulated devices of Xcode's Simulator, and
    the devices connected to the Mac. Destination is what the -Destination of the other cmdlets
    takes. A VM that is off starts with no window, unless -NoStart.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER NoStart
    An error where the VM is off, instead of its start.
    .EXAMPLE
    Get-VMacDestination

    Lists the destinations.
    .EXAMPLE
    Get-VMacDestination -NoStart | Where-Object { $_.Simulator -and $_.Platform -eq 'iOS' } | Select-Object -First 1 |
        ForEach-Object { Test-VMacProject . -Destination $_.Destination }

    Runs the tests in the first simulated iPhone, where the VM runs already.
    .OUTPUTS
    vMacM.Destination
    .LINK
    Get-VMacSimulator
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Destination')]
    param(
        [Parameter(Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM,

        [switch]$NoStart
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-destinations' -Bound $PSBoundParameters
        $arguments.Add('-j')
        Get-VMacJson -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Target $VM | ForEach-Object { ConvertTo-VMacDestination $_ $VM }
    }
}

function Get-VMacScheme {
    <#
    .SYNOPSIS
    Lists a project's schemes.
    .DESCRIPTION
    Lists the schemes of an Xcode project or workspace, or the products of a Swift package, as
    Xcode in the VM sees them. The objects go down the pipeline into Invoke-VMacBuild and
    Clear-VMacBuild.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER SyncRoot
    The folder whose copy macOS builds from, where the project uses files next to its own folder.
    .PARAMETER SyncExclude
    Files the copy leaves out, as patterns: name/ for folders, * and **.
    .EXAMPLE
    Get-VMacScheme C:\Projects\App

    Lists the schemes of the project.
    .EXAMPLE
    Get-VMacScheme . | Where-Object Scheme -notlike '*Tests' | Invoke-VMacBuild -Quiet

    Builds every scheme whose name does not end with Tests.
    .OUTPUTS
    vMacM.Scheme
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Scheme')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Alias('VMName')]
        [string]$VM,

        [string]$SyncRoot,

        [string[]]$SyncExclude
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-schemes' -Project $Project -Bound $PSBoundParameters
        $arguments.Add('-j')
        Get-VMacJson -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Target $arguments[1] | ForEach-Object {
            [pscustomobject]@{ PSTypeName = 'vMacM.Scheme'; Scheme = [string]$_; Project = $arguments[1] }
        }
    }
}

function Get-VMacXcode {
    <#
    .SYNOPSIS
    Shows the Xcodes of a VM's macOS.
    .DESCRIPTION
    Returns one object: the Xcodes in macOS with their versions, whether each has its license
    agreed and its first launch done, the one builds use, the user builds run as, whether the
    debugger's developer mode is on, and the folders of Windows that macOS sees. A VM that is
    off starts with no window, unless -NoStart.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER NoStart
    An error where the VM is off, instead of its start.
    .EXAMPLE
    Get-VMacXcode

    Shows the Xcodes of the VM builds use.
    .EXAMPLE
    (Get-VMacXcode -VM ci-mac).Xcodes | Where-Object { -not $_.LicenseAgreed }

    Lists the Xcodes of a VM whose license is not agreed yet.
    .OUTPUTS
    vMacM.Xcode
    .LINK
    Get-VMacDestination
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Xcode')]
    param(
        [Parameter(Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM,

        [switch]$NoStart
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-info' -Bound $PSBoundParameters
        $arguments.Add('-j')
        Get-VMacJson -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Target $VM | ForEach-Object { ConvertTo-VMacXcode $_ }
    }
}

function Get-VMacTest {
    <#
    .SYNOPSIS
    Lists the tests of a project.
    .DESCRIPTION
    Lists the tests of an Xcode project, workspace or Swift package, read from its sources on
    Windows: it needs no VM and no build. Each test has its ID, target, suite and name, and
    the file and line it is in. The objects go down the pipeline into Test-VMacProject.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .EXAMPLE
    Get-VMacTest C:\Projects\App

    Lists the tests of the project.
    .EXAMPLE
    Get-VMacTest . | Where-Object Name -like '*Login*' | Test-VMacProject -Quiet

    Runs the tests with Login in their names.
    .OUTPUTS
    vMacM.Test
    .LINK
    Test-VMacProject
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Test')]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.'
    )
    process {
        $folder = Resolve-VMacPath $PSCmdlet $Project
        Get-VMacJson -Cmdlet $PSCmdlet -Arguments @('xcode-tests', $folder, '-j') -Target $folder | ForEach-Object { ConvertTo-VMacTest $_ $folder }
    }
}

function New-VMacProject {
    <#
    .SYNOPSIS
    Makes a new project of the Mac.
    .DESCRIPTION
    Makes a new Xcode project or Swift package in a folder of its name, on Windows, and returns
    its folder, its project, its scheme and its files. It adds Visual Studio's project file,
    NAME.macproj, unless -NoMacProj. It needs no VM.
    .PARAMETER Name
    The project's name, which is also its folder's.
    .PARAMETER Template
    The kind of project: ios-app, macos-app, multiplatform-app, ios-app-objc, macos-tool,
    macos-tool-objc, swift-package or swift-executable.
    .PARAMETER Folder
    The folder the project's folder goes into; the current folder without it.
    .PARAMETER Organization
    The start of its bundle identifiers; com.example without it.
    .PARAMETER NoMacProj
    Adds no Visual Studio project file.
    .EXAMPLE
    New-VMacProject Hello -Template macos-tool -Folder C:\Projects

    Makes a command line program for the Mac in C:\Projects\Hello.
    .EXAMPLE
    New-VMacProject Notes -Template ios-app -Organization com.contoso | Invoke-VMacBuild -Destination generic:iOS

    Makes an iOS app in the current folder and builds it.
    .OUTPUTS
    vMacM.Project
    .LINK
    Open-VMacProject
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType('vMacM.Project')]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$Name,

        [Parameter(Mandatory, Position = 1)]
        [ValidateSet('ios-app', 'macos-app', 'multiplatform-app', 'ios-app-objc', 'macos-tool', 'macos-tool-objc', 'swift-package', 'swift-executable')]
        [string]$Template,

        [Alias('Path')]
        [string]$Folder = '.',

        [string]$Organization,

        [switch]$NoMacProj
    )
    $parent = Resolve-VMacPath $PSCmdlet $Folder
    if (-not $PSCmdlet.ShouldProcess((Join-Path $parent $Name), "Make a new project ($Template)")) { return }
    $arguments = @('xcode-new', $Name, '--template', $Template.ToLowerInvariant(), '--folder', $parent)
    if ($Organization) { $arguments += '--organization', $Organization }
    if ($NoMacProj) { $arguments += '--no-macproj' }
    Get-VMacJson -Cmdlet $PSCmdlet -Arguments ($arguments + '-j') -Target $Name | ForEach-Object {
        [pscustomobject]@{
            PSTypeName = 'vMacM.Project'
            Name       = $Name
            Folder     = Get-Text $_ 'Folder'
            Project    = Get-Text $_ 'Project'
            Scheme     = Get-Text $_ 'Scheme'
            MacProj    = Get-Text $_ 'MacProj'
            Files      = [string[]](Get-FieldList $_ 'Files')
        }
    }
}

function Open-VMacProject {
    <#
    .SYNOPSIS
    Opens a project of Windows in Xcode.
    .DESCRIPTION
    Opens a project in Xcode on macOS's screen, on the folder of Windows itself through the
    shared folders: what Xcode saves is on Windows at once. A VM that is off starts with its
    window.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER Xcode
    The Xcode in macOS, by its path or version; the newest without it.
    .EXAMPLE
    Open-VMacProject C:\Projects\App

    Opens the project in Xcode.
    .EXAMPLE
    New-VMacProject Hello -Template macos-app | Open-VMacProject

    Makes a new Mac app and opens it in Xcode.
    .LINK
    New-VMacProject
    .LINK
    Sync-VMacProject
    #>
    [CmdletBinding()]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [Alias('VMName')]
        [string]$VM,

        [string]$Xcode
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-open' -Project $Project -Bound $PSBoundParameters
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Opening $(Split-Path -Path $arguments[1] -Leaf) in Xcode" -Target $arguments[1]
    }
}

function Sync-VMacProject {
    <#
    .SYNOPSIS
    Brings a project's copy in macOS up to date.
    .DESCRIPTION
    Builds, tests and the debugger work on a copy of the project's folder on the Mac's disk.
    This cmdlet brings that copy up to date without a build: only changed files go across.
    -Back also brings back what builds wrote into the copy. Version control folders, bin, obj,
    .vs, DerivedData, .build and .swiftpm stay out.
    .PARAMETER Project
    The Xcode project (.xcodeproj), workspace (.xcworkspace), Package.swift, or a folder with
    one of them; the current folder without it.
    .PARAMETER Back
    Also brings back to Windows what builds wrote into the project's folder.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .PARAMETER SyncRoot
    The folder whose copy macOS builds from, where the project uses files next to its own folder.
    .PARAMETER SyncExclude
    Files the copy leaves out, as patterns: name/ for folders, * and **.
    .EXAMPLE
    Sync-VMacProject C:\Projects\App

    Brings the project's copy in macOS up to date.
    .EXAMPLE
    Sync-VMacProject . -Back -SyncExclude 'Pods/', '*.xcuserstate'

    Brings the copy up to date without two kinds of files, and brings back what builds wrote.
    .LINK
    Invoke-VMacBuild
    #>
    [CmdletBinding()]
    param(
        [Parameter(Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('FullName', 'Path')]
        [string]$Project = '.',

        [switch]$Back,

        [Alias('VMName')]
        [string]$VM,

        [string]$SyncRoot,

        [string[]]$SyncExclude
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-sync' -Project $Project -Bound $PSBoundParameters
        if ($Back) { $arguments.Add('--back') }
        $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Bringing $(Split-Path -Path $arguments[1] -Leaf) to macOS" -Target $arguments[1]
    }
}

function Get-VMacSimulator {
    <#
    .SYNOPSIS
    Lists the simulated devices of Xcode's Simulator.
    .DESCRIPTION
    Lists the simulated iPhones, iPads, Apple Watches and Apple TVs of a VM's Xcode: their
    names, systems and states. Destination is what the -Destination of the build cmdlets takes.
    The objects go down the pipeline into the other cmdlets for simulated devices, such as
    Start-VMacSimulator, Set-VMacSimulator and Start-VMacSimulatorApp.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Get-VMacSimulator

    Lists the simulated devices.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Stop-VMacSimulator

    Shuts down every simulated device that runs.
    .OUTPUTS
    vMacM.Simulator
    .LINK
    Start-VMacSimulator
    .LINK
    Get-VMacDestination
    #>
    [CmdletBinding()]
    [OutputType('vMacM.Simulator')]
    param(
        [Parameter(Position = 0, ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-simulator list' -Bound $PSBoundParameters
        $arguments.Add('-j')
        Get-VMacJson -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Target $VM | ForEach-Object { ConvertTo-VMacSimulator $_ $VM }
    }
}

function Start-VMacSimulator {
    <#
    .SYNOPSIS
    Starts a simulated device.
    .DESCRIPTION
    Boots a simulated device of Xcode's Simulator in a VM. The first start of a simulated
    iPhone takes about 8 minutes on an emulated processor, later ones 3.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Start-VMacSimulator 'iPhone 17'

    Starts the simulated iPhone 17.
    .EXAMPLE
    Get-VMacSimulator | Where-Object { $_.Platform -eq 'iOS' -and $_.OS -like '27.*' } | Select-Object -First 1 | Start-VMacSimulator

    Starts the first simulated device with iOS 27.
    .LINK
    Stop-VMacSimulator
    .LINK
    Get-VMacSimulator
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, 'Start the simulated device')) { continue }
            $arguments = @('xcode-simulator', 'boot', $one)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Starting the simulated $one" -Target $one
        }
    }
}

function Stop-VMacSimulator {
    <#
    .SYNOPSIS
    Shuts a simulated device down.
    .DESCRIPTION
    Shuts down a simulated device of Xcode's Simulator in a VM. Its apps and data stay.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Stop-VMacSimulator 'iPhone 17'

    Shuts the simulated iPhone 17 down.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Stop-VMacSimulator

    Shuts down every simulated device that runs.
    .LINK
    Start-VMacSimulator
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, 'Shut the simulated device down')) { continue }
            $arguments = @('xcode-simulator', 'shutdown', $one)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Shutting the simulated $one down" -Target $one
        }
    }
}

function Reset-VMacSimulator {
    <#
    .SYNOPSIS
    Erases a simulated device.
    .DESCRIPTION
    Erases a simulated device of Xcode's Simulator: its apps, their data and its settings are
    gone, as on a device set up anew. PowerShell asks first; -Confirm:$false answers for a script.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Reset-VMacSimulator 'iPhone 17'

    Asks, then erases the simulated iPhone 17.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Shutdown | Reset-VMacSimulator -Confirm:$false

    Erases every simulated device that is shut down, without a question.
    .LINK
    Stop-VMacSimulator
    #>
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, 'Erase the simulated device: its apps and their data')) { continue }
            $arguments = @('xcode-simulator', 'erase', $one)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Erasing the simulated $one" -Target $one
        }
    }
}

function Save-VMacSimulatorScreenshot {
    <#
    .SYNOPSIS
    Saves a picture of a simulated device's screen.
    .DESCRIPTION
    Takes a screenshot of a running simulated device and saves it as a PNG file on Windows: in
    Pictures\vMac-M under the device's name and the time, or where -Path says. It returns the file.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER Path
    The PNG file to write. It goes with one device.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Save-VMacSimulatorScreenshot 'iPhone 17'

    Saves a screenshot of the simulated iPhone 17 into Pictures\vMac-M.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Save-VMacSimulatorScreenshot | Invoke-Item

    Saves a screenshot of every simulated device that runs, and opens the pictures.
    .OUTPUTS
    System.IO.FileInfo: the picture.
    .LINK
    Get-VMacSimulator
    #>
    [CmdletBinding()]
    [OutputType([System.IO.FileInfo])]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string]$Device,

        [Parameter(Position = 1)]
        [Alias('Out', 'OutFile')]
        [string]$Path,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    begin {
        $saved = 0
    }
    process {
        $saved++
        if ($Path -and $saved -gt 1) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message '-Path goes with one device: the pictures of several would all become that file.' `
                        -ErrorId 'VMacOneOutFile' -Category InvalidArgument -Target $Path))
        }
        $arguments = @('xcode-simulator', 'screenshot', $Device)
        if ($Path) { $arguments += '--out', (Resolve-VMacPath $PSCmdlet $Path) }
        if ($VM) { $arguments += '--vm', $VM }
        $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Taking a screenshot of the simulated $Device" -Target $Device -Take $script:VMacTakePath
        ConvertTo-VMacFile $result.Output
    }
}

function Send-VMacSimulatorNotification {
    <#
    .SYNOPSIS
    Sends a test notification to an app in a simulated device.
    .DESCRIPTION
    Delivers a notification to an app in a simulated device of Xcode's Simulator, as a push
    service would deliver it. The notification is a file of Windows with JSON in UTF-8 that
    has an "aps" entry, such as {"aps":{"alert":"Hello"}}. A device that is off starts first.
    The app must be in the device: Start-VMacProject installs and starts one.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER BundleId
    The app's bundle identifier, such as com.example.app.
    .PARAMETER Path
    The file with the notification as JSON.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Send-VMacSimulatorNotification 'iPhone 17' com.example.app C:\Source\App\push.json

    Sends the notification of push.json to the app com.example.app in the simulated iPhone 17.
    .EXAMPLE
    @{ aps = @{ alert = 'Hello'; badge = 1 } } | ConvertTo-Json | Set-Content push.json -Encoding UTF8
    Get-VMacSimulator | Where-Object State -eq Booted | Send-VMacSimulatorNotification -BundleId com.example.app -Path push.json

    Writes a notification into a file, and sends it to the app in every simulated device that runs.
    .LINK
    Get-VMacSimulator
    .LINK
    Start-VMacProject
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Bundle')]
        [string]$BundleId,

        [Parameter(Mandatory, Position = 2)]
        [Alias('File')]
        [string]$Path,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        $file = Resolve-VMacPath $PSCmdlet $Path
        foreach ($one in $Device) {
            $arguments = @('xcode-simulator', 'push', $one, $BundleId, $file)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Sending a notification to the simulated $one" -Target $one
        }
    }
}

function Set-VMacSimulator {
    <#
    .SYNOPSIS
    Changes a simulated device's look, or the place it says it is at.
    .DESCRIPTION
    Sets a simulated device of Xcode's Simulator to the light or the dark appearance, and the
    place it tells its apps as its location. A device that is off starts first.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER Appearance
    The device's look: Light or Dark.
    .PARAMETER Location
    The place the device says it is at, as latitude and longitude: 52.52,13.405. clear takes
    the place away again.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Set-VMacSimulator 'iPhone 17' -Appearance Dark

    Gives the simulated iPhone 17 the dark appearance.
    .EXAMPLE
    Set-VMacSimulator 'iPhone 17' -Location 52.52,13.405

    The simulated iPhone 17 says it is in Berlin.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Set-VMacSimulator -Appearance Light -Location clear

    Gives every simulated device that runs the light appearance and no set place.
    .LINK
    Get-VMacSimulator
    .LINK
    Start-VMacSimulator
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [ValidateSet('Light', 'Dark')]
        [string]$Appearance,

        [string[]]$Location,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    begin {
        # 52.52,13.405 without quotes is two numbers to PowerShell, and one place to the tool.
        $place = (@($Location | Where-Object { $null -ne $_ }) -join ',') -replace '\s', ''
        if (-not $Appearance -and -not $place) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Give a setting to change: -Appearance Light or Dark, -Location with a latitude and a longitude or clear, or both.' `
                        -ErrorId 'VMacNoSetting' -Category InvalidArgument -Target $null))
        }
    }
    process {
        foreach ($one in $Device) {
            if ($Appearance -and $PSCmdlet.ShouldProcess($one, "Give the simulated device the $($Appearance.ToLowerInvariant()) appearance")) {
                $arguments = @('xcode-simulator', 'appearance', $one, $Appearance.ToLowerInvariant())
                if ($VM) { $arguments += '--vm', $VM }
                $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Changing the simulated $one" -Target $one
            }
            $what = if ($place -eq 'clear') { 'Take the set place away from the simulated device' } else { "Set the simulated device's place to $place" }
            if ($place -and $PSCmdlet.ShouldProcess($one, $what)) {
                $arguments = @('xcode-simulator', 'location', $one)
                if ($VM) { $arguments += '--vm', $VM }
                # "--" ends the tool's options: a latitude south of the equator begins with a minus sign.
                $arguments += '--', $place
                $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Changing the simulated $one" -Target $one
            }
        }
    }
}

function Save-VMacSimulatorVideo {
    <#
    .SYNOPSIS
    Records a video of a simulated device's screen.
    .DESCRIPTION
    Records the screen of a simulated device into a video file on Windows and returns the
    file. A device that is off starts first. The Simulator writes the video in macOS, where
    the PC's graphics adapter encodes it, and the file comes to Windows once it is whole.

    With -Seconds the recording ends by itself. Without it, Ctrl+C ends it: the video is
    written then too, but the cmdlet returns nothing, as Ctrl+C ends its pipeline. Ctrl+C
    reaches the recording where PowerShell runs in a console; a script gives -Seconds.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER Path
    The video's file on Windows: its name ends in .mp4 or .mov. It goes with one device.
    .PARAMETER Seconds
    Ends the recording after this many seconds, 86400 at most.
    .PARAMETER Codec
    The video's codec: H264, which it is without -Codec, or Hevc.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Save-VMacSimulatorVideo 'iPhone 17' C:\Videos\login.mp4 -Seconds 20

    Records the simulated iPhone 17 for 20 seconds, and returns the video.
    .EXAMPLE
    Save-VMacSimulatorVideo 'iPhone 17' .\demo.mov -Codec Hevc

    Records as HEVC until Ctrl+C.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Select-Object -First 1 | Save-VMacSimulatorVideo -Path C:\Videos\run.mp4 -Seconds 10 | Invoke-Item

    Records the first simulated device that runs for 10 seconds, and plays the video.
    .OUTPUTS
    System.IO.FileInfo: the video.
    .LINK
    Save-VMacSimulatorScreenshot
    .LINK
    Get-VMacSimulator
    #>
    [CmdletBinding()]
    [OutputType([System.IO.FileInfo])]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Out', 'OutFile')]
        [string]$Path,

        [ValidateRange(1, 86400)]
        [int]$Seconds,

        [ValidateSet('H264', 'Hevc')]
        [string]$Codec,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    begin {
        $recorded = 0
    }
    process {
        $recorded++
        if ($recorded -gt 1) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message '-Path goes with one device: the videos of several would all become that file.' `
                        -ErrorId 'VMacOneOutFile' -Category InvalidArgument -Target $Path))
        }
        if (-not $Seconds -and -not (Test-VMacConsole)) {
            $PSCmdlet.ThrowTerminatingError((New-VMacError -Message 'Without -Seconds, Ctrl+C ends the recording, and Ctrl+C reaches it only where PowerShell runs in a console. Give -Seconds here.' `
                        -ErrorId 'VMacNoConsole' -Category InvalidOperation -Target $Device))
        }
        $arguments = @('xcode-simulator', 'record', $Device, '--out', (Resolve-VMacPath $PSCmdlet $Path))
        if ($Seconds) { $arguments += '--seconds', "$Seconds" }
        if ($Codec) { $arguments += '--codec', $Codec.ToLowerInvariant() }
        if ($VM) { $arguments += '--vm', $VM }
        # After Ctrl+C the tool ends the video in macOS and brings it to Windows, which takes
        # longer than the tools' other last steps: it gets five minutes before it is ended.
        $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Recording the simulated $Device" -Target $Device `
            -Take $script:VMacTakePath -Note $script:VMacRecordingNote -StopWaitMilliseconds 300000
        ConvertTo-VMacFile $result.Output
    }
}

function Open-VMacSimulatorUrl {
    <#
    .SYNOPSIS
    Opens a web page or an app's link in a simulated device.
    .DESCRIPTION
    Opens an address in a simulated device of Xcode's Simulator: a web page in Safari, and a
    link of an app, such as myapp://item/7, in the app that takes it. A device that is off
    starts first.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER Url
    The address to open.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Open-VMacSimulatorUrl 'iPhone 17' https://example.com

    Opens a web page in the simulated iPhone 17.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Open-VMacSimulatorUrl -Url myapp://item/7

    Opens an app's link in every simulated device that runs.
    .LINK
    Start-VMacSimulatorApp
    .LINK
    Get-VMacSimulator
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Uri')]
        [string]$Url,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            $arguments = @('xcode-simulator', 'open-url', $one, $Url)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Opening $Url in the simulated $one" -Target $one
        }
    }
}

function Install-VMacSimulatorApp {
    <#
    .SYNOPSIS
    Installs an app in a simulated device.
    .DESCRIPTION
    Installs an app of Windows in a simulated device of Xcode's Simulator: an .app folder that
    a build for the Simulator made, or a ZIP file of one. A device that is off starts first.
    An app of the same bundle identifier in the device is replaced.

    Start-VMacProject builds a project, and installs and starts its app, in one step.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER Path
    The app on Windows: an .app folder, or a ZIP file of one.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Install-VMacSimulatorApp 'iPhone 17' C:\Builds\App.app

    Installs the app in the simulated iPhone 17.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Install-VMacSimulatorApp -Path C:\Builds\App.zip

    Installs the app of a ZIP file in every simulated device that runs.
    .LINK
    Start-VMacSimulatorApp
    .LINK
    Uninstall-VMacSimulatorApp
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('App')]
        [string]$Path,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        $app = Resolve-VMacPath $PSCmdlet $Path
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, "Install $(Split-Path -Path $app.TrimEnd('\') -Leaf) in the simulated device")) { continue }
            $arguments = @('xcode-simulator', 'install', $one, $app)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Installing an app in the simulated $one" -Target $one
        }
    }
}

function Uninstall-VMacSimulatorApp {
    <#
    .SYNOPSIS
    Removes an app from a simulated device.
    .DESCRIPTION
    Removes an app from a simulated device of Xcode's Simulator, with the data the app keeps
    in the device. A device that is off starts first.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER BundleId
    The app's bundle identifier, such as com.example.app.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Uninstall-VMacSimulatorApp 'iPhone 17' com.example.app

    Removes the app from the simulated iPhone 17.
    .EXAMPLE
    Get-VMacSimulator | Uninstall-VMacSimulatorApp -BundleId com.example.app -WhatIf

    Shows which simulated devices the app would be removed from.
    .LINK
    Install-VMacSimulatorApp
    .LINK
    Reset-VMacSimulator
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Bundle')]
        [string]$BundleId,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, "Remove $BundleId and its data from the simulated device")) { continue }
            $arguments = @('xcode-simulator', 'uninstall', $one, $BundleId)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Removing $BundleId from the simulated $one" -Target $one
        }
    }
}

function Start-VMacSimulatorApp {
    <#
    .SYNOPSIS
    Starts an app in a simulated device.
    .DESCRIPTION
    Starts an app that is installed in a simulated device of Xcode's Simulator, and passes it
    the arguments of -ArgumentList. A device that is off starts first. The tool says which
    process the app runs as.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER BundleId
    The app's bundle identifier, such as com.example.app.
    .PARAMETER ArgumentList
    Arguments for the app, each as it is. One that begins with a dash goes in quotes.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Start-VMacSimulatorApp 'iPhone 17' com.apple.Preferences

    Starts the Settings app in the simulated iPhone 17.
    .EXAMPLE
    Start-VMacSimulatorApp 'iPhone 17' com.example.app -ArgumentList '-FirstRun', 'YES'

    Starts an app with two arguments.
    .LINK
    Stop-VMacSimulatorApp
    .LINK
    Install-VMacSimulatorApp
    .LINK
    Start-VMacProject
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Bundle')]
        [string]$BundleId,

        [Alias('Args')]
        [string[]]$ArgumentList,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, "Start $BundleId in the simulated device")) { continue }
            $arguments = New-Object System.Collections.Generic.List[string]
            $arguments.AddRange([string[]]@('xcode-simulator', 'launch', $one, $BundleId))
            if ($VM) { Add-VMacOption $arguments '--vm' $VM }
            if ($null -ne $ArgumentList -and $ArgumentList.Length -gt 0) {
                # "--" ends the tool's options: what follows is the app's, whatever it begins with.
                $arguments.Add('--')
                $arguments.AddRange($ArgumentList)
            }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -Activity "Starting $BundleId in the simulated $one" -Target $one
        }
    }
}

function Stop-VMacSimulatorApp {
    <#
    .SYNOPSIS
    Ends an app in a simulated device.
    .DESCRIPTION
    Ends an app that runs in a simulated device of Xcode's Simulator. The app stays installed,
    and what it had not saved is gone.
    .PARAMETER Device
    The simulated device: its name, or its ID.
    .PARAMETER BundleId
    The app's bundle identifier, such as com.example.app.
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Stop-VMacSimulatorApp 'iPhone 17' com.apple.Preferences

    Ends the Settings app in the simulated iPhone 17.
    .EXAMPLE
    Get-VMacSimulator | Where-Object State -eq Booted | Stop-VMacSimulatorApp -BundleId com.example.app

    Ends an app in every simulated device that runs.
    .LINK
    Start-VMacSimulatorApp
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory, Position = 0, ValueFromPipeline, ValueFromPipelineByPropertyName)]
        [Alias('Id', 'Name')]
        [string[]]$Device,

        [Parameter(Mandatory, Position = 1)]
        [Alias('Bundle')]
        [string]$BundleId,

        [Parameter(ValueFromPipelineByPropertyName)]
        [Alias('VMName')]
        [string]$VM
    )
    process {
        foreach ($one in $Device) {
            if (-not $PSCmdlet.ShouldProcess($one, "End $BundleId in the simulated device")) { continue }
            $arguments = @('xcode-simulator', 'terminate', $one, $BundleId)
            if ($VM) { $arguments += '--vm', $VM }
            $null = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments -Activity "Ending $BundleId in the simulated $one" -Target $one
        }
    }
}

function Get-VMacLog {
    <#
    .SYNOPSIS
    Shows the log of the Mac, a simulated device or a connected device as it is written.
    .DESCRIPTION
    Streams the log line by line until Ctrl+C, or until a later command of the pipeline has all
    it wants. A line reads "HH:MM:SS.mmm LEVEL process: message". Without -Destination it is
    the log of the Mac.
    .PARAMETER Destination
    Whose log: mac, simulator:ID or device:ID; mac without it. Get-VMacDestination lists them.
    .PARAMETER Process
    Only the lines of this process.
    .PARAMETER Predicate
    Only the lines that fit this predicate, in the form of macOS's log command, such as
    'subsystem == "com.example.app"'.
    .PARAMETER Level
    How much: Default, Info (more) or Debug (everything).
    .PARAMETER VM
    The VM. Without it: the VM of the environment variable VMACM_VM, the default VM of Visual
    Studio's options, the only VM, the only running one, or the one named macos.
    .EXAMPLE
    Get-VMacLog -Process App

    Shows the lines of the process App on the Mac until Ctrl+C.
    .EXAMPLE
    Get-VMacLog -Destination simulator:6F2A8C1E-0000-4000-8000-1234567890AB -Level Debug | Select-String 'error' | Select-Object -First 5

    Waits for the first five lines with "error" in the log of a simulated device.
    .OUTPUTS
    System.String: a line of the log.
    .LINK
    Get-VMacDestination
    #>
    [CmdletBinding(PositionalBinding = $false)]
    [OutputType([string])]
    param(
        [string]$Destination,

        [string]$Process,

        [string]$Predicate,

        [ValidateSet('Default', 'Info', 'Debug')]
        [string]$Level,

        [Alias('VMName')]
        [string]$VM
    )
    $arguments = Get-VMacXcodeArguments -Cmdlet $PSCmdlet -Command 'xcode-log' -Bound $PSBoundParameters
    if ($Process) { Add-VMacOption $arguments '--process' $Process }
    if ($Predicate) { Add-VMacOption $arguments '--predicate' $Predicate }
    if ($Level) { Add-VMacOption $arguments '--level' $Level.ToLowerInvariant() }
    # The lines go down the pipeline as they come. A stop from there ends the tool at once: it
    # got no Ctrl+C to end by.
    $result = Invoke-VMacTool -Cmdlet $PSCmdlet -Arguments $arguments.ToArray() -NoThrow -StopWaitMilliseconds 300 -Target $VM `
        -OnOutput { param($text) $Cmdlet.WriteObject($text) }
    if ($result.ExitCode -ne 0 -and $result.ExitCode -ne 130) {
        $message = Get-VMacFailureMessage -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode -ErrorLines $result.ErrorOutput -OutputLines @()
        $failure = Get-VMacFailure -ExitCode $result.ExitCode -Message $message
        $PSCmdlet.ThrowTerminatingError((New-VMacError -Message $message -ErrorId $failure.ErrorId -Category $failure.Category `
                    -Target $VM -Tool 'vmacmctl' -Arguments $arguments.ToArray() -ExitCode $result.ExitCode))
    }
    foreach ($line in $result.ErrorOutput) {
        # Steps ("Starting macOS...") are over by now; anything else is a note.
        if ($line.Trim() -and -not $line.EndsWith('...')) { Write-Warning $line }
    }
}

# ==================================================================================================
# Tab completion for the cmdlets' parameters: VM names, snapshots, shared folders, smart card
# readers, drives, USB devices, graphics adapters, Mac apps, keymap rules, WSL distributions,
# the templates of jobs, runners, the control plane's paths, destinations, simulated devices and
# tests. Each completion asks the tools for their list as JSON. Where a tool fails or takes too
# long, Tab completes nothing.
# ==================================================================================================

function Get-VMacCompletionJson {
    # The objects of a tool's JSON for Tab completion: no errors, no window, five seconds at most.
    param([string]$Tool, [string[]]$Arguments)
    try {
        $bin = Get-VMacBin
        if ($null -eq $bin -or -not $bin.Found) { return }
        $path = Join-Path $bin.Folder "$Tool.exe"
        if (-not [System.IO.File]::Exists($path)) { return }
        $start = New-Object System.Diagnostics.ProcessStartInfo
        $start.FileName = $path
        $start.Arguments = ConvertTo-VMacCommandLine $Arguments
        $start.WorkingDirectory = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.StandardOutputEncoding = $script:VMacUtf8
        $start.StandardErrorEncoding = $script:VMacUtf8
        $process = [System.Diagnostics.Process]::Start($start)
        try {
            $process.StandardInput.Close()
            $reading = $process.StandardOutput.ReadToEndAsync()
            $null = $process.StandardError.ReadToEndAsync()
            if (-not $process.WaitForExit(5000)) {
                $process.Kill()
                return
            }
            if ($process.ExitCode -ne 0 -or -not $reading.Wait(1000)) { return }
            $text = $reading.Result.Trim()
            if (-not $text) { return }
            ConvertFrom-VMacJsonText $text
        }
        finally {
            $process.Dispose()
        }
    }
    catch {
        return
    }
}

function New-VMacCompletion {
    # One completion: the text, in quotes where PowerShell needs them, and a line that explains it.
    param([string]$Text, [string]$ToolTip)
    $typed = if ($Text -match '[\s''"`$;&|(){},*]') { "'" + $Text.Replace("'", "''") + "'" } else { $Text }
    $tip = if ($ToolTip) { $ToolTip } else { $Text }
    New-Object System.Management.Automation.CompletionResult $typed, $Text, 'ParameterValue', $tip
}

function Get-VMacTypedWord {
    # What the person typed so far, without the quote they opened.
    param([string]$Word)
    return ([string]$Word).Trim("'", '"')
}

function Get-VMacBoundName {
    # The value of a parameter the person gave earlier on the line, as one word.
    param($Bound, [string[]]$Names)
    foreach ($name in $Names) {
        if ($Bound -and $Bound.ContainsKey($name)) { return [string](@($Bound[$name])[0]) }
    }
    return ''
}

function Get-VMacNameCompletion {
    # VMs, templates, archived VMs or backups whose name, or the name Windows shows, starts with the
    # word. TemplateOrVM is for what a job's VM is a clone of: the templates first, then the VMs.
    param([string]$Kind, [string]$Word)
    $typed = Get-VMacTypedWord $Word
    $lists = New-Object 'System.Collections.Generic.List[string[]]'
    switch ($Kind) {
        'VM'           { $lists.Add([string[]]@('list', '-a', '-j')) }
        'VMOrTemplate' { $lists.Add([string[]]@('list', '-a', '-j')); $lists.Add([string[]]@('list', '-t', '-j')) }
        'TemplateOrVM' { $lists.Add([string[]]@('list', '-t', '-j')); $lists.Add([string[]]@('list', '-a', '-j')) }
        'Template'     { $lists.Add([string[]]@('list', '-t', '-j')) }
        'Archive'      { $lists.Add([string[]]@('list', '--archived', '-j')) }
        'Backup'       { $lists.Add([string[]]@('backup-list', '-j')) }
    }
    foreach ($arguments in $lists) {
        foreach ($item in (Get-VMacCompletionJson vmacmctl $arguments)) {
            $name = Get-Text $item 'name'
            $display = Get-Text $item 'display'
            if (-not $name -or -not ($name -like "$typed*" -or $display -like "$typed*")) { continue }
            # What explains it: a VM's state, or when an archive or a backup was made.
            $state = Get-Text $item 'status'
            $when = ConvertTo-VMacDate (Get-Field $item 'archived' (Get-Field $item 'saved'))
            if ($when) { $state = $when.ToString('yyyy-MM-dd HH:mm') }
            $tip = if ($state) { "$display ($state)" } else { $display }
            New-VMacCompletion $name $tip
        }
    }
}

function Get-VMacDestinationCompletion {
    # Destinations of a VM that runs: the Mac, connected devices, simulated devices. Tab never
    # starts a VM (--no-start); with the VM off, the words that need none remain.
    param([string]$Word, [string]$VM, [switch]$SimulatorsOnly, [switch]$ById)
    $typed = Get-VMacTypedWord $Word
    $arguments = @('xcode-destinations', '--no-start', '-j')
    if ($VM) { $arguments = @('xcode-destinations', '--vm', $VM, '--no-start', '-j') }
    $found = @(Get-VMacCompletionJson vmacmctl $arguments)
    $simulators = @($found | Where-Object { Get-Field $_ 'simulator' $false })
    $offers = New-Object System.Collections.Generic.List[object]
    if (-not $SimulatorsOnly) {
        $offers.Add(@('mac', 'This Mac'))
        foreach ($device in @($found | Where-Object { -not (Get-Field $_ 'simulator' $false) -and (Get-Field $_ 'destination') -ne 'mac' })) {
            $offers.Add(@((Get-Text $device 'destination'), "$(Get-Field $device 'name'), $(Get-Field $device 'platform') $(Get-Field $device 'os'), $(Get-Field $device 'state')"))
        }
    }
    foreach ($simulator in $simulators) {
        $name = Get-Text $simulator 'name'
        $id = Get-Text $simulator 'id'
        # A name that two simulated devices share names neither: those go by their IDs.
        $unique = @($simulators | Where-Object { (Get-Field $_ 'name') -eq $name }).Count -eq 1
        $value = if ($unique -and -not $ById) { $name } else { $id }
        $text = if ($SimulatorsOnly) { $value } else { "simulator:$value" }
        $offers.Add(@($text, "$name, $(Get-Field $simulator 'platform') $(Get-Field $simulator 'os'), $(Get-Field $simulator 'state')"))
    }
    if (-not $SimulatorsOnly -and -not $ById) {
        foreach ($platform in 'iOS', 'watchOS', 'tvOS', 'visionOS') { $offers.Add(@("generic:$platform", "Any $platform device")) }
    }
    foreach ($offer in $offers) {
        if ($offer[0] -like "$typed*") { New-VMacCompletion $offer[0] $offer[1] }
    }
}

# ------------------------------------------------------------------------------- registration

$vmCompleter = {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacNameCompletion VM $wordToComplete
}
Register-ArgumentCompleter -ParameterName Name -ScriptBlock $vmCompleter -CommandName @(
    'Start-VMac', 'Stop-VMac', 'Restart-VMac', 'Reset-VMac', 'Suspend-VMac', 'Resume-VMac', 'Show-VMac', 'Install-VMacTools',
    'Compress-VMac', 'Backup-VMac', 'Save-VMacScreenshot', 'Measure-VMacGraphics')
Register-ArgumentCompleter -ParameterName VMName -ScriptBlock $vmCompleter -CommandName @(
    'Add-VMacSharedFolder', 'Set-VMacSharedFolder', 'Remove-VMacSharedFolder', 'Add-VMacSmartCard', 'Remove-VMacSmartCard',
    'Add-VMacDrive', 'Remove-VMacDrive', 'Invoke-VMacCommand', 'Enter-VMac', 'Get-VMacSnapshot', 'New-VMacSnapshot',
    'Restore-VMacSnapshot', 'Remove-VMacSnapshot', 'Get-VMacUsbDevice', 'Connect-VMacUsbDevice', 'Disconnect-VMacUsbDevice',
    'Clear-VMacDisk', 'Clear-VMacMemory', 'Copy-VMacItem', 'Open-VMacFile', 'Get-VMacOpenWith', 'Get-VMacApp', 'Add-VMacOpenWith',
    'Remove-VMacOpenWith', 'Start-VMacApp', 'Install-VMacRunner', 'Add-VMacRunner', 'Set-VMacRunner')
Register-ArgumentCompleter -ParameterName VM -ScriptBlock $vmCompleter -CommandName @(
    'Invoke-VMacBuild', 'Test-VMacProject', 'Start-VMacProject', 'Clear-VMacBuild', 'Export-VMacArchive', 'Get-VMacDestination',
    'Get-VMacScheme', 'Get-VMacXcode', 'Open-VMacProject', 'Sync-VMacProject', 'Get-VMacSimulator', 'Start-VMacSimulator',
    'Stop-VMacSimulator', 'Reset-VMacSimulator', 'Save-VMacSimulatorScreenshot', 'Send-VMacSimulatorNotification', 'Get-VMacLog',
    'Set-VMacSimulator', 'Save-VMacSimulatorVideo', 'Open-VMacSimulatorUrl', 'Install-VMacSimulatorApp', 'Uninstall-VMacSimulatorApp',
    'Start-VMacSimulatorApp', 'Stop-VMacSimulatorApp')

Register-ArgumentCompleter -ParameterName Name -CommandName 'Copy-VMac', 'Remove-VMac', 'Set-VMac' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacNameCompletion VMOrTemplate $wordToComplete
}
Register-ArgumentCompleter -ParameterName Name -CommandName 'Get-VMac' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $kind = if ($fakeBoundParameters.ContainsKey('Archived')) { 'Archive' } elseif ($fakeBoundParameters.ContainsKey('Template')) { 'Template' } else { 'VMOrTemplate' }
    Get-VMacNameCompletion $kind $wordToComplete
}
Register-ArgumentCompleter -ParameterName Name -CommandName 'Expand-VMac' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacNameCompletion Archive $wordToComplete
}
Register-ArgumentCompleter -ParameterName Name -CommandName 'Restore-VMac', 'Get-VMacBackup' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacNameCompletion Backup $wordToComplete
}

# What a job's VM is a clone of: a template, or a VM that is shut down. The runners and GitLab
# Runner take a template.
Register-ArgumentCompleter -ParameterName Template -CommandName 'Invoke-VMacJob', 'New-VMacStandby', 'Initialize-VMacSimulator' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacNameCompletion TemplateOrVM $wordToComplete
}
Register-ArgumentCompleter -ParameterName Template -CommandName 'Add-VMacRunner', 'Set-VMacRunner', 'New-VMacGitLabRunnerConfig' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacNameCompletion Template $wordToComplete
}
Register-ArgumentCompleter -ParameterName Template -CommandName 'Get-VMacStandby', 'Remove-VMacStandby' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    # The templates that have VMs standing by, each once.
    $typed = Get-VMacTypedWord $wordToComplete
    $standing = @(Get-VMacCompletionJson vmacmctl @('standby-list', '-j'))
    $offered = @{}
    foreach ($standby in $standing) {
        $template = Get-Text $standby 'template'
        if (-not $template -or $offered.ContainsKey($template) -or $template -notlike "$typed*") { continue }
        $offered[$template] = $true
        $many = @($standing | Where-Object { (Get-Text $_ 'template') -eq $template }).Count
        New-VMacCompletion $template $(if ($many -eq 1) { '1 VM stands by' } else { "$many VMs stand by" })
    }
}

Register-ArgumentCompleter -ParameterName Name -CommandName 'Get-VMacRunner', 'Set-VMacRunner', 'Remove-VMacRunner', 'Test-VMacRunner' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($runner in (Get-VMacCompletionJson vmacmsrvctl @('runner', 'list', '-j'))) {
        $name = Get-Text $runner 'name'
        if (-not $name -or $name -notlike "$typed*") { continue }
        $where = if ((Get-Text $runner 'mode') -eq 'persistent') { "the VM $(Get-Text $runner 'vm')" } else { "clones of $(Get-Text $runner 'template')" }
        New-VMacCompletion $name "$((Get-FieldList $runner 'repositories') -join ', '), in $where"
    }
}

Register-ArgumentCompleter -ParameterName Path -CommandName 'Invoke-VMacApi' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    # The control plane's paths, as its own answer to a path it does not have names them.
    $typed = Get-VMacTypedWord $wordToComplete
    $paths = [ordered]@{
        '/v1/info'      = "vMac-M's version, this PC's processors and memory, and how many VMs there are"
        '/v1/vms'       = 'The VMs; a Post makes one, a clone of a template'
        '/v1/templates' = 'The templates'
        '/v1/jobs'      = 'The jobs; a Post runs one'
        '/v1/builds'    = 'The builds of templates; a Post begins one'
        '/v1/runners'   = 'The runners and their VMs'
        '/v1/log'       = "vMac-M's log"
    }
    foreach ($path in $paths.Keys) {
        if ($path -like "$typed*") { New-VMacCompletion $path $paths[$path] }
    }
}

Register-ArgumentCompleter -ParameterName Id -CommandName 'Restore-VMacSnapshot', 'Remove-VMacSnapshot' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $vm = Get-VMacBoundName $fakeBoundParameters 'VMName'
    if (-not $vm) { return }
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($snapshot in (Get-VMacCompletionJson vmacmctl @('snapshot-list', $vm, '-j'))) {
        $id = Get-Text $snapshot 'id'
        $name = Get-Text $snapshot 'name'
        if ($id -like "$typed*" -or $name -like "$typed*") {
            # PowerShell 7 has made a date of the time already, Windows PowerShell has not.
            $taken = ConvertTo-VMacDate (Get-Field $snapshot 'created')
            $tip = if ($taken) { "$name, taken $($taken.ToString('yyyy-MM-dd HH:mm:ss'))" } else { $name }
            New-VMacCompletion $id $tip
        }
    }
}

Register-ArgumentCompleter -ParameterName ShareName -CommandName 'Set-VMacSharedFolder', 'Remove-VMacSharedFolder' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $vm = Get-VMacBoundName $fakeBoundParameters 'VMName'
    if (-not $vm) { return }
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($info in (Get-VMacCompletionJson vmacmctl @('list', $vm, '-i', '-j'))) {
        foreach ($folder in (Get-FieldList $info 'sharedFolders')) {
            $name = Get-Text $folder 'name'
            if ($name -like "$typed*") { New-VMacCompletion $name "$(Get-Field $folder 'path') ($(Get-Field $folder 'mode'))" }
        }
    }
}

Register-ArgumentCompleter -ParameterName Reader -CommandName 'Add-VMacSmartCard' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($reader in @(Get-VMacCompletionJson vmacmsrvctl @('smartcard-list', '-j')) + '*') {
        if ("$reader" -like "$typed*") { New-VMacCompletion "$reader" $(if ($reader -eq '*') { 'Every reader' } else { "$reader" }) }
    }
}
Register-ArgumentCompleter -ParameterName Reader -CommandName 'Remove-VMacSmartCard' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $vm = Get-VMacBoundName $fakeBoundParameters 'VMName'
    if (-not $vm) { return }
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($info in (Get-VMacCompletionJson vmacmctl @('list', $vm, '-i', '-j'))) {
        foreach ($reader in (Get-FieldList $info 'smartCardReaders')) {
            if ("$reader" -like "$typed*") { New-VMacCompletion "$reader" }
        }
    }
}

Register-ArgumentCompleter -ParameterName Drive -CommandName 'Add-VMacDrive' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($disk in (Get-VMacCompletionJson vmacmsrvctl @('disk-list', '-j'))) {
        $number = Get-Text $disk 'number'
        if ((Get-Field $disk 'available' $false) -and $number -like "$typed*") {
            New-VMacCompletion $number "$(Get-Field $disk 'name'), $(ConvertTo-VMacGB (Get-Field $disk 'size' -1)) GB, $(Get-Field $disk 'formats' '') $(Get-Field $disk 'letters' '')"
        }
    }
}
Register-ArgumentCompleter -ParameterName Drive -CommandName 'Remove-VMacDrive' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $vm = Get-VMacBoundName $fakeBoundParameters 'VMName'
    if (-not $vm) { return }
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($info in (Get-VMacCompletionJson vmacmctl @('list', $vm, '-i', '-j'))) {
        foreach ($drive in (Get-FieldList $info 'physicalDrives')) {
            $id = Get-Text $drive 'id'
            if ($id -like "$typed*") { New-VMacCompletion $id "$(Get-Field $drive 'name'), $(ConvertTo-VMacGB (Get-Field $drive 'size' -1)) GB" }
        }
    }
}

Register-ArgumentCompleter -ParameterName Device -CommandName 'Connect-VMacUsbDevice', 'Disconnect-VMacUsbDevice', 'Unregister-VMacUsbDevice' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    $vm = Get-VMacBoundName $fakeBoundParameters 'VMName'
    # To connect: what a VM can have. To give back: what the VM has or takes. To end sharing: what is shared.
    $arguments = if ($commandName -eq 'Disconnect-VMacUsbDevice' -and $vm) { @('usb-list', $vm, '-j') } else { @('usb-list', '-j') }
    foreach ($json in (Get-VMacCompletionJson vmacmctl $arguments)) {
        $device = ConvertTo-VMacUsbDevice $json
        if ($commandName -eq 'Connect-VMacUsbDevice' -and -not $device.Available) { continue }
        if ($commandName -eq 'Unregister-VMacUsbDevice' -and -not $device.Shared) { continue }
        # A device that is not plugged in has no bus ID: its own ID names it.
        $key = if ($device.BusId) { $device.BusId } else { $device.InstanceId }
        if ($key -like "$typed*" -or $device.Name -like "$typed*") {
            New-VMacCompletion $key "$($device.Name) ($($device.VidPid)), $($device.UsedBy)"
        }
    }
}

Register-ArgumentCompleter -ParameterName Destination -CommandName 'Invoke-VMacBuild', 'Test-VMacProject', 'Start-VMacProject', 'Clear-VMacBuild' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacDestinationCompletion -Word $wordToComplete -VM (Get-VMacBoundName $fakeBoundParameters 'VM')
}
Register-ArgumentCompleter -ParameterName Destination -CommandName 'Get-VMacLog' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacDestinationCompletion -Word $wordToComplete -VM (Get-VMacBoundName $fakeBoundParameters 'VM') -ById
}
$simulatorCompleter = {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacDestinationCompletion -Word $wordToComplete -VM (Get-VMacBoundName $fakeBoundParameters 'VM') -SimulatorsOnly
}
Register-ArgumentCompleter -ParameterName Device -ScriptBlock $simulatorCompleter -CommandName @(
    'Start-VMacSimulator', 'Stop-VMacSimulator', 'Reset-VMacSimulator', 'Save-VMacSimulatorScreenshot', 'Send-VMacSimulatorNotification',
    'Set-VMacSimulator', 'Save-VMacSimulatorVideo', 'Open-VMacSimulatorUrl', 'Install-VMacSimulatorApp', 'Uninstall-VMacSimulatorApp',
    'Start-VMacSimulatorApp', 'Stop-VMacSimulatorApp')

Register-ArgumentCompleter -ParameterName Configuration -CommandName 'Invoke-VMacBuild', 'Test-VMacProject', 'Start-VMacProject', 'Clear-VMacBuild', 'Export-VMacArchive' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    foreach ($configuration in 'Debug', 'Release') {
        if ($configuration -like "$(Get-VMacTypedWord $wordToComplete)*") { New-VMacCompletion $configuration }
    }
}

Register-ArgumentCompleter -ParameterName Only -CommandName 'Test-VMacProject' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    # The tests are read from the sources on Windows: no VM, no build.
    $project = Get-VMacBoundName $fakeBoundParameters 'Project'
    if (-not $project) { $project = '.' }
    $folder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($project)
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($test in (Get-VMacCompletionJson vmacmctl @('xcode-tests', $folder, '-j'))) {
        $id = Get-Text $test 'id'
        if ($id -like "$typed*" -or (Get-Text $test 'name') -like "$typed*") {
            New-VMacCompletion $id "$(Get-Field $test 'file' ''):$(Get-Field $test 'line' 0)"
        }
    }
}

Register-ArgumentCompleter -ParameterName Gpu -CommandName 'Set-VMac' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    if ('auto' -like "$typed*") { New-VMacCompletion 'auto' 'The only graphics adapter, or a graphics card before the processor''s own' }
    if ('monitor' -like "$typed*") { New-VMacCompletion 'monitor' 'The graphics adapter that drives the screen the VM''s window opens on' }
    if ('power-saving' -like "$typed*") { New-VMacCompletion 'power-saving' 'The processor''s own graphics adapter before a graphics card' }
    $adapters = Get-FieldList (Get-VMacCompletionJson vmacmsrvctl @('info', '-j')) 'graphicsAdapters'
    foreach ($adapter in $adapters) {
        $name = Get-Text $adapter 'name'
        $number = Get-Text $adapter 'number'
        # A name that two adapters share names neither: those go by their numbers.
        $unique = @($adapters | Where-Object { (Get-Text $_ 'name') -eq $name }).Count -eq 1
        $value = if ($unique -and $name) { $name } else { $number }
        if ($value -like "$typed*" -or $number -like "$typed*") { New-VMacCompletion $value "Adapter $number`: $name ($(Get-Text $adapter 'id'))" }
    }
}

Register-ArgumentCompleter -ParameterName VariableRefresh -CommandName 'Set-VMac' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    if ('auto' -like "$typed*") { New-VMacCompletion 'auto' 'A screen of variable refresh that the VM''s window covers refreshes as macOS''s pictures come' }
    if ('off' -like "$typed*") { New-VMacCompletion 'off' 'The screen keeps its rate' }
}

function Get-VMacAppCompletion {
    # The Mac apps of a VM by their names: those macOS has, or with -Offered those Windows offers
    # under "Open with". A name that two apps share names neither: those go by their bundle IDs,
    # and so does an app whose bundle ID the person began to type.
    param([string]$Word, [string]$VM, [switch]$Offered)
    if (-not $VM) { return }
    $typed = Get-VMacTypedWord $Word
    $arguments = if ($Offered) { @('open-with', $VM, '-j') } else { @('open-with', $VM, '--apps', '-j') }
    $apps = @(Get-VMacCompletionJson vmacmctl $arguments)
    $sharing = @{}
    foreach ($app in $apps) {
        $name = Get-Text $app 'name'
        $sharing[$name] = 1 + [int]$sharing[$name]
    }
    foreach ($app in $apps) {
        $name = Get-Text $app 'name'
        $bundle = Get-Text $app 'bundle'
        if (-not $bundle) { continue }
        $value = if ($name -and $sharing[$name] -eq 1) { $name } else { $bundle }
        if ($value -like "$typed*") { New-VMacCompletion $value "$name ($bundle)" }
        elseif ($bundle -like "$typed*") { New-VMacCompletion $bundle $name }
    }
}

Register-ArgumentCompleter -ParameterName App -CommandName 'Open-VMacFile', 'Add-VMacOpenWith', 'Start-VMacApp' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacAppCompletion -Word $wordToComplete -VM (Get-VMacBoundName $fakeBoundParameters 'VMName')
}
Register-ArgumentCompleter -ParameterName App -CommandName 'Remove-VMacOpenWith' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    Get-VMacAppCompletion -Word $wordToComplete -VM (Get-VMacBoundName $fakeBoundParameters 'VMName') -Offered
}

Register-ArgumentCompleter -ParameterName From -CommandName 'Remove-VMacKeymapRule' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    # Your own rules, which are the ones to take away: of the app named before, or of every app.
    $typed = Get-VMacTypedWord $wordToComplete
    $app = Get-VMacBoundName $fakeBoundParameters 'App'
    $offered = @{}
    foreach ($rule in (Get-VMacCompletionJson vmacmctl @('keymap', '-j'))) {
        if (-not (Get-Field $rule 'own' $false)) { continue }
        $from = Get-Text $rule 'from'
        $where = Get-Text $rule 'app'
        if (($app -and $where -ne $app) -or $offered.ContainsKey($from) -or $from -notlike "$typed*") { continue }
        $offered[$from] = $true
        $to = Get-Text $rule 'to'
        $tip = if ($to) { "$from is $to in macOS" } else { "$from goes to macOS as it is" }
        if ($where) { $tip += ", in $where" }
        $note = Get-Text $rule 'note'
        if ($note) { $tip += ": $note" }
        New-VMacCompletion $from $tip
    }
}
Register-ArgumentCompleter -ParameterName App -CommandName 'Add-VMacKeymapRule', 'Remove-VMacKeymapRule' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    # For a new rule: the terminal apps, and the apps the keymap's rules name. To take one away:
    # the apps of your own rules.
    $typed = Get-VMacTypedWord $wordToComplete
    $ownOnly = $commandName -eq 'Remove-VMacKeymapRule'
    $offers = New-Object System.Collections.Generic.List[string]
    if (-not $ownOnly) { $offers.Add('terminals') }
    foreach ($rule in (Get-VMacCompletionJson vmacmctl @('keymap', '-j'))) {
        $app = Get-Text $rule 'app'
        if (-not $app -or $offers.Contains($app)) { continue }
        if ($ownOnly -and -not (Get-Field $rule 'own' $false)) { continue }
        $offers.Add($app)
    }
    foreach ($offer in $offers) {
        if ($offer -like "$typed*") { New-VMacCompletion $offer $(if ($offer -eq 'terminals') { 'The terminal apps' } else { $offer }) }
    }
}

function Get-VMacWslName {
    # The names of this PC's WSL distributions as Windows' registry has them. Tab starts no
    # distribution to ask it, and neither does the tools' own completion: "vmacmsrvctl wsl
    # status" starts each one.
    try {
        $all = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Lxss')
        if ($null -eq $all) { return }
        try {
            foreach ($id in $all.GetSubKeyNames()) {
                $one = $all.OpenSubKey($id)
                if ($null -eq $one) { continue }
                try {
                    $name = [string]$one.GetValue('DistributionName')
                    if ($name) { $name }
                }
                finally {
                    $one.Dispose()
                }
            }
        }
        finally {
            $all.Dispose()
        }
    }
    catch {
        # A registry that can't be read offers no names.
        return
    }
}

Register-ArgumentCompleter -ParameterName Distribution -CommandName 'Get-VMacWsl', 'Install-VMacWsl', 'Uninstall-VMacWsl' -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    $typed = Get-VMacTypedWord $wordToComplete
    foreach ($name in @(Get-VMacWslName | Sort-Object)) {
        if ($name -like "$typed*") { New-VMacCompletion $name }
    }
}

# ==================================================================================================
# What the module exports
# ==================================================================================================

# The cmdlets, as vMacM.psd1 lists them too: a test keeps the two lists the same.
Export-ModuleMember -Alias @() -Function @(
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
