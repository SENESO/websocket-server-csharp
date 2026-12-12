using System;
using System.Text;
using System.Threading.Tasks;
using WebSockets;
using Xunit;

namespace WebSocketServer.Tests;

public class EchoTests : ServerTest
{
    [Fact]
    public async Task Echoes_a_text_message()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hello"));
        Frame frame = (await client.ReadFrameAsync())!;

        Assert.Equal(Opcode.Text, frame.Opcode);
        Assert.Equal("Hello", Encoding.UTF8.GetString(frame.Payload));
    }

    [Fact]
    public async Task Echoes_a_binary_message()
    {
        await using TestClient client = await ConnectAsync();
        byte[] payload = { 0x00, 0x01, 0xff, 0xfe };

        await client.SendFrameAsync(Opcode.Binary, payload);
        Frame frame = (await client.ReadFrameAsync())!;

        Assert.Equal(Opcode.Binary, frame.Opcode);
        Assert.Equal(payload, frame.Payload);
    }

    [Fact]
    public async Task Echoes_a_message_large_enough_for_the_64_bit_length()
    {
        await using TestClient client = await ConnectAsync();
        byte[] payload = new byte[70000];
        Random.Shared.NextBytes(payload);

        await client.SendFrameAsync(Opcode.Binary, payload);
        Frame frame = (await client.ReadFrameAsync(TimeSpan.FromSeconds(15)))!;

        Assert.Equal(payload, frame.Payload);
    }

    [Fact]
    public async Task Answers_a_ping_with_a_pong_carrying_the_same_payload()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Ping, Encoding.UTF8.GetBytes("Hello"));
        Frame frame = (await client.ReadFrameAsync())!;

        Assert.Equal(Opcode.Pong, frame.Opcode);
        Assert.Equal("Hello", Encoding.UTF8.GetString(frame.Payload));
    }

    [Fact]
    public async Task Sends_nothing_in_answer_to_an_unsolicited_pong()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Pong, Array.Empty<byte>());
        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hello"));

        Frame frame = (await client.ReadFrameAsync())!;
        Assert.Equal(Opcode.Text, frame.Opcode);
        Assert.Equal("Hello", Encoding.UTF8.GetString(frame.Payload));
        Assert.Null(await client.ReadFrameAsync(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task Reassembles_a_fragmented_text_message()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hel"), final: false);
        await client.SendFrameAsync(Opcode.Continuation, Encoding.UTF8.GetBytes("lo"));

        Frame frame = (await client.ReadFrameAsync())!;
        Assert.Equal(Opcode.Text, frame.Opcode);
        Assert.Equal("Hello", Encoding.UTF8.GetString(frame.Payload));
    }

    [Fact]
    public async Task Answers_a_ping_between_the_fragments_of_a_message()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hel"), final: false);
        await client.SendFrameAsync(Opcode.Ping, Encoding.UTF8.GetBytes("Hello"));
        await client.SendFrameAsync(Opcode.Continuation, Encoding.UTF8.GetBytes("lo"));

        Frame pong = (await client.ReadFrameAsync())!;
        Frame echo = (await client.ReadFrameAsync())!;

        Assert.Equal(Opcode.Pong, pong.Opcode);
        Assert.Equal(Opcode.Text, echo.Opcode);
        Assert.Equal("Hello", Encoding.UTF8.GetString(echo.Payload));
    }

    [Fact]
    public async Task Accepts_a_character_split_across_two_fragments()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, new byte[] { 0xce }, final: false);
        await client.SendFrameAsync(Opcode.Continuation, new byte[] { 0xba });

        Frame frame = (await client.ReadFrameAsync())!;
        Assert.Equal("κ", Encoding.UTF8.GetString(frame.Payload));
    }

    [Fact]
    public async Task Completes_the_closing_handshake()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Close, TestClient.ClosePayload(1000));
        Frame frame = (await client.ReadFrameAsync())!;

        Assert.Equal(Opcode.Close, frame.Opcode);
        Assert.Equal(CloseStatus.Normal, TestClient.CloseCodeOf(frame));
        Assert.True(await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Answers_an_empty_close_frame_with_1000()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Close, Array.Empty<byte>());
        Frame frame = (await client.ReadFrameAsync())!;

        Assert.Equal(CloseStatus.Normal, TestClient.CloseCodeOf(frame));
    }

    [Fact]
    public async Task Reads_a_frame_that_arrives_one_byte_at_a_time()
    {
        await using TestClient client = await ConnectAsync();
        byte[] frame = TestClient.BuildFrame(Opcode.Text, Encoding.UTF8.GetBytes("Hello"));

        foreach (byte value in frame)
        {
            await client.SendAsync(new[] { value });
            await Task.Delay(5);
        }

        Frame echo = (await client.ReadFrameAsync())!;
        Assert.Equal("Hello", Encoding.UTF8.GetString(echo.Payload));
    }

    [Fact]
    public async Task Keeps_serving_when_a_client_disappears_mid_frame()
    {
        await using TestClient first = await ConnectAsync();
        byte[] frame = TestClient.BuildFrame(Opcode.Text, Encoding.UTF8.GetBytes("Hello"));
        await first.SendAsync(frame[..5]);
        first.Abort();

        await using TestClient second = await ConnectAsync();
        await second.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("still here"));

        Frame echo = (await second.ReadFrameAsync())!;
        Assert.Equal("still here", Encoding.UTF8.GetString(echo.Payload));
    }

    [Fact]
    public async Task Serves_many_clients_at_the_same_time()
    {
        const int Clients = 20;
        TestClient[] clients = new TestClient[Clients];
        try
        {
            for (int i = 0; i < Clients; i++)
            {
                clients[i] = await ConnectAsync();
            }

            Task[] sends = new Task[Clients];
            for (int i = 0; i < Clients; i++)
            {
                int index = i;
                sends[i] = Task.Run(async () =>
                {
                    await clients[index].SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes($"client {index}"));
                });
            }

            await Task.WhenAll(sends);

            for (int i = 0; i < Clients; i++)
            {
                Frame echo = (await clients[i].ReadFrameAsync(TimeSpan.FromSeconds(10)))!;
                Assert.Equal($"client {i}", Encoding.UTF8.GetString(echo.Payload));
            }
        }
        finally
        {
            foreach (TestClient client in clients)
            {
                if (client is not null)
                {
                    await client.DisposeAsync();
                }
            }
        }
    }
}

