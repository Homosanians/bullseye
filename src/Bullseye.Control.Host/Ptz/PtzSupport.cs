using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>Which camera and ONVIF profile PTZ is driven through, and the login to do it with. Not a record: a record prints every member.</summary>
public sealed class PtzTarget(Uri deviceService, string userName, string password, string? profileToken)
{
    public Uri DeviceService { get; } = deviceService ?? throw new ArgumentNullException(nameof(deviceService));

    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public string? ProfileToken { get; } = profileToken;

    /// <summary>Tells a target from another with the same address but another login, without keeping the login in the clear.</summary>
    public string Fingerprint() =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{DeviceService}\n{UserName}\n{Password}\n{ProfileToken}")));

    public override string ToString() => nameof(PtzTarget);
}

/// <summary>An open PTZ session and what keeps it open (the HTTP client). Disposing it closes both.</summary>
public sealed class OpenedPtz(IPtz ptz, IDisposable? owner) : IDisposable
{
    public IPtz Ptz { get; } = ptz;

    public void Dispose()
    {
        Ptz.Dispose();
        owner?.Dispose();
    }
}

/// <summary>Opens a camera's PTZ: null when it has none. The product's goes through the connector that judges certificates; a test's is a simulated camera.</summary>
public delegate Task<OpenedPtz?> PtzConnect(PtzTarget target, CancellationToken cancellationToken);

