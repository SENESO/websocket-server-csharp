using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WebSockets;

/// <summary>One WebSocket frame, as it arrives on the wire.</summary>
public sealed class Frame
{
    internal Frame(bool final, int reservedBits, Opcode opcode, bool masked, byte[] payload)
    {
        Final = final;
        ReservedBits = reservedBits;
        Opcode = opcode;
        Masked = masked;
        Payload = payload;
    }

    /// <summary>Whether this is the last frame of a message.</summary>
    public bool Final { get; }

    /// <summary>The RSV bits, which must all be clear because no extension is negotiated.</summary>
    public int ReservedBits { get; }

    /// <summary>The frame opcode.</summary>
    public Opcode Opcode { get; }

    /// <summary>Whether the payload arrived masked, which every client frame must be.</summary>
    public bool Masked { get; }

    /// <summary>The unmasked payload.</summary>
    public byte[] Payload { get; }

    /// <summary>Whether this opcode carries control data rather than message data.</summary>
    public bool IsControl => (byte)Opcode >= 0x8;

    /// <summary>
    /// Reads one frame, or returns null when the peer closed the connection between frames. A payload larger than
    /// <paramref name="maxPayloadLength"/> is rejected from the length in the header, before it is read.
    /// </summary>
    public static async Task<Frame?> ReadAsync(Stream stream, int maxPayloadLength, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[2];
        if (!await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        bool final = (header[0] & 0x80) != 0;
        int reservedBits = (header[0] >> 4) & 0x7;
        Opcode opcode = (Opcode)(header[0] & 0x0F);
        bool masked = (header[1] & 0x80) != 0;
        long length = header[1] & 0x7F;

        if (length == 126)
        {
            byte[] extended = new byte[2];
            await ReadExactlyAsync(stream, extended, cancellationToken).ConfigureAwait(false);
            length = BinaryPrimitives.ReadUInt16BigEndian(extended);
        }
        else if (length == 127)
        {
            byte[] extended = new byte[8];
            await ReadExactlyAsync(stream, extended, cancellationToken).ConfigureAwait(false);
            ulong value = BinaryPrimitives.ReadUInt64BigEndian(extended);
            if (value > long.MaxValue)
            {
                throw new WebSocketProtocolException(CloseStatus.ProtocolError, "The payload length does not fit in a signed 64 bit integer.");
            }

            length = (long)value;
        }

        if (length > maxPayloadLength)
        {
            throw new WebSocketProtocolException(CloseStatus.MessageTooBig, $"The frame payload of {length} bytes exceeds the limit of {maxPayloadLength} bytes.");
        }

        byte[] mask = new byte[4];
        if (masked)
        {
            await ReadExactlyAsync(stream, mask, cancellationToken).ConfigureAwait(false);
        }

        byte[] payload = new byte[length];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (masked)
        {
            Unmask(payload, mask);
        }

        return new Frame(final, reservedBits, opcode, masked, payload);
    }

    /// <summary>Builds a server frame, which is never masked, choosing the smallest length encoding that fits.</summary>
    public static byte[] Encode(Opcode opcode, ReadOnlySpan<byte> payload, bool final = true)
    {
        int headerLength = payload.Length < 126 ? 2 : payload.Length <= ushort.MaxValue ? 4 : 10;
        byte[] frame = new byte[headerLength + payload.Length];
        frame[0] = (byte)((final ? 0x80 : 0x00) | (byte)opcode);
        if (payload.Length < 126)
        {
            frame[1] = (byte)payload.Length;
        }
        else if (payload.Length <= ushort.MaxValue)
        {
            frame[1] = 126;
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)payload.Length);
        }
        else
        {
            frame[1] = 127;
            BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(2), (ulong)payload.Length);
        }

        payload.CopyTo(frame.AsSpan(headerLength));
        return frame;
    }

    /// <summary>Builds a close frame carrying a status code and an optional reason.</summary>
    public static byte[] EncodeClose(ushort code, string? reason = null)
    {
        byte[] text = reason is null ? Array.Empty<byte>() : System.Text.Encoding.UTF8.GetBytes(reason);
        byte[] payload = new byte[2 + text.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload, code);
        text.CopyTo(payload.AsSpan(2));
        return Encode(Opcode.Close, payload);
    }

    /// <summary>XORs a payload with its masking key, which both masks and unmasks.</summary>
    public static void Unmask(Span<byte> payload, ReadOnlySpan<byte> mask)
    {
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] ^= mask[i & 3];
        }
    }

    /// <summary>Reads a fixed number of bytes, returning false when the stream ends before the first one.</summary>
    internal static async Task<bool> ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer[read..], cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                if (read == 0)
                {
                    return false;
                }

                throw new WebSocketProtocolException(CloseStatus.ProtocolError, "The connection ended in the middle of a frame.");
            }

            read += count;
        }

        return true;
    }
}
