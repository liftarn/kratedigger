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

    public sealed record ScanBatchProgress(
        int CheckedFiles,
        int AddedOrUpdatedSoFar,
        string CurrentFileName,
        bool HasDbChanges
    );

    public sealed record EnrichmentProgress(
        int ProcessedCount,
        int TotalPendingAtStart,
        string CurrentFileName,
        bool HasDbChanges
    );

    private readonly DatabaseService _db;
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _watcherDebounceCts;

    public event Action<SyncSummary>? DirectorySynced;
    public event Action<ScanBatchProgress>? ScanProgressChanged;
    public event Action<EnrichmentProgress>? EnrichmentProgressChanged;

    public LibraryScannerService(DatabaseService db)
    {
        _db = db;
    }

    public async Task<SyncSummary> ScanDirectoryAsync(
        string directoryPath,
        bool skipPendingEnrichment = false,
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
                var batchUpserts = new List<TrackItem>();
                int totalAdded = 0, totalUpdated = 0, totalRestored = 0, totalMarkedMissing = 0;
                int checkedFiles = 0, upsertedSoFar = 0;
                bool isFirstBatch = true;
                long lastFlushTick = Environment.TickCount64;
                long lastProgressTick = lastFlushTick;

                var enumOptions = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true
                };

                foreach (var filePath in Directory.EnumerateFiles(directoryPath, "*.*", enumOptions))
                {
                    ct.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(filePath);
                    if (!SupportedExtensions.Contains(ext)) continue;

                    FileInfo info;
                    long mtime;
                    long size;
                    try
                    {
                        info = new FileInfo(filePath);
                        if (!info.Exists) continue;
                        mtime = info.LastWriteTimeUtc.Ticks;
                        size = info.Length;
                    }
                    catch
                    {
                        continue;
                    }

                    presentPaths.Add(filePath);
                    checkedFiles++;

                    if (fingerprints.TryGetValue(filePath, out var existing) &&
                        !existing.Missing &&
                        existing.FileSize == size &&
                        (existing.FileMtimeUtcTicks == mtime || (skipPendingEnrichment && existing.NeedsEnrichment)))
                    {
                        var nowTick = Environment.TickCount64;
                        if (nowTick - lastProgressTick >= 350)
                        {
                            lastProgressTick = nowTick;
                            ScanProgressChanged?.Invoke(new ScanBatchProgress(checkedFiles, upsertedSoFar, info.Name, false));
                        }
                        continue;
                    }

                    batchUpserts.Add(ReadTrackMetadata(filePath, info, ext));
                    Thread.Sleep(1);

                    var tick = Environment.TickCount64;
                    var flushLimit = isFirstBatch ? 10 : 75;
                    if (batchUpserts.Count >= flushLimit || (batchUpserts.Count > 0 && tick - lastFlushTick >= 1500))
                    {
                        var partial = _db.SyncTracks(batchUpserts, presentPaths, fullScan: false);
                        totalAdded += partial.Added;
                        totalUpdated += partial.Updated;
                        totalRestored += partial.Restored;
                        upsertedSoFar += batchUpserts.Count;
                        isFirstBatch = false;
                        batchUpserts.Clear();
                        lastFlushTick = tick;
                        lastProgressTick = tick;
                        ScanProgressChanged?.Invoke(new ScanBatchProgress(checkedFiles, upsertedSoFar, info.Name, true));
                    }
                }

                var finalSummary = _db.SyncTracks(batchUpserts, presentPaths, fullScan: true);
                totalAdded += finalSummary.Added;
                totalUpdated += finalSummary.Updated;
                totalRestored += finalSummary.Restored;
                totalMarkedMissing += finalSummary.MarkedMissing;
                var totalUnchanged = Math.Max(0, presentPaths.Count - totalAdded - totalUpdated - totalRestored);
                var summary = new SyncSummary(totalAdded, totalUpdated, totalRestored, totalMarkedMissing, totalUnchanged);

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

    public async Task<int> EnrichImportedTracksAsync(CancellationToken ct = default)
    {
        await _scanLock.WaitAsync(ct);
        try
        {
            return await Task.Run(async () =>
            {
                var totalPending = _db.GetPendingEnrichmentCount();
                if (totalPending == 0) return 0;

                int processed = 0;
                bool isFirstBatch = true;

                while (!ct.IsCancellationRequested)
                {
                    var batchSize = isFirstBatch ? 10 : 50;
                    var batch = _db.GetTracksNeedingEnrichment(batchSize);
                    if (batch.Count == 0) break;

                    var updates = new List<(long Id, TrackItem? Metadata, bool MarkMissing)>(batch.Count);
                    var lastFileName = string.Empty;

                    foreach (var (id, filePath, _, _) in batch)
                    {
                        ct.ThrowIfCancellationRequested();
                        lastFileName = Path.GetFileName(filePath);

                        if (File.Exists(filePath))
                        {
                            try
                            {
                                var info = new FileInfo(filePath);
                                var ext = Path.GetExtension(filePath);
                                var meta = ReadTrackMetadata(filePath, info, ext);
                                updates.Add((id, meta, false));
                            }
                            catch
                            {
                                updates.Add((id, null, false));
                            }
                        }
                        else
                        {
                            var parentDir = Path.GetDirectoryName(filePath);
                            var parentExists = !string.IsNullOrWhiteSpace(parentDir) && Directory.Exists(parentDir);
                            updates.Add((id, null, parentExists));
                        }

                        processed++;
                        await Task.Delay(4, ct);
                    }

                    _db.ApplyEnrichmentBatch(updates);
                    isFirstBatch = false;
                    EnrichmentProgressChanged?.Invoke(new EnrichmentProgress(processed, totalPending, lastFileName, HasDbChanges: true));
                    await Task.Delay(40, ct);
                }

                return processed;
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

        try
        {
            _watcher = new FileSystemWatcher(directoryPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };

            _watcher.Created += (_, _) => ScheduleWatcherScan(directoryPath);
            _watcher.Changed += (_, _) => ScheduleWatcherScan(directoryPath);
            _watcher.Deleted += (_, _) => ScheduleWatcherScan(directoryPath);
            _watcher.Renamed += (_, _) => ScheduleWatcherScan(directoryPath);
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            StopWatching();
        }
    }

    public void StopWatching()
    {
        _watcherDebounceCts?.Cancel();
        _watcherDebounceCts?.Dispose();
        _watcherDebounceCts = null;

        if (_watcher is not null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            catch
            {
                // Ignore watcher teardown errors
            }
            _watcher = null;
        }
    }

    private void ScheduleWatcherScan(string directoryPath)
    {
        _watcherDebounceCts?.Cancel();
        _watcherDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _watcherDebounceCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, token);
                await ScanDirectoryAsync(directoryPath, skipPendingEnrichment: true, ct: token);
            }
            catch
            {
                // Watcher scans are best-effort
            }
        }, token);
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
        var albumArtist = string.Empty;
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
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstAlbumArtist)) albumArtist = tagFile.Tag.FirstAlbumArtist.Trim();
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
            AlbumArtist = albumArtist,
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
