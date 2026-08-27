#nullable enable

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace BlazorHyper.Environment;

public sealed class WslTcpProxy : IAsyncDisposable
{
    private readonly string _distro;
    private readonly int _targetPort;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<int, Task> _connections = new();
    private Task? _acceptLoop;
    private int _connectionId;

    public WslTcpProxy(string distro, int listenPort, int targetPort)
    {
        if (string.IsNullOrWhiteSpace(distro)) throw new ArgumentException("A WSL distro is required.", nameof(distro));
        if (listenPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(listenPort));
        if (targetPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(targetPort));
        _distro = distro;
        _targetPort = targetPort;
        _listener = new TcpListener(IPAddress.Loopback, listenPort);
    }

    public void Start()
    {
        if (_acceptLoop is not null) throw new InvalidOperationException("The proxy is already started.");
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_lifetime.Token);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                int id = Interlocked.Increment(ref _connectionId);
                Task connection = HandleAsync(client, cancellationToken);
                _connections[id] = connection;
                _ = connection.ContinueWith(
                    _ => _connections.TryRemove(id, out Task? _),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "wsl.exe",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            process.StartInfo.ArgumentList.Add("-d");
            process.StartInfo.ArgumentList.Add(_distro);
            process.StartInfo.ArgumentList.Add("--");
            process.StartInfo.ArgumentList.Add("socat");
            process.StartInfo.ArgumentList.Add("STDIO");
            process.StartInfo.ArgumentList.Add($"TCP:127.0.0.1:{_targetPort},connect-timeout=5");
            if (!process.Start()) throw new InvalidOperationException("Could not start the WSL TCP relay.");

            NetworkStream network = client.GetStream();
            Task toWsl = network.CopyToAsync(process.StandardInput.BaseStream, cancellationToken);
            Task fromWsl = process.StandardOutput.BaseStream.CopyToAsync(network, cancellationToken);
            Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAny(toWsl, fromWsl).ConfigureAwait(false);
            try { process.StandardInput.Close(); } catch { }
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            _ = await stderr.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        Task[] connections = _connections.Values.ToArray();
        if (connections.Length != 0)
        {
            try { await Task.WhenAll(connections).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _lifetime.Dispose();
    }
}
