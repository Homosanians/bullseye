namespace Bullseye.Control.Domain.Ptz;

/// <summary>Who takes control of a camera's PTZ.</summary>
public enum PtzHolderKind
{
    /// <summary>A person, through a signed-in session.</summary>
    Session,

    /// <summary>A rule: a patrol. Later phases.</summary>
    Rule,

    /// <summary>Autotrack following a target on the camera: a person and a rule both take the camera from it; it takes it from the box's move home.</summary>
    Autotrack,

    /// <summary>The box itself, for the move home after idle time. It never counts as activity.</summary>
    System,
}

/// <summary>
/// Who holds a lease. Two holders are the same when kind, id and client are. <paramref name="Client"/> tells one browser tab of a person from another:
/// every control of one tab (keys, joystick, buttons, presets, a reconnect) is one holder; the same person in another tab is another, of the same owner.
/// </summary>
public readonly record struct PtzHolder(PtzHolderKind Kind, string Id, string? Client = null)
{
    /// <summary>The client of the PTZ self-test: a person's own test, which holds the camera above their own controls.</summary>
    public const string TestClient = "ptz-test";

    public static PtzHolder Session(string userId, string? client = null) => new(PtzHolderKind.Session, userId, client);

    /// <summary>The self-test run by a person.</summary>
    public static PtzHolder Test(string userId) => new(PtzHolderKind.Session, userId, TestClient);

    /// <summary>True when both are the same kind and id, whatever the client: the same person.</summary>
    public bool SameOwner(PtzHolder other) => Kind == other.Kind && string.Equals(Id, other.Id, StringComparison.Ordinal);

    public static PtzHolder Rule(string ruleId) => new(PtzHolderKind.Rule, ruleId);

    public static PtzHolder System(string name) => new(PtzHolderKind.System, name);

    /// <summary>Autotrack's follow on <paramref name="cameraId"/>: one holder per camera, whatever started the follow.</summary>
    public static PtzHolder Autotrack(string cameraId) => new(PtzHolderKind.Autotrack, cameraId);
}

/// <summary>One lease: control of a camera's PTZ for a while.</summary>
public sealed record PtzLease(PtzHolder Holder, int Priority, DateTimeOffset ExpiresAt)
{
    /// <summary>How many leases the camera had had when this one was taken: a move made under it is stopped by its expiry only if no newer lease made a newer move.</summary>
    public long Epoch { get; init; }
}

/// <summary>The answer to a request for a lease. <see cref="Held"/> is the lease that stands in the way when the request was refused; <see cref="Replaced"/> is the live lease of another holder that a granted request took over.</summary>
public readonly record struct PtzLeaseResult(bool Granted, PtzLease? Held, PtzLease? Lease, PtzLease? Replaced = null);

/// <summary>
/// Who may move a camera's PTZ now (the PTZ lock). A lease has a holder, a priority and a time to live; a request of a lower
/// priority than a live lease of another holder is refused, one of an equal or higher priority takes over. The same holder renews.
/// In memory: a restart of the box frees every camera, which is the safe way round.
/// <para>
/// A lease ends when it expires, or a little after its holder stops (the grace period lets a joystick that is let go and taken
/// up again keep the camera). When the last lease of a camera has ended the camera is idle from that moment; the move home
/// after idle time counts from there. The box's own leases (<see cref="PtzHolderKind.System"/>) never make a camera idle.
/// </para>
/// </summary>
public sealed class PtzLeases(TimeProvider time)
{
    /// <summary>The priority of a person at the controls.</summary>
    public const int ManualPriority = 100;

    /// <summary>The priority of a rule.</summary>
    public const int RulePriority = 50;

    /// <summary>The priority of autotrack: below a person and a rule, above the box's own move home.</summary>
    public const int AutotrackPriority = 30;

    /// <summary>The priority of the box's own move home: it gives way to everyone.</summary>
    public const int SystemPriority = 10;

    /// <summary>
    /// How long a manual lease lasts without a command to renew it. Short (it was 30 s), since a held control renews it three times a second; longer than
    /// the longest script (10 s), so that a preset travel is not stopped by its own lease.
    /// </summary>
    public static readonly TimeSpan ManualTimeToLive = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long autotrack's lease lasts without a command to renew it. Each of its commands renews it; a follow that went away without a
    /// stop lets the camera go, and is stopped (<see cref="TakeExpired"/>), within this.
    /// </summary>
    public static readonly TimeSpan AutotrackTimeToLive = TimeSpan.FromSeconds(5);

    /// <summary>How long a lease lives on after its holder stopped.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, PtzLease> _leases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _idleSince = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expired = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _epochs = new(StringComparer.Ordinal);

