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
}
