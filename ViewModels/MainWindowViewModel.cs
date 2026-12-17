using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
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

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private static readonly string[] PlaylistDotPalette =
    [
        "#6366f1", "#10b981", "#f59e0b", "#ec4899", "#06b6d4"
    ];

    private readonly DatabaseService _db;
    private readonly LibraryScannerService _scanner;
    private readonly AudioPlayerService _player;
    private readonly ScrobblerService _scrobbler;
    private readonly Func<long, byte[]?> _coverLoader;

    private const int LibraryPageSize = 200;

    private List<TrackItem> _playQueue = [];
    private bool _isSyncingPosition;
    private bool _suppressSearchRefresh;
    private bool _suppressStartupSave;
    private bool _suppressNextDirectorySyncedToast;
    private bool _isManualOrStartupScanActive;
    private SmartPlaylistType? _activeDynamicSmartPlaylist;
    private int _libraryLimit = LibraryPageSize;
    private int _totalLibraryMatchingCount;
    private double _totalLibraryMatchingDuration;
    private string _libraryMatchingFormats = string.Empty;
    private long _heldNeverPlayedTrackId;
    private long _heldRandomMixTrackId;
    private bool _initialized;
    private bool _disposed;
    private bool _pendingBackgroundRefresh;
    private bool _isRefreshingBackground;
    private long _lastBackgroundRefreshTick;
    private int _headerCoverVersion;
    private string? _activeHeaderCoverKey;
    private long _tracksLoadSeq;
    private long _statsLoadSeq;
    private CancellationTokenSource? _toastCts;
    private CancellationTokenSource? _enrichmentCts;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _searchDebounceCts;
    private CancellationTokenSource? _tracksLoadCts;
    private CancellationTokenSource? _statsLoadCts;
    private CancellationTokenSource? _playRequestCts;
    private readonly Dictionary<ScrobbleProviderKind, CancellationTokenSource> _authPollTokens = new();

    private long? HeldNeverPlayedTrackIdOrNull
    {
        get
        {
            var id = Interlocked.Read(ref _heldNeverPlayedTrackId);
            return id > 0 ? id : null;
        }
    }

    private long? HeldRandomMixTrackIdOrNull
    {
        get
        {
            var id = Interlocked.Read(ref _heldRandomMixTrackId);
            return id > 0 ? id : null;
        }
    }

    private string _activeAlbumArtistHint = string.Empty;
    private string _activeAlbumFilePath = string.Empty;
    private string _activeAlbumMbidRelease = string.Empty;

    private sealed record NavHistoryEntry(
        NavDestinationKind DestinationKind,
        SmartPlaylistType SmartPlaylist,
        PlaylistItem? Playlist,
        LibraryBrowseTab LibraryTab,
        string ArtistName,
        string AlbumName,
        string AlbumArtistName,
        string AlbumArtistHint,
        string AlbumFilePath,
        string AlbumMbidRelease,
        bool AlbumCanOpenArtist,
        string SearchQuery,
        SortColumn SortColumn,
        bool SortAscending);

    private readonly Stack<NavHistoryEntry> _navBackStack = new();

    // Navigation & Sidebar
    [ObservableProperty] private NavDestinationKind _activeDestinationKind = NavDestinationKind.Library;
    [ObservableProperty] private SmartPlaylistType _activeSmartPlaylist = SmartPlaylistType.Library;
    [ObservableProperty] private PlaylistItem? _activePlaylist;
    [ObservableProperty] private LibraryBrowseTab _activeLibraryTab = LibraryBrowseTab.Tracks;
    [ObservableProperty] private string _activeArtistName = string.Empty;
    [ObservableProperty] private string _activeAlbumName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAlbumArtistLink))]
    [NotifyPropertyChangedFor(nameof(IsAlbumArtistClickable))]
    [NotifyPropertyChangedFor(nameof(IsAlbumArtistPlain))]
    private string _activeAlbumArtistName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAlbumArtistClickable))]
    [NotifyPropertyChangedFor(nameof(IsAlbumArtistPlain))]
    private bool _activeAlbumCanOpenArtist = true;

    [ObservableProperty] private int _libraryCount;
    [ObservableProperty] private int _neverPlayedCount;
    [ObservableProperty] private int _newestTracksCount;
    [ObservableProperty] private int _forgottenCount;
    [ObservableProperty] private int _recentlyPlayedCount;
    [ObservableProperty] private int _lovedCount;
    [ObservableProperty] private int _randomMixCount;

    [ObservableProperty] private bool _isCreatingPlaylist;
    [ObservableProperty] private string _newPlaylistName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDeletePlaylist))]
    [NotifyPropertyChangedFor(nameof(DeletePlaylistPrompt))]
    private PlaylistItem? _pendingDeletePlaylist;

    public bool HasPendingDeletePlaylist => PendingDeletePlaylist is not null;
    public string DeletePlaylistPrompt => PendingDeletePlaylist is { } pl
        ? $"Are you sure you want to delete \"{pl.Name}\"? Your audio files and play counts will not be affected."
        : string.Empty;

    // Library Search & Sort
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private SortColumn _sortColumn = SortColumn.Default;
    [ObservableProperty] private bool _sortAscending = true;
    [ObservableProperty] private TrackItem? _selectedTrack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadingState))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyNoFolder))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyNoMatches))]
    [NotifyPropertyChangedFor(nameof(ShowInlineToolbarSpinner))]
    private bool _isLoadingLibraryContent = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInlineToolbarSpinner))]
    private bool _isRefreshingLibraryContent;

    [ObservableProperty] private string _loadingLibraryMessage = "Loading library...";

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
    [ObservableProperty] private string _libraryMetadataSummary = "Loading library...";
    [ObservableProperty] private Bitmap? _headerCover1;
    [ObservableProperty] private Bitmap? _headerCover2;
    [ObservableProperty] private Bitmap? _headerCover3;
    [ObservableProperty] private Bitmap? _headerCover4;
    [ObservableProperty] private int _headerCoverCount;
    [ObservableProperty] private IBrush _headerSeedBrush = FormatHelpers.GetSeedGradientBrush("krate-library-root");

    // Statistics
    [ObservableProperty] private StatsPeriod _selectedStatsPeriod = StatsPeriod.Total;
    [ObservableProperty] private bool _isLoadingStats;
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

    public BatchObservableCollection<TrackItem> Tracks { get; } = [];
    public BatchObservableCollection<ArtistBrowseItem> LibraryArtists { get; } = [];
    public BatchObservableCollection<AlbumBrowseItem> LibraryAlbums { get; } = [];
    public BatchObservableCollection<AlbumBrowseItem> ArtistAlbums { get; } = [];
    public ObservableCollection<PlaylistItem> Playlists { get; } = [];
    public ObservableCollection<TrackItem> UpNextTracks { get; } = [];
    public ObservableCollection<ArtistStatItem> TopArtists { get; } = [];
    public ObservableCollection<AlbumStatItem> TopAlbums { get; } = [];
    public ObservableCollection<TrackItem> TopTracks { get; } = [];
    public ObservableCollection<ScrobbleProviderCardState> ScrobbleProviders { get; } = [];
    public ObservableCollection<ScrobbleQueueEntry> ScrobbleQueue { get; } = [];

    // Computed Navigation Booleans
    public bool IsLibraryRoot => ActiveDestinationKind == NavDestinationKind.Library;
    public bool IsArtistView => ActiveDestinationKind == NavDestinationKind.Artist;
    public bool IsAlbumView => ActiveDestinationKind == NavDestinationKind.Album;
    public bool IsArtistOrAlbumView => IsArtistView || IsAlbumView;
    public bool IsLibraryNavActive => IsLibraryRoot || IsArtistOrAlbumView;
    public bool IsNeverPlayedActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.NeverPlayed;
    public bool IsNewestTracksActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.NewestTracks;
    public bool IsForgottenActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.ForgottenTracks;
    public bool IsRecentlyPlayedActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.RecentlyPlayed;
    public bool IsLovedActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.LovedTracks;
    public bool IsRandomMixActive => ActiveDestinationKind == NavDestinationKind.SmartPlaylist && ActiveSmartPlaylist == SmartPlaylistType.RandomMix;
    public bool IsStatsView => ActiveDestinationKind == NavDestinationKind.Statistics;
    public bool IsSettingsView => ActiveDestinationKind == NavDestinationKind.Settings;
    public bool IsTracksView => !IsStatsView && !IsSettingsView;
    public bool IsUserPlaylistView => ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist is not null;
    public bool IsNotUserPlaylistView => !IsUserPlaylistView;

    // Library Browse Tabs & View Visibility
    public bool ShowLibraryTabBar => IsLibraryRoot;
    public bool IsLibraryTracksTab => ActiveLibraryTab == LibraryBrowseTab.Tracks;
    public bool IsLibraryArtistsTab => ActiveLibraryTab == LibraryBrowseTab.Artists;
    public bool IsLibraryAlbumsTab => ActiveLibraryTab == LibraryBrowseTab.Albums;
    public bool ShowArtistsGrid => IsLibraryRoot && IsLibraryArtistsTab;
    public bool ShowAlbumsGrid => IsLibraryRoot && IsLibraryAlbumsTab;
    public bool ShowTrackTable => !ShowArtistsGrid && !ShowAlbumsGrid;
    public bool ShowTracksPanel => ShowTrackTable && HasTracks;
    public bool ShowArtistsPanel => ShowArtistsGrid && HasLibraryArtists;
    public bool ShowAlbumsPanel => ShowAlbumsGrid && HasLibraryAlbums;
    public bool ShowPlayShuffleButtons => !ShowArtistsGrid && !ShowAlbumsGrid;
    public bool HasLibraryArtists => LibraryArtists.Count > 0;
    public bool HasLibraryAlbums => LibraryAlbums.Count > 0;
    public bool HasArtistAlbums => IsArtistView && ArtistAlbums.Count > 0;
    public bool ShowLibraryFooter => IsLibraryRoot && IsLibraryTracksTab;
    public bool ShowLibraryMetadata => IsLibraryRoot || IsArtistView || IsAlbumView;
    public bool ShowAlbumArtistLink => IsAlbumView && !string.IsNullOrWhiteSpace(ActiveAlbumArtistName);
    public bool IsAlbumArtistClickable => ShowAlbumArtistLink && ActiveAlbumCanOpenArtist;
    public bool IsAlbumArtistPlain => ShowAlbumArtistLink && !ActiveAlbumCanOpenArtist;
    public bool HasHeaderDescription => !string.IsNullOrWhiteSpace(HeaderDescription);
    public string BackButtonLabel => _navBackStack.Count > 0
        ? _navBackStack.Peek().DestinationKind switch
        {
            NavDestinationKind.Artist => $"← {_navBackStack.Peek().ArtistName}",
            NavDestinationKind.Album => $"← {_navBackStack.Peek().AlbumName}",
            NavDestinationKind.Statistics => "← Statistics",
            NavDestinationKind.UserPlaylist => $"← {_navBackStack.Peek().Playlist?.Name ?? "Playlist"}",
            NavDestinationKind.SmartPlaylist => _navBackStack.Peek().SmartPlaylist switch
            {
                SmartPlaylistType.NeverPlayed => "← Never Played",
                SmartPlaylistType.NewestTracks => "← Newest Tracks",
                SmartPlaylistType.ForgottenTracks => "← Forgotten Tracks",
                SmartPlaylistType.RecentlyPlayed => "← Recently Played",
                SmartPlaylistType.LovedTracks => "← Loved Tracks",
                SmartPlaylistType.RandomMix => "← Random Mix",
                _ => "← Library"
            },
            NavDestinationKind.Settings => "← Settings",
            _ => _navBackStack.Peek().LibraryTab switch
            {
                LibraryBrowseTab.Artists => "← Artists",
                LibraryBrowseTab.Albums => "← Albums",
                _ => "← Library"
            }
        }
        : "← Library";
    public string SearchWatermark => ShowArtistsGrid
        ? "Filter artists..."
        : ShowAlbumsGrid
            ? "Filter albums or artists..."
            : "Filter by title, artist, or album...";

    // Header Artwork Collage State
    public bool ShowCrateHeader => ActiveDestinationKind == NavDestinationKind.Library || HeaderCoverCount == 0;
    public bool IsOneCover => !ShowCrateHeader && HeaderCoverCount == 1;
    public bool IsTwoCovers => !ShowCrateHeader && HeaderCoverCount == 2;
    public bool IsThreeCovers => !ShowCrateHeader && HeaderCoverCount == 3;
    public bool IsFourCovers => !ShowCrateHeader && HeaderCoverCount >= 4;

    // Library State Booleans
    public bool HasTracks => Tracks.Count > 0;
    public bool HasCurrentTabContent => ShowArtistsGrid ? HasLibraryArtists : ShowAlbumsGrid ? HasLibraryAlbums : HasTracks;
    public bool ShowLoadingState => IsLoadingLibraryContent && !HasCurrentTabContent;
    public bool ShowInlineToolbarSpinner => IsRefreshingLibraryContent && !ShowLoadingState;
    public bool ShowEmptyState => !HasCurrentTabContent && !IsLoadingLibraryContent;
    public bool HasMoreLibraryTracks => ShowLibraryFooter && Tracks.Count < _totalLibraryMatchingCount;
    public string LibraryFooterSummary =>
        ShowLibraryFooter && _totalLibraryMatchingCount > 0
            ? $"Showing {Tracks.Count:N0} of {_totalLibraryMatchingCount:N0} tracks"
            : string.Empty;
    public string LoadMoreLibraryButtonLabel =>
        $"Load {Math.Min(LibraryPageSize, Math.Max(0, _totalLibraryMatchingCount - Tracks.Count)):N0} more";
    public bool HasIndexedDirectory => !string.IsNullOrWhiteSpace(IndexedDirectory);
    public bool ShowEmptyNoFolder => !HasCurrentTabContent && !IsLoadingLibraryContent && !HasIndexedDirectory;
    public bool ShowEmptyNoMatches => !HasCurrentTabContent && !IsLoadingLibraryContent && HasIndexedDirectory && !IsScanning;
    public string EmptyStateTitle
    {
        get
        {
            var hasSearch = !string.IsNullOrWhiteSpace(SearchQuery);
            if (hasSearch)
            {
                return ShowArtistsGrid
                    ? "No matching artists in your library"
                    : ShowAlbumsGrid
                        ? "No matching albums in your library"
                        : "No matching tracks in this view";
            }

            if (ShowArtistsGrid) return "No artists in your library yet";
            if (ShowAlbumsGrid) return "No albums in your library yet";
            if (IsUserPlaylistView) return "This playlist is empty";
            if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
            {
                return ActiveSmartPlaylist switch
                {
                    SmartPlaylistType.LovedTracks => "No loved tracks yet",
                    SmartPlaylistType.RecentlyPlayed => "No recently played tracks yet",
                    SmartPlaylistType.ForgottenTracks => "No forgotten tracks yet",
                    SmartPlaylistType.NeverPlayed => "No unplayed tracks left",
                    _ => "No tracks in this view yet"
                };
            }
            return "No tracks in this view yet";
        }
    }

    public string EmptyStateSubtitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                return "Try clearing or adjusting your search filter.";
            }

            if (ShowArtistsGrid || ShowAlbumsGrid)
            {
                return "Scan your music folder in Settings to index your audio files.";
            }
            if (IsUserPlaylistView)
            {
                return "Add tracks from your library using the track menu to build this playlist.";
            }
            if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
            {
                return ActiveSmartPlaylist switch
                {
                    SmartPlaylistType.LovedTracks => "Click the heart icon on any track to love it and add it here.",
                    SmartPlaylistType.RecentlyPlayed => "Play tracks from your library and they will show up here automatically.",
                    SmartPlaylistType.ForgottenTracks => "Tracks you have played before will appear here once they have gone unplayed for a while.",
                    SmartPlaylistType.NeverPlayed => "Every indexed track in your library has been played at least once.",
                    _ => "Try scanning your folder in Settings for new audio files."
                };
            }
            return "Try scanning your folder in Settings for new audio files.";
        }
    }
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

    // Scrobble Queue Helpers
    public bool HasScrobbleQueue => ScrobbleQueue.Count > 0;
    public bool CanRetryScrobbles => !IsRetryingScrobbles && PendingOrFailedScrobbleCount > 0;
    public string RetryButtonLabel => $"Retry Queued ({PendingOrFailedScrobbleCount})";

    // Transport Helpers
    public bool HasCurrentTrack => CurrentTrack is not null;
    public bool NoCurrentTrack => CurrentTrack is null;
    public bool CanTogglePlayPause => CurrentTrack is not null || _playQueue.Count > 0;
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
        _coverLoader = _db.GetTrackCoverArt;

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
            var wasUnplayed = track.PlayCount == 0;
            if (wasUnplayed)
            {
                Interlocked.Exchange(ref _heldNeverPlayedTrackId, track.Id);
            }

            var dynamicMode = _activeDynamicSmartPlaylist;
            var thresholdData = await Task.Run(() =>
            {
                var wasInRandomMix = _db.RecordPlay(
                    track.Id,
                    listened,
                    deferNeverPlayedRemoval: wasUnplayed,
                    deferRandomMixRemoval: true);
                if (wasInRandomMix)
                {
                    Interlocked.Exchange(ref _heldRandomMixTrackId, track.Id);
                }
                var counts = _db.GetSmartCounts(HeldNeverPlayedTrackIdOrNull);
                List<TrackItem>? forgottenRows = dynamicMode == SmartPlaylistType.ForgottenTracks
                    ? _db.GetTracks(SmartPlaylistType.ForgottenTracks)
                    : null;
                return (counts, forgottenRows);
            });

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                ScrobbledThisPlay = true;
                ScrobbleProgressLabel = "Recorded";
                ApplyCounts(thresholdData.counts);
                var now = DateTimeOffset.UtcNow;
                if (CurrentTrack?.Id == track.Id)
                {
                    CurrentTrack.PlayCount++;
                    CurrentTrack.LastPlayedAt = now;
                }
                foreach (var listed in Tracks)
                {
                    if (listed.Id == track.Id && !ReferenceEquals(listed, CurrentTrack))
                    {
                        listed.PlayCount++;
                        listed.LastPlayedAt = now;
                    }
                }
                if (thresholdData.forgottenRows is not null &&
                    _activeDynamicSmartPlaylist == SmartPlaylistType.ForgottenTracks)
                {
                    var existingIds = new HashSet<long>(_playQueue.Select(t => t.Id));
                    var added = false;
                    foreach (var nextTrack in thresholdData.forgottenRows)
                    {
                        if (!existingIds.Contains(nextTrack.Id))
                        {
                            nextTrack.CoverArtLoader = _coverLoader;
                            _playQueue.Add(nextTrack);
                            existingIds.Add(nextTrack.Id);
                            added = true;
                        }
                    }
                    if (added)
                    {
                        RefreshUpNext();
                    }
                }
                if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
                {
                    _ = RefreshTracksAsync(incremental: true);
                }
                else if (ActiveDestinationKind == NavDestinationKind.Statistics)
                {
                    _ = RefreshStatisticsAsync();
                }
            });

            var sent = await _scrobbler.ScrobbleTrackAsync(track);
            var queueSnapshot = ActiveDestinationKind == NavDestinationKind.Settings
                ? await Task.Run(() => _db.GetScrobbleQueue(50))
                : null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                if (sent.Count > 0)
                {
                    ShowToast($"Scrobbled \"{track.Title}\" ({string.Join(", ", sent)}).", success: true);
                }
                if (queueSnapshot is not null && ActiveDestinationKind == NavDestinationKind.Settings)
                {
                    ApplyScrobbleQueue(queueSnapshot);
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

        _scanner.ScanProgressChanged += progress =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || !IsScanning) return;
                ScanStatusText = progress.AddedOrUpdatedSoFar > 0
                    ? $"Scanning library... ({progress.AddedOrUpdatedSoFar} tracks added — ready to play) · {progress.CurrentFileName}"
                    : $"Checking folder ({progress.CheckedFiles} files checked)... {progress.CurrentFileName}";

                if (progress.HasDbChanges)
                {
                    _pendingBackgroundRefresh = true;
                    _ = DrainBackgroundRefreshAsync();
                }
            });
        };

        _scanner.EnrichmentProgressChanged += progress =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                IsScanning = true;
                ScanStatusText = $"Reading album art & MusicBrainz IDs in background ({progress.ProcessedCount} / {progress.TotalPendingAtStart}) · {progress.CurrentFileName}";

                if (progress.HasDbChanges)
                {
                    _pendingBackgroundRefresh = true;
                    _ = DrainBackgroundRefreshAsync();
                }
            });
        };

        _scanner.DirectorySynced += summary =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (_disposed || _isManualOrStartupScanActive) return;
                LastIndexedAtRaw = _db.GetSetting("last_indexed_at", "");
                await RefreshAllLibraryDataAsync(incremental: true);
                if (_suppressNextDirectorySyncedToast)
                {
                    _suppressNextDirectorySyncedToast = false;
                    return;
                }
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
    }

    public async Task InitializeAsync()
    {
        if (_initialized || _disposed) return;
        _initialized = true;

        try
        {
            var search = SearchQuery;
            var sortCol = SortColumn;
            var sortAsc = SortAscending;
            var limit = _libraryLimit;

            var startup = await Task.Run(() =>
            {
                var savedTheme = _db.GetSetting("theme_mode", "Dark");
                var musicDir = _db.GetSetting("music_directory", "");
                var lastIndexed = _db.GetSetting("last_indexed_at", "");
                var scanStartup = _db.GetSetting("scan_on_startup", "true") == "true";
                var volRaw = _db.GetSetting("volume", "0.85");
                var providers = _db.GetProviders();
                var queue = _db.GetScrobbleQueue(50);
                var counts = _db.GetSmartCounts();
                var playlists = _db.GetPlaylists();
                var tracks = _db.GetTracks(SmartPlaylistType.Library, search, sortCol, sortAsc, limit);
                var summary = _db.GetLibraryQuerySummary(search);
                var pendingEnrich = _db.GetPendingEnrichmentCount();
                return (savedTheme, musicDir, lastIndexed, scanStartup, volRaw, providers, queue, counts, playlists, tracks, summary, pendingEnrich);
            });

            if (_disposed) return;

            _suppressStartupSave = true;
            try
            {
                if (Enum.TryParse<ThemePreference>(startup.savedTheme, out var pref))
                {
                    ApplyTheme(pref);
                }
                else
                {
                    ApplyTheme(ThemePreference.Dark);
                }

                IndexedDirectory = startup.musicDir;
                LastIndexedAtRaw = startup.lastIndexed;
                ScanOnStartup = startup.scanStartup;

                if (double.TryParse(startup.volRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var vol))
                {
                    Volume = Math.Clamp(vol, 0, 1);
                }
                _player.SetVolume((float)Volume);
            }
            finally
            {
                _suppressStartupSave = false;
            }

            PopulateScrobbleProviders(startup.providers, startup.queue);
            ApplyCounts(startup.counts);
            ApplyPlaylists(startup.playlists);

            if (Interlocked.Read(ref _tracksLoadSeq) == 0 &&
                ActiveDestinationKind == NavDestinationKind.Library &&
                ActiveLibraryTab == LibraryBrowseTab.Tracks &&
                string.Equals(SearchQuery, search, StringComparison.Ordinal))
            {
                _totalLibraryMatchingCount = startup.summary.TotalCount;
                _totalLibraryMatchingDuration = startup.summary.TotalDurationSeconds;
                _libraryMatchingFormats = startup.summary.FormatsSummary;
                IsLoadingLibraryContent = false;
                IsRefreshingLibraryContent = false;
                ApplyTracks(startup.tracks, incremental: false);
            }

            if (startup.pendingEnrich > 0)
            {
                _ = RunBackgroundEnrichmentAsync();
            }

            if (ScanOnStartup && !string.IsNullOrWhiteSpace(IndexedDirectory))
            {
                _ = ScanFolderWithModeAsync(IndexedDirectory, isStartup: true);
                _scanner.StartWatching(IndexedDirectory);
            }
        }
        catch (Exception ex)
        {
            Program.LogStartupError("InitializeAsync", ex);
            ShowToast($"Startup load error: {ex.Message}", error: true);
        }
        finally
        {
            if (!_disposed && Interlocked.Read(ref _tracksLoadSeq) == 0 && IsLoadingLibraryContent)
            {
                IsLoadingLibraryContent = false;
                IsRefreshingLibraryContent = false;
                UpdateHeaderMeta();
                NotifyContentVisibilityChanged();
            }
        }
    }

    private void PopulateScrobbleProviders(List<ScrobbleProviderConfig> providers, List<ScrobbleQueueEntry> queue)
    {
        ScrobbleProviders.Clear();
        foreach (var p in providers)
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
        ApplyScrobbleQueue(queue);
    }

    private void ApplyScrobbleQueue(List<ScrobbleQueueEntry> entries)
    {
        ScrobbleQueue.Clear();
        foreach (var e in entries)
        {
            if (!string.Equals(e.Status, "sent", StringComparison.OrdinalIgnoreCase))
            {
                ScrobbleQueue.Add(e);
            }
        }
        PendingOrFailedScrobbleCount = ScrobbleQueue.Count;
        OnPropertyChanged(nameof(HasScrobbleQueue));
        OnPropertyChanged(nameof(CanRetryScrobbles));
        OnPropertyChanged(nameof(RetryButtonLabel));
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
        ApplyScrobbleQueue(_db.GetScrobbleQueue(50));
    }

    private void ApplyCounts(SmartPlaylistCounts c)
    {
        LibraryCount = c.Library;
        NeverPlayedCount = c.NeverPlayed;
        NewestTracksCount = c.NewestTracks;
        ForgottenCount = c.Forgotten;
        RecentlyPlayedCount = c.RecentlyPlayed;
        LovedCount = c.Loved;
        RandomMixCount = c.RandomMix;
    }

    private void RefreshCounts()
    {
        ApplyCounts(_db.GetSmartCounts(HeldNeverPlayedTrackIdOrNull));
    }

    private void ApplyPlaylists(List<PlaylistItem> playlists)
    {
        var activeId = ActivePlaylist?.Id;
        Playlists.Clear();
        foreach (var p in playlists)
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

    private void RefreshPlaylists()
    {
        ApplyPlaylists(_db.GetPlaylists());
    }

    public void RefreshAllLibraryData()
    {
        RefreshCounts();
        RefreshPlaylists();
        _ = RefreshTracksAsync();
        if (ActiveDestinationKind == NavDestinationKind.Statistics)
        {
            _ = RefreshStatisticsAsync();
        }
    }

    public async Task RefreshAllLibraryDataAsync(bool incremental = false)
    {
        var dest = ActiveDestinationKind;
        var smart = ActiveSmartPlaylist;
        var playlistId = ActivePlaylist?.Id;
        var libraryTab = ActiveLibraryTab;
        var artistName = ActiveArtistName;
        var albumName = ActiveAlbumName;
        var albumArtistHint = _activeAlbumArtistHint;
        var albumFilePath = _activeAlbumFilePath;
        var albumMbidRelease = _activeAlbumMbidRelease;
        var search = SearchQuery;
        var sortCol = SortColumn;
        var sortAsc = SortAscending;
        var limit = dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Tracks ? _libraryLimit : (int?)null;
        var preserveId = HeldNeverPlayedTrackIdOrNull;
        var preserveRandomMixId = HeldRandomMixTrackIdOrNull;

        var data = await Task.Run(() =>
        {
            var counts = _db.GetSmartCounts(preserveId);
            var playlists = _db.GetPlaylists();

            List<TrackItem>? tracks = null;
            AlbumTracksResult? albumResult = null;
            List<ArtistBrowseItem>? artists = null;
            List<AlbumBrowseItem>? albums = null;
            List<AlbumBrowseItem>? artistAlbums = null;
            LibraryQuerySummary? summary = null;

            if (dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Artists)
            {
                artists = _db.GetLibraryArtists(search);
            }
            else if (dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Albums)
            {
                albums = _db.GetLibraryAlbums(search);
            }
            else if (dest == NavDestinationKind.Artist && !string.IsNullOrWhiteSpace(artistName))
            {
                tracks = _db.GetArtistTracks(artistName, search, sortCol, sortAsc);
                artistAlbums = _db.GetLibraryAlbums(artistFilter: artistName);
            }
            else if (dest == NavDestinationKind.Album && !string.IsNullOrWhiteSpace(albumName))
            {
                albumResult = _db.GetAlbumTracks(
                    albumName,
                    string.IsNullOrWhiteSpace(albumArtistHint) ? null : albumArtistHint,
                    string.IsNullOrWhiteSpace(albumFilePath) ? null : albumFilePath,
                    string.IsNullOrWhiteSpace(albumMbidRelease) ? null : albumMbidRelease,
                    search,
                    sortCol,
                    sortAsc);
                tracks = albumResult.Tracks;
            }
            else if (dest == NavDestinationKind.UserPlaylist && playlistId.HasValue)
            {
                tracks = _db.GetPlaylistTracks(playlistId.Value, search, sortCol, sortAsc);
            }
            else
            {
                tracks = _db.GetTracks(dest == NavDestinationKind.SmartPlaylist ? smart : SmartPlaylistType.Library, search, sortCol, sortAsc, limit, preserveId, preserveRandomMixId);
                if (dest == NavDestinationKind.Library)
                {
                    summary = _db.GetLibraryQuerySummary(search);
                }
            }

            return (counts, playlists, tracks, albumResult, artists, albums, artistAlbums, summary);
        });

        if (_disposed) return;

        ApplyCounts(data.counts);
        ApplyPlaylists(data.playlists);
        if (ActiveDestinationKind == dest &&
            ActiveSmartPlaylist == smart &&
            ActivePlaylist?.Id == playlistId &&
            ActiveLibraryTab == libraryTab &&
            string.Equals(ActiveArtistName, artistName, StringComparison.Ordinal) &&
            string.Equals(ActiveAlbumName, albumName, StringComparison.Ordinal))
        {
            _activeHeaderCoverKey = null;
            IsLoadingLibraryContent = false;
            IsRefreshingLibraryContent = false;
            if (data.artists is not null)
            {
                ApplyLibraryArtists(data.artists);
            }
            else if (data.albums is not null)
            {
                ApplyLibraryAlbums(data.albums);
            }
            else if (data.tracks is not null)
            {
                if (data.summary is not null)
                {
                    _totalLibraryMatchingCount = data.summary.TotalCount;
                    _totalLibraryMatchingDuration = data.summary.TotalDurationSeconds;
                    _libraryMatchingFormats = data.summary.FormatsSummary;
                }
                if (data.artistAlbums is not null)
                {
                    ApplyArtistAlbums(data.artistAlbums);
                }
                if (data.albumResult is not null)
                {
                    ApplyResolvedAlbumMetadata(data.albumResult);
                }
                ApplyTracks(data.tracks, incremental: incremental);
            }
        }
        if (ActiveDestinationKind == NavDestinationKind.Statistics)
        {
            await RefreshStatisticsAsync();
        }
    }

    private async Task DrainBackgroundRefreshAsync()
    {
        if (_isRefreshingBackground || _disposed) return;
        _isRefreshingBackground = true;
        try
        {
            while (_pendingBackgroundRefresh && !_disposed)
            {
                _pendingBackgroundRefresh = false;
                var throttleMs = Tracks.Count < 50 ? 350 : 1500;
                var elapsed = Environment.TickCount64 - _lastBackgroundRefreshTick;
                if (elapsed < throttleMs)
                {
                    await Task.Delay((int)(throttleMs - elapsed));
                }

                if (_disposed) return;
                _lastBackgroundRefreshTick = Environment.TickCount64;

                var dest = ActiveDestinationKind;
                var smart = ActiveSmartPlaylist;
                var playlistId = ActivePlaylist?.Id;
                var libraryTab = ActiveLibraryTab;
                var artistName = ActiveArtistName;
                var albumName = ActiveAlbumName;
                var albumArtistHint = _activeAlbumArtistHint;
                var albumFilePath = _activeAlbumFilePath;
                var albumMbidRelease = _activeAlbumMbidRelease;
                var search = SearchQuery;
                var sortCol = SortColumn;
                var sortAsc = SortAscending;
                var isTracks = IsTracksView;
                var limit = dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Tracks ? _libraryLimit : (int?)null;
                var preserveId = HeldNeverPlayedTrackIdOrNull;
                var preserveRandomMixId = HeldRandomMixTrackIdOrNull;

                var data = await Task.Run(() =>
                {
                    var counts = _db.GetSmartCounts(preserveId);
                    List<TrackItem>? tracks = null;
                    AlbumTracksResult? albumResult = null;
                    List<ArtistBrowseItem>? artists = null;
                    List<AlbumBrowseItem>? albums = null;
                    List<AlbumBrowseItem>? artistAlbums = null;
                    LibraryQuerySummary? summary = null;

                    if (isTracks)
                    {
                        if (dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Artists)
                        {
                            artists = _db.GetLibraryArtists(search);
                        }
                        else if (dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Albums)
                        {
                            albums = _db.GetLibraryAlbums(search);
                        }
                        else if (dest == NavDestinationKind.Artist && !string.IsNullOrWhiteSpace(artistName))
                        {
                            tracks = _db.GetArtistTracks(artistName, search, sortCol, sortAsc);
                            artistAlbums = _db.GetLibraryAlbums(artistFilter: artistName);
                        }
                        else if (dest == NavDestinationKind.Album && !string.IsNullOrWhiteSpace(albumName))
                        {
                            albumResult = _db.GetAlbumTracks(
                                albumName,
                                string.IsNullOrWhiteSpace(albumArtistHint) ? null : albumArtistHint,
                                string.IsNullOrWhiteSpace(albumFilePath) ? null : albumFilePath,
                                string.IsNullOrWhiteSpace(albumMbidRelease) ? null : albumMbidRelease,
                                search,
                                sortCol,
                                sortAsc);
                            tracks = albumResult.Tracks;
                        }
                        else if (dest == NavDestinationKind.UserPlaylist && playlistId.HasValue)
                        {
                            tracks = _db.GetPlaylistTracks(playlistId.Value, search, sortCol, sortAsc);
                        }
                        else
                        {
                            tracks = _db.GetTracks(dest == NavDestinationKind.SmartPlaylist ? smart : SmartPlaylistType.Library, search, sortCol, sortAsc, limit, preserveId, preserveRandomMixId);
                            if (dest == NavDestinationKind.Library)
                            {
                                summary = _db.GetLibraryQuerySummary(search);
                            }
                        }
                    }

                    return (counts, tracks, albumResult, artists, albums, artistAlbums, summary);
                });

                if (_disposed) return;
                ApplyCounts(data.counts);
                if (IsTracksView &&
                    ActiveDestinationKind == dest &&
                    ActiveSmartPlaylist == smart &&
                    ActivePlaylist?.Id == playlistId &&
                    ActiveLibraryTab == libraryTab &&
                    string.Equals(ActiveArtistName, artistName, StringComparison.Ordinal) &&
                    string.Equals(ActiveAlbumName, albumName, StringComparison.Ordinal))
                {
                    _activeHeaderCoverKey = null;
                    IsLoadingLibraryContent = false;
                    IsRefreshingLibraryContent = false;
                    if (data.artists is not null)
                    {
                        ApplyLibraryArtists(data.artists);
                    }
                    else if (data.albums is not null)
                    {
                        ApplyLibraryAlbums(data.albums);
                    }
                    else if (data.tracks is not null)
                    {
                        if (data.summary is not null && dest == NavDestinationKind.Library)
                        {
                            _totalLibraryMatchingCount = data.summary.TotalCount;
                            _totalLibraryMatchingDuration = data.summary.TotalDurationSeconds;
                            _libraryMatchingFormats = data.summary.FormatsSummary;
                        }
                        if (data.artistAlbums is not null)
                        {
                            ApplyArtistAlbums(data.artistAlbums);
                        }
                        if (data.albumResult is not null)
                        {
                            ApplyResolvedAlbumMetadata(data.albumResult);
                        }
                        ApplyTracks(data.tracks, incremental: true);
                    }
                }
            }
        }
        finally
        {
            _isRefreshingBackground = false;
        }
    }

    public async Task RefreshTracksAsync(bool incremental = false)
    {
        var seq = Interlocked.Increment(ref _tracksLoadSeq);
        _tracksLoadCts?.Cancel();
        _tracksLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _tracksLoadCts = cts;
        var token = cts.Token;
        IsRefreshingLibraryContent = true;

        var dest = ActiveDestinationKind;
        var smart = ActiveSmartPlaylist;
        var playlistId = ActivePlaylist?.Id;
        var libraryTab = ActiveLibraryTab;
        var artistName = ActiveArtistName;
        var albumName = ActiveAlbumName;
        var albumArtistHint = _activeAlbumArtistHint;
        var albumFilePath = _activeAlbumFilePath;
        var albumMbidRelease = _activeAlbumMbidRelease;
        var search = SearchQuery;
        var sortCol = SortColumn;
        var sortAsc = SortAscending;
        var limit = dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Tracks ? _libraryLimit : (int?)null;
        var preserveId = HeldNeverPlayedTrackIdOrNull;
        var preserveRandomMixId = HeldRandomMixTrackIdOrNull;

        try
        {
            var data = await Task.Run(() =>
            {
                List<TrackItem>? rows = null;
                AlbumTracksResult? albumResult = null;
                List<ArtistBrowseItem>? artists = null;
                List<AlbumBrowseItem>? albums = null;
                List<AlbumBrowseItem>? artistAlbums = null;
                LibraryQuerySummary? summary = null;

                if (dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Artists)
                {
                    artists = _db.GetLibraryArtists(search);
                }
                else if (dest == NavDestinationKind.Library && libraryTab == LibraryBrowseTab.Albums)
                {
                    albums = _db.GetLibraryAlbums(search);
                }
                else if (dest == NavDestinationKind.Artist && !string.IsNullOrWhiteSpace(artistName))
                {
                    rows = _db.GetArtistTracks(artistName, search, sortCol, sortAsc);
                    artistAlbums = _db.GetLibraryAlbums(artistFilter: artistName);
                }
                else if (dest == NavDestinationKind.Album && !string.IsNullOrWhiteSpace(albumName))
                {
                    albumResult = _db.GetAlbumTracks(
                        albumName,
                        string.IsNullOrWhiteSpace(albumArtistHint) ? null : albumArtistHint,
                        string.IsNullOrWhiteSpace(albumFilePath) ? null : albumFilePath,
                        string.IsNullOrWhiteSpace(albumMbidRelease) ? null : albumMbidRelease,
                        search,
                        sortCol,
                        sortAsc);
                    rows = albumResult.Tracks;
                }
                else if (dest == NavDestinationKind.UserPlaylist && playlistId.HasValue)
                {
                    rows = _db.GetPlaylistTracks(playlistId.Value, search, sortCol, sortAsc);
                }
                else
                {
                    rows = _db.GetTracks(
                        dest == NavDestinationKind.SmartPlaylist ? smart : SmartPlaylistType.Library,
                        search,
                        sortCol,
                        sortAsc,
                        limit,
                        preserveId,
                        preserveRandomMixId);
                    if (dest == NavDestinationKind.Library)
                    {
                        summary = _db.GetLibraryQuerySummary(search);
                    }
                }

                return (rows, albumResult, artists, albums, artistAlbums, summary);
            }, token);

            if (token.IsCancellationRequested || _disposed || seq != Interlocked.Read(ref _tracksLoadSeq)) return;

            IsLoadingLibraryContent = false;
            IsRefreshingLibraryContent = false;

            if (data.artists is not null)
            {
                ApplyLibraryArtists(data.artists);
            }
            else if (data.albums is not null)
            {
                ApplyLibraryAlbums(data.albums);
            }
            else if (data.rows is not null)
            {
                if (data.summary is not null)
                {
                    _totalLibraryMatchingCount = data.summary.TotalCount;
                    _totalLibraryMatchingDuration = data.summary.TotalDurationSeconds;
                    _libraryMatchingFormats = data.summary.FormatsSummary;
                }
                if (data.artistAlbums is not null)
                {
                    ApplyArtistAlbums(data.artistAlbums);
                }
                if (data.albumResult is not null)
                {
                    ApplyResolvedAlbumMetadata(data.albumResult);
                }
                ApplyTracks(data.rows, incremental);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer navigation, search, or sort action
        }
        catch (Exception ex)
        {
            Program.LogStartupError("RefreshTracksAsync", ex);
            if (seq == Interlocked.Read(ref _tracksLoadSeq) && !_disposed)
            {
                ShowToast($"Could not load tracks: {ex.Message}", error: true);
            }
        }
        finally
        {
            if (seq == Interlocked.Read(ref _tracksLoadSeq) && !_disposed)
            {
                IsLoadingLibraryContent = false;
                IsRefreshingLibraryContent = false;
                NotifyContentVisibilityChanged();
            }
        }
    }

    private void BeginNavigationLoad(string loadingMessage)
    {
        Interlocked.Increment(ref _tracksLoadSeq);
        _tracksLoadCts?.Cancel();
        Tracks.Clear();
        ArtistAlbums.Clear();
        LibraryArtists.Clear();
        LibraryAlbums.Clear();
        _totalLibraryMatchingCount = 0;
        _totalLibraryMatchingDuration = 0;
        _libraryMatchingFormats = string.Empty;
        _activeHeaderCoverKey = null;
        HeaderCover1 = HeaderCover2 = HeaderCover3 = HeaderCover4 = null;
        HeaderCoverCount = 0;
        LoadingLibraryMessage = loadingMessage;
        IsLoadingLibraryContent = true;
        IsRefreshingLibraryContent = true;
        NotifyContentVisibilityChanged();
    }

    private void ApplyLibraryArtists(List<ArtistBrowseItem> rows)
    {
        foreach (var artist in rows)
        {
            artist.CoverArtLoader = _coverLoader;
        }
        LibraryArtists.ReplaceAll(rows);
        UpdateHeaderMeta();
        NotifyContentVisibilityChanged();
    }

    private void ApplyLibraryAlbums(List<AlbumBrowseItem> rows)
    {
        foreach (var album in rows)
        {
            album.CoverArtLoader = _coverLoader;
        }
        LibraryAlbums.ReplaceAll(rows);
        UpdateHeaderMeta();
        NotifyContentVisibilityChanged();
    }

    private void ApplyArtistAlbums(List<AlbumBrowseItem> rows)
    {
        foreach (var album in rows)
        {
            album.CoverArtLoader = _coverLoader;
        }
        ArtistAlbums.ReplaceAll(rows);
        OnPropertyChanged(nameof(HasArtistAlbums));
    }

    private void NotifyContentVisibilityChanged()
    {
        OnPropertyChanged(nameof(HasTracks));
        OnPropertyChanged(nameof(HasLibraryArtists));
        OnPropertyChanged(nameof(HasLibraryAlbums));
        OnPropertyChanged(nameof(HasArtistAlbums));
        OnPropertyChanged(nameof(HasCurrentTabContent));
        OnPropertyChanged(nameof(ShowLoadingState));
        OnPropertyChanged(nameof(ShowInlineToolbarSpinner));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowEmptyNoFolder));
        OnPropertyChanged(nameof(ShowEmptyNoMatches));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateSubtitle));
        OnPropertyChanged(nameof(ShowTracksPanel));
        OnPropertyChanged(nameof(ShowArtistsPanel));
        OnPropertyChanged(nameof(ShowAlbumsPanel));
        OnPropertyChanged(nameof(HasMoreLibraryTracks));
        OnPropertyChanged(nameof(LibraryFooterSummary));
        OnPropertyChanged(nameof(LoadMoreLibraryButtonLabel));
    }

    private void ApplyResolvedAlbumMetadata(AlbumTracksResult albumResult)
    {
        if (ActiveDestinationKind != NavDestinationKind.Album) return;

        if (!string.IsNullOrWhiteSpace(albumResult.DisplayArtist))
        {
            ActiveAlbumArtistName = albumResult.DisplayArtist;
            ActiveAlbumCanOpenArtist = albumResult.CanOpenArtist;
        }
        if (string.IsNullOrWhiteSpace(_activeAlbumFilePath) && !string.IsNullOrWhiteSpace(albumResult.SampleFilePath))
        {
            _activeAlbumFilePath = albumResult.SampleFilePath;
        }
        if (string.IsNullOrWhiteSpace(_activeAlbumMbidRelease) && !string.IsNullOrWhiteSpace(albumResult.SampleMbidRelease))
        {
            _activeAlbumMbidRelease = albumResult.SampleMbidRelease;
        }
    }

    private void ApplyTracks(List<TrackItem> rows, bool incremental)
    {
        bool inUserPlaylist = IsUserPlaylistView;
        bool canRemove = inUserPlaylist || ActiveDestinationKind == NavDestinationKind.SmartPlaylist;
        var prevSelectedId = SelectedTrack?.Id;

        if (incremental && Tracks.Count > 0 && rows.Count > 0)
        {
            var existingById = new Dictionary<long, TrackItem>(Tracks.Count);
            foreach (var existing in Tracks)
            {
                existingById[existing.Id] = existing;
            }

            var targetList = new List<TrackItem>(rows.Count);
            for (var rIdx = 0; rIdx < rows.Count; rIdx++)
            {
                var row = rows[rIdx];
                row.CoverArtLoader = _coverLoader;

                if (existingById.TryGetValue(row.Id, out var reused) &&
                    reused.NeedsEnrichment == row.NeedsEnrichment &&
                    reused.FileMtimeUtcTicks == row.FileMtimeUtcTicks &&
                    reused.FileSize == row.FileSize &&
                    reused.CoverArtByteLength == row.CoverArtByteLength)
                {
                    reused.IndexNumber = rIdx + 1;
                    reused.PlayCount = row.PlayCount;
                    reused.LastPlayedAt = row.LastPlayedAt;
                    reused.IsLiked = row.IsLiked;
                    reused.IsCurrent = CurrentTrack?.Id == reused.Id;
                    reused.IsCurrentlyPlaying = reused.IsCurrent && IsPlaying;
                    reused.IsInUserPlaylist = inUserPlaylist;
                    reused.CanRemoveFromCurrentList = canRemove;
                    reused.CanReorderTrack = canRemove && string.IsNullOrWhiteSpace(SearchQuery) && rows.Count > 1;
                    targetList.Add(reused);
                }
                else
                {
                    row.IndexNumber = rIdx + 1;
                    row.IsCurrent = CurrentTrack?.Id == row.Id;
                    row.IsCurrentlyPlaying = row.IsCurrent && IsPlaying;
                    row.IsInUserPlaylist = inUserPlaylist;
                    row.CanRemoveFromCurrentList = canRemove;
                    row.CanReorderTrack = canRemove && string.IsNullOrWhiteSpace(SearchQuery) && rows.Count > 1;
                    if (row.IsCurrent && CurrentTrack is not null)
                    {
                        CurrentTrack.MbidRecording ??= row.MbidRecording;
                        CurrentTrack.MbidRelease ??= row.MbidRelease;
                        CurrentTrack.MbidArtist ??= row.MbidArtist;
                        if (CurrentTrack.CoverArtByteLength != row.CoverArtByteLength && row.CoverArtByteLength > 0)
                        {
                            CurrentTrack.RefreshCover(row.CoverArtByteLength, _coverLoader);
                        }
                    }
                    targetList.Add(row);
                }
            }

            var targetIds = new HashSet<long>(targetList.Count);
            foreach (var t in targetList) targetIds.Add(t.Id);

            int diffCount = 0;
            foreach (var existing in Tracks)
            {
                if (!targetIds.Contains(existing.Id)) diffCount++;
            }
            if (diffCount <= 15)
            {
                int checkLen = Math.Min(Tracks.Count, targetList.Count);
                for (int i = 0; i < checkLen; i++)
                {
                    if (Tracks[i].Id != targetList[i].Id || !ReferenceEquals(Tracks[i], targetList[i]))
                    {
                        diffCount++;
                        if (diffCount > 15) break;
                    }
                }
                diffCount += Math.Abs(targetList.Count - Tracks.Count);
            }

            if (diffCount > 15)
            {
                Tracks.ReplaceAll(targetList);
            }
            else
            {
                for (var i = Tracks.Count - 1; i >= 0; i--)
                {
                    if (!targetIds.Contains(Tracks[i].Id))
                    {
                        Tracks.RemoveAt(i);
                    }
                }

                for (var i = 0; i < targetList.Count; i++)
                {
                    var target = targetList[i];
                    if (i < Tracks.Count && Tracks[i].Id == target.Id)
                    {
                        if (!ReferenceEquals(Tracks[i], target))
                        {
                            Tracks[i] = target;
                        }
                    }
                    else
                    {
                        var currentIdx = -1;
                        for (var j = i + 1; j < Tracks.Count; j++)
                        {
                            if (Tracks[j].Id == target.Id)
                            {
                                currentIdx = j;
                                break;
                            }
                        }
                        if (currentIdx >= 0)
                        {
                            Tracks.Move(currentIdx, i);
                            if (!ReferenceEquals(Tracks[i], target))
                            {
                                Tracks[i] = target;
                            }
                        }
                        else
                        {
                            Tracks.Insert(i, target);
                        }
                    }
                }
            }
        }
        else
        {
            int idx = 1;
            foreach (var t in rows)
            {
                t.CoverArtLoader = _coverLoader;
                t.IndexNumber = idx++;
                t.IsCurrent = CurrentTrack?.Id == t.Id;
                t.IsCurrentlyPlaying = t.IsCurrent && IsPlaying;
                t.IsInUserPlaylist = inUserPlaylist;
                t.CanRemoveFromCurrentList = canRemove;
                t.CanReorderTrack = canRemove && string.IsNullOrWhiteSpace(SearchQuery) && rows.Count > 1;
            }
            Tracks.ReplaceAll(rows);
        }

        if (prevSelectedId.HasValue && SelectedTrack?.Id != prevSelectedId.Value)
        {
            SelectedTrack = Tracks.FirstOrDefault(t => t.Id == prevSelectedId.Value);
        }

        UpdateHeaderMeta();
        NotifyContentVisibilityChanged();
    }

    private void UpdateHeaderMeta()
    {
        if (ActiveDestinationKind == NavDestinationKind.Artist)
        {
            HeaderKicker = "Artist";
            HeaderTitle = string.IsNullOrWhiteSpace(ActiveArtistName) ? "Unknown Artist" : ActiveArtistName;
            HeaderDescription = string.Empty;
            HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush($"artist-{ActiveArtistName}");
        }
        else if (ActiveDestinationKind == NavDestinationKind.Album)
        {
            HeaderKicker = "Album";
            HeaderTitle = string.IsNullOrWhiteSpace(ActiveAlbumName) ? "Unknown Album" : ActiveAlbumName;
            HeaderDescription = string.Empty;
            HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush($"{ActiveAlbumArtistName}-{ActiveAlbumName}");
        }
        else if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
        {
            switch (ActiveSmartPlaylist)
            {
                case SmartPlaylistType.NeverPlayed:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Never Played";
                    HeaderDescription = "A random selection of 20 unplayed tracks — finished tracks are replaced with new ones automatically.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-never-played");
                    break;
                case SmartPlaylistType.NewestTracks:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Newest Tracks";
                    HeaderDescription = "Up to 20 of the most recently added tracks in your library ordered newest-first.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-newest-tracks");
                    break;
                case SmartPlaylistType.ForgottenTracks:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Forgotten Tracks";
                    HeaderDescription = "Up to 20 previously played tracks ordered by longest time since your last listen — listened tracks are replaced with new ones automatically.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-forgotten-tracks");
                    break;
                case SmartPlaylistType.RecentlyPlayed:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Recently Played";
                    HeaderDescription = "Up to 20 of your most recently played tracks ordered newest-first from the local database.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-recently-played");
                    break;
                case SmartPlaylistType.LovedTracks:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Loved Tracks";
                    HeaderDescription = "Tracks marked as loved across your library and synced with scrobbler feedback.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-loved-tracks");
                    break;
                case SmartPlaylistType.RandomMix:
                    HeaderKicker = "Smart Playlist · Live Query";
                    HeaderTitle = "Random Mix";
                    HeaderDescription = "A random selection of 20 tracks from your library — finished tracks are replaced with new ones automatically.";
                    HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("smart-random-mix");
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
            HeaderTitle = ActiveLibraryTab switch
            {
                LibraryBrowseTab.Artists => "Artists",
                LibraryBrowseTab.Albums => "Albums",
                _ => "All Tracks"
            };
            HeaderDescription = string.Empty;
            HeaderSeedBrush = FormatHelpers.GetSeedGradientBrush("krate-library-root");
        }

        // Compute header cover collage asynchronously (Library always displays Crate icon)
        if (ActiveDestinationKind == NavDestinationKind.Library)
        {
            _activeHeaderCoverKey = null;
            HeaderCover1 = HeaderCover2 = HeaderCover3 = HeaderCover4 = null;
            HeaderCoverCount = 0;
        }
        else
        {
            var dest = ActiveDestinationKind;
            var smart = ActiveSmartPlaylist;
            var playlistId = ActivePlaylist?.Id;
            var search = SearchQuery;
            var preserveId = HeldNeverPlayedTrackIdOrNull;
            var preserveRandomMixId = HeldRandomMixTrackIdOrNull;
            var artistArg = dest == NavDestinationKind.Artist ? ActiveArtistName : _activeAlbumArtistHint;
            var albumArg = dest == NavDestinationKind.Album ? ActiveAlbumName : null;
            var albumFileArg = dest == NavDestinationKind.Album ? _activeAlbumFilePath : null;
            var albumMbidArg = dest == NavDestinationKind.Album ? _activeAlbumMbidRelease : null;
            var coverKey = $"{dest}|{smart}|{playlistId}|{artistArg}|{albumArg}|{albumFileArg}|{albumMbidArg}|{search}";

            if (!string.Equals(_activeHeaderCoverKey, coverKey, StringComparison.Ordinal))
            {
                _activeHeaderCoverKey = coverKey;
                var version = ++_headerCoverVersion;
                _ = Task.Run(() =>
                {
                    var rawCovers = _db.GetPlaylistHeaderCovers(
                        dest, smart, playlistId, search, preserveId, preserveRandomMixId, artistArg, albumArg, albumFileArg, albumMbidArg);
                    var decoded = new List<Bitmap>(4);
                    foreach (var bytes in rawCovers)
                    {
                        var bmp = FormatHelpers.DecodeBitmap(bytes, 240);
                        if (bmp is not null) decoded.Add(bmp);
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_disposed || version != _headerCoverVersion) return;
                        HeaderCoverCount = decoded.Count;
                        HeaderCover1 = decoded.ElementAtOrDefault(0);
                        HeaderCover2 = decoded.ElementAtOrDefault(1);
                        HeaderCover3 = decoded.ElementAtOrDefault(2);
                        HeaderCover4 = decoded.ElementAtOrDefault(3);
                        OnPropertyChanged(nameof(ShowCrateHeader));
                        OnPropertyChanged(nameof(IsOneCover));
                        OnPropertyChanged(nameof(IsTwoCovers));
                        OnPropertyChanged(nameof(IsThreeCovers));
                        OnPropertyChanged(nameof(IsFourCovers));
                    });
                });
            }
        }

        // Unboxed metadata strip (Library / Artist / Album views)
        var folderLabel = HasIndexedDirectory ? $"Folder: {Path.GetFileName(IndexedDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}" : "No folder indexed";
        if (HasIndexedDirectory && string.IsNullOrWhiteSpace(Path.GetFileName(IndexedDirectory.TrimEnd(Path.DirectorySeparatorChar))))
        {
            folderLabel = $"Folder: {IndexedDirectory}";
        }

        if (ShowLoadingState)
        {
            LibraryMetadataSummary = LoadingLibraryMessage;
        }
        else if (ActiveDestinationKind == NavDestinationKind.Library && ActiveLibraryTab == LibraryBrowseTab.Artists)
        {
            var artistWord = LibraryArtists.Count == 1 ? "artist" : "artists";
            LibraryMetadataSummary = $"{folderLabel}  ·  {LibraryArtists.Count:N0} {artistWord}";
        }
        else if (ActiveDestinationKind == NavDestinationKind.Library && ActiveLibraryTab == LibraryBrowseTab.Albums)
        {
            var albumWord = LibraryAlbums.Count == 1 ? "album" : "albums";
            LibraryMetadataSummary = $"{folderLabel}  ·  {LibraryAlbums.Count:N0} {albumWord}";
        }
        else if (ActiveDestinationKind == NavDestinationKind.Artist)
        {
            var albumCount = ArtistAlbums.Count;
            var albumWord = albumCount == 1 ? "album" : "albums";
            var trackWord = Tracks.Count == 1 ? "track" : "tracks";
            var totalDur = Tracks.Sum(t => t.DurationSeconds);
            var totalPlays = Tracks.Sum(t => t.PlayCount);
            var formatsSummary = string.Join(" / ", Tracks.Select(t => t.Format).Distinct().Select(f => f.ToString()));
            var artistParts = new List<string>
            {
                $"{albumCount:N0} {albumWord}",
                $"{Tracks.Count:N0} {trackWord}",
                FormatHelpers.FormatTotalDuration(totalDur)
            };
            if (totalPlays > 0) artistParts.Add($"{totalPlays:N0} {(totalPlays == 1 ? "play" : "plays")}");
            if (!string.IsNullOrWhiteSpace(formatsSummary)) artistParts.Add(formatsSummary);
            LibraryMetadataSummary = string.Join("  ·  ", artistParts);
        }
        else if (ActiveDestinationKind == NavDestinationKind.Album)
        {
            var trackWord = Tracks.Count == 1 ? "track" : "tracks";
            var totalDur = Tracks.Sum(t => t.DurationSeconds);
            var totalPlays = Tracks.Sum(t => t.PlayCount);
            var formatsSummary = string.Join(" / ", Tracks.Select(t => t.Format).Distinct().Select(f => f.ToString()));
            var albumParts = new List<string>
            {
                $"{Tracks.Count:N0} {trackWord}",
                FormatHelpers.FormatTotalDuration(totalDur)
            };
            if (totalPlays > 0) albumParts.Add($"{totalPlays:N0} {(totalPlays == 1 ? "play" : "plays")}");
            if (!string.IsNullOrWhiteSpace(formatsSummary)) albumParts.Add(formatsSummary);
            LibraryMetadataSummary = string.Join("  ·  ", albumParts);
        }
        else
        {
            var totalCount = ActiveDestinationKind == NavDestinationKind.Library ? _totalLibraryMatchingCount : Tracks.Count;
            var totalDur = ActiveDestinationKind == NavDestinationKind.Library ? _totalLibraryMatchingDuration : Tracks.Sum(t => t.DurationSeconds);
            var trackWord = totalCount == 1 ? "track" : "tracks";
            var countLabel = ActiveDestinationKind == NavDestinationKind.Library && Tracks.Count < totalCount
                ? $"{totalCount:N0} {trackWord} (showing {Tracks.Count:N0}), {FormatHelpers.FormatTotalDuration(totalDur)}"
                : $"{totalCount:N0} {trackWord}, {FormatHelpers.FormatTotalDuration(totalDur)}";
            var formatsSummary = ActiveDestinationKind == NavDestinationKind.Library
                ? _libraryMatchingFormats
                : string.Join(" / ", Tracks.Select(t => t.Format).Distinct().Select(f => f.ToString()));
            var parts = new List<string>
            {
                folderLabel,
                countLabel
            };
            if (!string.IsNullOrWhiteSpace(formatsSummary)) parts.Add(formatsSummary);
            if (DateTimeOffset.TryParse(LastIndexedAtRaw, out var syncedAt))
            {
                parts.Add($"Synced {FormatHelpers.FormatLastPlayed(syncedAt)}");
            }
            LibraryMetadataSummary = string.Join("  ·  ", parts);
        }

        OnPropertyChanged(nameof(HasHeaderDescription));
        OnPropertyChanged(nameof(ShowLibraryMetadata));
        OnPropertyChanged(nameof(ShowAlbumArtistLink));
        OnPropertyChanged(nameof(IsAlbumArtistClickable));
        OnPropertyChanged(nameof(IsAlbumArtistPlain));
        OnPropertyChanged(nameof(ShowCrateHeader));
        OnPropertyChanged(nameof(IsOneCover));
        OnPropertyChanged(nameof(IsTwoCovers));
        OnPropertyChanged(nameof(IsThreeCovers));
        OnPropertyChanged(nameof(IsFourCovers));
    }

    private async Task RefreshStatisticsAsync()
    {
        var seq = Interlocked.Increment(ref _statsLoadSeq);
        _statsLoadCts?.Cancel();
        _statsLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _statsLoadCts = cts;
        var token = cts.Token;
        var period = SelectedStatsPeriod;
        IsLoadingStats = true;

        try
        {
            var stats = await Task.Run(() =>
            {
                var summary = _db.GetStatistics(period);
                foreach (var al in summary.TopAlbums)
                {
                    if (token.IsCancellationRequested) break;
                    al.PredecodeCover();
                }
                return summary;
            }, token);

            if (token.IsCancellationRequested || _disposed || seq != Interlocked.Read(ref _statsLoadSeq)) return;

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
            foreach (var t in stats.TopTracks)
            {
                t.CoverArtLoader = _coverLoader;
                TopTracks.Add(t);
            }

            OnPropertyChanged(nameof(StatsPeriodLabel));
            OnPropertyChanged(nameof(StatsTracksCaption));
            OnPropertyChanged(nameof(HasTopArtists));
            OnPropertyChanged(nameof(NoTopArtists));
            OnPropertyChanged(nameof(HasTopAlbums));
            OnPropertyChanged(nameof(NoTopAlbums));
            OnPropertyChanged(nameof(HasTopTracks));
            OnPropertyChanged(nameof(NoTopTracks));
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer period or view selection
        }
        finally
        {
            if (seq == Interlocked.Read(ref _statsLoadSeq) && !_disposed)
            {
                IsLoadingStats = false;
            }
        }
    }

    private void NotifyNavChanged()
    {
        foreach (var p in Playlists)
        {
            p.IsActive = ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist?.Id == p.Id;
        }
        OnPropertyChanged(nameof(IsLibraryRoot));
        OnPropertyChanged(nameof(IsArtistView));
        OnPropertyChanged(nameof(IsAlbumView));
        OnPropertyChanged(nameof(IsArtistOrAlbumView));
        OnPropertyChanged(nameof(IsLibraryNavActive));
        OnPropertyChanged(nameof(IsNeverPlayedActive));
        OnPropertyChanged(nameof(IsNewestTracksActive));
        OnPropertyChanged(nameof(IsForgottenActive));
        OnPropertyChanged(nameof(IsRecentlyPlayedActive));
        OnPropertyChanged(nameof(IsLovedActive));
        OnPropertyChanged(nameof(IsRandomMixActive));
        OnPropertyChanged(nameof(IsStatsView));
        OnPropertyChanged(nameof(IsSettingsView));
        OnPropertyChanged(nameof(IsTracksView));
        OnPropertyChanged(nameof(IsUserPlaylistView));
        OnPropertyChanged(nameof(IsNotUserPlaylistView));
        OnPropertyChanged(nameof(ShowLibraryTabBar));
        OnPropertyChanged(nameof(IsLibraryTracksTab));
        OnPropertyChanged(nameof(IsLibraryArtistsTab));
        OnPropertyChanged(nameof(IsLibraryAlbumsTab));
        OnPropertyChanged(nameof(ShowArtistsGrid));
        OnPropertyChanged(nameof(ShowAlbumsGrid));
        OnPropertyChanged(nameof(ShowTrackTable));
        OnPropertyChanged(nameof(ShowTracksPanel));
        OnPropertyChanged(nameof(ShowArtistsPanel));
        OnPropertyChanged(nameof(ShowAlbumsPanel));
        OnPropertyChanged(nameof(ShowPlayShuffleButtons));
        OnPropertyChanged(nameof(HasArtistAlbums));
        OnPropertyChanged(nameof(HasCurrentTabContent));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowEmptyNoFolder));
        OnPropertyChanged(nameof(ShowEmptyNoMatches));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateSubtitle));
        OnPropertyChanged(nameof(ShowLibraryFooter));
        OnPropertyChanged(nameof(ShowLibraryMetadata));
        OnPropertyChanged(nameof(ShowAlbumArtistLink));
        OnPropertyChanged(nameof(IsAlbumArtistClickable));
        OnPropertyChanged(nameof(IsAlbumArtistPlain));
        OnPropertyChanged(nameof(BackButtonLabel));
        OnPropertyChanged(nameof(SearchWatermark));
        OnPropertyChanged(nameof(HasMoreLibraryTracks));
        OnPropertyChanged(nameof(LibraryFooterSummary));
        OnPropertyChanged(nameof(ShowCrateHeader));
        OnPropertyChanged(nameof(IsOneCover));
        OnPropertyChanged(nameof(IsTwoCovers));
        OnPropertyChanged(nameof(IsThreeCovers));
        OnPropertyChanged(nameof(IsFourCovers));
    }

    private void NotifySortLabelsChanged()
    {
        OnPropertyChanged(nameof(TitleSortLabel));
        OnPropertyChanged(nameof(ArtistSortLabel));
        OnPropertyChanged(nameof(AlbumSortLabel));
        OnPropertyChanged(nameof(FormatSortLabel));
        OnPropertyChanged(nameof(PlaysSortLabel));
        OnPropertyChanged(nameof(LastPlayedSortLabel));
    }

    private void SetSearchQueryWithoutRefresh(string value)
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = null;
        if (!string.Equals(SearchQuery, value, StringComparison.Ordinal))
        {
            _suppressSearchRefresh = true;
            try
            {
                SearchQuery = value;
            }
            finally
            {
                _suppressSearchRefresh = false;
            }
        }
    }

    private void ClearSearchWithoutRefresh() => SetSearchQueryWithoutRefresh(string.Empty);

    private void PushNavHistory()
    {
        _navBackStack.Push(new NavHistoryEntry(
            ActiveDestinationKind,
            ActiveSmartPlaylist,
            ActivePlaylist,
            ActiveLibraryTab,
            ActiveArtistName,
            ActiveAlbumName,
            ActiveAlbumArtistName,
            _activeAlbumArtistHint,
            _activeAlbumFilePath,
            _activeAlbumMbidRelease,
            ActiveAlbumCanOpenArtist,
            SearchQuery,
            SortColumn,
            SortAscending));
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateSubtitle));
        if (_suppressSearchRefresh) return;
        _libraryLimit = LibraryPageSize;
        _ = DebouncedSearchRefreshAsync();
    }

    private async Task DebouncedSearchRefreshAsync()
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;
        var token = cts.Token;

        try
        {
            await Task.Delay(150, token);
            if (!token.IsCancellationRequested && !_disposed)
            {
                await RefreshTracksAsync(incremental: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke
        }
    }
    partial void OnIndexedDirectoryChanged(string value)
    {
        OnPropertyChanged(nameof(HasIndexedDirectory));
        OnPropertyChanged(nameof(IndexedDirectoryDisplay));
        OnPropertyChanged(nameof(ShowEmptyNoFolder));
        OnPropertyChanged(nameof(ShowEmptyNoMatches));
    }
    partial void OnIsScanningChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyNoMatches));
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
        OnPropertyChanged(nameof(CanTogglePlayPause));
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
        var switchingView = !IsLibraryRoot;
        _navBackStack.Clear();
        _libraryLimit = LibraryPageSize;
        ActiveDestinationKind = NavDestinationKind.Library;
        ActiveSmartPlaylist = SmartPlaylistType.Library;
        ActivePlaylist = null;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifySortLabelsChanged();
        NotifyNavChanged();
        if (switchingView)
        {
            BeginNavigationLoad("Loading library...");
        }
        UpdateHeaderMeta();
        _ = RefreshTracksAsync();
    }

    [RelayCommand]
    public void SelectLibraryTab(LibraryBrowseTab tab)
    {
        if (ActiveDestinationKind != NavDestinationKind.Library || ActiveLibraryTab != tab)
        {
            ActiveDestinationKind = NavDestinationKind.Library;
            ActiveLibraryTab = tab;
            _libraryLimit = LibraryPageSize;
            SortColumn = SortColumn.Default;
            SortAscending = true;
            NotifySortLabelsChanged();
            NotifyNavChanged();
            var label = tab switch
            {
                LibraryBrowseTab.Artists => "Loading artists...",
                LibraryBrowseTab.Albums => "Loading albums...",
                _ => "Loading tracks..."
            };
            BeginNavigationLoad(label);
            UpdateHeaderMeta();
            _ = RefreshTracksAsync();
        }
    }

    [RelayCommand]
    public void OpenArtist(string? artistName)
    {
        var artist = artistName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(artist)) return;
        if (ActiveDestinationKind == NavDestinationKind.Artist &&
            string.Equals(ActiveArtistName, artist, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        PushNavHistory();
        ClearSearchWithoutRefresh();
        _libraryLimit = LibraryPageSize;
        ActiveDestinationKind = NavDestinationKind.Artist;
        ActivePlaylist = null;
        ActiveArtistName = artist;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifySortLabelsChanged();
        NotifyNavChanged();
        BeginNavigationLoad($"Loading {artist}...");
        UpdateHeaderMeta();
        _ = RefreshTracksAsync();
    }

    public void OpenAlbum(
        string? albumName,
        string? artistHint = null,
        string? filePathHint = null,
        string? mbidReleaseHint = null,
        string? presetDisplayArtist = null,
        bool? canOpenArtistHint = null)
    {
        var album = albumName?.Trim() ?? string.Empty;
        var artist = artistHint?.Trim() ?? string.Empty;
        var filePath = filePathHint?.Trim() ?? string.Empty;
        var mbidRelease = mbidReleaseHint?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(album)) return;

        if (ActiveDestinationKind == NavDestinationKind.Album &&
            string.Equals(ActiveAlbumName, album, StringComparison.OrdinalIgnoreCase))
        {
            var sameMbid = !string.IsNullOrEmpty(mbidRelease) &&
                           string.Equals(_activeAlbumMbidRelease, mbidRelease, StringComparison.OrdinalIgnoreCase);
            var samePath = !string.IsNullOrEmpty(filePath) &&
                           string.Equals(_activeAlbumFilePath, filePath, StringComparison.OrdinalIgnoreCase);
            var sameArtist = string.Equals(ActiveAlbumArtistName, artist, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(_activeAlbumArtistHint, artist, StringComparison.OrdinalIgnoreCase);
            if (sameMbid || samePath || (string.IsNullOrEmpty(mbidRelease) && string.IsNullOrEmpty(filePath) && sameArtist))
            {
                return;
            }
        }

        PushNavHistory();
        ClearSearchWithoutRefresh();
        _libraryLimit = LibraryPageSize;
        ActiveDestinationKind = NavDestinationKind.Album;
        ActivePlaylist = null;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = album;
        _activeAlbumArtistHint = artist;
        _activeAlbumFilePath = filePath;
        _activeAlbumMbidRelease = mbidRelease;
        ActiveAlbumArtistName = presetDisplayArtist?.Trim() ?? string.Empty;
        ActiveAlbumCanOpenArtist = canOpenArtistHint ?? true;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifySortLabelsChanged();
        NotifyNavChanged();
        BeginNavigationLoad($"Loading {album}...");
        UpdateHeaderMeta();
        _ = RefreshTracksAsync();
    }

    [RelayCommand]
    public void OpenAlbumItem(AlbumBrowseItem? item)
    {
        if (item is null) return;
        OpenAlbum(
            item.Album,
            item.Artist,
            item.SampleFilePath,
            item.MbidRelease,
            presetDisplayArtist: item.Artist,
            canOpenArtistHint: item.CanOpenArtist);
    }

    [RelayCommand]
    public void OpenAlbumStat(AlbumStatItem? item)
    {
        if (item is null) return;
        OpenAlbum(
            item.Album,
            item.Artist,
            item.SampleFilePath,
            item.MbidRelease,
            presetDisplayArtist: item.Artist,
            canOpenArtistHint: item.CanOpenArtist);
    }

    [RelayCommand]
    public void OpenTrackArtist(TrackItem? track)
    {
        if (track is null) return;
        OpenArtist(track.Artist);
    }

    [RelayCommand]
    public void OpenTrackAlbum(TrackItem? track)
    {
        if (track is null) return;
        OpenAlbum(track.Album, track.Artist, track.FilePath, track.MbidRelease);
    }

    [RelayCommand]
    public void OpenCurrentTrackAlbum()
    {
        if (CurrentTrack is null) return;
        OpenAlbum(CurrentTrack.Album, CurrentTrack.Artist, CurrentTrack.FilePath, CurrentTrack.MbidRelease);
    }

    [RelayCommand]
    public void GoBack()
    {
        if (_navBackStack.Count == 0)
        {
            SelectLibrary();
            return;
        }

        var prev = _navBackStack.Pop();
        SetSearchQueryWithoutRefresh(prev.SearchQuery);

        _libraryLimit = LibraryPageSize;
        ActiveDestinationKind = prev.DestinationKind;
        ActiveSmartPlaylist = prev.SmartPlaylist;
        if (prev.DestinationKind == NavDestinationKind.UserPlaylist)
        {
            var matchedPlaylist = prev.Playlist is not null
                ? Playlists.FirstOrDefault(p => p.Id == prev.Playlist.Id)
                : null;
            if (matchedPlaylist is null)
            {
                SelectLibrary();
                return;
            }
            ActivePlaylist = matchedPlaylist;
        }
        else
        {
            ActivePlaylist = null;
        }
        ActiveLibraryTab = prev.LibraryTab;
        ActiveArtistName = prev.ArtistName;
        ActiveAlbumName = prev.AlbumName;
        ActiveAlbumArtistName = prev.AlbumArtistName;
        _activeAlbumArtistHint = prev.AlbumArtistHint;
        _activeAlbumFilePath = prev.AlbumFilePath;
        _activeAlbumMbidRelease = prev.AlbumMbidRelease;
        ActiveAlbumCanOpenArtist = prev.AlbumCanOpenArtist;
        SortColumn = prev.SortColumn;
        SortAscending = prev.SortAscending;
        NotifySortLabelsChanged();
        NotifyNavChanged();

        if (ActiveDestinationKind == NavDestinationKind.Statistics)
        {
            Interlocked.Increment(ref _tracksLoadSeq);
            _tracksLoadCts?.Cancel();
            IsLoadingLibraryContent = false;
            IsRefreshingLibraryContent = false;
            _ = RefreshStatisticsAsync();
        }
        else if (ActiveDestinationKind == NavDestinationKind.Settings)
        {
            Interlocked.Increment(ref _tracksLoadSeq);
            _tracksLoadCts?.Cancel();
            IsLoadingLibraryContent = false;
            IsRefreshingLibraryContent = false;
            ConfirmClearLibrary = false;
            RefreshScrobbleQueue();
        }
        else
        {
            var label = ActiveDestinationKind switch
            {
                NavDestinationKind.Artist => $"Loading {ActiveArtistName}...",
                NavDestinationKind.Album => $"Loading {ActiveAlbumName}...",
                NavDestinationKind.Library when ActiveLibraryTab == LibraryBrowseTab.Artists => "Loading artists...",
                NavDestinationKind.Library when ActiveLibraryTab == LibraryBrowseTab.Albums => "Loading albums...",
                _ => "Loading tracks..."
            };
            BeginNavigationLoad(label);
            UpdateHeaderMeta();
            _ = RefreshTracksAsync();
        }
    }

    [RelayCommand]
    public void SelectSmartPlaylist(SmartPlaylistType kind)
    {
        var switchingView = ActiveDestinationKind != NavDestinationKind.SmartPlaylist || ActiveSmartPlaylist != kind;
        _navBackStack.Clear();
        _libraryLimit = LibraryPageSize;
        ActiveDestinationKind = NavDestinationKind.SmartPlaylist;
        ActiveSmartPlaylist = kind;
        ActivePlaylist = null;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifySortLabelsChanged();
        NotifyNavChanged();
        if (switchingView)
        {
            BeginNavigationLoad("Loading playlist...");
        }
        UpdateHeaderMeta();
        _ = RefreshTracksAsync();
    }

    [RelayCommand]
    public void SelectPlaylist(PlaylistItem playlist)
    {
        var switchingView = ActiveDestinationKind != NavDestinationKind.UserPlaylist || ActivePlaylist?.Id != playlist.Id;
        _navBackStack.Clear();
        _libraryLimit = LibraryPageSize;
        ActiveDestinationKind = NavDestinationKind.UserPlaylist;
        ActivePlaylist = playlist;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        SortColumn = SortColumn.Default;
        SortAscending = true;
        NotifySortLabelsChanged();
        NotifyNavChanged();
        if (switchingView)
        {
            BeginNavigationLoad($"Loading {playlist.Name}...");
        }
        UpdateHeaderMeta();
        _ = RefreshTracksAsync();
    }

    [RelayCommand]
    public async Task LoadMoreLibraryTracksAsync()
    {
        if (ActiveDestinationKind != NavDestinationKind.Library || ActiveLibraryTab != LibraryBrowseTab.Tracks) return;
        _libraryLimit += LibraryPageSize;
        await RefreshTracksAsync();
    }

    [RelayCommand]
    public void SelectStats()
    {
        _navBackStack.Clear();
        Interlocked.Increment(ref _tracksLoadSeq);
        _tracksLoadCts?.Cancel();
        IsLoadingLibraryContent = false;
        IsRefreshingLibraryContent = false;
        ActiveDestinationKind = NavDestinationKind.Statistics;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        ArtistAlbums.Clear();
        NotifyNavChanged();
        _ = RefreshStatisticsAsync();
    }

    [RelayCommand]
    public void SelectSettings()
    {
        _navBackStack.Clear();
        Interlocked.Increment(ref _tracksLoadSeq);
        _tracksLoadCts?.Cancel();
        IsLoadingLibraryContent = false;
        IsRefreshingLibraryContent = false;
        ActiveDestinationKind = NavDestinationKind.Settings;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        ArtistAlbums.Clear();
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
    public void RequestDeletePlaylist(PlaylistItem playlist) => PendingDeletePlaylist = playlist;

    [RelayCommand]
    public void CancelDeletePlaylist() => PendingDeletePlaylist = null;

    [RelayCommand]
    public void ConfirmDeletePlaylist()
    {
        var playlist = PendingDeletePlaylist;
        PendingDeletePlaylist = null;
        if (playlist is null) return;
        DeletePlaylist(playlist);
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
            _ = RefreshTracksAsync();
        }
        ShowToast("Added track to playlist.", success: true);
    }

    [RelayCommand]
    public void AddToQueue(TrackItem track)
    {
        track.CoverArtLoader ??= _coverLoader;
        if (CurrentTrack is not null)
        {
            var currentIdx = _playQueue.FindIndex(t => t.Id == CurrentTrack.Id);
            if (currentIdx >= 0)
            {
                _playQueue.Insert(currentIdx + 1, track);
            }
            else
            {
                _playQueue.Insert(0, track);
                _playQueue.Insert(0, CurrentTrack);
            }
        }
        else
        {
            _playQueue.Insert(0, track);
        }
        RefreshUpNext();
        ShowToast($"Added \"{track.Title}\" to top of queue.", success: true);
    }

    [RelayCommand]
    public void OpenTrackDirectory(TrackItem? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
        {
            ShowToast("Track file path is unavailable.", error: true);
            return;
        }

        var fullPath = track.FilePath.Trim();
        var dirPath = Path.GetDirectoryName(fullPath);
        var fileExists = File.Exists(fullPath);
        var dirExists = !string.IsNullOrWhiteSpace(dirPath) && Directory.Exists(dirPath);

        if (!fileExists && !dirExists)
        {
            ShowToast("Containing folder could not be found on disk.", error: true);
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (fileExists)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
                    {
                        UseShellExecute = false
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dirPath!,
                        UseShellExecute = true
                    });
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open")
                {
                    UseShellExecute = false
                };
                if (fileExists)
                {
                    psi.ArgumentList.Add("-R");
                    psi.ArgumentList.Add(fullPath);
                }
                else
                {
                    psi.ArgumentList.Add(dirPath!);
                }
                Process.Start(psi);
            }
            else
            {
                var targetDir = dirExists ? dirPath! : Path.GetPathRoot(fullPath);
                if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
                {
                    ShowToast("Containing folder could not be found on disk.", error: true);
                    return;
                }
                var psi = new ProcessStartInfo("xdg-open")
                {
                    UseShellExecute = false
                };
                psi.ArgumentList.Add(targetDir);
                Process.Start(psi);
            }
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open file browser: {ex.Message}", error: true);
        }
    }

    public void ReorderQueue(int fromUpNextIndex, int toUpNextIndex)
    {
        if (fromUpNextIndex == toUpNextIndex) return;
        var currentIdx = CurrentTrack is not null ? _playQueue.FindIndex(t => t.Id == CurrentTrack.Id) : -1;
        var baseIdx = currentIdx >= 0 ? currentIdx + 1 : 0;
        var fromIdx = baseIdx + fromUpNextIndex;
        var toIdx = baseIdx + toUpNextIndex;
        if (fromIdx < baseIdx || toIdx < baseIdx || fromIdx >= _playQueue.Count || toIdx >= _playQueue.Count)
        {
            return;
        }
        var item = _playQueue[fromIdx];
        _playQueue.RemoveAt(fromIdx);
        _playQueue.Insert(toIdx, item);
        RefreshUpNext();
    }

    public void ReorderPlaylists(int fromIndex, int toIndex)
    {
        if (fromIndex == toIndex || fromIndex < 0 || toIndex < 0 || fromIndex >= Playlists.Count || toIndex >= Playlists.Count)
        {
            return;
        }
        Playlists.Move(fromIndex, toIndex);
        var ids = Playlists.Select(p => p.Id).ToList();
        _db.ReorderPlaylists(ids);
    }

    public void ReorderPlaylistTracks(int fromIndex, int toIndex) => ReorderCurrentViewTracks(fromIndex, toIndex);

    public void ReorderCurrentViewTracks(int fromIndex, int toIndex)
    {
        var isUser = IsUserPlaylistView && ActivePlaylist is not null;
        var isSmart = ActiveDestinationKind == NavDestinationKind.SmartPlaylist;
        if (!isUser && !isSmart) return;
        if (!string.IsNullOrWhiteSpace(SearchQuery)) return;
        if (fromIndex == toIndex || fromIndex < 0 || toIndex < 0 || fromIndex >= Tracks.Count || toIndex >= Tracks.Count)
        {
            return;
        }
        Tracks.Move(fromIndex, toIndex);
        for (var i = 0; i < Tracks.Count; i++)
        {
            Tracks[i].IndexNumber = i + 1;
        }
        if (SortColumn != SortColumn.Default)
        {
            SortColumn = SortColumn.Default;
            SortAscending = true;
            OnPropertyChanged(nameof(TitleSortLabel));
            OnPropertyChanged(nameof(ArtistSortLabel));
            OnPropertyChanged(nameof(AlbumSortLabel));
            OnPropertyChanged(nameof(FormatSortLabel));
            OnPropertyChanged(nameof(PlaysSortLabel));
            OnPropertyChanged(nameof(LastPlayedSortLabel));
        }
        var ids = Tracks.Select(t => t.Id).ToList();
        if (isUser)
        {
            _db.ReorderPlaylistTracks(ActivePlaylist!.Id, ids);
        }
        else
        {
            _db.ReorderSmartPlaylistTracks(ActiveSmartPlaylist, ids);
        }
        UpdateHeaderMeta();
    }

    [RelayCommand]
    public void RemoveTrackFromPlaylist(TrackItem track)
    {
        if (ActiveDestinationKind == NavDestinationKind.UserPlaylist && ActivePlaylist is not null)
        {
            _db.RemoveTrackFromPlaylist(ActivePlaylist.Id, track.Id);
            RefreshPlaylists();
            _ = RefreshTracksAsync();
            return;
        }

        if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist)
        {
            var smartType = ActiveSmartPlaylist;
            if (smartType == SmartPlaylistType.NeverPlayed &&
                Interlocked.Read(ref _heldNeverPlayedTrackId) == track.Id)
            {
                Interlocked.Exchange(ref _heldNeverPlayedTrackId, 0);
            }
            if (smartType == SmartPlaylistType.RandomMix &&
                Interlocked.Read(ref _heldRandomMixTrackId) == track.Id)
            {
                Interlocked.Exchange(ref _heldRandomMixTrackId, 0);
            }

            _db.RemoveTrackFromSmartPlaylist(smartType, track.Id);
            RefreshCounts();
            _ = RefreshTracksAsync(incremental: true);
            ShowToast("Removed track from smart playlist.");
        }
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

        _libraryLimit = LibraryPageSize;
        OnPropertyChanged(nameof(TitleSortLabel));
        OnPropertyChanged(nameof(ArtistSortLabel));
        OnPropertyChanged(nameof(AlbumSortLabel));
        OnPropertyChanged(nameof(FormatSortLabel));
        OnPropertyChanged(nameof(PlaysSortLabel));
        OnPropertyChanged(nameof(LastPlayedSortLabel));
        _ = RefreshTracksAsync();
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
        _ = RefreshStatisticsAsync();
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
    public Task ScanFolderAsync(string? folderPath = null) => ScanFolderWithModeAsync(folderPath, isStartup: false);

    public async Task ScanFolderWithModeAsync(string? folderPath, bool isStartup)
    {
        var target = folderPath ?? IndexedDirectory;
        if (string.IsNullOrWhiteSpace(target)) return;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;

        IndexedDirectory = target;
        IsScanning = true;
        _isManualOrStartupScanActive = true;
        ScanStatusText = isStartup && HasTracks
            ? $"Checking {target} for folder changes..."
            : $"Scanning {target} for MP3, FLAC, OGG, and WAV files...";
        _suppressNextDirectorySyncedToast = true;
        try
        {
            var summary = await _scanner.ScanDirectoryAsync(target, skipPendingEnrichment: isStartup, ct: token);
            _scanner.StartWatching(target);
            LastIndexedAtRaw = _db.GetSetting("last_indexed_at", "");
            await RefreshAllLibraryDataAsync(incremental: true);
            if (summary.Added > 0 || summary.Updated > 0 || summary.Restored > 0 || summary.MarkedMissing > 0)
            {
                ShowToast($"Scan complete: {summary.Added} added, {summary.Updated} updated, {summary.MarkedMissing} removed.", success: true);
            }
            else if (!isStartup)
            {
                ShowToast($"Folder checked: all {summary.Unchanged} tracks are up to date.");
            }
        }
        catch (OperationCanceledException)
        {
            _suppressNextDirectorySyncedToast = false;
        }
        catch (Exception ex)
        {
            _suppressNextDirectorySyncedToast = false;
            ShowToast($"Scan error: {ex.Message}", error: true);
        }
        finally
        {
            _isManualOrStartupScanActive = false;
            _suppressNextDirectorySyncedToast = false;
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

            if (!string.IsNullOrWhiteSpace(res.InferredMusicDirectory))
            {
                IndexedDirectory = res.InferredMusicDirectory;
                _scanner.StartWatching(res.InferredMusicDirectory);
            }
            LastIndexedAtRaw = _db.GetSetting("last_indexed_at", "");
            await RefreshAllLibraryDataAsync(incremental: Tracks.Count > 0);

            if (res.ImportedTracks > 0)
            {
                ClementineImportSuccess = true;
                var enrichNote = res.NeedsEnrichmentCount > 0
                    ? " Reading embedded album art and MusicBrainz IDs in the background."
                    : string.Empty;
                ClementineImportStatus = $"Imported {res.ImportedTracks} tracks from Clementine DB ({res.UpdatedTracks} existing play counts updated, {res.MatchedTracks} already indexed).{enrichNote}";
                ShowToast($"Imported {res.ImportedTracks} tracks from Clementine — ready to play.", success: true);
            }
            else if (res.MatchedTracks == 0)
            {
                ClementineImportSuccess = true;
                ClementineImportStatus = $"Scanned {res.ClementineTracksTotal} Clementine tracks ({res.ClementineTracksWithPlays} with play records), but no new local audio tracks or matches were found.";
                ShowToast("No matching tracks or new local audio files found in Clementine DB.");
            }
            else
            {
                ClementineImportSuccess = true;
                ClementineImportStatus = $"Merged Clementine DB: {res.UpdatedTracks} updated, {res.UnchangedTracks} already higher or equal ({res.MatchedTracks} matched tracks).";
                ShowToast($"Clementine import complete: updated {res.UpdatedTracks} tracks (max play counts kept).", success: true);
            }

            if (res.NeedsEnrichmentCount > 0)
            {
                _ = RunBackgroundEnrichmentAsync();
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

    private async Task RunBackgroundEnrichmentAsync()
    {
        _enrichmentCts?.Cancel();
        _enrichmentCts?.Dispose();
        _enrichmentCts = new CancellationTokenSource();
        var token = _enrichmentCts.Token;

        IsScanning = true;
        ScanStatusText = "Reading album art & MusicBrainz IDs in background...";
        try
        {
            var enriched = await _scanner.EnrichImportedTracksAsync(token);
            if (!token.IsCancellationRequested && enriched > 0)
            {
                await RefreshAllLibraryDataAsync(incremental: true);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped on reset or shutdown
        }
        catch (Exception ex)
        {
            Program.LogStartupError("BackgroundEnrichment", ex);
        }
        finally
        {
            if (!token.IsCancellationRequested && !_disposed)
            {
                IsScanning = false;
                ScanStatusText = string.Empty;
            }
        }
    }

    [RelayCommand]
    public void RequestClearLibrary() => ConfirmClearLibrary = true;

    [RelayCommand]
    public void CancelClearLibrary() => ConfirmClearLibrary = false;

    [RelayCommand]
    public void ClearLibrary()
    {
        _scanCts?.Cancel();
        _searchDebounceCts?.Cancel();
        _enrichmentCts?.Cancel();
        _tracksLoadCts?.Cancel();
        _statsLoadCts?.Cancel();
        _playRequestCts?.Cancel();
        _player.Stop();
        _scanner.StopWatching();
        _playQueue.Clear();
        _activeDynamicSmartPlaylist = null;
        Interlocked.Exchange(ref _heldNeverPlayedTrackId, 0);
        Interlocked.Exchange(ref _heldRandomMixTrackId, 0);
        _libraryLimit = LibraryPageSize;
        _totalLibraryMatchingCount = 0;
        _totalLibraryMatchingDuration = 0;
        _libraryMatchingFormats = string.Empty;
        _activeHeaderCoverKey = null;
        IsLoadingLibraryContent = false;
        IsRefreshingLibraryContent = false;
        IsLoadingStats = false;
        CurrentTrack = null;
        IsPlaying = false;
        PositionSeconds = 0;
        SeekSliderValue = 0;
        DurationSeconds = 100;
        _navBackStack.Clear();
        Tracks.Clear();
        LibraryArtists.Clear();
        LibraryAlbums.Clear();
        ArtistAlbums.Clear();
        ActiveDestinationKind = NavDestinationKind.Library;
        ActiveSmartPlaylist = SmartPlaylistType.Library;
        ActiveLibraryTab = LibraryBrowseTab.Tracks;
        ActivePlaylist = null;
        ActiveArtistName = string.Empty;
        ActiveAlbumName = string.Empty;
        ActiveAlbumArtistName = string.Empty;
        _activeAlbumArtistHint = string.Empty;
        _activeAlbumFilePath = string.Empty;
        _activeAlbumMbidRelease = string.Empty;
        ActiveAlbumCanOpenArtist = true;
        _db.ClearLibrary();
        IndexedDirectory = string.Empty;
        LastIndexedAtRaw = string.Empty;
        ConfirmClearLibrary = false;
        PendingDeletePlaylist = null;
        IsScanning = false;
        ScanStatusText = string.Empty;
        NotifyNavChanged();
        RefreshAllLibraryData();
        RefreshUpNext();
        ShowToast("Local library database cleared.");
    }

    private async Task FinalizeHeldNeverPlayedTrackAsync(bool appendToDynamicQueue)
    {
        var heldId = Interlocked.Exchange(ref _heldNeverPlayedTrackId, 0);
        if (heldId <= 0) return;

        var data = await Task.Run(() =>
        {
            _db.SyncNeverPlayedSelection();
            var counts = _db.GetSmartCounts();
            List<TrackItem>? latestNeverPlayed = appendToDynamicQueue
                ? _db.GetTracks(SmartPlaylistType.NeverPlayed)
                : null;
            return (counts, latestNeverPlayed);
        });

        if (_disposed) return;

        ApplyCounts(data.counts);

        if (data.latestNeverPlayed is not null)
        {
            var existingIds = new HashSet<long>(_playQueue.Select(t => t.Id));
            var added = false;
            foreach (var nextTrack in data.latestNeverPlayed)
            {
                if (!existingIds.Contains(nextTrack.Id))
                {
                    nextTrack.CoverArtLoader = _coverLoader;
                    _playQueue.Add(nextTrack);
                    existingIds.Add(nextTrack.Id);
                    added = true;
                }
            }
            if (added)
            {
                RefreshUpNext();
            }
        }

        if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist &&
            ActiveSmartPlaylist == SmartPlaylistType.NeverPlayed)
        {
            await RefreshTracksAsync(incremental: true);
        }
    }

    private async Task FinalizeHeldRandomMixTrackAsync(bool appendToDynamicQueue)
    {
        var heldId = Interlocked.Exchange(ref _heldRandomMixTrackId, 0);
        if (heldId <= 0) return;

        var data = await Task.Run(() =>
        {
            _db.SyncRandomMixSelection(excludeTrackId: heldId);
            var counts = _db.GetSmartCounts(HeldNeverPlayedTrackIdOrNull);
            List<TrackItem>? latestRandomMix = appendToDynamicQueue
                ? _db.GetTracks(SmartPlaylistType.RandomMix)
                : null;
            return (counts, latestRandomMix);
        });

        if (_disposed) return;

        ApplyCounts(data.counts);

        if (data.latestRandomMix is not null)
        {
            var existingIds = new HashSet<long>(_playQueue.Select(t => t.Id));
            var added = false;
            foreach (var nextTrack in data.latestRandomMix)
            {
                if (!existingIds.Contains(nextTrack.Id))
                {
                    nextTrack.CoverArtLoader = _coverLoader;
                    _playQueue.Add(nextTrack);
                    existingIds.Add(nextTrack.Id);
                    added = true;
                }
            }
            if (added)
            {
                RefreshUpNext();
            }
        }

        if (ActiveDestinationKind == NavDestinationKind.SmartPlaylist &&
            ActiveSmartPlaylist == SmartPlaylistType.RandomMix)
        {
            await RefreshTracksAsync(incremental: true);
        }
    }

    // Playback & Transport Commands
    [RelayCommand]
    public Task PlayAllAsync() => StartListPlaybackAsync(Tracks.ToList(), shuffle: false);

    [RelayCommand]
    public Task ShuffleAllAsync() => StartListPlaybackAsync(Tracks.ToList(), shuffle: true);

    private async Task StartListPlaybackAsync(List<TrackItem> source, bool shuffle)
    {
        if (source.Count == 0) return;
        _activeDynamicSmartPlaylist = ActiveDestinationKind == NavDestinationKind.SmartPlaylist &&
                                      (ActiveSmartPlaylist == SmartPlaylistType.NeverPlayed ||
                                       ActiveSmartPlaylist == SmartPlaylistType.ForgottenTracks ||
                                       ActiveSmartPlaylist == SmartPlaylistType.RandomMix)
            ? ActiveSmartPlaylist
            : null;
        IsShuffle = shuffle;
        var queue = shuffle
            ? source.OrderBy(_ => Random.Shared.Next()).ToList()
            : source;
        await PlayTrackWithQueueAsync(queue[0], queue);
    }

    [RelayCommand]
    public Task PlayTrackAsync(TrackItem track)
    {
        _activeDynamicSmartPlaylist = ActiveDestinationKind == NavDestinationKind.SmartPlaylist &&
                                      (ActiveSmartPlaylist == SmartPlaylistType.NeverPlayed ||
                                       ActiveSmartPlaylist == SmartPlaylistType.ForgottenTracks ||
                                       ActiveSmartPlaylist == SmartPlaylistType.RandomMix)
            ? ActiveSmartPlaylist
            : null;
        return PlayTrackWithQueueAsync(track, Tracks.ToList());
    }

    public async Task PlayTopTrackAsync(TrackItem track)
    {
        _activeDynamicSmartPlaylist = null;
        await PlayTrackWithQueueAsync(track, TopTracks.ToList());
    }

    public async Task PlayTrackWithQueueAsync(TrackItem track, List<TrackItem>? queue = null)
    {
        _playRequestCts?.Cancel();
        _playRequestCts?.Dispose();
        var cts = new CancellationTokenSource();
        _playRequestCts = cts;
        var token = cts.Token;

        if (queue is not null && queue.Count > 0)
        {
            _playQueue = [.. queue];
        }
        else if (_playQueue.Count == 0)
        {
            _playQueue = [track];
        }

        var heldNeverId = Interlocked.Read(ref _heldNeverPlayedTrackId);
        if (heldNeverId > 0 && heldNeverId != track.Id)
        {
            await FinalizeHeldNeverPlayedTrackAsync(
                appendToDynamicQueue: _activeDynamicSmartPlaylist == SmartPlaylistType.NeverPlayed);
            if (token.IsCancellationRequested || _disposed) return;
        }

        var heldRandomId = Interlocked.Read(ref _heldRandomMixTrackId);
        if (heldRandomId > 0 && heldRandomId != track.Id)
        {
            await FinalizeHeldRandomMixTrackAsync(
                appendToDynamicQueue: _activeDynamicSmartPlaylist == SmartPlaylistType.RandomMix);
            if (token.IsCancellationRequested || _disposed) return;
        }

        try
        {
            await _player.PlayTrackAsync(track, token);
            if (token.IsCancellationRequested || _disposed) return;

            _isSyncingPosition = true;
            CurrentTrack = track;
            PositionSeconds = 0;
            SeekSliderValue = 0;
            DurationSeconds = _player.DurationSeconds > 0 ? _player.DurationSeconds : Math.Max(1, track.DurationSeconds);
            _isSyncingPosition = false;
            ScrobbledThisPlay = false;
            ScrobbleProgressLabel = "Scrobble 0%";
            IsPlaying = true;
            _ = Task.Run(async () =>
            {
                try { await _scrobbler.SendNowPlayingAsync(track); } catch { /* Non-fatal */ }
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer play request
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || _disposed) return;
            IsPlaying = false;
            ShowToast(ex.Message, error: true);
        }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        if (CurrentTrack is null)
        {
            if (_playQueue.Count > 0)
            {
                _ = PlayTrackWithQueueAsync(_playQueue[0]);
            }
            return;
        }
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

        await FinalizeHeldNeverPlayedTrackAsync(
            appendToDynamicQueue: _activeDynamicSmartPlaylist == SmartPlaylistType.NeverPlayed);
        await FinalizeHeldRandomMixTrackAsync(
            appendToDynamicQueue: _activeDynamicSmartPlaylist == SmartPlaylistType.RandomMix);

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
            _ = RefreshTracksAsync();
        }
        _ = Task.Run(async () =>
        {
            try { await _scrobbler.SendLoveFeedbackAsync(track, liked); } catch { /* Non-fatal */ }
        });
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

    public void Dispose()
    {
        _disposed = true;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _tracksLoadCts?.Cancel();
        _tracksLoadCts?.Dispose();
        _statsLoadCts?.Cancel();
        _statsLoadCts?.Dispose();
        _playRequestCts?.Cancel();
        _playRequestCts?.Dispose();
        _enrichmentCts?.Cancel();
        _enrichmentCts?.Dispose();
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        foreach (var cts in _authPollTokens.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }
        _authPollTokens.Clear();
        _player.Dispose();
        _scanner.Dispose();
        _db.FlushAndClose();
    }
}
