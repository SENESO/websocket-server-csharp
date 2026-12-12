using System;
using System.Buffers;
using System.Text;

namespace WebSockets;

/// <summary>
/// Validates the UTF-8 of a text message as its fragments arrive, so a character split across two fragments is
/// still accepted and a broken sequence is rejected at the byte it breaks on.
/// </summary>
public sealed class Utf8Validator
{
    private readonly byte[] _pending = new byte[4];
    private int _pendingLength;

    /// <summary>Validates the next chunk of the message.</summary>
    public bool Append(ReadOnlySpan<byte> bytes)
    {
        if (_pendingLength == 0)
        {
            return Validate(bytes);
        }

        // A character straddled the previous fragment. Join the two and validate from the start of that character.
        byte[] combined = new byte[_pendingLength + bytes.Length];
        _pending.AsSpan(0, _pendingLength).CopyTo(combined);
        bytes.CopyTo(combined.AsSpan(_pendingLength));
        _pendingLength = 0;
        return Validate(combined);
    }

    /// <summary>Validates that the message did not end in the middle of a character.</summary>
    public bool Complete() => _pendingLength == 0;

    private bool Validate(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            OperationStatus status = Rune.DecodeFromUtf8(bytes, out _, out int consumed);
            if (status == OperationStatus.Done)
            {
                bytes = bytes[consumed..];
                continue;
            }

            if (status == OperationStatus.InvalidData)
            {
                return false;
            }

            if (bytes.Length > 3)
            {
                return false;
            }

            bytes.CopyTo(_pending);
            _pendingLength = bytes.Length;
            return true;
        }

        return true;
    }
}
