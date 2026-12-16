# Kratedigger

<p align="left">
  <img src="Assets/kratedigger-app-icon.svg" alt="Kratedigger icon" width="64" height="64" />
</p>

**Kratedigger** is a native, local-first desktop music player, directory indexer, and multi-service scrobbler built for personal audio collections (`MP3`, `FLAC`, `OGG`, and `WAV`) with C#, .NET 10, Avalonia UI, SoundFlow, and SQLite. Supporting Windows (`win-x64`) and Linux (`linux-x64`) by default, with optional macOS (`osx-arm64`, `osx-x64`) builds.

## Features

- **Directory-Indexed Library**: Point Kratedigger at a local music folder to index tags, embedded artwork, MusicBrainz IDs, sample rates, and bit depths—with automatic startup scanning, filesystem watching, and Clementine database import.
- **Smart & Custom Playlists**: Live smart views for **Never Played**, **Newest Tracks**, **Forgotten Tracks**, **Recently Played**, **Loved Tracks**, and **Random Mix**, alongside custom playlists with drag-and-drop track, playlist, and play queue reordering.
- **Listening Statistics**: Local SQLite persistence for play counts and `last_played_at` timestamps powering Weekly, Monthly, Yearly, and All-Time Top 10 Artists, Albums, Tracks, and Recent Play Logs.
- **Multi-Service Scrobbling**: Built-in **Last.fm**, **Libre.fm**, and **ListenBrainz** integration with real-time Now Playing updates, queued scrobble delivery, and love/unlove sync.
- **Appearance**: Switchable **Light**, **Dark**, and **System** theme support.

## Local Build

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet restore KrateDigger.csproj
dotnet build KrateDigger.csproj -c Release
```

To publish a self-contained single-file executable (bundles the .NET 10 runtime):

```bash
dotnet publish KrateDigger.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64
```

Or publish a much smaller framework-dependent build (requires [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed):

```bash
dotnet publish KrateDigger.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish/win-x64-dotnet10
```

Replace `win-x64` with `linux-x64`, `osx-arm64`, or `osx-x64` as needed.

> **Audio Engine Note:** Playback uses `SoundFlow` (1.4.2, with bundled cross-platform native `miniaudio` audio backends) and `NVorbis` for MP3, FLAC, OGG, and WAV support out of the box—no separate native libraries need to be installed manually.

## GitHub Actions Builds & Releases

The workflow in [`.github/workflows/build-desktop.yml`](.github/workflows/build-desktop.yml) builds both **self-contained** (standalone, no runtime required) and **smaller `-dotnet10`** (requires .NET 10 Runtime) packages automatically on pushes, pull requests, and `v*` tags:

- **Windows (`win-x64`)**: `KrateDigger-win-x64-setup.exe` and `KrateDigger-win-x64.zip` (plus smaller `-dotnet10` equivalents)
- **Linux (`linux-x64`)**: `KrateDigger-linux-x64.deb`, `KrateDigger-linux-x64.rpm`, and `KrateDigger-linux-x64.tar.gz` (plus smaller `-dotnet10` equivalents)
- **macOS (optional)**: Excluded from standard builds. Open **Actions -> Build and Release Desktop App -> Run workflow** and enable **Include macOS builds** to generate `KrateDigger-osx-arm64.tar.gz` and `KrateDigger-osx-x64.tar.gz` (plus `-dotnet10` variants).

To publish a GitHub Release with attached Windows and Linux installers:

```bash
git tag v1.0.0
git push origin v1.0.0
```

### One-Click Last.fm Sign-In (Optional)

Libre.fm connects in one click with no API key setup. To also make Last.fm one-click for all users of your desktop builds (without showing the one-time API key prompt), register a free app key at `https://www.last.fm/api/account/create` and add `LASTFM_API_KEY` and `LASTFM_API_SECRET` under **Settings → Secrets and variables → Actions** in your GitHub repository (or set them in your local environment before `dotnet publish`).

### Windows SmartScreen & Code Signing (Optional)

Unsigned Windows installers trigger Microsoft Defender SmartScreen ("Unknown publisher"). To sign `KrateDigger.exe`, the uninstaller, and both setup installers automatically in CI, add `WINDOWS_CERT_PFX_BASE64` (base64-encoded `.pfx` code-signing certificate) and `WINDOWS_CERT_PASSWORD` to GitHub Actions Secrets.

## Project Structure

- `KrateDigger.csproj`, `Program.cs`, `App.axaml` — .NET 10 / Avalonia UI application entry point
- `Models/`, `Services/`, `ViewModels/`, `Views/`, `Assets/` — Application source and embedded assets
- `packaging/` — Windows Inno Setup (`.iss`) and Linux (`.deb` / `.rpm`) packaging scripts
- `.github/workflows/build-desktop.yml` — CI/CD workflow for desktop builds and GitHub Releases
