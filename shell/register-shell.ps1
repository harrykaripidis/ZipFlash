<#
.SYNOPSIS
    Developer helper: register, unregister or inspect the ZipFlash Windows 11 modern context menu package.

.DESCRIPTION
    The modern "ZipFlash" cascade is delivered as the sparse package "ZipFlash.ShellExtension". Its external
    location must be the folder that contains ZipFlash.exe and the integration\ folder produced by
    shell\build-shell.ps1 (for example C:\Program Files\ZipFlash, a portable folder, or dist\portable
    after scripts\build-release.ps1).

    Registration (default):
      1. Tries the signed sparse MSIX:  Add-AppxPackage -Path <app>\integration\ZipFlash.ShellExtension.msix -ExternalLocation <app>
         This requires the shipped certificate to be trusted machine-wide (LocalMachine\TrustedPeople +
         LocalMachine\Root, as done by the admin installer) and is what ZipFlash.exe --register-integration does.
      2. If that fails and Developer Mode is enabled, falls back to loose registration:
         Add-AppxPackage -Register <app>\integration\AppxManifest.xml -ExternalLocation <app>

    No administrator rights are needed for -Unregister, -Status, or for loose registration with Developer Mode.

.PARAMETER AppDir
    Folder containing ZipFlash.exe and integration\. Defaults to <repo>\dist\portable.

.PARAMETER Unregister
    Removes ZipFlash.ShellExtension for the current user (Get-AppxPackage ... | Remove-AppxPackage).

.PARAMETER Status
    Prints the package registration and the PackagedCom class registration.

.PARAMETER Loose
    Skip the signed MSIX attempt and register the loose manifest directly (Developer Mode).

.PARAMETER Msix
    Only try the signed MSIX (fail if the certificate is not trusted machine-wide).

.EXAMPLE
    pwsh -NoProfile -File shell\register-shell.ps1 -AppDir "C:\Program Files\ZipFlash"

.EXAMPLE
    pwsh -NoProfile -File shell\register-shell.ps1 -Status

.EXAMPLE
    pwsh -NoProfile -File shell\register-shell.ps1 -Unregister
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$AppDir,
    [switch]$Unregister,
    [switch]$Status,
    [switch]$Loose,
    [switch]$Msix
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$packageName = "ZipFlash.ShellExtension"
$clsid = "{C4F1D2B8-7A55-4E63-9B0D-2F6E8A1C5D42}"
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $AppDir) { $AppDir = Join-Path $repoRoot "dist\portable" }

function Show-Status {
    $package = Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $package) {
        Write-Host "Package ${packageName}: NOT registered for the current user."
    } else {
        Write-Host "Package:          $($package.PackageFullName)"
        Write-Host "InstallLocation:  $($package.InstallLocation)"
        Write-Host "Status:           $($package.Status)  IsDevelopmentMode: $($package.IsDevelopmentMode)  SignatureKind: $($package.SignatureKind)"
        $classKey = "Registry::HKEY_CLASSES_ROOT\PackagedCom\Package\$($package.PackageFullName)\Class\$clsid"
        if (Test-Path -LiteralPath $classKey) {
            $props = Get-ItemProperty -LiteralPath $classKey
            Write-Host "PackagedCom class: DllPath=$($props.DllPath) Threading=$($props.Threading)"
        } else {
            Write-Host "PackagedCom class: MISSING ($classKey)"
        }
        $indexKey = "Registry::HKEY_CLASSES_ROOT\PackagedCom\ClassIndex\$clsid"
        if (Test-Path -LiteralPath $indexKey) {
            $entries = @(Get-ChildItem -LiteralPath $indexKey | ForEach-Object { $_.PSChildName })
            Write-Host "ClassIndex:       $($entries -join ', ')"
        } else {
            Write-Host "ClassIndex:       MISSING ($indexKey)"
        }
    }
    Write-Host "Explorer needs a restart (or sign-out) after registering or removing the package."
}

if ($Status) { Show-Status; exit 0 }

if ($Unregister) {
    $packages = @(Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue)
    if ($packages.Count -eq 0) { Write-Host "Nothing to remove: $packageName is not registered."; exit 0 }
    foreach ($p in $packages) {
        Write-Host "Removing $($p.PackageFullName)..."
        Remove-AppxPackage -Package $p.PackageFullName
    }
    Start-Sleep -Milliseconds 500
    if (Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue) {
        throw "Package $packageName is still registered after Remove-AppxPackage."
    }
    Write-Host "Removed $packageName. Explorer keeps using the old menu until it is restarted or you sign out."
    exit 0
}

$AppDir = [System.IO.Path]::GetFullPath($AppDir)
$integrationDir = Join-Path $AppDir "integration"
$msixPath = Join-Path $integrationDir "ZipFlash.ShellExtension.msix"
$manifestPath = Join-Path $integrationDir "AppxManifest.xml"
if (-not (Test-Path -LiteralPath (Join-Path $AppDir "ZipFlash.exe") -PathType Leaf)) {
    Write-Warning "ZipFlash.exe was not found in '$AppDir'. The sparse package expects it at the external location."
}
if (-not (Test-Path -LiteralPath $msixPath -PathType Leaf) -and -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "Neither $msixPath nor $manifestPath exists. Run shell\build-shell.ps1 and copy dist\shell\integration next to ZipFlash.exe first."
}

$registered = $false
if (-not $Loose -and (Test-Path -LiteralPath $msixPath -PathType Leaf)) {
    try {
        Write-Host "Registering signed sparse package: $msixPath"
        Add-AppxPackage -Path $msixPath -ExternalLocation $AppDir -ForceUpdateFromAnyVersion -ErrorAction Stop
        $registered = $true
    } catch {
        if ($Msix -and -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw }
        Write-Warning "Signed MSIX registration failed (certificate not trusted machine-wide?): $($_.Exception.Message)"
        if ($Msix) { throw }
    }
}
if (-not $registered -and -not $Msix -and (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    try {
        Write-Host "Registering loose manifest (Developer Mode): $manifestPath"
        Add-AppxPackage -Register $manifestPath -ExternalLocation $AppDir -ForceUpdateFromAnyVersion -ErrorAction Stop
        $registered = $true
    } catch {
        throw "Loose registration failed. Enable Developer Mode (Settings > System > For developers) or use the admin installer. Error: $($_.Exception.Message)"
    }
}
if (-not $registered) { throw "The sparse package could not be registered." }

Write-Host "`nRegistration complete. Restart Explorer (or sign out and back in) if the menu does not appear immediately." -ForegroundColor Green
Show-Status
