using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KrateDigger.Models;

public enum AudioFormat
{
    MP3,
    FLAC,
    OGG,
    WAV
}

public enum ThemePreference
{
    Light,
    Dark,
    System
}

public enum SmartPlaylistType
{
    Library,
    NeverPlayed,
    NewestTracks,
    ForgottenTracks,
    RecentlyPlayed,
    LovedTracks,
    RandomMix
}

public enum NavDestinationKind
{
    Library,
    Artist,
    Album,
    SmartPlaylist,
    UserPlaylist,
    Statistics,
    Settings
}

public enum LibraryBrowseTab
{
    Tracks,
    Artists,
    Albums
}

public enum SortColumn
{
    Default,
    Title,
    Artist,
    Album,
    Format,
    PlayCount,
    LastPlayedAt,
    DurationSeconds
}

public enum RepeatMode
{
    Off,
    All,
    One
}

public enum StatsPeriod
{
    Weekly,
    Monthly,
    Yearly,
    Total
}

public enum ScrobbleProviderKind
{
    LastFm,
    LibreFm,
    ListenBrainz
}

public static class FormatHelpers
{
    private static readonly (Color Start, Color Mid, Color End)[] ArtworkPalettes =
    [
        (Color.Parse("#CC4F46E5"), Color.Parse("#FF0F172A"), Color.Parse("#B3E11D48")),
        (Color.Parse("#CC7C3AED"), Color.Parse("#FF1E1B4B"), Color.Parse("#B30284C7")),
        (Color.Parse("#BF059669"), Color.Parse("#FF0F172A"), Color.Parse("#BF4338CA")),
        (Color.Parse("#BFD97706"), Color.Parse("#FF1C1917"), Color.Parse("#B3BE123C")),
        (Color.Parse("#BF0284C7"), Color.Parse("#FF0F172A"), Color.Parse("#BF6D28D9")),
        (Color.Parse("#BFE11D48"), Color.Parse("#FF0F172A"), Color.Parse("#BF4338CA"))
    ];

    public static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0)
            return "0:00";

        var total = (long)Math.Floor(seconds);
        var hrs = total / 3600;
        var mins = (total % 3600) / 60;
        var secs = total % 60;
        return hrs > 0
            ? $"{hrs}:{mins:D2}:{secs:D2}"
            : $"{mins}:{secs:D2}";
    }

    public static string FormatTotalDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0)
            return "0 min";

        var total = (long)Math.Floor(seconds);
        var hrs = total / 3600;
        var mins = (total % 3600) / 60;
        var secs = total % 60;
        if (hrs > 0) return $"{hrs} hr {mins} min";
        if (mins > 0) return $"{mins} min {secs} sec";
        return $"{secs} sec";
    }

    public static string FormatLastPlayed(DateTimeOffset? dt)
    {
        if (dt is null) return "Never";
        var diff = DateTimeOffset.UtcNow - dt.Value;
        if (diff.TotalSeconds < 60) return "Just now";
        if (diff.TotalHours < 1) return $"{(int)diff.TotalMinutes}m ago";
        if (diff.TotalDays < 1) return $"{(int)diff.TotalHours}h ago";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays}d ago";
        var local = dt.Value.ToLocalTime();
        return local.Year != DateTimeOffset.Now.Year
            ? local.ToString("MMM d, yyyy")
            : local.ToString("MMM d");
    }

    public static string FormatExactTimestamp(DateTimeOffset? dt)
    {
        if (dt is null) return "Never played";
        return dt.Value.ToLocalTime().ToString("MMM d, yyyy HH:mm");
    }

    public static IBrush GetSeedGradientBrush(string seedText)
    {
        uint hash = 0;
        foreach (var ch in seedText)
        {
            hash = hash * 31 + ch;
        }
        var palette = ArtworkPalettes[hash % (uint)ArtworkPalettes.Length];
        return new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(palette.Start, 0),
                new GradientStop(palette.Mid, 0.52),
                new GradientStop(palette.End, 1)
            }
        };
    }

    public static Bitmap? DecodeBitmap(byte[]? bytes, int decodeWidth = 160)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            return decodeWidth > 0
                ? Bitmap.DecodeToWidth(ms, decodeWidth)
                : new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }
}

