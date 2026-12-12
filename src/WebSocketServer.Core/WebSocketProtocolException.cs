using System;

namespace WebSockets;

/// <summary>A peer broke the protocol, carrying the status code the connection should be closed with.</summary>
public sealed class WebSocketProtocolException : Exception
{
    /// <summary>Creates the exception with the close status code to send before closing the connection.</summary>
    public WebSocketProtocolException(ushort closeCode, string message)
        : base(message) => CloseCode = closeCode;

    /// <summary>The close status code to send to the peer.</summary>
    public ushort CloseCode { get; }
}
