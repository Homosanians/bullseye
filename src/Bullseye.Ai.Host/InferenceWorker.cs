using System.Collections.Concurrent;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Inference;
using Bullseye.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// D22: the one inference worker. Its own thread, never the thread pool's, takes the next camera's latest-frame slot in D11's
/// order (an alert-zone track first, then a confirmed track, then tier 0 alone; the older frame first within one), runs the
/// detector and hands the detections back to that camera. One worker, not two: <see cref="IDetector"/> serves one call at a time,
/// and Task 1's V8 gain on two threads needs a second session.
/// <para>
/// The detector lives on this thread alone (Task 9's review: its <c>Dispose</c> is not synchronised with <c>Detect</c>). It is
/// loaded when the first frame is due (D11: the first tier-0 trigger), unloaded after <see cref="IdleUnload"/> without a frame,
/// and switched here when <c>detection.model</c> changes (D2).
/// </para>
/// </summary>
public sealed class InferenceWorker : IDisposable
{
    private int _rechecks;
    private long _liveFrames;
    private long _liveWaitTicks;


    /// <summary>D11: a model idle this long is unloaded.</summary>
    public static readonly TimeSpan IdleUnload = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan FailureLogEvery = TimeSpan.FromMinutes(1);

    private readonly IDetectorFactory _factory;
    private readonly DetectorMetrics? _metrics;
    private readonly ComputingJobs? _jobs;
    private readonly Func<IThreadClock?>? _threadClock;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly List<Client> _clients = [];

    // The worker's thread: the slots with a share that had a frame waiting at the last pick.
    private readonly List<Client> _wanting = [];

    // The worker's thread: no alert zone's frame waited at the last pick, so the slots with a share were eligible for it.
    private bool _shareEligible;
    private readonly ConcurrentQueue<ModelRequest> _requests = new();

    // Clients' own detectors whose clients have gone: disposed on the worker's thread, between two inferences.
    private readonly ConcurrentQueue<IDetector> _retired = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly ITimer _idleTimer;
    private Thread? _thread;
    private bool _disposed;

    // Set once the thread has ended in Dispose: a slot removed after that releases its own detector itself.
    private bool _joined;

    // The worker thread's own state.
    private IDetector? _detector;
    private string _modelName = string.Empty;
    private string? _refusedName;
    private string _refusedReason = string.Empty;
    private long _refusedGeneration;
    private long _lastUse;
    private int _idleCheck;
    private long _loadMs;
    private long _failures;
    private long _lastFailureLog = long.MinValue;
    private long _lastStepFailureLog = long.MinValue;
    private WorkerStatus _status = WorkerStatus.Empty;
    private IThreadClock? _clock;
    private bool _clockAsked;

