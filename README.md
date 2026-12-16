# Kratedigger

<p align="left">
  <img src="desktop-avalonia/Assets/kratedigger-app-icon.svg" alt="Kratedigger icon" width="64" height="64" />
</p>

**Kratedigger** is a native, local-first desktop music player, directory indexer, and multi-service scrobbler built for personal audio collections (`MP3`, `FLAC`, `OGG`, and `WAV`) with C#, .NET 10, Avalonia UI, SoundFlow, and SQLite.

## Features

- **Directory-Indexed Library**: Point Kratedigger at a local music folder to index tags, embedded artwork, MusicBrainz IDs, sample rates, and bit depths—with automatic startup scanning, filesystem watching, and Clementine database import.
- **Smart & Custom Playlists**: Live smart views for **Never Played**, **Newest Tracks**, **Forgotten Tracks**, **Recently Played**, **Loved Tracks**, and **Random Mix**, alongside custom playlists with drag-and-drop track, playlist, and play queue reordering.
- **Listening Statistics**: Local SQLite persistence for play counts and `last_played_at` timestamps powering Weekly, Monthly, Yearly, and All-Time Top 10 Artists, Albums, Tracks, and Recent Play Logs.
- **Multi-Service Scrobbling**: Built-in **Last.fm**, **Libre.fm**, and **ListenBrainz** integration with real-time Now Playing updates, queued scrobble delivery, and love/unlove sync.
- **Appearance**: Switchable **Light**, **Dark**, and **System** theme support.

## Desktop App (Windows, Linux & macOS)

The desktop project lives in [`desktop-avalonia/`](desktop-avalonia/README.md).

### GitHub Actions Builds & Releases

The workflow in [`.github/workflows/build-desktop.yml`](.github/workflows/build-desktop.yml) builds both **standalone** (self-contained) and **smaller `-dotnet10`** (requires .NET 10 Runtime) packages automatically on pushes, pull requests, and `v*` tags:

- **Windows (`win-x64`)**: `KrateDigger-win-x64-setup.exe` and `KrateDigger-win-x64.zip` (plus smaller `-dotnet10` variants)
- **Linux (`linux-x64`)**: `KrateDigger-linux-x64.deb`, `KrateDigger-linux-x64.rpm`, and `KrateDigger-linux-x64.tar.gz` (plus smaller `-dotnet10` variants)
- **macOS (optional)**: Excluded from standard builds. Open **Actions -> Build and Release Desktop App -> Run workflow** and enable **Include macOS builds** to generate `KrateDigger-osx-arm64.tar.gz` and `KrateDigger-osx-x64.tar.gz` (plus `-dotnet10` variants).

To publish a GitHub Release with attached Windows and Linux installers:

```bash
git tag v1.0.0
git push origin v1.0.0
```

### Local Desktop Build

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet restore desktop-avalonia/KrateDigger.csproj
dotnet build desktop-avalonia/KrateDigger.csproj -c Release
```

> **Audio Engine Note:** Playback uses `SoundFlow` (with bundled native `miniaudio` audio backends) and `NVorbis` for MP3, FLAC, OGG, and WAV support out of the box.

## Project Structure

- `desktop-avalonia/` — C# / .NET 10 / Avalonia UI desktop app and Windows/Linux packaging scripts
- `.github/workflows/build-desktop.yml` — CI/CD workflow for desktop builds and GitHub Releases
