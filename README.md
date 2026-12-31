<p align="center">
  <img src="assets/logo-256.png" width="96" alt="WinZip logo">
</p>

<h1 align="center">WinZip</h1>

<p align="center">
  <strong>Fast, sleek, open-source archiving for Windows.</strong>
</p>

<p align="center">
  <a href="https://github.com/harrykaripidis/WinZip/releases"><img src="https://img.shields.io/github/v/release/harrykaripidis/WinZip?style=flat-square&amp;label=release&amp;color=22c55e" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue?style=flat-square" alt="License: MIT"></a>
  <a href="https://github.com/harrykaripidis/WinZip"><img src="https://img.shields.io/badge/platform-Windows%20x64-0078D6?style=flat-square&amp;logo=windows&amp;logoColor=white" alt="Platform: Windows x64"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&amp;logo=dotnet&amp;logoColor=white" alt=".NET 10"></a>
</p>

WinZip is a modern, open-source archive manager for Windows, built with **C#**, **.NET 10**, and **WPF**. It wraps the bundled **7-Zip 26.02** console engine in a sleek native interface: browse, extract, create, and maintain archives with live progress, password protection, transparent tarball support, and no clutter.

---

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/home-dark.png" alt="WinZip home screen in the dark theme"></td>
    <td width="50%"><img src="docs/screenshots/archive-dark.png" alt="WinZip archive browser in the dark theme"></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/screenshots/create-dark.png" alt="WinZip New Archive page in the dark theme"></td>
    <td width="50%"><img src="docs/screenshots/formats-dark.png" alt="WinZip supported formats page in the dark theme"></td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/home-light.png" alt="WinZip home screen in the light theme" width="100%">
</p>

<p align="center">
  <img src="docs/screenshots/settings-dark.png" alt="WinZip settings: themes, extraction and compression defaults" width="100%">
</p>

## Features

- **Modern interface** — dark and light themes, custom window chrome, and a clean layout focused on your archives.
- **Drag and drop** — drop an archive to open it, or drop files and folders to start a new archive.
- **Archive browser** — folder navigation with breadcrumbs, search, sorting, and multi-select.
- **Extraction with feedback** — live progress, speed, and ETA, with a cancel button; extract the whole archive or just the selected entries.
- **Compression** — create archives in 10 formats with six compression presets.
- **Password protection** — 7Z with AES-256 and optional file-name encryption (`-mhe=on`); ZIP with AES-256.
- **Test integrity** — verify an archive without extracting it.
- **Edit archives** — add files or folders and delete entries in 7Z, ZIP, and TAR archives.
- **Layered tarballs** — `.tar.gz` / `.tgz`, `.tar.bz2` / `.tbz2`, `.tar.xz` / `.txz`, and `.tar.zst` / `.tzst` are browsed and extracted as a single archive.
- **Recent archives** — get back to the archives you worked with recently.
- **Windows Explorer integration** — right-click any archive for **Open with WinZip**, **Extract with WinZip…** and **Extract here with WinZip**, right-click any file or folder for **Compress with WinZip…**, and pick WinZip from **Open with** or **Settings → Default apps**.
- **Automatic updates** — quiet daily checks on GitHub Releases, SHA-256 verified downloads, and one-click updates for both the installed and portable builds.
- **Polished motion** — smooth page transitions, animated dialogs, sliding switches, a live progress bar, and toast notifications, all respecting Windows' animation setting.
- **Accessible by design** — full keyboard navigation and screen-reader names on controls.
- **Crash-safe** — unexpected errors are logged to `%TEMP%\WinZip\logs\error.log` and never take the app down.
- **JSON settings** — preferences are stored as readable JSON.

## Supported formats

**40+ formats supported; create 10, open 30+ more.** WinZip supports everything the bundled 7-Zip 26.02 engine can open or create. The exact catalog lives in [`src/WinZip.Core/FormatRegistry.cs`](src/WinZip.Core/FormatRegistry.cs) and is also shown on the app's **Formats** page.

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

> **RAR is extraction-only.** WinZip never creates or modifies RAR archives. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the unRAR license restriction.

## Download

