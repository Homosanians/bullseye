using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Time;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;

namespace Bullseye.Control.Host.Time;

/// <summary>
/// Where a camera's clock stands. <paramref name="Offset"/> is the camera's clock minus the box's, to 100 ms, and is
/// null while the camera has not answered. <paramref name="ZoneTakenAs"/> is <c>posix-rule</c> or <c>fixed-offset</c> once the box has set
/// the camera's time zone. <paramref name="Problem"/> is a sentence of the box's own words, never the camera's.
/// </summary>
public sealed record CameraClockStatus(
    string CameraId,
    ClockSyncMode Mode,
    ClockState State,
    TimeSpan? Offset,
    DateTimeOffset? MeasuredAt,
    string? ZoneTakenAs,
    DateTimeOffset? LastSetAt,
    string? Problem);

/// <summary>
/// The sentences the box says about a camera's clock. Fixed text: a camera's own words are never repeated, because they are untrusted
/// and can hold an address.
/// </summary>
public static class ClockProblems
{
    public const string LoginNotAllowed = "The camera does not let the server's login change its time.";
    public const string LoginRejected = "The camera did not accept the server's login.";
    public const string TimeRefused = "The camera did not accept the new time.";
    public const string ZoneRefused = "The camera did not accept the time zone.";
    public const string NtpRefused = "The camera did not accept the NTP server.";
    public const string NotAnswering = "The camera is not answering. The last reading is shown.";
    public const string NoNtpServer = "No NTP server is set.";
    public const string NoOnvif = "This camera was added by its stream addresses, so the server cannot reach its clock.";
    public const string LoginClosed = "The server cannot open this camera's login.";
    public const string SetRestartsCamera = "The camera restarts when the server sets its time, so the server stopped setting it. Sync now tries once more.";

    /// <summary>
    /// What to do about a camera whose clock resets, said when its clock is not set or a Sync now fails. The web panel says the same words
    /// (<c>CLOCK_RESETS_HINT</c> in <c>clockWords.ts</c>).
    /// </summary>
    public const string ClockResetsHint = "If this camera loses its time when it restarts, set an NTP server in the camera's own web page, or use Keep cameras on time in the server's Time settings.";
}

/// <summary>
/// Keeps the cameras' clocks right, and says when it cannot. For each camera with ONVIF, on the injected clock:
/// <list type="number">
/// <item><b>Measure</b> every 10 minutes and after every set: the camera's clock is read (no login is needed) and compared with the box's,
/// with the round trip taken off (<see cref="ClockRules.Offset"/>).</item>
/// <item><b>Set</b>, in mode <see cref="ClockSyncMode.Box"/>, at adoption, every hour and 5 s after the camera's <c>camera_offline</c> event ends:
/// the box's UTC time and its time zone as a POSIX string. In mode <see cref="ClockSyncMode.Ntp"/> the camera is pointed at the NTP server
/// and told to follow it. In mode <see cref="ClockSyncMode.Off"/> the box only measures: <b>nothing is ever written in that mode</b>.</item>
/// <item>A change of <c>clock.sync</c>, <c>clock.ntp_server</c> or <c>time.zone</c> is seen at the next tick (2 s); a mode that writes sets at once.</item>
/// <item>A camera that goes quiet after a write (the set or the read after it gets no answer, or the look is cut off), or whose
/// <c>camera_offline</c> event starts within <c>health.stream_down_after</c> plus <see cref="OfflineSlack"/> of a write that read back,
/// <see cref="QuietSetsBeforeStop"/> times in a row is taken as one that restarts when its time is set: the box stops setting it and only reads it, and the camera is
/// <see cref="ClockState.Refused"/> with <see cref="ClockProblems.SetRestartsCamera"/>. Sync now, or a change of the settings above, tries again.
/// A write that reads back clears the count only once that window has passed with no offline. The count is kept in memory, so after a restart of the box the camera may restart up to that many times more before the sets stop.</item>
/// </list>
/// A camera that refuses a set is <see cref="ClockState.Refused"/> with a reason in fixed words; it never stops anything else (adoption included). The
/// box's clock and the media core's are not touched: recordings stay timed by the box. Logs and statuses name a camera by its id and never hold
/// an address or a login.
/// </summary>
public sealed class CameraClockWatch : BackgroundService
{
    /// <summary>How often a camera's clock is read.</summary>
    public static readonly TimeSpan MeasureEvery = TimeSpan.FromMinutes(10);

    /// <summary>How often a camera's clock is set.</summary>
    public static readonly TimeSpan SetEvery = TimeSpan.FromHours(1);

    /// <summary>How long after a camera comes back from offline its clock is set again.</summary>
    public static readonly TimeSpan AfterOffline = TimeSpan.FromSeconds(5);