public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    private bool _suppressNotifications;

    public void ReplaceAll(IEnumerable<T> items)
    {
        _suppressNotifications = true;
        try
        {
            Items.Clear();
            foreach (var item in items)
            {
                Items.Add(item);
            }
        }
        finally
        {
            _suppressNotifications = false;
        }

        OnPropertyChanged(new PropertyChangedEventArgs("Count"));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressNotifications)
        {
            base.OnCollectionChanged(e);
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (!_suppressNotifications)
        {
            base.OnPropertyChanged(e);
        }
    }
}

public static class CoverBitmapCache
{
    private const int MaxTrackEntries = 800;
    private const int MaxBitmapEntries = 400;

    private static readonly object Sync = new();
    private static readonly Dictionary<long, Bitmap?> TrackBitmaps = new();
    private static readonly Queue<long> TrackFifo = new();
    private static readonly Dictionary<(int Length, ulong Hash), Bitmap> ContentBitmaps = new();
    private static readonly Queue<(int Length, ulong Hash)> ContentFifo = new();
    internal static readonly SemaphoreSlim LoadGate = new(4, 4);

    public static bool TryGet(long trackId, out Bitmap? bitmap)
    {
        lock (Sync)
        {
            return TrackBitmaps.TryGetValue(trackId, out bitmap);
        }
    }

    public static Bitmap? GetOrDecode(long trackId, byte[]? bytes, int decodeWidth = 160)
    {
        if (bytes is null || bytes.Length == 0)
        {
            RecordTrack(trackId, null);
            return null;
        }

        var key = (bytes.Length, ComputeFnv1a64(bytes));
        lock (Sync)
        {
            if (ContentBitmaps.TryGetValue(key, out var existing))
            {
                RecordTrackLocked(trackId, existing);
                return existing;
            }
        }

        var decoded = FormatHelpers.DecodeBitmap(bytes, decodeWidth);
        lock (Sync)
        {
            if (decoded is not null)
            {
                if (ContentBitmaps.TryGetValue(key, out var existing))
                {
                    RecordTrackLocked(trackId, existing);
                    return existing;
                }

                ContentBitmaps[key] = decoded;
                ContentFifo.Enqueue(key);
                while (ContentBitmaps.Count > MaxBitmapEntries && ContentFifo.Count > 0)
                {
                    var oldKey = ContentFifo.Dequeue();
                    ContentBitmaps.Remove(oldKey);
                }
            }

            RecordTrackLocked(trackId, decoded);
            return decoded;
        }
    }

    public static void InvalidateTrack(long trackId)
    {
        lock (Sync)
        {
            TrackBitmaps.Remove(trackId);
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            TrackBitmaps.Clear();
            TrackFifo.Clear();
            ContentBitmaps.Clear();
            ContentFifo.Clear();
        }
    }

    private static void RecordTrack(long trackId, Bitmap? bmp)
    {
        lock (Sync)
        {
            RecordTrackLocked(trackId, bmp);
        }
    }

    private static void RecordTrackLocked(long trackId, Bitmap? bmp)
    {
        if (trackId <= 0) return;
        if (!TrackBitmaps.ContainsKey(trackId))
        {
            TrackFifo.Enqueue(trackId);
        }
        TrackBitmaps[trackId] = bmp;
        while (TrackBitmaps.Count > MaxTrackEntries && TrackFifo.Count > 0)
        {
            var oldId = TrackFifo.Dequeue();
            TrackBitmaps.Remove(oldId);
        }
    }

    private static ulong ComputeFnv1a64(byte[] data)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        var step = Math.Max(1, data.Length / 256);
        for (var i = 0; i < data.Length; i += step)
        {
            hash ^= data[i];
            hash *= prime;
        }
        return hash;
    }
}

public sealed partial class TrackItem : ObservableObject
{
    private Bitmap? _coverBitmap;
    private bool _coverDecoded;
    private int _coverLoadState;
    private IBrush? _seedBrush;