/// <summary>Timings of PTZ. A test sets them short.</summary>
public sealed class PtzOptions
{
    /// <summary>The shortest time between two moves of one camera: ten a second.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a session to a camera is kept after its last use.</summary>
    public TimeSpan SessionIdle { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long one call to a camera may take.</summary>
    public TimeSpan CallLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long after a move's own timeout the camera is told to stop if no newer move came: a lost client must never leave a camera moving.</summary>
    public TimeSpan WatchdogGrace { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest a stop waits for the move being sent (which it has cancelled) to end before it is sent anyway: a hung camera must not hold it back.</summary>
    public TimeSpan StopWait { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest one stop of the background tick may take, so that one hung camera does not hold the others back.</summary>
    public TimeSpan StopLimit { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a multi-step action (save, go to a preset, home, the test) waits for the one in progress on the camera before it is turned away with 409.</summary>
    public TimeSpan ScriptWait { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Reads of one camera's capabilities or presets are coalesced to this: a read that comes while one is being made shares it, and one that comes
    /// within this time of the last shares its answer (two a second). Zero joins reads in flight only.
    /// </summary>
    public TimeSpan ReadInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>False keeps the timer of the move home after idle time from running, for a test that calls it by hand.</summary>
    public bool IdleHomeTimer { get; init; } = true;

    /// <summary>The wait between two reads of the position while a move is checked. Wall-clock: it is the camera's pace, not the box's.</summary>
    public TimeSpan VerifyPoll { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How many reads at most wait for a move to end.</summary>
    public int VerifyAttempts { get; init; } = 12;

    /// <summary>How long the self-test's nudge runs.</summary>
    public TimeSpan Nudge { get; init; } = TimeSpan.FromMilliseconds(600);

    /// <summary>The most the self-test takes. It usually takes under ten seconds.</summary>
    public TimeSpan SelfTestBudget { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Waits for the camera. Wall-clock by default.</summary>
    public Func<TimeSpan, CancellationToken, Task> Pause { get; init; } = (span, token) => Task.Delay(span, TimeProvider.System, token);
}

/// <summary>A PTZ request that is answered with a problem: the status, the type, and the words, in this box's own.</summary>
public sealed class PtzProblemException : Exception
{
    public PtzProblemException(int status, string type, string title, string? detail = null, IReadOnlyDictionary<string, object?>? extensions = null, IReadOnlyList<FieldError>? errors = null)
        : base(title)
    {
        Status = status;
        Type = type;
        Title = title;
        Detail = detail;
        Extensions = extensions;
        Errors = errors;
    }

    public int Status { get; }

    public string Type { get; }

    public string Title { get; }

    public string? Detail { get; }

    public IReadOnlyDictionary<string, object?>? Extensions { get; }

    public IReadOnlyList<FieldError>? Errors { get; }

    public static PtzProblemException Of(PtzFaultMessage message) => new(
        StatusCodes.Status422UnprocessableEntity,
        Problems.Urn(message.Code),
        message.Title,
        message.Detail);

    public static PtzProblemException Invalid(string path, string message) =>
        new(StatusCodes.Status422UnprocessableEntity, Problems.Validation, "The request cannot be used as it is", errors: [new FieldError(path, message)]);

    public static PtzProblemException Unsupported(string title, string detail) =>
        new(StatusCodes.Status422UnprocessableEntity, Problems.PtzUnsupported, title, detail);

    public static PtzProblemException Missing(string what) => new(StatusCodes.Status404NotFound, Problems.NotFound, $"{what} was not found");
}

/// <summary>
/// Keeps one open session to each camera that is being driven, so that a joystick that resends ten times a second does not log in,
/// read the clock and find the PTZ service each time. A session is dropped when it has been idle, when the camera's address or login
/// changed (the fingerprint of the target differs), and on any failure that says the camera is not as it was (refused login, no answer).
/// </summary>
public sealed class PtzSessions(PtzConnect connect, TimeProvider time, PtzOptions options) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _opening = new(StringComparer.Ordinal);

    private sealed class Entry(OpenedPtz opened, string fingerprint, DateTimeOffset lastUsed)
    {
        public OpenedPtz Opened { get; } = opened;

        public string Fingerprint { get; } = fingerprint;

        public DateTimeOffset LastUsed { get; set; } = lastUsed;
    }

    /// <summary>The open PTZ of a camera, opened now if need be; null when the camera has none.</summary>
    public async Task<IPtz?> GetAsync(string cameraId, PtzTarget target, CancellationToken cancellationToken)
    {
        string fingerprint = target.Fingerprint();
        if (TryTake(cameraId, fingerprint) is { } kept)
        {
            return kept;
        }

        SemaphoreSlim opening;
        lock (_gate)
        {
            if (!_opening.TryGetValue(cameraId, out opening!))
            {
                opening = _opening[cameraId] = new SemaphoreSlim(1, 1);
            }
        }

        await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryTake(cameraId, fingerprint) is { } meanwhile)
            {
                return meanwhile;
            }

            using var limit = new CancellationTokenSource(options.CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
            OpenedPtz? opened = await connect(target, linked.Token).ConfigureAwait(false);
            if (opened is null)
            {
                return null;
            }

            lock (_gate)
            {
                _sessions[cameraId] = new Entry(opened, fingerprint, time.GetUtcNow());
            }

            return opened.Ptz;
        }
        finally
        {
            opening.Release();
        }
    }

    /// <summary>Closes the sessions that have been idle too long. Called on a tick, so a camera nobody drives any more does not keep a connection.</summary>
    public int Sweep()
    {
        var expired = new List<Entry>();
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            foreach ((string id, Entry entry) in _sessions.ToList())
            {
                if (now - entry.LastUsed > options.SessionIdle)
                {
                    _sessions.Remove(id);
                    expired.Add(entry);
                }
            }
        }

        foreach (Entry entry in expired)
        {
            entry.Opened.Dispose();
        }

        return expired.Count;
    }

    /// <summary>The number of sessions open now.</summary>
    public int Open
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Count;
            }
        }
    }

    /// <summary>Forgets the session of a camera: the next use opens a new one.</summary>
    public void Invalidate(string cameraId)
    {
        Entry? gone;
        lock (_gate)
        {
            _sessions.Remove(cameraId, out gone);
        }

        gone?.Opened.Dispose();
    }

    public void Dispose()
    {
        Entry[] all;
        lock (_gate)
        {
            all = [.. _sessions.Values];
            _sessions.Clear();
        }

        foreach (Entry entry in all)
        {
            entry.Opened.Dispose();
        }
    }

    private IPtz? TryTake(string cameraId, string fingerprint)
    {
        var expired = new List<Entry>();
        IPtz? found = null;
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            foreach ((string id, Entry entry) in _sessions.ToList())
            {
                if (now - entry.LastUsed > options.SessionIdle || (id == cameraId && entry.Fingerprint != fingerprint))
                {
                    _sessions.Remove(id);
                    expired.Add(entry);
                }
            }

            if (_sessions.TryGetValue(cameraId, out Entry? current))
            {
                current.LastUsed = now;
                found = current.Opened.Ptz;
            }
        }

        foreach (Entry entry in expired)
        {
            entry.Opened.Dispose();
        }

        return found;
    }
}

