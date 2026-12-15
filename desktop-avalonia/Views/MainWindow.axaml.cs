using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class MainWindow : Window
{
    private int _dragPlaylistStartIdx = -1;
    private int _dragPlaylistTargetIdx = -1;
    private Control? _draggedPlaylistContainer;
    private Control? _highlightedPlaylistContainer;

    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
    }

    private void OnPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: PlaylistItem playlist })
        {
            vm.SelectPlaylist(playlist);
        }
    }

    private void OnDeletePlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: PlaylistItem playlist })
        {
            vm.RequestDeletePlaylist(playlist);
        }
    }

    private void OnPlaylistGripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Control grip) return;
        if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        if (vm.Playlists.Count < 2) return;

        var startIdx = FindContainerIndex(PlaylistsItemsControl, grip, vm.Playlists.Count);
        if (startIdx < 0) return;

        _dragPlaylistStartIdx = startIdx;
        _dragPlaylistTargetIdx = startIdx;
        _draggedPlaylistContainer = PlaylistsItemsControl.ContainerFromIndex(startIdx);
        if (_draggedPlaylistContainer is not null)
        {
            _draggedPlaylistContainer.Opacity = 0.45;
        }
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void OnPlaylistGripPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragPlaylistStartIdx < 0 || DataContext is not MainWindowViewModel vm) return;
        var count = vm.Playlists.Count;
        if (count < 2) return;

        var targetIdx = FindTargetIndex(PlaylistsItemsControl, e.GetPosition(PlaylistsItemsControl), count, _dragPlaylistTargetIdx);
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

    private void OnPlaylistGripPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragPlaylistStartIdx < 0) return;
        e.Pointer.Capture(null);
        var fromIdx = _dragPlaylistStartIdx;
        var toIdx = _dragPlaylistTargetIdx;
        ResetPlaylistDragState();

        if (DataContext is MainWindowViewModel vm && fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
        {
            vm.ReorderPlaylists(fromIdx, toIdx);
        }
        e.Handled = true;
    }

    private void OnPlaylistGripPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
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
        _dragPlaylistStartIdx = -1;
        _dragPlaylistTargetIdx = -1;
    }

    private static int FindContainerIndex(ItemsControl itemsControl, Control child, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var container = itemsControl.ContainerFromIndex(i);
            if (container is null) continue;
            StyledElement? cur = child;
            while (cur is not null)
            {
                if (ReferenceEquals(cur, container)) return i;
                cur = cur.Parent;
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