    public long Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileMtimeUtcTicks { get; set; }
    public long FileSize { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string AlbumArtist { get; set; } = string.Empty;
    public int? TrackNumber { get; set; }
    public double DurationSeconds { get; set; }
    public AudioFormat Format { get; set; }
    public int? SampleRate { get; set; }
    public int? BitDepth { get; set; }
    public byte[]? CoverArtBytes { get; set; }
    public int CoverArtByteLength { get; set; }
    public Func<long, byte[]?>? CoverArtLoader { get; set; }
    public string? MbidRecording { get; set; }
    public string? MbidRelease { get; set; }
    public string? MbidArtist { get; set; }
    public bool Missing { get; set; }
    public bool NeedsEnrichment { get; set; }

    [ObservableProperty] private int _indexNumber;
    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private bool _isCurrentlyPlaying;
    [ObservableProperty] private bool _isInUserPlaylist;
    [ObservableProperty] private bool _canRemoveFromCurrentList;
    [ObservableProperty] private bool _canReorderTrack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeartGlyph))]
    private bool _isLiked;

    [ObservableProperty] private int _playCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedLastPlayed))]
    [NotifyPropertyChangedFor(nameof(ExactLastPlayed))]
    private DateTimeOffset? _lastPlayedAt;

    public string FormatBadge => Format.ToString();
    public string FormattedDuration => FormatHelpers.FormatDuration(DurationSeconds);
    public string FormattedLastPlayed => FormatHelpers.FormatLastPlayed(LastPlayedAt);
    public string ExactLastPlayed => FormatHelpers.FormatExactTimestamp(LastPlayedAt);
    public string HeartGlyph => IsLiked ? "♥" : "♡";

    public string TechnicalFormatLabel =>
        SampleRate is > 0
            ? $"{Format} · {SampleRate.Value / 1000.0:0.0}kHz"
            : Format.ToString();

    public Bitmap? CoverBitmap
    {
        get
        {
            if (_coverDecoded)
            {
                return _coverBitmap;
            }

            if (CoverArtBytes is { Length: > 0 })
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                _coverBitmap = CoverBitmapCache.GetOrDecode(Id, CoverArtBytes, 160);
                CoverArtBytes = null;
                return _coverBitmap;
            }

            if (CoverArtByteLength <= 0)
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                return null;
            }

            if (Id > 0 && CoverBitmapCache.TryGet(Id, out var cached))
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                _coverBitmap = cached;
                return _coverBitmap;
            }

            if (CoverArtLoader is not null && Interlocked.CompareExchange(ref _coverLoadState, 1, 0) == 0)
            {
                var trackId = Id;
                var loader = CoverArtLoader;
                _ = Task.Run(async () =>
                {
                    Bitmap? loaded = null;
                    await CoverBitmapCache.LoadGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var bytes = loader(trackId);
                        loaded = CoverBitmapCache.GetOrDecode(trackId, bytes, 160);
                    }
                    catch
                    {
                        loaded = null;
                    }
                    finally
                    {
                        CoverBitmapCache.LoadGate.Release();
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        _coverBitmap = loaded;
                        _coverDecoded = true;
                        _coverLoadState = 2;
                        OnPropertyChanged(nameof(CoverBitmap));
                        OnPropertyChanged(nameof(HasCoverBitmap));
                        OnPropertyChanged(nameof(NoCoverBitmap));
                    });
                });
            }

            return _coverBitmap;
        }
    }

    public bool HasCoverBitmap => CoverBitmap is not null;
    public bool NoCoverBitmap => CoverBitmap is null;

    public IBrush FallbackBrush => _seedBrush ??= FormatHelpers.GetSeedGradientBrush($"{Artist}-{Album}");

    public void RefreshCover(int byteLength, Func<long, byte[]?>? loader)
    {
        CoverBitmapCache.InvalidateTrack(Id);
        CoverArtBytes = null;
        CoverArtByteLength = byteLength;
        CoverArtLoader = loader;
        _coverBitmap = null;
        _coverDecoded = false;
        _coverLoadState = 0;
        OnPropertyChanged(nameof(CoverBitmap));
        OnPropertyChanged(nameof(HasCoverBitmap));
        OnPropertyChanged(nameof(NoCoverBitmap));
    }
}

