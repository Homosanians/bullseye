using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Security;

/// <summary>
/// What a media ticket allows: one use (live view or recordings) of one stream of one camera,
/// until a time. The media core does not know users; it checks this and nothing else.
/// </summary>
public sealed record MediaTicket(string CameraId, string Stream, string Use, DateTimeOffset ExpiresUtc)
{
    public const string UseLive = "live";
    public const string UseRecordings = "recordings";
}

/// <summary>
/// Issues and checks media tickets: <c>base64url(payload).base64url(HMAC-SHA256(payload))</c>,
/// where the payload is four lines: camera, stream, use, expiry in Unix seconds. The control
/// plane issues, the media core checks; both read the key from the same key file.
/// <para>
/// A ticket is a bearer token: whoever holds it may use it, any number of times, until it expires.
/// It is not kept, counted or revoked, so its lifetime is its only limit; keep that short. A ticket
/// has one spelling only: padding, white space, the <c>+</c> and <c>/</c> of plain base64 and spare
/// bits in a last character are all refused. The signer keeps a copy of the key for as long as it lives.
/// </para>
/// </summary>
public sealed class MediaTicketSigner
{
    /// <summary>The longest ticket read or issued, in characters.</summary>
    private const int MaxLength = 1024;

    private const int FieldCount = 4;

    /// <summary>Throws on text that is not UTF-8 and on bytes that are not text, where the default puts U+FFFD.</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly long LastUnixSecond = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private readonly byte[] _key;
    private readonly TimeProvider _time;

    public MediaTicketSigner(byte[] key, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(time);
        if (key.Length < 32)
        {
            throw new ArgumentException("The key must be at least 32 bytes.", nameof(key));
        }

        _key = [.. key];
        _time = time;
    }

    /// <exception cref="ArgumentException">A field is empty, holds a line break or is not text, or the ticket would be too long to be read.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The lifetime ends at once or beyond the last date there is.</exception>
    public string Issue(string cameraId, string stream, string use, TimeSpan lifetime)
    {
        RequireField(cameraId, nameof(cameraId));
        RequireField(stream, nameof(stream));
        RequireField(use, nameof(use));

        DateTimeOffset now = _time.GetUtcNow();
        if (lifetime <= TimeSpan.Zero || lifetime > DateTimeOffset.MaxValue - now)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "The lifetime must be more than nothing and end within the calendar.");
        }

        // The expiry is in whole seconds, rounded down; a lifetime that ends within the present second is no lifetime.
        long expires = now.Add(lifetime).ToUnixTimeSeconds();
        if (DateTimeOffset.FromUnixTimeSeconds(expires) <= now)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "The lifetime ends within the present second.");
        }

        byte[] payload = StrictUtf8.GetBytes(string.Join('\n', cameraId, stream, use, expires.ToString(CultureInfo.InvariantCulture)));
        Span<byte> signature = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, payload, signature);
        string ticket = Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(signature);
        return ticket.Length <= MaxLength
            ? ticket
            : throw new ArgumentException($"The ticket would be {ticket.Length} characters, and none longer than {MaxLength} is read.");
    }

    /// <summary>
    /// True when <paramref name="ticket"/> was issued with this key, is spelled the one way a ticket
    /// is spelled and has not expired. What it allows is for the caller to compare with what is asked.
    /// Never throws, whatever the text.
    /// </summary>
    public bool TryRead(string? ticket, [NotNullWhen(true)] out MediaTicket? read)
    {
        read = null;
        if (string.IsNullOrEmpty(ticket) || ticket.Length > MaxLength)
        {
            return false;
        }

        int dot = ticket.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || !TryDecode(ticket.AsSpan(0, dot), out byte[] payload) || !TryDecode(ticket.AsSpan(dot + 1), out byte[] signature))
        {
            return false;
        }

        // The signature is checked before a single byte of the payload is looked at.
        Span<byte> expected = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, payload, expected);
        bool genuine = CryptographicOperations.FixedTimeEquals(expected, signature);
        CryptographicOperations.ZeroMemory(expected);
        if (!genuine)
        {
            return false;
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        string[] parts = text.Split('\n');
        if (parts.Length != FieldCount
            || parts[0].Length == 0
            || parts[1].Length == 0
            || parts[2].Length == 0
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long expires)
            || expires > LastUnixSecond)
        {
            return false;
        }

        DateTimeOffset expiresUtc = DateTimeOffset.FromUnixTimeSeconds(expires);
        if (expiresUtc <= _time.GetUtcNow())
        {
            return false;
        }

        read = new MediaTicket(parts[0], parts[1], parts[2], expiresUtc);
        return true;
    }

    private static void RequireField(string value, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(value, name);
        if (value.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("A ticket field must not hold a line break.", name);
        }
    }

    /// <summary>
    /// Decodes base64url, and accepts only the spelling the encoder itself gives for those bytes.
    /// A decoder alone lets padding, white space and spare bits through, so that several texts
    /// would stand for one ticket.
    /// </summary>
    private static bool TryDecode(ReadOnlySpan<char> text, out byte[] bytes)
    {
        bytes = [];
        if (text.IsEmpty)
        {
            return false;
        }

        byte[] decoded = new byte[Base64Url.GetMaxDecodedLength(text.Length)];
        OperationStatus status = Base64Url.DecodeFromChars(text, decoded, out int consumed, out int written);
        if (status != OperationStatus.Done || consumed != text.Length)
        {
            return false;
        }

        Span<char> canonical = stackalloc char[MaxLength];
        if (!Base64Url.TryEncodeToChars(decoded.AsSpan(0, written), canonical, out int length) || !canonical[..length].SequenceEqual(text))
        {
            return false;
        }

        bytes = decoded[..written];
        return true;
    }
}
