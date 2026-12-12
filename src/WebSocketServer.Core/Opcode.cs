namespace WebSockets;

/// <summary>The frame opcodes defined by RFC 6455.</summary>
public enum Opcode : byte
{
    /// <summary>A fragment of the message started by the preceding text or binary frame.</summary>
    Continuation = 0x0,

    /// <summary>A UTF-8 text message, or the first fragment of one.</summary>
    Text = 0x1,

    /// <summary>A binary message, or the first fragment of one.</summary>
    Binary = 0x2,

    /// <summary>The closing handshake.</summary>
    Close = 0x8,

    /// <summary>A keepalive request that must be answered with a pong carrying the same payload.</summary>
    Ping = 0x9,

    /// <summary>The answer to a ping.</summary>
    Pong = 0xA,
}