public sealed partial class PlaylistItem : ObservableObject
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ColorDot { get; set; } = "#6366f1";
    [ObservableProperty] private int _trackCount;
    [ObservableProperty] private bool _isActive;
    public IBrush DotBrush => new SolidColorBrush(Color.TryParse(ColorDot, out var c) ? c : Color.Parse("#6366f1"));
}

public sealed record SmartPlaylistCounts(
    int Library,
    int NeverPlayed,
    int NewestTracks,
    int Forgotten,
    int RecentlyPlayed,
    int Loved,
    int RandomMix
);

public sealed record LibraryQuerySummary(
    int TotalCount,
    double TotalDurationSeconds,
    string FormatsSummary
);

public sealed record TrackFingerprint(
    string FilePath,
    long FileMtimeUtcTicks,
    long FileSize,
    bool Missing,
    bool NeedsEnrichment
);

public sealed record SyncSummary(
    int Added,
    int Updated,
    int Restored,
    int MarkedMissing,
    int Unchanged
);

public sealed record ClementineImportResult(
    int ClementineTracksTotal,
    int ClementineTracksWithPlays,
    int MatchedTracks,
    int UpdatedTracks,
    int UnchangedTracks,
    int ImportedTracks,
    int NeedsEnrichmentCount,
    string? InferredMusicDirectory
);

public sealed class ArtistStatItem
{
    public int Rank { get; set; }
    public string Artist { get; set; } = string.Empty;
    public int PlayCount { get; set; }
    public int TrackCount { get; set; }
    public string PlayCountLabel => $"{PlayCount} {(PlayCount == 1 ? "play" : "plays")}";
    public string TrackCountLabel => $"{TrackCount} {(TrackCount == 1 ? "track" : "tracks")}";
}

public sealed class AlbumStatItem
{
    private Bitmap? _coverBitmap;
    private bool _coverDecoded;

    public int Rank { get; set; }
    public string Album { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public bool CanOpenArtist { get; set; } = true;
    public bool CannotOpenArtist => !CanOpenArtist;
    public string SampleFilePath { get; set; } = string.Empty;
    public string? MbidRelease { get; set; }
    public int PlayCount { get; set; }
    public byte[]? CoverArtBytes { get; set; }
    public string PlayCountLabel => $"{PlayCount} {(PlayCount == 1 ? "play" : "plays")}";

    public Bitmap? CoverBitmap
    {
        get
        {
            if (!_coverDecoded)
            {
                _coverDecoded = true;
                _coverBitmap = FormatHelpers.DecodeBitmap(CoverArtBytes, 160);
                CoverArtBytes = null;
            }
            return _coverBitmap;
        }
    }

    public void PredecodeCover()
    {
        if (_coverDecoded) return;
        _coverDecoded = true;
        _coverBitmap = FormatHelpers.DecodeBitmap(CoverArtBytes, 160);
        CoverArtBytes = null;
    }

    public bool HasCoverBitmap => CoverBitmap is not null;
    public bool NoCoverBitmap => CoverBitmap is null;
    public IBrush FallbackBrush => FormatHelpers.GetSeedGradientBrush($"{Artist}-{Album}");
}

public sealed partial class ArtistBrowseItem : ObservableObject
{
    private Bitmap? _coverBitmap;
    private bool _coverDecoded;
    private int _coverLoadState;
    private IBrush? _seedBrush;

    public string Artist { get; set; } = string.Empty;
    public int TrackCount { get; set; }
    public int AlbumCount { get; set; }
    public int PlayCount { get; set; }
    public double TotalDurationSeconds { get; set; }
    public long SampleTrackId { get; set; }
    public int CoverArtByteLength { get; set; }
    public Func<long, byte[]?>? CoverArtLoader { get; set; }

