; WinZip - Inno Setup installer script (Inno Setup 6.3+)
; ---------------------------------------------------------------------------
; Builds a per-user or per-machine installer (user chooses the mode through
; the privileges dialog) that installs WinZip.exe together with the bundled
; 7-Zip engine (7z.exe, 7z.dll, 7zip-License.txt) plus README/LICENSE/notices.
;
; Usage (from anywhere; paths below are relative to this script):
;   ISCC.exe installer\winzip.iss /DAppVersion=1.0.0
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
  #define AppVersion "1.0.0"
#endif

; Paths are relative to this script (installer\winzip.iss).
#define PublishDir "..\dist\portable"
#define RepoRoot ".."

; Fail early with a helpful message when the app has not been published yet.
#if !FileExists(AddBackslash(SourcePath) + PublishDir + "\" + AppExeName)
  #error "WinZip publish output not found at dist\portable\WinZip.exe. Run scripts\build-release.ps1 (or dotnet publish src\WinZip.App\WinZip.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist/portable) before compiling the installer."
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
; Register Explorer right-click verbs and Default-apps capability for the current user.
Filename: "{app}\{#AppExeName}"; Parameters: "--register-integration"; StatusMsg: "Adding {#AppName} to Explorer and Default apps..."; Flags: runhidden waituntilterminated runasoriginaluser
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the Explorer and Default-apps registration created for the current user.
Filename: "{app}\{#AppExeName}"; Parameters: "--unregister-integration"; Flags: runhidden waituntilterminated; RunOnceId: "WinZipUnregisterIntegration"; Check: FileExists(ExpandConstant('{app}\{#AppExeName}'))
