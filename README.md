<p align="center">
  <img src="assets/logo-256.png" width="96" alt="ZipFlash logo">
</p>

<h1 align="center">ZipFlash</h1>

<p align="center">
  <strong>Fast, sleek, open-source archiving for Windows.</strong>
</p>

<p align="center">
  <a href="https://github.com/harrykaripidis/ZipFlash/releases"><img src="https://img.shields.io/github/v/release/harrykaripidis/ZipFlash?style=flat-square&amp;label=release&amp;color=22c55e" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue?style=flat-square" alt="License: MIT"></a>
  <a href="https://github.com/harrykaripidis/ZipFlash"><img src="https://img.shields.io/badge/platform-Windows%20x64-0078D6?style=flat-square&amp;logo=windows&amp;logoColor=white" alt="Platform: Windows x64"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt=".NET 10"></a>
</p>

> **Renamed:** ZipFlash was previously published as WinZip (v1.0.0 – v1.1.0) and was renamed in v1.1.1 to avoid confusion with Corel's commercial WinZip product. See [Name & trademark](#name--trademark).

ZipFlash is a modern, open-source archive manager for Windows, built with **C#**, **.NET 10**, and **WPF**. It wraps the bundled **7-Zip 26.02** console engine in a sleek native interface: browse, extract, create, and maintain archives with live progress, password protection, transparent tarball support, and no clutter.

---

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/home-dark.png" alt="ZipFlash home screen in the dark theme"></td>
    <td width="50%"><img src="docs/screenshots/archive-dark.png" alt="ZipFlash archive browser in the dark theme"></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/screenshots/create-dark.png" alt="ZipFlash New Archive page in the dark theme"></td>
    <td width="50%"><img src="docs/screenshots/formats-dark.png" alt="ZipFlash supported formats page in the dark theme"></td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/home-light.png" alt="ZipFlash home screen in the light theme" width="100%">
</p>

<p align="center">
  <img src="docs/screenshots/settings-dark.png" alt="ZipFlash settings: themes, extraction and compression defaults" width="100%">
</p>

## Features

