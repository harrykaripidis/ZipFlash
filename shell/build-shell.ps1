<#
.SYNOPSIS
    Builds the ZipFlash Windows 11 shell extension (ZipFlash.ShellExtension.dll) and its sparse MSIX package.

.DESCRIPTION
    Compiles shell\ZipFlashShellExt\ZipFlashShellExt.cpp with MSVC (x64), stages the integration layout,
    packs ZipFlash.ShellExtension.msix with makeappx (/nv, sparse package), and signs it with a
    self-signed code-signing certificate whose subject matches the manifest Publisher.

    Output layout (default: dist\shell, which is git-ignored):

      dist\shell\
        ZipFlash.ShellExtension.pfx              signing key (never ship this file)
        integration\                           copied to <app>\integration (installer / portable zip)
          ZipFlash.ShellExtension.dll            x64 in-proc COM server (IExplorerCommand)
          AppxManifest.xml                     sparse package manifest (loose registration)
          ZipFlash.ShellExtension.msix           signed sparse package (Add-AppxPackage -Path)
          ZipFlash.ShellExtension.cer            public signing certificate
          Assets\StoreLogo.png
          Assets\Square150x150Logo.png
          Assets\Square44x44Logo.png

    The manifest references payload files relative to an external location (the folder containing
    ZipFlash.exe): ZipFlash.exe, integration\ZipFlash.ShellExtension.dll and integration\Assets\*.png.

    Requires: Windows 10 SDK (makeappx.exe, signtool.exe) and an MSVC x64 build tools installation
    (Visual Studio 2019/2022/2026 Build Tools or VS Code with the C++ workload). No admin rights are needed.

.PARAMETER Version
    Product version (default 1.1.0). Converted to the four-part package version x.y.z.0.

.PARAMETER OutputDir
    Output folder. Defaults to <repo>\dist\shell.

.EXAMPLE
    pwsh -NoProfile -File shell\build-shell.ps1

.EXAMPLE
    pwsh -NoProfile -File shell\build-shell.ps1 -Version 1.1.1
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Version = "1.1.1",
    [string]$OutputDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Step {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function ConvertTo-PackageVersion {
    param([Parameter(Mandatory)][string]$Value)
    $clean = ($Value.Trim() -replace '^[vV]', '') -replace '[-+].*$', ''
    if ($clean -notmatch '^\d+(\.\d+){0,3}$') {
        throw "Invalid version '$Value'. Expected a version such as 1.1.0."
    }
    $parts = @($clean.Split('.') | ForEach-Object { [int]$_ })
    if ($parts.Count -lt 4) { $parts += @(0) * (4 - $parts.Count) }
    foreach ($part in $parts) {
        if ($part -lt 0 -or $part -gt 65535) { throw "Version part $part in '$Value' is outside the MSIX range 0-65535." }
    }
    if ($parts[3] -eq 0 -and $parts[0] -eq 0 -and $parts[1] -eq 0 -and $parts[2] -eq 0) {
        throw "Version '$Value' must not be 0.0.0.0."
    }
    return ($parts -join '.')
}

function Find-VsDevCmd {
    $candidates = [System.Collections.Generic.List[string]]::new()

    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        try {
            $installPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null | Select-Object -First 1
            if ($installPath) { $candidates.Add((Join-Path $installPath "Common7\Tools\VsDevCmd.bat")) }
        } catch { }
    }

    $roots = @(
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio",
        "$env:ProgramFiles\Microsoft Visual Studio"
    )
    foreach ($root in $roots) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }
        foreach ($vsDir in Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending) {
            foreach ($edition in @("BuildTools", "Community", "Professional", "Enterprise", "Preview")) {
                $candidates.Add((Join-Path $vsDir.FullName "Common7\Tools\VsDevCmd.bat"))
            }
        }
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    return $null
}

function Find-SdkTool {
    param([Parameter(Mandatory)][string]$Name)
    $kitsBin = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kitsBin -PathType Container) {
        $versions = Get-ChildItem -LiteralPath $kitsBin -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
            Sort-Object { [version]$_.Name } -Descending
        foreach ($version in $versions) {
            $candidate = Join-Path $version.FullName "x64\$Name"
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
    }
    $command = Get-Command $Name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    return $null
}

# --- Paths -------------------------------------------------------------------
$repoRoot       = Split-Path -Parent $PSScriptRoot
$sourceDir      = Join-Path $PSScriptRoot "ZipFlashShellExt"
$packageDir     = Join-Path $PSScriptRoot "package"
$assetsDir      = Join-Path $repoRoot "assets"
$manifestSource = Join-Path $packageDir "AppxManifest.xml"
$sourceFile     = Join-Path $sourceDir "ZipFlashShellExt.cpp"
$defFile        = Join-Path $sourceDir "ZipFlashShellExt.def"

