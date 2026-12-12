using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WebSockets;

/// <summary>The HTTP request a client sends to open a WebSocket connection.</summary>
public sealed class UpgradeRequest
{
    internal UpgradeRequest(string method, string target, string version, Dictionary<string, string> headers)
    {
        Method = method;
        Target = target;
        Version = version;
        Headers = headers;
    }

    /// <summary>The request method.</summary>
    public string Method { get; }

    /// <summary>The request target.</summary>
    public string Target { get; }

    /// <summary>The HTTP version from the request line.</summary>
    public string Version { get; }

    /// <summary>The headers, with names compared case-insensitively.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>Returns a header value, or null when the header is absent.</summary>
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;

    /// <summary>Whether a header is present and contains a token, compared case-insensitively.</summary>
    public bool HeaderContains(string name, string token)
    {
        string? value = Header(name);
        if (value is null)
        {
            return false;
        }

        foreach (string part in value.Split(','))
        {
            if (part.Trim().Equals(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>The reply to an upgrade request.</summary>
public sealed class HandshakeResponse
{
    internal HandshakeResponse(int statusCode, string reasonPhrase, bool upgraded, params (string Name, string Value)[] headers)
    {
        StatusCode = statusCode;
        ReasonPhrase = reasonPhrase;
        Upgraded = upgraded;
        Headers = headers;
    }

    /// <summary>The HTTP status code.</summary>
    public int StatusCode { get; }

    /// <summary>The HTTP reason phrase.</summary>
    public string ReasonPhrase { get; }

    /// <summary>Whether the connection switches to the WebSocket protocol.</summary>
    public bool Upgraded { get; }

    /// <summary>The response headers, in the order they are sent.</summary>
    public IReadOnlyList<(string Name, string Value)> Headers { get; }

    /// <summary>Serialises the response, including the blank line that ends it.</summary>
    public byte[] ToBytes()
    {
        StringBuilder builder = new StringBuilder();
        builder.Append("HTTP/1.1 ").Append(StatusCode).Append(' ').Append(ReasonPhrase).Append("\r\n");
        foreach ((string name, string value) in Headers)
        {
            builder.Append(name).Append(": ").Append(value).Append("\r\n");
        }

        builder.Append("\r\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }
}

/// <summary>Reads and answers the HTTP upgrade request that opens a WebSocket connection.</summary>
public static class Handshake
{
    /// <summary>The GUID RFC 6455 appends to the client's key.</summary>
    public const string AcceptGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    /// <summary>Computes the Sec-WebSocket-Accept value for a client's Sec-WebSocket-Key.</summary>
    public static string AcceptKey(string key)
    {
        byte[] hash = SHA1.HashData(Encoding.ASCII.GetBytes(key + AcceptGuid));
        return Convert.ToBase64String(hash);
    }

    /// <summary>
    /// Reads the request up to the blank line that ends its headers, or returns null when the connection ended
    /// first. A request larger than <paramref name="maxBytes"/> is rejected rather than buffered without limit.
    /// </summary>
    public static async Task<UpgradeRequest?> ReadAsync(Stream stream, int maxBytes = 8192, CancellationToken cancellationToken = default)
    {
        byte[] buffer = new byte[maxBytes];
        int length = 0;
        byte[] single = new byte[1];
        while (length < buffer.Length)
        {
            if (!await Frame.ReadExactlyAsync(stream, single, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            buffer[length++] = single[0];
            if (length >= 4 && buffer[length - 4] == '\r' && buffer[length - 3] == '\n' && buffer[length - 2] == '\r' && buffer[length - 1] == '\n')
            {
                return Parse(Encoding.ASCII.GetString(buffer, 0, length));
            }
        }

        throw new WebSocketProtocolException(CloseStatus.ProtocolError, $"The upgrade request is larger than {maxBytes} bytes.");
    }

    /// <summary>Answers the request, either upgrading the connection or explaining why it will not.</summary>
    public static HandshakeResponse Evaluate(UpgradeRequest request)
    {
        if (!request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) || !request.Version.Equals("HTTP/1.1", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest();
        }

        if (!request.HeaderContains("Upgrade", "websocket") || !request.HeaderContains("Connection", "upgrade"))
        {
            return BadRequest();
        }

        string? version = request.Header("Sec-WebSocket-Version");
        if (version is null)
        {
            return BadRequest();
        }

        if (!version.Trim().Equals("13", StringComparison.Ordinal))
        {
            return new HandshakeResponse(426, "Upgrade Required", upgraded: false, ("Sec-WebSocket-Version", "13"));
        }

        string? key = request.Header("Sec-WebSocket-Key");
        if (key is null || !IsValidKey(key.Trim()))
        {
            return BadRequest();
        }

        return new HandshakeResponse(
            101,
            "Switching Protocols",
            upgraded: true,
            ("Upgrade", "websocket"),
            ("Connection", "Upgrade"),
            ("Sec-WebSocket-Accept", AcceptKey(key.Trim())));
    }

    private static HandshakeResponse BadRequest() => new HandshakeResponse(400, "Bad Request", upgraded: false);

    private static bool IsValidKey(string key)
    {
        Span<byte> decoded = stackalloc byte[24];
        return Convert.TryFromBase64String(key, decoded, out int written) && written == 16;
    }

    private static UpgradeRequest Parse(string text)
    {
        string[] lines = text.Split("\r\n", StringSplitOptions.None);
        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3)
        {
            throw new WebSocketProtocolException(CloseStatus.ProtocolError, "The request line does not have three parts.");
        }

        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string name = lines[i][..colon].Trim();
            string value = lines[i][(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out string? existing) ? existing + ", " + value : value;
        }

        return new UpgradeRequest(requestLine[0], requestLine[1], requestLine[2], headers);
    }
}
