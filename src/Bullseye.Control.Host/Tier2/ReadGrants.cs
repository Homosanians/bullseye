using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Tier2;

/// <summary>Who asked for a wide grant: the signed-in admin, for the audit.</summary>
public sealed record GrantRequester(string? UserId, string? UserName, string? SourceAddress);

/// <summary>
/// Issues the read grants the media core serves recorded reads within (spec "Recorded reads by the AI host"). Signed
/// with <see cref="ReadGrantKeys.FileName"/> in the key directory, which the media core checks with. Kinds, narrowest first:
/// <list type="bullet">
/// <item><c>job</c>: issued when the dispatcher hands a job to the AI host, over exactly the windows it reads
/// (<see cref="Tier2ReadWindows"/>), for <see cref="JobLifetime"/>. Counted (<c>bullseye.control.tier2.job_grants</c>), not logged.</item>
/// <item><c>range</c>: one camera over a span, for the re-index of a chosen camera and hours; <c>all</c>: every camera with a tier-2
/// module on, for a full re-index, by an explicit admin action. Both audited (<see cref="AuditActions.ReadGrantIssued"/>).</item>
/// </list>
/// The key is rotated at every start (<see cref="Rotate"/>): grants signed before stay good until they expire, because the media core
/// keeps the previous key. May be used from several threads at once.
/// </summary>
public sealed class ReadGrants
{
    /// <summary>
    /// How long a job grant is good for: above the AI host's longest job (<c>Tier2Limits.SlowJobBound</c>, 90 s) with the call's own
    /// time and room, so a slow job is not cut off by its grant; short enough that a grant held by a compromised AI host buys little.
    /// </summary>
    public static readonly TimeSpan JobLifetime = TimeSpan.FromMinutes(2);

    /// <summary>How long a range or all grant is good for: a re-index reads in pieces over hours, and asks for a new grant after.</summary>
    public static readonly TimeSpan WideLifetime = TimeSpan.FromHours(6);

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly string _keys;
    private readonly TimeProvider _time;
    private readonly IAuditLog _audit;
    private readonly Counter<long> _jobGrants;
    private readonly Lock _gate = new();
    private readonly ILogger? _logger;
    private ReadGrantSigner _signer;