if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot "dist\shell" }
$outDir = [System.IO.Path]::GetFullPath($OutputDir)
$integrationDir = Join-Path $outDir "integration"
$objDir         = Join-Path $outDir "obj"
$pkgLayoutDir   = Join-Path $outDir "pkg-layout"

$packageVersion = ConvertTo-PackageVersion $Version

Write-Host "ZipFlash shell extension $Version (package version $packageVersion)" -ForegroundColor White

foreach ($required in @($sourceFile, $defFile, $manifestSource,
                        (Join-Path $assetsDir "logo-128.png"),
                        (Join-Path $assetsDir "logo-256.png"),
                        (Join-Path $assetsDir "logo-64.png"))) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Required file not found: $required" }
}

$vsDevCmd = Find-VsDevCmd
if (-not $vsDevCmd) {
    throw "VsDevCmd.bat (MSVC build tools) was not found. Install Visual Studio Build Tools with the 'Desktop development with C++' workload."
}
$makeAppx = Find-SdkTool "makeappx.exe"
if (-not $makeAppx) { throw "makeappx.exe was not found (Windows 10/11 SDK)." }
$signTool = Find-SdkTool "signtool.exe"
if (-not $signTool) { throw "signtool.exe was not found (Windows 10/11 SDK)." }
if (-not (Get-Command New-SelfSignedCertificate -ErrorAction SilentlyContinue)) {
    throw "New-SelfSignedCertificate is not available in this PowerShell session (PKI module missing)."
}

Write-Host "MSVC:         $vsDevCmd"
Write-Host "makeappx:     $makeAppx"
Write-Host "signtool:     $signTool"
Write-Host "Output:       $outDir"

# --- 1. Clean staging --------------------------------------------------------
if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $integrationDir, (Join-Path $integrationDir "Assets"), $objDir, $pkgLayoutDir -Force | Out-Null

# --- 2. Compile the native DLL ----------------------------------------------
Write-Step "Compiling ZipFlash.ShellExtension.dll (x64, MSVC)"
$dllPath = Join-Path $integrationDir "ZipFlash.ShellExtension.dll"
$objPath = Join-Path $objDir "ZipFlashShellExt.obj"
$buildCmd = Join-Path $objDir "build-dll.cmd"
$clArgs = @(
    "/nologo", "/c", "/O2", "/MT", "/EHsc", "/std:c++17", "/utf-8", "/W4", "/GS",
    "/DUNICODE", "/D_UNICODE", "/D_WIN32_WINNT=0x0A00", "/DWINVER=0x0A00",
    "/Fo`"$objPath`"", "`"$sourceFile`""
) -join " "
$linkArgs = @(
    "/nologo", "/DLL", "/MACHINE:X64", "/OPT:REF", "/OPT:ICF", "/DYNAMICBASE", "/NXCOMPAT",
    "/OUT:`"$dllPath`"", "/IMPLIB:`"$(Join-Path $objDir 'ZipFlash.ShellExtension.lib')`"", "/DEF:`"$defFile`"", "`"$objPath`"",
    "ole32.lib", "oleaut32.lib", "shell32.lib", "shlwapi.lib", "advapi32.lib", "user32.lib", "uuid.lib"
) -join " "
$cmdContent = @(
    "@echo off",
    "call `"$vsDevCmd`" -arch=x64 -host_arch=x64 -no_logo >nul",
    "if errorlevel 1 exit /b 1",
    "cl $clArgs",
    "if errorlevel 1 exit /b 1",
    "link $linkArgs",
    "exit /b %errorlevel%"
) -join "`r`n"
[System.IO.File]::WriteAllText($buildCmd, $cmdContent, [System.Text.Encoding]::ASCII)