    public string MetaLabel =>
        $"{AlbumCount} {(AlbumCount == 1 ? "album" : "albums")} · {TrackCount} {(TrackCount == 1 ? "track" : "tracks")}";
    public string PlayCountLabel => $"{PlayCount} {(PlayCount == 1 ? "play" : "plays")}";
    public IBrush FallbackBrush => _seedBrush ??= FormatHelpers.GetSeedGradientBrush($"artist-{Artist}");

    public Bitmap? CoverBitmap
    {
        get
        {
            if (_coverDecoded) return _coverBitmap;
            if (SampleTrackId <= 0 || CoverArtByteLength <= 0)
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                return null;
            }
            if (CoverBitmapCache.TryGet(SampleTrackId, out var cached))
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                _coverBitmap = cached;
                return _coverBitmap;
            }
            if (CoverArtLoader is not null && Interlocked.CompareExchange(ref _coverLoadState, 1, 0) == 0)
            {
                var trackId = SampleTrackId;
                var loader = CoverArtLoader;
                _ = Task.Run(async () =>
                {
                    Bitmap? loaded = null;
                    await CoverBitmapCache.LoadGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var bytes = loader(trackId);
                        loaded = CoverBitmapCache.GetOrDecode(trackId, bytes, 180);
                    }
                    catch
                    {
                        loaded = null;
                    }
                    finally
                    {
                        CoverBitmapCache.LoadGate.Release();
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        _coverBitmap = loaded;
                        _coverDecoded = true;
                        _coverLoadState = 2;
                        OnPropertyChanged(nameof(CoverBitmap));
                        OnPropertyChanged(nameof(HasCoverBitmap));
                        OnPropertyChanged(nameof(NoCoverBitmap));
                    });
                });
            }
            return _coverBitmap;
        }
    }

    public bool HasCoverBitmap => CoverBitmap is not null;
    public bool NoCoverBitmap => CoverBitmap is null;
}

public sealed partial class AlbumBrowseItem : ObservableObject
{
    private Bitmap? _coverBitmap;
    private bool _coverDecoded;
    private int _coverLoadState;
    private IBrush? _seedBrush;

    public string Album { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public bool CanOpenArtist { get; set; } = true;
    public bool CannotOpenArtist => !CanOpenArtist;
    public string SampleFilePath { get; set; } = string.Empty;
    public string? MbidRelease { get; set; }
    public int TrackCount { get; set; }
    public int PlayCount { get; set; }
    public double TotalDurationSeconds { get; set; }
    public long SampleTrackId { get; set; }
    public int CoverArtByteLength { get; set; }
    public Func<long, byte[]?>? CoverArtLoader { get; set; }

    public string MetaLabel =>
        $"{TrackCount} {(TrackCount == 1 ? "track" : "tracks")} · {FormatHelpers.FormatTotalDuration(TotalDurationSeconds)}";
    public string PlayCountLabel => $"{PlayCount} {(PlayCount == 1 ? "play" : "plays")}";
    public IBrush FallbackBrush => _seedBrush ??= FormatHelpers.GetSeedGradientBrush($"{Artist}-{Album}");

    public Bitmap? CoverBitmap
    {
        get
        {
            if (_coverDecoded) return _coverBitmap;
            if (SampleTrackId <= 0 || CoverArtByteLength <= 0)
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                return null;
            }
            if (CoverBitmapCache.TryGet(SampleTrackId, out var cached))
            {
                _coverDecoded = true;
                _coverLoadState = 2;
                _coverBitmap = cached;
                return _coverBitmap;
            }
            if (CoverArtLoader is not null && Interlocked.CompareExchange(ref _coverLoadState, 1, 0) == 0)
            {
                var trackId = SampleTrackId;
                var loader = CoverArtLoader;
                _ = Task.Run(async () =>
                {
                    Bitmap? loaded = null;
                    await CoverBitmapCache.LoadGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var bytes = loader(trackId);
                        loaded = CoverBitmapCache.GetOrDecode(trackId, bytes, 180);
                    }
                    catch
                    {
                        loaded = null;
                    }
                    finally
                    {
                        CoverBitmapCache.LoadGate.Release();
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        _coverBitmap = loaded;
                        _coverDecoded = true;
                        _coverLoadState = 2;
                        OnPropertyChanged(nameof(CoverBitmap));
                        OnPropertyChanged(nameof(HasCoverBitmap));
                        OnPropertyChanged(nameof(NoCoverBitmap));
                    });
                });
            }
            return _coverBitmap;
        }
    }

    public bool HasCoverBitmap => CoverBitmap is not null;
    public bool NoCoverBitmap => CoverBitmap is null;
}

