<#
.SYNOPSIS
    Builds the ZipFlash release artifacts locally: portable ZIP, Inno Setup installer, and SHA256SUMS.txt.

.DESCRIPTION
    Runs the Core tests (unless -SkipTests), builds the Windows 11 shell extension and its sparse
    package (shell\build-shell.ps1 -> dist\shell\integration, copied to dist\portable\integration),
    publishes the WPF app as a self-contained single-file win-x64 build into dist\portable, assembles
    the portable package in dist\ZipFlash-<Version>-win-x64-portable (with portable.flag, integration\
    and the documentation files), zips it, compiles installer\zipflash.iss with Inno Setup 6, and writes
    dist\SHA256SUMS.txt.

    The installer is also written as dist\WinZip-<Version>-win-x64-setup.exe (byte-identical). WinZip
    1.0/1.1 updaters only recognize assets whose names start with "WinZip-", so this compatibility copy
    lets existing WinZip installations discover and install the renamed ZipFlash release.

.PARAMETER Version
    Release version, for example 1.1.1. A leading "v" is stripped.

.PARAMETER SkipTests
    Skip running the ZipFlash.Core test suite.

.PARAMETER InnoSetup
    Path to ISCC.exe (Inno Setup 6 compiler). Defaults to the per-user Inno Setup 6 install location.

.EXAMPLE
    pwsh -File scripts\build-release.ps1 -Version 1.1.1

.EXAMPLE
    pwsh -File scripts\build-release.ps1 -Version 1.1.1 -SkipTests
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Version = "1.1.1",
    [switch]$SkipTests,
    [string]$InnoSetup = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Step {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host "`n==> $Message" -ForegroundColor Cyan
}

# --- Paths -------------------------------------------------------------------
$repoRoot     = Split-Path -Parent $PSScriptRoot
$distDir      = Join-Path $repoRoot "dist"
$publishDir   = Join-Path $distDir "portable"
$appProject   = Join-Path $repoRoot "src\ZipFlash.App\ZipFlash.App.csproj"
$testsProject = Join-Path $repoRoot "tests\ZipFlash.Core.Tests\ZipFlash.Core.Tests.csproj"
$issScript    = Join-Path $repoRoot "installer\zipflash.iss"
$shellBuild   = Join-Path $repoRoot "shell\build-shell.ps1"
$shellInteg   = Join-Path $distDir "shell\integration"
$shellFiles   = @(
    "ZipFlash.ShellExtension.dll", "AppxManifest.xml", "ZipFlash.ShellExtension.msix", "ZipFlash.ShellExtension.cer",
    "Assets\StoreLogo.png", "Assets\Square150x150Logo.png", "Assets\Square44x44Logo.png"
)

$Version = $Version.Trim() -replace '^[vV]', ''
if ($Version -notmatch '^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$') {
    throw "Invalid version '$Version'. Expected a semantic version such as 1.0.0."
}

$portableName = "ZipFlash-$Version-win-x64-portable"
$portableDir  = Join-Path $distDir $portableName
$portableZip  = Join-Path $distDir "$portableName.zip"
$setupName    = "ZipFlash-$Version-win-x64-setup.exe"
$setupExe     = Join-Path $distDir $setupName
$legacySetupName = "WinZip-$Version-win-x64-setup.exe"
$legacySetupExe  = Join-Path $distDir $legacySetupName
$checksums       = Join-Path $distDir "SHA256SUMS.txt"

# --- Preflight ---------------------------------------------------------------
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET SDK ('dotnet') was not found on PATH."
}
foreach ($requiredPath in @($appProject, $testsProject, $issScript, $shellBuild)) {
    if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
        throw "Required file not found: $requiredPath"
    }
}

