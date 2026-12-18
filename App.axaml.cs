using System;
using KrateDigger.ViewModels;
using KrateDigger.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;

namespace KrateDigger;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                var vm = new MainWindowViewModel();
                var window = new MainWindow
                {
                    DataContext = vm
                };
                window.Opened += (_, _) =>
                {
                    window.Activate();
                    _ = vm.InitializeAsync();
                };
                desktop.MainWindow = window;
                Action onActivationRequested = () =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!window.IsVisible)
                        {
                            window.Show();
                        }
                        if (window.WindowState == WindowState.Minimized)
                        {
                            window.WindowState = WindowState.Normal;
                        }
                        window.Activate();
                        var prevTopmost = window.Topmost;
                        window.Topmost = true;
                        window.Topmost = prevTopmost;
                    });
                };
                Program.ActivationRequested += onActivationRequested;
                desktop.Exit += (_, _) =>
                {
                    Program.ActivationRequested -= onActivationRequested;
                    vm.Dispose();
                };
            }
            catch (Exception ex)
            {
                Program.LogStartupError("OnFrameworkInitializationCompleted", ex);
                desktop.MainWindow = BuildStartupErrorWindow(ex);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static Window BuildStartupErrorWindow(Exception ex)
    {
        return new Window
        {
            Title = "Kratedigger — Startup Error",
            Width = 560,
            Height = 320,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Kratedigger could not start cleanly.",
                        FontSize = 18,
                        FontWeight = FontWeight.SemiBold
                    },
                    new TextBlock
                    {
                        Text = ex.Message,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBox
                    {
                        Text = ex.ToString(),
                        IsReadOnly = true,
                        AcceptsReturn = true,
                        Height = 170
                    }
                }
            }
        };
    }
}

