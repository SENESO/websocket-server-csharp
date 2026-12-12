using System;
using System.Text;
using System.Threading.Tasks;
using WebSockets;
using Xunit;

namespace WebSocketServer.Tests;

public class ProtocolErrorTests : ServerTest
{
    protected override void Configure(WebSocketServerOptions options) => options.MaxMessageSize = 1024;

    [Fact]
    public async Task Rejects_an_unmasked_frame()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hello"), masked: false);

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_frame_with_a_reserved_bit_set()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hello"), reservedBits: 0x4);

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_an_opcode_that_is_not_defined()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync((Opcode)0x3, Array.Empty<byte>());

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_fragmented_control_frame()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Ping, Encoding.UTF8.GetBytes("Hello"), final: false);

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_control_frame_longer_than_125_bytes()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Ping, new byte[126]);

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_continuation_with_no_message_in_progress()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Continuation, Encoding.UTF8.GetBytes("lo"));

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_new_message_while_a_fragmented_one_is_open()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("Hel"), final: false);
        await client.SendFrameAsync(Opcode.Text, Encoding.UTF8.GetBytes("lo"));

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_close_frame_with_a_one_byte_payload()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Close, new byte[] { 0x03 });

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_close_status_code_that_may_not_be_sent()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Close, TestClient.ClosePayload(1005));

        await ExpectCloseAsync(client, CloseStatus.ProtocolError);
    }

    [Fact]
    public async Task Rejects_a_close_reason_that_is_not_utf8()
    {
        await using TestClient client = await ConnectAsync();
        byte[] payload = { 0x03, 0xe8, 0xff, 0xfe };

        await client.SendFrameAsync(Opcode.Close, payload);

        await ExpectCloseAsync(client, CloseStatus.InvalidPayload);
    }

    [Fact]
    public async Task Rejects_a_text_message_that_is_not_utf8()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, new byte[] { 0xce, 0xba, 0xff });

        await ExpectCloseAsync(client, CloseStatus.InvalidPayload);
    }

    [Fact]
    public async Task Rejects_a_message_that_ends_inside_a_character()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Text, new byte[] { 0xce });

        await ExpectCloseAsync(client, CloseStatus.InvalidPayload);
    }

    [Fact]
    public async Task Rejects_a_frame_over_the_limit_from_its_header_alone()
    {
        await using TestClient client = await ConnectAsync();

        // A masked text frame that claims 2000 bytes. The server must answer before the payload arrives.
        await client.SendAsync(new byte[] { 0x81, 0xfe, 0x07, 0xd0, 0x37, 0xfa, 0x21, 0x3d });

        await ExpectCloseAsync(client, CloseStatus.MessageTooBig);
    }

    [Fact]
    public async Task Rejects_a_reassembled_message_over_the_limit()
    {
        await using TestClient client = await ConnectAsync();

        await client.SendFrameAsync(Opcode.Binary, new byte[800], final: false);
        await client.SendFrameAsync(Opcode.Continuation, new byte[800]);

        await ExpectCloseAsync(client, CloseStatus.MessageTooBig);
    }

    private static async Task ExpectCloseAsync(TestClient client, ushort code)
    {
        Frame frame = (await client.ReadFrameAsync())!;

        Assert.Equal(Opcode.Close, frame.Opcode);
        Assert.Equal(code, TestClient.CloseCodeOf(frame));
        Assert.True(await client.WaitForCloseAsync());
    }
}
