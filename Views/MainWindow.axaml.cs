using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class MainWindow : Window
{
    private const double DragThresholdPx = 6.0;
    private Control? _pressedPlaylistRow;
    private Point _pressPlaylistPos;
    private bool _isPlaylistDragging;
    private int _dragPlaylistStartIdx = -1;
    private int _dragPlaylistTargetIdx = -1;
    private Control? _draggedPlaylistContainer;
    private Control? _highlightedPlaylistContainer;

    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
    }

    private void OnDeletePlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: PlaylistItem playlist })
        {
            vm.RequestDeletePlaylist(playlist);
        }
    }

    private void OnOpenTrackDirectoryClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackDirectory(track);
        }
    }

    private void OnPlaylistRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Control row) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;

        _pressedPlaylistRow = row;
        _pressPlaylistPos = e.GetPosition(PlaylistsItemsControl);
        _isPlaylistDragging = false;
        _dragPlaylistStartIdx = vm.Playlists.Count >= 2
            ? FindContainerIndex(PlaylistsItemsControl, row, vm.Playlists.Count)
            : -1;
        _dragPlaylistTargetIdx = _dragPlaylistStartIdx;

        e.Pointer.Capture(row);
        e.Handled = true;
    }

    private void OnPlaylistRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedPlaylistRow is null || _dragPlaylistStartIdx < 0 || DataContext is not MainWindowViewModel vm) return;
        var count = vm.Playlists.Count;
        if (count < 2) return;

        var pos = e.GetPosition(PlaylistsItemsControl);
        if (!_isPlaylistDragging)
        {
            if (Math.Abs(pos.Y - _pressPlaylistPos.Y) < DragThresholdPx) return;
            _isPlaylistDragging = true;
            _draggedPlaylistContainer = PlaylistsItemsControl.ContainerFromIndex(_dragPlaylistStartIdx);
            if (_draggedPlaylistContainer is not null)
            {
                _draggedPlaylistContainer.Opacity = 0.45;
            }
        }

        var targetIdx = FindTargetIndex(PlaylistsItemsControl, pos, count, _dragPlaylistTargetIdx);
        if (targetIdx >= 0 && targetIdx != _dragPlaylistTargetIdx)
        {
            ClearPlaylistHighlight();
            _dragPlaylistTargetIdx = targetIdx;
            if (_dragPlaylistTargetIdx != _dragPlaylistStartIdx)
            {
                _highlightedPlaylistContainer = PlaylistsItemsControl.ContainerFromIndex(_dragPlaylistTargetIdx);
                if (_highlightedPlaylistContainer is not null)
                {
                    _highlightedPlaylistContainer.Opacity = 0.72;
                }
            }
        }
        e.Handled = true;
    }

    private void OnPlaylistRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedPlaylistRow is null) return;
        var row = _pressedPlaylistRow;
        var wasDragging = _isPlaylistDragging;
        var fromIdx = _dragPlaylistStartIdx;
        var toIdx = _dragPlaylistTargetIdx;
        var releaseInBounds = new Rect(row.Bounds.Size).Contains(e.GetPosition(row));

        e.Pointer.Capture(null);
        ResetPlaylistDragState();

        if (DataContext is not MainWindowViewModel vm) return;

        if (wasDragging)
        {
            if (fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
            {
                vm.ReorderPlaylists(fromIdx, toIdx);
            }
        }
        else if (releaseInBounds && row.Tag is PlaylistItem playlist)
        {
            vm.SelectPlaylist(playlist);
        }

        e.Handled = true;
    }

    private void OnPlaylistRowPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        ResetPlaylistDragState();
    }

    private void ClearPlaylistHighlight()
    {
        if (_highlightedPlaylistContainer is not null && !ReferenceEquals(_highlightedPlaylistContainer, _draggedPlaylistContainer))
        {
            _highlightedPlaylistContainer.Opacity = 1.0;
        }
        _highlightedPlaylistContainer = null;
    }

    private void ResetPlaylistDragState()
    {
        ClearPlaylistHighlight();
        if (_draggedPlaylistContainer is not null)
        {
            _draggedPlaylistContainer.Opacity = 1.0;
            _draggedPlaylistContainer = null;
        }
        _pressedPlaylistRow = null;
        _isPlaylistDragging = false;
        _dragPlaylistStartIdx = -1;
        _dragPlaylistTargetIdx = -1;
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

    private void OnDeleteOverlayPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (Equals(e.Source, sender))
        {
            vm.CancelDeletePlaylist();
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key == Key.Escape && vm.HasPendingDeletePlaylist)
        {
            vm.CancelDeletePlaylist();
            e.Handled = true;
        }
    }

    private void OnNewPlaylistKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key == Key.Enter)
        {
            vm.CreatePlaylist();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.ToggleCreatePlaylist();
            e.Handled = true;
        }
    }
}

