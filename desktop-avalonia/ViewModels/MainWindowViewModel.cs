using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KrateDigger.Models;
using KrateDigger.Services;

namespace KrateDigger.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private static readonly string[] PlaylistDotPalette =
    [
        "#6366f1", "#10b981", "#f59e0b", "#ec4899", "#06b6d4"
    ];

    private readonly DatabaseService _db;
    private readonly LibraryScannerService _scanner;
    private readonly AudioPlayerService _player;
    private readonly ScrobblerService _scrobbler;

    private List<TrackItem> _playQueue = [];
    private bool _isSyncingPosition;
    private bool _suppressStartupSave;
    private CancellationTokenSource? _toastCts;
    private readonly Dictionary<ScrobbleProviderKind, CancellationTokenSource> _authPollTokens = new();

    // Navigation & Sidebar
    [ObservableProperty] private NavDestinationKind _activeDestinationKind = NavDestinationKind.Library;
    [ObservableProperty] private SmartPlaylistType _activeSmartPlaylist = SmartPlaylistType.Library;
    [ObservableProperty] private PlaylistItem? _activePlaylist;

    [ObservableProperty] private int _libraryCount;
    [ObservableProperty] private int _neverPlayedCount;
    [ObservableProperty] private int _forgottenCount;
    [ObservableProperty] private int _recentlyPlayedCount;
    [ObservableProperty] private int _lovedCount;

    [ObservableProperty] private bool _isCreatingPlaylist;
    [ObservableProperty] private string _newPlaylistName = string.Empty;

    // Library Search & Sort
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private SortColumn _sortColumn = SortColumn.Default;
    [ObservableProperty] private bool _sortAscending = true;
    [ObservableProperty] private TrackItem? _selectedTrack;

    // Directory & Scanning
    [ObservableProperty] private string _indexedDirectory = string.Empty;
    [ObservableProperty] private string _lastIndexedAtRaw = string.Empty;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanStatusText = string.Empty;
    [ObservableProperty] private bool _scanOnStartup = true;
    [ObservableProperty] private bool _confirmClearLibrary;
    [ObservableProperty] private bool _isImportingClementine;
    [ObservableProperty] private string _clementineImportStatus = string.Empty;
    [ObservableProperty] private bool _clementineImportSuccess;

    public bool HasClementineImportStatus => !string.IsNullOrWhiteSpace(ClementineImportStatus);
    public bool ClementineImportOk => HasClementineImportStatus && ClementineImportSuccess;
    public bool ClementineImportError => HasClementineImportStatus && !ClementineImportSuccess;

    // Theme
    [ObservableProperty] private ThemePreference _themeMode = ThemePreference.Dark;

    // Hero Header
    [ObservableProperty] private string _headerKicker = "Local Music Library";
    [ObservableProperty] private string _headerTitle = "All Tracks";
    [ObservableProperty] private string _headerDescription = string.Empty;
    [ObservableProperty] private string _libraryMetadataSummary = string.Empty;
    [ObservableProperty] private Bitmap? _headerCover1;
    [ObservableProperty] private Bitmap? _headerCover2;
    [ObservableProperty] private Bitmap? _headerCover3;
    [ObservableProperty] private Bitmap? _headerCover4;
    [ObservableProperty] private int _headerCoverCount;
    [ObservableProperty] private IBrush _headerSeedBrush = FormatHelpers.GetSeedGradientBrush("krate-library-root");

    // Statistics
    [ObservableProperty] private StatsPeriod _selectedStatsPeriod = StatsPeriod.Total;
    [ObservableProperty] private int _statsTotalTracks;
    [ObservableProperty] private int _statsTotalPlays;
    [ObservableProperty] private string _statsTotalListeningLabel = "0 min";
    [ObservableProperty] private int _statsNeverPlayed;
    [ObservableProperty] private int _statsLoved;

    // Scrobbling Queue UI
    [ObservableProperty] private int _pendingOrFailedScrobbleCount;
    [ObservableProperty] private bool _isRetryingScrobbles;

    // Playback & Transport
    [ObservableProperty] private TrackItem? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _positionSeconds;
    [ObservableProperty] private double _seekSliderValue;
    [ObservableProperty] private double _durationSeconds = 100;
    [ObservableProperty] private double _volume = 0.85;
    [ObservableProperty] private bool _isMuted;
    [ObservableProperty] private bool _isShuffle;
    [ObservableProperty] private RepeatMode _repeatMode = RepeatMode.Off;
    [ObservableProperty] private bool _scrobbledThisPlay;
    [ObservableProperty] private string _scrobbleProgressLabel = string.Empty;
    [ObservableProperty] private bool _isQueueOpen;

    // Toast
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private bool _hasToast;
    [ObservableProperty] private bool _toastIsSuccess;
    [ObservableProperty] private bool _toastIsError;

    public ObservableCollection<TrackItem> Tracks { get; } = [];
    public ObservableCollection<PlaylistItem> Playlists { get; } = [];
    public ObservableCollection<TrackItem> UpNextTracks { get; } = [];
    public ObservableCollection<ArtistStatItem> TopArtists { get; } = [];
    public ObservableCollection<AlbumStatItem> TopAlbums { get; } = [];
    public ObservableCollection<TrackItem> TopTracks { get; } = [];
    public ObservableCollection<PlayEventItem> RecentEvents { get; } = [];
    public ObservableCollection<ScrobbleProviderCardState> ScrobbleProviders { get; } = [];
    public ObservableCollection<ScrobbleQueueEntry> ScrobbleQueue { get; } = [];

    // Computed Navigation Booleans
    public bool IsLibraryNavActive => ActiveDestinationKind == NavDestinationKind.Library;
    public bool IsNeverPlayedActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.NeverPlayed;
    public bool IsForgottenActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.ForgottenTracks;
    public bool IsRecentlyPlayedActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.RecentlyPlayed;
    public bool IsLovedActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.LovedTracks;
    public bool IsStatsView => ActiveDestinationKind == NavDestinationKind.Statistics;
    public bool IsSettingsView => ActiveDestinationKind == NavDestinationKind.Settings;
    public bool IsTracksView => !IsStatsView && !IsSettingsView;
    public bool IsUserPlaylistView => ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist is not null;
    public bool IsNotUserPlaylistView => !IsUserPlaylistView;
    public bool ShowLibraryMetadata => ActiveDestinationKind == NavDestinationKind.Library;
    public bool HasHeaderDescription => !string.IsNullOrWhiteSpace(HeaderDescription);

    // Header Artwork Collage State
    public bool ShowCrateHeader => ActiveDestinationKind == NavDestinationKind.Library || HeaderCoverCount == 0;
    public bool IsOneCover => !ShowCrateHeader && HeaderCoverCount == 1;
    public bool IsTwoCovers => !ShowCrateHeader && HeaderCoverCount == 2;
    public bool IsThreeCovers => !ShowCrateHeader && HeaderCoverCount == 3;
    public bool IsFourCovers => !ShowCrateHeader && HeaderCoverCount >= 4;

    // Library State Booleans
    public bool HasTracks => Tracks.Count > 0;
    public bool HasIndexedDirectory => !string.IsNullOrWhiteSpace(IndexedDirectory);
    public bool ShowEmptyNoFolder => Tracks.Count == 0 && !HasIndexedDirectory;
    public bool ShowEmptyNoMatches => Tracks.Count == 0 && HasIndexedDirectory;
    public string IndexedDirectoryDisplay => HasIndexedDirectory ? IndexedDirectory : "No directory selected";
    public string LastSyncedDisplay =>
        DateTimeOffset.TryParse(LastIndexedAtRaw, out var dt)
            ? FormatHelpers.FormatExactTimestamp(dt)
            : "Never";

    // Theme Booleans
    public bool IsLightTheme => ThemeMode == ThemePreference.Light;
    public bool IsDarkTheme => ThemeMode == ThemePreference.Dark;
    public bool IsSystemTheme => ThemeMode == ThemePreference.System;
    public string ResolvedThemeSubtitle => ThemeMode switch
    {
        ThemePreference.Light => "Choose Light mode, Dark mode, or follow your OS setting (currently Light).",
        ThemePreference.Dark => "Choose Light mode, Dark mode, or follow your OS setting (currently Dark).",
        _ => "Choose Light mode, Dark mode, or follow your OS setting (currently System)."
    };

    // Sort Indicators
    public string TitleSortLabel => SortColumn == SortColumn.Title ? (SortAscending ? "TITLE ↑" : "TITLE ↓") : "TITLE";
    public string ArtistSortLabel => SortColumn == SortColumn.Artist ? (SortAscending ? "ARTIST ↑" : "ARTIST ↓") : "ARTIST";
    public string AlbumSortLabel => SortColumn == SortColumn.Album ? (SortAscending ? "ALBUM ↑" : "ALBUM ↓") : "ALBUM";
    public string FormatSortLabel => SortColumn == SortColumn.Format ? (SortAscending ? "FMT ↑" : "FMT ↓") : "FMT";
    public string PlaysSortLabel => SortColumn == SortColumn.PlayCount ? (SortAscending ? "PLAYS ↑" : "PLAYS ↓") : "PLAYS";
    public string LastPlayedSortLabel => SortColumn == SortColumn.LastPlayedAt ? (SortAscending ? "LAST PLAYED ↑" : "LAST PLAYED ↓") : "LAST PLAYED";

    // Statistics Booleans
    public bool IsWeeklyPeriod => SelectedStatsPeriod == StatsPeriod.Weekly;
    public bool IsMonthlyPeriod => SelectedStatsPeriod == StatsPeriod.Monthly;
    public bool IsYearlyPeriod => SelectedStatsPeriod == StatsPeriod.Yearly;
    public bool IsTotalPeriod => SelectedStatsPeriod == StatsPeriod.Total;
    public string StatsPeriodLabel => SelectedStatsPeriod switch
    {
        StatsPeriod.Weekly => "Past 7 Days",
        StatsPeriod.Monthly => "Past 30 Days",
        StatsPeriod.Yearly => "Past 12 Months",
        _ => "All Time"
    };
    public string StatsTracksCaption => $"Across {StatsTotalTracks} indexed tracks";
    public bool HasTopArtists => TopArtists.Count > 0;
    public bool NoTopArtists => TopArtists.Count == 0;
    public bool HasTopAlbums => TopAlbums.Count > 0;
    public bool NoTopAlbums => TopAlbums.Count == 0;
    public bool HasTopTracks => TopTracks.Count > 0;
    public bool NoTopTracks => TopTracks.Count == 0;
    public bool HasRecentEvents => RecentEvents.Count > 0;
    public bool NoRecentEvents => RecentEvents.Count == 0;

    // Scrobble Queue Helpers
    public bool HasScrobbleQueue => ScrobbleQueue.Count > 0;
    public bool NoScrobbleQueue => ScrobbleQueue.Count == 0;
    public bool CanRetryScrobbles => !IsRetryingScrobbles && PendingOrFailedScrobbleCount > 0;
    public string RetryButtonLabel => $"Retry Queued ({PendingOrFailedScrobbleCount})";

    // Transport Helpers
    public bool HasCurrentTrack => CurrentTrack is not null;
    public bool NoCurrentTrack => CurrentTrack is null;
    public string FormattedPosition => FormatHelpers.FormatDuration(PositionSeconds);
    public string FormattedDuration => FormatHelpers.FormatDuration(CurrentTrack is not null ? DurationSeconds : 0);
    public bool IsRepeatActive => RepeatMode != RepeatMode.Off;
    public bool IsRepeatOne => RepeatMode == RepeatMode.One;
    public bool IsRepeatNotOne => RepeatMode != RepeatMode.One;
    public string RepeatTooltip => $"Repeat: {RepeatMode}";
    public string CurrentHeartGlyph => CurrentTrack?.IsLiked == true ? "♥" : "♡";
    public bool IsCurrentTrackLiked => CurrentTrack?.IsLiked == true;
    public string UpNextHeaderLabel => $"Up Next ({UpNextTracks.Count})";
    public bool HasUpNextTracks => UpNextTracks.Count > 0;
    public bool NoUpNextTracks => UpNextTracks.Count == 0;
    public bool NoPlaylists => Playlists.Count == 0;

    public MainWindowViewModel()
    {
        _db = new DatabaseService();
        _scanner = new LibraryScannerService(_db);
        _player = new AudioPlayerService();
        _scrobbler = new ScrobblerService(_db);

        _player.PositionUpdated += (pos, dur) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _isSyncingPosition = true;
                PositionSeconds = pos;
                DurationSeconds = dur > 0 ? dur : (CurrentTrack?.DurationSeconds ?? 100);
                SeekSliderValue = Math.Clamp(pos, 0, Math.Max(1, DurationSeconds));
                _isSyncingPosition = false;

                if (CurrentTrack is not null && !ScrobbledThisPlay)
                {
                    var effDur = DurationSeconds > 0 ? DurationSeconds : 30.0;
                    var threshold = Math.Min(240.0, Math.Max(effDur < 20.0 ? effDur * 0.5 : 15.0, effDur * 0.5));
                    var pct = Math.Min(100, (int)Math.Round((pos / threshold) * 100));
                    ScrobbleProgressLabel = $"Scrobble {pct}%";
                }
            });
        };

        _player.TrackThresholdReached += async (track, listened) =>
        {
            _db.RecordPlay(track.Id, listened);
            var sent = await _scrobbler.ScrobbleTrackAsync(track);

            Dispatcher.UIThread.Post(() =>
            {
                ScrobbledThisPlay = true;
                ScrobbleProgressLabel = "Recorded";
                RefreshCounts();
                if (CurrentTrack?.Id == track.Id)
                {
                    CurrentTrack.PlayCount++;
                    CurrentTrack.LastPlayedAt = DateTimeOffset.UtcNow;
                }
                if (sent.Count > 0)
                {
                    ShowToast($"Scrobbled \"{track.Title}\" ({string.Join(", ", sent)}).", success: true);
                }
                if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
                {
                    RefreshTracks();
                }
                else if (ActiveDestinationKind == NavDestinationKind.Statistics)
                {
                    RefreshStatistics();
                }
                else if (ActiveDestinationKind == NavDestinationKind.Settings)
                {
                    RefreshScrobbleQueue();
                }
            });
        };

        _player.TrackEnded += () =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                IsPlaying = false;
                await PlayNextAsync(autoAdvance: true);
            });
        };

        _scanner.DirectorySynced += summary =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                LastIndexedAtRaw = _db.GetSetting("last_indexed_at", "");
                RefreshAllLibraryData();
                if (summary.Added > 0 || summary.Updated > 0 || summary.Restored > 0 || summary.MarkedMissing > 0)
                {
                    var parts = new List<string>();
                    if (summary.Added > 0) parts.Add($"{summary.Added} added");
                    if (summary.Updated > 0) parts.Add($"{summary.Updated} updated");
                    if (summary.Restored > 0) parts.Add($"{summary.Restored} restored");
                    if (summary.MarkedMissing > 0) parts.Add($"{summary.MarkedMissing} removed");
                    ShowToast($"Library synced: {string.Join(", ", parts)}.", success: true);
                }
            });
        };

        LoadStartupState();
    }

    private void LoadStartupState()
    {
        _suppressStartupSave = true;
        try
        {
            var savedTheme = _db.GetSetting("theme_mode", "Dark");
            if (Enum.TryParse<ThemePreference>(savedTheme, out var pref))
            {
                ApplyTheme(pref);
            }
            else
            {
                ApplyTheme(ThemePreference.Dark);
            }

            IndexedDirectory = _db.GetSetting("music_directory", "");
            LastIndexedAtRaw = _db.GetSetting("last_indexed_at", "");
            ScanOnStartup = _db.GetSetting("scan_on_startup", "true") == "true";

            if (double.TryParse(_db.GetSetting("volume", "0.85"), NumberStyles.Float, CultureInfo.InvariantCulture, out var vol))
            {
                Volume = Math.Clamp(vol, 0, 1);
            }
            _player.SetVolume((float)Volume);
        }
        finally
        {
            _suppressStartupSave = false;
        }

        LoadScrobbleProviders();
        RefreshAllLibraryData();

        if (ScanOnStartup && !string.IsNullOrWhiteSpace(IndexedDirectory))
        {
            _ = ScanFolderAsync(IndexedDirectory);
            _scanner.StartWatching(IndexedDirectory);
        }
    }

    private void LoadScrobbleProviders()
    {
        ScrobbleProviders.Clear();
        foreach (var p in _db.GetProviders())
        {
            ScrobbleProviders.Add(new ScrobbleProviderCardState
            {
                Kind = p.Kind,
                DisplayName = p.DisplayName,
                Enabled = p.Enabled,
                Username = p.Username,
                ApiKey = p.ApiKey,
                HasSavedSecret = !string.IsNullOrWhiteSpace(p.ApiSecret),
                HasSavedSession = !string.IsNullOrWhiteSpace(p.SessionKey),
                HasSavedToken = !string.IsNullOrWhiteSpace(p.UserToken),
                HasBuiltInAppCredentials = _scrobbler.HasBuiltInCredentials(p.Kind)
            });
        }
        RefreshScrobbleQueue();
    }

    private void RefreshScrobbleQueue()
    {
        ScrobbleQueue.Clear();
        var entries = _db.GetScrobbleQueue(50);
        foreach (var e in entries) ScrobbleQueue.Add(e);
        PendingOrFailedScrobbleCount = entries.Count(q => q.Status != "sent");
        OnPropertyChanged(nameof(HasScrobbleQueue));
        OnPropertyChanged(nameof(NoScrobbleQueue));
        OnPropertyChanged(nameof(CanRetryScrobbles));
        OnPropertyChanged(nameof(RetryButtonLabel));
    }

    private void RefreshCounts()
    {
        var c = _db.GetSmartCounts();
        LibraryCount = c.Library;
        NeverPlayedCount = c.NeverPlayed;
        ForgottenCount = c.Forgotten;
        RecentlyPlayedCount = c.RecentlyPlayed;
        LovedCount = c.Loved;
    }

    private void RefreshPlaylists()
    {
        var activeId = ActivePlaylist?.Id;
        Playlists.Clear();
        foreach (var p in _db.GetPlaylists())
        {
            p.IsActive = ActiveDestinationKind == NavDestinationKind.UserPlaylist && activeId == p.Id;
            Playlists.Add(p);
        }
        if (activeId.HasValue)
        {
            ActivePlaylist = Playlists.FirstOrDefault(p => p.Id == activeId.Value);
        }
        OnPropertyChanged(nameof(NoPlaylists));
    }

    public void RefreshAllLibraryData()
    {
        RefreshCounts();
        RefreshPlaylists();
        RefreshTracks();
        if (ActiveDestinationKind == NavDestinationKind.Statistics)
        {
            RefreshStatistics();
        }
    }

    public void RefreshTracks()
    {
        List<TrackItem> rows = ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist is not null
            ? _db.GetPlaylistTracks(ActivePlaylist.Id, SearchQuery, SortColumn, SortAscending)
            : _db.GetTracks(ActiveDestinationKind == NavDestinationKind.SmartPlaylist ? ActiveSmartPlaylist : SmartPlaylistType.Library,
                SearchQuery, SortColumn, SortAscending);

        Tracks.Clear();
        int idx = 1;
        bool inUserPlaylist = IsUserPlaylistView;
        foreach (var t in rows)
        {
            t.IndexNumber = idx++;
            t.IsCurrent = CurrentTrack?.Id == t.Id;
            t.IsCurrentlyPlaying = t.IsCurrent && IsPlaying;
            t.IsInUserPlaylist = inUserPlaylist;
            Tracks.Add(t);
        }

        UpdateHeaderMeta();
        OnPropertyChanged(nameof(HasTracks));
        OnPropertyChanged(nameof(ShowEmptyNoFolder));
        OnPropertyChanged(nameof(ShowEmptyNoMatches));
    }

    private void UpdateHeaderMeta()
    {
        if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
        {
            switch (ActiveSmartPlaylist)
            {
                case SmartPlaylistType.NeverPlayed:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Never Played";
                    HeaderDescription = "Tracks indexed from your music folder that currently have zero recorded plays.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-never-played");
                    break;
                case SmartPlaylistType.ForgottenTracks:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Forgotten Tracks";
                    HeaderDescription = "Previously played tracks ordered by longest time since your last listen.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-forgotten-tracks");
                    break;
                case SmartPlaylistType.RecentlyPlayed:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Recently Played";
                    HeaderDescription = "Your most recent listening activity ordered newest-first from the local database.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-recently-played");
                    break;
                case SmartPlaylistType.LovedTracks:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Loved Tracks";
                    HeaderDescription = "Tracks marked as loved across your library and synced with scrobbler feedback.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-loved-tracks");
                    break;
            }
        }
        else if (ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist is not null)
        {
            HeaderKicker = "User Playlist";
            HeaderTitle = ActivePlaylist.Name;
            HeaderDescription = "Curated playlist stored in your local SQLite library database.";
            HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush($"playlist-{ActivePlaylist.Id}-{ActivePlaylist.Name}");
        }
        else
        {
            HeaderKicker = "Local Music Library";
            HeaderTitle = "All Tracks";
            HeaderDescription = string.Empty;
            HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("krate-library-root");
        }

        // Compute header cover collage (only for Smart / User playlists; Library always displays Crate icon)
        if (ActiveDestinationKind == NavDestinationKind.Library)
        {
            HeaderCover1 = HeaderCover2 = HeaderCover3 = HeaderCover4 = null;
            HeaderCoverCount = 0;
        }
        else
        {
            var covers = Tracks
                .Select(t => t.CoverBitmap)
                .Where(b => b is not null)
                .Take(4)
                .ToList();

            HeaderCoverCount = covers.Count;
            HeaderCover1 = covers.ElementAtOrDefault(0);
            HeaderCover2 = covers.ElementAtOrDefault(1);
            HeaderCover3 = covers.ElementAtOrDefault(2);
            HeaderCover4 = covers.ElementAtOrDefault(3);
        }

        // Unboxed metadata strip (Library view only)
        var folderLabel = HasIndexedDirectory ? $"Folder: {Path.GetFileName(IndexedDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}" : "No folder indexed";
        if (HasIndexedDirectory && string.IsNullOrWhiteSpace(Path.GetFileName(IndexedDirectory.TrimEnd(Path.DirectorySeparatorChar))))
        {
            folderLabel = $"Folder: {IndexedDirectory}";
        }
        var totalDur = Tracks.Sum(t => t.DurationSeconds);
        var trackWord = Tracks.Count == 1 ? "track" : "tracks";
        var formats = Tracks.Select(t => t.Format.ToString()).Distinct().ToList();
        var parts = new List<string>
        {
            folderLabel,
            $"{Tracks.Count} {trackWord}, {FormatHelpers.FormatTotalDuration(totalDur)}"
        };
        if (formats.Count > 0) parts.Add(string.Join(" / ", formats));
        if (DateTimeOffset.TryParse(LastIndexedAtRaw, out var syncedAt))
        {
            parts.Add($"Synced {FormatHelpers.FormatLastPlayed(syncedAt)}");
        }
        LibraryMetadataSummary = string.Join("  ·  ", parts);

        OnPropertyChanged(nameof(HasHeaderDescription));
        OnPropertyChanged(nameof(ShowLibraryMetadata));
        OnPropertyChanged(nameof(ShowCrateHeader));
        OnPropertyChanged(nameof(IsOneCover));
        OnPropertyChanged(nameof(IsTwoCovers));
        OnPropertyChanged(nameof(IsThreeCovers));
        OnPropertyChanged(nameof(IsFourCovers));
    }

    private void RefreshStatistics()
    {
        var stats = _db.GetStatistics(SelectedStatsPeriod);
        StatsTotalTracks = stats.TotalTracks;
        StatsTotalPlays = stats.TotalPlays;
        StatsTotalListeningLabel = FormatHelpers.FormatTotalDuration(stats.TotalListeningSeconds);
        StatsNeverPlayed = stats.NeverPlayedCount;
        StatsLoved = stats.LovedCount;

        TopArtists.Clear();
        foreach (var a in stats.TopArtists) TopArtists.Add(a);

        TopAlbums.Clear();
        foreach (var al in stats.TopAlbums) TopAlbums.Add(al);

        TopTracks.Clear();
        foreach (var t in stats.TopTracks) TopTracks.Add(t);

        RecentEvents.Clear();
        foreach (var ev in stats.RecentEvents) RecentEvents.Add(ev);

        OnPropertyChanged(nameof(StatsPeriodLabel));
        OnPropertyChanged(nameof(StatsTracksCaption));
        OnPropertyChanged(nameof(HasTopArtists));
        OnPropertyChanged(nameof(NoTopArtists));
        OnPropertyChanged(nameof(HasTopAlbums));
        OnPropertyChanged(nameof(NoTopAlbums));
        OnPropertyChanged(nameof(HasTopTracks));
        OnPropertyChanged(nameof(NoTopTracks));
        OnPropertyChanged(nameof(HasRecentEvents));
        OnPropertyChanged(nameof(NoRecentEvents));
    }

    private void NotifyNavChanged()
    {
        foreach (var p in Playlists)
        {
            p.IsActive = ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist?.Id == p.Id;
        }
        OnPropertyChanged(nameof(IsLibraryNavActive));
        OnPropertyChanged(nameof(IsNeverPlayedActive));
        OnPropertyChanged(nameof(IsForgottenActive));
        OnPropertyChanged(nameof(IsRecentlyPlayedActive));
        OnPropertyChanged(nameof(IsLovedActive));
        OnPropertyChanged(nameof(IsStatsView));
        OnPropertyChanged(nameof(IsSettingsView));
        OnPropertyChanged(nameof(IsTracksView));
        OnPropertyChanged(nameof(IsUserPlaylistView));
        OnPropertyChanged(nameof(IsNotUserPlaylistView));
        OnPropertyChanged(nameof(ShowLibraryMetadata));
    }

    partial void OnSearchQueryChanged(string value) => RefreshTracks();
    partial void OnIndexedDirectoryChanged(string value)
    {
        OnPropertyChanged(nameof(HasIndexedDirectory));
        OnPropertyChanged(nameof(IndexedDirectoryDisplay));
        OnPropertyChanged(nameof(ShowEmptyNoFolder));
        OnPropertyChanged(nameof(ShowEmptyNoMatches));
    }
    partial void OnLastIndexedAtRawChanged(string value) => OnPropertyChanged(nameof(LastSyncedDisplay));
    partial void OnClementineImportStatusChanged(string value)
    {
        OnPropertyChanged(nameof(HasClementineImportStatus));
        OnPropertyChanged(nameof(ClementineImportOk));
        OnPropertyChanged(nameof(ClementineImportError));
    }
    partial void OnClementineImportSuccessChanged(bool value)
    {
        OnPropertyChanged(nameof(ClementineImportOk));
        OnPropertyChanged(nameof(ClementineImportError));
    }
    partial void OnScanOnStartupChanged(bool value)
    {
        if (!_suppressStartupSave)
        {
            _db.SetSetting("scan_on_startup", value ? "true" : "false");
        }
    }
    partial void OnPositionSecondsChanged(double value) => OnPropertyChanged(nameof(FormattedPosition));
    partial void OnDurationSecondsChanged(double value) => OnPropertyChanged(nameof(FormattedDuration));
    partial void OnCurrentTrackChanged(TrackItem? value)
    {
        OnPropertyChanged(nameof(HasCurrentTrack));
        OnPropertyChanged(nameof(NoCurrentTrack));
        OnPropertyChanged(nameof(FormattedDuration));
        OnPropertyChanged(nameof(CurrentHeartGlyph));
        OnPropertyChanged(nameof(IsCurrentTrackLiked));
        SyncTrackPlayingFlags();
        RefreshUpNext();
    }
    partial void OnIsPlayingChanged(bool value) => SyncTrackPlayingFlags();
    partial void OnSeekSliderValueChanged(double value)
    {
        if (_isSyncingPosition || CurrentTrack is null) return;
        PositionSeconds = value;
        _player.Seek(value);
    }
    partial void OnVolumeChanged(double value)
    {
        var clamped = Math.Clamp(value, 0, 1);
        if (clamped > 0.001 && IsMuted) IsMuted = false;
        _player.SetVolume(IsMuted ? 0f : (float)clamped);
        if (!_suppressStartupSave)
        {
            _db.SetSetting("volume", clamped.ToString("0.00", CultureInfo.InvariantCulture));
        }
    }
    partial void OnIsMutedChanged(bool value)
    {
        _player.SetVolume(value ? 0f : (float)Volume);
    }
    partial void OnRepeatModeChanged(RepeatMode value)
    {
        OnPropertyChanged(nameof(IsRepeatActive));
        OnPropertyChanged(nameof(IsRepeatOne));
        OnPropertyChanged(nameof(IsRepeatNotOne));
        OnPropertyChanged(nameof(RepeatTooltip));
    }

    private void SyncTrackPlayingFlags()
    {
        foreach (var t in Tracks)
        {
            t.IsCurrent = CurrentTrack?.Id == t.Id;
            t.IsCurrentlyPlaying = t.IsCurrent && IsPlaying;
        }
    }

    private void RefreshUpNext()
    {
        UpNextTracks.Clear();
        if (_playQueue.Count > 0)
        {
            var idx = CurrentTrack is not null ? _playQueue.FindIndex(t => t.Id == CurrentTrack.Id) : -1;
            var slice = idx >= 0
                ? _playQueue.Skip(idx + 1).Take(30)
                : _playQueue.Take(30);
            foreach (var t in slice) UpNextTracks.Add(t);
        }
        OnPropertyChanged(nameof(UpNextHeaderLabel));
        OnPropertyChanged(nameof(HasUpNextTracks));
        OnPropertyChanged(nameof(NoUpNextTracks));
    }

    private void ShowToast(string message, bool success = false, bool error = false)
    {
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        ToastMessage = message;
        ToastIsSuccess = success;
        ToastIsError = error;
        HasToast = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(4000, token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        HasToast = false;
                    }
                });
            }
            catch (TaskCanceledException)
            {
            }
        }, token);
    }

    // Navigation Commands
    [RelayCommand]
    public void SelectLibrary()
    {
        ActiveDestinationKind = NavDestinationKind.Library;
        ActiveSmartPlaylist = SmartPlaylistType.Library;
        ActivePlaylist = null;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifyNavChanged();
        RefreshTracks();
    }

    [RelayCommand]
    public void SelectSmartPlaylist(SmartPlaylistType kind)
    {
        ActiveDestinationKind = NavDestinationKind.SmartPlaylist;
        ActiveSmartPlaylist = kind;
        ActivePlaylist = null;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifyNavChanged();
        RefreshTracks();
    }

    [RelayCommand]
    public void SelectPlaylist(PlaylistItem playlist)
    {
        ActiveDestinationKind = NavDestinationKind.UserPlaylist;
        ActivePlaylist = playlist;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifyNavChanged();
        RefreshTracks();
    }

    [RelayCommand]
    public void SelectStats()
    {
        ActiveDestinationKind = NavDestinationKind.Statistics;
        NotifyNavChanged();
        RefreshStatistics();
    }

    [RelayCommand]
    public void SelectSettings()
    {
        ActiveDestinationKind = NavDestinationKind.Settings;
        ConfirmClearLibrary = false;
        NotifyNavChanged();
        RefreshScrobbleQueue();
    }

    [RelayCommand]
    public void ToggleCreatePlaylist()
    {
        IsCreatingPlaylist = !IsCreatingPlaylist;
        if (!IsCreatingPlaylist) NewPlaylistName = string.Empty;
    }

    [RelayCommand]
    public void CreatePlaylist()
    {
        var trimmed = NewPlaylistName.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;
        var dot = PlaylistDotPalette[Playlists.Count % PlaylistDotPalette.Length];
        var created = _db.CreatePlaylist(trimmed, dot);
        NewPlaylistName = string.Empty;
        IsCreatingPlaylist = false;
        RefreshPlaylists();
        var match = Playlists.FirstOrDefault(p => p.Id == created.Id);
        if (match is not null) SelectPlaylist(match);
    }

    [RelayCommand]
    public void DeletePlaylist(PlaylistItem playlist)
    {
        _db.DeletePlaylist(playlist.Id);
        var wasActive = ActivePlaylist?.Id == playlist.Id;
        RefreshPlaylists();
        if (wasActive)
        {
            SelectLibrary();
        }
    }

    public void AddTrackToPlaylist(long playlistId, long trackId)
    {
        _db.AddTrackToPlaylist(playlistId, trackId);
        RefreshPlaylists();
        if (ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist?.Id == playlistId)
        {
            RefreshTracks();
        }
        ShowToast("Added track to playlist.", success: true);
    }

    [RelayCommand]
    public void RemoveTrackFromPlaylist(TrackItem track)
    {
        if (ActivePlaylist is null) return;
        _db.RemoveTrackFromPlaylist(ActivePlaylist.Id, track.Id);
        RefreshPlaylists();
        RefreshTracks();
    }

    // Sorting Commands
    [RelayCommand]
    public void SortBy(SortColumn column)
    {
        if (SortColumn == column)
        {
            SortAscending = !SortAscending;
        }
        else
        {
            SortColumn = column;
            SortAscending = column != SortColumn.PlayCount && column != SortColumn.LastPlayedAt;
        }

        OnPropertyChanged(nameof(TitleSortLabel));
        OnPropertyChanged(nameof(ArtistSortLabel));
        OnPropertyChanged(nameof(AlbumSortLabel));
        OnPropertyChanged(nameof(FormatSortLabel));
        OnPropertyChanged(nameof(PlaysSortLabel));
        OnPropertyChanged(nameof(LastPlayedSortLabel));
        RefreshTracks();
    }

    // Statistics Commands
    [RelayCommand]
    public void SelectStatsPeriod(StatsPeriod period)
    {
        SelectedStatsPeriod = period;
        OnPropertyChanged(nameof(IsWeeklyPeriod));
        OnPropertyChanged(nameof(IsMonthlyPeriod));
        OnPropertyChanged(nameof(IsYearlyPeriod));
        OnPropertyChanged(nameof(IsTotalPeriod));
        RefreshStatistics();
    }

    // Theme & Library Settings Commands
    [RelayCommand]
    public void ApplyTheme(ThemePreference mode)
    {
        ThemeMode = mode;
        if (!_suppressStartupSave)
        {
            _db.SetSetting("theme_mode", mode.ToString());
        }
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = mode switch
            {
                ThemePreference.Light => ThemeVariant.Light,
                ThemePreference.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(ResolvedThemeSubtitle));
    }

    [RelayCommand]
    public async Task ScanFolderAsync(string? folderPath = null)
    {
        var target = folderPath ?? IndexedDirectory;
        if (string.IsNullOrWhiteSpace(target)) return;

        IndexedDirectory = target;
        IsScanning = true;
        ScanStatusText = $"Scanning {target} for MP3, FLAC, OGG, and WAV files...";
        try
        {
            var summary = await _scanner.ScanDirectoryAsync(target);
            _scanner.StartWatching(target);
            LastIndexedAtRaw = _db.GetSetting("last_indexed_at", "");
            RefreshAllLibraryData();
            ShowToast($"Scan complete: {summary.Added} added, {summary.Updated} updated, {summary.MarkedMissing} removed.", success: true);
        }
        catch (Exception ex)
        {
            ShowToast($"Scan error: {ex.Message}", error: true);
        }
        finally
        {
            IsScanning = false;
            ScanStatusText = string.Empty;
        }
    }

    public async Task ImportClementineDatabaseAsync(string clementineDbPath)
    {
        if (string.IsNullOrWhiteSpace(clementineDbPath)) return;

        IsImportingClementine = true;
        ClementineImportStatus = string.Empty;
        try
        {
            var res = await Task.Run(() => _db.ImportClementineDatabase(clementineDbPath));
            RefreshAllLibraryData();

            if (res.MatchedTracks == 0)
            {
                ClementineImportSuccess = true;
                ClementineImportStatus = $"Scanned {res.ClementineTracksWithPlays} Clementine play records, but no matching tracks were found in your indexed library.";
                ShowToast("No matching tracks found. Make sure your music folder is indexed first.");
            }
            else
            {
                ClementineImportSuccess = true;
                ClementineImportStatus = $"Merged Clementine DB: {res.UpdatedTracks} updated, {res.UnchangedTracks} already higher or equal ({res.MatchedTracks} matched tracks).";
                ShowToast($"Clementine import complete: updated {res.UpdatedTracks} tracks (max play counts kept).", success: true);
            }
        }
        catch (Exception ex)
        {
            ClementineImportSuccess = false;
            ClementineImportStatus = ex.Message;
            ShowToast($"Clementine import error: {ex.Message}", error: true);
        }
        finally
        {
            IsImportingClementine = false;
        }
    }

    [RelayCommand]
    public void RequestClearLibrary() => ConfirmClearLibrary = true;

    [RelayCommand]
    public void CancelClearLibrary() => ConfirmClearLibrary = false;

    [RelayCommand]
    public void ClearLibrary()
    {
        _player.Stop();
        _scanner.StopWatching();
        _playQueue.Clear();
        CurrentTrack = null;
        IsPlaying = false;
        PositionSeconds = 0;
        SeekSliderValue = 0;
        DurationSeconds = 100;
        _db.ClearLibrary();
        IndexedDirectory = string.Empty;
        LastIndexedAtRaw = string.Empty;
        ConfirmClearLibrary = false;
        RefreshAllLibraryData();
        RefreshUpNext();
        ShowToast("Local library database cleared.");
    }

    // Playback & Transport Commands
    [RelayCommand]
    public Task PlayAllAsync() => StartListPlaybackAsync(Tracks.ToList(), shuffle: false);

    [RelayCommand]
    public Task ShuffleAllAsync() => StartListPlaybackAsync(Tracks.ToList(), shuffle: true);

    private async Task StartListPlaybackAsync(List<TrackItem> source, bool shuffle)
    {
        if (source.Count == 0) return;
        IsShuffle = shuffle;
        var queue = shuffle
            ? source.OrderBy(_ => Random.Shared.Next()).ToList()
            : source;
        await PlayTrackWithQueueAsync(queue[0], queue);
    }

    [RelayCommand]
    public Task PlayTrackAsync(TrackItem track) => PlayTrackWithQueueAsync(track, Tracks.ToList());

    public async Task PlayTopTrackAsync(TrackItem track) => await PlayTrackWithQueueAsync(track, TopTracks.ToList());

    public async Task PlayTrackWithQueueAsync(TrackItem track, List<TrackItem>? queue = null)
    {
        if (queue is not null && queue.Count > 0)
        {
            _playQueue = [.. queue];
        }
        else if (_playQueue.Count == 0)
        {
            _playQueue = [track];
        }

        try
        {
            _player.PlayTrack(track);
            _isSyncingPosition = true;
            CurrentTrack = track;
            PositionSeconds = 0;
            SeekSliderValue = 0;
            DurationSeconds = _player.DurationSeconds > 0 ? _player.DurationSeconds : Math.Max(1, track.DurationSeconds);
            _isSyncingPosition = false;
            ScrobbledThisPlay = false;
            ScrobbleProgressLabel = "Scrobble 0%";
            IsPlaying = true;
            await _scrobbler.SendNowPlayingAsync(track);
        }
        catch (Exception ex)
        {
            IsPlaying = false;
            ShowToast(ex.Message, error: true);
        }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        if (CurrentTrack is null) return;
        _player.TogglePlayPause();
        IsPlaying = _player.IsPlaying;
    }

    [RelayCommand]
    public async Task NextTrackAsync() => await PlayNextAsync(autoAdvance: false);

    private async Task PlayNextAsync(bool autoAdvance)
    {
        if (CurrentTrack is null || _playQueue.Count == 0) return;

        if (autoAdvance && RepeatMode == RepeatMode.One)
        {
            await PlayTrackWithQueueAsync(CurrentTrack);
            return;
        }

        var idx = _playQueue.FindIndex(t => t.Id == CurrentTrack.Id);
        if (IsShuffle && _playQueue.Count > 1)
        {
            var rand = Random.Shared.Next(_playQueue.Count);
            if (rand == idx) rand = (idx + 1) % _playQueue.Count;
            await PlayTrackWithQueueAsync(_playQueue[rand]);
            return;
        }

        var nextIdx = idx + 1;
        if (nextIdx < _playQueue.Count)
        {
            await PlayTrackWithQueueAsync(_playQueue[nextIdx]);
        }
        else if (RepeatMode == RepeatMode.All)
        {
            await PlayTrackWithQueueAsync(_playQueue[0]);
        }
        else
        {
            IsPlaying = false;
        }
    }

    [RelayCommand]
    public async Task PreviousTrackAsync()
    {
        if (CurrentTrack is null || _playQueue.Count == 0) return;
        if (PositionSeconds > 3.0)
        {
            _player.Seek(0);
            _isSyncingPosition = true;
            PositionSeconds = 0;
            SeekSliderValue = 0;
            _isSyncingPosition = false;
            return;
        }
        var idx = _playQueue.FindIndex(t => t.Id == CurrentTrack.Id);
        var prevIdx = idx > 0 ? idx - 1 : _playQueue.Count - 1;
        await PlayTrackWithQueueAsync(_playQueue[prevIdx]);
    }

    [RelayCommand]
    public void ToggleShuffle() => IsShuffle = !IsShuffle;

    [RelayCommand]
    public void CycleRepeat()
    {
        RepeatMode = RepeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
    }

    [RelayCommand]
    public void ToggleMute() => IsMuted = !IsMuted;

    [RelayCommand]
    public void ToggleQueue() => IsQueueOpen = !IsQueueOpen;

    [RelayCommand]
    public void CloseQueue() => IsQueueOpen = false;

    [RelayCommand]
    public void ToggleLike(TrackItem track)
    {
        var liked = _db.ToggleLike(track.Id);
        track.IsLiked = liked;
        if (CurrentTrack?.Id == track.Id)
        {
            CurrentTrack.IsLiked = liked;
            OnPropertyChanged(nameof(CurrentHeartGlyph));
            OnPropertyChanged(nameof(IsCurrentTrackLiked));
        }
        RefreshCounts();
        if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.LovedTracks)
        {
            RefreshTracks();
        }
    }

    [RelayCommand]
    public void ToggleLikeCurrent()
    {
        if (CurrentTrack is not null)
        {
            ToggleLike(CurrentTrack);
        }
    }

    // Scrobbling Commands
    private ScrobbleProviderConfig BuildConfigFromCard(ScrobbleProviderCardState card)
    {
        var existing = _db.GetProviders().FirstOrDefault(p => p.Kind == card.Kind) ?? new ScrobbleProviderConfig { Kind = card.Kind, DisplayName = card.DisplayName };
        return new ScrobbleProviderConfig
        {
            Kind = card.Kind,
            DisplayName = card.DisplayName,
            Enabled = card.Enabled,
            Username = card.Username.Trim(),
            ApiKey = card.ApiKey.Trim(),
            ApiSecret = string.IsNullOrWhiteSpace(card.ApiSecret) ? existing.ApiSecret : card.ApiSecret.Trim(),
            SessionKey = string.IsNullOrWhiteSpace(card.SessionKey) ? existing.SessionKey : card.SessionKey.Trim(),
            UserToken = string.IsNullOrWhiteSpace(card.UserToken) ? existing.UserToken : card.UserToken.Trim(),
            LastSyncAt = existing.LastSyncAt
        };
    }

    [RelayCommand]
    public void ToggleProviderEnabled(ScrobbleProviderCardState card)
    {
        var cfg = BuildConfigFromCard(card);
        cfg.Enabled = card.Enabled;
        _db.SaveProvider(cfg);
        ShowToast($"{card.DisplayName} scrobbling {(card.Enabled ? "enabled" : "paused")}.");
    }

    [RelayCommand]
    public void SaveProvider(ScrobbleProviderCardState card)
    {
        var cfg = BuildConfigFromCard(card);
        _db.SaveProvider(cfg);

        card.ApiKey = cfg.ApiKey;
        card.HasSavedSecret = !string.IsNullOrWhiteSpace(cfg.ApiSecret);
        card.HasSavedSession = !string.IsNullOrWhiteSpace(cfg.SessionKey);
        card.HasSavedToken = !string.IsNullOrWhiteSpace(cfg.UserToken);
        card.ApiSecret = string.Empty;
        card.SessionKey = string.Empty;
        card.UserToken = string.Empty;
        card.IsEditingAppKey = false;
        card.StatusText = "Credentials saved to local SQLite database.";
        card.StatusSuccess = true;
        card.HasStatus = true;
        card.NotifySecretPropertiesChanged();
    }

    public async Task StartBrowserConnectAsync(
        ScrobbleProviderCardState card,
        Func<string, Task> launchBrowserAsync)
    {
        CancelBrowserConnect(card);

        var cfg = BuildConfigFromCard(card);
        _db.SaveProvider(cfg);

        var (ok, token, authUrl, msg) = await _scrobbler.StartBrowserAuthAsync(cfg);
        card.ApiKey = cfg.ApiKey;
        card.HasSavedSecret = !string.IsNullOrWhiteSpace(cfg.ApiSecret);
        card.ApiSecret = string.Empty;
        card.NotifySecretPropertiesChanged();

        if (!ok)
        {
            card.StatusText = msg;
            card.StatusSuccess = false;
            card.HasStatus = true;
            card.NotifySecretPropertiesChanged();
            return;
        }

        card.IsEditingAppKey = false;
        card.PendingAuthUrl = authUrl;
        card.IsAuthorizing = true;
        card.StatusText = $"Approve access in your browser ({card.DisplayName}). Waiting for confirmation...";
        card.StatusSuccess = true;
        card.HasStatus = true;
        card.NotifySecretPropertiesChanged();

        await launchBrowserAsync(authUrl);

        var cts = new CancellationTokenSource();
        _authPollTokens[card.Kind] = cts;

        try
        {
            for (var attempt = 0; attempt < 90; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
                var (state, pollMsg) = await _scrobbler.TryCompleteBrowserAuthAsync(cfg, token);
                if (state == AuthPollState.Succeeded)
                {
                    card.Enabled = cfg.Enabled;
                    card.Username = cfg.Username;
                    card.HasSavedSecret = !string.IsNullOrWhiteSpace(cfg.ApiSecret);
                    card.HasSavedSession = !string.IsNullOrWhiteSpace(cfg.SessionKey);
                    card.IsAuthorizing = false;
                    card.PendingAuthUrl = string.Empty;
                    card.StatusText = pollMsg;
                    card.StatusSuccess = true;
                    card.HasStatus = true;
                    card.NotifySecretPropertiesChanged();
                    ShowToast(pollMsg, success: true);
                    return;
                }
                if (state == AuthPollState.Failed)
                {
                    card.IsAuthorizing = false;
                    card.PendingAuthUrl = string.Empty;
                    card.StatusText = pollMsg;
                    card.StatusSuccess = false;
                    card.HasStatus = true;
                    card.NotifySecretPropertiesChanged();
                    return;
                }
            }

            card.IsAuthorizing = false;
            card.PendingAuthUrl = string.Empty;
            card.StatusText = "Authorization timed out. Click Connect to try again.";
            card.StatusSuccess = false;
            card.HasStatus = true;
            card.NotifySecretPropertiesChanged();
        }
        catch (OperationCanceledException)
        {
            // Canceled by user or restarted
        }
        finally
        {
            if (_authPollTokens.TryGetValue(card.Kind, out var current) && ReferenceEquals(current, cts))
            {
                _authPollTokens.Remove(card.Kind);
            }
            cts.Dispose();
        }
    }

    public void CancelBrowserConnect(ScrobbleProviderCardState card)
    {
        if (_authPollTokens.Remove(card.Kind, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
        if (card.IsAuthorizing)
        {
            card.IsAuthorizing = false;
            card.PendingAuthUrl = string.Empty;
            card.StatusText = "Browser sign-in canceled.";
            card.StatusSuccess = false;
            card.HasStatus = false;
            card.NotifySecretPropertiesChanged();
        }
    }

    public void DisconnectProvider(ScrobbleProviderCardState card)
    {
        CancelBrowserConnect(card);
        var cfg = BuildConfigFromCard(card);
        cfg.Enabled = false;
        if (card.IsListenBrainz)
        {
            cfg.UserToken = string.Empty;
            card.UserToken = string.Empty;
            card.HasSavedToken = false;
        }
        else
        {
            cfg.SessionKey = string.Empty;
            card.SessionKey = string.Empty;
            card.HasSavedSession = false;
        }
        _db.SaveProvider(cfg);

        card.Enabled = false;
        card.StatusText = $"Disconnected from {card.DisplayName}.";
        card.StatusSuccess = true;
        card.HasStatus = true;
        card.NotifySecretPropertiesChanged();
    }

    public void ToggleEditAppKey(ScrobbleProviderCardState card)
    {
        card.IsEditingAppKey = !card.IsEditingAppKey;
    }

    [RelayCommand]
    public async Task AuthorizeProviderAsync(ScrobbleProviderCardState card)
    {
        CancelBrowserConnect(card);
        var cfg = BuildConfigFromCard(card);
        var (ok, msg) = await _scrobbler.AuthenticateMobileSessionAsync(cfg, card.AuthPassword);
        card.AuthPassword = string.Empty;
        card.Enabled = cfg.Enabled;
        card.Username = cfg.Username;
        card.ApiKey = cfg.ApiKey;
        card.HasSavedSecret = !string.IsNullOrWhiteSpace(cfg.ApiSecret);
        card.HasSavedSession = !string.IsNullOrWhiteSpace(cfg.SessionKey);
        card.StatusText = msg;
        card.StatusSuccess = ok;
        card.HasStatus = true;
        card.NotifySecretPropertiesChanged();
    }

    [RelayCommand]
    public async Task TestProviderAsync(ScrobbleProviderCardState card)
    {
        var cfg = BuildConfigFromCard(card);
        var (ok, msg) = await _scrobbler.TestConnectionAsync(cfg);
        card.Username = cfg.Username;
        card.StatusText = msg;
        card.StatusSuccess = ok;
        card.HasStatus = true;
        card.NotifySecretPropertiesChanged();
    }

    [RelayCommand]
    public async Task RetryScrobblesAsync()
    {
        IsRetryingScrobbles = true;
        OnPropertyChanged(nameof(CanRetryScrobbles));
        try
        {
            var (sent, failed) = await _scrobbler.RetryQueuedScrobblesAsync();
            RefreshScrobbleQueue();
            ShowToast($"Retry finished: {sent} sent, {failed} failed.", success: failed == 0, error: failed > 0);
        }
        finally
        {
            IsRetryingScrobbles = false;
            OnPropertyChanged(nameof(CanRetryScrobbles));
        }
    }
}
