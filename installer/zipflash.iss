; ZipFlash - Inno Setup installer script (Inno Setup 6.3+)
; ---------------------------------------------------------------------------
; Builds a per-user or per-machine installer (user chooses the mode through
; the privileges dialog) that installs ZipFlash.exe together with the bundled
; 7-Zip engine (7z.exe, 7z.dll, 7zip-License.txt) plus README/LICENSE/notices.
;
; Usage (from anywhere; paths below are relative to this script):
;   ISCC.exe installer\zipflash.iss /DAppVersion=1.1.1
;
; Normally invoked by scripts\build-release.ps1 or .github\workflows\release.yml,
; which publish the app to dist\portable first and pass the release version.
; ---------------------------------------------------------------------------

#define AppName "ZipFlash"
#define AppExeName "ZipFlash.exe"
#define AppPublisher "ZipFlash Contributors"
#define AppURL "https://github.com/harrykaripidis/ZipFlash"
#define AppSupportURL "https://github.com/harrykaripidis/ZipFlash/issues"
#define AppUpdatesURL "https://github.com/harrykaripidis/ZipFlash/releases"
#define AppCopyright "Copyright (c) 2026 ZipFlash Contributors"

; Release version. Override from the command line with /DAppVersion=x.y.z.
#ifndef AppVersion
  #define AppVersion "1.1.1"
#endif

; Paths are relative to this script (installer\zipflash.iss).
#define PublishDir "..\dist\portable"
#define RepoRoot ".."

; Fail early with a helpful message when the app has not been published yet.
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\" + AppExeName)
  #error "ZipFlash publish output not found at dist\portable\ZipFlash.exe. Run scripts\build-release.ps1 (or dotnet publish src\ZipFlash.App\ZipFlash.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist/portable) before compiling the installer."
#endif

; The Windows 11 modern context menu payload (produced by shell\build-shell.ps1) must be staged too.
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\integration\ZipFlash.ShellExtension.dll")
  #error "Shell extension output not found at dist\portable\integration\ZipFlash.ShellExtension.dll. Run scripts\build-release.ps1 (it runs shell\build-shell.ps1 and copies dist\shell\integration into dist\portable\integration) before compiling the installer."
#endif
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\integration\ZipFlash.ShellExtension.msix")
  #error "Sparse package not found at dist\portable\integration\ZipFlash.ShellExtension.msix. Run shell\build-shell.ps1 (via scripts\build-release.ps1) first."
#endif

