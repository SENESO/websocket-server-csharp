using System;

namespace WebSockets;

/// <summary>How the server listens and behaves.</summary>
public sealed class WebSocketServerOptions
{
    /// <summary>The address to listen on. Defaults to loopback.</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>The port to listen on, or 0 to let the operating system choose one.</summary>
    public int Port { get; set; } = 9001;

    /// <summary>Whether messages are broadcast to every other client instead of echoed to the sender.</summary>
    public bool Chat { get; set; }

    /// <summary>The largest frame or reassembled message accepted, in bytes.</summary>
    public int MaxMessageSize { get; set; } = 1024 * 1024;

    /// <summary>How long a connection may be idle before the server pings it. Zero disables keepalive.</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the server waits for a pong before it drops the connection.</summary>
    public TimeSpan PongTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
