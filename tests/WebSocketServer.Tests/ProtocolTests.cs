using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using WebSockets;
using Xunit;

namespace WebSocketServer.Tests;

public class FrameTests
{
    [Fact]
    public async Task Reads_the_masked_hello_frame_from_the_rfc()
    {
        byte[] bytes = { 0x81, 0x85, 0x37, 0xfa, 0x21, 0x3d, 0x7f, 0x9f, 0x4d, 0x51, 0x58 };

        Frame frame = (await Frame.ReadAsync(new MemoryStream(bytes), 1024))!;

        Assert.True(frame.Final);
        Assert.Equal(Opcode.Text, frame.Opcode);
        Assert.True(frame.Masked);
        Assert.Equal("Hello", Encoding.UTF8.GetString(frame.Payload));
    }

    [Fact]
    public void Encodes_the_unmasked_hello_frame_from_the_rfc()
    {
        byte[] encoded = Frame.Encode(Opcode.Text, Encoding.UTF8.GetBytes("Hello"));

        Assert.Equal(new byte[] { 0x81, 0x05, 0x48, 0x65, 0x6c, 0x6c, 0x6f }, encoded);
    }

    [Fact]
    public void Chooses_the_16_bit_length_for_a_200_byte_payload()
    {
        byte[] encoded = Frame.Encode(Opcode.Binary, new byte[200]);

        Assert.Equal(0x82, encoded[0]);
        Assert.Equal(126, encoded[1]);
        Assert.Equal(200, (encoded[2] << 8) | encoded[3]);
        Assert.Equal(204, encoded.Length);
    }

    [Fact]
    public void Chooses_the_64_bit_length_for_a_70000_byte_payload()
    {
        byte[] encoded = Frame.Encode(Opcode.Binary, new byte[70000]);

        Assert.Equal(127, encoded[1]);
        Assert.Equal(70000UL, ((ulong)encoded[2] << 56) | ((ulong)encoded[3] << 48) | ((ulong)encoded[4] << 40) | ((ulong)encoded[5] << 32) | ((ulong)encoded[6] << 24) | ((ulong)encoded[7] << 16) | ((ulong)encoded[8] << 8) | encoded[9]);
        Assert.Equal(70010, encoded.Length);
    }

    [Fact]
    public async Task Returns_null_when_the_stream_is_empty()
    {
        Assert.Null(await Frame.ReadAsync(new MemoryStream(Array.Empty<byte>()), 1024));
    }

    [Fact]
    public async Task Rejects_a_payload_over_the_limit_from_the_header_alone()
    {
        // A text frame claiming 1000 bytes, with no payload behind it. The limit is 512, so the server must reject
        // it without waiting for the payload to arrive.
        byte[] header = { 0x81, 0x7e, 0x03, 0xe8 };

        WebSocketProtocolException error = await Assert.ThrowsAsync<WebSocketProtocolException>(
            () => Frame.ReadAsync(new MemoryStream(header), 512));

        Assert.Equal(CloseStatus.MessageTooBig, error.CloseCode);
    }

    [Fact]
    public async Task Rejects_a_frame_that_ends_in_the_middle_of_the_payload()
    {
        byte[] partial = { 0x81, 0x05, 0x48, 0x65 };

        WebSocketProtocolException error = await Assert.ThrowsAsync<WebSocketProtocolException>(
            () => Frame.ReadAsync(new MemoryStream(partial), 1024));

        Assert.Equal(CloseStatus.ProtocolError, error.CloseCode);
    }

    [Fact]
    public void Unmasks_with_the_rfc_example_key()
    {
        byte[] payload = { 0x7f, 0x9f, 0x4d, 0x51, 0x58 };

        Frame.Unmask(payload, new byte[] { 0x37, 0xfa, 0x21, 0x3d });

        Assert.Equal("Hello", Encoding.UTF8.GetString(payload));
    }

    [Fact]
    public void Encodes_a_close_frame_with_its_status_code()
    {
        byte[] encoded = Frame.EncodeClose(1000);

        Assert.Equal(new byte[] { 0x88, 0x02, 0x03, 0xe8 }, encoded);
    }
}

public class HandshakeTests
{
    [Fact]
    public void Computes_the_accept_key_from_the_rfc_example()
    {
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", Handshake.AcceptKey("dGhlIHNhbXBsZSBub25jZQ=="));
    }

    [Fact]
    public async Task Upgrades_a_valid_request()
    {
        UpgradeRequest request = await ReadAsync(ValidRequest());

        HandshakeResponse response = Handshake.Evaluate(request);

        Assert.True(response.Upgraded);
        Assert.Equal(101, response.StatusCode);
        Assert.Contains("Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", Encoding.ASCII.GetString(response.ToBytes()));
    }