    /// <summary>How long after a camera did not answer it is asked again.</summary>
    public static readonly TimeSpan RetryUnanswered = TimeSpan.FromMinutes(2);

    /// <summary>How long after a camera seemed still to be catching up with its NTP server it is read again.</summary>
    public static readonly TimeSpan RetryCatchingUp = TimeSpan.FromMinutes(1);

    /// <summary>The longest one look at a camera, all its ONVIF calls together.</summary>
    public static readonly TimeSpan OperationLimit = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Added to the camera's <c>health.stream_down_after</c> to make the window after a write that read back in which a <c>camera_offline</c> start
    /// counts against it. The event starts that long after the last frame is seen; the slack covers the media link's 5 s polls of the last
    /// frame and of the offline check (up to 10 s), the media core noticing a stalled stream, and a camera that takes a few seconds to go
    /// down after the write.
    /// </summary>
    public static readonly TimeSpan OfflineSlack = TimeSpan.FromSeconds(30);

    /// <summary>How many writes in a row that lose the camera stop the sets to it.</summary>
    public const int QuietSetsBeforeStop = 2;

    /// <summary>The most cameras looked at at once.</summary>
    public const int MaxLooks = 8;

    /// <summary>The longest a schedule is put off at random, so that the cameras are not all set on the hour together.</summary>
    public static readonly TimeSpan MaxJitter = TimeSpan.FromSeconds(60);

    /// <summary>How often the loop looks at what is due.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly OnvifConnector _connect;
    private readonly IEventBus _events;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _running = [];
    private bool _stopped;
    private readonly SemaphoreSlim _slots = new(MaxLooks, MaxLooks);

    public CameraClockWatch(CameraStore cameras, SettingsStore settings, OnvifConnector connect, IEventBus events, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(connect);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _cameras = cameras;
        _settings = settings;
        _connect = connect;
        _events = events;
        _time = time;
        _loggers = loggers;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
    }

    /// <summary>A test hook, called when a pass of the loop is over.</summary>
    internal Action? Passed { get; set; }

    /// <summary>How long a retry after no answer is put off, 0 to 30 s. A test sets it.</summary>
    internal Func<TimeSpan> RetryJitter { get; set; } = () => TimeSpan.FromSeconds(Random.Shared.NextDouble() * 30);

    /// <summary>How long the next regular measure or set is put off, 0 to <see cref="MaxJitter"/>. A test sets it.</summary>
    internal Func<TimeSpan> Jitter { get; set; } = () => TimeSpan.FromSeconds(Random.Shared.NextDouble() * MaxJitter.TotalSeconds);

    /// <summary>One camera's clock now; null when there is no such camera.</summary>
    public CameraClockStatus? StatusOf(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return _cameras.Find(cameraId) is { } camera ? Report(camera, EntryOf(camera.Id)) : null;
    }

    /// <summary>Every camera's clock, in the order of the camera list.</summary>
    public IReadOnlyList<CameraClockStatus> Statuses() => [.. _cameras.List().Select(camera => Report(camera, EntryOf(camera.Id)))];

    /// <summary>
    /// How far the camera's clock was from the box's when last read (camera minus box), for dating its events; null when it never was.
    /// It stays what it last was while the camera does not answer.
    /// </summary>
    public TimeSpan? OffsetOf(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        lock (_gate)
        {
            return _entries.TryGetValue(cameraId, out Entry? entry) ? entry.LastOffset : null;
        }
    }

    /// <summary>
    /// Sets the camera's clock now, in its mode, and reads it back. In mode <see cref="ClockSyncMode.Off"/> it only reads it: nothing is written.
    /// Waits for a look already under way.
    /// </summary>
    /// <returns>The status after the attempt; null when there is no such camera.</returns>
    public async Task<CameraClockStatus?> SyncNowAsync(string cameraId, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        if (_cameras.Find(cameraId) is not { } camera)
        {
            return null;
        }

        Entry entry = EntryOf(camera.Id);

        // A sync the user asked for is not held to the cap of MaxLooks: it is one click on one camera, and must not wait behind a
        // pass of other cameras. It still waits for that camera's own look to end, so two looks never overlap on one camera.
        await entry.Busy.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                // The user's own try (taken under Busy, so no pass sets in between): one more quiet write stops the sets again.
                TryOnceMore(entry);
            }

