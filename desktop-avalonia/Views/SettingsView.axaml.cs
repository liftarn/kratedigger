using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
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

    private void OnToggleProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is ToggleSwitch { Tag: ScrobbleProviderCardState card } ts)
        {
            card.Enabled = ts.IsChecked == true;
            vm.ToggleProviderEnabled(card);
        }
    }

    private void OnSaveProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            vm.SaveProvider(card);
        }
    }

    private async void OnAuthorizeProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            await vm.AuthorizeProviderAsync(card);
        }
    }

    private async void OnTestProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            await vm.TestProviderAsync(card);
        }
    }
}
