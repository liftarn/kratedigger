using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using AetherAudio.Models;
using AetherAudio.Services;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetherAudio.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly DatabaseService _db;
    private readonly LibraryScannerService _scanner;
    private readonly AudioPlayerService _player;
    private readonly ScrobblerService _scrobbler;

    [ObservableProperty] private SmartPlaylistType _activeSmartPlaylist = SmartPlaylistType.Library;
    [ObservableProperty] private ThemePreference _themeMode = ThemePreference.System;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _indexedDirectory = string.Empty;
    [ObservableProperty] private string _statusMessage = "Select a music directory to begin";
    [ObservableProperty] private TrackItem? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _positionSeconds;
    [ObservableProperty] private double _durationSeconds;

    public ObservableCollection<TrackItem> Tracks { get; } = new();
    public ObservableCollection<ScrobbleProviderConfig> ScrobbleProviders { get; } = new();

    public MainWindowViewModel()
    {
        _db = new DatabaseService();
        _scanner = new LibraryScannerService(_db);
        _player = new AudioPlayerService();
        _scrobbler = new ScrobblerService(_db);

        _player.PositionUpdated += (pos, dur) =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                PositionSeconds = pos;
                DurationSeconds = dur;
            });
        };

        _player.TrackThresholdReached += async (track, listened) =>
        {
            _db.RecordPlay(track.Id, listened);
            await _scrobbler.ScrobbleTrackAsync(track);
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshTracks);
        };

        _scanner.DirectorySynced += summary =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                StatusMessage = $"Synced: {summary.Added} added, {summary.Updated} updated, {summary.MarkedMissing} missing";
                RefreshTracks();
            });
        };

        LoadStartupState();
    }

    private void LoadStartupState()
    {
        var savedTheme = _db.GetSetting("theme_mode", "System");
        if (Enum.TryParse<ThemePreference>(savedTheme, out var pref))
        {
            ApplyTheme(pref);
        }

        IndexedDirectory = _db.GetSetting("music_directory", "");
        foreach (var p in _db.GetProviders())
        {
            ScrobbleProviders.Add(p);
        }

        RefreshTracks();

        var scanOnStartup = _db.GetSetting("scan_on_startup", "true") == "true";
        if (scanOnStartup && !string.IsNullOrWhiteSpace(IndexedDirectory))
        {
            _ = ScanFolderAsync(IndexedDirectory);
            _scanner.StartWatching(IndexedDirectory);
        }
    }

    partial void OnSearchQueryChanged(string value) => RefreshTracks();

    [RelayCommand]
    public void SelectSmartPlaylist(SmartPlaylistType kind)
    {
        ActiveSmartPlaylist = kind;
        RefreshTracks();
    }

    [RelayCommand]
    public void ApplyTheme(ThemePreference mode)
    {
        ThemeMode = mode;
        _db.SetSetting("theme_mode", mode.ToString());
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = mode switch
            {
                ThemePreference.Light => ThemeVariant.Light,
                ThemePreference.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }
    }

    [RelayCommand]
    public async Task ScanFolderAsync(string? folderPath = null)
    {
        var target = folderPath ?? IndexedDirectory;
        if (string.IsNullOrWhiteSpace(target)) return;
        IndexedDirectory = target;
        StatusMessage = $"Scanning {target}...";
        await _scanner.ScanDirectoryAsync(target);
        _scanner.StartWatching(target);
    }

    [RelayCommand]
    public async Task PlayTrackAsync(TrackItem track)
    {
        try
        {
            _player.PlayTrack(track);
            CurrentTrack = track;
            IsPlaying = true;
            await _scrobbler.SendNowPlayingAsync(track);
        }
        catch (Exception ex)
        {
            IsPlaying = false;
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        _player.TogglePlayPause();
        IsPlaying = _player.IsPlaying;
    }

    [RelayCommand]
    public void ToggleLike(TrackItem track)
    {
        _db.ToggleLike(track.Id);
        RefreshTracks();
    }

    public void RefreshTracks()
    {
        Tracks.Clear();
        foreach (var t in _db.GetTracks(ActiveSmartPlaylist, SearchQuery))
        {
            Tracks.Add(t);
        }
    }
}
