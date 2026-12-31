; WinZip - Inno Setup installer script (Inno Setup 6.3+)
; ---------------------------------------------------------------------------
; Builds a per-user or per-machine installer (user chooses the mode through
; the privileges dialog) that installs WinZip.exe together with the bundled
; 7-Zip engine (7z.exe, 7z.dll, 7zip-License.txt) plus README/LICENSE/notices.
;
; Usage (from anywhere; paths below are relative to this script):
;   ISCC.exe installer\winzip.iss /DAppVersion=1.1.0
;
; Normally invoked by scripts\build-release.ps1 or .github\workflows\release.yml,
; which publish the app to dist\portable first and pass the release version.
; ---------------------------------------------------------------------------

#define AppName "WinZip"
#define AppExeName "WinZip.exe"
#define AppPublisher "WinZip Contributors"
#define AppURL "https://github.com/harrykaripidis/WinZip"
#define AppSupportURL "https://github.com/harrykaripidis/WinZip/issues"
#define AppUpdatesURL "https://github.com/harrykaripidis/WinZip/releases"
#define AppCopyright "Copyright (c) 2026 WinZip Contributors"

; Release version. Override from the command line with /DAppVersion=x.y.z.
#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif

; Paths are relative to this script (installer\winzip.iss).
#define PublishDir "..\dist\portable"
#define RepoRoot ".."

; Fail early with a helpful message when the app has not been published yet.
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\" + AppExeName)
  #error "WinZip publish output not found at dist\portable\WinZip.exe. Run scripts\build-release.ps1 (or dotnet publish src\WinZip.App\WinZip.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist/portable) before compiling the installer."
#endif

; The Windows 11 modern context menu payload (produced by shell\build-shell.ps1) must be staged too.
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\integration\WinZip.ShellExtension.dll")
  #error "Shell extension output not found at dist\portable\integration\WinZip.ShellExtension.dll. Run scripts\build-release.ps1 (it runs shell\build-shell.ps1 and copies dist\shell\integration into dist\portable\integration) before compiling the installer."
#endif
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\integration\WinZip.ShellExtension.msix")
  #error "Sparse package not found at dist\portable\integration\WinZip.ShellExtension.msix. Run shell\build-shell.ps1 (via scripts\build-release.ps1) first."
#endif

