using System;
using System.Text;
using System.Threading.Tasks;
using WebSockets;
using Xunit;

namespace WebSocketServer.Tests;

public class ChatTests : ServerTest
{
    protected override void Configure(WebSocketServerOptions options) => options.Chat = true;

    [Fact]
    public async Task Broadcasts_a_message_to_every_other_client()
    {
        await using TestClient sender = await ConnectAsync();
        await using TestClient second = await ConnectAsync();
        await using TestClient third = await ConnectAsync();

        await sender.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("hello everyone"));

        Assert.Equal("hello everyone", Encoding.UTF8.GetString((await second.ReadFrameAsync())!.Payload));
        Assert.Equal("hello everyone", Encoding.UTF8.GetString((await third.ReadFrameAsync())!.Payload));
        Assert.Null(await sender.ReadFrameAsync(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task Keeps_broadcasting_when_a_client_leaves()
    {
        await using TestClient sender = await ConnectAsync();
        await using TestClient leaving = await ConnectAsync();
        await using TestClient staying = await ConnectAsync();

        leaving.Abort();
        await Task.Delay(100);
        await sender.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("still here"));

        Assert.Equal("still here", Encoding.UTF8.GetString((await staying.ReadFrameAsync())!.Payload));
    }
}

public class KeepaliveTests : ServerTest
{
    protected override void Configure(WebSocketServerOptions options)
    {
        options.PingInterval = TimeSpan.FromMilliseconds(200);
        options.PongTimeout = TimeSpan.FromMilliseconds(200);
    }

    [Fact]
    public async Task Pings_a_client_that_has_been_idle()
    {
        await using TestClient client = await ConnectAsync();

        Frame frame = (await client.ReadFrameAsync(TimeSpan.FromSeconds(3)))!;

        Assert.Equal(Opcode.Ping, frame.Opcode);
    }

    [Fact]
    public async Task Drops_a_client_that_never_answers_a_ping()
    {
        await using TestClient client = await ConnectAsync();

        // The server pings first and then closes once the pong never arrives, so read past the pings.
        bool closed = false;
        for (int i = 0; i < 20 && !closed; i++)
        {
            Frame? frame = await client.ReadFrameAsync(TimeSpan.FromSeconds(3));
            closed = frame is null || frame.Opcode == Opcode.Close;
        }

        Assert.True(closed, "The server did not close a connection that stopped answering pings.");
    }

    [Fact]
    public async Task Keeps_a_client_that_answers_pings()
    {
        await using TestClient client = await ConnectAsync();

        for (int i = 0; i < 4; i++)
        {
            Frame ping = (await client.ReadFrameAsync(TimeSpan.FromSeconds(3)))!;
            Assert.Equal(Opcode.Ping, ping.Opcode);
            await client.SendFrameAsync(Opcode.Pong, ping.Payload);
        }

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("still connected"));

        Assert.Equal("still connected", Encoding.UTF8.GetString((await client.ReadFrameAsync(TimeSpan.FromSeconds(3)))!.Payload));
    }
}
