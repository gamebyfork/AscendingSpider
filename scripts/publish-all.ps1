
#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Version = "0.3.3"
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$project = Join-Path $repoRoot "src/AscendingSpider/AscendingSpider.csproj"
$assetsFile = Join-Path (Split-Path $project -Parent) "obj/project.assets.json"
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $repoRoot "artifacts"))
$releaseRoot = [IO.Path]::GetFullPath((Join-Path $artifactRoot "release/$Version"))
$artifactPrefix = $artifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $releaseRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Release output must stay under $artifactRoot"
}

function Assert-ReleasePath {
    param([Parameter(Mandatory = $true)][string]$Path)

    $fullPath = [IO.Path]::GetFullPath($Path)
    $releasePrefix = $releaseRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $fullPath.StartsWith($releasePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Generated output path escaped the release directory: $fullPath"
    }
}

if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Project not found: $project"
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK not found. Install the .NET 10 SDK and try again."
}

# ---------------------------------------------------------------------------
# Locate native NuGet package directories
# ---------------------------------------------------------------------------

function Get-NuGetPackageNativeDirectory {
    param(
        [Parameter(Mandatory = $true)]
        [object]$Assets,

        [Parameter(Mandatory = $true)]
        [string]$PackageName,

        [Parameter(Mandatory = $true)]
        [string]$Rid
    )

    $packageEntry = $Assets.libraries.PSObject.Properties |
        Where-Object {
            $_.Name -like "$PackageName/*"
        } |
        Select-Object -First 1

    if ($null -eq $packageEntry) {
        throw "Package $PackageName was not found in project.assets.json. Run dotnet restore and try again."
    }

    $version = $packageEntry.Name.Substring($PackageName.Length + 1)

    $relativePath = "$($PackageName.ToLowerInvariant())\$version\runtimes\$Rid\native"

    foreach ($folder in $Assets.packageFolders.PSObject.Properties) {
        $candidate = Join-Path $folder.Name $relativePath

        if (Test-Path -LiteralPath $candidate -PathType Container) {
            return $candidate
        }
    }

    throw "Native files for $PackageName ($Rid) were not found in the NuGet cache. Expected: $relativePath"
}

# ---------------------------------------------------------------------------
# Copy MonoGame native libraries
# ---------------------------------------------------------------------------

function Copy-MonoGameNativeLibraries {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Rid,

        [Parameter(Mandatory = $true)]
        [string]$Output
    )

    if (-not (Test-Path -LiteralPath $assetsFile -PathType Leaf)) {
        throw "NuGet assets file not found: $assetsFile. Run dotnet restore first."
    }

    $assets = Get-Content -LiteralPath $assetsFile -Raw |
        ConvertFrom-Json

    $packages = @(
        "MonoGame.Library.SDL",
        "MonoGame.Library.OpenAL"
    )

    foreach ($packageName in $packages) {
        $nativeDirectory = Get-NuGetPackageNativeDirectory `
            -Assets $assets `
            -PackageName $packageName `
            -Rid $Rid

        $nativeFiles = @(
            Get-ChildItem -LiteralPath $nativeDirectory -File
        )

        if ($nativeFiles.Count -eq 0) {
            throw "No native files found in $nativeDirectory"
        }

        foreach ($nativeFile in $nativeFiles) {
            $destination = Join-Path $Output $nativeFile.Name

            Copy-Item `
                -LiteralPath $nativeFile.FullName `
                -Destination $destination `
                -Force

            Write-Host "Native dependency copied: $($nativeFile.Name)" `
                -ForegroundColor DarkGreen
        }
    }

    $requiredFiles = switch ($Rid) {
        "win-x64" {
            @(
                "SDL2.dll",
                "openal.dll"
            )
        }

        "linux-x64" {
            @(
                "libSDL2-2.0.so.0",
                "libopenal.so"
            )
        }

        default {
            throw "Unsupported runtime identifier: $Rid"
        }
    }

    foreach ($requiredFile in $requiredFiles) {
        $requiredPath = Join-Path $Output $requiredFile

        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            throw "Required native library is missing for $Rid`: $requiredFile. Archive will not be created."
        }
    }
}