    /// <exception cref="IOException">The key directory cannot be written, or its lock stayed taken.</exception>
    /// <exception cref="InvalidDataException">The key file does not hold a key.</exception>
    /// <param name="logger">Where a key that could not be rotated or read is logged; nothing when null.</param>
    public ReadGrants(string keyDirectory, TimeProvider time, IAuditLog audit, Meter meter, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyDirectory);
        ArgumentNullException.ThrowIfNull(meter);
        _keys = keyDirectory;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger;
        _signer = LoadOrFallBack();
        _jobGrants = meter.CreateCounter<long>("bullseye.control.tier2.job_grants", "{grant}", "Job read grants issued to the AI host.");
    }

    /// <summary>The id of the key grants are signed with now.</summary>
    public string KeyId
    {
        get
        {
            lock (_gate)
            {
                return _signer.KeyId;
            }
        }
    }

    /// <summary>A new key; the one before stays the media core's previous key, so grants already out keep working until they expire.</summary>
    /// <exception cref="IOException">The key directory cannot be written, or its lock stayed taken.</exception>
    public void Rotate()
    {
        RotateKeys(_keys);
        ReadGrantSigner fresh = Load();
        lock (_gate)
        {
            _signer = fresh;
        }
    }

    /// <summary>
    /// The start's rotation: <see cref="Rotate"/>, bounded by the key file's own lock wait (half a minute). A lock held past it or a
    /// directory that cannot be written is logged and the key in use is kept: a rotation never stops the start.
    /// </summary>
    /// <returns>True when the key was rotated.</returns>
    public bool TryRotate()
    {
        try
        {
            Rotate();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (_logger is not null)
            {
                ControlLog.ReadGrantKeyNotRotated(_logger, error.GetType().Name);
            }

            return false;
        }
    }

    /// <summary>How the key files are rotated (<see cref="ReadGrantKeys.Rotate"/>); a test makes it fail.</summary>
    public Action<string> RotateKeys { get; init; } = ReadGrantKeys.Rotate;

    /// <summary>The job grant for <paramref name="job"/> as it will be sent: its camera, the windows it reads, <see cref="JobLifetime"/>.</summary>
    public string ForJob(Wire.Tier2Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        IReadOnlyList<RecordedExtent> windows = Tier2ReadWindows.Of(
            job.Klass,
            DateTimeOffset.FromUnixTimeMilliseconds(job.FromUnixMs),
            DateTimeOffset.FromUnixTimeMilliseconds(job.ToUnixMs),
            TimeSpan.FromMilliseconds(job.SubToMainOffsetMs),
            TimeSpan.FromMilliseconds(Math.Max(0, job.WidenMs)),
            [.. job.MomentsUnixMs.Select(DateTimeOffset.FromUnixTimeMilliseconds)],
            job.ReadStream == Tier2ReadWindows.Sub ? Tier2ReadWindows.Sub : Tier2ReadWindows.Main);
        string token = Sign(ReadGrant.Job, job.CameraId, [.. windows.Select(window => new ReadGrantWindow(window.Stream, Clamp(window.From), window.To))], JobLifetime);
        _jobGrants.Add(1);
        return token;
    }

    /// <summary>What a wide grant is for, in its audit line, when nothing more is said.</summary>
    public const string ReindexPurpose = "a re-index";

    /// <summary>What an analysis replay's grant is for, in its audit line: the replay's one audit line.</summary>
    public const string ReplayPurpose = "an analysis replay";

    /// <summary>A <c>range</c> grant: both streams of one camera over [<paramref name="from"/>, <paramref name="to"/>), audited.</summary>
    /// <param name="purpose">What it is for, in the audit line: a re-index, or the run the system issues it again for.</param>
    public string ForRange(string cameraId, DateTimeOffset from, DateTimeOffset to, GrantRequester requester, string purpose = ReindexPurpose)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        return Wide(ReadGrant.Range, cameraId, from, to, requester, $"recordings of this camera from {Stamp(from)} to {Stamp(to)}", purpose, WideLifetime);
    }

    /// <summary>
    /// An <c>all</c> grant: both streams of the <paramref name="cameras"/> a re-index of one module reads (those it is on for, and no other), over
    /// [<paramref name="from"/>, <paramref name="to"/>); an explicit admin action, audited. With no camera, nothing can be read: the action is audited and
    /// no grant is signed (null).
    /// </summary>
    /// <param name="purpose">What it is for, in the audit line: a re-index, or the run the system issues it again for.</param>
    public string? ForAll(IReadOnlyCollection<string> cameras, DateTimeOffset from, DateTimeOffset to, GrantRequester requester, string purpose = ReindexPurpose)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        string[] named = [.. cameras.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        string what = $"recordings of {named.Length} {(named.Length == 1 ? "camera" : "cameras")} with this module on, from {Stamp(from)} to {Stamp(to)}";
        if (named.Length == 0)
        {
            ArgumentException.ThrowIfNullOrEmpty(purpose);
            ArgumentNullException.ThrowIfNull(requester);
            Audit(ReadGrant.All, ReadGrant.AnyCamera, requester, $"was issued no grant to read {what} for {purpose}: no camera has it on.");
            return null;
        }

        return Wide(ReadGrant.All, string.Join(',', named), from, to, requester, what, purpose, WideLifetime);
    }

    private string Wide(string kind, string cameraId, DateTimeOffset from, DateTimeOffset to, GrantRequester requester, string what, string purpose, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        ArgumentNullException.ThrowIfNull(requester);
        string token = Sign(kind, cameraId, BothStreams(from, to), lifetime);
        Audit(kind, cameraId, requester, $"let the AI host read {what} for {purpose}, for {Span(lifetime)}.");
        return token;
    }

    /// <summary>
    /// An analysis replay's <c>replay</c> grant: both streams of one camera over [<paramref name="from"/>, <paramref name="to"/>) for
    /// <paramref name="lifetime"/>, signed only for a replay a signed-in user started (<paramref name="requester"/> names them). The media core takes it
    /// without the tier-2 allow-list, for that camera and span alone. Not audited here: the replay audits it once it knows whether the AI host started it
    /// (<see cref="AuditReplay"/>), so its one audit line says what came of it.
    /// </summary>
    /// <exception cref="ArgumentException">No signed-in user asked for it.</exception>
    public string ForReplay(string cameraId, DateTimeOffset from, DateTimeOffset to, TimeSpan lifetime, GrantRequester requester)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(requester);
        if (string.IsNullOrEmpty(requester.UserId))
        {
            throw new ArgumentException("A replay grant is signed only for a replay a signed-in user started.", nameof(requester));
        }

        return Sign(ReadGrant.Replay, cameraId, BothStreams(from, to), lifetime);
    }

    /// <summary>The one audit line of a replay's grant (<see cref="ForReplay"/>): issued and used, or issued for a replay that did not start.</summary>
    public void AuditReplay(string cameraId, DateTimeOffset from, DateTimeOffset to, GrantRequester requester, TimeSpan lifetime, bool started)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(requester);
        string what = $"recordings of this camera from {Stamp(from)} to {Stamp(to)} for {ReplayPurpose}";
        Audit(ReadGrant.Replay, cameraId, requester, started
            ? $"let the AI host read {what}, for {Span(lifetime)}."
            : $"was issued a grant to read {what}, which did not start; the grant lapses within {Span(lifetime)}.");
    }

    private static ReadGrantWindow[] BothStreams(DateTimeOffset from, DateTimeOffset to) =>
        [new(ReadGrant.Main, Clamp(from), to), new(ReadGrant.Sub, Clamp(from), to)];

    private void Audit(string kind, string cameraId, GrantRequester requester, string said)
    {
        string who = requester.UserName ?? "The system";
        _audit.Write(new AuditEntry(
            AuditActions.ReadGrantIssued,
            "done",
            requester.UserId is null ? "system" : "user",
            requester.UserId,
            requester.UserName,
            kind == ReadGrant.All ? null : cameraId,
            kind,
            $"{who} {said}",
            requester.SourceAddress));
    }

    /// <summary>A lifetime in the audit line's words: whole hours as hours, anything else in minutes, rounded up.</summary>
    private static string Span(TimeSpan lifetime) =>
        lifetime >= TimeSpan.FromHours(1) && lifetime.Ticks % TimeSpan.TicksPerHour == 0
            ? $"{lifetime.TotalHours.ToString(CultureInfo.InvariantCulture)} hours"
            : $"{Math.Ceiling(lifetime.TotalMinutes).ToString(CultureInfo.InvariantCulture)} minutes";

    private string Sign(string kind, string cameraId, IReadOnlyList<ReadGrantWindow> windows, TimeSpan lifetime)
    {
        DateTimeOffset now = _time.GetUtcNow();
        string id = GlobalIds.New(now, Random);
        ReadGrantSigner signer;
        lock (_gate)
        {
            signer = _signer;
        }

        return signer.Issue(new ReadGrant(id, kind, cameraId, windows, now + lifetime));
    }

    private static DateTimeOffset Clamp(DateTimeOffset at) => at < DateTimeOffset.UnixEpoch ? DateTimeOffset.UnixEpoch : at;

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>
    /// The key at the start; when it cannot be read or made (the directory not writable, its lock held past the wait) a key for this
    /// process alone, logged: grants it signs are refused by the media core until a later start, but the start goes on.
    /// </summary>
    private ReadGrantSigner LoadOrFallBack()
    {
        try
        {
            return Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (_logger is not null)
            {
                ControlLog.ReadGrantKeyUnreadable(_logger, error.GetType().Name);
            }

            byte[] key = RandomNumberGenerator.GetBytes(32);
            try
            {
                return new ReadGrantSigner(key);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private ReadGrantSigner Load()
    {
        byte[] key;
        try
        {
            key = ReadGrantKeys.LoadOrCreate(_keys);
        }
        catch (InvalidDataException)
        {
            // A file that holds no key is replaced, under the key file's lock: grants live minutes, so nothing but those is lost.
            ReadGrantKeys.Rotate(_keys);
            key = ReadGrantKeys.LoadOrCreate(_keys);
        }

        try
        {
            return new ReadGrantSigner(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
