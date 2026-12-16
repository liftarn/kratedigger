using System;
using System.Linq;
using System.Threading.Tasks;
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

    private async Task OpenUriAsync(string url)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        await topLevel.Launcher.LaunchUriAsync(uri);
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

    private async void OnConnectProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            await vm.StartBrowserConnectAsync(card, OpenUriAsync);
        }
    }

    private async void OnReopenAuthUrlClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ScrobbleProviderCardState card } &&
            !string.IsNullOrWhiteSpace(card.PendingAuthUrl))
        {
            await OpenUriAsync(card.PendingAuthUrl);
        }
    }

    private void OnCancelConnectClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            vm.CancelBrowserConnect(card);
        }
    }

    private void OnDisconnectProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            vm.DisconnectProvider(card);
        }
    }

    private void OnEditAppKeyClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            vm.ToggleEditAppKey(card);
        }
    }

    private async void OnOpenLastFmKeyPageClicked(object? sender, RoutedEventArgs e)
    {
        await OpenUriAsync("https://www.last.fm/api/account/create");
    }

    private async void OnOpenListenBrainzTokenPageClicked(object? sender, RoutedEventArgs e)
    {
        await OpenUriAsync("https://listenbrainz.org/settings/");
    }

    private async void OnAuthorizeProviderClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleProviderCardState card })
        {
            await vm.AuthorizeProviderAsync(card);
        }
    }

    private void OnScrobbleArtistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleQueueEntry entry })
        {
            vm.OpenArtist(entry.Artist);
        }
    }

    private void OnScrobbleAlbumClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Control { Tag: ScrobbleQueueEntry entry })
        {
            vm.OpenAlbum(entry.Album, entry.Artist, mbidReleaseHint: entry.MbidRelease);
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