# ---------------------------------------------------------------------------
# Create Linux launcher
# ---------------------------------------------------------------------------

function Write-Utf8UnixText {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$Content
    )

    $normalized = $Content.Replace("`r`n", "`n").Replace("`r", "`n")
    $normalized = $normalized.TrimStart([char[]]@([char]13, [char]10))
    [IO.File]::WriteAllText($Path, $normalized + "`n", [Text.UTF8Encoding]::new($false))
}

function Add-LinuxLauncher {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Output
    )

    $launcher = @'
#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

export LD_LIBRARY_PATH="$SCRIPT_DIR${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"

exec "$SCRIPT_DIR/AscendingSpider" "$@"
'@

    # UTF-8 without BOM and LF endings keep the shebang usable on Linux.
    Write-Utf8UnixText -Path (Join-Path $Output "run.sh") -Content $launcher
}

# ---------------------------------------------------------------------------
# Create Linux TAR.GZ archive
# ---------------------------------------------------------------------------

function New-TarGzArchive {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Output,

        [Parameter(Mandatory = $true)]
        [string]$Archive
    )

    Write-TarGzArchive `
        -Root $Output `
        -Archive $Archive `
        -ExecutableFiles @("AscendingSpider", "run.sh")
}

function Write-TarGzArchive {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Root,

        [Parameter(Mandatory = $true)]
        [string]$Archive,

        [string[]]$ExecutableFiles = @()
    )

    $rootPath = (Resolve-Path -LiteralPath $Root).Path.TrimEnd([IO.Path]::DirectorySeparatorChar)
    $archiveStream = [IO.File]::Create($Archive)
    $gzipStream = [IO.Compression.GZipStream]::new(
        $archiveStream,
        [IO.Compression.CompressionLevel]::Optimal,
        $true)
    $tarWriter = [System.Formats.Tar.TarWriter]::new(
        $gzipStream,
        [System.Formats.Tar.TarEntryFormat]::Pax,
        $true)

    try {
        $items = Get-ChildItem -LiteralPath $rootPath -Force -Recurse |
            Sort-Object { $_.FullName.Length }, FullName

        foreach ($item in $items) {
            $relativePath = [IO.Path]::GetRelativePath($rootPath, $item.FullName).Replace('\', '/')
            $isDirectory = $item.PSIsContainer
            $entryName = if ($isDirectory) { "$relativePath/" } else { $relativePath }
            $entryType = if ($isDirectory) {
                [System.Formats.Tar.TarEntryType]::Directory
            }
            else {
                [System.Formats.Tar.TarEntryType]::RegularFile
            }

            $entry = [System.Formats.Tar.PaxTarEntry]::new($entryType, $entryName)
            $entry.Uid = 0
            $entry.Gid = 0
            $entry.ModificationTime = [DateTimeOffset]::UnixEpoch

            $mode = [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor `
                [IO.UnixFileMode]::GroupRead -bor [IO.UnixFileMode]::OtherRead

            if ($isDirectory -or $ExecutableFiles -contains $relativePath) {
                $mode = $mode -bor [IO.UnixFileMode]::UserExecute `
                    -bor [IO.UnixFileMode]::GroupExecute `
                    -bor [IO.UnixFileMode]::OtherExecute
            }

            $entry.Mode = $mode

            if (-not $isDirectory) {
                $entry.DataStream = [IO.File]::OpenRead($item.FullName)
            }

            try {
                $tarWriter.WriteEntry($entry)
            }
            finally {
                if ($entry.DataStream -and $entry.DataStream.CanRead) {
                    $entry.DataStream.Dispose()
                }
            }
        }
    }
    finally {
        $tarWriter.Dispose()
        $gzipStream.Dispose()
        $archiveStream.Dispose()
    }
}

