using Avalonia;
using System;
using System.IO;
using System.Threading.Tasks;

namespace KrateDigger;

internal sealed class Program
{
    internal static event Action? ActivationRequested;

    internal static void LogStartupError(string context, Exception ex)
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(appData, "KrateDigger");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "startup.log");
            var line = $"[{DateTimeOffset.Now:O}] {context}: {ex}{Environment.NewLine}";
            File.AppendAllText(logPath, line);
        }
        catch
        {
            // Ignore logging failures
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                LogStartupError("UnhandledException", ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogStartupError("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        using var singleInstance = Services.SingleInstanceGuard.TryAcquire();
        if (singleInstance is null)
        {
            return;
        }

        singleInstance.ActivationRequested += () => ActivationRequested?.Invoke();

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            LogStartupError("MainFatal", ex);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

