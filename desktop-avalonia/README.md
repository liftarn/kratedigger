# Kratedigger Desktop (Avalonia UI / .NET 8)

Cross-platform native desktop companion for Kratedigger supporting Windows (`win-x64`), Linux (`linux-x64`), and macOS (`osx-arm64`, `osx-x64`).

## Local Build

Requires [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet restore desktop-avalonia/AetherAudio.csproj
dotnet build desktop-avalonia/AetherAudio.csproj -c Release
```

To publish a self-contained single-file executable:

```bash
dotnet publish desktop-avalonia/AetherAudio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64
```

Replace `win-x64` with `linux-x64`, `osx-arm64`, or `osx-x64` as needed.

> **Audio Engine Note:** Playback uses ManagedBass (`ManagedBass` 3.1.1). Place the platform BASS native library (`bass.dll` on Windows, `libbass.so` on Linux, or `libbass.dylib` on macOS) in the same directory as the `Kratedigger` executable when distributing or running locally.

## Building & Publishing via GitHub Actions

The workflow at `.github/workflows/build-desktop.yml` automatically builds portable binaries and native install files:

- **Windows (`win-x64`)**: `Kratedigger-win-x64-setup.exe` (Inno Setup installer) + `Kratedigger-win-x64.zip`
- **Linux (`linux-x64`)**: `Kratedigger-linux-x64.deb` (Debian/Ubuntu/Mint), `Kratedigger-linux-x64.rpm` (Fedora/RHEL/openSUSE) + `Kratedigger-linux-x64.tar.gz`
- **macOS (`osx-arm64`, `osx-x64`)**: `Kratedigger-osx-arm64.tar.gz` and `Kratedigger-osx-x64.tar.gz`

- **Every push/PR** modifying `desktop-avalonia/**` uploads all artifacts to the GitHub **Actions** run.
- **Manual run**: Open the **Actions** tab on GitHub -> **Build and Release Desktop App** -> **Run workflow**.
- **GitHub Release**: Tag and push a release version to automatically attach all installers and archives to a GitHub Release:

```bash
git tag v1.0.0
git push origin v1.0.0
```
