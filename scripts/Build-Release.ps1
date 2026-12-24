<#
.SYNOPSIS
    Builds and packages self-contained Windows x64 releases (Portable and Standard) for Autofiler II.

.DESCRIPTION
    Runs tests, optionally recompiles the native root launcher (Autofiler II.exe), publishes a
    self-contained win-x64 Release build, packages the Portable release (with portable.txt) and
    Standard release ZIP archives, and writes release/SHA256SUMS.txt.

.PARAMETER Version
    Target release version (for example "0.2.2" or "v0.2.2").
    When omitted, the <Version> element from src/Autofiler.App/Autofiler.App.csproj is used.

.PARAMETER PortableOnly
    Build and package only the portable release (AutofilerII-<version>-win-x64-portable.zip).

.PARAMETER SkipTests
    Skip running "dotnet test" before publishing (useful for quick local rebuilds).

.PARAMETER SkipLauncher
    Skip recompiling the root native launcher (Autofiler II.exe).

.PARAMETER OutputDir
    Output directory for staged folders, ZIP archives, and SHA256SUMS.txt (default: "release").

.EXAMPLE
    .\scripts\Build-Release.ps1
    Builds and packages both Portable and Standard releases using the version in Autofiler.App.csproj.

.EXAMPLE
    .\scripts\Build-Release.ps1 -PortableOnly -SkipTests
    Quickly rebuilds only the portable folder and ZIP without running tests.

.EXAMPLE
    .\scripts\Build-Release.ps1 -Version v0.2.3
    Builds and packages releases tagged with v0.2.3.
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$PortableOnly,
    [switch]$SkipTests,
    [switch]$SkipLauncher,
    [string]$OutputDir = "release"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    $appProject = Join-Path $repoRoot "src\Autofiler.App\Autofiler.App.csproj"
    $testsProject = Join-Path $repoRoot "tests\Autofiler.Tests\Autofiler.Tests.csproj"

    if (-not (Test-Path $appProject)) {
        throw "Could not find Autofiler.App.csproj at: $appProject"
    }

    # Resolve version from Autofiler.App.csproj if not provided
    if ([string]::IsNullOrWhiteSpace($Version)) {
        [xml]$csproj = Get-Content -Path $appProject -Raw
        $csprojVersion = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($csprojVersion)) {
            throw "Could not read <Version> from $appProject. Pass -Version explicitly."
        }
        $Version = $csprojVersion.Trim()
    }

    $tagVersion = if ($Version.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
        "v" + $Version.Substring(1)
    } else {
        "v" + $Version
    }

    $resolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) {
        $OutputDir
    } else {
        Join-Path $repoRoot $OutputDir
    }
    New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

    Write-Host "=== Autofiler II Release Builder ($tagVersion) ===" -ForegroundColor Cyan

    # 1. Run tests
    if (-not $SkipTests) {
        Write-Host "`n[1/5] Running Release test suite..." -ForegroundColor Yellow
        & dotnet test $testsProject -c Release
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet test failed with exit code $LASTEXITCODE."
        }
    } else {
        Write-Host "`n[1/5] Skipping tests (-SkipTests)." -ForegroundColor DarkGray
    }

    # 2. Rebuild root native launcher (Autofiler II.exe)
    if (-not $SkipLauncher) {
        $cscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
        $launcherSrc = Join-Path $repoRoot "src\Autofiler.Launcher\Program.cs"
        $launcherIcon = Join-Path $repoRoot "src\Autofiler.App\Assets\autofiler.ico"
        $launcherOut = Join-Path $repoRoot "Autofiler II.exe"

        if ((Test-Path $cscPath) -and (Test-Path $launcherSrc)) {
            Write-Host "`n[2/5] Rebuilding root launcher (Autofiler II.exe)..." -ForegroundColor Yellow
            & $cscPath /nologo /target:winexe /optimize+ /platform:anycpu `
                "/win32icon:$launcherIcon" `
                /reference:System.Windows.Forms.dll `
                "/out:$launcherOut" `
                $launcherSrc
            if ($LASTEXITCODE -ne 0) {
                throw "csc.exe failed while compiling Autofiler II.exe (exit code $LASTEXITCODE)."
            }
            $launcherVer = (Get-Item $launcherOut).VersionInfo.FileVersion
            Write-Host "      Compiled Autofiler II.exe (v$launcherVer)."
        } else {
            Write-Host "`n[2/5] Skipping root launcher rebuild (csc.exe or Program.cs not found)." -ForegroundColor DarkGray
        }
    } else {
        Write-Host "`n[2/5] Skipping root launcher rebuild (-SkipLauncher)." -ForegroundColor DarkGray
    }

    # 3. Publish self-contained win-x64 binaries
    $stdName = "AutofilerII-$tagVersion-win-x64"
    $portName = "AutofilerII-$tagVersion-win-x64-portable"
    $stdDir = Join-Path $resolvedOutputDir $stdName
    $portDir = Join-Path $resolvedOutputDir $portName
    $stdZip = "$stdDir.zip"
    $portZip = "$portDir.zip"

    Write-Host "`n[3/5] Publishing self-contained win-x64 Release binaries..." -ForegroundColor Yellow
    if (Test-Path $stdDir) { Remove-Item -Recurse -Force $stdDir }
    if (Test-Path $portDir) { Remove-Item -Recurse -Force $portDir }

    & dotnet publish $appProject `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $stdDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    # 4. Stage Portable folder and create ZIP archive(s)
    Write-Host "`n[4/5] Staging Portable release and creating ZIP archive(s)..." -ForegroundColor Yellow
    Copy-Item -Path $stdDir -Destination $portDir -Recurse -Force

    $portableMarkerText = @"
