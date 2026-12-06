# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

# Builds the programs of vMac-M from their source code and puts them into the dist folder. Build.cmd starts this.
# The compilers and everything else it needs go into one folder, which you can delete afterwards.
# -Tools builds vMac-M's programs for Windows, its tools for macOS and dist\tools.zip alone, with the compilers of the last whole build.
param([string]$Folder = (Split-Path $PSScriptRoot -Qualifier) + '\vmac-build', [switch]$Tools)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot

# Runs a program of the build: Invoke-Tool { & PROGRAM ARGUMENT... }. What it writes on its error output (curl's progress,
# rustup's and cargo's messages) stays a message: with 'Stop', Windows PowerShell would end the build at the first such line
# where the build's own output goes to a file or a pipe. The exit code tells whether it worked. The program runs in a script
# block because the arguments of a function would split options such as -p:Configuration=Release in two.
function Invoke-Tool([scriptblock]$Run) {
    $ErrorActionPreference = 'Continue'
    & $Run
}

function Get-Download([string]$Url, [string]$Hash, [string]$Algorithm = 'SHA256') {
    $name = [IO.Path]::GetFileName($Url)
    $file = "$Folder\downloads\$name"
    if (-not (Test-Path $file) -or (Get-FileHash $file -Algorithm $Algorithm).Hash -ne $Hash) {
        Write-Host "Downloading $name"
        Invoke-Tool { & "$env:SystemRoot\System32\curl.exe" --fail --location --retry 5 --output $file $Url }
        if ($LASTEXITCODE) { throw "Could not download $Url" }
        if ((Get-FileHash $file -Algorithm $Algorithm).Hash -ne $Hash) { throw "$name is not the expected file. Run this again." }
    }
    $file
}

# The .NET SDK builds vMac-M's programs for Windows, which run on the .NET Framework 4.8 that Windows brings.
function Get-DotNet {
    $dotnet = "$Folder\dotnet\dotnet.exe"
    if (-not (Test-Path $dotnet)) {
        $zip = Get-Download 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-win-x64.zip' `
            '330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a620bf95489d628e1ed6f5122401793ee4887cca4a019122361a1231497f632ee' SHA512
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        if (Test-Path "$Folder\dotnet.new") { Remove-Item "$Folder\dotnet.new" -Recurse }
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, "$Folder\dotnet.new")
        Move-Item "$Folder\dotnet.new" "$Folder\dotnet"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    # Its first start would add its tools folder to the user's PATH and make a development certificate.
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_HOME = "$Folder\home"
    $env:NUGET_PACKAGES = "$Folder\nuget"
    $dotnet
}