    /// <param name="jobs">The tier-2 jobs computing now, read as each live frame starts; none counted without it.</param>
    /// <param name="threadClock">Opens the clocks of the worker's thread, on that thread, once; null, or a null clock: its CPU and wait are not measured.</param>
    public InferenceWorker(IDetectorFactory factory, DetectorMetrics? metrics, TimeProvider time, ILogger logger, ComputingJobs? jobs = null, Func<IThreadClock?>? threadClock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _metrics = metrics;
        _time = time;
        _logger = logger;
        _jobs = jobs;
        _threadClock = threadClock;
        _idleTimer = time.CreateTimer(_ => IdleDue(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>What the worker has loaded, as last published by its thread.</summary>
    public WorkerStatus Status => Volatile.Read(ref _status);

    /// <summary>What its live frames took, for the AI load.</summary>
    public DetectorFrameStats Frames { get; } = new();

    /// <summary>Serves <paramref name="slot"/>; <paramref name="deliver"/> gets each frame taken from it with its detections, on the worker's thread.</summary>
    public void Add(LatestFrameSlot slot, Action<SlotFrame, IReadOnlyList<Detection>, DetectorIdentity, TimeSpan> deliver) =>
        Add(slot, deliver, dropped: null, measured: true);

    /// <summary>
    /// Serves <paramref name="slot"/> as the other overload does. <paramref name="dropped"/> gets the order of a frame the worker
    /// took but could not infer (no model, or the detector failed), once its buffer is back in the slot. With
    /// <paramref name="measured"/> false, the slot's inferences stay out of the camera's inference series, and its failures out
    /// of the camera's failure count and log (an analysis replay stores no metric, and its failure is reported by the replay).
    /// </summary>
    public void Add(LatestFrameSlot slot, Action<SlotFrame, IReadOnlyList<Detection>, DetectorIdentity, TimeSpan> deliver, Action<long>? dropped, bool measured) =>
        Add(slot, deliver, dropped, measured, detector: null);

    /// <summary>
    /// Serves <paramref name="slot"/> as the other overloads do, its frames run on <paramref name="detector"/> when one is given (an analysis
    /// replay on a model other than live's, from <see cref="LoadOwn"/>) and on live's model otherwise. The slot's frames keep their priority
    /// among every other slot's: one thread, one inference at a time, whichever model. The worker owns <paramref name="detector"/> from here
    /// on: it disposes it on its own thread once the slot is removed, or when it stops. Live's model, its idle timer and its status are
    /// never touched by such a slot.
    /// <para>
    /// <paramref name="share"/> (an analysis replay's, <c>analysis.replay_live_impact_percent</c>): the percent of the detector's time,
    /// while the slot has a frame waiting, that it gets even when live cameras always have a frame waiting too. Its frame goes before
    /// any frame below <see cref="DetectionPriority.AlertZoneTrack"/> while it has had less, and never before an alert zone's. 0: D11's
    /// order alone. <paramref name="passedOver"/> is told, on the worker's thread, each time its waiting frame was passed over for another.
    /// </para>
    /// </summary>
    public void Add(
        LatestFrameSlot slot, Action<SlotFrame, IReadOnlyList<Detection>, DetectorIdentity, TimeSpan> deliver, Action<long>? dropped, bool measured, IDetector? detector,
        int share = 0, Action? passedOver = null)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(deliver);
        ArgumentOutOfRangeException.ThrowIfNegative(share);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(share, 100);
        lock (_gate)
        {
            if (!_joined)
            {
                _clients.Add(new Client(slot, deliver, dropped, measured, detector, share, passedOver));
                return;
            }
        }

        // Stopped: nothing will run it.
        detector?.Dispose();
    }

    /// <summary>
    /// Loads <paramref name="name"/> on the caller's thread, apart from live's model, for a slot of its own (<see cref="Add(LatestFrameSlot, Action{SlotFrame, IReadOnlyList{Detection}, DetectorIdentity, TimeSpan}, Action{long}?, bool, IDetector?)"/>):
    /// live inference goes on meanwhile. Throws as <see cref="IDetectorFactory.Load"/> does when it cannot be loaded.
    /// </summary>
    public IDetector LoadOwn(string name, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Never Load: that one is the cameras', and sets live's refused devices, the load metrics and the loaded gauge.
        return _factory.Open(name, cancellation);
    }

    /// <summary>Stops serving <paramref name="slot"/>. A frame being inferred now may still be delivered once. Its own detector, if any, is released.</summary>
    public void Remove(LatestFrameSlot slot)
    {
        bool stopped;
        lock (_gate)
        {
            foreach (Client client in _clients.Where(c => ReferenceEquals(c.Slot, slot) && c.Own is not null))
            {
                _retired.Enqueue(client.Own!);
            }

            _clients.RemoveAll(c => ReferenceEquals(c.Slot, slot));
            stopped = _joined;
        }

        if (stopped)
        {
            // The thread has ended: nothing else can call these detectors now.
            Retire();
        }
        else
        {
            Wake();
        }
    }

    // The worker's thread (or after it ended): the own detectors of slots removed.
    private void Retire()
    {
        while (_retired.TryDequeue(out IDetector? detector))
        {
            detector.Dispose();
        }
    }

    /// <summary>A slot was filled, or a request queued.</summary>
    public void Wake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Stopped: an idle timer that fired during the stop has nothing to wake.
        }
    }