/// <summary>
/// Holds moves of one camera to ten a second. A command that arrives while one is being sent, or too soon after one, waits; of
/// several that wait only the latest is sent and the others are answered as superseded (a held joystick resends, so the
/// latest says all there is to say). A stop is never held back by the interval, but it never overtakes a move that is being sent:
/// <see cref="RunUrgentAsync"/> drops what waits, cancels the send in flight and waits for it a little (<see cref="PtzOptions.StopWait"/>, so a hung camera
/// cannot hold it), and sends. While it is being sent, a move that arrives waits behind it.
/// </summary>
public sealed class PtzCommandGate(TimeProvider time, PtzOptions options)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, State> _cameras = new(StringComparer.Ordinal);

    private sealed class State
    {
        public bool Draining { get; set; }

        public DateTimeOffset NextAllowed { get; set; }

        public Pending? Waiting { get; set; }

        /// <summary>Completes when the send in flight (a move or a stop) is over, however it ended; null when none is.</summary>
        public TaskCompletionSource? InFlight { get; set; }

        /// <summary>Cancels the move being sent.</summary>
        public CancellationTokenSource? FlightCts { get; set; }

        /// <summary>How many stops are being waited for or sent; a move waits while there is one.</summary>
        public int Urgent { get; set; }

        /// <summary>Goes up when a send that would not end was given up on, so that it changes nothing if it ends later.</summary>
        public long Epoch { get; set; }
    }

    private sealed record Pending(Func<CancellationToken, Task> Send, TaskCompletionSource<bool> Done, CancellationToken Token);

    /// <summary>Sends <paramref name="send"/>, now or when its turn comes. True when it was sent, false when a later command took its place.</summary>
    public async Task<bool> RunAsync(string camera, Func<CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        State state;
        TaskCompletionSource<bool>? done = null;
        TaskCompletionSource? mine = null;
        CancellationTokenSource? flight = null;
        long epoch = 0;
        lock (_gate)
        {
            state = _cameras.TryGetValue(camera, out State? known) ? known : _cameras[camera] = new State();
            if (!state.Draining && state.Urgent == 0 && time.GetUtcNow() >= state.NextAllowed)
            {
                state.Draining = true;
                mine = state.InFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                flight = state.FlightCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                epoch = state.Epoch;
            }
            else
            {
                state.Waiting?.Done.TrySetResult(false);
                done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                state.Waiting = new Pending(send, done, cancellationToken);
                if (!state.Draining && state.Urgent == 0)
                {
                    state.Draining = true;
                    _ = Task.Run(() => DrainAsync(state), CancellationToken.None);
                }
            }
        }

        if (mine is null)
        {
            return await done!.Task.ConfigureAwait(false);
        }

        try
        {
            await send(flight!.Token).ConfigureAwait(false);
            return true;
        }
        finally
        {
            lock (_gate)
            {
                Finished(state, mine, flight!, epoch);
            }

            mine.TrySetResult();
            flight!.Dispose();
        }
    }

    /// <summary>
    /// Sends a stop (or anything else that must come last): what waits is dropped, the send in flight is cancelled and waited for, but for no longer than
    /// <see cref="PtzOptions.StopWait"/>, then this is sent at once. A move that failed or hung does not hold it back.
    /// </summary>
    public async Task RunUrgentAsync(string camera, Func<CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        State state;
        Task? inFlight;
        lock (_gate)
        {
            state = _cameras.TryGetValue(camera, out State? known) ? known : _cameras[camera] = new State();
            if (state.Waiting is { } waiting)
            {
                state.Waiting = null;
                waiting.Done.TrySetResult(false);
            }

            inFlight = state.InFlight?.Task;
            try
            {
                state.FlightCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The send ended as this was called.
            }

            state.Urgent++;
        }

        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (inFlight is not null)
            {
                try
                {
                    await inFlight.WaitAsync(options.StopWait, time, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Hung: the stop goes out all the same, and the moves that come after do not wait for it.
                    lock (_gate)
                    {
                        state.Epoch++;
                        state.Draining = false;
                        state.FlightCts = null;
                    }
                }
            }

            lock (_gate)
            {
                state.InFlight = mine;
            }

            await send(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(state.InFlight, mine))
                {
                    state.InFlight = null;
                }

                state.Urgent--;
                state.NextAllowed = time.GetUtcNow() + options.MinInterval;
                if (state.Urgent == 0 && state.Waiting is not null && !state.Draining)
                {
                    state.Draining = true;
                    _ = Task.Run(() => DrainAsync(state), CancellationToken.None);
                }
            }

            mine.TrySetResult();
        }
    }

    /// <summary>Drops the command that waits for its turn, if there is one.</summary>
    public void Cancel(string camera)
    {
        lock (_gate)
        {
            if (_cameras.TryGetValue(camera, out State? state) && state.Waiting is { } waiting)
            {
                state.Waiting = null;
                waiting.Done.TrySetResult(false);
            }
        }
    }

    /// <summary>Called under the lock when a move's send is over.</summary>
    private void Finished(State state, TaskCompletionSource mine, CancellationTokenSource flight, long epoch)
    {
        if (state.Epoch != epoch)
        {
            // Given up on while it hung: the state belongs to what came after.
            return;
        }

        if (ReferenceEquals(state.InFlight, mine))
        {
            state.InFlight = null;
        }

        if (ReferenceEquals(state.FlightCts, flight))
        {
            state.FlightCts = null;
        }

        state.NextAllowed = time.GetUtcNow() + options.MinInterval;
        if (state.Waiting is null || state.Urgent > 0)
        {
            state.Draining = false;
        }
        else
        {
            _ = Task.Run(() => DrainAsync(state), CancellationToken.None);
        }
    }

    private async Task DrainAsync(State state)
    {
        while (true)
        {
            Pending? next;
            TimeSpan wait;
            lock (_gate)
            {
                next = state.Waiting;
                if (next is null || state.Urgent > 0)
                {
                    state.Draining = false;
                    return;
                }

                wait = state.NextAllowed - time.GetUtcNow();
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time).ConfigureAwait(false);
            }

            TaskCompletionSource flightDone;
            CancellationTokenSource flight;
            long epoch;
            lock (_gate)
            {
                if (state.Urgent > 0)
                {
                    state.Draining = false;
                    return;
                }

                if (!ReferenceEquals(state.Waiting, next))
                {
                    continue;
                }

                state.Waiting = null;
                flightDone = state.InFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                flight = state.FlightCts = CancellationTokenSource.CreateLinkedTokenSource(next.Token);
                epoch = state.Epoch;
            }

            try
            {
                next.Token.ThrowIfCancellationRequested();
                await next.Send(flight.Token).ConfigureAwait(false);
                next.Done.TrySetResult(true);
            }
            catch (Exception error)
            {
                next.Done.TrySetException(error);
            }

            bool again;
            lock (_gate)
            {
                if (state.Epoch != epoch)
                {
                    // Given up on while it hung: another drain or send owns the state now.
                    flightDone.TrySetResult();
                    flight.Dispose();
                    return;
                }

                if (ReferenceEquals(state.InFlight, flightDone))
                {
                    state.InFlight = null;
                }

                if (ReferenceEquals(state.FlightCts, flight))
                {
                    state.FlightCts = null;
                }

                state.NextAllowed = time.GetUtcNow() + options.MinInterval;
                again = state.Waiting is not null && state.Urgent == 0;
                if (!again)
                {
                    state.Draining = false;
                }
            }

            flightDone.TrySetResult();
            flight.Dispose();
            if (!again)
            {
                return;
            }
        }
    }
}

