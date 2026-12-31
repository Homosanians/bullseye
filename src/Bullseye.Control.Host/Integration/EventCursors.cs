using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Host.Hosting;
using Bullseye.Security;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// Turns a cursor into the one word a program gets, and the word back into the cursor. The word is sealed under a key only the server has: the
/// number in it grows with every camera's events, so a program that may read one camera could tell from it when anything happens at the others.
/// Every seal is a fresh one, so not even two words of the same place can be told to be that, and all are of one length.
/// </summary>
public sealed class EventCursors(SecretBox box)
{
    /// <summary>The key, in the key directory. Without it every cursor given before reads as none, and the programs read their lists again.</summary>
    public const string KeyFileName = "event-cursor.key";

    /// <summary>The longest word that is looked at. A cursor is far shorter.</summary>
    private const int MostCharacters = 256;

    /// <summary>
    /// The cursors under the key in the file at <paramref name="path"/>. Never fails: the key opens nothing but cursors, so without its file
    /// the programs read their lists again, and the events are not kept from them. A file that is not a key is set aside and replaced. One
    /// that cannot be read or made is left alone, and a key held in memory does for this run.
    /// </summary>
    public static EventCursors Load(string path, TimeProvider time, ILogger logger)
    {
        byte[] key;
        try
        {
            (key, string? aside) = KeyFile.LoadOrReplace(path, time);
            if (aside is not null)
            {
                ControlLog.CursorKeySetAside(logger, path, aside);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ControlLog.CursorKeyUnusable(logger, path, error.Message);
            key = RandomNumberGenerator.GetBytes(32);
        }

        return new EventCursors(new SecretBox(key, SecretPurposes.EventCursor));
    }

    /// <summary>The cursor as a program gets it, fit for an address as it is.</summary>
    public string Seal(EventCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        // The number at its full width: written in digits, the length would tell how far it has come.
        byte[] place = new byte[sizeof(long) + Encoding.UTF8.GetByteCount(cursor.Journal)];
        BinaryPrimitives.WriteInt64BigEndian(place, cursor.Change);
        Encoding.UTF8.GetBytes(cursor.Journal, place.AsSpan(sizeof(long)));
        return Base64Url.EncodeToString(box.Seal(place, []));
    }

    /// <summary>The cursor a program sent back; null for anything <see cref="Seal"/> did not make with this server's key.</summary>
    public EventCursor? Open(string? text)
    {
        if (text is null or { Length: 0 or > MostCharacters })
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[MostCharacters];
        if (Base64Url.DecodeFromChars(text, bytes, out _, out int written) != OperationStatus.Done

            // The same bytes can be written with other spare bits at the end, or with padding: only the word as it was given is one.
            || !string.Equals(Base64Url.EncodeToString(bytes[..written]), text, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            byte[] place = box.Open(bytes[..written], []);
            return place.Length > sizeof(long)
                ? new EventCursor(Encoding.UTF8.GetString(place.AsSpan(sizeof(long))), BinaryPrimitives.ReadInt64BigEndian(place))
                : null;
        }
        catch (SecretBoxException)
        {
            return null;
        }
    }
}