    [Fact]
    public async Task Rejects_a_plain_http_request()
    {
        UpgradeRequest request = await ReadAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n");

        Assert.Equal(400, Handshake.Evaluate(request).StatusCode);
    }

    [Fact]
    public async Task Rejects_a_request_without_a_key()
    {
        UpgradeRequest request = await ReadAsync(ValidRequest().Replace("Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n", string.Empty));

        Assert.Equal(400, Handshake.Evaluate(request).StatusCode);
    }

    [Fact]
    public async Task Rejects_a_key_that_is_not_16_bytes()
    {
        UpgradeRequest request = await ReadAsync(ValidRequest().Replace("dGhlIHNhbXBsZSBub25jZQ==", "c2hvcnQ="));

        Assert.Equal(400, Handshake.Evaluate(request).StatusCode);
    }

    [Fact]
    public async Task Asks_for_version_13_when_the_client_asks_for_another()
    {
        UpgradeRequest request = await ReadAsync(ValidRequest().Replace("Sec-WebSocket-Version: 13", "Sec-WebSocket-Version: 8"));

        HandshakeResponse response = Handshake.Evaluate(request);

        Assert.Equal(426, response.StatusCode);
        Assert.Contains(("Sec-WebSocket-Version", "13"), response.Headers);
    }

    [Fact]
    public async Task Rejects_a_method_other_than_get()
    {
        UpgradeRequest request = await ReadAsync(ValidRequest().Replace("GET /chat HTTP/1.1", "POST /chat HTTP/1.1"));

        Assert.Equal(400, Handshake.Evaluate(request).StatusCode);
    }

    [Fact]
    public async Task Compares_header_names_and_values_case_insensitively()
    {
        string request = ValidRequest()
            .Replace("Upgrade: websocket", "upgrade: WebSocket")
            .Replace("Connection: Upgrade", "connection: keep-alive, upgrade");

        Assert.True(Handshake.Evaluate(await ReadAsync(request)).Upgraded);
    }

    [Fact]
    public async Task Reads_the_request_line_and_headers()
    {
        UpgradeRequest request = await ReadAsync(ValidRequest());

        Assert.Equal("GET", request.Method);
        Assert.Equal("/chat", request.Target);
        Assert.Equal("HTTP/1.1", request.Version);
        Assert.Equal("websocket", request.Header("upgrade"));
    }

    [Fact]
    public async Task Returns_null_when_the_connection_ends_before_the_request()
    {
        Assert.Null(await Handshake.ReadAsync(new MemoryStream(Array.Empty<byte>())));
    }

    private static string ValidRequest() =>
        "GET /chat HTTP/1.1\r\n" +
        "Host: localhost\r\n" +
        "Upgrade: websocket\r\n" +
        "Connection: Upgrade\r\n" +
        "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
        "Sec-WebSocket-Version: 13\r\n\r\n";

    private static async Task<UpgradeRequest> ReadAsync(string request) =>
        (await Handshake.ReadAsync(new MemoryStream(Encoding.ASCII.GetBytes(request))))!;
}

public class Utf8ValidatorTests
{
    [Fact]
    public void Accepts_ascii()
    {
        Utf8Validator validator = new Utf8Validator();

        Assert.True(validator.Append(Encoding.UTF8.GetBytes("Hello")));
        Assert.True(validator.Complete());
    }

    [Fact]
    public void Accepts_the_greek_word_from_the_challenge()
    {
        Utf8Validator validator = new Utf8Validator();

        Assert.True(validator.Append(new byte[] { 0xce, 0xba, 0xe1, 0xbd, 0xb9, 0xcf, 0x83, 0xce, 0xbc, 0xce, 0xb5 }));
        Assert.True(validator.Complete());
    }

    [Fact]
    public void Rejects_a_byte_that_cannot_appear_in_utf8()
    {
        Utf8Validator validator = new Utf8Validator();

        Assert.False(validator.Append(new byte[] { 0xce, 0xba, 0xff }));
    }

    [Fact]
    public void Accepts_a_character_split_across_two_fragments()
    {
        Utf8Validator validator = new Utf8Validator();

        Assert.True(validator.Append(new byte[] { 0xce }));
        Assert.True(validator.Append(new byte[] { 0xba }));
        Assert.True(validator.Complete());
    }

    [Fact]
    public void Rejects_a_message_that_ends_inside_a_character()
    {
        Utf8Validator validator = new Utf8Validator();

        Assert.True(validator.Append(new byte[] { 0xce }));
        Assert.False(validator.Complete());
    }
}
