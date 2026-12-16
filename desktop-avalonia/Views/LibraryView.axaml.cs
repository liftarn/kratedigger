using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class LibraryView : UserControl
{
    private const double DragThresholdPx = 6.0;
    private Point _pressStartPos;
    private bool _isTrackDragging;
    private int _dragTrackStartIdx = -1;
    private int _dragTrackTargetIdx = -1;
    private Control? _draggedTrackContainer;
    private Control? _highlightedTrackContainer;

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
        if (IsInsideButton(e.Source as Visual, sender as Visual)) return;
        if (sender is ListBox lb && lb.SelectedItem is TrackItem track)
        {
            await vm.PlayTrackAsync(track);
        }
    }

    private static bool IsInsideButton(Visual? source, Visual? stopAt)
    {
        var cur = source;
        while (cur is not null && !ReferenceEquals(cur, stopAt))
        {
            if (cur is Button) return true;
            cur = cur.GetVisualParent();
        }
        return false;
    }

    private async void OnTrackPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            await vm.PlayTrackAsync(track);
        }
    }

    private void OnTrackArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackArtist(track);
            e.Handled = true;
        }
    }

    private void OnTrackAlbumClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackAlbum(track);
            e.Handled = true;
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

    private void OnArtistBrowseCardClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ArtistBrowseItem artist })
        {
            vm.OpenArtist(artist.Artist);
        }
    }

    private void OnAlbumBrowseCardClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: AlbumBrowseItem album })
        {
            vm.OpenAlbumItem(album);
        }
    }

    private void OnAlbumCardArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: AlbumBrowseItem album } && album.CanOpenArtist)
        {
            e.Handled = true;
            vm.OpenArtist(album.Artist);
        }
    }

    private void OnArtistAlbumCardClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: AlbumBrowseItem album })
        {
            vm.OpenAlbumItem(album);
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

    private void OnTrackRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Control row) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        if (IsInsideButton(e.Source as Visual, row)) return;
        var canReorder = vm.IsUserPlaylistView || vm.ActiveDestinationKind == NavDestinationKind.SmartPlaylist;
        if (!canReorder || !string.IsNullOrWhiteSpace(vm.SearchQuery) || vm.Tracks.Count < 2) return;

        var startIdx = FindContainerIndex(TracksListBox, row, vm.Tracks.Count);
        if (startIdx < 0) return;

        _pressStartPos = e.GetPosition(TracksListBox);
        _isTrackDragging = false;
        _dragTrackStartIdx = startIdx;
        _dragTrackTargetIdx = startIdx;
    }

    private void OnTracksListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTrackStartIdx < 0 || DataContext is not MainWindowViewModel vm) return;
        var count = vm.Tracks.Count;
        if (count < 2) return;

        var pos = e.GetPosition(TracksListBox);
        if (!_isTrackDragging)
        {
            if (!e.GetCurrentPoint(TracksListBox).Properties.IsLeftButtonPressed)
            {
                ResetTrackDragState();
                return;
            }
            if (Math.Abs(pos.Y - _pressStartPos.Y) < DragThresholdPx) return;
            _isTrackDragging = true;
            _draggedTrackContainer = TracksListBox.ContainerFromIndex(_dragTrackStartIdx);
            if (_draggedTrackContainer is not null)
            {
                _draggedTrackContainer.Opacity = 0.45;
            }
            e.Pointer.Capture(TracksListBox);
        }

        var targetIdx = FindTargetIndex(TracksListBox, pos, count, _dragTrackTargetIdx);
        if (targetIdx >= 0 && targetIdx != _dragTrackTargetIdx)
        {
            ClearTrackHighlight();
            _dragTrackTargetIdx = targetIdx;
            if (_dragTrackTargetIdx != _dragTrackStartIdx)
            {
                _highlightedTrackContainer = TracksListBox.ContainerFromIndex(_dragTrackTargetIdx);
                if (_highlightedTrackContainer is not null)
                {
                    _highlightedTrackContainer.Opacity = 0.72;
                }
            }
        }
        e.Handled = true;
    }

    private void OnTracksListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragTrackStartIdx < 0) return;
        var wasDragging = _isTrackDragging;
        var fromIdx = _dragTrackStartIdx;
        var toIdx = _dragTrackTargetIdx;
        if (wasDragging)
        {
            e.Pointer.Capture(null);
        }
        ResetTrackDragState();

        if (wasDragging && DataContext is MainWindowViewModel vm && fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
        {
            vm.ReorderCurrentViewTracks(fromIdx, toIdx);
        }
        if (wasDragging)
        {
            e.Handled = true;
        }
    }

    private void OnTracksListPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        ResetTrackDragState();
    }

    private void ClearTrackHighlight()
    {
        if (_highlightedTrackContainer is not null && !ReferenceEquals(_highlightedTrackContainer, _draggedTrackContainer))
        {
            _highlightedTrackContainer.Opacity = 1.0;
        }
        _highlightedTrackContainer = null;
    }

    private void ResetTrackDragState()
    {
        ClearTrackHighlight();
        if (_draggedTrackContainer is not null)
        {
            _draggedTrackContainer.Opacity = 1.0;
            _draggedTrackContainer = null;
        }
        _isTrackDragging = false;
        _dragTrackStartIdx = -1;
        _dragTrackTargetIdx = -1;
    }

    private static int FindContainerIndex(ItemsControl itemsControl, Control child, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var container = itemsControl.ContainerFromIndex(i);
            if (container is null) continue;
            Visual? cur = child;
            while (cur is not null)
            {
                if (ReferenceEquals(cur, container)) return i;
                cur = cur.GetVisualParent();
            }
        }
        return -1;
    }

    private static int FindTargetIndex(ItemsControl itemsControl, Point pointerPos, int count, int fallback)
    {
        var firstIdx = -1;
        var lastIdx = -1;
        double firstTop = double.MaxValue;
        double lastBottom = double.MinValue;

        for (var i = 0; i < count; i++)
        {
            var container = itemsControl.ContainerFromIndex(i);
            if (container is null) continue;
            var topLeft = container.TranslatePoint(new Point(0, 0), itemsControl);
            if (topLeft is null) continue;

            var top = topLeft.Value.Y;
            var bottom = top + container.Bounds.Height;
            if (top < firstTop)
            {
                firstTop = top;
                firstIdx = i;
            }
            if (bottom > lastBottom)
            {
                lastBottom = bottom;
                lastIdx = i;
            }
            if (pointerPos.Y >= top && pointerPos.Y <= bottom)
            {
                return i;
            }
        }

        if (firstIdx >= 0 && pointerPos.Y < firstTop) return firstIdx;
        if (lastIdx >= 0 && pointerPos.Y > lastBottom) return lastIdx;
        return fallback;
    }
}