public class HandshakeIntegrationTests : ServerTest
{
    [Fact]
    public async Task Rejects_a_plain_http_request_with_400()
    {
        await using TestClient client = await TestClient.ConnectRawAsync(Server.Port);
        await client.SendAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n"));

        HttpUpgradeResponse response = await client.UpgradeAsync();

        Assert.Equal(400, response.StatusCode);
    }

    [Fact]
    public async Task Asks_for_version_13_with_426()
    {
        await using TestClient client = await TestClient.ConnectRawAsync(Server.Port);
        await client.SendAsync(Encoding.ASCII.GetBytes(
            "GET / HTTP/1.1\r\nHost: localhost\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
            "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 8\r\n\r\n"));

        HttpUpgradeResponse response = await client.UpgradeAsync();

        Assert.Equal(426, response.StatusCode);
        Assert.Contains("Sec-WebSocket-Version: 13", response.Text);
    }

    [Fact]
    public async Task Rejects_a_request_without_an_upgrade_header()
    {
        await using TestClient client = await TestClient.ConnectRawAsync(Server.Port);
        await client.SendAsync(Encoding.ASCII.GetBytes(
            "GET / HTTP/1.1\r\nHost: localhost\r\nConnection: Upgrade\r\n" +
            "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n"));

        Assert.Equal(400, (await client.UpgradeAsync()).StatusCode);
    }
}