Get the latest release from the [Releases page](https://github.com/harrykaripidis/WinZip/releases). Release builds target 64-bit Windows (`win-x64`).

| Asset | Description |
| --- | --- |
| `WinZip-1.0.0-win-x64-portable.zip` | **Portable build.** Self-contained single-file `WinZip.exe` plus `7z.exe`, `7z.dll`, and `portable.flag` (which keeps settings next to the executable). Extract anywhere and run. |
| `WinZip-1.0.0-win-x64-setup.exe` | **Installer.** Built with Inno Setup; installs per-machine into Program Files and creates Start Menu and Desktop shortcuts. |
| `SHA256SUMS.txt` | SHA-256 checksums for the release assets. |

## Usage

- **Open an archive** — drag it onto the window, or choose one from **Home** (recent archives are listed there too).
- **Create an archive** — drag files or folders onto the window and choose **New archive**, then pick a format, a compression preset, and optional password protection.
- **Work inside an archive** — navigate folders with the breadcrumbs, search and sort entries, then extract everything or only the selection, test integrity, add files or folders, or delete entries (7Z, ZIP, and TAR).
- **Passwords** — 7Z archives use AES-256 with optional file-name encryption (`-mhe=on`); ZIP archives use AES-256.
- **From Explorer** — right-click an archive for **Open with WinZip**, **Extract with WinZip…**, or **Extract here with WinZip**; right-click any file or folder for **Compress with WinZip…**. Manage these menus and jump to Windows Default apps from **Settings → Explorer integration**.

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
WinZip.exe <archive>                 Open an archive
WinZip.exe <file-or-folder> ...      Open the New Archive page with these items
WinZip.exe --extract <archive>       Open an archive and show the Extract dialog
WinZip.exe --extract-here <archive>  Extract an archive into its own folder
WinZip.exe --compress <path> ...     Start a new archive with the items
WinZip.exe --register-integration    Add Explorer menus + Default apps entry (current user)
WinZip.exe --unregister-integration  Remove the Explorer menus + Default apps entry
```

For example:

```powershell
WinZip.exe .\backup.7z
WinZip.exe .\report.docx .\photos\
```

## Settings

Settings are saved as JSON:

| Build | Location |
| --- | --- |
| Installed | `%APPDATA%\WinZip\settings.json` |
| Portable | `settings.json` next to `WinZip.exe` |

Portable mode is switched on by the `portable.flag` file shipped in the portable zip (or by setting `WINZIP_PORTABLE=1`). Keep the app folder together and your preferences, recent archives, and theme travel with it.

## Explorer integration & Default apps

WinZip registers itself per-user (no administrator rights needed) so Windows Explorer and the **Default apps** page can offer it:

- **Archive right-click menu** — **Open with WinZip**, **Extract with WinZip…** (opens the archive and its Extract dialog) and **Extract here with WinZip** (extracts straight into the archive's folder using your overwrite preference).
- **Compress from anywhere** — **Compress with WinZip…** on any file or folder, or on a folder background, opens the New archive page pre-filled with your selection.
- **Default apps / Open with** — WinZip registers its `WinZip.Archive` ProgID, an `Open with` entry and its `RegisteredApplications` capabilities, so it shows up in **Open with** and in **Settings → Apps → Default apps**. Use **Settings → Explorer integration → Open Default apps** to pick WinZip as the default for `.zip`, `.7z`, `.rar`, and the other archive types.

The setup program enables this integration automatically for the installing user and removes it on uninstall. Portable builds and installed builds can toggle it any time under **Settings → Explorer integration**. Windows 11 shows classic registry verbs under **Show more options** in the right-click menu; Windows 10 lists them directly.

## Automatic updates

WinZip updates itself from the [GitHub Releases](https://github.com/harrykaripidis/WinZip/releases) of this repository:

- **Quiet checks** — on startup, at most once every 24 hours, WinZip asks GitHub for the latest release. When a newer version exists, a toast appears with a **View update** action; nothing interrupts your work. Turn this off under **Settings → Updates** or by setting `WINZIP_NO_UPDATE_CHECK=1`.
- **Manual check** — use **Check now** in Settings or **Check for updates** on the About page to see the release notes and download size before updating.
- **Right build for your install** — installed copies download `WinZip-<version>-win-x64-setup.exe` and hand over to the setup wizard; portable copies download `WinZip-<version>-win-x64-portable.zip`, replace the files in place, and restart automatically.
- **Verified downloads** — files are checked against the release's `SHA256SUMS.txt` when it is published, and nothing runs if the checksum doesn't match.

## Build from source

**Requirements:** Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Build the solution
dotnet build WinZip.sln -c Release

# Run the tests
dotnet test tests/WinZip.Core.Tests/WinZip.Core.Tests.csproj -c Release

# Launch the app
dotnet run --project src/WinZip.App/WinZip.App.csproj
```

### Publish a portable build

```powershell
dotnet publish src/WinZip.App/WinZip.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist/portable
```

### Build the release packages

```powershell
.\scripts\build-release.ps1
```

This builds the portable zip and the setup executable locally. Building the installer requires [Inno Setup](https://jrsoftware.org/isinfo.php) (`ISCC.exe`).

## Project structure

```text
WinZip/
├── src/
│   ├── WinZip.Core/            # Archive engine wrapper, format registry, update service, models, formatting
│   └── WinZip.App/             # WPF app: views, themes, animations, services, view models
├── tests/
│   └── WinZip.Core.Tests/      # Automated tests for WinZip.Core (archives + update service)
├── tools/
│   └── 7zip/                   # Bundled 7-Zip 26.02 engine (7z.exe, 7z.dll) + License.txt
├── assets/                     # Logos and application icons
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

WinZip is free and open-source software released under the [MIT License](LICENSE).

Release builds bundle the [7-Zip](https://www.7-zip.org/) 26.02 console engine by Igor Pavlov, licensed under the GNU LGPL 2.1 or later with the unRAR restriction; RAR/RAR5 support is extraction-only. WinZip uses .NET 10 and WPF, licensed by Microsoft under the MIT License. Full details are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Trademark note

WinZip is an independent open-source project and is not affiliated with Corel Corporation or the commercial WinZip product. "WinZip" is used here as the project's own name; if you intend to publish a commercial fork or derivative, consider choosing a different name to avoid confusion.
