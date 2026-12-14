using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KrateDigger.Models;

namespace KrateDigger.Services;

public sealed class LibraryScannerService : IDisposable
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".ogg", ".wav"
    };

    private static readonly Regex UuidRegex = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    private static string? ExtractSingleMbid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = UuidRegex.Match(raw);
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    private static string? ExtractMultiMbids(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var matches = UuidRegex.Matches(raw);
        if (matches.Count == 0) return null;
        var distinct = matches
            .Select(m => m.Value.ToLowerInvariant())
            .Distinct()
            .ToArray();
        return distinct.Length > 0 ? string.Join(";", distinct) : null;
    }

    private readonly DatabaseService _db;
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private FileSystemWatcher? _watcher;

    public event Action<SyncSummary>? DirectorySynced;

    public LibraryScannerService(DatabaseService db)
    {
        _db = db;
    }

    public async Task<SyncSummary> ScanDirectoryAsync(
        string directoryPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return new SyncSummary(0, 0, 0, 0, 0);
        }

        await _scanLock.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                var fingerprints = _db.GetFingerprints();
                var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var upserts = new List<TrackItem>();

                foreach (var filePath in Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(filePath);
                    if (!SupportedExtensions.Contains(ext)) continue;

                    presentPaths.Add(filePath);
                    var info = new FileInfo(filePath);
                    var mtime = info.LastWriteTimeUtc.Ticks;
                    var size = info.Length;

                    if (fingerprints.TryGetValue(filePath, out var existing) &&
                        !existing.Missing &&
                        existing.FileMtimeUtcTicks == mtime &&
                        existing.FileSize == size)
                    {
                        continue;
                    }

                    upserts.Add(ReadTrackMetadata(filePath, info, ext));
                }

                var summary = _db.SyncTracks(upserts, presentPaths, fullScan: true);
                _db.SetSetting("music_directory", directoryPath);
                DirectorySynced?.Invoke(summary);
                return summary;
            }, ct);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    public void StartWatching(string directoryPath)
    {
        StopWatching();
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return;

        _watcher = new FileSystemWatcher(directoryPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
        };

        _watcher.Created += async (_, _) => await SafeScanAsync(directoryPath);
        _watcher.Changed += async (_, _) => await SafeScanAsync(directoryPath);
        _watcher.Deleted += async (_, _) => await SafeScanAsync(directoryPath);
        _watcher.Renamed += async (_, _) => await SafeScanAsync(directoryPath);
        _watcher.EnableRaisingEvents = true;
    }

    public void StopWatching()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private async Task SafeScanAsync(string directoryPath)
    {
        try
        {
            await ScanDirectoryAsync(directoryPath);
        }
        catch
        {
            // Watcher scans are best-effort
        }
    }

    private static TrackItem ReadTrackMetadata(string filePath, FileInfo info, string ext)
    {
        var format = ext.ToUpperInvariant() switch
        {
            ".FLAC" => AudioFormat.FLAC,
            ".OGG" => AudioFormat.OGG,
            ".WAV" => AudioFormat.WAV,
            _ => AudioFormat.MP3
        };

        var title = Path.GetFileNameWithoutExtension(filePath);
        var artist = "Unknown Artist";
        var album = info.Directory?.Name ?? "Local Library";
        int? trackNumber = null;
        double duration = 0;
        int? sampleRate = null;
        int? bitDepth = null;
        byte[]? coverArt = null;
        string? mbidRecording = null;
        string? mbidRelease = null;
        string? mbidArtist = null;

        try
        {
            using var tagFile = TagLib.File.Create(filePath);
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.Title)) title = tagFile.Tag.Title.Trim();
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstPerformer)) artist = tagFile.Tag.FirstPerformer.Trim();
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.Album)) album = tagFile.Tag.Album.Trim();
            if (tagFile.Tag.Track > 0) trackNumber = (int)tagFile.Tag.Track;

            duration = tagFile.Properties.Duration.TotalSeconds;
            sampleRate = tagFile.Properties.AudioSampleRate > 0 ? tagFile.Properties.AudioSampleRate : null;
            bitDepth = tagFile.Properties.BitsPerSample > 0 ? tagFile.Properties.BitsPerSample : null;

            if (tagFile.Tag.Pictures.Length > 0)
            {
                coverArt = tagFile.Tag.Pictures[0].Data.Data;
            }

            mbidRecording = ExtractSingleMbid(tagFile.Tag.MusicBrainzTrackId);
            mbidRelease = ExtractSingleMbid(tagFile.Tag.MusicBrainzReleaseId);
            mbidArtist = ExtractMultiMbids(tagFile.Tag.MusicBrainzArtistId);
        }
        catch
        {
            // Fallback to file metadata
        }

        return new TrackItem
        {
            FilePath = filePath,
            FileName = info.Name,
            FileMtimeUtcTicks = info.LastWriteTimeUtc.Ticks,
            FileSize = info.Length,
            Title = title,
            Artist = artist,
            Album = album,
            TrackNumber = trackNumber,
            DurationSeconds = duration,
            Format = format,
            SampleRate = sampleRate,
            BitDepth = bitDepth,
            CoverArtBytes = coverArt,
            MbidRecording = mbidRecording,
            MbidRelease = mbidRelease,
            MbidArtist = mbidArtist
        };
    }

    public void Dispose()
    {
        StopWatching();
        _scanLock.Dispose();
    }
}
