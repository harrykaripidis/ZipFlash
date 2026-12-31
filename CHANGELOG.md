# Changelog

All notable changes to WinZip are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.0] - 2026-12-31

### Added

- Native Windows desktop app built with C# on .NET 10 and WPF, featuring dark and light themes and custom window chrome.
- Archive browser with folder navigation, breadcrumbs, search, sorting, and multi-select.
- Drag and drop: open an archive by dropping it on the window, or drop files/folders to start a new archive.
- Extraction with live progress, speed, ETA, and cancel; extract all entries or only the selection.
- Archive creation in 10 formats — 7Z, ZIP, TAR.GZ, TAR.XZ, TAR.BZ2, TAR, GZ, XZ, BZ2, and WIM — with six compression presets.
- Password protection: 7Z AES-256 with optional file-name encryption (`-mhe=on`) and ZIP AES-256.
- Archive integrity testing.
- Add files/folders and delete entries in 7Z, ZIP, and TAR archives.
- Transparent layered tarball support: `.tar.gz`/`.tgz`, `.tar.bz2`/`.tbz2`, `.tar.xz`/`.txz`, and `.tar.zst`/`.tzst` are browsed and extracted as a single archive.
- Browsing and extraction of 30+ additional formats through the bundled 7-Zip 26.02 engine, including RAR/RAR5, ZIPX/JAR/APK/EPUB/ODT, Zstandard, LZMA, CAB, ISO/UDF, DMG, MSI/Compound, NSIS, CHM/HXS, DEB/AR, RPM, CPIO, XAR/PKG, LZH/LHA, Unix compress `.Z`, APFS, APM, CramFS, ext2/3/4, FAT, GPT/MBR, HFS, NTFS, SquashFS, virtual disk images, split/sparse images, SWF/FLV, Base64, PE/ELF/Mach-O, and UEFI/IHEX/MUB.
- Recent archives list and JSON settings stored in `%APPDATA%\WinZip\settings.json` (or `settings.json` next to the executable in portable mode).
- Command-line arguments: `WinZip.exe <archive>` opens an archive, and `WinZip.exe <file-or-folder> ...` opens the New Archive page pre-filled with those items.
- Portable release (`WinZip-1.0.0-win-x64-portable.zip`: self-contained single-file `WinZip.exe` with `7z.exe`, `7z.dll`, and `portable.flag`) and per-machine Inno Setup installer (`WinZip-1.0.0-win-x64-setup.exe`).
- `SHA256SUMS.txt` checksums on the releases page.
- Automatic updates: quiet daily update checks against GitHub Releases (throttled, can be disabled), a manual **Check for updates** action in Settings and About, an update dialog with release notes and download progress, SHA-256 verification of downloaded files, and one-click install for both builds (setup wizard for installed copies; in-place file replacement and restart for portable copies).
- Motion design: page transitions, staggered Home entrance, animated sidebar pill, hover/press feedback, sliding toggle switches, animated dialogs, toast slide-in, task-overlay fade/scale and an animated progress bar — all disabled automatically when Windows animations are turned off.
- Accessibility: screen-reader/UI-automation names on icon buttons, fields, and navigation items.
- Crash resilience: unhandled UI errors are logged to `%TEMP%\WinZip\logs\error.log` and shown once in a guarded error dialog instead of taking the app down.
- Windows Explorer integration (per-user, no admin required): archive right-click verbs **Open with WinZip**, **Extract with WinZip…**, and **Extract here with WinZip**; **Compress with WinZip…** for files, folders, and folder backgrounds; command-line switches `--extract`, `--extract-here`, `--compress`, `--register-integration`, and `--unregister-integration`.
- Default apps integration: `WinZip.Archive` ProgID, `Applications\WinZip.exe`, `OpenWithProgids`, and `RegisteredApplications`/`Capabilities` entries so WinZip appears in **Open with** and **Settings → Default apps**; Settings gains an **Explorer integration** card with a toggle, status line, and an **Open Default apps** button.
- Installer registers the integration for the installing user during setup and removes it on uninstall.

### Notes

- Initial public release.
- Bundles the 7-Zip 26.02 console engine by Igor Pavlov, licensed under GNU LGPL 2.1+ with the unRAR restriction. RAR and RAR5 support is extraction-only; WinZip does not create RAR archives. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- WinZip is an independent open-source project and is not affiliated with Corel Corporation or the commercial WinZip product.

[Unreleased]: https://github.com/harrykaripidis/WinZip/commits/main
[1.0.0]: https://github.com/harrykaripidis/WinZip/releases
