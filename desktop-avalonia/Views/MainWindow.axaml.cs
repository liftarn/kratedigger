using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KrateDigger.Models;
using KrateDigger.ViewModels;

namespace KrateDigger.Views;

public partial class MainWindow : Window
{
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
