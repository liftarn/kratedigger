using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class QueueDrawerView : UserControl
{
    private int _dragStartIndex = -1;
    private int _dragTargetIndex = -1;
    private Control? _draggedContainer;
    private Control? _highlightedContainer;

    public QueueDrawerView()
    {
        InitializeComponent();
    }

    private async void OnQueueTrackClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: TrackItem track })
        {
            await vm.PlayTrackWithQueueAsync(track);
        }
    }

    private void OnQueueGripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Control grip) return;
        if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        if (vm.UpNextTracks.Count < 2) return;

        var startIdx = FindContainerIndex(QueueItemsControl, grip, vm.UpNextTracks.Count);
        if (startIdx < 0) return;

        _dragStartIndex = startIdx;
        _dragTargetIndex = startIdx;
        _draggedContainer = QueueItemsControl.ContainerFromIndex(startIdx);
        if (_draggedContainer is not null)
        {
            _draggedContainer.Opacity = 0.45;
        }
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void OnQueueGripPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStartIndex < 0 || DataContext is not MainWindowViewModel vm) return;
        var count = vm.UpNextTracks.Count;
        if (count < 2) return;

        var targetIdx = FindTargetIndex(QueueItemsControl, e.GetPosition(QueueItemsControl), count, _dragTargetIndex);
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

    private void OnQueueGripPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStartIndex < 0) return;
        e.Pointer.Capture(null);
        var fromIdx = _dragStartIndex;
        var toIdx = _dragTargetIndex;
        ResetDragState();

        if (DataContext is MainWindowViewModel vm && fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
        {
            vm.ReorderQueue(fromIdx, toIdx);
        }
        e.Handled = true;
    }

    private void OnQueueGripPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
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
        _dragStartIndex = -1;
        _dragTargetIndex = -1;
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
}

