using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RapooControl.Localization;

namespace RapooControl.Services;

/// <summary>
/// The first process holds an exclusive lock file and listens on a loopback port recorded next to it.
/// A later launch asks that port to show the window and exits once the owner answers "ok". While the
/// owner shuts down it stops listening first, so a new launch waits for the lock instead.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(1.5);

    private readonly string _lockPath = Path.Combine(AppPaths.DataDirectory, "uno-instance.lock");
    private readonly string _portPath = Path.Combine(AppPaths.DataDirectory, "uno-instance.port");
    private FileStream? _lock;
    private TcpListener? _listener;
    private readonly Lock _showGate = new();
    private Func<bool>? _show;
    private bool _showPending;
    private volatile bool _stopping;

    public static SingleInstance Current { get; } = new();

    /// <summary>False when a running instance accepted the request; retries while a previous owner exits.</summary>
    public bool TryAcquire(bool requestShow)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            try
            {
                _lock = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException ex)
            {
                if (Notify(requestShow))
                {
                    return false;
                }
                if (DateTime.UtcNow > deadline)
                {
                    throw new LocalizedException(StringKey.SingleInstanceNotResponding, ex);
                }
                Thread.Sleep(150);
            }
        }
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        File.WriteAllText(_portPath, $"{Environment.ProcessId}:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        _ = AcceptAsync(_listener);
        return true;
    }

    /// <summary>The callback returns true once the window activation is queued.</summary>
    public void SetShowHandler(Func<bool> show)
    {
        lock (_showGate)
        {
            _show = show;
            if (_showPending)
            {
                _showPending = !show();
            }
        }
    }

    /// <summary>Stops answering duplicates; they then wait for the lock and take over.</summary>
    public void BeginShutdown()
    {
        _stopping = true;
        _listener?.Stop();
    }

    public void Dispose()
    {
        BeginShutdown();
        try
        {
            File.Delete(_portPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("delete port file", ex); // a stale port file only costs the next launch one failed ping
        }
        _lock?.Dispose();
    }

    private bool Notify(bool requestShow)
    {
        try
        {
            var owner = File.ReadAllText(_portPath).Split(':');
            using var client = new TcpClient();
            if (!client.ConnectAsync(IPAddress.Loopback, int.Parse(owner[1], System.Globalization.CultureInfo.InvariantCulture)).Wait(ClientTimeout))
            {
                return false;
            }
#if WINDOWS
            _ = AllowSetForegroundWindow(int.Parse(owner[0], System.Globalization.CultureInfo.InvariantCulture));
#endif
            using var stream = client.GetStream();
            stream.ReadTimeout = stream.WriteTimeout = (int)ClientTimeout.TotalMilliseconds;
            using var reader = new StreamReader(stream);
            using var writer = new StreamWriter(stream) { AutoFlush = true };
            writer.WriteLine(requestShow ? "show" : "ping");
            return reader.ReadLine() == "ok";
        }
        catch (Exception ex) when (ex is IOException or SocketException or FormatException or IndexOutOfRangeException or AggregateException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (_stopping || ex is ObjectDisposedException)
            {
                return; // stopped
            }
            catch (SocketException ex)
            {
                // A reset during accept must not end activation for the rest of the session.
                AppLog.Warn("single-instance accept", ex);
                await Task.Delay(100).ConfigureAwait(false);
                continue;
            }
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    stream.ReadTimeout = stream.WriteTimeout = (int)ClientTimeout.TotalMilliseconds;
                    using var reader = new StreamReader(stream);
                    using var writer = new StreamWriter(stream) { AutoFlush = true };
                    using var timeout = new CancellationTokenSource(ClientTimeout);
                    var request = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                    await writer.WriteLineAsync(request == "ping" || (request == "show" && Show()) ? "ok" : "no").ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    // The duplicate gave up or never spoke; it will retry.
                }
            }
        }
    }

    private bool Show()
    {
        lock (_showGate)
        {
            _showPending = _show is null;
            return _show?.Invoke() ?? true;
        }
    }

#if WINDOWS
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
#endif
}
