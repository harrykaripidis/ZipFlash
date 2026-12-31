# Changelog

All notable changes to ZipFlash are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.1.1] - 2026-12-31 — ZipFlash 1.1.1 (Renamed)

### Changed

- **Renamed the project from WinZip to ZipFlash** to avoid confusion with Corel Corporation's commercial WinZip product (nothing else changed in the app's feature set). The release title is **ZipFlash 1.1.1 (Renamed)**.
- Everything now uses the ZipFlash name: `ZipFlash.exe` and the `ZipFlash.Core` / `ZipFlash.App` projects, portable/setup artifacts (`ZipFlash-1.1.1-win-x64-portable.zip`, `ZipFlash-1.1.1-win-x64-setup.exe`), installer identity and shell integration, registry keys (`Software\ZipFlash`), ProgID (`ZipFlash.Archive`), Windows 11 sparse package and shell extension (`ZipFlash.ShellExtension.dll`, `ZipFlash.ShellExtension.msix`, CLSID `{C4F1D2B8-7A55-4E63-9B0D-2F6E8A1C5D42}`), environment variables (`ZIPFLASH_7Z`, `ZIPFLASH_PORTABLE`, `ZIPFLASH_START_PAGE`, `ZIPFLASH_NO_UPDATE_CHECK`), docs, settings and UI text (English and Greek).
- GitHub repository renamed to [`harrykaripidis/ZipFlash`](https://github.com/harrykaripidis/ZipFlash); the update feed now points there. Releases v1.0.0 and v1.1.0 remain available under their original WinZip names as history.

### Fixed

- **Existing WinZip installations can now find and install the renamed app.** WinZip 1.0.0/1.1.0 checks the renamed repository correctly through GitHub's redirect, but its updater only recognizes release assets whose names start with `WinZip-`. The first 1.1.1 upload had only `ZipFlash-*` assets, so the old app treated the release as having no installable file and reported no new updates. The re-uploaded release adds `WinZip-1.1.1-win-x64-setup.exe`, a byte-identical copy of the ZipFlash setup (also listed in `SHA256SUMS.txt`), so the old WinZip updater sees the release, verifies its checksum and downloads it. Each future release includes the same `WinZip-<version>-win-x64-setup.exe` compatibility copy.
- **Upgrading from WinZip no longer leaves a second app behind.** The ZipFlash installer now detects an existing WinZip 1.0/1.1 installation (per-user or per-machine, under the old AppId) and silently runs its uninstaller before installing ZipFlash. This removes the old program files, Start-menu entries, Explorer verbs, registry keys and the old `WinZip.ShellExtension` Windows 11 package/certificate trust before registering ZipFlash.

## [1.1.0] - 2026-12-31

### Added

- **Pause / Resume** for compression, extraction, integrity tests and add-to-archive: suspends/resumes the 7-Zip engine processes (including both processes of streaming `.tar.xz`/`.tar.bz2`/`.tar.zst`), and cooperatively pauses the in-process `.tar.gz` reader/creator. The progress window gains a Pause/Resume button, an amber **PAUSED** pill and a "Paused — progress is frozen until you press Resume." line; the sheen freezes while paused, speed/ETA/elapsed exclude paused time, and Cancel/Esc still works while paused and cleans up partial files. Pausing is not offered for opening/listing, refresh, update checks or removing entries.
- **Compact progress window**: compressing, extracting, testing and update checks now run in one small dialog-sized window (580 px wide — the same size as the Extract box) instead of a large overlay covering the main window. It appears only for tasks running longer than ~180 ms, disables the main window while open, supports Cancel/Esc, and closes itself automatically.
- **Smooth animated scrolling** everywhere: mouse-wheel scrolling glides with a 200 ms ease-out animation in pages, the sidebar, the archive list, dialogs and popup lists; rapid wheel notches accumulate and retarget smoothly, Shift+wheel scrolls horizontally, and it respects Windows' animation setting.
- **Greek (Ελληνικά) language support**: new **Language** selector in Settings → Appearance (English / Ελληνικά); the app restarts instantly in the chosen language. The interface, dialogs, tooltips, validation messages and format descriptions are localized.
- **Windows 11 top-level context menu**: ZipFlash appears directly in the first Windows 11 right-click menu (like WinRAR) with a **ZipFlash** cascading submenu — *Extract here with ZipFlash*, *Extract to folder…*, *Open with ZipFlash* for archives and *Compress with ZipFlash…* for files, folders and folder backgrounds. Implemented with a native `IExplorerCommand` shell extension shipped in a signed sparse MSIX package; the classic registry verbs stay as a fallback.
- **Update checks on every launch**: ZipFlash now checks GitHub for a newer release each time it starts (no 24-hour throttle) and shows the "Update available" toast every launch until you update. The checks remain silent, non-blocking, optional in Settings, and can be disabled with `ZIPFLASH_NO_UPDATE_CHECK=1`.
- **Normal installer updates only**: the updater always downloads `ZipFlash-<version>-win-x64-setup.exe` (the regular Windows setup) and never downloads or applies the portable ZIP.

### Performance

- **Layered tarballs are dramatically faster**:
  - `.tar.gz` / `.tgz` creation is now a single in-process pass (the built-in tar writer feeding `GZipStream` directly, with no temporary `.tar` on disk); listing, testing and extraction run in-process too, with fallback to 7-Zip for links, special entries or concatenated gzip files.
  - `.tar.xz`, `.tar.bz2` and `.tar.zst` listing/testing/extraction now stream the decompressed TAR straight into 7-Zip — no temporary `.tar` extraction step.
  - `.tar.xz` / `.tar.bz2` creation now streams the TAR straight into 7-Zip's stdin — no temporary `.tar` file. Interleaved benchmarks against raw 7-Zip two-step CLI show ~22% faster small `.tar.bz2` creation and ~6% (bz2) / ~9% (xz) faster 100 MB mixed-tarball creation, with identical archive sizes.
  - Benchmarks on a 100 MB mixed dataset (median): `tar.gz` create **4.38 s → 1.35 s** (3.2× faster; raw 7-Zip two-step: 4.47 s), list **188 ms → 41.5 ms** (4.5×), extract **422 ms → 275 ms** (1.5×), test **307 ms → 36.9 ms** (8.3×). With 1,500 small files, list/test drop from ~80 ms to ~4 ms.
- **ZIP / 7Z stay at parity with raw 7-Zip 26.02** (the same engine invocation is used), while removing duplicate work: "Test archive" no longer lists the whole archive first (ZIP test ~2× faster; many-file ZIP test 89.5 → 44.7 ms).
- **Fixed live progress for 7Z/TAR operations**: 7-Zip 26 prints progress lines without the numeric item column (`6% + file`); the parser now accepts both formats, so percentages and speed animate correctly for every format.
- Per-operation fixed overhead: ~17–25 ms for single-step 7Z/ZIP (engine process startup, the same as running 7z.exe), under 2 ms for in-process `.tar.gz`.

- **Faster startup**: release builds are now ReadyToRun-compiled and no longer compressed inside the single-file executable — launching takes about **0.7 s** (down from ~1.0 s) and the very first launch about **1.2 s** (down from ~7.7 s); the portable ZIP and setup still compress the executable for download.
- **Responsive New Archive page**: adding large folders no longer blocks the UI while their total size is summed — folder sizes are calculated in the background and appear as they finish.

### Changed

- Title-bar version badge now reflects the running version (`v1.1`).
- Version metadata bumped to 1.1.0 across the app, installer and release workflow.

### Fixed

- Progress bars stuck at 0% for 7Z/TAR creation, extraction and testing.
- Progress speed and ETA no longer count time spent paused.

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
- Recent archives list and JSON settings stored in `%APPDATA%\ZipFlash\settings.json` (or `settings.json` next to the executable in portable mode).
- Command-line arguments: `ZipFlash.exe <archive>` opens an archive, and `ZipFlash.exe <file-or-folder> ...` opens the New Archive page pre-filled with those items.
- Portable release (`ZipFlash-1.0.0-win-x64-portable.zip`: self-contained single-file `ZipFlash.exe` with `7z.exe`, `7z.dll`, and `portable.flag`) and per-machine Inno Setup installer (`ZipFlash-1.0.0-win-x64-setup.exe`).
- `SHA256SUMS.txt` checksums on the releases page.
- Automatic updates: quiet daily update checks against GitHub Releases (throttled, can be disabled), a manual **Check for updates** action in Settings and About, an update dialog with release notes and download progress, SHA-256 verification of downloaded files, and one-click install for both builds (setup wizard for installed copies; in-place file replacement and restart for portable copies).
- Motion design: page transitions, staggered Home entrance, animated sidebar pill, hover/press feedback, sliding toggle switches, animated dialogs, toast slide-in, task-overlay fade/scale and an animated progress bar — all disabled automatically when Windows animations are turned off.
- Accessibility: screen-reader/UI-automation names on icon buttons, fields, and navigation items.
- Crash resilience: unhandled UI errors are logged to `%TEMP%\ZipFlash\logs\error.log` and shown once in a guarded error dialog instead of taking the app down.
- Windows Explorer integration (per-user, no admin required): archive right-click verbs **Open with ZipFlash**, **Extract with ZipFlash…**, and **Extract here with ZipFlash**; **Compress with ZipFlash…** for files, folders, and folder backgrounds; command-line switches `--extract`, `--extract-here`, `--compress`, `--register-integration`, and `--unregister-integration`.
- Default apps integration: `ZipFlash.Archive` ProgID, `Applications\ZipFlash.exe`, `OpenWithProgids`, and `RegisteredApplications`/`Capabilities` entries so ZipFlash appears in **Open with** and **Settings → Default apps**; Settings gains an **Explorer integration** card with a toggle, status line, and an **Open Default apps** button.
- Installer registers the integration for the installing user during setup and removes it on uninstall.

### Notes

- Initial public release.
- Bundles the 7-Zip 26.02 console engine by Igor Pavlov, licensed under GNU LGPL 2.1+ with the unRAR restriction. RAR and RAR5 support is extraction-only; ZipFlash does not create RAR archives. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- ZipFlash is an independent open-source project and is not affiliated with Corel Corporation or the commercial ZipFlash product.

[Unreleased]: https://github.com/harrykaripidis/ZipFlash/commits/main
[1.1.1]: https://github.com/harrykaripidis/ZipFlash/releases/tag/v1.1.1
[1.1.1]: https://github.com/harrykaripidis/ZipFlash/releases/tag/v1.1.1
[1.1.0]: https://github.com/harrykaripidis/ZipFlash/releases/tag/v1.1.0
[1.0.0]: https://github.com/harrykaripidis/ZipFlash/releases/tag/v1.0.0
