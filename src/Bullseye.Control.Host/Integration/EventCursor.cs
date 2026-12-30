using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// Where a program stopped reading the changes of events: the journal it read and the number of the last change it has. Outside it is one
/// opaque word (<see cref="ToString"/>), which a program keeps and sends back as it is.
/// </summary>
/// <remarks>
/// The word carries a checksum, so that one cut or edited reads as none instead of as another place in the journal. It is no secret and
/// proves nothing: a cursor opens nothing that the token does not.
/// </remarks>
public sealed record EventCursor(string Journal, long Change)
{
    /// <summary>The longest word that is looked at. A cursor is far shorter.</summary>
    private const int MostCharacters = 256;

    private const char Separator = '.';
    private const string ChecksumOver = "bullseye-cursor:";
    private const int ChecksumBytes = 4;

    /// <summary>The cursor as a program gets it, fit for an address as it is.</summary>
    public override string ToString()
    {
        string body = string.Create(CultureInfo.InvariantCulture, $"{Journal}{Separator}{Change}");
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{body}{Separator}{Checksum(body)}"));
    }

    /// <summary>The cursor a program sent back; null for anything <see cref="ToString"/> did not make.</summary>
    public static EventCursor? Read(string? text)
    {
        if (text is null or { Length: 0 or > MostCharacters })
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[MostCharacters];
        if (Base64Url.DecodeFromChars(text, bytes, out _, out int written) != OperationStatus.Done)
        {
            return null;
        }

        string[] parts = Encoding.UTF8.GetString(bytes[..written]).Split(Separator);
        if (parts is not [{ Length: > 0 } journal, var number, _]
            || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long change))
        {
            return null;
        }

        // Written again it must be the same word: that covers the checksum, a number with zeros before it, and base64's spare bits.
        var cursor = new EventCursor(journal, change);
        return string.Equals(cursor.ToString(), text, StringComparison.Ordinal) ? cursor : null;
    }

    private static string Checksum(string body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ChecksumOver + body)).AsSpan(0, ChecksumBytes));
}
