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

    /// <summary>
    /// Live view of a stream of a camera that is being adopted: the ticket's camera is the preview id. A preview id may be
    /// spelled like a configured camera's id, so a ticket of this use never opens a camera, and a live ticket never a preview.
    /// </summary>
    public const string UsePreview = "preview";

    /// <summary>
    /// Talk through a camera's speaker (Phase 1e, D15): the media core's <c>/talk/{camera}</c> socket. A ticket of this use opens
    /// nothing else, and no live, recordings or preview ticket opens talk.
    /// </summary>
    public const string UseTalk = "talk";

    /// <summary>What a talk ticket names as its stream: talk has one way out per camera, not a stream of its own.</summary>
    public const string TalkStream = "talk";

    /// <summary>The part of a route after the stream that serves the stream's audio (Phase 1e, D12).</summary>
    public const string AudioRoute = "/audio";

    /// <summary>
    /// What a ticket for the audio of <paramref name="stream"/> names as its stream: the stream with the route's
    /// <c>/audio</c> part (D12). The use stays the video's (<see cref="UseLive"/>, <see cref="UseRecordings"/>), and a
    /// ticket for the picture opens no audio, nor one for the audio the picture.
    /// </summary>
    public static string AudioOf(string stream)
    {
        ArgumentException.ThrowIfNullOrEmpty(stream);
        return stream + AudioRoute;
    }
}

/// <summary>
/// Issues and checks media tickets: <c>base64url(payload).base64url(HMAC-SHA256(payload))</c>,
/// where the payload is five lines of UTF-8 with a line feed between them: the fixed line
/// <c>bullseye-media-ticket-v1</c>, then camera, stream, use, and the expiry in Unix seconds.
/// The first line says what the signed bytes are and in which version of this format, so that a
/// signature made for a ticket is good for nothing else and a later format cannot be taken for
/// this one. The control plane issues, the media core checks; both read the key from the same key file.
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

    /// <summary>The first line of every payload: what the signed bytes are, and the version of the format.</summary>
    private const string FirstLine = "bullseye-media-ticket-v1";

    private const int LineCount = 5;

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

    /// <summary>
    /// A ticket for one use of one stream of one camera, good for <paramref name="lifetime"/>, which
    /// is a whole number of seconds, one at least. The expiry is a whole second: the second in which
    /// the ticket is issued plus the lifetime. So a ticket of N seconds lives between N−1 and N
    /// seconds, by however much of the present second is already gone; nothing is rounded up.
    /// </summary>
    /// <exception cref="ArgumentException">A field is empty, holds a line break or is not text, or the ticket would be too long to be read.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The lifetime is not a whole number of seconds, is less than one, or ends beyond the last date there is.</exception>
    public string Issue(string cameraId, string stream, string use, TimeSpan lifetime)
    {
        RequireField(cameraId, nameof(cameraId));
        RequireField(stream, nameof(stream));
        RequireField(use, nameof(use));
        if (lifetime <= TimeSpan.Zero || lifetime.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "The lifetime of a ticket is in whole seconds, one at least. A part of a second is not rounded; give whole seconds.");
        }

        long issued = _time.GetUtcNow().ToUnixTimeSeconds();
        long seconds = lifetime.Ticks / TimeSpan.TicksPerSecond;
        if (seconds > LastUnixSecond - issued)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "The lifetime ends beyond the last date there is.");
        }

        long expires = issued + seconds;
        byte[] payload = StrictUtf8.GetBytes(string.Join('\n', FirstLine, cameraId, stream, use, expires.ToString(CultureInfo.InvariantCulture)));
        Span<byte> signature = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, payload, signature);
        string ticket = Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(signature);
        return ticket.Length <= MaxLength
            ? ticket
            : throw new ArgumentException($"The ticket would be {ticket.Length} characters, and none longer than {MaxLength} is read.");
    }

    /// <summary>
    /// True when <paramref name="ticket"/> was issued with this key, is spelled the one way a ticket
    /// is spelled, has not expired by this signer's clock, and is for exactly this camera, stream
    /// and use (compared character by character, case and all). This is the check to make before
    /// serving anything: a ticket that is good but for something else is refused like a bad one.
    /// Never throws, whatever is given.
    /// </summary>
    public bool TryRead(string? ticket, string cameraId, string stream, string use, [NotNullWhen(true)] out MediaTicket? read)
    {
        if (TryRead(ticket, out MediaTicket? any)
            && string.Equals(any.CameraId, cameraId, StringComparison.Ordinal)
            && string.Equals(any.Stream, stream, StringComparison.Ordinal)
            && string.Equals(any.Use, use, StringComparison.Ordinal))
        {
            read = any;
            return true;
        }

        read = null;
        return false;
    }

    /// <summary>
    /// True when <paramref name="ticket"/> was issued with this key, is spelled the one way a ticket
    /// is spelled and has not expired. It says nothing about whether the ticket is for what is being
    /// asked: a caller that serves something uses the overload that takes the camera, the stream
    /// and the use, and this one only where the ticket itself is the question.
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

        // The expiry has one spelling too: digits only, and none of them a zero in front.
        string[] lines = text.Split('\n');
        if (lines.Length != LineCount
            || !string.Equals(lines[0], FirstLine, StringComparison.Ordinal)
            || lines[1].Length == 0
            || lines[2].Length == 0
            || lines[3].Length == 0
            || !long.TryParse(lines[4], NumberStyles.None, CultureInfo.InvariantCulture, out long expires)
            || expires > LastUnixSecond
            || !string.Equals(lines[4], expires.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return false;
        }

        DateTimeOffset expiresUtc = DateTimeOffset.FromUnixTimeSeconds(expires);
        if (expiresUtc <= _time.GetUtcNow())
        {
            return false;
        }

        read = new MediaTicket(lines[1], lines[2], lines[3], expiresUtc);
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