function Write-ArArchive {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Archive,

        [Parameter(Mandatory = $true)]
        [object[]]$Members
    )

    $stream = [IO.File]::Create($Archive)
    try {
        $magic = [Text.Encoding]::ASCII.GetBytes("!<arch>`n")
        $stream.Write($magic, 0, $magic.Length)

        foreach ($member in $Members) {
            [byte[]]$contents = [IO.File]::ReadAllBytes($member.Path)
            $header = "{0,-16}{1,-12}{2,-6}{3,-6}{4,-8}{5,-10}" -f `
                "$($member.Name)/", "0", "0", "0", "100644", $contents.Length
            $header += [char]0x60 + "`n"

            [byte[]]$headerBytes = [Text.Encoding]::ASCII.GetBytes($header)
            if ($headerBytes.Length -ne 60) {
                throw "Invalid ar header length for $($member.Name)."
            }

            $stream.Write($headerBytes, 0, $headerBytes.Length)
            $stream.Write($contents, 0, $contents.Length)
            if (($contents.Length % 2) -ne 0) {
                $stream.WriteByte(10)
            }
        }
    }
    finally {
        $stream.Dispose()
    }
}

function New-LinuxDebPackage {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PublishOutput,

        [Parameter(Mandatory = $true)]
        [string]$PackagePath,

        [Parameter(Mandatory = $true)]
        [string]$PackageVersion
    )

    $stage = Join-Path $releaseRoot ".linux-deb-stage"
    Assert-ReleasePath -Path $stage
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }

    $controlRoot = Join-Path $stage "control"
    $dataRoot = Join-Path $stage "data"
    $appRoot = Join-Path $dataRoot "opt/ascending-spider"
    $binRoot = Join-Path $dataRoot "usr/bin"
    $desktopRoot = Join-Path $dataRoot "usr/share/applications"
    New-Item -ItemType Directory -Force -Path $controlRoot, $appRoot, $binRoot, $desktopRoot | Out-Null

    $control = @"
Package: ascendingspider
Version: $PackageVersion
Section: games
Priority: optional
Architecture: amd64
Maintainer: game by fork
Depends: libc6 (>= 2.28), libgcc-s1, libstdc++6, libgl1, libasound2 | libasound2t64, libpulse0, libx11-6, libxext6, libxrandr2, libxi6, libxcursor1, libxkbcommon0, libudev1
Description: Spider solitaire game built with MonoGame
 A desktop Spider solitaire game with one-suit and two-suit play modes.
"@
    Write-Utf8UnixText -Path (Join-Path $controlRoot "control") -Content $control

    $postInstall = @'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications || true
fi
exit 0
'@
    $postRemove = @'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications || true
fi
exit 0
'@
    Write-Utf8UnixText -Path (Join-Path $controlRoot "postinst") -Content $postInstall
    Write-Utf8UnixText -Path (Join-Path $controlRoot "postrm") -Content $postRemove

    Copy-Item -Path (Join-Path $PublishOutput "*") -Destination $appRoot -Recurse -Force

    $launcher = @'
#!/bin/sh
set -eu
APP_DIR="/opt/ascending-spider"
export LD_LIBRARY_PATH="$APP_DIR${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
exec "$APP_DIR/AscendingSpider" "$@"
'@
    Write-Utf8UnixText -Path (Join-Path $binRoot "ascending-spider") -Content $launcher

    $desktopEntry = @'
[Desktop Entry]
Type=Application
Name=Ascending Spider
Comment=Spider solitaire
Exec=/usr/bin/ascending-spider
Icon=applications-games
Terminal=false
Categories=Game;CardGame;
'@
    Write-Utf8UnixText -Path (Join-Path $desktopRoot "ascending-spider.desktop") -Content $desktopEntry

    $debianBinary = Join-Path $stage "debian-binary"
    [IO.File]::WriteAllText($debianBinary, "2.0`n", [Text.Encoding]::ASCII)
    $controlArchive = Join-Path $stage "control.tar.gz"
    $dataArchive = Join-Path $stage "data.tar.gz"
    $temporaryPackage = "$PackagePath.tmp"
    Assert-ReleasePath -Path $temporaryPackage

    try {
        Write-TarGzArchive -Root $controlRoot -Archive $controlArchive -ExecutableFiles @("postinst", "postrm")
        Write-TarGzArchive -Root $dataRoot -Archive $dataArchive -ExecutableFiles @(
            "opt/ascending-spider/AscendingSpider",
            "usr/bin/ascending-spider")

        Write-ArArchive -Archive $temporaryPackage -Members @(
            [pscustomobject]@{ Name = "debian-binary"; Path = $debianBinary },
            [pscustomobject]@{ Name = "control.tar.gz"; Path = $controlArchive },
            [pscustomobject]@{ Name = "data.tar.gz"; Path = $dataArchive })

        if (Test-Path -LiteralPath $PackagePath) {
            Remove-Item -LiteralPath $PackagePath -Force
        }
        Move-Item -LiteralPath $temporaryPackage -Destination $PackagePath
    }
    finally {
        if (Test-Path -LiteralPath $temporaryPackage) {
            Remove-Item -LiteralPath $temporaryPackage -Force
        }
        if (Test-Path -LiteralPath $stage) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
    }

    Write-Host "Linux installer created: $PackagePath" -ForegroundColor Green
}

