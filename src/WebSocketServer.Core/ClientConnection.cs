using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WebSockets;

/// <summary>One upgraded connection: it reads frames, answers control frames and routes whole messages.</summary>
public sealed class ClientConnection
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly WebSocketServerOptions _options;
    private readonly Func<ClientConnection, byte[], Task> _broadcast;
    private readonly Action<ClientConnection> _closed;
    private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

    private long _lastSeenTicks;
    private long _pingSentTicks;
    private bool _upgraded;

    internal ClientConnection(TcpClient client, WebSocketServerOptions options, Func<ClientConnection, byte[], Task> broadcast, Action<ClientConnection> closed)
    {
        _client = client;
        _stream = client.GetStream();
        _options = options;
        _broadcast = broadcast;
        _closed = closed;
        _lastSeenTicks = DateTime.UtcNow.Ticks;
        RemoteEndPoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
    }

    /// <summary>The address of the peer, for logging.</summary>
    public string RemoteEndPoint { get; }

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            UpgradeRequest? request = await Handshake.ReadAsync(_stream, 8192, cancellationToken).ConfigureAwait(false);
            if (request is null)
            {
                return;
            }

            HandshakeResponse response = Handshake.Evaluate(request);
            await WriteAsync(response.ToBytes(), cancellationToken).ConfigureAwait(false);
            if (!response.Upgraded)
            {
                return;
            }

            _upgraded = true;
            await PumpAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (WebSocketProtocolException error)
        {
            await CloseWithAsync(error.CloseCode, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _closed(this);
            Abort();
        }
    }

    /// <summary>Sends a frame to this connection.</summary>
    public async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
    {
        try
        {
            await WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Closes the connection without a closing handshake, used when the server stops.</summary>
    public void Abort()
    {
        try
        {
            _client.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    internal async Task CheckKeepaliveAsync(CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        long pingSent = Interlocked.Read(ref _pingSentTicks);
        if (pingSent != 0)
        {
            if (now.Ticks - pingSent >= _options.PongTimeout.Ticks)
            {
                await CloseWithAsync(CloseStatus.GoingAway, cancellationToken).ConfigureAwait(false);
                Abort();
            }

            return;
        }

        if (now.Ticks - Interlocked.Read(ref _lastSeenTicks) >= _options.PingInterval.Ticks)
        {
            Interlocked.Exchange(ref _pingSentTicks, now.Ticks);
            await SendAsync(Frame.Encode(Opcode.Ping, Array.Empty<byte>()), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        List<byte>? fragments = null;
        Opcode messageOpcode = Opcode.Text;
        Utf8Validator? validator = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            Frame? frame = await Frame.ReadAsync(_stream, _options.MaxMessageSize, cancellationToken).ConfigureAwait(false);
            if (frame is null)
            {
                return;
            }

            Interlocked.Exchange(ref _lastSeenTicks, DateTime.UtcNow.Ticks);

            if (frame.ReservedBits != 0)
            {
                throw Protocol("A reserved bit was set, and no extension was negotiated.");
            }

            if (!frame.Masked)
            {
                throw Protocol("A frame from a client arrived unmasked.");
            }

            if (frame.IsControl)
            {
                await HandleControlAsync(frame, cancellationToken).ConfigureAwait(false);
                if (frame.Opcode == Opcode.Close)
                {
                    return;
                }

                continue;
            }

            switch (frame.Opcode)
            {
                case Opcode.Text:
                case Opcode.Binary:
                    if (fragments is not null)
                    {
                        throw Protocol("A new data frame arrived while a fragmented message was still open.");
                    }

                    messageOpcode = frame.Opcode;
                    fragments = new List<byte>();
                    validator = frame.Opcode == Opcode.Text ? new Utf8Validator() : null;
                    break;

                case Opcode.Continuation:
                    if (fragments is null)
                    {
                        throw Protocol("A continuation frame arrived with no message in progress.");
                    }

                    break;

                default:
                    throw Protocol($"The opcode 0x{(byte)frame.Opcode:X} is not defined.");
            }

            if (fragments.Count + frame.Payload.Length > _options.MaxMessageSize)
            {
                throw new WebSocketProtocolException(CloseStatus.MessageTooBig, $"The message is larger than the {_options.MaxMessageSize} byte limit.");
            }

            fragments.AddRange(frame.Payload);
            if (validator is not null && !validator.Append(frame.Payload))
            {
                throw new WebSocketProtocolException(CloseStatus.InvalidPayload, "A text message was not valid UTF-8.");
            }

            if (!frame.Final)
            {
                continue;
            }

            if (validator is not null && !validator.Complete())
            {
                throw new WebSocketProtocolException(CloseStatus.InvalidPayload, "A text message ended in the middle of a character.");
            }

            byte[] message = fragments.ToArray();
            fragments = null;
            validator = null;
            await DeliverAsync(messageOpcode, message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleControlAsync(Frame frame, CancellationToken cancellationToken)
    {
        if (!frame.Final)
        {
            throw Protocol("A control frame arrived fragmented.");
        }

        if (frame.Payload.Length > 125)
        {
            throw Protocol("A control frame carried more than 125 bytes.");
        }

        switch (frame.Opcode)
        {
            case Opcode.Ping:
                await SendAsync(Frame.Encode(Opcode.Pong, frame.Payload), cancellationToken).ConfigureAwait(false);
                break;

            case Opcode.Pong:
                Interlocked.Exchange(ref _pingSentTicks, 0);
                break;

            case Opcode.Close:
                await HandleCloseAsync(frame, cancellationToken).ConfigureAwait(false);
                break;

            default:
                throw Protocol($"The opcode 0x{(byte)frame.Opcode:X} is not defined.");
        }
    }

    private async Task HandleCloseAsync(Frame frame, CancellationToken cancellationToken)
    {
        ushort code = CloseStatus.Normal;
        if (frame.Payload.Length == 1)
        {
            throw Protocol("A close frame carried a payload of one byte.");
        }

        if (frame.Payload.Length >= 2)
        {
            code = BinaryPrimitives.ReadUInt16BigEndian(frame.Payload);
            if (!CloseStatus.IsValid(code))
            {
                throw Protocol($"The close status code {code} is not allowed on the wire.");
            }

            if (frame.Payload.Length > 2 && !IsValidUtf8(frame.Payload.AsSpan(2)))
            {
                throw new WebSocketProtocolException(CloseStatus.InvalidPayload, "The reason in the close frame was not valid UTF-8.");
            }
        }

        await SendAsync(Frame.EncodeClose(code), cancellationToken).ConfigureAwait(false);
    }

    private async Task DeliverAsync(Opcode opcode, byte[] message, CancellationToken cancellationToken)
    {
        byte[] frame = Frame.Encode(opcode, message);
        if (_options.Chat)
        {
            await _broadcast(this, frame).ConfigureAwait(false);
            return;
        }

        await SendAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    private async Task CloseWithAsync(ushort code, CancellationToken cancellationToken)
    {
        if (_upgraded)
        {
            await SendAsync(Frame.EncodeClose(code), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static WebSocketProtocolException Protocol(string message) => new WebSocketProtocolException(CloseStatus.ProtocolError, message);
}