- **Modern interface** — dark and light themes, custom window chrome, and a clean layout focused on your archives.
- **Snappy startup** — ReadyToRun-compiled, uncompressed single-file executable opens in about 0.7 s (about 1.2 s on the very first launch); adding huge folders to a new archive never freezes the window because sizes are summed in the background.
- **Drag and drop** — drop an archive to open it, or drop files and folders to start a new archive.
- **Archive browser** — folder navigation with breadcrumbs, search, sorting, multi-select, and smooth animated mouse-wheel scrolling.
- **Extraction with feedback** — live progress, speed, and ETA, with pause, resume and cancel; extract the whole archive or just the selected entries.
- **Pause & Resume** — freeze compression, extraction, testing or add-to-archive at any moment and continue exactly where you left off. Engine processes (including both processes of streaming `.tar.xz`/`.tar.bz2`/`.tar.zst`) are suspended, in-process `.tar.gz` work pauses cooperatively, speed/ETA exclude paused time, and Cancel/Esc still works while paused. Pausing isn't offered for opening/listing archives, refresh, update checks or removing entries.
- **Compact progress window** — compressing, extracting and testing run in one small dialog-sized progress window (580 px, the same width as the Extract box) instead of a big overlay covering the main window; quick tasks never flash it.
- **Faster than the engine's default wrapper** — `.tar.gz` creation is a single in-process pass (3.2× faster than before, 3.3× faster than 7-Zip's two-step flow on our 100 MB benchmark), listing is up to 4.5× faster, testing up to 8.3×; `.tar.xz` / `.tar.bz2` / `.tar.zst` list/test/extract stream without temporary files, and `.tar.xz` / `.tar.bz2` creation streams the TAR straight into 7-Zip too (~6–22% faster than raw 7-Zip's two-step flow, no temp `.tar`). Plain 7Z/ZIP operations match raw 7-Zip CLI speed (same engine), with duplicate passes removed.
- **Two languages** — English and Ελληνικά, switchable any time from **Settings → Appearance → Language**.
- **Compression** — create archives in 10 formats with six compression presets.
- **Password protection** — 7Z with AES-256 and optional file-name encryption (`-mhe=on`); ZIP with AES-256.
- **Test integrity** — verify an archive without extracting it.
- **Edit archives** — add files or folders and delete entries in 7Z, ZIP, and TAR archives.
- **Layered tarballs** — `.tar.gz` / `.tgz`, `.tar.bz2` / `.tbz2`, `.tar.xz` / `.txz`, and `.tar.zst` / `.tzst` are browsed and extracted as a single archive.
- **Recent archives** — get back to the archives you worked with recently.
- **Windows Explorer integration** — on Windows 11 a **ZipFlash ›** submenu appears directly in the first right-click menu (*Extract here with ZipFlash*, *Extract to folder…*, *Open with ZipFlash*, *Compress with ZipFlash…*) via a signed sparse MSIX shell extension; classic **Open with ZipFlash / Extract / Extract here / Compress** verbs are registered as fallback, and ZipFlash is selectable in **Open with** and **Settings → Default apps**.
- **Automatic updates** — checks GitHub Releases on every launch, verifies the normal Windows installer with SHA-256, and hands over to it with one click.
- **Polished motion** — smooth page transitions, animated dialogs, sliding switches, a live progress bar, and toast notifications, all respecting Windows' animation setting.
- **Accessible by design** — full keyboard navigation and screen-reader names on controls.
- **Crash-safe** — unexpected errors are logged to `%TEMP%\ZipFlash\logs\error.log` and never take the app down.
- **JSON settings** — preferences are stored as readable JSON.

## Supported formats

**40+ formats supported; create 10, open 30+ more.** ZipFlash supports everything the bundled 7-Zip 26.02 engine can open or create. The exact catalog lives in [`src/ZipFlash.Core/FormatRegistry.cs`](src/ZipFlash.Core/FormatRegistry.cs) and is also shown on the app's **Formats** page.

### Create (10)

| Format | Extensions | Notes |
| --- | --- | --- |
| 7Z | `.7z` | Best compression, AES-256, optional encrypted file names |
| ZIP | `.zip` | Universal compatibility, optional AES-256 |
| TAR.GZ | `.tar.gz`, `.tgz` | Gzip-compressed tarball |
| TAR.XZ | `.tar.xz`, `.txz` | XZ-compressed tarball |
| TAR.BZ2 | `.tar.bz2`, `.tbz2`, `.tbz` | Bzip2-compressed tarball |
| TAR | `.tar` | Uncompressed tape archive |
| GZ | `.gz` | Single-file gzip |
| XZ | `.xz` | Single-file XZ |
| BZ2 | `.bz2`, `.bzip2` | Single-file bzip2 |
| WIM | `.wim` | Windows Imaging Format |

### Open and extract (30+ more)

| Group | Formats |
| --- | --- |
| **Archives** | RAR / RAR5 (extraction only), ZIPX / JAR / APK / IPA / EPUB / ODT / ODS / APPX / XPI, Zstandard (`.zst`, `.tar.zst`), LZMA, CPIO, LZH / LHA, Unix compress (`.Z`, `.taz`) |
| **Packages & installers** | CAB, MSI / Compound (MSI, MSP, MSM, OLE compound documents), NSIS, CHM / HXS, DEB / AR, RPM, XAR / PKG |
| **Disk & file-system images** | ISO / UDF, DMG, APFS, APM, CramFS, ext2/3/4, FAT, GPT / MBR, HFS, NTFS, SquashFS, VHD / VHDX / VDI / VMDK / QCOW, split and sparse images |
| **Other** | SWF / FLV, Base64, PE / ELF / Mach-O, UEFI / IHEX / MUB |

> **RAR is extraction-only.** ZipFlash never creates or modifies RAR archives. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the unRAR license restriction.

## Download

Get the latest release from the [Releases page](https://github.com/harrykaripidis/ZipFlash/releases). Release builds target 64-bit Windows (`win-x64`).

| Asset | Description |
| --- | --- |
| `ZipFlash-1.1.1-win-x64-portable.zip` | **Portable build.** Self-contained single-file `ZipFlash.exe` plus `7z.exe`, `7z.dll`, and `portable.flag` (which keeps settings next to the executable). Extract anywhere and run. |
| `ZipFlash-1.1.1-win-x64-setup.exe` | **Installer.** Built with Inno Setup; installs per-machine into Program Files and creates Start Menu and Desktop shortcuts. |
| `WinZip-1.1.1-win-x64-setup.exe` | **Legacy updater bridge.** Byte-identical copy of the installer under the old WinZip asset name, so WinZip 1.0/1.1 installations (whose updater only recognizes `WinZip-*` files) can discover this release and upgrade to ZipFlash. Installing it uninstalls the old WinZip. |
| `SHA256SUMS.txt` | SHA-256 checksums for the release assets. |

## Usage

- **Open an archive** — drag it onto the window, or choose one from **Home** (recent archives are listed there too).
- **Create an archive** — drag files or folders onto the window and choose **New archive**, then pick a format, a compression preset, and optional password protection.
- **Work inside an archive** — navigate folders with the breadcrumbs, search and sort entries, then extract everything or only the selection, test integrity, add files or folders, or delete entries (7Z, ZIP, and TAR).
- **Passwords** — 7Z archives use AES-256 with optional file-name encryption (`-mhe=on`); ZIP archives use AES-256.
- **From Explorer** — right-click an archive for **Open with ZipFlash**, **Extract with ZipFlash…**, or **Extract here with ZipFlash**; right-click any file or folder for **Compress with ZipFlash…**. Manage these menus and jump to Windows Default apps from **Settings → Explorer integration**.

### Keyboard shortcuts

| Shortcut | Action (archive view) |
| --- | --- |
| <kbd>Enter</kbd> | Open the selected entry |
| <kbd>Backspace</kbd> | Go up one folder |
| <kbd>Ctrl</kbd>+<kbd>A</kbd> | Select all entries |
| <kbd>Delete</kbd> | Delete the selected entries (when the format supports editing) |
| <kbd>F5</kbd> | Refresh the archive |

### Command line

```text
ZipFlash.exe <archive>                 Open an archive
ZipFlash.exe <file-or-folder> ...      Open the New Archive page with these items
ZipFlash.exe --extract <archive>       Open an archive and show the Extract dialog
ZipFlash.exe --extract-here <archive>  Extract an archive into its own folder
ZipFlash.exe --compress <path> ...     Start a new archive with the items
ZipFlash.exe --register-integration    Add Explorer menus + Default apps entry (current user)
ZipFlash.exe --unregister-integration  Remove the Explorer menus + Default apps entry
```

For example:

```powershell
ZipFlash.exe .\backup.7z
ZipFlash.exe .\report.docx .\photos\
```

## Settings

Settings are saved as JSON:

| Build | Location |
| --- | --- |
| Installed | `%APPDATA%\ZipFlash\settings.json` |
| Portable | `settings.json` next to `ZipFlash.exe` |

Portable mode is switched on by the `portable.flag` file shipped in the portable zip (or by setting `ZIPFLASH_PORTABLE=1`). Keep the app folder together and your preferences, recent archives, and theme travel with it.

The interface language is stored as `"Language": "en"` or `"el"` in the same settings file and can be changed any time from **Settings → Appearance → Language** (English / Ελληνικά); ZipFlash restarts automatically to apply the new language.

<p align="center">
  <img src="docs/screenshots/home-el.png" alt="ZipFlash in Greek (Ελληνικά)" width="100%">
</p>

## Explorer integration & Default apps

ZipFlash integrates with Windows Explorer and the **Default apps** page so it's available from the first right-click menu on Windows 11 and from **Open with** everywhere:

- **Windows 11 top-level menu** — a **ZipFlash ›** submenu appears directly in the modern right-click menu (no *Show more options* needed):
  - For an archive: **Extract here with ZipFlash**, **Extract to folder…**, **Open with ZipFlash**, **Compress with ZipFlash…**
  - For files/folders or folder backgrounds: **Compress with ZipFlash…** (or *Compress this folder with ZipFlash…*)
  - This is powered by a native `IExplorerCommand` shell extension (`ZipFlash.ShellExtension.dll`) shipped in a signed sparse MSIX package (`integration\ZipFlash.ShellExtension.msix`) — see [`shell/README.md`](shell/README.md).
- **Classic right-click verbs (fallback / Windows 10)** — **Open with ZipFlash**, **Extract with ZipFlash…**, **Extract here with ZipFlash**, and **Compress with ZipFlash…** are registered per-user in the registry. On Windows 11 without the modern menu package they appear under **Show more options**; on Windows 10 they appear directly.
- **Default apps / Open with** — ZipFlash registers its `ZipFlash.Archive` ProgID, an `Open with` entry and its `RegisteredApplications` capabilities, so it shows up in **Open with** and in **Settings → Apps → Default apps**. Use **Settings → Explorer integration → Open Default apps** to pick ZipFlash as the default for `.zip`, `.7z`, `.rar`, and the other archive types.

The setup program registers everything automatically (including trusting the bundled self-signed package certificate in the machine's Trusted People/Root stores and installing the sparse package) and removes it on uninstall. Portable builds and Settings → **Explorer integration** register the classic verbs and best-effort register the modern menu too: without administrator rights Windows only allows the signed package to be registered after its certificate is trusted, so the loose-layout registration is used when Developer Mode is available; otherwise the classic verbs remain available under *Show more options*. Restart Explorer (or sign out and back in) after enabling the integration for the modern menu to appear.

## Automatic updates

ZipFlash updates itself from the [GitHub Releases](https://github.com/harrykaripidis/ZipFlash/releases) of this repository:

- **Check on every launch** — every time ZipFlash starts it asks GitHub for the latest release. When a newer version exists, a toast appears with a **View update** action; nothing interrupts your work and nothing installs without your click. Turn this off under **Settings → Updates** or by setting `ZIPFLASH_NO_UPDATE_CHECK=1`.
- **Manual check** — use **Check now** in Settings or **Check for updates** on the About page to see the release notes and download size before updating.
- **Always the normal installer** — updates download `ZipFlash-<version>-win-x64-setup.exe` (the regular Windows setup, never the portable archive), then ZipFlash closes and hands over to the setup program.
- **Verified downloads** — files are checked against the release's `SHA256SUMS.txt` when it is published, and nothing runs if the checksum doesn't match.
- **Updating from WinZip (v1.0.0 / v1.1.0)** — those releases check the renamed repository through GitHub's redirect, but their updater only recognizes `WinZip-*` assets. Each release therefore also publishes `WinZip-<version>-win-x64-setup.exe` (identical to the ZipFlash setup). When a WinZip installation runs it, the ZipFlash installer first uninstalls the old WinZip and then installs ZipFlash; WinZip 1.0.0 and 1.1.0 end up on the latest version in one step. From ZipFlash 1.1.1 onward the normal `ZipFlash-*` updater is used.

## Build from source

**Requirements:** Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Build the solution
dotnet build ZipFlash.sln -c Release

# Run the tests
dotnet test tests/ZipFlash.Core.Tests/ZipFlash.Core.Tests.csproj -c Release

# Launch the app
dotnet run --project src/ZipFlash.App/ZipFlash.App.csproj
```

### Publish a portable build

```powershell
dotnet publish src/ZipFlash.App/ZipFlash.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=false -p:PublishReadyToRun=true -o dist/portable
```

The release build leaves the single-file executable uncompressed and ReadyToRun-compiled so ZipFlash opens fast (~0.7 s instead of ~1.0 s, and ~1.2 s instead of ~7.7 s on first launch). The portable ZIP and setup still compress the executable for download.

### Build the release packages

```powershell
.\scripts\build-release.ps1
```

This builds the portable zip and the setup executable locally. Building the installer requires [Inno Setup](https://jrsoftware.org/isinfo.php) (`ISCC.exe`).

## Project structure

```text
ZipFlash/
├── src/
│   ├── ZipFlash.Core/            # Archive engine wrapper, format registry, update service, models, formatting
│   └── ZipFlash.App/             # WPF app: views, themes, animations, services, view models
├── tests/
│   └── ZipFlash.Core.Tests/      # Automated tests for ZipFlash.Core (archives + update service)
├── tools/
│   └── 7zip/                   # Bundled 7-Zip 26.02 engine (7z.exe, 7z.dll) + License.txt
├── assets/                     # Logos and application icons
├── shell/                      # Windows 11 IExplorerCommand shell extension + sparse MSIX package
├── installer/                  # Inno Setup installer script
├── scripts/                    # Release build and helper scripts
├── .github/workflows/          # CI and release automation
├── docs/screenshots/           # Screenshots used in this README
├── CHANGELOG.md
├── CONTRIBUTING.md
├── LICENSE
├── THIRD-PARTY-NOTICES.md
└── README.md
```

## Contributing

Contributions are welcome. For larger changes, please open an issue first so the approach can be discussed. See [CONTRIBUTING.md](CONTRIBUTING.md) for build instructions, coding style, and the pull request checklist.

## License

ZipFlash is free and open-source software released under the [MIT License](LICENSE).

Release builds bundle the [7-Zip](https://www.7-zip.org/) 26.02 console engine by Igor Pavlov, licensed under the GNU LGPL 2.1 or later with the unRAR restriction; RAR/RAR5 support is extraction-only. ZipFlash uses .NET 10 and WPF, licensed by Microsoft under the MIT License. Full details are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Name & trademark

ZipFlash was previously published as **WinZip** (v1.0.0 and v1.1.0) and was renamed in v1.1.1 to avoid confusion with Corel Corporation's commercial WinZip product. ZipFlash is an independent open-source project and is not affiliated with Corel Corporation or any other archive software vendor. Releases up to v1.1.0 remain available under their original names as project history.