public sealed class PlayEventItem
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? MbidRelease { get; set; }
    public DateTimeOffset PlayedAt { get; set; }
    public string Subtitle => $"{Artist} · {Album}";
    public string FormattedPlayedAt => FormatHelpers.FormatExactTimestamp(PlayedAt);
}

public sealed record AlbumTracksResult(
    List<TrackItem> Tracks,
    string DisplayArtist,
    bool CanOpenArtist,
    string? SampleFilePath,
    string? SampleMbidRelease
);

public sealed class LibraryStatsSummary
{
    public int TotalTracks { get; set; }
    public int TotalPlays { get; set; }
    public double TotalListeningSeconds { get; set; }
    public int NeverPlayedCount { get; set; }
    public int LovedCount { get; set; }
    public List<ArtistStatItem> TopArtists { get; set; } = [];
    public List<AlbumStatItem> TopAlbums { get; set; } = [];
    public List<TrackItem> TopTracks { get; set; } = [];
    public List<PlayEventItem> RecentEvents { get; set; } = [];
}

public sealed class ScrobbleProviderConfig
{
    public ScrobbleProviderKind Kind { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string Username { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public string SessionKey { get; set; } = string.Empty;
    public string UserToken { get; set; } = string.Empty;
    public DateTimeOffset? LastSyncAt { get; set; }
}

public sealed partial class ScrobbleProviderCardState : ObservableObject
{
    public ScrobbleProviderKind Kind { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public bool IsListenBrainz => Kind == ScrobbleProviderKind.ListenBrainz;
    public bool IsScrobbleApi => Kind != ScrobbleProviderKind.ListenBrainz;
    public bool IsLastFm => Kind == ScrobbleProviderKind.LastFm;
    public bool IsLibreFm => Kind == ScrobbleProviderKind.LibreFm;

    public string EndpointHint => Kind switch
    {
        ScrobbleProviderKind.ListenBrainz => "api.listenbrainz.org/1/submit-listens",
        ScrobbleProviderKind.LibreFm => "libre.fm/2.0/ (GNU FM)",
        _ => "ws.audioscrobbler.com/2.0/"
    };

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _apiKey = string.Empty;
    [ObservableProperty] private string _apiSecret = string.Empty;
    [ObservableProperty] private string _sessionKey = string.Empty;
    [ObservableProperty] private string _userToken = string.Empty;
    [ObservableProperty] private string _authPassword = string.Empty;
    [ObservableProperty] private bool _hasSavedSecret;
    [ObservableProperty] private bool _hasSavedSession;
    [ObservableProperty] private bool _hasSavedToken;
    [ObservableProperty] private bool _hasBuiltInAppCredentials;
    [ObservableProperty] private bool _isAuthorizing;
    [ObservableProperty] private string _pendingAuthUrl = string.Empty;
    [ObservableProperty] private bool _isEditingAppKey;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _hasStatus;
    [ObservableProperty] private bool _statusSuccess;

    public bool IsConnected => IsListenBrainz ? HasSavedToken : HasSavedSession;
    public bool NotConnected => !IsConnected;
    public string ConnectedLabel => string.IsNullOrWhiteSpace(Username) ? "Connected" : $"Connected as {Username}";
    public bool HasReadyAppCredentials =>
        IsLibreFm || HasBuiltInAppCredentials || (!string.IsNullOrWhiteSpace(ApiKey) && HasSavedSecret);
    public bool ShowLastFmKeySetup => IsLastFm && (!HasReadyAppCredentials || IsEditingAppKey);
    public bool ShowChangeKeyLink => IsLastFm && HasReadyAppCredentials && !HasBuiltInAppCredentials && !IsEditingAppKey;
    public bool CanStartBrowserConnect => IsScrobbleApi && !IsAuthorizing && (!ShowLastFmKeySetup || (!string.IsNullOrWhiteSpace(ApiKey) && (!string.IsNullOrWhiteSpace(ApiSecret) || HasSavedSecret)));
    public string ConnectButtonLabel => IsConnected ? $"Reconnect {DisplayName}" : $"Connect with {DisplayName}";

    public string SecretPlaceholder => HasSavedSecret ? "Saved (enter to replace)" : "Shared secret";
    public string SessionPlaceholder => HasSavedSession ? "Active (enter to replace)" : "Paste session key (optional)";
    public string TokenPlaceholder => HasSavedToken ? "Saved (enter to replace)" : "Paste ListenBrainz user token";
    public bool StatusIsError => HasStatus && !StatusSuccess;
    public bool StatusIsOk => HasStatus && StatusSuccess;

    partial void OnApiKeyChanged(string value) => NotifySecretPropertiesChanged();
    partial void OnApiSecretChanged(string value) => NotifySecretPropertiesChanged();
    partial void OnUsernameChanged(string value) => OnPropertyChanged(nameof(ConnectedLabel));
    partial void OnIsAuthorizingChanged(bool value) => OnPropertyChanged(nameof(CanStartBrowserConnect));
    partial void OnIsEditingAppKeyChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowLastFmKeySetup));
        OnPropertyChanged(nameof(ShowChangeKeyLink));
        OnPropertyChanged(nameof(CanStartBrowserConnect));
    }