/// <summary>
/// Coalesces the reads of one camera that ask the camera something (its capabilities, its presets): at most two a second. A read that comes
/// while one is in flight shares it; one that comes within <see cref="PtzOptions.ReadInterval"/> of the last shares its answer. A write
/// to the camera calls <see cref="Invalidate"/>, so what follows it is read afresh. An answer that failed is shared by those who waited for
/// it and kept by none.
/// </summary>
public sealed class PtzReadGate(TimeProvider time, PtzOptions options)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed class Entry
    {
        public Task? InFlight { get; set; }

        public object? Value { get; set; }

        public DateTimeOffset At { get; set; }

        public bool Has { get; set; }
    }

    public Task<T> ReadAsync<T>(string kind, string camera, Func<Task<T>> read)
    {
        string key = kind + "|" + camera;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                _entries[key] = entry = new Entry();
            }

            if (entry.InFlight is Task<T> shared)
            {
                return shared;
            }

            if (entry.Has && entry.Value is T cached && time.GetUtcNow() - entry.At < options.ReadInterval)
            {
                return Task.FromResult(cached);
            }

            Task<T> started = Track(entry, read);
            entry.InFlight = started;
            return started;
        }
    }

    /// <summary>Forgets what was read of a camera, so that the next read goes to the camera.</summary>
    public void Invalidate(string camera)
    {
        lock (_gate)
        {
            foreach ((string key, Entry entry) in _entries)
            {
                if (key.EndsWith("|" + camera, StringComparison.Ordinal))
                {
                    entry.Has = false;
                    entry.Value = null;
                }
            }
        }
    }

    private async Task<T> Track<T>(Entry entry, Func<Task<T>> read)
    {
        // Never inline: the caller sets the in-flight marker after this returns.
        await Task.Yield();
        try
        {
            T value = await read().ConfigureAwait(false);
            lock (_gate)
            {
                entry.Value = value;
                entry.Has = true;
                entry.At = time.GetUtcNow();
            }

            return value;
        }
        finally
        {
            lock (_gate)
            {
                entry.InFlight = null;
            }
        }
    }
}

