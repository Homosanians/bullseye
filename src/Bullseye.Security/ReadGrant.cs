using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Security;

/// <summary>
/// What a read grant allows (spec "Recorded reads by the AI host"): recorded reads of one camera, or of the cameras a
/// re-index names, inside a window of time, until it expires. The control host issues it when it schedules work or a user replays; the
/// media core serves <c>ReadRecorded</c> only within one. The AI host passes it through and can neither make nor widen one.
/// </summary>
/// <param name="Id">The grant's own id, for the audit of the wide kinds.</param>
/// <param name="Kind"><see cref="Job"/>, <see cref="Range"/>, <see cref="All"/> or <see cref="Replay"/>.</param>
/// <param name="CameraId">The camera; for <see cref="All"/>, its cameras, comma separated.</param>
/// <param name="Windows">What a read may ask for, per stream: one window or none for each of main and sub, on that stream's timeline.</param>
/// <param name="Expires">When it stops being good.</param>
public sealed record ReadGrant(string Id, string Kind, string CameraId, IReadOnlyList<ReadGrantWindow> Windows, DateTimeOffset Expires)
{
    /// <summary>One camera, the windows one job reads, minutes of validity: the default for tier-2 jobs. Counted, not audited.</summary>
    public const string Job = "job";

    /// <summary>One camera over a span, for the re-index of a chosen camera and hours, read in pieces. Audited.</summary>
    public const string Range = "range";

    /// <summary>
    /// The cameras a full re-index of one module reads: those the module is on for, named in the grant (<see cref="CameraId"/> holds them, comma
    /// separated), so it never reads a camera another module opened. Issued only by an explicit admin action. Audited.
    /// </summary>
    public const string All = "all";

    /// <summary>
    /// One camera over one span, minutes long, for an analysis replay a signed-in user started. The media core takes it without the tier-2 allow-list:
    /// a replay may run on any camera. Audited.
    /// </summary>
    public const string Replay = "replay";

    /// <summary>What a re-index run over every camera names as its camera (<c>reindex_runs.camera_id</c>); no grant names it.</summary>
    public const string AnyCamera = "*";

    /// <summary>The main stream, as a window names it.</summary>
    public const string Main = "main";

    /// <summary>The sub stream, as a window names it.</summary>
    public const string Sub = "sub";

    /// <summary>
    /// The gRPC header the grant travels in, from the AI host to the media core (the AI host's <c>RecordedReader.GrantHeader</c>
    /// spells the same; a test holds the two equal).
    /// </summary>
    public const string Header = "bullseye-read-grant";

    /// <summary>True when the kind is one of the four.</summary>
    public static bool IsKind(string? kind) => kind is Job or Range or All or Replay;

    /// <summary>
    /// True when the camera field fits the kind: an <see cref="All"/> grant names one or more cameras, comma separated, none empty and none
    /// <see cref="AnyCamera"/>; every other kind names one camera.
    /// </summary>
    public static bool NamesCameras(string kind, string? cameras) =>
        !string.IsNullOrEmpty(cameras)
        && (kind == All
            ? cameras.Split(',').All(camera => camera.Length > 0 && camera != AnyCamera)
            : !cameras.Contains(',', StringComparison.Ordinal) && cameras != AnyCamera);

    /// <summary>The cameras the grant names: one, or an <see cref="All"/> grant's list.</summary>
    public IReadOnlyList<string> Cameras => Kind == All ? CameraId.Split(',') : [CameraId];

    /// <summary>
    /// True when a read of <paramref name="stream"/> of <paramref name="cameraId"/> over [<paramref name="from"/>, <paramref name="to"/>)
    /// is of a camera the grant names and lies inside one of its windows. The step back to the keyframe at or before <paramref name="from"/> is the media
    /// core's own and is not asked about. Whether the camera is marked for tier 2 is the media core's second check, made beside this one for every kind
    /// but <see cref="Replay"/>.
    /// </summary>
    public bool Covers(string cameraId, string stream, DateTimeOffset from, DateTimeOffset to) =>
        Cameras.Contains(cameraId, StringComparer.Ordinal)
        && from < to
        && Windows.Any(window => string.Equals(window.Stream, stream, StringComparison.Ordinal) && from >= window.From && to <= window.To);
}