$compileOutput = & cmd.exe /d /c "`"$buildCmd`"" 2>&1
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dllPath -PathType Leaf)) {
    $compileOutput | ForEach-Object { Write-Host $_ }
    throw "Compiling ZipFlash.ShellExtension.dll failed (exit code $LASTEXITCODE)."
}
# Surface compiler warnings, if any, without the banner noise.
$compileOutput | Where-Object { $_ -match 'warning|error' } | ForEach-Object { Write-Host $_ }
$dllInfo = Get-Item -LiteralPath $dllPath
Write-Host ("Built {0} ({1:N0} bytes)" -f $dllInfo.FullName, $dllInfo.Length)

# --- 3. Manifest, assets, package layout ------------------------------------
Write-Step "Staging manifest and assets"
$manifestText = [System.IO.File]::ReadAllText($manifestSource, [System.Text.Encoding]::UTF8)
if ($manifestText -notmatch '\{\{VERSION\}\}') { throw "Manifest template is missing the {{VERSION}} placeholder." }
$manifestText = $manifestText.Replace('{{VERSION}}', $packageVersion)
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

$manifestPath = Join-Path $integrationDir "AppxManifest.xml"
[System.IO.File]::WriteAllText($manifestPath, $manifestText, $utf8NoBom)

[xml]$manifestXml = $manifestText
$publisher = [string]$manifestXml.Package.Identity.Publisher
if ([string]::IsNullOrWhiteSpace($publisher)) { throw "The manifest has no Identity/@Publisher." }
if ([string]$manifestXml.Package.Identity.Version -ne $packageVersion) { throw "Manifest version mismatch." }

$assetMap = [ordered]@{
    "StoreLogo.png"         = "logo-128.png"
    "Square150x150Logo.png" = "logo-256.png"
    "Square44x44Logo.png"   = "logo-64.png"
}
$assetStageDir = Join-Path $integrationDir "Assets"
foreach ($target in $assetMap.Keys) {
    Copy-Item -LiteralPath (Join-Path $assetsDir $assetMap[$target]) -Destination (Join-Path $assetStageDir $target) -Force
}

# Sparse package content: manifest + the footprint logo (Properties\Logo). Payload files
# (ZipFlash.exe, integration\ZipFlash.ShellExtension.dll) are resolved from the external location.
Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $pkgLayoutDir "AppxManifest.xml") -Force
New-Item -ItemType Directory -Path (Join-Path $pkgLayoutDir "integration\Assets") -Force | Out-Null
Get-ChildItem -LiteralPath $assetStageDir -File | Copy-Item -Destination (Join-Path $pkgLayoutDir "integration\Assets") -Force
# The shell also resolves VisualElements logos from the external location; they ship in integration\Assets.

# --- 4. Pack the sparse MSIX ------------------------------------------------
Write-Step "Packing ZipFlash.ShellExtension.msix (makeappx /nv)"
$msixPath = Join-Path $integrationDir "ZipFlash.ShellExtension.msix"
$makeAppxOutput = & $makeAppx pack /o /nv /d $pkgLayoutDir /p $msixPath 2>&1
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $msixPath -PathType Leaf)) {
    $makeAppxOutput | ForEach-Object { Write-Host $_ }
    throw "makeappx failed (exit code $LASTEXITCODE)."
}
Write-Host ("Packed {0} ({1:N0} bytes)" -f $msixPath, (Get-Item -LiteralPath $msixPath).Length)

# --- 5. Sign with a fresh self-signed code-signing certificate --------------
Write-Step "Signing ZipFlash.ShellExtension.msix (certificate subject: $publisher)"
$pfxPath = Join-Path $outDir "ZipFlash.ShellExtension.pfx"
$cerPath = Join-Path $integrationDir "ZipFlash.ShellExtension.cer"
$randomBytes = [byte[]]::new(24)
[System.Security.Cryptography.RandomNumberGenerator]::Fill($randomBytes)
$pfxPassword = ($randomBytes | ForEach-Object { $_.ToString("x2") }) -join ""

$cert = $null
try {
    $cert = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $publisher `
        -CertStoreLocation "Cert:\CurrentUser\My" `
        -KeyExportPolicy Exportable `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(3)

    $securePassword = ConvertTo-SecureString -String $pfxPassword -AsPlainText -Force
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $securePassword -ErrorAction Stop | Out-Null
    Export-Certificate -Cert $cert -FilePath $cerPath -ErrorAction Stop | Out-Null

    $signOutput = & $signTool sign /fd SHA256 /f $pfxPath /p $pfxPassword $msixPath 2>&1
    if ($LASTEXITCODE -ne 0) {
        $signOutput | ForEach-Object { Write-Host $_ }
        throw "signtool sign failed (exit code $LASTEXITCODE)."
    }
    Write-Host "Signed $msixPath (thumbprint $($cert.Thumbprint))"
}
finally {
    # The private key lives in the PFX above; do not leave it behind in the user's certificate store.
    if ($cert) {
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force -ErrorAction SilentlyContinue
    }
}

# The loose staging layout uses <integration>\AppxManifest.xml with ExternalLocation = <app>.
# Verify the expected files exist.
$expected = @(
    $dllPath, $manifestPath, $msixPath, $cerPath,
    (Join-Path $assetStageDir "StoreLogo.png"),
    (Join-Path $assetStageDir "Square150x150Logo.png"),
    (Join-Path $assetStageDir "Square44x44Logo.png")
)
foreach ($file in $expected) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Expected build output was not produced: $file" }
}

Write-Host "`nShell extension outputs:" -ForegroundColor Green
Get-ChildItem -LiteralPath $integrationDir -Recurse -File | Sort-Object FullName | ForEach-Object {
    Write-Host ("  {0,-52} {1,10:N0} bytes" -f $_.FullName.Substring($integrationDir.Length + 1), $_.Length)
}
Write-Host "`nIntegration folder: $integrationDir"
Write-Host "Signing key (do not distribute): $pfxPath"
Write-Host "Done." -ForegroundColor Green
