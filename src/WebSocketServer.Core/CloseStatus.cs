namespace WebSockets;

/// <summary>The close status codes this server sends, from RFC 6455 section 7.4.1.</summary>
public static class CloseStatus
{
    /// <summary>Normal closure.</summary>
    public const ushort Normal = 1000;

    /// <summary>The endpoint is going away.</summary>
    public const ushort GoingAway = 1001;

    /// <summary>The peer broke the protocol.</summary>
    public const ushort ProtocolError = 1002;

    /// <summary>A text message, or the reason in a close frame, was not valid UTF-8.</summary>
    public const ushort InvalidPayload = 1007;

    /// <summary>A message was larger than the configured limit.</summary>
    public const ushort MessageTooBig = 1009;

    /// <summary>Whether a status code may appear in a close frame from a peer.</summary>
    public static bool IsValid(ushort code) =>
        code is >= 1000 and <= 1003 or >= 1007 and <= 1011 or >= 3000 and <= 4999;
}