    /// <summary>
    /// Asks for <paramref name="name"/> as <c>detection.model</c>. Completes with null when it is in force (or will load at the next
    /// due frame), or with why it was refused; a refused name keeps the old model. Before a loaded model is switched,
    /// <paramref name="beforeSwitch"/> runs on the worker, between two inferences, so the cameras end their tracks with the old one.
    /// </summary>
    public Task<string?> UseModelAsync(string name, Action? beforeSwitch = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var request = new ModelRequest(name, beforeSwitch);
        _requests.Enqueue(request);
        Wake();
        return request.Done.Task;
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                return;
            }

            _thread = new Thread(Run) { IsBackground = true, Name = "inference" };
            _thread.Start();
        }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            thread = _thread;
        }

        _stop.Cancel();
        Wake();
        thread?.Join();

        // The thread has ended (or never ran): nothing else can call the detector now.
        _detector?.Dispose();
        _detector = null;
        lock (_gate)
        {
            _joined = true;
            foreach (Client client in _clients.Where(c => c.Own is not null))
            {
                _retired.Enqueue(client.Own!);
            }

            _clients.Clear();
        }

        Retire();
        _clock?.Dispose();
        while (_requests.TryDequeue(out ModelRequest? request))
        {
            request.Done.TrySetResult("The AI host is stopping.");
        }

        _idleTimer.Dispose();
        _wake.Dispose();
        _stop.Dispose();
    }

    /// <summary>Whether a second look at skipped frames is using the worker.</summary>
    public bool RecheckRunning => Volatile.Read(ref _rechecks) > 0;

    /// <summary>A second look starts.</summary>
    public void RecheckStarted() => Interlocked.Increment(ref _rechecks);

    /// <summary>A second look has ended.</summary>
    public void RecheckEnded() => Interlocked.Decrement(ref _rechecks);

    /// <summary>
    /// The live frames the worker took since it started, and the time they waited in their slots behind the second look, added up. A live frame's
    /// share is the second look's detector time while it waited (<see cref="Rechecks"/>), at most its own wait: a frame queued behind live frames
    /// that a second-look inference pushed back waited behind it too. What the second look's pace (<see cref="Tier2.BackgroundPace"/>) reads.
    /// </summary>
    public (long Frames, TimeSpan WaitedBehindRecheck) LiveWait => (Interlocked.Read(ref _liveFrames), TimeSpan.FromTicks(Interlocked.Read(ref _liveWaitTicks)));

    /// <summary>The second look's time in the detector, which live frames are stamped with as they go into their slots.</summary>
    public RecheckLedger Rechecks { get; } = new();

    /// <summary>A module's background tier-2 work computing, which live frames are stamped with as they go into their slots.</summary>
    public ModuleWorkLedger ModuleWork { get; } = new();

    /// <summary>
    /// Whether a live frame replaced in its slot at <paramref name="now"/> (Stopwatch ticks) is a skip the second look caused: the second look held the
    /// detector for at least half the frame's wait. (A replaced frame waited about one frame interval by construction, so "all but one interval" would
    /// count any overlap at all.) From any thread.
    /// </summary>
    public bool CausedByRecheck(SlotFrame replaced, long now)
    {
        ArgumentNullException.ThrowIfNull(replaced);
        if (replaced.OfferedAt == 0 || replaced.Recheck is not { } stamp)
        {
            return false;
        }

        long overlap = Rechecks.Overlap(replaced.OfferedAt, stamp, now);
        return overlap > 0 && overlap * 2 >= now - replaced.OfferedAt;
    }

    /// <summary>One turn of the worker: the model requests, the idle unload, then at most one frame. False when there was nothing to do.</summary>

    internal bool Step()
    {
        bool worked = false;
        while (_requests.TryDequeue(out ModelRequest? request))
        {
            try
            {
                Handle(request);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Whatever broke, the caller gets an answer: the switch failed.
                request.Done.TrySetResult($"The switch to {request.Name} failed on {error.GetType().Name}: {error.Message}");
                StepFailed(error);
            }

            worked = true;
        }

        if (!_retired.IsEmpty)
        {
            Retire();
            worked = true;
        }

        CheckIdle();
        Client? next = Next();
        if (next is null)
        {
            return worked;
        }

        // A slot with a detector of its own never loads live's model.
        if (next.Own is null && _detector is null && _modelName.Length > 0 && _modelName != StandingRefusal)
        {
            Load();
        }

        SlotFrame? frame = next.Slot.Take();
        if (frame is null)
        {
            return true;
        }

        if ((next.Own ?? _detector) is not { } detector)
        {
            // No model to run: the frame is dropped, as one the worker could not reach.
            Drop(next, frame);
            return true;
        }

        long taken = System.Diagnostics.Stopwatch.GetTimestamp();

        // Read outside the detector's own time, which stays what it always was.
        int computingJobs = next.Measured ? _jobs?.Now ?? 0 : 0;
        ThreadClockReading clockBefore = next.Measured ? ReadClock() : default;
        long started = _time.GetTimestamp();
        bool recheck = frame.Priority == DetectionPriority.Recheck;
        if (recheck)
        {
            Rechecks.Began(taken);
        }

        IReadOnlyList<Detection> detections;
        try
        {
            detections = detector.Detect(frame.Frame, CameraPipeline.DetectorFloor);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Drop(next, frame);

            // A replay's failure is its own (it ends unavailable): never in the camera's live count or log.
            if (next.Measured)
            {
                Failed(next.Slot.CameraId, error);
            }

            return true;
        }
        finally
        {
            if (recheck)
            {
                Rechecks.Ended(System.Diagnostics.Stopwatch.GetTimestamp());
            }
        }

        TimeSpan elapsed = _time.GetElapsedTime(started);
        Account(next, elapsed);
        if (next.Own is null)
        {
            _lastUse = _time.GetTimestamp();
        }

        NoteWait(next, frame, taken);
        if (next.Measured)
        {
            _metrics?.RecordInference(next.Slot.CameraId, elapsed);
            Frames.Record(elapsed, clockBefore, ReadClock(), computingJobs);
        }

        next.Deliver(frame, detections, new DetectorIdentity(detector.Model, detector.ModelVersion), elapsed);
        return true;
    }

    // The worker's thread: a live frame's wait behind the second look, at most its own wait (see LiveWait).
    private void NoteWait(Client client, SlotFrame frame, long taken)
    {
        if (frame.Priority == DetectionPriority.Recheck || !client.Measured || frame.OfferedAt == 0)
        {
            return;
        }

        long behind = frame.Recheck is { } stamp ? Math.Min(Math.Max(0, taken - frame.OfferedAt), Rechecks.Overlap(frame.OfferedAt, stamp, taken)) : 0;
        if (behind > 0)
        {
            Interlocked.Add(ref _liveWaitTicks, System.Diagnostics.Stopwatch.GetElapsedTime(0, behind).Ticks);
        }

        Interlocked.Increment(ref _liveFrames);
    }

    // The worker's thread: the clocks belong to the thread that opens them.
    private ThreadClockReading ReadClock()
    {
        if (!_clockAsked)
        {
            _clockAsked = true;
            _clock = _threadClock?.Invoke();
        }

        return _clock?.Read() ?? new ThreadClockReading(-1, -1);
    }

    private static void Drop(Client client, SlotFrame frame)
    {
        // The order is read before the buffer goes back: once back, the slot may fill it again.
        long order = frame.Order;
        client.Slot.Return(frame);
        client.Dropped?.Invoke(order);
    }

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            bool worked;
            try
            {
                worked = Step();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                StepFailed(error);
                worked = false;
            }

            if (!worked)
            {
                _wake.WaitOne();
            }
        }
    }

    // D11's order, with one exception: a slot with a share (an analysis replay, analysis.replay_live_impact_percent) that has had less
    // than its share of the detector's time while it wanted it goes first, unless a camera with a track in an alert zone waits. Without
    // it a replay on a box whose live cameras never leave the worker idle waits forever. The worker's thread.
    private Client? Next()
    {
        Client? best = null;
        (DetectionPriority Priority, long Order) bestKey = default;
        Client? owed = null;
        long owedOrder = 0;
        _wanting.Clear();
        lock (_gate)
        {
            foreach (Client client in _clients)
            {
                if (client.Slot.Waiting is not { } waiting)
                {
                    continue;
                }

                if (client.Share > 0)
                {
                    _wanting.Add(client);
                    if (client.Owed && (owed is null || waiting.Order < owedOrder))
                    {
                        owed = client;
                        owedOrder = waiting.Order;
                    }
                }

                if (best is null || waiting.Priority > bestKey.Priority || (waiting.Priority == bestKey.Priority && waiting.Order < bestKey.Order))
                {
                    best = client;
                    bestKey = waiting;
                }
            }
        }

        // An alert zone's frame waits: a share has no say, and the time is on no one's books.
        _shareEligible = best is not null && bestKey.Priority < DetectionPriority.AlertZoneTrack;
        if (owed is not null && _shareEligible)
        {
            best = owed;
        }

        foreach (Client client in _wanting)
        {
            if (!ReferenceEquals(client, best))
            {
                client.PassedOver?.Invoke();
            }
        }

        return best;
    }

    // The worker's thread: the time of the frame just run, on the books of every slot with a share that was eligible for it: its frame
    // waited and no alert zone's did. Time under an alert burst is no debt, and an idle detector's is no credit beyond one inference.
    private void Account(Client ran, TimeSpan elapsed)
    {
        if (!_shareEligible)
        {
            return;
        }

        foreach (Client client in _wanting)
        {
            client.Settle(elapsed.Ticks, ReferenceEquals(client, ran));
        }
    }

    /// <summary>The refused name while it stands: until another name is asked for, or the registry is read again (a model sent or taken away).</summary>
    private string? StandingRefusal => _refusedGeneration == _factory.Generation ? _refusedName : null;

    private void Handle(ModelRequest request)
    {
        if (request.Name == _modelName && _refusedName != request.Name)
        {
            request.Done.TrySetResult(null);
            return;
        }

        // Refused while another model runs: not tried again (it would end every live track) until another name is asked for, or the
        // registry is read again: its file may have come since.
        if (request.Name == StandingRefusal && _detector is not null)
        {
            request.Done.TrySetResult(_refusedReason);
            return;
        }

        if (!_factory.Known.Any(entry => entry.Name == request.Name))
        {
            string reason = $"No model entry is named {request.Name}.";
            AiLog.ModelRefused(_logger, request.Name, reason);
            request.Done.TrySetResult(reason);
            return;
        }

        if (_detector is null)
        {
            // Nothing loaded: the new name loads at the next due frame.
            _modelName = request.Name;
            _refusedName = null;
            Publish();
            request.Done.TrySetResult(null);
            return;
        }

        string old = _modelName;
        request.BeforeSwitch?.Invoke();
        Unload();
        _modelName = request.Name;
        _refusedName = null;
        Load();
        if (_detector is not null)
        {
            AiLog.ModelSwitched(_logger, old, request.Name);
            request.Done.TrySetResult(null);
            return;
        }

        // Refused: the old model again, and the new name reported.
        string refusal = _refusedReason;
        long generation = _refusedGeneration;
        _modelName = old;
        _refusedName = null;
        Load();
        _refusedName = request.Name;
        _refusedReason = refusal;
        _refusedGeneration = generation;
        Publish();
        request.Done.TrySetResult(refusal);
    }

    private void Load()
    {
        long started = _time.GetTimestamp();
        try
        {
            _detector = _factory.Load(_modelName, _stop.Token);
            _loadMs = (long)_time.GetElapsedTime(started).TotalMilliseconds;
            _lastUse = _time.GetTimestamp();
            _refusedName = null;
            _refusedReason = string.Empty;
            _idleTimer.Change(IdleUnload, Timeout.InfiniteTimeSpan);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _detector = null;
            _refusedName = _modelName;
            _refusedReason = error.Message;
            _refusedGeneration = _factory.Generation;
        }

        Publish();
    }

    // The idle timer: armed once per load, and again for what is left when it finds the model in use since.
    private void IdleDue()
    {
        Interlocked.Exchange(ref _idleCheck, 1);
        Wake();
    }

    private void CheckIdle()
    {
        if (Interlocked.Exchange(ref _idleCheck, 0) == 0 || _detector is null)
        {
            return;
        }

        TimeSpan idle = _time.GetElapsedTime(_lastUse);
        if (idle >= IdleUnload)
        {
            AiLog.ModelIdleUnloaded(_logger, _modelName, (long)IdleUnload.TotalMinutes);
            Unload();
            Publish();
        }
        else
        {
            _idleTimer.Change(IdleUnload - idle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Unload()
    {
        _detector?.Dispose();
        _detector = null;
        _idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void StepFailed(Exception error)
    {
        long now = _time.GetTimestamp();
        if (_lastStepFailureLog == long.MinValue || _time.GetElapsedTime(_lastStepFailureLog, now) >= FailureLogEvery)
        {
            _lastStepFailureLog = now;
            AiLog.WorkerStepFailed(_logger, error.GetType().Name, error.Message);
        }
    }

    private void Failed(string camera, Exception error)
    {
        _failures++;
        long now = _time.GetTimestamp();
        if (_lastFailureLog == long.MinValue || _time.GetElapsedTime(_lastFailureLog, now) >= FailureLogEvery)
        {
            _lastFailureLog = now;
            AiLog.InferenceFailed(_logger, camera, _failures, error.GetType().Name, error.Message);
        }
    }

    private void Publish()
    {
        IDetector? detector = _detector;
        Volatile.Write(ref _status, new WorkerStatus(
            _modelName,
            detector?.ModelVersion ?? string.Empty,
            detector?.Device ?? string.Empty,
            detector is not null,
            _loadMs,
            _refusedName ?? string.Empty,
            _refusedReason));
    }

    private sealed record Client(
        LatestFrameSlot Slot,
        Action<SlotFrame, IReadOnlyList<Detection>, DetectorIdentity, TimeSpan> Deliver,
        Action<long>? Dropped,
        bool Measured,
        IDetector? Own = null,
        int Share = 0,
        Action? PassedOver = null)
    {
        /// <summary>
        /// The worker's thread: what it had of the detector against its share, in percent-ticks: up by 100 for each tick of its own frames,
        /// down by <see cref="Share"/> for each tick of every frame run while it was eligible (a frame of its waiting, none of an alert
        /// zone's). Kept within one of its own inferences either way (<see cref="Settle"/>), so neither a burst of alerts nor an idle
        /// detector it had to itself carries over.
        /// </summary>
        public long Balance { get; set; }

        /// <summary>The worker's thread: how long its last inference took; before its first, the last frame's run while it waited.</summary>
        public long OneInference { get; set; }

        /// <summary>At or under its share of the detector's time while eligible: its frame goes before a frame below an alert zone's.</summary>
        public bool Owed => Share > 0 && Balance <= 0;

        /// <summary>The worker's thread: one frame of <paramref name="ticks"/> run while it was eligible, its own or another's.</summary>
        public void Settle(long ticks, bool own)
        {
            if (own || OneInference == 0)
            {
                OneInference = ticks;
            }

            long bound = 100 * OneInference;
            Balance = Math.Clamp(Balance + ((own ? 100 : 0) * ticks) - (Share * ticks), -bound, bound);
        }
    }

    private sealed class ModelRequest(string name, Action? beforeSwitch)
    {
        public string Name { get; } = name;

        public Action? BeforeSwitch { get; } = beforeSwitch;

        public TaskCompletionSource<string?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>The worker's model as its thread last published it.</summary>
/// <param name="Model">The name in force (detection.model), loaded or not.</param>
/// <param name="Refused">A name that could not be loaded, kept until another name is asked for; empty for none.</param>
public sealed record WorkerStatus(string Model, string ModelVersion, string Device, bool Loaded, long LoadMs, string Refused, string RefusedReason)
{
    public static WorkerStatus Empty { get; } = new(string.Empty, string.Empty, string.Empty, false, 0, string.Empty, string.Empty);
}
