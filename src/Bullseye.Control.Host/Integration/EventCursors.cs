using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Security;

namespace Bullseye.Control.Host.Integration;

/// <summary>Turns a cursor into the word a program gets, and back.</summary>
public sealed class EventCursors(SecretBox box)
{
    public const string KeyFileName = "event-cursor.key";

    public string Seal(EventCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        string body = string.Create(CultureInfo.InvariantCulture, $"{cursor.Journal}.{cursor.Change}");
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{body}.{Checksum(body)}"));
    }

    public EventCursor? Open(string? text)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (text is null or { Length: 0 or > 256 })
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[256];
        if (Base64Url.DecodeFromChars(text, bytes, out _, out int written) != OperationStatus.Done
            || Encoding.UTF8.GetString(bytes[..written]).Split('.') is not [{ Length: > 0 } journal, var number, _]
            || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long change))
        {
            return null;
        }

        var cursor = new EventCursor(journal, change);
        return string.Equals(Seal(cursor), text, StringComparison.Ordinal) ? cursor : null;
    }

    private static string Checksum(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)).AsSpan(0, 4));
}
