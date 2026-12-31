# Contributing to ZipFlash

Thanks for your interest in improving ZipFlash! Bug reports, fixes, documentation improvements, and well-scoped features are all welcome.

## Getting started

1. Fork the repository and clone your fork.
2. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.
3. Build, test, and run from the repository root:

   ```powershell
   dotnet build ZipFlash.sln -c Release
   dotnet test tests/ZipFlash.Core.Tests/ZipFlash.Core.Tests.csproj -c Release
   dotnet run --project src/ZipFlash.App/ZipFlash.App.csproj
   ```

If you change packaging or installer logic, also run `.\scripts\build-release.ps1` (building the installer requires [Inno Setup](https://jrsoftware.org/isinfo.php), i.e. `ISCC.exe`).

## Project layout

- `src/ZipFlash.Core` — archive engine wrapper, format registry, models, and formatting helpers. This is plain .NET code with no WPF dependency.
- `src/ZipFlash.App` — the WPF desktop app (views, themes, services, infrastructure).
- `tests/ZipFlash.Core.Tests` — automated tests for `ZipFlash.Core`.
- `tools/7zip` — the bundled 7-Zip 26.02 engine. Do not modify or replace these binaries unless the change is specifically a deliberate 7-Zip upgrade.
- `assets`, `installer`, `scripts`, `.github/workflows`, `docs` — icons/logos, Inno Setup script, build scripts, CI/release automation, and screenshots.

## Coding style

- Match the conventions of the surrounding code: nullable reference types and implicit usings are enabled, and the codebase uses file-scoped namespaces, modern C# syntax, and small focused types.
- Keep archive and process logic in `ZipFlash.Core` (behind `ArchiveService` and friends) rather than in code-behind; keep UI-only concerns in `ZipFlash.App`.
- Run engine operations asynchronously with cancellation support, and surface errors as friendly messages rather than crashing the app.
- Use theme resources for colors and brushes so both the dark and light themes keep working.
- Do not commit build output (`bin/`, `obj/`, `dist/`, `artifacts/`) or local settings (`settings.json`, `portable.flag`).

## Pull requests

1. For anything larger than a small fix, open an issue first to discuss the idea.
2. Create a topic branch from `main` and keep each pull request focused.
3. Add or update tests in `tests/ZipFlash.Core.Tests` when you change core behavior, and make sure `dotnet build` and `dotnet test` pass.
4. Update `README.md` / `CHANGELOG.md` when user-facing behavior or commands change.
5. Describe what changed and how you tested it, including screenshots for UI changes.

By contributing, you agree that your contributions are licensed under the project's [MIT License](LICENSE).