/// <summary>Told when a person's session ends, so that the cameras they hold are stopped and let go. Never fails and never waits.</summary>
public interface IPtzSessionEnds
{
    void SessionEnded(string userId);
}

/// <summary>What uses a preset: a patrol, an autotracking return point, a rule, the move home. Each later phase adds its own source.</summary>
public sealed record PtzPresetUse(string Kind, string Description);

/// <summary>Lists what uses a preset, so that it is not deleted or overwritten unawares (spec rule 6).</summary>
public interface IPtzPresetUsers
{
    IReadOnlyList<PtzPresetUse> UsesOf(string cameraId, string presetKey);
}

/// <summary>The one use there is in Phase 1: the home position, and the move home after idle time that goes to it.</summary>
public sealed class HomePresetUsers(SettingsStore settings) : IPtzPresetUsers
{
    public IReadOnlyList<PtzPresetUse> UsesOf(string cameraId, string presetKey)
    {
        if (presetKey != PtzKeys.Home)
        {
            return [];
        }

        var uses = new List<PtzPresetUse> { new("home", "It is this camera's home position.") };
        TimeSpan after = settings.Resolve(cameraId).Settings.PtzReturnHomeAfter;
        if (after > TimeSpan.Zero)
        {
            uses.Add(new("return-home", $"The camera goes home after {(int)after.TotalSeconds} seconds without control, and goes here."));
        }

        return uses;
    }
}