# A ZIP file whose entries carry one fixed date, so that the same files make the same archive.
function New-Zip([string]$Zip, [string]$From) {
    Add-Type -AssemblyName System.IO.Compression
    if (Test-Path $Zip) { Remove-Item $Zip }
    $stream = [IO.File]::Open($Zip, 'CreateNew')
    $archive = New-Object IO.Compression.ZipArchive $stream, ([IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem $From -Recurse -File | Sort-Object FullName) {
            $name = $file.FullName.Substring($From.Length + 1).Replace('\', '/')
            $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $out = $entry.Open()
            try { $bytes = [IO.File]::ReadAllBytes($file.FullName); $out.Write($bytes, 0, $bytes.Length) } finally { $out.Dispose() }
        }
    } finally { $archive.Dispose(); $stream.Dispose() }
    $hash = (Get-FileHash $Zip).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$Zip.sha256", "$hash *$([IO.Path]::GetFileName($Zip))`n")
}

# vMac-M's programs for Windows and its tools for macOS, as dist\tools.zip: Install.cmd puts them into data\bin.
function Build-Tools {
    $dotnet = Get-DotNet
    foreach ($project in 'vMac-M', 'vmacmctl', 'vmacmsrvctl', 'vMacService') {
        Invoke-Tool { & $dotnet build "$root\tools\$project\$project.csproj" -c Release -nologo -v q }
        if ($LASTEXITCODE) { throw "Could not build $project. The reason is above." }
    }
    $out = "$root\tools\out\Release"
    $pack = "$Folder\tools-package"
    if (Test-Path $pack) { Remove-Item $pack -Recurse }
    New-Item -ItemType Directory "$pack\guest" | Out-Null
    foreach ($file in 'vMac-M.exe', 'vmacmctl.exe', 'vmacmsrvctl.exe', 'vMacService.exe', 'VMacM.Core.dll') { Copy-Item "$out\$file" $pack }
    Get-ChildItem "$out\*.exe.config" | Copy-Item -Destination $pack
    Copy-Item "$root\tools\vMac-M\vmac-m.ico" "$pack\macos.ico"
    # Projects of the Mac (.macproj) import these; Install.cmd registers where they are.
    Copy-Item "$root\tools\MSBuild" "$pack\MSBuild" -Recurse
    # The extension of Visual Studio: only Visual Studio's own MSBuild builds a VSIX.
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $msbuild = if (Test-Path $vswhere) {
        Invoke-Tool { & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -version '[17.14,)' -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' } |
            Select-Object -First 1
    }
    if ($msbuild) {
        Invoke-Tool { & $msbuild "$root\tools\vMac-M.VisualStudio\vMac-M.VisualStudio.csproj" -restore -p:Configuration=Release -nologo -v:q }
        if ($LASTEXITCODE) { throw 'Could not build the extension of Visual Studio. The reason is above.' }
        Copy-Item "$root\tools\out\VisualStudio\Release\vMac-M.vsix" $pack
    } else {
        Write-Host 'Visual Studio 2022 or 2026 is not installed here, so dist\tools.zip has no extension of Visual Studio.' -ForegroundColor Yellow
    }
    Copy-Item "$Folder\guest\vmac-agent", "$Folder\guest\vmac-xcode", "$Folder\guest\vmac-docker", "$root\guest\mount-shares.sh",
        "$root\guest\com.vmac-m.agent.plist", "$root\guest\com.vmac-m.shares.plist", "$root\guest\com.vmac-m.docker.plist",
        "$root\macos\settings.sh" "$pack\guest"
    # The tools' version changes with any of their files: vMac-M then puts them into macOS again.
    $all = New-Object IO.MemoryStream
    foreach ($file in Get-ChildItem "$pack\guest" -File | Sort-Object Name) {
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        $all.Write($bytes, 0, $bytes.Length)
    }
    $digest = [Security.Cryptography.SHA256]::Create().ComputeHash($all.ToArray())
    $version = (Get-Content "$root\tools\Directory.Build.props" | Select-String '<Version>(.+)</Version>').Matches[0].Groups[1].Value
    $short = (($digest | ForEach-Object { $_.ToString('x2') }) -join '').Substring(0, 12)
    [IO.File]::WriteAllText("$pack\guest\version.txt", "$version-$short")
    New-Zip "$root\dist\tools.zip" $pack
    Write-Host "dist\tools.zip: $([int]((Get-Item "$root\dist\tools.zip").Length / 1KB)) KB, tools for macOS $version-$short"
}

try {
    if ($Folder -notmatch '^[A-Za-z]:\\[\x21-\x7e]+$') { throw "The build folder's path can't have spaces or special letters: $Folder" }
    if (-not [Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Build -lt 19041) {
        throw 'This needs Windows 11, or Windows 10 version 2004 or later.'
    }
    New-Item -ItemType Directory -Force "$Folder\downloads", "$root\dist" | Out-Null
    if ($Tools) {
        # The tools for macOS anew from their source, with the clang of the last whole build: a few seconds.
        $bash = "$Folder\msys64\usr\bin\bash.exe"
        if (-not (Test-Path $bash)) { throw 'The compilers are not there yet: run a whole build first.' }
        $env:MSYSTEM = 'CLANG64'
        $env:CHERE_INVOKING = '1'
        $env:HOME = "$Folder\home"
        Invoke-Tool { & $bash -l "$root/guest/build.sh".Replace('\', '/') "$Folder/guest".Replace('\', '/') }
        if ($LASTEXITCODE) { throw 'Could not build the tools for macOS. The reason is above.' }
        Build-Tools
        exit
    }

    # The compilers come from MSYS2, at the versions this was made with.
    $bash = "$Folder\msys64\usr\bin\bash.exe"
    if (-not (Test-Path $bash)) {
        $archive = Get-Download 'https://github.com/msys2/msys2-installer/releases/download/2026-11-20/msys2-base-x86_64-20261120.sfx.exe' `
            '4f6dadfdb2c9be5fc1938e30b635cb72bb4344c35e8b6fd225bc3250fcab5897'
        Invoke-Tool { & $archive -y "-o$Folder" } | Out-Null
        if (-not (Test-Path $bash)) { throw "Could not unpack $archive" }
    }
    $env:RUSTUP_HOME = "$Folder\rustup"
    $env:CARGO_HOME = "$Folder\cargo"
    if (-not (Test-Path "$Folder\cargo\bin\rustup.exe")) {
        $setup = Get-Download 'https://static.rust-lang.org/rustup/archive/1.29.3/x86_64-pc-windows-gnu/rustup-init.exe' `
            'f6289656ce42e1099f3cbc6f10ef6321dfde54773faf599dd36fd3b1f07d9103'
        Invoke-Tool { & $setup -y --quiet --no-modify-path --profile minimal --default-host x86_64-pc-windows-gnullvm --default-toolchain none }
        if ($LASTEXITCODE) { throw 'Could not install Rust.' }
    }

    $env:MSYSTEM = 'CLANG64'
    $env:CHERE_INVOKING = '1'
    $env:HOME = "$Folder\home" # MSYS2 makes it at its first start, and prepares itself.
    Invoke-Tool { & $bash -l "$PSScriptRoot/build.sh".Replace('\', '/') $Folder.Replace('\', '/') }
    if ($LASTEXITCODE) { throw 'The build stopped. The reason is above. Run this again to go on from there.' }

    Write-Host "`nBuilding vMac-M's programs for Windows" -ForegroundColor White
    Build-Tools
    Write-Host "`nDone. Install.cmd now installs what you built. You can delete $Folder." -ForegroundColor Green
} catch {
    Write-Host "`n$_" -ForegroundColor Red
    exit 1
}
