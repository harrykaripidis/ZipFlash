# ZipFlash Windows 11 shell extension

This folder contains the native shell extension and sparse MSIX package that add a **ZipFlash**
cascade directly to the **first Windows 11 File Explorer context menu** (the modern menu, not only
under *Show more options*). The classic registry verbs written by `ShellIntegration` remain in place
as a fallback for older Windows versions, unregistered systems, and the classic menu.

## Components

| Path | Purpose |
| --- | --- |
| `ZipFlashShellExt/ZipFlashShellExt.cpp` | x64 COM server (`ZipFlash.ShellExtension.dll`): `DllGetClassObject`, `DllCanUnloadNow`, `IClassFactory`, the root `IExplorerCommand` cascade, child `IExplorerCommand` commands and `IEnumExplorerCommand`. |
| `ZipFlashShellExt/ZipFlashShellExt.def` | Exports (`DllGetClassObject`, `DllCanUnloadNow`). |
| `package/AppxManifest.xml` | Sparse package manifest template (`{{VERSION}}` is replaced at build time). |
| `build-shell.ps1` | Builds the DLL with MSVC, stages the integration layout, packs `ZipFlash.ShellExtension.msix` (`makeappx /nv`) and signs it with a fresh self-signed code-signing cert (`CN=ZipFlash Contributors`). |
| `test-shell.ps1` + `tests/` | COM test harness (`ShellExtHarness.cpp`) and logging stub executable (`ZipFlashStub.cpp`). |
| `register-shell.ps1` | Developer helper to register / unregister / inspect the sparse package. |

### Identity

- **CLSID**: `{C4F1D2B8-7A55-4E63-9B0D-2F6E8A1C5D42}`
- **Package identity**: `Name="ZipFlash.ShellExtension"`, `Publisher="CN=ZipFlash Contributors"`, `Version="1.1.0.0"` (follows the release version), `ProcessorArchitecture="x64"`
- **Package family name**: `ZipFlash.ShellExtension_<publisherId>` (e.g. `ZipFlash.ShellExtension_b3qh5h5g7s9fm` on the test machine)
- **COM registration**: `com:SurrogateServer` / `com:Class` (`ThreadingModel="STA"`), so Explorer activates the DLL inside `DllHost.exe` through the packaged COM catalog (`HKCR\PackagedCom`).
- **Context menu registration**: `desktop4:FileExplorerContextMenus` with `desktop5:ItemType` entries for `*`, `Directory` and `Directory\Background`, verb Id `0000ZipFlashShellExtension`.

### On-disk layout

The sparse package's **external location is the folder containing `ZipFlash.exe`** (installed `{app}`,
portable folder, or a test stage folder). All manifest paths are relative to it:

```
<app>\
  ZipFlash.exe
  integration\
    ZipFlash.ShellExtension.dll      IExplorerCommand COM server (built by build-shell.ps1)
    AppxManifest.xml               loose manifest (for Add-AppxPackage -Register)
    ZipFlash.ShellExtension.msix     signed identity-only sparse package (for Add-AppxPackage -Path)
    ZipFlash.ShellExtension.cer      public signing certificate (imported by the admin installer)
    Assets\StoreLogo.png
    Assets\Square150x150Logo.png
    Assets\Square44x44Logo.png
```

