using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
    }

    private async void OnSelectFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Music Directory",
            AllowMultiple = false
        });
        var folder = folders.FirstOrDefault();
        if (folder is not null)
        {
            await vm.ScanFolderAsync(folder.Path.LocalPath);
        }
    }

    private async void OnImportClementineClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Clementine Database (clementine.db)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SQLite Database")
                {
                    Patterns = ["*.db", "*.sqlite", "*.sqlite3"]
                },
                FilePickerFileTypes.All
            ]
        });
        var file = files.FirstOrDefault();
        if (file is not null)
        {
            await vm.ImportClementineDatabaseAsync(file.Path.LocalPath);
        }
    }

    private async void OnTrackDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is ListBox lb && lb.SelectedItem is TrackItem track)
        {
            await vm.PlayTrackAsync(track);
        }
    }

    private async void OnTrackPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            await vm.PlayTrackAsync(track);
        }
    }

    private void OnTrackLikeClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.ToggleLike(track);
        }
    }

    private void OnAddTrackToQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.AddToQueue(track);
        }
    }

    private void OnAddTrackToPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Control { Tag: TrackItem track } anchor) return;

        var menu = new MenuFlyout();
        if (vm.Playlists.Count == 0)
        {
            var empty = new MenuItem { Header = "No playlists created yet", IsEnabled = false };
            menu.Items.Add(empty);
        }
        else
        {
            foreach (var pl in vm.Playlists)
            {
                var playlistId = pl.Id;
                var item = new MenuItem { Header = pl.Name };
                item.Click += (_, _) => vm.AddTrackToPlaylist(playlistId, track.Id);
                menu.Items.Add(item);
            }
        }
        menu.ShowAt(anchor);
    }

    private void OnRemoveTrackFromPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.RemoveTrackFromPlaylist(track);
        }
    }
}
