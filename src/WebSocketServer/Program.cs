using System;
using System.Globalization;
using System.Threading.Tasks;
using WebSockets;

WebSocketServerOptions options = ParseOptions(args);
await using WebSocketServer server = new WebSocketServer(options);
server.Start();

Console.WriteLine($"WebSocket server listening on ws://{options.Host}:{server.Port}/");
Console.WriteLine(options.Chat
    ? "Chat mode: text messages are broadcast to every other client. Open www/chat.html to try it from a browser."
    : "Echo mode: every message is sent back to the client that sent it.");
Console.WriteLine($"Maximum message size {options.MaxMessageSize} bytes, keepalive {(options.PingInterval > TimeSpan.Zero ? $"every {options.PingInterval.TotalSeconds:0.#}s" : "off")}.");
Console.WriteLine("Press Ctrl+C to stop.");

TaskCompletionSource stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.TrySetResult();
};

await stop.Task;
await server.StopAsync();
Console.WriteLine("Stopped.");

static WebSocketServerOptions ParseOptions(string[] args)
{
    WebSocketServerOptions options = new WebSocketServerOptions();
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--chat":
                options.Chat = true;
                break;
            case "--host" when i + 1 < args.Length:
                options.Host = args[++i];
                break;
            case "--port" when i + 1 < args.Length:
                options.Port = int.Parse(args[++i], CultureInfo.InvariantCulture);
                break;
            case "--max-message-size" when i + 1 < args.Length:
                options.MaxMessageSize = int.Parse(args[++i], CultureInfo.InvariantCulture);
                break;
            case "--ping-interval" when i + 1 < args.Length:
                options.PingInterval = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture));
                break;
            case "--pong-timeout" when i + 1 < args.Length:
                options.PongTimeout = TimeSpan.FromSeconds(double.Parse(args[++i], CultureInfo.InvariantCulture));
                break;
            default:
                Console.Error.WriteLine($"usage: WebSocketServer [--host ADDRESS] [--port PORT] [--chat] [--max-message-size BYTES] [--ping-interval SECONDS] [--pong-timeout SECONDS]");
                Environment.Exit(1);
                break;
        }
    }

    return options;
}