            StoredSettings stored = _settings.Snapshot();
            await LookAsync(camera, entry, stored.Resolve(camera.Id).Settings, forceSet: true, cancellation).ConfigureAwait(false);
        }
        finally
        {
            entry.Busy.Release();
        }

        return Report(camera, entry);
    }

    /// <summary>
    /// The first look at a camera that is being adopted, before it is stored: its clock is set from the box (or pointed at the NTP server) once,
    /// so that the camera starts right. It never throws and never keeps the adoption waiting longer than <paramref name="limit"/>: a camera
    /// that refuses, or does not answer, has its state kept and raises its alert like any other.
    /// </summary>
    public async Task SyncNewAsync(string cameraId, Uri deviceService, string userName, string password, TimeSpan limit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(deviceService);
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);
        Entry entry = EntryOf(cameraId);
        lock (_gate)
        {
            // Not stored yet: kept out of Forget until the adoption stores it, so what this look learns reaches the stored camera.
            entry.AdoptingSince = _time.GetUtcNow();
        }

        string outcome = "not looked at";
        try
        {
            await entry.Busy.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                EffectiveSettings effective = _settings.Snapshot().Resolve(cameraId).Settings;

                // The settings this look follows are the ones a later change is told from: a change made before the first pass sees the
                // stored camera is a change, not the first settings seen.
                lock (_gate)
                {
                    entry.Fingerprint = Fingerprint(effective);
                }

                // The adoption's bound is the look's own limit, so a look it cuts off is applied like any other: a camera that hangs on
                // the set counts that write as a quiet one.
                TimeSpan lookLimit = limit < OperationLimit ? limit : OperationLimit;
                await LookAsync(cameraId, deviceService, new CameraLogin(userName, password), entry, effective, forceSet: true, lookLimit, cancellation).ConfigureAwait(false);
                outcome = Describe(entry);
            }
            finally
            {
                entry.Busy.Release();
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            // Whatever happened, the adoption goes on.
            outcome = "not finished";
            ControlLog.CameraClockPassFailed(_logger, cameraId, error.GetType().Name);
        }

        ControlLog.CameraClockAtAdoption(_logger, cameraId, outcome);
    }

    /// <summary>One look at every camera that is due. Passes run one at a time; the loop calls this, and a test may too.</summary>
    public Task PassAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = _time.GetUtcNow();
        StoredSettings stored = _settings.Snapshot();
        IReadOnlyList<CameraRecord> cameras = _cameras.List();
        Forget(cameras);

        foreach (CameraRecord camera in cameras)
        {
            if (camera.DeviceService is null)
            {
                continue;
            }

            Entry entry = EntryOf(camera.Id);
            EffectiveSettings effective = stored.Resolve(camera.Id).Settings;
            if (!Due(entry, effective, now, out bool set))
            {
                continue;
            }

            if (!entry.Busy.Wait(0, CancellationToken.None))
            {
                continue;
            }

            // Not awaited: a camera that hangs holds its own look (and its own Busy) and nobody else's. At most MaxLooks run at once.
            Task look = LookInSlotAsync(camera, entry, effective, set, cancellation);
            lock (_gate)
            {
                _running.Add(look);
            }

            _ = look.ContinueWith(
                finished =>
                {
                    lock (_gate)
                    {
                        _running.Remove(finished);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return Task.CompletedTask;
    }

    /// <summary>Completes when no look is running. For the tests: the loop never waits for the looks.</summary>
    internal async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_gate)
            {
                running = [.. _running];
            }

            if (running.Length == 0)
            {
                return;
            }

            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    private async Task LookInSlotAsync(CameraRecord camera, Entry entry, EffectiveSettings effective, bool set, CancellationToken cancellation)
    {
        try
        {
            await _slots.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            entry.Busy.Release();
            return;
        }

        try
        {
            await LookAndReleaseAsync(camera, entry, effective, set, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The watch is stopping: the look ends here and says nothing.
        }
        finally
        {
            try
            {
                _slots.Release();
            }
            catch (ObjectDisposedException)
            {
                // Stopped and drained past its time: nothing is waiting for a slot.
            }
        }
    }

    /// <summary>How long a stop waits for the looks that are under way.</summary>
    public static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);

    /// <summary>Stops the loop, gives the looks under way a few seconds to end (they are cancelled with the loop), then lets none of them change a status or log.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WhenIdleAsync().WaitAsync(DrainLimit, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            // A look that will not end is left behind; it cannot Apply.
        }

        Volatile.Write(ref _stopped, true);
        _slots.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start, like the media link: nothing here may delay the listener.
        await Task.Yield();
        using IDisposable subscription = _events.Subscribe("camera-clocks", OnEventAsync);
        using var timer = new PeriodicTimer(Tick, _time);
        try
        {
            do
            {
                try
                {
                    await PassAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A pass that fails must not end the watch: the next one looks again.
                catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    ControlLog.CameraClockPassFailed(_logger, "-", error.GetType().Name);
                }

                Passed?.Invoke();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// A camera that was offline and is back: its clock is set again five seconds later. A camera that goes offline soon after a write that
    /// read back: that write counts as a quiet one, as from a camera that took the time and then restarted.
    /// </summary>
    internal ValueTask OnEventAsync(EventChange change, CancellationToken cancellation)
    {
        if (change is { Phase: EventPhase.Started, Event: { Source: EventSources.System, Kind: SystemEventKinds.CameraOffline, CameraId: { } gone } })
        {
            TimeSpan offlineAfter = _settings.Snapshot().Resolve(gone).Settings.StreamDownAfter;
            bool stoppedNow = false;
            lock (_gate)
            {
                if (_entries.TryGetValue(gone, out Entry? entry))
                {
                    DateTimeOffset now = _time.GetUtcNow();
                    Settle(entry, offlineAfter, now);

                    // The event starts when video was last seen, which the media link notes every 5 s: an offline whose video stopped
                    // before the write was not caused by it.
                    if (entry.GoodWriteAt is { } wrote && change.Event.StartUtc >= wrote - MediaLink.Interval)
                    {
                        entry.GoodWriteAt = null;
                        stoppedNow = Strike(entry);
                        if (entry.SetStopped)
                        {
                            entry.SetRefused = true;
                            entry.Problem = ClockProblems.SetRestartsCamera;
                            entry.State = ClockState.Refused;
                        }
                    }
                }
            }

            if (stoppedNow)
            {
                ControlLog.CameraClockSetsStopped(_logger, gone, QuietSetsBeforeStop);
            }
        }

        if (change is { Phase: EventPhase.Ended, Event: { Source: EventSources.System, Kind: SystemEventKinds.CameraOffline, CameraId: { } camera } })
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(camera, out Entry? entry))
                {
                    DateTimeOffset due = _time.GetUtcNow() + AfterOffline;
                    entry.NextSet = due;
                    entry.NextMeasure = due;
                }
            }
        }

        return ValueTask.CompletedTask;
    }

    private async Task LookAndReleaseAsync(CameraRecord camera, Entry entry, EffectiveSettings effective, bool set, CancellationToken cancellation)
    {
        try
        {
            await LookAsync(camera, entry, effective, set, cancellation).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // One camera's failure must not stop the others.
        catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
        {
            ControlLog.CameraClockPassFailed(_logger, camera.Id, error.GetType().Name);
        }
        finally
        {
            entry.Busy.Release();
        }
    }

    /// <summary>Whether the camera needs a look now, and whether the look sets its clock. Also notes a change of the settings that matter.</summary>
    private bool Due(Entry entry, EffectiveSettings effective, DateTimeOffset now, out bool set)
    {
        lock (_gate)
        {
            string fingerprint = Fingerprint(effective);
            if (entry.Fingerprint is null)
            {
                entry.Fingerprint = fingerprint;
            }
            else if (!string.Equals(entry.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                // The settings changed: a mode that writes sets at once (a camera the sets were stopped for too), and off reads at once.
                entry.Fingerprint = fingerprint;
                TryOnceMore(entry);
                entry.NextSet = now;
                entry.NextMeasure = now;
            }

            Settle(entry, effective.StreamDownAfter, now);
            set = effective.ClockSync != ClockSyncMode.Off && !entry.SetStopped && entry.NextSet <= now;
            return set || entry.NextMeasure <= now;
        }
    }

    /// <summary>
    /// Lets a camera the sets were stopped for be set once more. It keeps one quiet write against it, so that if this one goes quiet too the
    /// sets stop again at once and the status stays true; a write that reads back clears it once its window passes with no offline.
    /// </summary>
    private static void TryOnceMore(Entry entry)
    {
        if (entry.SetStopped)
        {
            entry.SetStopped = false;
            entry.QuietSets = QuietSetsBeforeStop - 1;
        }
    }

    /// <summary>A write that read back and saw no offline start within the window is good: the count of quiet writes is cleared.</summary>
    private static void Settle(Entry entry, TimeSpan offlineAfter, DateTimeOffset now)
    {
        if (entry.GoodWriteAt is { } wrote && now > wrote + offlineAfter + OfflineSlack)
        {
            entry.GoodWriteAt = null;
            entry.QuietSets = 0;
        }
    }

    /// <summary>One more quiet write. True when it is the one that stops the sets.</summary>
    private static bool Strike(Entry entry)
    {
        entry.QuietSets++;
        if (entry.QuietSets >= QuietSetsBeforeStop && !entry.SetStopped)
        {
            entry.SetStopped = true;
            return true;
        }

        return false;
    }

    private static string Fingerprint(EffectiveSettings effective) =>
        string.Create(CultureInfo.InvariantCulture, $"{effective.ClockSync}|{effective.ClockNtpServer}|{SettingTimeZones.NameOf(effective.TimeZone)}");

    private Task LookAsync(CameraRecord camera, Entry entry, EffectiveSettings effective, bool forceSet, CancellationToken cancellation)
    {
        if (camera.DeviceService is not { } service)
        {
            return Task.CompletedTask;
        }

        CameraLogin login;
        try
        {
            CameraSecret secret = _cameras.Secret(camera.Id);
            login = new CameraLogin(secret.UserName, secret.Password);
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            // The login cannot be opened: the box says so elsewhere (camera-needs-login). A camera can still be read, but not set.
            login = CameraLogin.None;
        }

        return LookAsync(camera.Id, service, login, entry, effective, forceSet, OperationLimit, cancellation);
    }

    /// <summary>The login of a camera for one look. Not a record: a record prints every member.</summary>
    private sealed class CameraLogin(string? userName, string? password)
    {
        public static CameraLogin None { get; } = new(null, null);

        public string? UserName { get; } = userName;

        public string? Password { get; } = password;

        public bool Open => UserName is not null && Password is not null;

        public override string ToString() => nameof(CameraLogin);
    }

    private async Task LookAsync(string cameraId, Uri service, CameraLogin login, Entry entry, EffectiveSettings effective, bool forceSet, TimeSpan lookLimit, CancellationToken cancellation)
    {
        ClockSyncMode mode = effective.ClockSync;
        string? ntpServer = string.IsNullOrWhiteSpace(effective.ClockNtpServer) ? null : effective.ClockNtpServer.Trim();
        bool attempt = forceSet && mode != ClockSyncMode.Off;

        // With no server set the mode behaves as off, and the status says why.
        string? noServer = mode == ClockSyncMode.Ntp && ntpServer is null ? ClockProblems.NoNtpServer : null;
        bool write = attempt && noServer is null;

        Result result;
        var progress = new LookProgress();
        try
        {
            using HttpClient http = CameraNetwork.Client(_connect(service));
            using var limit = new CancellationTokenSource(lookLimit, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
            var client = new OnvifClient(http, service, _time, _loggers.CreateLogger<OnvifClient>());
            result = await OperateAsync(client, login, effective, mode, ntpServer, write, progress, linked.Token).ConfigureAwait(false);
        }
        catch (CameraAddressRefusedException)
        {
            // The camera's address is no longer on a local network; nothing is sent to it.
            result = Result.Unanswered;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // Cut off by the operation limit: after a write went out, the camera went quiet on it.
            result = Result.Unanswered with { QuietAfterWrite = progress.WriteSent };
        }

        Apply(cameraId, entry, mode, effective.StreamDownAfter, result, noServer, attempt);
    }

    /// <summary>How far one look got: whether a write to the camera's clock went out.</summary>
    private sealed class LookProgress
    {
        public bool WriteSent { get; set; }
    }

    private async Task<Result> OperateAsync(OnvifClient client, CameraLogin login, EffectiveSettings effective, ClockSyncMode mode, string? ntpServer, bool write, LookProgress progress, CancellationToken cancellation)
    {
        ClockReading before;
        try
        {
            before = await client.ReadClockAsync(cancellation).ConfigureAwait(false);
        }
        catch (OnvifException)
        {
            return Result.Unanswered;
        }

        if (!write)
        {
            return Result.Read(before, wrote: false);
        }

        if (!login.Open)
        {
            return Result.Read(before, wrote: false) with { Problem = ClockProblems.LoginClosed, Refused = true };
        }

        client.SetCredentials(login.UserName!, login.Password!);
        string zoneTakenAs;
        progress.WriteSent = true;
        try
        {
            zoneTakenAs = mode == ClockSyncMode.Ntp
                ? await SetNtpAsync(client, ntpServer!, effective.TimeZone, cancellation).ConfigureAwait(false)
                : await SetFromBoxAsync(client, effective.TimeZone, cancellation).ConfigureAwait(false);
        }
        catch (ClockSetRefusedException refused)
        {
            return Result.Read(before, wrote: false) with { Problem = refused.Problem, Refused = true };
        }
        catch (OnvifException)
        {
            // The camera answered the read, then not the write: it may have restarted on it.
            return Result.Unanswered with { QuietAfterWrite = true };
        }

        try
        {
            // The set moved the camera's clock; reading it again is also how the client learns the time to sign with.
            ClockReading after = await client.ReadClockAsync(cancellation).ConfigureAwait(false);
            return Result.Read(after, wrote: true) with { ZoneTakenAs = zoneTakenAs };
        }
        catch (OnvifException)
        {
            return Result.Unanswered with { ZoneTakenAs = zoneTakenAs, Wrote = true, QuietAfterWrite = true };
        }
    }

    /// <summary>Sets the time and the zone from the box's. If the camera refuses the zone as a rule, once more as a fixed offset. Returns how the zone was taken.</summary>
    private async Task<string> SetFromBoxAsync(OnvifClient client, TimeZoneInfo zone, CancellationToken cancellation)
    {
        DateTimeOffset now = _time.GetUtcNow();
        (string value, bool isRule) = PosixZone.For(zone, now);
        try
        {
            await client.SetSystemDateAndTimeAsync(WholeSecond(_time.GetUtcNow()), value, isRule && zone.IsDaylightSavingTime(now), cancellation).ConfigureAwait(false);
            return isRule ? ZonePosixRule : ZoneFixedOffset;
        }
        catch (OnvifException error) when (isRule && value.Contains(',', StringComparison.Ordinal) && IsRefusal(error) && !error.IsLoginRefused)
        {
            string fixedOffset = PosixZone.FixedOffset(zone.GetUtcOffset(now));
            await TrySetAsync(() => client.SetSystemDateAndTimeAsync(WholeSecond(_time.GetUtcNow()), fixedOffset, daylightSavings: false, cancellation), TimeOrZone).ConfigureAwait(false);
            return ZoneFixedOffset;
        }
        catch (OnvifException error) when (IsRefusal(error))
        {
            throw Refusal(error, TimeOrZone(error));
        }
    }

    /// <summary>Points the camera at the NTP server, then tells it to follow it, with the zone as above.</summary>
    private async Task<string> SetNtpAsync(OnvifClient client, string server, TimeZoneInfo zone, CancellationToken cancellation)
    {
        await TrySetAsync(() => client.SetNtpAsync(server, cancellation), _ => ClockProblems.NtpRefused).ConfigureAwait(false);
        DateTimeOffset now = _time.GetUtcNow();
        (string value, bool isRule) = PosixZone.For(zone, now);
        try
        {
            await client.SetSystemDateAndTimeAsync(null, value, isRule && zone.IsDaylightSavingTime(now), cancellation).ConfigureAwait(false);
            return isRule ? ZonePosixRule : ZoneFixedOffset;
        }
        catch (OnvifException error) when (isRule && value.Contains(',', StringComparison.Ordinal) && IsRefusal(error) && !error.IsLoginRefused)
        {
            string fixedOffset = PosixZone.FixedOffset(zone.GetUtcOffset(now));
            await TrySetAsync(() => client.SetSystemDateAndTimeAsync(null, fixedOffset, daylightSavings: false, cancellation), _ => ClockProblems.ZoneRefused).ConfigureAwait(false);
            return ZoneFixedOffset;
        }
        catch (OnvifException error) when (IsRefusal(error))
        {
            throw Refusal(error, ClockProblems.ZoneRefused);
        }
    }

    private const string ZonePosixRule = "posix-rule";
    private const string ZoneFixedOffset = "fixed-offset";

    private static DateTimeOffset WholeSecond(DateTimeOffset moment) =>
        new(((moment.UtcTicks + (TimeSpan.TicksPerSecond / 2)) / TimeSpan.TicksPerSecond) * TimeSpan.TicksPerSecond, TimeSpan.Zero);

    /// <summary>The camera answered with a fault, or an HTTP error: it heard the request and said no. Not a camera that did not answer.</summary>
    private static bool IsRefusal(OnvifException error) => error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.LoginRejected;

    /// <summary>The sentence for a refused change of time or zone: the zone when the camera's fault names one, else the time.</summary>
    private static string TimeOrZone(OnvifException error) =>
        error.FaultCode is { } code && code.Contains("TimeZone", StringComparison.OrdinalIgnoreCase) ? ClockProblems.ZoneRefused : ClockProblems.TimeRefused;

    /// <summary>A refusal the box words, or the camera not answering (the exception goes on).</summary>
    private static ClockSetRefusedException Refusal(OnvifException error, string problem)
    {
        if (error.Failure == OnvifFailure.LoginRejected)
        {
            return new ClockSetRefusedException(ClockProblems.LoginRejected);
        }

        if (error.IsLoginRefused)
        {
            return new ClockSetRefusedException(ClockProblems.LoginNotAllowed);
        }

        return new ClockSetRefusedException(problem);
    }

    private static async Task TrySetAsync(Func<Task> set, Func<OnvifException, string> problem)
    {
        try
        {
            await set().ConfigureAwait(false);
        }
        catch (OnvifException error) when (IsRefusal(error))
        {
            throw Refusal(error, problem(error));
        }
    }

    /// <summary>A refused set, with the box's words for it. Not an <see cref="OnvifException"/>: a camera that did not answer is not a camera that refused.</summary>
    private sealed class ClockSetRefusedException(string problem) : Exception(problem)
    {
        public string Problem { get; } = problem;
    }

    /// <summary>What one look at a camera came to.</summary>
    private sealed record Result(ClockReading? Reading, bool Wrote, string? ZoneTakenAs, string? Problem, bool Refused)
    {
        /// <summary>The camera answered the first read, then went quiet once a write had gone out, as one that restarts on it.</summary>
        public bool QuietAfterWrite { get; init; }

        public static Result Unanswered { get; } = new(null, false, null, null, false);

        public static Result Read(ClockReading reading, bool wrote) => new(reading, wrote, null, null, false);
    }

    private void Apply(string cameraId, Entry entry, ClockSyncMode mode, TimeSpan offlineAfter, Result result, string? noServer, bool attempted)
    {
        if (Volatile.Read(ref _stopped))
        {
            // A look that finished after the watch stopped changes and says nothing.
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        ClockState was;
        ClockState state;
        TimeSpan? offset = null;
        bool stoppedNow = false;
        string? problem;
        lock (_gate)
        {
            was = entry.State;
            entry.Looked = true;
            bool keepsLast = result.Reading is null && !result.Wrote && was is ClockState.Drifting or ClockState.Refused;
            if (result.Reading is { } reading)
            {
                offset = ClockRules.Offset(reading.Clock.UtcTime, reading.SentAt, reading.ReceivedAt);
                entry.LastOffset = offset;
                entry.Offset = offset;
                entry.MeasuredAt = now;
            }
            else if (keepsLast)
            {
                // A camera that was drifting or refusing and now does not answer is not cleared by that: its alert stays until a reading
                // says otherwise, so it does not come and go with the camera's network.
            }
            else
            {
                entry.Offset = null;
                entry.MeasuredAt = null;
            }

            entry.Unanswered = result.Reading is null;
            if (result.Wrote)
            {
                entry.LastSetAt = now;
                entry.ZoneTakenAs = result.ZoneTakenAs;
                entry.SetRefused = false;
                entry.Problem = null;
            }
            else if (result.Refused)
            {
                entry.SetRefused = true;
                entry.Problem = result.Problem;
            }
            else if (mode == ClockSyncMode.Off || noServer is not null)
            {
                // Nothing is written in these, so an older refusal is not in force.
                entry.SetRefused = false;
                entry.Problem = null;
            }

            Settle(entry, offlineAfter, now);
            if (result.QuietAfterWrite)
            {
                entry.GoodWriteAt = null;
                stoppedNow = Strike(entry);
            }
            else if (result.Wrote)
            {
                // Not cleared yet: a camera that takes the time, reads back and then restarts is told by its offline start (OnEventAsync).
                entry.GoodWriteAt = now;
                entry.SetStopped = false;
            }

            if (entry.SetStopped)
            {
                // Only read from now on, and said as a refusal so that the status and its alert carry why.
                entry.SetRefused = true;
                entry.Problem = ClockProblems.SetRestartsCamera;
            }

            if (noServer is not null)
            {
                entry.Problem = noServer;
            }
            else if (entry.Problem == ClockProblems.NoNtpServer)
            {
                entry.Problem = null;
            }

            state = keepsLast
                ? was
                : result.Reading is null
                    ? ClockState.Unknown
                    : entry.SetRefused ? ClockState.Refused : ClockRules.Classify(offset!.Value);
            entry.State = state;
            problem = entry.Problem;

            // What is due next.
            if (result.Reading is null)
            {
                TimeSpan retry = RetryUnanswered + RetryJitter();
                entry.NextMeasure = now + retry;
                entry.NextSet = now + retry;
            }
            else
            {
                entry.NextMeasure = now + (mode == ClockSyncMode.Ntp && state == ClockState.Drifting && result.Wrote ? RetryCatchingUp : MeasureEvery + Jitter());
                if (attempted)
                {
                    entry.NextSet = now + SetEvery + Jitter();
                }
            }
        }

        if (stoppedNow)
        {
            ControlLog.CameraClockSetsStopped(_logger, cameraId, QuietSetsBeforeStop);
        }

        Note(cameraId, mode, was, state, offset, result, problem);
    }

    private void Note(string cameraId, ClockSyncMode mode, ClockState was, ClockState state, TimeSpan? offset, Result result, string? problem)
    {
        if (result.Wrote)
        {
            ControlLog.CameraClockSet(_logger, cameraId, mode, result.ZoneTakenAs ?? "-");
        }
        else if (offset is { } measured)
        {
            ControlLog.CameraClockMeasured(_logger, cameraId, measured.TotalSeconds);
        }

        if (state == was)
        {
            return;
        }

        switch (state)
        {
            case ClockState.Drifting:
                ControlLog.CameraClockDrifting(_logger, cameraId, offset?.TotalSeconds ?? 0, ClockRules.DriftLimit.TotalSeconds);
                break;
            case ClockState.Refused:
                ControlLog.CameraClockRefused(_logger, cameraId, Kind(problem));
                break;
            case ClockState.InSync when was is ClockState.Drifting or ClockState.Refused:
                ControlLog.CameraClockInSync(_logger, cameraId, ClockRules.DriftLimit.TotalSeconds);
                break;
        }
    }

    private static string Kind(string? problem) => problem switch
    {
        ClockProblems.LoginNotAllowed => "login not allowed",
        ClockProblems.LoginRejected => "login rejected",
        ClockProblems.TimeRefused => "time",
        ClockProblems.ZoneRefused => "time zone",
        ClockProblems.NtpRefused => "NTP server",
        ClockProblems.LoginClosed => "login closed",
        ClockProblems.SetRestartsCamera => "restarts when set",
        _ => "refused",
    };

    private static string Describe(Entry entry) => entry.State switch
    {
        ClockState.InSync => "in sync",
        ClockState.Drifting => "drifting",
        ClockState.Refused => "refused",
        ClockState.Unknown => "no answer",
        _ => "not managed",
    };

    private Entry EntryOf(string cameraId)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(cameraId, out Entry? entry))
            {
                DateTimeOffset now = _time.GetUtcNow();
                ClockSyncMode mode = _settings.Snapshot().Resolve(cameraId).Settings.ClockSync;
                entry = new Entry { NextMeasure = now, NextSet = now, State = mode == ClockSyncMode.Off ? ClockState.Unmanaged : ClockState.Unknown };
                _entries[cameraId] = entry;
            }

            return entry;
        }
    }

    /// <summary>How long the entry of a camera being adopted is kept before the camera is stored; an adoption that failed is forgotten after it.</summary>
    public static readonly TimeSpan AdoptionHold = TimeSpan.FromMinutes(5);

    private void Forget(IReadOnlyList<CameraRecord> cameras)
    {
        HashSet<string> ids = [.. cameras.Select(camera => camera.Id)];
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            foreach ((string id, Entry entry) in _entries.ToList())
            {
                if (ids.Contains(id))
                {
                    entry.AdoptingSince = null;
                }
                else if (entry.AdoptingSince is not { } since || now - since > AdoptionHold)
                {
                    _entries.Remove(id);
                }
            }
        }
    }

    private CameraClockStatus Report(CameraRecord camera, Entry entry)
    {
        ClockSyncMode mode = _settings.Snapshot().Resolve(camera.Id).Settings.ClockSync;
        lock (_gate)
        {
            if (camera.DeviceService is null)
            {
                return new CameraClockStatus(camera.Id, mode, ClockState.Unknown, null, null, null, null, ClockProblems.NoOnvif);
            }

            // Off has nothing to refuse, and a camera not yet looked at is unmanaged only in that mode: the status follows the setting at once.
            ClockState state = entry.State;
            if (mode == ClockSyncMode.Off)
            {
                state = entry.Looked
                    ? state == ClockState.Refused ? (entry.Offset is { } offset ? ClockRules.Classify(offset) : ClockState.Unknown) : state
                    : ClockState.Unmanaged;
            }
            else if (!entry.Looked)
            {
                state = ClockState.Unknown;
            }

            return new CameraClockStatus(camera.Id, mode, state, entry.Offset, entry.MeasuredAt, entry.ZoneTakenAs, entry.LastSetAt, (mode == ClockSyncMode.Off ? null : entry.Problem) ?? (entry.Unanswered && entry.Looked && state != ClockState.Unknown ? ClockProblems.NotAnswering : null));
        }
    }

    private sealed class Entry
    {
        /// <summary>One look at a camera at a time.</summary>
        public SemaphoreSlim Busy { get; } = new(1, 1);

        public string? Fingerprint { get; set; }

        /// <summary>True once the camera has been looked at since the box started.</summary>
        public bool Looked { get; set; }

        public ClockState State { get; set; }

        public TimeSpan? Offset { get; set; }

        public TimeSpan? LastOffset { get; set; }

        public DateTimeOffset? MeasuredAt { get; set; }

        public string? ZoneTakenAs { get; set; }

        public DateTimeOffset? LastSetAt { get; set; }

        public string? Problem { get; set; }

        public bool SetRefused { get; set; }

        /// <summary>Writes in a row after which the camera went quiet.</summary>
        public int QuietSets { get; set; }

        /// <summary>True when the camera went quiet after <see cref="QuietSetsBeforeStop"/> writes in a row: it is only read until Sync now or a change of the settings.</summary>
        public bool SetStopped { get; set; }

        /// <summary>When the last write that read back was made, while its window for an offline start is open; null otherwise.</summary>
        public DateTimeOffset? GoodWriteAt { get; set; }

        /// <summary>When the adoption first looked at the camera, until the camera is seen stored; null otherwise.</summary>
        public DateTimeOffset? AdoptingSince { get; set; }

        /// <summary>True when the last look got no answer, so what the status shows is the last reading.</summary>
        public bool Unanswered { get; set; }

        public DateTimeOffset NextMeasure { get; set; }

        public DateTimeOffset NextSet { get; set; }
    }
}
