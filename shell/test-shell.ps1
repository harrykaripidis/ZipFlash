<#
.SYNOPSIS
    Builds and runs the ZipFlash Windows 11 shell extension tests (COM harness + optional sparse package test).

.DESCRIPTION
    1. Builds dist\shell\ (ZipFlash.ShellExtension.dll + integration layout) unless -SkipBuild.
    2. Compiles shell\tests\ZipFlashStub.cpp (a stand-in ZipFlash.exe that logs its argv) and
       shell\tests\ShellExtHarness.cpp into a scratch folder under %TEMP%\opencode.
    3. Temporarily sets HKCU\Software\ZipFlash\InstallPath to the stub (restored afterwards) and runs
       the harness, which loads the DLL directly and checks titles, tooltip, icon, flags, states and
       the exact argv passed to ZipFlash.exe for every context.
    4. With -Package: stages a copy of ZipFlash.exe + integration\ in the scratch folder, registers the
       sparse package loose (Add-AppxPackage -Register ... -ExternalLocation, needs Developer Mode),
       verifies the PackagedCom registration, runs the harness in --cocreate mode (CoCreateInstance
       through the packaged COM surrogate, including Invoke), and removes the registration again.

    The tests are self-contained: no admin rights are needed and no real ZipFlash.exe is launched.

.PARAMETER Version
    Product version passed to build-shell.ps1 (default 1.1.0).

.PARAMETER SkipBuild
    Reuse the existing dist\shell\build output.

.PARAMETER Package
    Also run the sparse package registration + CoCreateInstance test. Any existing ZipFlash.ShellExtension
    package registration for the current user is replaced during the test and removed at the end.

.PARAMETER SamplesDir
    Folder with sample files. Defaults to %TEMP%\opencode\samples when present, otherwise a synthetic
    sample tree is created under the scratch folder.

.EXAMPLE
    pwsh -NoProfile -File shell\test-shell.ps1

.EXAMPLE
    pwsh -NoProfile -File shell\test-shell.ps1 -Package
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Version = "1.1.0",
    [switch]$SkipBuild,
    [switch]$Package,
    [string]$SamplesDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Step {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host "`n==> $Message" -ForegroundColor Cyan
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
    foreach ($root in @("${env:ProgramFiles(x86)}\Microsoft Visual Studio", "$env:ProgramFiles\Microsoft Visual Studio")) {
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

$repoRoot   = Split-Path -Parent $PSScriptRoot
$testRoot   = Join-Path ([System.IO.Path]::GetTempPath()) "opencode\zipflash-shell-test"
$binDir     = Join-Path $testRoot "bin"
$stubDir    = Join-Path $testRoot "stub"
$stubExe    = Join-Path $stubDir "ZipFlash.exe"
$stubLog    = Join-Path $stubDir "stub-invocations.log"
$harnessExe = Join-Path $binDir "ShellExtHarness.exe"
$workDir    = Join-Path $testRoot "work"
$dllPath    = Join-Path $repoRoot "dist\shell\integration\ZipFlash.ShellExtension.dll"

New-Item -ItemType Directory -Path $binDir, $stubDir -Force | Out-Null

# --- 1. Build the extension --------------------------------------------------
if (-not $SkipBuild) {
    Write-Step "Building the shell extension (shell\build-shell.ps1)"
    & (Join-Path $PSScriptRoot "build-shell.ps1") -Version $Version
}
if (-not (Test-Path -LiteralPath $dllPath -PathType Leaf)) {
    throw "ZipFlash.ShellExtension.dll not found at $dllPath. Run shell\build-shell.ps1 first (or omit -SkipBuild)."
}

# --- 2. Build harness + stub -------------------------------------------------
Write-Step "Building test harness and ZipFlash stub"
$vsDevCmd = Find-VsDevCmd
if (-not $vsDevCmd) { throw "VsDevCmd.bat (MSVC build tools) was not found." }
$buildCmd = Join-Path $testRoot "build-harness.cmd"
$harnessSource = Join-Path $PSScriptRoot "tests\ShellExtHarness.cpp"
$stubSource = Join-Path $PSScriptRoot "tests\ZipFlashStub.cpp"
$cmdContent = @(
    "@echo off",
    "call `"$vsDevCmd`" -arch=x64 -host_arch=x64 -no_logo >nul",
    "cl /nologo /O2 /MT /EHsc /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE /Fo`"$binDir\\`" /Fe`"$harnessExe`" `"$harnessSource`" /link shell32.lib shlwapi.lib ole32.lib user32.lib advapi32.lib",
    "if errorlevel 1 exit /b 1",
    "cl /nologo /O2 /MT /EHsc /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE /Fo`"$binDir\\`" /Fe`"$stubExe`" `"$stubSource`" /link /SUBSYSTEM:WINDOWS shell32.lib user32.lib",
    "exit /b %errorlevel%"
) -join "`r`n"
[System.IO.File]::WriteAllText($buildCmd, $cmdContent, [System.Text.Encoding]::ASCII)
$buildOutput = & cmd.exe /d /c "`"$buildCmd`"" 2>&1
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $harnessExe) -or -not (Test-Path -LiteralPath $stubExe)) {
    $buildOutput | ForEach-Object { Write-Host $_ }
    throw "Building the test harness failed (exit code $LASTEXITCODE)."
}

# --- 3. Samples --------------------------------------------------------------
if (-not $SamplesDir) {
    $defaultSamples = Join-Path ([System.IO.Path]::GetTempPath()) "opencode\samples"
    if (Test-Path -LiteralPath (Join-Path $defaultSamples "out\project-aurora.zip") -PathType Leaf) {
        $SamplesDir = $defaultSamples
    } else {
        $SamplesDir = Join-Path $testRoot "samples"
    }
}
$archive = Join-Path $SamplesDir "out\project-aurora.zip"
if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
    New-Item -ItemType Directory -Path (Join-Path $SamplesDir "out"), (Join-Path $SamplesDir "Project Aurora\Docs") -Force | Out-Null
    Set-Content -LiteralPath $archive -Value "sample archive placeholder" -Encoding ascii
    Set-Content -LiteralPath (Join-Path $SamplesDir "out\secure-vault.7z") -Value "sample archive placeholder" -Encoding ascii
    Set-Content -LiteralPath (Join-Path $SamplesDir "Project Aurora\Docs\readme.txt") -Value "sample" -Encoding ascii
}

