using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WebSockets;

namespace WebSocketServer.Tests;

// A WebSocket client written straight on top of TCP, so the tests control every byte on the wire.
public sealed class TestClient : IAsyncDisposable
{
    private static readonly byte[] s_mask = { 0x37, 0xfa, 0x21, 0x3d };
    private static readonly TimeSpan s_defaultTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;

    private TestClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public static async Task<TestClient> ConnectRawAsync(int port)
    {
        TcpClient tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        return new TestClient(tcp);
    }

    public static async Task<TestClient> ConnectAsync(int port, string path = "/")
    {
        TestClient client = await ConnectRawAsync(port);
        await client.SendAsync(Encoding.ASCII.GetBytes(
            $"GET {path} HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Version: 13\r\n" +
            "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n"));
        return client;
    }

    public async Task<string> ReadHandshakeAsync(TimeSpan? timeout = null)
    {
        StringBuilder builder = new StringBuilder();
        byte[] single = new byte[1];
        while (true)
        {
            int read = await ReadAsync(single, timeout).ConfigureAwait(false);
            if (read == 0)
            {
                return builder.ToString();
            }

            builder.Append((char)single[0]);
            string text = builder.ToString();
            if (text.EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }
    }

    public async Task<HttpUpgradeResponse> UpgradeAsync()
    {
        string response = await ReadHandshakeAsync().ConfigureAwait(false);
        return new HttpUpgradeResponse(response);
    }

    public Task SendAsync(byte[] bytes) => _stream.WriteAsync(bytes).AsTask();

    public Task SendFrameAsync(Opcode opcode, byte[] payload, bool masked = true, bool final = true, int reservedBits = 0) =>
        SendAsync(BuildFrame(opcode, payload, masked, final, reservedBits));

    public async Task<Frame?> ReadFrameAsync(TimeSpan? timeout = null)
    {
        using CancellationTokenSource source = new CancellationTokenSource(timeout ?? s_defaultTimeout);
        try
        {
            return await Frame.ReadAsync(_stream, 1024 * 1024, source.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<byte[]> ReadRawAsync(int count, TimeSpan? timeout = null)
    {
        byte[] buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int current = await ReadAsync(buffer.AsMemory(read), timeout).ConfigureAwait(false);
            if (current == 0)
            {
                throw new IOException($"The connection ended after {read} of {count} bytes.");
            }

            read += current;
        }

        return buffer;
    }

    // Returns true when the peer closed the connection within the timeout.
    public async Task<bool> WaitForCloseAsync(TimeSpan? timeout = null)
    {
        byte[] single = new byte[1];
        try
        {
            int read = await ReadAsync(single, timeout ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return read == 0;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public void Abort() => _tcp.Dispose();

    public ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }

    public static byte[] BuildFrame(Opcode opcode, byte[] payload, bool masked = true, bool final = true, int reservedBits = 0)
    {
        int headerLength = payload.Length < 126 ? 2 : payload.Length <= ushort.MaxValue ? 4 : 10;
        int maskLength = masked ? 4 : 0;
        byte[] frame = new byte[headerLength + maskLength + payload.Length];
        frame[0] = (byte)((final ? 0x80 : 0x00) | (reservedBits << 4) | (byte)opcode);
        frame[1] = (byte)((masked ? 0x80 : 0x00) | (payload.Length < 126 ? payload.Length : payload.Length <= ushort.MaxValue ? 126 : 127));
        if (payload.Length < 126)
        {
            // The length is already in the second byte.
        }
        else if (payload.Length <= ushort.MaxValue)
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)payload.Length);
        }
        else
        {
            BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(2), (ulong)payload.Length);
        }

        if (masked)
        {
            s_mask.CopyTo(frame.AsSpan(headerLength));
            for (int i = 0; i < payload.Length; i++)
            {
                frame[headerLength + 4 + i] = (byte)(payload[i] ^ s_mask[i & 3]);
            }
        }
        else
        {
            payload.CopyTo(frame.AsSpan(headerLength));
        }

        return frame;
    }

    public static byte[] ClosePayload(ushort code, string? reason = null)
    {
        byte[] text = reason is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(reason);
        byte[] payload = new byte[2 + text.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload, code);
        text.CopyTo(payload.AsSpan(2));
        return payload;
    }

    public static ushort CloseCodeOf(Frame frame) => BinaryPrimitives.ReadUInt16BigEndian(frame.Payload);

    private async Task<int> ReadAsync(Memory<byte> buffer, TimeSpan? timeout)
    {
        using CancellationTokenSource source = new CancellationTokenSource(timeout ?? s_defaultTimeout);
        try
        {
            return await _stream.ReadAsync(buffer, source.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("The peer did not send anything in time.");
        }
    }
}

public sealed class HttpUpgradeResponse
{
    public HttpUpgradeResponse(string text)
    {
        Text = text;
        string[] lines = text.Split("\r\n");
        string[] status = lines[0].Split(' ');
        StatusCode = status.Length > 1 ? int.Parse(status[1]) : 0;
    }

    public string Text { get; }

    public int StatusCode { get; }

    public bool Contains(string header) => Text.Contains(header, StringComparison.OrdinalIgnoreCase);
}
