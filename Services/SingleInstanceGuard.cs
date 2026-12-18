using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KrateDigger.Services;

internal sealed class SingleInstanceGuard : IDisposable
{
    private readonly FileStream _lockStream;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _listenerTask;
    private bool _disposed;

    public event Action? ActivationRequested;

    private SingleInstanceGuard(FileStream lockStream, string pipeName)
    {
        _lockStream = lockStream;
        _pipeName = pipeName;
        _listenerTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public static SingleInstanceGuard? TryAcquire()
    {
        var lockPath = ResolveLockFilePath();
        var pipeName = BuildPipeName(lockPath);

        try
        {
            var stream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);

            try
            {
                stream.SetLength(0);
                var pidBytes = Encoding.UTF8.GetBytes(Environment.ProcessId.ToString());
                stream.Write(pidBytes, 0, pidBytes.Length);
                stream.Flush();
            }
            catch
            {
                // Best-effort PID write; lock ownership is still held by stream
            }

            return new SingleInstanceGuard(stream, pipeName);
        }
        catch (IOException)
        {
            SignalExistingInstance(pipeName);
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            SignalExistingInstance(pipeName);
            return null;
        }
    }

    private static string ResolveLockFilePath()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
            {
                var dir = Path.Combine(appData, "KrateDigger");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "kratedigger.lock");
            }
        }
        catch
        {
            // Fall back to temp directory if app data directory cannot be created
        }

        return Path.Combine(Path.GetTempPath(), "kratedigger.lock");
    }

    private static string BuildPipeName(string lockPath)
    {
        var fullPath = Path.GetFullPath(lockPath);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath));
        var suffix = Convert.ToHexString(hash).ToLowerInvariant()[..16];
        return $"KrateDigger.SingleInstance.{suffix}";
    }

    private static void SignalExistingInstance(string pipeName)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                client.Connect(300);
                var payload = Encoding.UTF8.GetBytes("ACTIVATE\n");
                client.Write(payload, 0, payload.Length);
                client.Flush();
                return;
            }
            catch
            {
                if (attempt < 2)
                {
                    Thread.Sleep(100);
                }
            }
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                var message = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.Equals(message, "ACTIVATE", StringComparison.Ordinal))
                {
                    ActivationRequested?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(150, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try
        {
            _listenerTask.Wait(TimeSpan.FromMilliseconds(250));
        }
        catch
        {
            // Ignore shutdown wait errors
        }
        _cts.Dispose();
        try
        {
            _lockStream.Dispose();
        }
        catch
        {
            // Ignore lock stream disposal errors
        }
    }
}