    public void NotifySecretPropertiesChanged()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(NotConnected));
        OnPropertyChanged(nameof(ConnectedLabel));
        OnPropertyChanged(nameof(HasReadyAppCredentials));
        OnPropertyChanged(nameof(ShowLastFmKeySetup));
        OnPropertyChanged(nameof(ShowChangeKeyLink));
        OnPropertyChanged(nameof(CanStartBrowserConnect));
        OnPropertyChanged(nameof(ConnectButtonLabel));
        OnPropertyChanged(nameof(SecretPlaceholder));
        OnPropertyChanged(nameof(SessionPlaceholder));
        OnPropertyChanged(nameof(TokenPlaceholder));
        OnPropertyChanged(nameof(StatusIsError));
        OnPropertyChanged(nameof(StatusIsOk));
    }
}

public sealed class ScrobbleQueueEntry
{
    public long Id { get; set; }
    public ScrobbleProviderKind Provider { get; set; }
    public long? TrackId { get; set; }
    public string Artist { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public long ListenedAtUnix { get; set; }
    public string? MbidRecording { get; set; }
    public string? MbidRelease { get; set; }
    public string? MbidArtist { get; set; }
    public string Status { get; set; } = "pending";
    public string? ErrorMessage { get; set; }
    public int Attempts { get; set; }

    public bool IsSent => Status == "sent";
    public bool IsFailed => Status == "failed";
    public bool IsPending => Status != "sent" && Status != "failed";
    public bool HasAlbum => !string.IsNullOrWhiteSpace(Album);

    public string ProviderLabel => Provider switch
    {
        ScrobbleProviderKind.ListenBrainz => "ListenBrainz",
        ScrobbleProviderKind.LibreFm => "Libre.fm",
        _ => "Last.fm"
    };

    public string ListenedAtLabel =>
        FormatHelpers.FormatExactTimestamp(DateTimeOffset.FromUnixTimeSeconds(ListenedAtUnix));

    public string StatusLabel => Status switch
    {
        "sent" => "Sent",
        "failed" => $"Failed ({Attempts})",
        _ => "Pending"
    };

    public string DetailsLabel => string.IsNullOrWhiteSpace(ErrorMessage)
        ? (Status == "sent" ? "Accepted by API" : "Queued")
        : ErrorMessage;
}
