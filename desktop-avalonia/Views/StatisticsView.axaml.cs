using Avalonia.Controls;
using Avalonia.Interactivity;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class StatisticsView : UserControl
{
    public StatisticsView()
    {
        InitializeComponent();
    }

    private async void OnTopTrackClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            await vm.PlayTopTrackAsync(track);
        }
    }

    private void OnArtistStatClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ArtistStatItem item })
        {
            vm.OpenArtist(item.Artist);
        }
    }

    private void OnAlbumStatClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: AlbumStatItem item })
        {
            vm.OpenAlbumStat(item);
        }
    }

    private void OnAlbumStatArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: AlbumStatItem item } && item.CanOpenArtist)
        {
            e.Handled = true;
            vm.OpenArtist(item.Artist);
        }
    }

    private void OnTopTrackArtistClicked(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackArtist(track);
        }
    }

    private void OnTopTrackAlbumClicked(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackAlbum(track);
        }
    }

    private void OnGoToTrackArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackArtist(track);
        }
        else if (sender is Control { DataContext: TrackItem dcTrack })
        {
            vm.OpenTrackArtist(dcTrack);
        }
    }

    private void OnGoToTrackAlbumClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackAlbum(track);
        }
        else if (sender is Control { DataContext: TrackItem dcTrack })
        {
            vm.OpenTrackAlbum(dcTrack);
        }
    }

    private void OnPlayEventArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: PlayEventItem ev })
        {
            vm.OpenArtist(ev.Artist);
        }
    }

    private void OnPlayEventAlbumClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: PlayEventItem ev })
        {
            vm.OpenAlbum(ev.Album, ev.Artist, ev.FilePath, ev.MbidRelease);
        }
    }

    private void OnOpenTrackDirectoryClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackDirectory(track);
        }
        else if (sender is Control { DataContext: TrackItem dcTrack })
        {
            vm.OpenTrackDirectory(dcTrack);
        }
    }
}