function New-WindowsInstaller {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PortableArchive,

        [Parameter(Mandatory = $true)]
        [string]$InstallerPath,

        [Parameter(Mandatory = $true)]
        [string]$PackageVersion
    )

    $compilerCandidates = @(
        (Join-Path $env:WINDIR "Microsoft.NET/Framework64/v4.0.30319/csc.exe"),
        (Join-Path $env:WINDIR "Microsoft.NET/Framework/v4.0.30319/csc.exe")
    )
    $compiler = $compilerCandidates |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        Select-Object -First 1
    if (-not $compiler) {
        throw "The Windows .NET Framework compiler is unavailable."
    }

    $stage = Join-Path $releaseRoot ".windows-installer-stage"
    Assert-ReleasePath -Path $stage
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    try {
        $source = Join-Path $repoRoot "scripts/windows-installer/WindowsInstaller.cs"
        $stagedInstaller = Join-Path $stage "AscendingSpiderInstaller.exe"
        $parsedVersion = [version]$PackageVersion
        $assemblyVersion = if ($parsedVersion.Revision -lt 0) {
            "$($parsedVersion).0"
        }
        else {
            $parsedVersion.ToString()
        }
        $assemblyInfo = Join-Path $stage "AssemblyVersionInfo.cs"
        $assemblyInfoText = @"
[assembly: System.Reflection.AssemblyVersion("$assemblyVersion")]
[assembly: System.Reflection.AssemblyFileVersion("$assemblyVersion")]
[assembly: System.Reflection.AssemblyInformationalVersion("$PackageVersion")]
"@
        [IO.File]::WriteAllText($assemblyInfo, $assemblyInfoText, [Text.UTF8Encoding]::new($false))
        $compilerArgs = @(
            "/nologo",
            "/target:winexe",
            "/platform:x64",
            "/out:$stagedInstaller",
            "/resource:$PortableArchive,AscendingSpider.Payload.zip",
            "/reference:System.IO.Compression.dll",
            $source,
            $assemblyInfo
        )

        & $compiler @compilerArgs
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $stagedInstaller -PathType Leaf)) {
            throw "The Windows installer compiler failed (exit code $LASTEXITCODE)."
        }

        Copy-Item -LiteralPath $stagedInstaller -Destination $InstallerPath -Force
    }
    finally {
        if (Test-Path -LiteralPath $stage) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
    }

    Write-Host "Windows installer created: $InstallerPath" -ForegroundColor Green
}

# ---------------------------------------------------------------------------
# Publish one runtime
# ---------------------------------------------------------------------------

