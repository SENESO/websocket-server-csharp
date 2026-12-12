using System;
using System.Threading.Tasks;
using WebSockets;
using Xunit;

namespace WebSocketServer.Tests;

public abstract class ServerTest : IAsyncLifetime
{
    protected WebSocketServerOptions Options { get; } = new WebSocketServerOptions
    {
        Port = 0,
        PingInterval = TimeSpan.Zero,
    };

    protected WebSockets.WebSocketServer Server { get; private set; } = null!;

    public Task InitializeAsync()
    {
        Configure(Options);
        Server = new WebSockets.WebSocketServer(Options);
        Server.Start();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await Server.DisposeAsync();

    protected virtual void Configure(WebSocketServerOptions options)
    {
    }

    protected async Task<TestClient> ConnectAsync()
    {
        TestClient client = await TestClient.ConnectAsync(Server.Port);
        HttpUpgradeResponse response = await client.UpgradeAsync();
        Assert.Equal(101, response.StatusCode);
        return client;
    }
}