$iscc = $InnoSetup
if (-not (Test-Path -LiteralPath $iscc -PathType Leaf)) {
    foreach ($candidate in @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe"
    )) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $iscc = $candidate; break }
    }
}
if (-not (Test-Path -LiteralPath $iscc -PathType Leaf)) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) {
        $iscc = $cmd.Source
    } else {
        throw "ISCC.exe not found at '$InnoSetup'. Install Inno Setup 6 (https://jrsoftware.org/isdl.php) or pass -InnoSetup <path-to-ISCC.exe>."
    }
}

# Let the Core tests find the bundled 7-Zip engine (they also walk up to tools\7zip\7z.exe).
if ([string]::IsNullOrWhiteSpace($env:ZIPFLASH_7Z)) {
    $env:ZIPFLASH_7Z = Join-Path $repoRoot "tools\7zip\7z.exe"
}

Push-Location $repoRoot
try {
    Write-Host "ZipFlash $Version release build" -ForegroundColor White
    Write-Host "Repository: $repoRoot"
    Write-Host "ISCC:       $iscc"

    # --- 1. Tests ------------------------------------------------------------
    if (-not $SkipTests) {
        Write-Step "Running tests"
        & dotnet test $testsProject -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE." }
    } else {
        Write-Host "`n==> Skipping tests (-SkipTests)" -ForegroundColor Yellow
    }

    # --- 1b. Windows 11 shell extension (DLL + sparse MSIX package) ----------
    Write-Step "Building the Windows 11 shell extension (shell\build-shell.ps1 -Version $Version)"
    & $shellBuild -Version $Version
    if ($LASTEXITCODE -ne 0) { throw "shell\build-shell.ps1 failed with exit code $LASTEXITCODE." }
    foreach ($name in $shellFiles) {
        $path = Join-Path $shellInteg $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Shell extension output is missing $name (expected at $path)."
        }
    }

    # --- 2. Publish ----------------------------------------------------------
    Write-Step "Publishing ZipFlash $Version to dist\portable (win-x64, self-contained, single-file)"
    if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    & dotnet publish $appProject -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=false `
        -p:PublishReadyToRun=true `
        -p:DebugType=none `
        "-p:Version=$Version" `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    # No debug symbols in release artifacts.
    Get-ChildItem -LiteralPath $publishDir -Filter *.pdb -File -ErrorAction SilentlyContinue | Remove-Item -Force

    # Safety net: with PublishSingleFile + IncludeNativeLibrariesForSelfExtract, the 7z Content items
    # are absorbed into ZipFlash.exe unless ZipFlash.App.csproj marks them ExcludeFromSingleFile="true".
    # Restore them from tools\7zip so the portable package and installer stay complete.
    foreach ($name in @("7z.exe", "7z.dll", "7zip-License.txt")) {
        $dest = Join-Path $publishDir $name
        if (-not (Test-Path -LiteralPath $dest -PathType Leaf)) {
            $sourceName = if ($name -eq "7zip-License.txt") { "License.txt" } else { $name }
            Copy-Item -LiteralPath (Join-Path $repoRoot "tools\7zip\$sourceName") -Destination $dest -Force
            Write-Warning "dist\portable\$name was missing from the publish output; copied it from tools\7zip. Add ExcludeFromSingleFile=`"true`" to the 7z Content items in src\ZipFlash.App\ZipFlash.App.csproj so 7z is not bundled into ZipFlash.exe."
        }
    }

    foreach ($name in @("ZipFlash.exe", "7z.exe", "7z.dll", "7zip-License.txt")) {
        $path = Join-Path $publishDir $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Publish output is missing $name (expected at $path). Check the Content items in src\ZipFlash.App\ZipFlash.App.csproj."
        }
    }

    # Windows 11 modern context menu: ZipFlash.exe + integration\ (shell extension DLL, sparse package,
    # manifest, assets, public certificate). The signing key (dist\shell\*.pfx) is intentionally NOT copied.
    Write-Step "Copying the shell extension into dist\portable\integration"
    $portableIntegration = Join-Path $publishDir "integration"
    if (Test-Path -LiteralPath $portableIntegration) { Remove-Item -LiteralPath $portableIntegration -Recurse -Force }
    Copy-Item -LiteralPath $shellInteg -Destination $portableIntegration -Recurse -Force
    foreach ($name in $shellFiles) {
        $path = Join-Path $portableIntegration $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "dist\portable\integration is missing $name (expected at $path)."
        }
    }
    if (Get-ChildItem -LiteralPath $portableIntegration -Filter *.pfx -File -ErrorAction SilentlyContinue) {
        throw "dist\portable\integration must not contain a signing key (*.pfx)."
    }

    # --- 3. Assemble portable folder -----------------------------------------
    Write-Step "Assembling portable folder dist\$portableName"
    if (Test-Path -LiteralPath $portableDir) { Remove-Item -LiteralPath $portableDir -Recurse -Force }
    New-Item -ItemType Directory -Path $portableDir -Force | Out-Null
    Get-ChildItem -LiteralPath $publishDir -Force | Copy-Item -Destination $portableDir -Recurse -Force

    # Presence of portable.flag switches ZipFlash to portable mode (settings.json next to the exe).
    New-Item -ItemType File -Path (Join-Path $portableDir "portable.flag") -Force | Out-Null

    foreach ($doc in @("README.md", "LICENSE", "THIRD-PARTY-NOTICES.md")) {
        $sourceDoc = Join-Path $repoRoot $doc
        if (-not (Test-Path -LiteralPath $sourceDoc -PathType Leaf)) { throw "Required repository file is missing: $sourceDoc" }
        Copy-Item -LiteralPath $sourceDoc -Destination $portableDir -Force
    }

    # --- 4. Zip (contents at archive root, no wrapping folder) ---------------
    Write-Step "Creating portable archive dist\$portableName.zip"
    Add-Type -AssemblyName System.IO.Compression.ZipFile
    if (Test-Path -LiteralPath $portableZip) { Remove-Item -LiteralPath $portableZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $portableDir,
        $portableZip,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    # --- 5. Installer (reads dist\portable, which must still exist) ----------
    Write-Step "Compiling installer dist\$setupName"
    if (Test-Path -LiteralPath $setupExe) { Remove-Item -LiteralPath $setupExe -Force }
    & $iscc $issScript "/DAppVersion=$Version"
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }
    if (-not (Test-Path -LiteralPath $setupExe -PathType Leaf)) { throw "Installer was not produced at $setupExe." }

    # Compatibility copy for WinZip 1.0/1.1 updaters, which only recognize "WinZip-*" asset names.
    Write-Step "Writing legacy updater bridge $legacySetupName"
    Copy-Item -LiteralPath $setupExe -Destination $legacySetupExe -Force
    if ((Get-FileHash -LiteralPath $setupExe -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $legacySetupExe -Algorithm SHA256).Hash) {
        throw "Legacy compatibility installer does not match $setupName."
    }

    # --- 6. Checksums --------------------------------------------------------
    Write-Step "Writing dist\SHA256SUMS.txt"
    $hashLines = foreach ($artifact in @($portableZip, $setupExe, $legacySetupExe)) {
        $hash = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $(Split-Path -Leaf $artifact)"
    }
    # LF line endings + lowercase hex so the file verifies with sha256sum -c on any OS.
    [System.IO.File]::WriteAllText($checksums, (($hashLines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))

    # --- 7. Summary ----------------------------------------------------------
    Write-Host "`nRelease artifacts:" -ForegroundColor Green
    foreach ($artifact in @($portableZip, $setupExe, $legacySetupExe, $checksums)) {
        $item = Get-Item -LiteralPath $artifact
        Write-Host ("  {0,-46} {1,10:N2} MB" -f $item.Name, ($item.Length / 1MB))
    }
    Write-Host "`nSHA256:"
    foreach ($line in $hashLines) { Write-Host "  $line" }
    Write-Host "`nDone. Artifacts are in $distDir" -ForegroundColor Green
}
finally {
    Pop-Location
}
