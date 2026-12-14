# Contributing to MusicSync

Thank you for your interest in contributing to MusicSync.

## Development Setup

### Prerequisites

- **.NET SDK:** Match the version pinned in [`global.json`](global.json) (`10.0.401`).
- **Android builds (optional):** Install the `maui-android` workload (`dotnet workload install maui-android`) if you want to build or deploy `MusicSync.AndroidApp`. Unit tests in `MusicSync.AndroidApp.Tests` run on standard `net10.0` without Android tooling.
- **Windows installer (optional):** Inno Setup 6 (`ISCC.exe`) for building `MusicSync-Server-Setup.exe`.

### Building and Testing

Run all .NET test suites from the repository root:

```powershell
dotnet test tests/MusicSync.Shared.Tests
dotnet test tests/MusicSync.PcServer.Tests
dotnet test tests/MusicSync.PcTray.Tests
dotnet test tests/MusicSync.AndroidApp.Tests
dotnet test tests/MusicSync.Repository.Tests
```

Do not place real personal secrets, keys, or test credentials in tracked files. Keep local server configuration in gitignored `appsettings.Local.json`.

## Language Conventions

- **Code and internals:** Write source code, comments, XML docs, log messages, internal exceptions, and commit messages in **English**.
- **UI and localization:** Default UI strings (neutral `.resx` files) are English; keep Polish translations (`.pl.resx`) in sync. Localization completeness tests enforce matching keys and placeholders across languages.
- **Documentation:** User-facing documentation is written in **English** (`*.md`) alongside a matching Polish copy (`*.pl.md`) with identical section structure and language links (`DocumentationTests` checks parity). [`SECURITY.md`](SECURITY.md) and [`CONTRIBUTING.md`](CONTRIBUTING.md) remain English-only.

## Pull Requests

1. Fork the repository and create a topic branch from `main`.
2. Keep changes focused and add or update unit tests covering your change.
3. Run the relevant test suites (including `tests/MusicSync.Repository.Tests` when touching documentation, workflows, or `.gitignore`).
4. Ensure no personal data (home IP addresses, device info, personal playlists, or credentials) is included in docs or fixtures.
5. Open a pull request describing what changed and how it was verified.