[Setup]
; AppId uniquely identifies the application for upgrades/uninstall. Do not change it.
AppId={{7F3B9C2E-5D41-4A8B-9C6E-1B2D3E4F5A60}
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
OutputBaseFilename=ZipFlash-{#AppVersion}-win-x64-setup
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
; in %APPDATA%\ZipFlash instead of next to the executable.
Source: "{#PublishDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\7z.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\7z.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\7zip-License.txt"; DestDir: "{app}"; Flags: ignoreversion

; Windows 11 modern (top-level) context menu: IExplorerCommand shell extension DLL, sparse package
; manifest + MSIX, package assets and the public signing certificate. The MSIX is an identity-only
; sparse package whose external location is {app} (it references ZipFlash.exe and
; integration\ZipFlash.ShellExtension.dll relative to {app}); the .pfx signing key is never shipped.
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
; (performed inside ZipFlash.exe --register-integration -> Win11MenuIntegration.Register as the original
; user). In a per-user ("Only for me") install these two entries are skipped: classic verbs still work
; and the modern menu is registered best-effort by ZipFlash.exe when Developer Mode is enabled.
Filename: "{sys}\certutil.exe"; Parameters: "-addstore TrustedPeople ""{app}\integration\ZipFlash.ShellExtension.cer"""; StatusMsg: "Trusting the {#AppName} shell extension certificate..."; Flags: runhidden waituntilterminated; Check: IsAdminInstallMode
Filename: "{sys}\certutil.exe"; Parameters: "-addstore Root ""{app}\integration\ZipFlash.ShellExtension.cer"""; Flags: runhidden waituntilterminated; Check: IsAdminInstallMode
; Register classic Explorer verbs, the Windows 11 context menu package and Default-apps capability for the current user.
Filename: "{app}\{#AppExeName}"; Parameters: "--register-integration"; StatusMsg: "Adding {#AppName} to Explorer, the Windows 11 context menu and Default apps..."; Flags: runhidden waituntilterminated runasoriginaluser
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the Explorer and Default-apps registration created for the current user (this also removes the
; ZipFlash.ShellExtension sparse package via Win11MenuIntegration.Unregister).
Filename: "{app}\{#AppExeName}"; Parameters: "--unregister-integration"; Flags: runhidden waituntilterminated; RunOnceId: "ZipFlashUnregisterIntegration"; Check: FileExists(ExpandConstant('{app}\{#AppExeName}'))
; Safety net: remove the sparse package registration even if ZipFlash.exe could not run above.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -Command ""Get-AppxPackage -Name ZipFlash.ShellExtension | Remove-AppxPackage"""; Flags: runhidden waituntilterminated; RunOnceId: "ZipFlashRemoveShellExtensionPackage"
; Remove the publisher certificate (subject CN=ZipFlash Contributors) from the machine TrustedPeople and
; Root stores. Admin uninstalls are elevated and remove it; a per-user uninstaller is not elevated, the
; store open fails and is swallowed silently. The encoded script is:
;   $subj='CN=ZipFlash Contributors';foreach($n in @('TrustedPeople','Root')){$s=[System.Security.Cryptography.X509Certificates.X509Store]::new($n,'LocalMachine');try{$s.Open('ReadWrite');@($s.Certificates|Where-Object{$_.Subject -eq $subj})|ForEach-Object{$s.Remove($_)}}catch{}finally{$s.Close()}}
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand JABzAHUAYgBqAD0AJwBDAE4APQBXAGkAbgBaAGkAcAAgAEMAbwBuAHQAcgBpAGIAdQB0AG8AcgBzACcAOwBmAG8AcgBlAGEAYwBoACgAJABuACAAaQBuACAAQAAoACcAVAByAHUAcwB0AGUAZABQAGUAbwBwAGwAZQAnACwAJwBSAG8AbwB0ACcAKQApAHsAJABzAD0AWwBTAHkAcwB0AGUAbQAuAFMAZQBjAHUAcgBpAHQAeQAuAEMAcgB5AHAAdABvAGcAcgBhAHAAaAB5AC4AWAA1ADAAOQBDAGUAcgB0AGkAZgBpAGMAYQB0AGUAcwAuAFgANQAwADkAUwB0AG8AcgBlAF0AOgA6AG4AZQB3ACgAJABuACwAJwBMAG8AYwBhAGwATQBhAGMAaABpAG4AZQAnACkAOwB0AHIAeQB7ACQAcwAuAE8AcABlAG4AKAAnAFIAZQBhAGQAVwByAGkAdABlACcAKQA7AEAAKAAkAHMALgBDAGUAcgB0AGkAZgBpAGMAYQB0AGUAcwB8AFcAaABlAHIAZQAtAE8AYgBqAGUAYwB0AHsAJABfAC4AUwB1AGIAagBlAGMAdAAgAC0AZQBxACAAJABzAHUAYgBqAH0AKQB8AEYAbwByAEUAYQBjAGgALQBPAGIAagBlAGMAdAB7ACQAcwAuAFIAZQBtAG8AdgBlACgAJABfACkAfQB9AGMAYQB0AGMAaAB7AH0AZgBpAG4AYQBsAGwAeQB7ACQAcwAuAEMAbABvAHMAZQAoACkAfQB9AA=="; Flags: runhidden waituntilterminated; RunOnceId: "ZipFlashRemoveShellExtensionCertTrust"

[Code]
// ZipFlash was previously published as WinZip (AppId below). Older WinZip 1.0/1.1 installations use a
// different AppId, so Inno Setup won't replace them automatically. When a ZipFlash setup is launched by
// an old WinZip updater (or run manually on a machine that still has WinZip), silently uninstall the old
// WinZip first so the rename doesn't leave two archive managers, two context menus and stale registry
// entries behind.
const
  LegacyWinZipAppId = '{CB3DFC98-58D5-4AF9-BE93-91B2F8BFAAF5}_is1';

function ExtractExecutablePath(const CommandLine: String): String;
var
  S: String;
  ClosingQuote: Integer;
begin
  S := Trim(CommandLine);
  if (Length(S) > 0) and (S[1] = '"') then
  begin
    Delete(S, 1, 1);
    ClosingQuote := Pos('"', S);
    if ClosingQuote > 0 then
      S := Copy(S, 1, ClosingQuote - 1);
  end;
  Result := S;
end;

function LegacyWinZipUninstallerIn(RootKey: Integer): String;
var
  Value: String;
  ExePath: String;
begin
  Result := '';
  if RegQueryStringValue(RootKey, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + LegacyWinZipAppId, 'UninstallString', Value) then
  begin
    ExePath := ExtractExecutablePath(Value);
    if FileExists(ExePath) then
      Result := ExePath;
  end;
end;

function FindLegacyWinZipUninstaller(): String;
begin
  Result := LegacyWinZipUninstallerIn(HKCU);
  if Result <> '' then Exit;
  Result := LegacyWinZipUninstallerIn(HKCU32);
  if Result <> '' then Exit;
  Result := LegacyWinZipUninstallerIn(HKCU64);
  if Result <> '' then Exit;
  Result := LegacyWinZipUninstallerIn(HKLM);
  if Result <> '' then Exit;
  Result := LegacyWinZipUninstallerIn(HKLM32);
  if Result <> '' then Exit;
  Result := LegacyWinZipUninstallerIn(HKLM64);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Uninstaller: String;
  ResultCode: Integer;
begin
  Result := '';
  NeedsRestart := False;

  Uninstaller := FindLegacyWinZipUninstaller();
  if Uninstaller = '' then Exit;

  // When the old WinZip updater launched this setup, its process is still shutting down. Give it a
  // moment to exit so its uninstaller doesn't run into files that are still open.
  Sleep(1500);

  Log('Previous WinZip installation found; uninstalling it before installing ZipFlash: ' + Uninstaller);
  if Exec(Uninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Log('Previous WinZip uninstaller finished with exit code ' + IntToStr(ResultCode))
  else
    Log('Could not start the previous WinZip uninstaller (error ' + IntToStr(ResultCode) + '); continuing with the ZipFlash install.');

  // WinZip's uninstaller can leave an empty Software\WinZip key behind; remove any leftovers.
  if RegKeyExists(HKCU, 'Software\WinZip') then RegDeleteKeyIncludingSubkeys(HKCU, 'Software\WinZip');
  if RegKeyExists(HKCU32, 'Software\WinZip') then RegDeleteKeyIncludingSubkeys(HKCU32, 'Software\WinZip');
  if RegKeyExists(HKCU64, 'Software\WinZip') then RegDeleteKeyIncludingSubkeys(HKCU64, 'Software\WinZip');
  if RegKeyExists(HKLM, 'Software\WinZip') then RegDeleteKeyIncludingSubkeys(HKLM, 'Software\WinZip');
  if RegKeyExists(HKLM32, 'Software\WinZip') then RegDeleteKeyIncludingSubkeys(HKLM32, 'Software\WinZip');
  if RegKeyExists(HKLM64, 'Software\WinZip') then RegDeleteKeyIncludingSubkeys(HKLM64, 'Software\WinZip');
end;
