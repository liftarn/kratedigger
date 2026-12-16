using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class QueueDrawerView : UserControl
{
    private const double DragThresholdPx = 6.0;
    private Control? _pressedRow;
    private Point _pressStartPos;
    private bool _isDragging;
    private int _dragStartIndex = -1;
    private int _dragTargetIndex = -1;
    private Control? _draggedContainer;
    private Control? _highlightedContainer;

    public QueueDrawerView()
    {
        InitializeComponent();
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

    private void OnQueueArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackArtist(track);
            e.Handled = true;
        }
    }

    private void OnQueueAlbumClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            vm.OpenTrackAlbum(track);
            e.Handled = true;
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

    private void OnQueueRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Control row) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        if (IsInsideButton(e.Source as Visual, row)) return;

        _pressedRow = row;
        _pressStartPos = e.GetPosition(QueueItemsControl);
        _isDragging = false;
        _dragStartIndex = vm.UpNextTracks.Count >= 2
            ? FindContainerIndex(QueueItemsControl, row, vm.UpNextTracks.Count)
            : -1;
        _dragTargetIndex = _dragStartIndex;

        e.Pointer.Capture(row);
        e.Handled = true;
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

    private void OnQueueRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedRow is null || _dragStartIndex < 0 || DataContext is not MainWindowViewModel vm) return;
        var count = vm.UpNextTracks.Count;
        if (count < 2) return;

        var pos = e.GetPosition(QueueItemsControl);
        if (!_isDragging)
        {
            if (Math.Abs(pos.Y - _pressStartPos.Y) < DragThresholdPx) return;
            _isDragging = true;
            _draggedContainer = QueueItemsControl.ContainerFromIndex(_dragStartIndex);
            if (_draggedContainer is not null)
            {
                _draggedContainer.Opacity = 0.45;
            }
        }

        var targetIdx = FindTargetIndex(QueueItemsControl, pos, count, _dragTargetIndex);
        if (targetIdx >= 0 && targetIdx != _dragTargetIndex)
        {
            ClearTargetHighlight();
            _dragTargetIndex = targetIdx;
            if (_dragTargetIndex != _dragStartIndex)
            {
                _highlightedContainer = QueueItemsControl.ContainerFromIndex(_dragTargetIndex);
                if (_highlightedContainer is not null)
                {
                    _highlightedContainer.Opacity = 0.72;
                }
            }
        }
        e.Handled = true;
    }

    private async void OnQueueRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedRow is null) return;
        var row = _pressedRow;
        var wasDragging = _isDragging;
        var fromIdx = _dragStartIndex;
        var toIdx = _dragTargetIndex;
        var releaseInBounds = new Rect(row.Bounds.Size).Contains(e.GetPosition(row));

        e.Pointer.Capture(null);
        ResetDragState();

        if (DataContext is not MainWindowViewModel vm) return;

        if (wasDragging)
        {
            if (fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
            {
                vm.ReorderQueue(fromIdx, toIdx);
            }
        }
        else if (releaseInBounds && row.Tag is TrackItem track)
        {
            await vm.PlayTrackWithQueueAsync(track);
        }

        e.Handled = true;
    }

    private void OnQueueRowPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        ResetDragState();
    }

    private void ClearTargetHighlight()
    {
        if (_highlightedContainer is not null && !ReferenceEquals(_highlightedContainer, _draggedContainer))
        {
            _highlightedContainer.Opacity = 1.0;
        }
        _highlightedContainer = null;
    }

    private void ResetDragState()
    {
        ClearTargetHighlight();
        if (_draggedContainer is not null)
        {
            _draggedContainer.Opacity = 1.0;
            _draggedContainer = null;
        }
        _pressedRow = null;
        _isDragging = false;
        _dragStartIndex = -1;
        _dragTargetIndex = -1;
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