[Setup]
; AppId uniquely identifies the application for upgrades/uninstall. Do not change it.
AppId={{CB3DFC98-58D5-4AF9-BE93-91B2F8BFAAF5}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppSupportURL}
AppUpdatesURL={#AppUpdatesURL}
AppCopyright={#AppCopyright}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} {#AppVersion} Setup
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
OutputDir=..\dist
OutputBaseFilename=WinZip-{#AppVersion}-win-x64-setup
SetupIconFile=..\assets\icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
MinVersion=10.0.17763
LicenseFile=..\LICENSE
ChangesAssociations=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Application and bundled 7-Zip engine (published to dist\portable by dotnet publish).
; portable.flag is intentionally NOT installed: an installed copy keeps its settings
; in %APPDATA%\WinZip instead of next to the executable.
Source: "{#PublishDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\7z.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\7z.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\7zip-License.txt"; DestDir: "{app}"; Flags: ignoreversion

; Windows 11 modern (top-level) context menu: IExplorerCommand shell extension DLL, sparse package
; manifest + MSIX, package assets and the public signing certificate. The MSIX is an identity-only
; sparse package whose external location is {app} (it references WinZip.exe and
; integration\WinZip.ShellExtension.dll relative to {app}); the .pfx signing key is never shipped.
Source: "{#PublishDir}\integration\*"; DestDir: "{app}\integration"; Flags: ignoreversion recursesubdirs createallsubdirs

; Documentation from the repository root.
Source: "{#RepoRoot}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "Open {#AppName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{group}\{#AppName} on GitHub"; Filename: "{#AppURL}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "Open {#AppName}"; Tasks: desktopicon

[Run]
; Windows 11 modern context menu, per-machine (admin) installs only: trust the shipped self-signed
; code-signing certificate in the machine stores. LocalMachine\TrustedPeople trusts the publisher and
; LocalMachine\Root is required by AppX deployment for a self-signed MSIX (error 0x800B0109 otherwise).
; The next entry then registers the sparse package via Add-AppxPackage -Path ... -ExternalLocation {app}
; (performed inside WinZip.exe --register-integration -> Win11MenuIntegration.Register as the original
; user). In a per-user ("Only for me") install these two entries are skipped: classic verbs still work
; and the modern menu is registered best-effort by WinZip.exe when Developer Mode is enabled.
Filename: "{sys}\certutil.exe"; Parameters: "-addstore TrustedPeople ""{app}\integration\WinZip.ShellExtension.cer"""; StatusMsg: "Trusting the {#AppName} shell extension certificate..."; Flags: runhidden waituntilterminated; Check: IsAdminInstallMode
Filename: "{sys}\certutil.exe"; Parameters: "-addstore Root ""{app}\integration\WinZip.ShellExtension.cer"""; Flags: runhidden waituntilterminated; Check: IsAdminInstallMode
; Register classic Explorer verbs, the Windows 11 context menu package and Default-apps capability for the current user.
Filename: "{app}\{#AppExeName}"; Parameters: "--register-integration"; StatusMsg: "Adding {#AppName} to Explorer, the Windows 11 context menu and Default apps..."; Flags: runhidden waituntilterminated runasoriginaluser
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the Explorer and Default-apps registration created for the current user (this also removes the
; WinZip.ShellExtension sparse package via Win11MenuIntegration.Unregister).
Filename: "{app}\{#AppExeName}"; Parameters: "--unregister-integration"; Flags: runhidden waituntilterminated; RunOnceId: "WinZipUnregisterIntegration"; Check: FileExists(ExpandConstant('{app}\{#AppExeName}'))
; Safety net: remove the sparse package registration even if WinZip.exe could not run above.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -Command ""Get-AppxPackage -Name WinZip.ShellExtension | Remove-AppxPackage"""; Flags: runhidden waituntilterminated; RunOnceId: "WinZipRemoveShellExtensionPackage"
; Remove the publisher certificate (subject CN=WinZip Contributors) from the machine TrustedPeople and
; Root stores. Admin uninstalls are elevated and remove it; a per-user uninstaller is not elevated, the
; store open fails and is swallowed silently. The encoded script is:
;   $subj='CN=WinZip Contributors';foreach($n in @('TrustedPeople','Root')){$s=[System.Security.Cryptography.X509Certificates.X509Store]::new($n,'LocalMachine');try{$s.Open('ReadWrite');@($s.Certificates|Where-Object{$_.Subject -eq $subj})|ForEach-Object{$s.Remove($_)}}catch{}finally{$s.Close()}}
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand JABzAHUAYgBqAD0AJwBDAE4APQBXAGkAbgBaAGkAcAAgAEMAbwBuAHQAcgBpAGIAdQB0AG8AcgBzACcAOwBmAG8AcgBlAGEAYwBoACgAJABuACAAaQBuACAAQAAoACcAVAByAHUAcwB0AGUAZABQAGUAbwBwAGwAZQAnACwAJwBSAG8AbwB0ACcAKQApAHsAJABzAD0AWwBTAHkAcwB0AGUAbQAuAFMAZQBjAHUAcgBpAHQAeQAuAEMAcgB5AHAAdABvAGcAcgBhAHAAaAB5AC4AWAA1ADAAOQBDAGUAcgB0AGkAZgBpAGMAYQB0AGUAcwAuAFgANQAwADkAUwB0AG8AcgBlAF0AOgA6AG4AZQB3ACgAJABuACwAJwBMAG8AYwBhAGwATQBhAGMAaABpAG4AZQAnACkAOwB0AHIAeQB7ACQAcwAuAE8AcABlAG4AKAAnAFIAZQBhAGQAVwByAGkAdABlACcAKQA7AEAAKAAkAHMALgBDAGUAcgB0AGkAZgBpAGMAYQB0AGUAcwB8AFcAaABlAHIAZQAtAE8AYgBqAGUAYwB0AHsAJABfAC4AUwB1AGIAagBlAGMAdAAgAC0AZQBxACAAJABzAHUAYgBqAH0AKQB8AEYAbwByAEUAYQBjAGgALQBPAGIAagBlAGMAdAB7ACQAcwAuAFIAZQBtAG8AdgBlACgAJABfACkAfQB9AGMAYQB0AGMAaAB7AH0AZgBpAG4AYQBsAGwAeQB7ACQAcwAuAEMAbABvAHMAZQAoACkAfQB9AA=="; Flags: runhidden waituntilterminated; RunOnceId: "WinZipRemoveShellExtensionCertTrust"