/// <summary>One stream's window of a <see cref="ReadGrant"/>: <see cref="ReadGrant.Main"/> or <see cref="ReadGrant.Sub"/>, [From, To).</summary>
public sealed record ReadGrantWindow(string Stream, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Issues and checks read grants: <c>keyid.base64url(payload).base64url(HMAC-SHA256(payload))</c>, where the payload is seven lines
/// of UTF-8: the fixed line <c>bullseye-read-grant-v1</c>, the key id, the grant id, the kind, the camera, the windows
/// (<c>stream:from-to</c>, comma-separated, at most one per stream) and the expiry, times in Unix milliseconds. The key id (the first 8 bytes of a hash of the key, in hex) stands in front so
/// a checker holding more than one key (a rotation) knows which to try; it is inside the signed bytes too. One spelling only, as
/// for media tickets; the signature is checked before anything of the payload is read. Never throws on a token, whatever it is.
/// </summary>
public sealed class ReadGrantSigner
{
    /// <summary>The longest grant read or issued, in characters: room for a re-index grant naming some 90 cameras of the longest ids.</summary>
    public const int MaxLength = 8192;

    private const string FirstLine = "bullseye-read-grant-v1";
    private const int LineCount = 7;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly long LastUnixMs = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    private readonly byte[] _key;

    public ReadGrantSigner(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < 32)
        {
            throw new ArgumentException("The key must be at least 32 bytes.", nameof(key));
        }

        _key = [.. key];
        KeyId = KeyIdOf(key);
    }

    /// <summary>Which key this is, without telling the key: 16 hex digits of a hash of it.</summary>
    public string KeyId { get; }

    /// <summary>The id of a key, as a grant names it.</summary>
    public static string KeyIdOf(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        byte[] label = Encoding.ASCII.GetBytes("bullseye-read-grant-key-id");
        byte[] hash = HMACSHA256.HashData(key, label);
        return Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }

    /// <summary>The token of <paramref name="grant"/>, signed with this key.</summary>
    /// <exception cref="ArgumentException">A field is empty or holds a line break, the kind is unknown, the window is empty, or the token would be too long.</exception>
    public string Issue(ReadGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        RequireField(grant.Id, nameof(grant));
        RequireField(grant.CameraId, nameof(grant));
        if (!ReadGrant.IsKind(grant.Kind) || !ReadGrant.NamesCameras(grant.Kind, grant.CameraId))
        {
            throw new ArgumentException("The kind is job, range, all or replay; all names its cameras, the others one camera.", nameof(grant));
        }

        if (grant.Windows.Count is 0 or > 2
            || grant.Windows.Any(window => window.Stream is not (ReadGrant.Main or ReadGrant.Sub) || window.To <= window.From || window.From.ToUnixTimeMilliseconds() < 0)
            || grant.Windows.DistinctBy(window => window.Stream).Count() != grant.Windows.Count)
        {
            throw new ArgumentException("One or two windows, one per stream (main, sub), each ending after it starts.", nameof(grant));
        }

        string text = string.Join(
            '\n',
            FirstLine,
            KeyId,
            grant.Id,
            grant.Kind,
            grant.CameraId,
            string.Join(',', grant.Windows.Select(window => $"{window.Stream}:{Ms(window.From)}-{Ms(window.To)}")),
            Ms(grant.Expires));
        byte[] payload = StrictUtf8.GetBytes(text);
        Span<byte> signature = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, payload, signature);
        string token = KeyId + "." + Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(signature);
        return token.Length <= MaxLength
            ? token
            : throw new ArgumentException($"The grant would be {token.Length} characters, and none longer than {MaxLength} is read.", nameof(grant));
    }

    /// <summary>The key id a token names in front, without checking anything else; null when it has none.</summary>
    public static string? KeyIdIn(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxLength)
        {
            return null;
        }

        int dot = token.IndexOf('.', StringComparison.Ordinal);
        return dot == 16 ? token[..dot] : null;
    }

    /// <summary>
    /// True when <paramref name="token"/> was signed with this key, is spelled the one way a grant is spelled and is whole. Expiry is
    /// not looked at here: the checker compares it with its own clock.
    /// </summary>
    public bool TryRead(string? token, [NotNullWhen(true)] out ReadGrant? grant)
    {
        grant = null;
        if (KeyIdIn(token) is not { } keyId || !string.Equals(keyId, KeyId, StringComparison.Ordinal))
        {
            return false;
        }

        string rest = token![(keyId.Length + 1)..];
        int dot = rest.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || !TryDecode(rest.AsSpan(0, dot), out byte[] payload) || !TryDecode(rest.AsSpan(dot + 1), out byte[] signature))
        {
            return false;
        }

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

        string[] lines = text.Split('\n');
        if (lines.Length != LineCount
            || !string.Equals(lines[0], FirstLine, StringComparison.Ordinal)
            || !string.Equals(lines[1], KeyId, StringComparison.Ordinal)
            || lines[2].Length == 0
            || !ReadGrant.IsKind(lines[3])
            || !ReadGrant.NamesCameras(lines[3], lines[4])
            || !TryWindows(lines[5], out List<ReadGrantWindow> windows)
            || !TryMs(lines[6], out DateTimeOffset expires))
        {
            return false;
        }

        grant = new ReadGrant(lines[2], lines[3], lines[4], windows, expires);
        return true;
    }

    private static bool TryWindows(string text, out List<ReadGrantWindow> windows)
    {
        windows = [];
        string[] parts = text.Split(',');
        if (parts.Length is 0 or > 2)
        {
            return false;
        }

        foreach (string part in parts)
        {
            int colon = part.IndexOf(':', StringComparison.Ordinal);
            int dash = colon < 0 ? -1 : part.IndexOf('-', colon);
            if (colon <= 0 || dash < 0)
            {
                return false;
            }

            string stream = part[..colon];
            if (stream is not (ReadGrant.Main or ReadGrant.Sub)
                || windows.Any(window => window.Stream == stream)
                || !TryMs(part[(colon + 1)..dash], out DateTimeOffset from)
                || !TryMs(part[(dash + 1)..], out DateTimeOffset to)
                || to <= from)
            {
                return false;
            }

            windows.Add(new ReadGrantWindow(stream, from, to));
        }

        return true;
    }

    private static string Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    private static bool TryMs(string text, out DateTimeOffset at)
    {
        at = default;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long ms)
            || ms > LastUnixMs
            || !string.Equals(text, ms.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return false;
        }

        at = DateTimeOffset.FromUnixTimeMilliseconds(ms);
        return true;
    }

    private static void RequireField(string value, string name)
    {
        if (string.IsNullOrEmpty(value) || value.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("A grant field is not empty and holds no line break.", name);
        }
    }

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

        // The canonical spelling is never longer than the text it must equal: a longer one is not canonical, and fails to fit.
        Span<char> canonical = text.Length <= 1024 ? stackalloc char[text.Length] : new char[text.Length];
        if (!Base64Url.TryEncodeToChars(decoded.AsSpan(0, written), canonical, out int length) || !canonical[..length].SequenceEqual(text))
        {
            return false;
        }

        bytes = decoded[..written];
        return true;
    }
}