Autofiler II Portable Mode
When this file exists next to AutofilerII.exe, all settings, profiles, Prompt Library entries,
monitored folders, queue state, history, and portable AI provider API keys are stored locally
in .\data\autofiler.db alongside the application.

To switch back to standard per-user Windows storage (%LocalAppData%\AutofilerII\autofiler.db),
delete this file (and the data\ folder if you no longer want portable auto-detection).
"@
    Set-Content -Path (Join-Path $portDir "portable.txt") -Value $portableMarkerText -Encoding utf8

    if (Test-Path $portZip) { Remove-Item -Force $portZip }
    Compress-Archive -Path (Join-Path $portDir "*") -DestinationPath $portZip -Force

    $checksumLines = New-Object System.Collections.Generic.List[string]
    $portHash = (Get-FileHash -Path $portZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLines.Add("$portHash  $portName.zip")

    $artifacts = New-Object System.Collections.Generic.List[object]
    $portItem = Get-Item $portZip
    $artifacts.Add([PSCustomObject]@{
        Artifact = $portItem.Name
        SizeMB   = [Math]::Round($portItem.Length / 1MB, 2)
        SHA256   = $portHash
    })

    if ($PortableOnly) {
        Remove-Item -Recurse -Force $stdDir
    } else {
        if (Test-Path $stdZip) { Remove-Item -Force $stdZip }
        Compress-Archive -Path (Join-Path $stdDir "*") -DestinationPath $stdZip -Force
        $stdHash = (Get-FileHash -Path $stdZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $checksumLines.Add("$stdHash  $stdName.zip")

        $stdItem = Get-Item $stdZip
        $artifacts.Add([PSCustomObject]@{
            Artifact = $stdItem.Name
            SizeMB   = [Math]::Round($stdItem.Length / 1MB, 2)
            SHA256   = $stdHash
        })
    }

    # 5. Write SHA256SUMS.txt
    Write-Host "`n[5/5] Writing SHA256SUMS.txt..." -ForegroundColor Yellow
    $checksumPath = Join-Path $resolvedOutputDir "SHA256SUMS.txt"
    Set-Content -Path $checksumPath -Value $checksumLines -Encoding ascii

    Write-Host "`nRelease build complete! Artifacts in: $resolvedOutputDir" -ForegroundColor Green
    $artifacts | Format-Table -AutoSize
    Write-Host "Portable folder ready to run: $portDir" -ForegroundColor Cyan
}
finally {
    Pop-Location
}