    /// <summary>Takes or renews a lease on <paramref name="camera"/>.</summary>
    public PtzLeaseResult TryAcquire(string camera, PtzHolder holder, int priority, TimeSpan timeToLive)
    {
        ArgumentNullException.ThrowIfNull(camera);
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            if (_leases.TryGetValue(camera, out PtzLease? held) && held.Holder != holder && priority < held.Priority)
            {
                return new PtzLeaseResult(false, held, null);
            }

            long epoch = _epochs.GetValueOrDefault(camera) + 1;
            var lease = new PtzLease(holder, priority, now + timeToLive) { Epoch = epoch };
            PtzLease? replaced = held is not null && held.Holder != holder ? held : null;
            _leases[camera] = lease;
            _idleSince.Remove(camera);
            _expired.Remove(camera);
            _epochs[camera] = epoch;
            return new PtzLeaseResult(true, null, lease, replaced);
        }
    }

    /// <summary>The live lease on a camera, or null.</summary>
    public PtzLease? Current(string camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            return _leases.GetValueOrDefault(camera);
        }
    }

    /// <summary>The holder has stopped: its lease ends after the grace period, or at its own end if that comes first.</summary>
    public void Stop(string camera, PtzHolder holder)
    {
        ArgumentNullException.ThrowIfNull(camera);
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            if (_leases.TryGetValue(camera, out PtzLease? held) && held.Holder == holder)
            {
                DateTimeOffset end = now + Grace;
                _leases[camera] = held with { ExpiresAt = end < held.ExpiresAt ? end : held.ExpiresAt };
            }
        }
    }

    /// <summary>The holder lets go at once. The camera is idle from now on, unless the holder is the box itself.</summary>
    public void Release(string camera, PtzHolder holder)
    {
        ArgumentNullException.ThrowIfNull(camera);
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            if (_leases.TryGetValue(camera, out PtzLease? held) && held.Holder == holder)
            {
                _leases.Remove(camera);
                Ended(camera, held, now);
            }
        }
    }

    /// <summary>The cameras with no live lease that have had one since the box last put them home, and since when.</summary>
    public IReadOnlyList<(string Camera, DateTimeOffset Since)> Idle()
    {
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            return [.. _idleSince.Select(pair => (pair.Key, pair.Value))];
        }
    }

    /// <summary>
    /// When the camera is left alone from: the end of its live lease while one is held (as long as nobody renews it), else when its last lease ended; null when
    /// neither (the box itself holds it, or it has been dealt with since).
    /// </summary>
    public DateTimeOffset? AloneFrom(string camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            if (_leases.TryGetValue(camera, out PtzLease? held))
            {
                return held.Holder.Kind == PtzHolderKind.System ? null : held.ExpiresAt;
            }

            return _idleSince.TryGetValue(camera, out DateTimeOffset since) ? since : null;
        }
    }

    /// <summary>
    /// The box could not put the camera home and left it away: it is idle from <paramref name="at"/>, so that it is counted home once its idle time runs out
    /// (the box's own lease never makes a camera idle by itself). Nothing changes while someone holds it: their lease ending makes it idle.
    /// </summary>
    public void LeftAway(string camera, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(camera);
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            if (!_leases.ContainsKey(camera))
            {
                _idleSince[camera] = at;
            }
        }
    }

    /// <summary>The camera has been dealt with (put home, or it is not to be): it is not idle until the next lease ends.</summary>
    public void ClearIdle(string camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        lock (_gate)
        {
            _idleSince.Remove(camera);
        }
    }

    /// <summary>
    /// The cameras whose leases of a person, a rule or autotrack ran out since the last call, each with the epoch (how many leases the camera has had) at the time. A camera
    /// whose holder was lost may still be moving, so the caller sends it a stop.
    /// </summary>
    public IReadOnlyList<(string Camera, long Epoch)> TakeExpired()
    {
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            (string, long)[] cameras = [.. _expired.Select(camera => (camera, _epochs.GetValueOrDefault(camera)))];
            _expired.Clear();
            return cameras;
        }
    }

    /// <summary>
    /// True while the camera has no live lease and none has been taken since the <paramref name="epoch"/> that <see cref="TakeExpired"/> gave: a stop for an
    /// expired lease asks this just before it is sent, so that a person who came meanwhile is never stopped.
    /// </summary>
    public bool StillExpired(string camera, long epoch)
    {
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            return !_leases.ContainsKey(camera) && _epochs.GetValueOrDefault(camera) == epoch;
        }
    }

    /// <summary>The cameras a holder holds a live lease on.</summary>
    public IReadOnlyList<string> HeldBy(PtzHolder holder)
    {
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            return [.. _leases.Where(pair => pair.Value.Holder == holder).Select(pair => pair.Key)];
        }
    }

    /// <summary>The live leases of every holder of <paramref name="kind"/> and <paramref name="id"/> (a person in any of their tabs), with the exact holder of each.</summary>
    public IReadOnlyList<(string Camera, PtzHolder Holder)> HeldByOwner(PtzHolderKind kind, string id)
    {
        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            return [.. _leases.Where(pair => pair.Value.Holder.Kind == kind && string.Equals(pair.Value.Holder.Id, id, StringComparison.Ordinal)).Select(pair => (pair.Key, pair.Value.Holder))];
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach ((string camera, PtzLease lease) in _leases.Where(pair => pair.Value.ExpiresAt <= now).ToList())
        {
            _leases.Remove(camera);
            if (lease.Holder.Kind != PtzHolderKind.System)
            {
                _expired.Add(camera);
            }

            Ended(camera, lease, lease.ExpiresAt);
        }
    }

    private void Ended(string camera, PtzLease lease, DateTimeOffset at)
    {
        if (lease.Holder.Kind != PtzHolderKind.System)
        {
            _idleSince[camera] = at;
        }
    }
}