/// <summary>
/// The read-grant keys in the key directory, shared by the control host (which signs with the current one) and the media core (which
/// checks with the current and the previous one): <see cref="FileName"/> and <see cref="PreviousFileName"/>. A rotation moves the
/// current key to the previous file and makes a new one, under the key file's lock; grants signed before it stay good until they
/// expire, and one rotation later they are refused.
/// </summary>
public static class ReadGrantKeys
{
    /// <summary>The current key, in the key directory.</summary>
    public const string FileName = "read-grant.key";

    /// <summary>The key before the last rotation, in the key directory; absent before the first.</summary>
    public const string PreviousFileName = "read-grant.key.previous";

    private const int KeyLength = 32;

    /// <summary>The current key, made when there is none.</summary>
    /// <exception cref="InvalidDataException">The file is there and does not hold a key.</exception>
    /// <exception cref="IOException">The key directory cannot be written, or its lock stayed taken.</exception>
    public static byte[] LoadOrCreate(string keyDirectory) => KeyFile.LoadOrCreate(Path.Combine(keyDirectory, FileName), KeyLength);

    /// <summary>The keys a grant may be signed with now: the current one (made when there is none) and the previous one when it is there and whole.</summary>
    /// <exception cref="InvalidDataException">The current file does not hold a key.</exception>
    /// <exception cref="IOException">The key directory cannot be written, or its lock stayed taken.</exception>
    public static IReadOnlyList<byte[]> LoadAll(string keyDirectory)
    {
        var keys = new List<byte[]> { LoadOrCreate(keyDirectory) };
        string previous = Path.Combine(keyDirectory, PreviousFileName);
        try
        {
            if (File.Exists(previous) && File.ReadAllBytes(previous) is { Length: KeyLength } old)
            {
                keys.Add(old);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A previous key that cannot be read only shortens the overlap of a rotation.
        }

        return keys;
    }

    /// <summary>Makes a new current key and keeps the one it replaces as the previous one. Under the key file's lock, so two rotations at once make one.</summary>
    /// <exception cref="IOException">The key directory cannot be written, or its lock stayed taken.</exception>
    public static void Rotate(string keyDirectory)
    {
        string path = Path.Combine(keyDirectory, FileName);
        string previous = Path.Combine(keyDirectory, PreviousFileName);
        KeyFile.ReplaceWhenStale(
            path,
            current =>
            {
                if (current.Length == KeyLength)
                {
                    var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
                    if (!OperatingSystem.IsWindows())
                    {
                        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    }

                    using var file = new FileStream(previous, options);
                    file.Write(current);
                    file.Flush(flushToDisk: true);
                }

                return true;
            },
            () => RandomNumberGenerator.GetBytes(KeyLength));
    }
}

/// <summary>
/// Checks read grants against the keys in the key directory (<see cref="ReadGrantKeys"/>) and its own clock. A token naming a key it
/// does not hold has the files read again, at most once per <see cref="ReloadInterval"/> (a second), so a rotation by the control host is
/// picked up and a caller sending made-up key ids cannot make every read touch the disk.
/// </summary>
public sealed class ReadGrantVerifier
{
    /// <summary>The least time between two readings of the key files for an unknown key id.</summary>
    public static readonly TimeSpan ReloadInterval = TimeSpan.FromSeconds(1);

