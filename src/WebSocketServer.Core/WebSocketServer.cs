using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace WebSockets;

/// <summary>Accepts TCP connections, upgrades them to WebSocket connections and runs each one independently.</summary>
public sealed class WebSocketServer : IAsyncDisposable
{
    private readonly WebSocketServerOptions _options;
    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<ClientConnection, byte> _connections = new ConcurrentDictionary<ClientConnection, byte>();
    private readonly CancellationTokenSource _stopping = new CancellationTokenSource();
    private Task? _acceptLoop;
    private Task? _keepaliveLoop;

    /// <summary>Creates a server that has not started listening yet.</summary>
    public WebSocketServer(WebSocketServerOptions options)
    {
        _options = options;
        _listener = new TcpListener(IPAddress.Parse(options.Host), options.Port);
    }

    /// <summary>The port the server is listening on, which is useful when it was started on port 0.</summary>
    public int Port { get; private set; }

    /// <summary>The connections that are open right now.</summary>
    public IReadOnlyCollection<ClientConnection> Connections => (IReadOnlyCollection<ClientConnection>)_connections.Keys;

    /// <summary>Binds the port and starts accepting connections.</summary>
    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync(_stopping.Token);
        _keepaliveLoop = KeepaliveLoopAsync(_stopping.Token);
    }

    /// <summary>Stops listening and closes every open connection.</summary>
    public async Task StopAsync()
    {
        _stopping.Cancel();
        _listener.Stop();
        foreach (ClientConnection connection in _connections.Keys)
        {
            connection.Abort();
        }

        foreach (Task? task in new[] { _acceptLoop, _keepaliveLoop })
        {
            if (task is not null)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }

    /// <summary>Stops the server and releases its resources.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stopping.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }

            ClientConnection connection = new ClientConnection(client, _options, BroadcastAsync, Forget);
            _connections[connection] = 0;
            _ = Task.Run(() => connection.RunAsync(cancellationToken), CancellationToken.None);
        }
    }

    private async Task KeepaliveLoopAsync(CancellationToken cancellationToken)
    {
        if (_options.PingInterval <= TimeSpan.Zero)
        {
            return;
        }

        TimeSpan tick = TimeSpan.FromTicks(Math.Max(_options.PingInterval.Ticks / 2, TimeSpan.FromMilliseconds(50).Ticks));
        using PeriodicTimer timer = new PeriodicTimer(tick);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (ClientConnection connection in _connections.Keys)
            {
                await connection.CheckKeepaliveAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task BroadcastAsync(ClientConnection sender, byte[] frame)
    {
        foreach (ClientConnection connection in _connections.Keys)
        {
            if (!ReferenceEquals(connection, sender))
            {
                await connection.SendAsync(frame, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private void Forget(ClientConnection connection) => _connections.TryRemove(connection, out _);
}
