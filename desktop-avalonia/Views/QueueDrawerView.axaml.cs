using Avalonia.Controls;
using Avalonia.Interactivity;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class QueueDrawerView : UserControl
{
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
}
