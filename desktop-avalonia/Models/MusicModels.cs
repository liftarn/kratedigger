using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
    ForgottenTracks,
    RecentlyPlayed,
    LovedTracks
}

public enum NavDestinationKind
{
    Library,
    SmartPlaylist,
    UserPlaylist,
    Statistics,
    Settings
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

    public static Bitmap? DecodeBitmap(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }
}

public sealed partial class TrackItem : ObservableObject
{
    private Bitmap? _coverBitmap;
    private bool _coverDecoded;
    private IBrush? _seedBrush;

    public long Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileMtimeUtcTicks { get; set; }
    public long FileSize { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public int? TrackNumber { get; set; }
    public double DurationSeconds { get; set; }
    public AudioFormat Format { get; set; }
    public int? SampleRate { get; set; }
    public int? BitDepth { get; set; }
    public byte[]? CoverArtBytes { get; set; }
    public string? MbidRecording { get; set; }
    public string? MbidRelease { get; set; }
    public string? MbidArtist { get; set; }
    public bool Missing { get; set; }
    public bool NeedsEnrichment { get; set; }

    [ObservableProperty] private int _indexNumber;
    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private bool _isCurrentlyPlaying;
    [ObservableProperty] private bool _isInUserPlaylist;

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
            if (!_coverDecoded)
            {
                _coverDecoded = true;
                _coverBitmap = FormatHelpers.DecodeBitmap(CoverArtBytes);
            }
            return _coverBitmap;
        }
    }

    public bool HasCoverBitmap => CoverBitmap is not null;
    public bool NoCoverBitmap => CoverBitmap is null;

    public IBrush FallbackBrush => _seedBrush ??= FormatHelpers.GetSeedGradientBrush($"{Artist}-{Album}");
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
    int Forgotten,
    int RecentlyPlayed,
    int Loved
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
                _coverBitmap = FormatHelpers.DecodeBitmap(CoverArtBytes);
            }
            return _coverBitmap;
        }
    }

    public bool HasCoverBitmap => CoverBitmap is not null;
    public bool NoCoverBitmap => CoverBitmap is null;
    public IBrush FallbackBrush => FormatHelpers.GetSeedGradientBrush($"{Artist}-{Album}");
}

public sealed class PlayEventItem
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public DateTimeOffset PlayedAt { get; set; }
    public string Subtitle => $"{Artist} · {Album}";
    public string FormattedPlayedAt => FormatHelpers.FormatExactTimestamp(PlayedAt);
}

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
