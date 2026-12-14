# KrateDigger

A desktop music player focused on listening to downloaded music files and statistics. Supporting Windows (`win-x64`) and Linux (`linux-x64`) by default, with optional macOS (`osx-arm64`, `osx-x64`) builds.

## Local Build

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet restore desktop-avalonia/KrateDigger.csproj
dotnet build desktop-avalonia/KrateDigger.csproj -c Release
```

To publish a self-contained single-file executable (bundles the .NET 10 runtime):

```bash
dotnet publish desktop-avalonia/KrateDigger.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64
```

Or publish a much smaller framework-dependent build (requires [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed):

```bash
dotnet publish desktop-avalonia/KrateDigger.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish/win-x64-dotnet10
```

Replace `win-x64` with `linux-x64`, `osx-arm64`, or `osx-x64` as needed.

> **Audio Engine Note:** Playback uses `SoundFlow` (1.4.2, with bundled cross-platform native `miniaudio` binaries) and `NVorbis` for MP3, FLAC, OGG, and WAV support out of the box—no separate native libraries need to be installed manually.

## Building & Publishing via GitHub Actions

The workflow at `.github/workflows/build-desktop.yml` builds both **self-contained** (standalone, no runtime required) and **framework-dependent (`-dotnet10`)** (smaller download, requires .NET 10) packages automatically on pushes, PRs, and `v*` tags:

- **Windows (`win-x64`)**: `KrateDigger-win-x64-setup.exe` + `KrateDigger-win-x64.zip` (and smaller `-dotnet10` equivalents in `desktop-win-x64-dotnet10`)
- **Linux (`linux-x64`)**: `KrateDigger-linux-x64.deb`, `KrateDigger-linux-x64.rpm`, `KrateDigger-linux-x64.tar.gz` (and smaller `-dotnet10` equivalents in `desktop-linux-x64-dotnet10`)
- **macOS (optional)**: Not built by default. To include `KrateDigger-osx-arm64.tar.gz` and `KrateDigger-osx-x64.tar.gz` (plus `-dotnet10` variants), open **Actions -> Build and Release Desktop App -> Run workflow** and check **Include macOS builds**.

- **GitHub Release**: Tag and push a release version to automatically attach Windows and Linux installers and archives to a GitHub Release:

```bash
git tag v1.0.0
git push origin v1.0.0
```

### One-Click Last.fm Sign-In (Optional)

Libre.fm connects in one click with no API key setup. To also make Last.fm one-click for all users of your desktop builds (without showing the one-time API key prompt), register a free app key at `https://www.last.fm/api/account/create` and add `LASTFM_API_KEY` and `LASTFM_API_SECRET` under **Settings → Secrets and variables → Actions** in your GitHub repository (or set them in your local environment before `dotnet publish`).

### Windows SmartScreen & Code Signing (Optional)

Unsigned Windows installers trigger Microsoft Defender SmartScreen ("Unknown publisher"). To sign `KrateDigger.exe`, the uninstaller, and both setup installers automatically in CI, add `WINDOWS_CERT_PFX_BASE64` (base64-encoded `.pfx` code-signing certificate) and `WINDOWS_CERT_PASSWORD` to GitHub Actions Secrets.