    private readonly Func<IReadOnlyList<byte[]>> _load;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private IReadOnlyList<ReadGrantSigner> _signers;
    private long? _lastReload;

    /// <param name="load">Reads the keys (<see cref="ReadGrantKeys.LoadAll"/>); called now and again on an unknown key id.</param>
    /// <param name="time">The clock expiry is judged by, and the reload's spacing.</param>
    public ReadGrantVerifier(Func<IReadOnlyList<byte[]>> load, TimeProvider time)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        try
        {
            _signers = Signers(load());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Keys that cannot be read now never stop the host: every grant is refused until the first one has the files read again.
            _signers = [];
        }
    }

    /// <summary>How many times the keys were read again for an unknown key id.</summary>
    public int Reloads { get; private set; }

    /// <summary>
    /// True when <paramref name="token"/> is a whole grant signed with a key held here and has not expired. Says nothing about what it
    /// covers: the caller asks <see cref="ReadGrant.Covers"/>. Never throws on the token.
    /// </summary>
    public bool TryRead(string? token, [NotNullWhen(true)] out ReadGrant? grant)
    {
        grant = null;
        if (ReadGrantSigner.KeyIdIn(token) is not { } keyId)
        {
            return false;
        }

        ReadGrantSigner? signer = Find(keyId) ?? Reload(keyId);
        if (signer is null || !signer.TryRead(token, out ReadGrant? read) || read.Expires <= _time.GetUtcNow())
        {
            return false;
        }

        grant = read;
        return true;
    }

    private ReadGrantSigner? Find(string keyId)
    {
        lock (_gate)
        {
            return _signers.FirstOrDefault(signer => string.Equals(signer.KeyId, keyId, StringComparison.Ordinal));
        }
    }

    private ReadGrantSigner? Reload(string keyId)
    {
        long now = _time.GetTimestamp();
        lock (_gate)
        {
            if (_lastReload is { } last && _time.GetElapsedTime(last, now) < ReloadInterval)
            {
                return null;
            }

            _lastReload = now;
        }

        IReadOnlyList<ReadGrantSigner> fresh;
        try
        {
            fresh = Signers(_load());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }

        lock (_gate)
        {
            _signers = fresh;
            Reloads++;
        }

        return Find(keyId);
    }

    private static List<ReadGrantSigner> Signers(IReadOnlyList<byte[]> keys)
    {
        var signers = new List<ReadGrantSigner>(keys.Count);
        foreach (byte[] key in keys)
        {
            signers.Add(new ReadGrantSigner(key));
            CryptographicOperations.ZeroMemory(key);
        }

        return signers;
    }
}