# --- 4. Direct DLL harness ---------------------------------------------------
Write-Step "Running the COM harness (LoadLibrary + DllGetClassObject + IExplorerCommand)"
if (Test-Path -LiteralPath $stubLog) { Remove-Item -LiteralPath $stubLog -Force }
if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force }

$registryKey = "HKCU:\Software\ZipFlash"
$keyExisted = Test-Path -LiteralPath $registryKey
$installPathExisted = $false
$previousInstallPath = $null
if ($keyExisted) {
    $props = Get-ItemProperty -LiteralPath $registryKey -ErrorAction SilentlyContinue
    if ($null -ne $props -and $props.PSObject.Properties.Name -contains "InstallPath") {
        $installPathExisted = $true
        $previousInstallPath = [string]$props.InstallPath
    }
} else {
    New-Item -Path $registryKey -Force | Out-Null
}

$exitCode = 0
try {
    # The DLL resolves ZipFlash.exe through HKCU\Software\ZipFlash\InstallPath; point it at the stub.
    Set-ItemProperty -LiteralPath $registryKey -Name "InstallPath" -Value $stubExe -Type String

    & $harnessExe --dll $dllPath --stub-exe $stubExe --stub-log $stubLog --samples $SamplesDir --work $workDir
    $exitCode = $LASTEXITCODE

    # --- 5. Optional sparse package test ------------------------------------
    if ($Package -and $exitCode -eq 0) {
        Write-Step "Sparse package registration + packaged COM activation (Developer Mode required)"
        $stageDir = Join-Path $testRoot "stage"
        $stageIntegration = Join-Path $stageDir "integration"
        $packageName = "ZipFlash.ShellExtension"
        $clsid = "{C4F1D2B8-7A55-4E63-9B0D-2F6E8A1C5D42}"

        $existing = Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue
        if ($existing) {
            Write-Host "  Removing existing $($existing.PackageFullName) registration first..."
            $existing | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName -ErrorAction SilentlyContinue }
        }

        try {
            if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
            New-Item -ItemType Directory -Path $stageIntegration -Force | Out-Null
            Copy-Item -Path (Join-Path $repoRoot "dist\shell\integration\*") -Destination $stageIntegration -Recurse -Force
            Copy-Item -LiteralPath $stubExe -Destination (Join-Path $stageDir "ZipFlash.exe") -Force

            Add-AppxPackage -Register (Join-Path $stageIntegration "AppxManifest.xml") -ExternalLocation $stageDir -ForceUpdateFromAnyVersion -ErrorAction Stop
            $registered = Get-AppxPackage -Name $packageName -ErrorAction Stop | Select-Object -First 1
            if (-not $registered) { throw "Add-AppxPackage -Register succeeded but Get-AppxPackage returned nothing." }
            Write-Host "  Registered: $($registered.PackageFullName)"
            Write-Host "  InstallLocation:  $($registered.InstallLocation)"
            Write-Host "  Status: $($registered.Status)  IsDevelopmentMode: $($registered.IsDevelopmentMode)"
            $classKey = "Registry::HKEY_CLASSES_ROOT\PackagedCom\Package\$($registered.PackageFullName)\Class\$clsid"
            $classProps = Get-ItemProperty -LiteralPath $classKey -ErrorAction Stop
            Write-Host "  PackagedCom Class: DllPath=$($classProps.DllPath) Threading=$($classProps.Threading)"
            if ($classProps.DllPath -ne "integration\ZipFlash.ShellExtension.dll") { throw "Unexpected packaged DllPath '$($classProps.DllPath)'." }

            Write-Host "  Running CoCreateInstance activation test (surrogate DllHost)..."
            & $harnessExe --cocreate --archive $archive --stub-log $stubLog
            if ($LASTEXITCODE -ne 0) { $exitCode = $LASTEXITCODE }
        }
        finally {
            Write-Step "Removing the test package registration"
            Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue | ForEach-Object {
                Remove-AppxPackage -Package $_.PackageFullName -ErrorAction SilentlyContinue
            }
            $removed = $false
            for ($i = 0; $i -lt 20; $i++) {
                if (-not (Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue)) { $removed = $true; break }
                Start-Sleep -Milliseconds 250
            }
            if ($removed) {
                Write-Host "  Package removed; Get-AppxPackage -Name $packageName returns nothing."
            } else {
                Write-Warning "ZipFlash.ShellExtension is still registered after Remove-AppxPackage."
            }
        }
    }
}
finally {
    if ($installPathExisted) {
        Set-ItemProperty -LiteralPath $registryKey -Name "InstallPath" -Value $previousInstallPath -Type String
    } else {
        Remove-ItemProperty -LiteralPath $registryKey -Name "InstallPath" -ErrorAction SilentlyContinue
    }
}

if ($exitCode -eq 0) {
    Write-Host "`nAll shell extension checks passed." -ForegroundColor Green
} else {
    Write-Host "`nShell extension checks FAILED (exit code $exitCode)." -ForegroundColor Red
}
exit $exitCode
