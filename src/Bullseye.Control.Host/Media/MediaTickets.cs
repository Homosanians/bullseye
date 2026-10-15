using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Host.Hosting;
using Bullseye.Security;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// The tickets the video relay hands the media core: one minute, for exactly one camera (or
/// preview), one stream and one use. They are signed with <c>media-ticket.key</c> in the key
/// directory, the file the media core checks them with. No ticket ever leaves this process
/// for anywhere but the media core: the browser is let in by its session.
/// <para>
/// The key is loaded the way the media core loads it (<c>TicketKey.LoadOrReplace</c> in the
/// media host): made when missing, and a file that is not a key is moved aside to
/// <c>media-ticket.key.unusable-&lt;ms&gt;</c> and replaced, under the key file's own lock, so that
/// two processes that find it damaged at once replace it once.
/// </para>
/// <para>
/// The media core may replace the key while this process runs (it found it damaged at its
/// start). Every ticket signed with the old key is then refused with 401. The relay calls
/// <see cref="ReloadAfterRefusal"/> on such a refusal; the file is read again at most once per
/// <see cref="ReloadInterval"/> on the injected clock, so a core that refuses for another reason
/// cannot make every request read the disk.
/// </para>
/// </summary>
public sealed class MediaTickets
{
    /// <summary>The key file, in the key directory; the media core reads the same file.</summary>
    public const string FileName = "media-ticket.key";

    /// <summary>How long a ticket is good for. The media core checks it once, before the upgrade or the file.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    /// <summary>The least time between two readings of the key file after a refusal.</summary>
    public static readonly TimeSpan ReloadInterval = TimeSpan.FromMinutes(1);

    private const int KeyLength = 32;

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private MediaTicketSigner _signer;
    private byte[] _fingerprint;
    private long? _lastReload;
    private int _reloads;

    /// <exception cref="IOException">The key directory cannot be written, or its lock stayed taken.</exception>
    /// <exception cref="UnauthorizedAccessException">The key file cannot be read or written.</exception>
    public MediaTickets(string path, TimeProvider time, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _path = path;
        _time = time;
        _logger = logger;
        (_signer, _fingerprint) = Load();
    }

    /// <summary>How many times the key file was read again after a refusal.</summary>
    public int Reloads
    {
        get
        {
            lock (_gate)
            {
                return _reloads;
            }
        }
    }

    /// <summary>The signer as it is now: for a test that reads what was issued.</summary>
    public MediaTicketSigner Signer
    {
        get
        {
            lock (_gate)
            {
                return _signer;
            }
        }
    }

    /// <summary>A ticket for <see cref="Lifetime"/>. <paramref name="use"/> is one of <see cref="MediaTicket"/>'s uses.</summary>
    public string Issue(string id, string stream, string use) => Signer.Issue(id, stream, use, Lifetime);

    /// <summary>
    /// After the media core refused a ticket (401): reads the key file again, unless that was done
    /// less than <see cref="ReloadInterval"/> ago. Only reads: a file that is missing or not a key is
    /// logged and the key in use is kept, because only the start makes or replaces the file (the media
    /// core holds its key in memory, and a key written now would match neither). The outcome says
    /// whether the file was read, and whether its key differs from the one that signed before, so that
    /// asking once more with a new ticket may succeed.
    /// </summary>
    public ReloadOutcome ReloadAfterRefusal()
    {
        long now = _time.GetTimestamp();
        lock (_gate)
        {
            if (_lastReload is { } last && _time.GetElapsedTime(last, now) < ReloadInterval)
            {
                return default;
            }

            _lastReload = now;
        }

        byte[] key;
        try
        {
            key = File.ReadAllBytes(_path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.TicketKeyUnreadable(_logger, _path, error.Message);
            return default;
        }

        try
        {
            if (key.Length != KeyLength)
            {
                ControlLog.TicketKeyUnreadable(_logger, _path, "the file does not hold a key; the key in use is kept until the next start");
                return default;
            }

            var fresh = new MediaTicketSigner(key, _time);
            byte[] fingerprint = SHA256.HashData(key);
            bool changed;
            lock (_gate)
            {
                changed = !CryptographicOperations.FixedTimeEquals(fingerprint, _fingerprint);
                _signer = fresh;
                _fingerprint = fingerprint;
                _reloads++;
            }

            ControlLog.TicketKeyReloaded(_logger, _path, changed);
            return new ReloadOutcome(Reloaded: true, Changed: changed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>The signer, and a hash of its key that tells two keys apart without keeping the key twice.</summary>
    private (MediaTicketSigner Signer, byte[] Fingerprint) Load()
    {
        byte[] key = LoadOrReplace();
        try
        {
            return (new MediaTicketSigner(key, _time), SHA256.HashData(key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private byte[] LoadOrReplace()
    {
        try
        {
            return KeyFile.LoadOrCreate(_path, KeyLength);
        }
        catch (InvalidDataException)
        {
            string stamp = _time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string? aside = null;
            KeyFile.ReplaceWhenStale(
                _path,
                current =>
                {
                    if (current.Length == KeyLength)
                    {
                        return false;
                    }

                    aside = $"{_path}.unusable-{stamp}";
                    for (int again = 2; File.Exists(aside); again++)
                    {
                        aside = $"{_path}.unusable-{stamp}-{again.ToString(CultureInfo.InvariantCulture)}";
                    }

                    File.WriteAllBytes(aside, current);
                    return true;
                },
                () => RandomNumberGenerator.GetBytes(KeyLength));
            if (aside is not null)
            {
                ControlLog.TicketKeySetAside(_logger, _path, aside);
            }

            return KeyFile.LoadOrCreate(_path, KeyLength);
        }
    }
}

/// <summary>What <see cref="MediaTickets.ReloadAfterRefusal"/> did: whether the key file was read, and whether its key is a new one.</summary>
public readonly record struct ReloadOutcome(bool Reloaded, bool Changed);
