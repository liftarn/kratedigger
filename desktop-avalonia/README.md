# KrateDigger

A desktop music player focused on listening to downloaded music files and statistics. Supporting Windows (`win-x64`) and Linux (`linux-x64`) by default, with optional macOS (`osx-arm64`, `osx-x64`) builds.

## Local Build

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet restore desktop-avalonia/KrateDigger.csproj
dotnet build desktop-avalonia/KrateDigger.csproj -c Release
```

To publish a self-contained single-file executable:

```bash
dotnet publish desktop-avalonia/KrateDigger.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64
```

Replace `win-x64` with `linux-x64`, `osx-arm64`, or `osx-x64` as needed.

> **Audio Engine Note:** Playback uses ManagedBass (`ManagedBass` 3.1.1). Place the platform BASS native library (`bass.dll` on Windows, `libbass.so` on Linux, or `libbass.dylib` on macOS) in the same directory as the `KrateDigger` executable when distributing or running locally.

## Building & Publishing via GitHub Actions

The workflow at `.github/workflows/build-desktop.yml` builds Windows and Linux artifacts automatically on pushes, PRs, and `v*` tags:

- **Windows (`win-x64`)**: `KrateDigger-win-x64-setup.exe` (Inno Setup installer) + `KrateDigger-win-x64.zip`
- **Linux (`linux-x64`)**: `KrateDigger-linux-x64.deb` (Debian/Ubuntu/Mint), `KrateDigger-linux-x64.rpm` (Fedora/RHEL/openSUSE) + `KrateDigger-linux-x64.tar.gz`
- **macOS (optional)**: Not built by default. To include `KrateDigger-osx-arm64.tar.gz` and `KrateDigger-osx-x64.tar.gz`, open **Actions -> Build and Release Desktop App -> Run workflow** and check **Include macOS builds**.

- **GitHub Release**: Tag and push a release version to automatically attach Windows and Linux installers and archives to a GitHub Release:

```bash
git tag v1.0.0
git push origin v1.0.0
```
