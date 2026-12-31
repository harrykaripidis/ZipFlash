# Third-Party Notices

ZipFlash's own source code is licensed under the [MIT License](LICENSE). Release builds also include the third-party components listed below.

## 7-Zip 26.02

- **Component:** 7-Zip 26.02 (x64) console engine — `7z.exe` and `7z.dll`
- **Author:** Igor Pavlov — Copyright (c) 1999-2026 Igor Pavlov — <https://www.7-zip.org/>
- **Location in this repository:** `tools/7zip/7z.exe`, `tools/7zip/7z.dll`
- **Bundled with:** the portable zip and the Windows installer, next to `ZipFlash.exe`; the license text is included as `7zip-License.txt`
- **License:** GNU Lesser General Public License (LGPL) version 2.1 or later for most of the code, with additional licenses for specific parts of `7z.dll`:
  - GNU LGPL 2.1 or later **with the unRAR restriction** for the RAR decompression code;
  - BSD 3-Clause for the LZFSE decompression code (derived from Apple's LZFSE library) and the ZSTD decompression code;
  - BSD 2-Clause for the XXH64 code (derived from Yann Collet's XXH64).
- **Full license text:** [`tools/7zip/License.txt`](tools/7zip/License.txt) — includes the GNU LGPL notice, both BSD license texts, and the unRAR restriction.

ZipFlash uses the bundled 7-Zip engine as a separate command-line process. The `7z.exe` and `7z.dll` binaries are shipped as standalone files (not linked into ZipFlash's own assemblies) and can be replaced with another compatible 7-Zip 26.02 build. You can obtain the corresponding 7-Zip source code from <https://www.7-zip.org/download.html>.

### unRAR restriction and RAR support

The RAR decompression engine in 7-Zip was developed using source code of the unRAR program. All copyrights to the original unRAR code are owned by Alexander Roshal. The license for the original unRAR code contains the following restriction:

> The unRAR sources cannot be used to re-create the RAR compression algorithm, which is proprietary. Distribution of modified unRAR sources in separate form or as a part of other software is permitted, provided that it is clearly stated in the documentation and source comments that the code may not be used to develop a RAR (WinRAR) compatible archiver.

Accordingly, **RAR and RAR5 support in ZipFlash is extraction-only**. ZipFlash does not create, compress, or modify RAR archives. Its create formats are 7Z, ZIP, TAR.GZ, TAR.XZ, TAR.BZ2, TAR, GZ, XZ, BZ2, and WIM.

## .NET 10 and WPF

- **Components:** .NET 10 runtime / .NET Desktop Runtime and Windows Presentation Foundation (WPF)
- **Owner:** Microsoft Corporation — <https://dotnet.microsoft.com/>
- **License:** MIT License — <https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>
- **Third-party notices:** <https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT>

ZipFlash is written in C# and targets .NET 10 with WPF. Self-contained release builds (`win-x64`) include Microsoft's .NET runtime and WPF components; those components remain licensed under the MIT License and Microsoft's third-party notices.

## ZipFlash

Copyright (c) 2026 ZipFlash Contributors. Licensed under the [MIT License](LICENSE).