function Publish-Runtime {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Rid,

        [Parameter(Mandatory = $true)]
        [string]$ExecutableName
    )

    $output = Join-Path $releaseRoot ".publish-$Rid"

    $archiveExtension = if ($Rid -eq "linux-x64") {
        "tar.gz"
    }
    else {
        "zip"
    }

    $archive = Join-Path `
        $releaseRoot `
        "AscendingSpider-$Version-$Rid-portable.$archiveExtension"

    $installer = if ($Rid -eq "linux-x64") {
        Join-Path $releaseRoot "AscendingSpider-$Version-linux-x64.deb"
    }
    else {
        Join-Path $releaseRoot "AscendingSpider-$Version-win-x64-setup.exe"
    }

    Assert-ReleasePath -Path $output
    Assert-ReleasePath -Path $archive
    Assert-ReleasePath -Path $installer

    # Clean previous output.
    if (Test-Path -LiteralPath $output) {
        Remove-Item -LiteralPath $output -Recurse -Force
    }

    if (Test-Path -LiteralPath $archive) {
        Remove-Item -LiteralPath $archive -Force
    }

    if (Test-Path -LiteralPath $installer) {
        Remove-Item -LiteralPath $installer -Force
    }

    New-Item -ItemType Directory -Force -Path $output | Out-Null

    Write-Host "`n=== Publishing $Rid ===" -ForegroundColor Cyan

    $publishArgs = @(
        "publish",
        "--disable-build-servers",
        "-m:1",
        "-nr:false",
        $project,
        "--configuration", "Release",
        "--runtime", $Rid,
        "--self-contained", "true",
        "--output", $output,
        "--nologo",

        "-p:Version=$Version",
        "-p:AssemblyVersion=$Version.0",
        "-p:FileVersion=$Version.0",
        "-p:InformationalVersion=$Version",

        "-p:PublishSingleFile=false",
        "-p:IncludeNativeLibrariesForSelfExtract=false",
        "-p:PublishTrimmed=false",
        "-p:PublishReadyToRun=false",
        "-p:TieredCompilation=false",
        "-p:UseAppHost=true",
        "-p:NuGetAudit=false",
        "-p:RestoreIgnoreFailedSources=true",
        "-p:RestoreRetryCount=0",
        "-p:DebugType=None",
        "-p:DebugSymbols=false"
    )

    & dotnet @publishArgs

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE for $Rid"
    }

    $executable = Join-Path $output $ExecutableName

    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "Executable was not created: $executable"
    }

    # Copy SDL2 and OpenAL native libraries.
    Copy-MonoGameNativeLibraries -Rid $Rid -Output $output

    # MonoGame ContentManager loads XNB files from Content.
    $contentDir = Join-Path $output "Content"

    if (-not (Test-Path -LiteralPath $contentDir -PathType Container)) {
        throw "Content directory is missing from $Rid publish output. Archive will not be created."
    }

    $xnbCount = @(
        Get-ChildItem `
            -LiteralPath $contentDir `
            -Recurse `
            -File `
            -Filter "*.xnb"
    ).Count

    if ($xnbCount -eq 0) {
        throw "No XNB files found in $contentDir. Archive will not be created."
    }

    # Create Linux launcher and TAR.GZ.
    if ($Rid -eq "linux-x64") {
        Add-LinuxLauncher -Output $output

        New-TarGzArchive `
            -Output $output `
            -Archive $archive

        New-LinuxDebPackage `
            -PublishOutput $output `
            -PackagePath $installer `
            -PackageVersion $Version
    }
    else {
        # Portable users can extract the ZIP without installing the game.
        Compress-Archive `
            -Path (Join-Path $output "*") `
            -DestinationPath $archive `
            -CompressionLevel Optimal

        New-WindowsInstaller `
            -PortableArchive $archive `
            -InstallerPath $installer `
            -PackageVersion $Version
    }

    Write-Host ""
    Remove-Item -LiteralPath $output -Recurse -Force

    Write-Host "Runtime: $Rid" -ForegroundColor Cyan
    Write-Host "Native dependencies: verified"
    Write-Host "Content assets: $xnbCount XNB file(s)"
    Write-Host "Archive: $archive" -ForegroundColor Green
    Write-Host "Installer: $installer" -ForegroundColor Green
}

# ---------------------------------------------------------------------------
# Publish all supported runtimes
# ---------------------------------------------------------------------------

New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null

Publish-Runtime `
    -Rid "win-x64" `
    -ExecutableName "AscendingSpider.exe"

Publish-Runtime `
    -Rid "linux-x64" `
    -ExecutableName "AscendingSpider"

Write-Host ""
Write-Host "Release packages created in: $releaseRoot" -ForegroundColor Green

Write-Host ""
Write-Host "Windows: install with the Setup EXE or extract the portable ZIP."
Write-Host "Linux: install the DEB package or extract the TAR.GZ and run ./run.sh."