`build-shell.ps1` writes the same layout to `dist\shell\integration\` plus the signing key
`dist\shell\ZipFlash.ShellExtension.pfx` (never copied to `dist\portable` or the installer). The MSIX
contains only `AppxManifest.xml` and `integration\Assets\*.png` (the manifest footprint logo); the EXE,
DLL and runtime assets are resolved from the external location.

## Menu behaviour

The top-level entry is **ZipFlash** (tooltip "ZipFlash archive tools", icon from `<ZipFlash.exe>,0`). Its
children are computed per selection; non-applicable children are never enumerated, and each child
reports `ECS_HIDDEN` from `GetState` when its action does not apply to the items it is given.

| Context | Cascade items (in order) | ZipFlash.exe arguments |
| --- | --- | --- |
| Single archive file (extension in the list below) | **Extract here with ZipFlash**, Extract to folder…, Open with ZipFlash, Compress with ZipFlash… | `--extract-here "<archive>"`, `--extract "<archive>"`, `"<archive>"`, `--compress "<archive>"` |
| Any other file(s)/folder(s): plain file, folder, multiple items, archive mixed with other items, multiple archives | Compress with ZipFlash… | `--compress "<path1>" "<path2>" …` |
| Folder background (`Directory\Background`) | Compress this folder with ZipFlash… | `--compress "<view folder>"` (or `--compress` with no path when no folder can be resolved) |
| Nothing resolvable (null item array, no view folder) | – (root is `ECS_HIDDEN`) | – |

Notes:

- `ECF_DEFAULT` is `0` in `shobjidl_core.h`, so there is no separate "bold" flag for children;
  *Extract here with ZipFlash* is listed first in the archive cascade as the default action. The root
  command is a pure cascade (`ECF_HASSUBCOMMANDS`, `Invoke` returns `E_NOTIMPL`).
- `Directory\Background` and a selected folder both deliver an item array containing the folder
  itself. The extension implements `IObjectWithSite`; it compares the selected folder with the folder
  shown in the view (`IServiceProvider` → `IShellBrowser`/`IFolderView::GetFolder`, with an
  `IFolderView` service fallback). If they match, it is a background click. Classic-menu background
  clicks that deliver an empty item array are also resolved through the view folder.
- Archive detection is by extension (case-insensitive, last extension; so `.tar.gz` is matched via
  `.gz`): `.7z .zip .zipx .rar .r00 .tar .gz .tgz .bz2 .tbz2 .tbz .xz .txz .zst .tzst .wim .iso .udf
  .dmg .cab .msi .deb .rpm .cpio .xar .pkg .lzh .lha .z .apm .cramfs .ext2 .ext3 .ext4 .fat .gpt
  .mbr .hfs .hfsx .ntfs .squashfs .sfs .vhd .vhdx .avhdx .vdi .vmdk .qcow .qcow2 .swf .flv .b64
  .jar .apk .epub .odt .ods`. Folders are never treated as archives, even if their name ends in `.zip`.
- Arguments are quoted with the `CommandLineToArgvW` rules (trailing backslashes are doubled, so a
  drive root is passed as `"C:\\"` and parsed back as `C:\`). `Invoke` starts ZipFlash.exe with
  `ShellExecuteExW` (`SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI`).
- `GetTitle`, `GetIcon`, `GetToolTip`, `GetState`, `GetFlags` and `EnumSubCommands` do no slow work:
  only item path resolution, `GetFileAttributesW` checks and a few registry reads.

### Locating ZipFlash.exe

`ZipFlash.ShellExtension.dll` looks for the executable at menu time in this order:

1. `HKCU\Software\ZipFlash` → `InstallPath` (full path to `ZipFlash.exe`, or a directory; `\ZipFlash.exe` is appended when the value does not end in `.exe`)
2. `HKLM\Software\ZipFlash` → `InstallPath` (same rules)
3. `HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\ZipFlash.exe` default value
4. `HKLM\Software\Microsoft\Windows\CurrentVersion\App Paths\ZipFlash.exe` default value
5. `%ProgramFiles%\ZipFlash\ZipFlash.exe`

Each candidate is used only if the file exists. `ShellIntegration.Install` writes `InstallPath`
(full exe path) and the per-user App Paths entry (default value + `Path`); `Uninstall` removes both
but leaves the `HKCU\Software\ZipFlash` key itself. The icon is returned as `<exe>,0` (or `nullptr`
when no candidate exists).

## Building

```powershell
pwsh -NoProfile -File shell\build-shell.ps1                 # version 1.1.0 by default
pwsh -NoProfile -File shell\build-shell.ps1 -Version 1.2.0
```

- Requires MSVC x64 build tools (`VsDevCmd.bat`, located via `vswhere` or the standard Visual Studio
  install folders) and the Windows 10/11 SDK (`makeappx.exe`, `signtool.exe` under
  `Windows Kits\10\bin\<version>\x64`). No admin rights are needed.
- The certificate subject is taken from the manifest's `Identity/@Publisher` (`CN=ZipFlash Contributors`),
  so manifest and signing certificate always match. A fresh self-signed code-signing certificate is
  generated for every build, exported to `dist\shell\ZipFlash.ShellExtension.pfx` and
  `dist\shell\integration\ZipFlash.ShellExtension.cer`, used to sign the MSIX, and then removed from
  `Cert:\CurrentUser\My`. Because the certificate changes per build, the MSIX signature is only valid
  for the certificate shipped next to it; a new installer trusts its own certificate.
- `scripts\build-release.ps1` calls this script and copies `dist\shell\integration` to
  `dist\portable\integration` before zipping and compiling `installer\zipflash.iss`.
  `.github\workflows\release.yml` does the same steps in CI.

## Registration

### Installed (admin install mode, Inno Setup)

1. `[Files]` installs `integration\*` to `{app}\integration` (the external location is `{app}`).
2. `[Run]` imports `{app}\integration\ZipFlash.ShellExtension.cer` into `LocalMachine\TrustedPeople`
   and `LocalMachine\Root` with `certutil` (the Root store is required for a self-signed MSIX;
   otherwise AppX deployment fails with `0x800B0109`).
3. `[Run]` (as the original user) executes `ZipFlash.exe --register-integration`. It writes the classic
   verbs, `InstallPath`, the App Paths entry and calls `Win11MenuIntegration.Register`, which runs
   `Add-AppxPackage -Path <app>\integration\ZipFlash.ShellExtension.msix -ExternalLocation <app>`
   hidden (with a 25 s timeout) and falls back to `Add-AppxPackage -Register <app>\integration\AppxManifest.xml -ExternalLocation <app>`
   if the signed package cannot be installed.
4. `[UninstallRun]` runs `ZipFlash.exe --unregister-integration` and, as a safety net,
   `Get-AppxPackage -Name ZipFlash.ShellExtension | Remove-AppxPackage`, then removes certificates with
   subject `CN=ZipFlash Contributors` from `LocalMachine\TrustedPeople` and `LocalMachine\Root` (hidden
   PowerShell with `X509Store`; non-elevated uninstalls skip this silently).

### Per-user install / portable / Settings toggle (no admin)

`ShellIntegration.Install` → `Win11MenuIntegration.Register` tries the same two commands:
`Add-AppxPackage -Path <msix> -ExternalLocation <app>` first (succeeds when the certificate was
trusted machine-wide, e.g. by an earlier admin install), then loose
`Add-AppxPackage -Register <manifest> -ExternalLocation <app>`, which works without admin when
**Developer Mode** is enabled. Failures and timeouts are logged to
`%TEMP%\ZipFlash\logs\shell-integration.log` and never throw; the classic verbs still work.
`ShellIntegration.Uninstall` calls `Win11MenuIntegration.Unregister`.

### Manual / developer

```powershell
# Stage and register the loose manifest for the current user (Developer Mode):
pwsh -NoProfile -File shell\register-shell.ps1 -AppDir C:\path\with\ZipFlash.exe -Loose
# Or let it try the signed MSIX first and fall back to loose registration:
pwsh -NoProfile -File shell\register-shell.ps1 -AppDir C:\path\with\ZipFlash.exe
# Inspect / remove:
pwsh -NoProfile -File shell\register-shell.ps1 -Status
pwsh -NoProfile -File shell\register-shell.ps1 -Unregister
```

Explorer caches context menu registrations: restart Explorer or sign out/in after registering or
removing the package (a newly registered command may not appear in an already-open Explorer window).
Unpackaged debugging: `Add-AppxPackage -Register <app>\integration\AppxManifest.xml -ExternalLocation <app>`.

## Tests

```powershell
pwsh -NoProfile -File shell\test-shell.ps1            # builds + direct COM harness
pwsh -NoProfile -File shell\test-shell.ps1 -Package   # also registers the sparse package and tests surrogate activation
```

`ShellExtHarness.exe` loads the DLL directly, creates the command through `DllGetClassObject` →
`IClassFactory`, and drives real `IShellItemArray` objects built from sample files. A stub
`ZipFlash.exe` records its raw command line and parsed `argv` so every `Invoke` is checked end to end.
Covered cases: root title/tooltip/icon/flags/state, single archive (4 children and all four
invocations), `.7z` paths with spaces, plain files, folder selection, folder selection with a
different view folder, `Directory\Background` (item + view folder, empty array + view folder, empty
array without view folder → `--compress` with no path), null items → hidden, multi-selection with an
archive, multiple archives, trailing-backslash quoting for drive roots, all 60 archive extensions
plus non-archive names, folder named `*.zip`, child `GetState` = `ECS_HIDDEN`/failing `Invoke` for
non-applicable items, `DllCanUnloadNow` and 250 create/enumerate/release cycles, registry lookup.

With `-Package` (Developer Mode, no admin needed) it stages a copy of `ZipFlash.exe` + `integration\`,
registers the loose manifest with `-ExternalLocation`, checks `Get-AppxPackage` and
`HKCR\PackagedCom\Package\<PFN>\Class\{CLSID}` (`DllPath = integration\ZipFlash.ShellExtension.dll`),
runs `ShellExtHarness.exe --cocreate` (`CoCreateInstance(CLSCTX_LOCAL_SERVER)` → `DllHost.exe`
surrogate → titles, subcommands, icon and `Invoke` via the proxy), and removes the registration.

## Known limitations

- **Signed MSIX installation needs admin** (or a machine-trusted certificate): `Add-AppxPackage -Path`
  validates the package signature in the AppX Deployment service (SYSTEM), which only trusts
  `LocalMachine\Root` / `LocalMachine\TrustedPeople`. A non-admin user can add a certificate to
  `CurrentUser\Root`/`TrustedPeople`, but that does not satisfy MSIX validation. Therefore:
  - admin install: cert imported machine-wide → signed MSIX installs and registers automatically;
  - per-user install / portable: loose `-Register` is used when Developer Mode is on; without
    Developer Mode the modern menu is skipped (classic verbs still work) and the log records why.
- The end-to-end appearance inside Explorer's modern context menu was not validated by
  automatically opening the menu in this environment (restarting Explorer would disturb the desktop
  session); registration, the packaged COM catalog, surrogate activation and the command behaviour
  are verified as described above.
- `ShellExtHarness.exe --cocreate` works for the registered CLSID because `CoCreateInstance` resolves
  packaged COM classes through `HKCR\PackagedCom\ClassIndex`; the exact pick among multiple packages
  registering the same CLSID is Explorer's concern.
- Only x64 is provided (the app and package are x64).
