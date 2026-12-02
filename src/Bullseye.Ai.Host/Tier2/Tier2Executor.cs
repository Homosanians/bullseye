using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Contracts.Ai;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// Runs tier-2 jobs (1f Task 7): reads the job's recorded stream (the main stream unless the control host sent it to the sub
/// stream, the main being gone for its moments) over the job's window from the media core, decodes it at full resolution, cuts out the search area around the track's box and hands it to the module's models. Never live.
/// <list type="bullet">
/// <item>One job at a time per module, or as many as <see cref="Capacity"/> and the module's family allow now, on one copy of its models; one
/// more is refused <c>busy</c> at once (the control host's queue holds the work, D5).</item>
/// <item>A job for a module that is not on for the camera in the applied configuration is refused <c>module_off</c>.</item>
/// <item>With moments, each is read from its GOP's keyframe up to it, and only that frame is run; without, the window is run every
/// <see cref="Tier2Limits.ScanStep"/>.</item>
/// <item>1g D17: the camera's privacy masks are filled black on every decoded frame before any family sees it; a track half or more
/// under them at every moment is answered <c>skipped_masked</c> without a read. A scene job (no object, 1g D7) runs one frame, whole.</item>
/// <item>Isolation (2026-11-08): every job has a time limit; a module whose models throw is reloaded and counted as
/// restarted; enough failures in a row cut it off for a while. Media and decoder trouble is the job's, not the module's.</item>
/// </list>
/// The process runs niced as a whole (the supervisor's <c>nice -n 10</c>), like the detector; each job's decoding and models run below it, on a
/// thread of the job's own (<see cref="JobThreads"/>: only the detector is real time).
/// </summary>
public sealed class Tier2Executor
{
    /// <summary>The media core's longest wait for fragments still being written.</summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    /// <summary>The most figures of its own a module sends with one job (its manifest declares at most as many).</summary>
    public const int MaxFigures = 8;

    /// <summary>How many units up to a moment are decoded whole (the rest for their references only), so that one which gives no frame leaves the one before it.</summary>
    private const int WholeAtMoment = 2;

    private readonly Tier2ModelPool _pool;
    private readonly IRecordedReader? _reader;
    private readonly Func<string, IDecoder>? _decoders;
    private readonly ICropEncoder? _jpeg;
    private readonly Func<AnalysisConfiguration?> _configuration;
    private readonly Tier2Limits _limits;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Tier2Metrics? _metrics;
    private int _offsetRunning;
    private int _recheckRunning;

    /// <param name="reader">The recorded reads; null when the AI host has no feed socket: every job is refused <c>unavailable</c>.</param>
    /// <param name="decoders">A decoder for <c>analysis.hw_decode</c>'s value; null without FFmpeg: every job is refused <c>unavailable</c>.</param>
    /// <param name="jpeg">The pictures' encoder; null to send enrichments without pictures.</param>
    /// <param name="configuration">The applied analysis configuration, read at every job.</param>
    public Tier2Executor(Tier2ModelPool pool, IRecordedReader? reader, Func<string, IDecoder>? decoders, ICropEncoder? jpeg,
        Func<AnalysisConfiguration?> configuration, Tier2Limits limits, TimeProvider time, ILogger logger, Tier2Metrics? metrics = null)
    {
        _pool = pool ?? throw new ArgumentNullException(nameof(pool));
        _reader = reader;
        _decoders = decoders;
        _jpeg = jpeg;
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _metrics = metrics;
    }

    public Tier2ModelPool Pool => _pool;

    /// <summary>Makes each job's own low-priority thread. Without it, a job's work runs on the thread pool.</summary>
    public Func<Tier2JobThread>? JobThreads { get; init; }

    /// <summary>How many jobs to take now, and whether the detector is busy. Without it, one job per module and no word of the detector.</summary>
    public Tier2Capacity? Capacity { get; init; }

    /// <summary>Runs the second looks at skipped frames (<c>detection.recheck_skipped</c>). Without it, each is refused <c>unavailable</c>.</summary>
    public RecheckRunner? Recheck { get; init; }

    /// <summary>Whether an analysis replay runs here: someone is waiting on it, and a second look gives way. Without it, none does.</summary>
    public Func<bool>? ReplayRunning { get; init; }

    /// <summary>Counts the jobs computing now, for the detector's figures. Without it, none is counted.</summary>
    public ComputingJobs? Computing { get; init; }

    /// <summary>
    /// The one background pace, here a start gate: a module's background job (catch-up, re-index: not alert or detection) waits
    /// for a turn before it takes its place, then runs to its end as any job. It also hears each live module job's latency. Without it, background
    /// jobs start at once.
    /// </summary>
    public BackgroundPacing? Pacing { get; init; }

    /// <summary>Where a module's background job marks the pieces it computes, so the live frames' skips they cause slow the pace. Without it, none is marked.</summary>
    public ModuleWorkLedger? ModuleWork { get; init; }

    /// <summary>
    /// The longest a background job waits at the start gate, holding nothing, before it answers it got no turn: half the job's bound, well inside the
    /// control host's call.
    /// </summary>
    private static TimeSpan StartWait(Tier2Limits limits) => (limits ?? throw new ArgumentNullException(nameof(limits))).JobBound / 2;

    /// <summary>Alert and detection work: live, never gated.</summary>
    private static bool IsLive(string klass) => klass is "alert" or "detection";

    /// <summary>Runs a job; the answer also says how much work the worker would take now, so the control host paces itself.</summary>
    public async Task<Tier2Reply> RunAsync(Tier2Job job, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(job);
        Tier2Reply reply = await RunJobAsync(job, cancellation).ConfigureAwait(false);
        if (Capacity is { } capacity && _pool.Family(job.Module) is not null)
        {
            int limit = _pool.LimitOf(job.Module);
            reply.ParallelJobs = capacity.ParallelJobs(limit, _pool.RunningOf(job.Module));
            reply.DetectorBusy = capacity.DetectorBusy;
        }

        return reply;
    }

    private async Task<Tier2Reply> RunJobAsync(Tier2Job job, CancellationToken cancellation)
    {
        if (job.JobId.Length == 0 || job.Module.Length == 0 || job.CameraId.Length == 0 || job.ToUnixMs <= job.FromUnixMs)
        {
            return Refuse(job, Tier2Reasons.Invalid);
        }

        if (job.Klass == RecheckRunner.Klass)
        {
            return job.Module == StreamOffsetJob.Module ? await RunRecheckAsync(job, cancellation).ConfigureAwait(false) : Refuse(job, Tier2Reasons.Invalid);
        }

        if (job.Module == StreamOffsetJob.Module || job.Klass == StreamOffsetJob.Klass)
        {
            return job.Module == StreamOffsetJob.Module && job.Klass == StreamOffsetJob.Klass
                ? await RunOffsetAsync(job, cancellation).ConfigureAwait(false)
                : Refuse(job, Tier2Reasons.Invalid);
        }

        if (_pool.Family(job.Module) is null)
        {
            return Refuse(job, Tier2Reasons.UnknownModule);
        }

        AnalysisConfiguration? configuration = _configuration();
        CameraAnalysis? camera = configuration?.Cameras.FirstOrDefault(c => c.CameraId == job.CameraId);
        if (camera is null || !camera.Modules.Contains(job.Module))
        {
            return Refuse(job, Tier2Reasons.ModuleOff);
        }

        if (_reader is null || _decoders is null)
        {
            return Refuse(job, Tier2Reasons.Unavailable);
        }

        IReadOnlyList<(float X, float Y)[]> masks = MaskFrame.Polygons(job.PrivacyMasks.Select(mask => (IReadOnlyList<float>)mask.Xy));
        if (UnderMasks(job, masks))
        {
            // 1g D17: nothing of the track would reach the models, so nothing is read and no model loads.
            _pool.SkippedMasked(job.Module);
            _metrics?.Job(job.Module, Tier2States.Done, 0, 0);
            return Answer(job, Tier2States.Done, Tier2Reasons.SkippedMasked);
        }

        // A background job starts only when the background pace gives it a turn (no hourly cap; background work runs whenever
        // the live cameras leave room). It waits holding nothing; then it runs to its end as before, its pace session open the whole time (PR 558
        // review), so the live frames it makes skip and the live jobs slowed beside it are heard. No turn within the wait: it says so, and is asked
        // again later.
        bool live = IsLive(job.Klass);
        BackgroundPacing.Session? pace = !live && Pacing is { } pacing ? pacing.Begin(BackgroundWork.Module) : null;
        bool handedOver = false;
        try
        {
            if (pace is not null && !await pace.NextTurnAsync(() => false, throughPause: true, StartWait(_limits), cancellation).ConfigureAwait(false))
            {
                Tier2Reply held = Answer(job, Tier2States.Refused, Tier2Reasons.Yielded);
                held.PacePaused = true;
                return held;
            }

            // A live job may go beside background work, and where there is no place for it the background work gives way at its next step.
            long asked = _time.GetTimestamp();
            bool beside = live && Pacing?.Busy == true;
            int allowed = (Capacity?.ParallelJobs(_pool.LimitOf(job.Module), _pool.RunningOf(job.Module)) ?? 1) + (Capacity is not null && live ? 1 : 0);
            (Tier2ModelPool.Lease? lease, string reason) = _pool.TryTake(job.Module, allowed, background: !live);
            if (lease is null && live && reason == Tier2Reasons.Busy)
            {
                lease = await _pool.TakeFromBackgroundAsync(job.Module, allowed, _limits.YieldWait, cancellation).ConfigureAwait(false);
            }

            if (lease is null)
            {
                return Refuse(job, reason);
            }

            handedOver = true;
            return await AnswerAsync(job, lease, configuration!, masks, asked, beside, pace, cancellation).ConfigureAwait(false);
        }
        finally
        {
            if (!handedOver)
            {
                pace?.Dispose();
            }
        }
    }

    /// <summary>The module job on its lease, to its answer; the lease is given back when its work really ends, which may be after the answer.</summary>
    /// <param name="asked">When a live job asked for its place: its latency, for the background pace, counts from here.</param>
    /// <param name="beside">A live job that asked while background work ran: its latency counts for the pace whenever it ends.</param>
    /// <param name="pace">A background job's pace session, from its gate: ended when its work really ends, with its lease.</param>
    private async Task<Tier2Reply> AnswerAsync(Tier2Job job, Tier2ModelPool.Lease lease, AnalysisConfiguration configuration, IReadOnlyList<(float X, float Y)[]> masks,
        long asked, bool beside, BackgroundPacing.Session? pace, CancellationToken cancellation)
    {
        long started = _time.GetTimestamp();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var run = new Run(this, job, lease, configuration.HwDecode, masks, pace);
        var settled = new Settled();
        Task<Outcome> work = Task.Run(
            async () =>
            {
                try
                {
                    Outcome done = await run.ExecuteAsync(stop.Token).ConfigureAwait(false);

                    // The breaker hears the outcome before the slot is free, unless the job's time ran out first.
                    if (settled.Finish())
                    {
                        Apply(lease, done);
                    }

                    return done;
                }
                finally
                {
                    // The slot is given back when the work really ends, which a stuck native call may delay past the job's answer.
                    lease.Dispose();
                    pace?.Dispose();
                    stop.Dispose();
                }
            },
            CancellationToken.None);

        Outcome outcome;
        try
        {
            outcome = await WaitForWorkAsync(work, run, cancellation).ConfigureAwait(false);
        }
        catch (ModelsStillLoadingException) when (settled.TimeOut())
        {
            // Answered inside the control host's call, which asks again; the load goes on, and the job's own work stops when it is done.
            await CancelQuietly(stop).ConfigureAwait(false);
            _ = StuckIfStillOutAsync(work, lease, _limits.LoadStuckAfter);
            outcome = new Outcome(Tier2States.Refused, Tier2Reasons.Unavailable, [], TimeSpan.Zero);
        }
        catch (ModelsStillLoadingException)
        {
            outcome = await work.ConfigureAwait(false);
        }
        catch (TimeoutException) when (settled.TimeOut())
        {
            await CancelQuietly(stop).ConfigureAwait(false);
            if (JobThreads is null)
            {
                lease.Stuck();
            }
            else
            {
                _ = StuckIfStillOutAsync(work, lease, _limits.SlowJobBound);
            }

            AiLog.Tier2JobFailed(_logger, job.JobId, job.Module, Tier2Reasons.Timeout, nameof(TimeoutException));
            (TimeSpan load, TimeSpan waited, int decoded, int ran, TimeSpan inModels) = run.Progress;
            AiLog.Tier2JobTimedOut(_logger, job.JobId, job.Module, load.TotalSeconds, waited.TotalSeconds, decoded, ran, inModels.TotalSeconds);
            outcome = new Outcome(Tier2States.Failed, Tier2Reasons.Timeout, [], TimeSpan.Zero);
        }
        catch (TimeoutException)
        {
            // The work finished as the time ran out: its own outcome stands, and where its time went is said all the same.
            (TimeSpan load, TimeSpan waited, int decoded, int ran, TimeSpan inModels) = run.Progress;
            AiLog.Tier2JobAtLimit(_logger, job.JobId, job.Module, load.TotalSeconds, waited.TotalSeconds, decoded, ran, inModels.TotalSeconds);
            outcome = await work.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await CancelQuietly(stop).ConfigureAwait(false);
            throw;
        }

        TimeSpan wall = _time.GetElapsedTime(started);
        lease.Spent(outcome.InModels, wall - outcome.InModels);
        lease.Finished(outcome.State, wall, outcome.InModels, run.Progress.Waited);
        Tier2Reply reply = Answer(job, outcome.State, outcome.Reason);
        if (IsLive(job.Klass))
        {
            // The live job's own latency, its wait for a place included and its models' load not: over its target, background work slows.
            Pacing?.LiveJobTook(_time.GetElapsedTime(asked) - run.Progress.Load, beside);
        }

        reply.Enrichments.AddRange(outcome.Enrichments);
        reply.IgnoredHits.AddRange(run.IgnoredHits());
        if (outcome.Reason != Tier2Reasons.Timeout)
        {
            // A job that ran out of time may still be inside its models: they are not asked for anything more.
            reply.Figures.AddRange(run.Figures());
        }
        reply.AcceleratorSeconds = outcome.InModels.TotalSeconds;
        reply.WallSeconds = wall.TotalSeconds;
        _metrics?.Job(job.Module, reply.State, reply.AcceleratorSeconds, reply.WallSeconds);
        return reply;
    }

    /// <summary>
    /// The job's work, within <see cref="Tier2Limits.JobBound"/>. Running below the detector, its clock starts once its models are loaded (a
    /// load waits its turn for the CPU and for another job's load), and it may take up to <see cref="Tier2Limits.SlowJobBound"/> as long as
    /// each bound saw it get further.
    /// </summary>
    private async Task<Outcome> WaitForWorkAsync(Task<Outcome> work, Run run, CancellationToken cancellation)
    {
        if (JobThreads is not null)
        {
            try
            {
                await run.Loaded.WaitAsync(_limits.LoadWait, _time, cancellation).ConfigureAwait(false);
            }
            catch (TimeoutException error)
            {
                throw new ModelsStillLoadingException(error);
            }
        }

        // The first bound measures from the end of the load, as the job itself recorded it: this watch resumes on the thread pool, and the job's
        // own thread may have got further before it did, which is progress within that bound all the same.
        long started = _time.GetTimestamp();
        var seen = JobThreads is not null ? run.ProgressAtLoad : run.Progress;
        while (true)
        {
            TimeSpan left = _limits.SlowJobBound - _time.GetElapsedTime(started);
            try
            {
                return await work.WaitAsync(left < _limits.JobBound && left > TimeSpan.Zero ? left : _limits.JobBound, _time, cancellation).ConfigureAwait(false);
            }
            catch (TimeoutException) when (JobThreads is not null && run.Progress != seen && _time.GetElapsedTime(started) < _limits.SlowJobBound)
            {
                seen = run.Progress;
            }
        }
    }

    /// <summary>
    /// A job that ran out of time was told to stop. Only one still out <paramref name="after"/> later is stuck in a native call and cuts its
    /// module off: a slow job below the detector never costs the module its live work.
    /// </summary>
    private async Task StuckIfStillOutAsync(Task<Outcome> work, Tier2ModelPool.Lease lease, TimeSpan after)
    {
        try
        {
            await work.WaitAsync(after, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lease.Stuck();
        }
#pragma warning disable CA1031 // The work ended, however: it is not stuck.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// A sentence as a vector (1g D11): refused <c>invalid</c> without text or model, <c>no_model</c> when no text model of that name
    /// runs here, and <c>module_off</c> while its module is on for no camera, before anything loads. Not a tier-2 job: no slot, no cap.
    /// </summary>
    public async Task<TextEmbedReply> EmbedTextAsync(TextEmbedRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text) || request.Model.Length == 0)
        {
            return new TextEmbedReply { Refused = Tier2Reasons.Invalid };
        }

        if (_pool.TextFamily(request.Model) is not { } family)
        {
            return new TextEmbedReply { Refused = Tier2Reasons.NoModel };
        }

        if (_configuration()?.Cameras.Any(camera => camera.Modules.Contains(family.ModuleId)) != true)
        {
            return new TextEmbedReply { Refused = Tier2Reasons.ModuleOff };
        }

        (TextVector? text, string reason) = await _pool.EmbedTextAsync(request.Model, request.Text, cancellation).ConfigureAwait(false);
        if (text is null)
        {
            return new TextEmbedReply { Refused = reason };
        }

        double length = Math.Sqrt(text.Vector.Sum(value => (double)value * value));
        if (!double.IsFinite(length) || length <= 0)
        {
            return new TextEmbedReply { Refused = Tier2Reasons.Unavailable };
        }

        var reply = new TextEmbedReply { Model = text.Model, ModelVersion = text.ModelVersion };
        reply.Vector.AddRange(text.Vector.Select(value => (float)(value / length)));
        return reply;
    }

    /// <summary>
    /// The faces in one uploaded picture (1h Q6), through the faces module's place in the pool and its loaded models. Refused <c>invalid</c>
    /// for a picture over the test size or rows that are not its size, <c>unknown_module</c>, and <c>module_off</c> while the module is on
    /// for no camera, all before anything loads; <c>busy</c> or <c>module_failed</c> as a job would be. Every face the detector finds counts,
    /// whatever its size (the least size is 0 and the middle tier off here), so one large face beside a small one is two faces; only with
    /// exactly one is it embedded and cut out. The picture is never enhanced or kept, and nothing about it is logged.
    /// </summary>
    public async Task<FacePhotoReply> ReadFacePhotoAsync(FacePhotoRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Module.Length == 0 || request.Width <= 0 || request.Height <= 0 || Math.Max(request.Width, request.Height) > ModelLimits.MaxTestSide
            || (long)request.Width * request.Height > ModelLimits.MaxTestPixels || request.Bgr.Length != (long)request.Width * request.Height * 3)
        {
            return new FacePhotoReply { Refused = Tier2Reasons.Invalid };
        }

        if (_pool.Family(request.Module) is null)
        {
            return new FacePhotoReply { Refused = Tier2Reasons.UnknownModule };
        }

        if (_configuration()?.Cameras.Any(camera => camera.Modules.Contains(request.Module)) != true)
        {
            return new FacePhotoReply { Refused = Tier2Reasons.ModuleOff };
        }

        (Tier2ModelPool.Lease? lease, string reason) = _pool.TryTake(request.Module);
        if (lease is null)
        {
            return new FacePhotoReply { Refused = reason };
        }

        using (lease)
        {
            try
            {
                FacePhotoReply reply = await Task.Run(() => ReadFacePhoto(lease, request, cancellation), cancellation).ConfigureAwait(false);
                lease.Succeeded();
                return reply;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AiLog.Tier2JobFailed(_logger, "photo", request.Module, Tier2Reasons.Model, error.GetType().Name);
                lease.Failed(restart: true);
                return new FacePhotoReply { Refused = Tier2Reasons.Unavailable };
            }
        }
    }

    private FacePhotoReply ReadFacePhoto(Tier2ModelPool.Lease lease, FacePhotoRequest request, CancellationToken cancellation)
    {
        ITier2Models models = lease.Models(cancellation);
        DateTimeOffset now = _time.GetUtcNow();
        var frame = new DecodedFrame(now, request.Width, request.Height, request.Bgr.Memory, new Domain.Frames.GreyPlane(1, 1, new byte[1]));
        float scale = Math.Min(1f, (float)lease.Family.InputSize / Math.Max(request.Width, request.Height));
        var photo = new Tier2Frame(frame, new CutOutArea(new PixelRect(0, 0, request.Width, request.Height), scale), now)
        {
            // Every face counts: none is dropped as small, and none is kept only to link a track.
            Settings = new Dictionary<string, string>(StringComparer.Ordinal) { [Domain.Faces.FaceModule.MinSizeSetting] = "0", [Domain.Faces.FaceModule.MiddleTierSetting] = "Off" },
            Scene = true,
        };
        long started = _time.GetTimestamp();
        IReadOnlyList<Tier2Finding> found = models.Run(photo, cancellation);
        // The detector's own canvas finds the face to cut and embed; a small face in the background is counted on a larger one, so a
        // photo of two people is never taken for one.
        int faces = found.Count;
        if (faces == 1 && models is Domain.Faces.IFacePhotoCount counter)
        {
            faces = Math.Max(faces, counter.CountFaces(photo, Domain.Faces.FaceModule.PhotoCountInput, cancellation));
        }

        var reply = new FacePhotoReply { Faces = faces };
        if (faces == 1 && models.Conclude(found, cancellation) is [{ Vector: { Length: > 0 } vector } face])
        {
            double length = Math.Sqrt(vector.Sum(value => (double)value * value));
            if (double.IsFinite(length) && length > 0)
            {
                reply.ValueJson = face.ValueJson;
                reply.Confidence = face.Confidence;
                reply.Model = models.Model;
                reply.ModelVersion = models.ModelVersion;
                reply.Vector.AddRange(vector.Select(value => (float)(value / length)));
                if (_jpeg?.Encode(frame, found[0].Crop) is { Length: > 0 } jpeg)
                {
                    reply.CropJpeg = Google.Protobuf.ByteString.CopyFrom(jpeg);
                }
            }
        }

        lease.ModelRan(_time.GetElapsedTime(started));
        return reply;
    }

    /// <summary>A scene job (1g D7): no object, so no track; one moment of the whole frame.</summary>
    internal static bool IsScene(Tier2Job job) => job.ObjectId.Length == 0;

    /// <summary>
    /// 1g D17: whether the job's track is at least <see cref="MaskFrame.SkipShare"/> under the masks at every moment it would run (its
    /// moments, or without them its path's records in the window). A job without masks or without a path is never skipped.
    /// </summary>
    private static bool UnderMasks(Tier2Job job, IReadOnlyList<(float X, float Y)[]> masks)
    {
        if (masks.Count == 0 || job.BoxPath.IsEmpty || IsScene(job))
        {
            return false;
        }

        IReadOnlyList<(int Ms, Box Box)> path = PathCodec.ReadBoxes(job.BoxPath.Span);
        if (path.Count == 0)
        {
            return false;
        }

        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(job.PathStartUnixMs);
        IReadOnlyList<Box> boxes = job.MomentsUnixMs.Count > 0
            ? [.. job.MomentsUnixMs.Select(moment => CutOut.At(path, start, DateTimeOffset.FromUnixTimeMilliseconds(moment))!.Value)]
            : [.. path.Where(record => start.ToUnixTimeMilliseconds() + record.Ms is var at && at >= job.FromUnixMs && at <= job.ToUnixMs).Select(record => record.Box)];
        return boxes.Count > 0 && boxes.All(box => MaskFrame.Covered(box, masks) >= MaskFrame.SkipShare);
    }

    /// <summary>
    /// The core's second look at skipped frames, with the camera's analysis the job brings: one at a time, beside the live cameras at the pace they leave
    /// room for (<see cref="BackgroundPacing"/>), beside live module jobs too, never while an analysis replay runs. It gives way at once when
    /// one comes, or when its pace pauses (<c>yielded</c>: asked again later, from where it got to, with its overlap).
    /// </summary>
    private async Task<Tier2Reply> RunRecheckAsync(Tier2Job job, CancellationToken cancellation)
    {
        if (job.ToUnixMs - job.FromUnixMs > (long)RecheckRunner.MaxWindow.TotalMilliseconds)
        {
            return Refuse(job, Tier2Reasons.Invalid);
        }

        if (job.RecheckCamera is null)
        {
            return Refuse(job, Tier2Reasons.Invalid);
        }

        if (Recheck is null)
        {
            return Refuse(job, Tier2Reasons.Unavailable);
        }

        // Neither a detector short of time nor a live module job is a reason: the pace (BackgroundPacing) slows the job for the live
        // frames and the live jobs' latency, and it stops, keeping what it saw, when the pace pauses. Only an analysis replay, which someone waits on, stops it.
        bool MustYield() => ReplayRunning?.Invoke() == true;
        if (MustYield())
        {
            return Busy(Refuse(job, Tier2Reasons.Yielded));
        }

        if (Interlocked.CompareExchange(ref _recheckRunning, 1, 0) != 0)
        {
            return Busy(Refuse(job, Tier2Reasons.Busy));
        }

        long started = _time.GetTimestamp();
        try
        {
            string hwDecode = _configuration()?.HwDecode is { Length: > 0 } applied ? applied : "auto";
            RecheckOutcome outcome = await Recheck.RunAsync(job, hwDecode, MustYield, _limits.SlowJobBound, _limits.JobBound, cancellation).ConfigureAwait(false);
            if (outcome.Reason == Tier2Reasons.Timeout)
            {
                AiLog.Tier2JobFailed(_logger, job.JobId, job.Module, Tier2Reasons.Timeout, nameof(TimeoutException));
            }

            Tier2Reply reply = Busy(Answer(job, outcome.State, outcome.Reason));
            reply.StreamRead = job.ReadStream == RecheckRunner.SubStream ? RecheckRunner.SubStream : "main";
            reply.Found.AddRange(outcome.Found);
            reply.ResumeFromUnixMs = outcome.ResumeFromUnixMs;
            reply.AcceleratorSeconds = outcome.InDetector.TotalSeconds;
            reply.WallSeconds = _time.GetElapsedTime(started).TotalSeconds;
            reply.PacedSeconds = outcome.Paced.TotalSeconds;
            reply.PacePaused = outcome.PacePaused;
            reply.RanOut = outcome.RanOut;
            reply.Model = outcome.RanOn?.Model ?? string.Empty;
            reply.ModelVersion = outcome.RanOn?.Version ?? string.Empty;
            _metrics?.Job(job.Module, reply.State, reply.AcceleratorSeconds, reply.WallSeconds);
            return reply;
        }
        finally
        {
            Volatile.Write(ref _recheckRunning, 0);
        }
    }

    private Tier2Reply Busy(Tier2Reply reply)
    {
        reply.DetectorBusy = Capacity?.DetectorBusy == true;
        return reply;
    }

    /// <summary>
    /// The core's offset job (1f Task 8): for a camera with some module on, one at a time, within the job's time limit. It takes no
    /// module slot and no models, and its failures are never a module's.
    /// </summary>
    private async Task<Tier2Reply> RunOffsetAsync(Tier2Job job, CancellationToken cancellation)
    {
        if (job.ToUnixMs - job.FromUnixMs > (long)StreamOffset.MaxWindow.TotalMilliseconds)
        {
            return Refuse(job, Tier2Reasons.Invalid);
        }

        AnalysisConfiguration? configuration = _configuration();
        CameraAnalysis? camera = configuration?.Cameras.FirstOrDefault(c => c.CameraId == job.CameraId);
        if (camera is null || camera.Modules.Count == 0)
        {
            return Refuse(job, Tier2Reasons.ModuleOff);
        }

        if (_reader is null || _decoders is null)
        {
            return Refuse(job, Tier2Reasons.Unavailable);
        }

        if (Interlocked.CompareExchange(ref _offsetRunning, 1, 0) != 0)
        {
            return Refuse(job, Tier2Reasons.Busy);
        }

        long started = _time.GetTimestamp();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        string hwDecode = configuration!.HwDecode;
        Task<(string State, string Reason, StreamOffsetReading? Reading)> work = Task.Run(
            async () =>
            {
                try
                {
                    return await MeasureOffsetAsync(job, hwDecode, stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    // The offset slot is given back when the work really ends, which a stuck native decode may delay past the answer.
                    stop.Dispose();
                    Volatile.Write(ref _offsetRunning, 0);
                }
            },
            CancellationToken.None);

        (string state, string reason, StreamOffsetReading? reading) outcome;
        try
        {
            outcome = await work.WaitAsync(_limits.JobBound, _time, cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await CancelQuietly(stop).ConfigureAwait(false);
            AiLog.Tier2JobFailed(_logger, job.JobId, job.Module, Tier2Reasons.Timeout, nameof(TimeoutException));
            outcome = (Tier2States.Failed, Tier2Reasons.Timeout, null);
        }
        catch (OperationCanceledException)
        {
            await CancelQuietly(stop).ConfigureAwait(false);
            throw;
        }

        (string state, string reason, StreamOffsetReading? reading) = outcome;
        Tier2Reply reply = Answer(job, state, reason);
        reply.StreamOffset = reading;
        reply.WallSeconds = _time.GetElapsedTime(started).TotalSeconds;
        _metrics?.Job(job.Module, reply.State, 0, reply.WallSeconds);
        return reply;
    }

    /// <summary>The offset job's work: every error is its answer, never the call's (a bug is <c>module_failed</c>, as on a module's job).</summary>
    private async Task<(string State, string Reason, StreamOffsetReading? Reading)> MeasureOffsetAsync(Tier2Job job, string hwDecode, CancellationToken cancellation)
    {
        string reason, kind;
        try
        {
            return await StreamOffsetJob.MeasureAsync(job, _reader!, _decoders!, hwDecode, _time, cancellation, Computing).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The time ran out or the caller went: the answer is given already.
            return (Tier2States.Failed, Tier2Reasons.Timeout, null);
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            (reason, kind) = (Tier2Reasons.Decoder, error.GetType().Name);
        }
        catch (Exception error) when (error is Grpc.Core.RpcException or IOException)
        {
            (reason, kind) = (Tier2Reasons.Read, error.GetType().Name);
        }
        catch (Exception error)
        {
            (reason, kind) = (Tier2Reasons.ModuleFailed, error.GetType().Name);
        }

        AiLog.Tier2JobFailed(_logger, job.JobId, job.Module, reason, kind);
        return (Tier2States.Failed, reason, null);
    }

    /// <summary>What a finished job tells the module's breaker: a fault of the module counts, footage or decoding trouble does not.</summary>
    private static void Apply(Tier2ModelPool.Lease lease, Outcome outcome)
    {
        if (outcome.ModuleFault)
        {
            lease.Failed(restart: outcome.Restart);
        }
        else if (outcome.State is Tier2States.Done or Tier2States.NoFootage)
        {
            lease.Succeeded();
        }
    }

    private static async Task CancelQuietly(CancellationTokenSource source)
    {
        try
        {
            await source.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The work ended and disposed it meanwhile.
        }
    }

    /// <summary>A reply to the job, naming the masks it was sent with (1g Task 11), whatever came of it.</summary>
    private static Tier2Reply Answer(Tier2Job job, string state, string reason) =>
        new() { JobId = job.JobId, State = state, Reason = reason, MaskRevision = job.MaskRevision, StreamRead = ReadsSub(job) ? "sub" : "main" };

    /// <summary>Whether the control host sent the job to the sub stream.</summary>
    private static bool ReadsSub(Tier2Job job) => job.ReadStream == "sub";

    private Tier2Reply Refuse(Tier2Job job, string reason)
    {
        _pool.Refused(job.Module);
        _metrics?.Job(job.Module, Tier2States.Refused, 0, 0);
        return Answer(job, Tier2States.Refused, reason);
    }

    /// <summary>Whichever comes first of the work's end and the job's time limit.</summary>
    private sealed class Settled
    {
        private int _state;

        public bool Finish() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;

        public bool TimeOut() => Interlocked.CompareExchange(ref _state, 2, 0) == 0;
    }

    private sealed record Outcome(string State, string Reason, IReadOnlyList<Enrichment> Enrichments, TimeSpan InModels, bool ModuleFault = false, bool Restart = false);

    /// <summary>One job's work, on a pool thread.</summary>
    private sealed class Run(Tier2Executor owner, Tier2Job job, Tier2ModelPool.Lease lease, string hwDecode, IReadOnlyList<(float X, float Y)[]> masks,
        BackgroundPacing.Session? pace)
    {
        private readonly List<Tier2Finding> _found = [];
        private readonly List<Enrichment> _enrichments = [];
        private readonly IReadOnlyDictionary<string, string> _settings = job.Settings.ToDictionary(StringComparer.Ordinal);
        private readonly IReadOnlyList<(int Ms, Box Box)> _path = job.BoxPath.IsEmpty ? [] : PathCodec.ReadBoxes(job.BoxPath.Span);
        private readonly DateTimeOffset _pathStart = DateTimeOffset.FromUnixTimeMilliseconds(job.PathStartUnixMs);
        private readonly TimeSpan _offset = TimeSpan.FromMilliseconds(job.SubToMainOffsetMs);
        private IDecoder? _decoder;
        private StreamFormat? _format;
        private ITier2Models? _models;
        private TimeSpan _inModels;
        private int _frames;
        private int _decoded;

        // The job's ignored regions in pixels, mapped once per frame size, and the ids of those a family dropped a finding on, in the order
        // first hit. The hits are read under the lock: a job that ran out of time may still be inside its models when it is answered.
        private (int Width, int Height, IReadOnlyList<Tier2Ignored> Regions) _ignored = (0, 0, []);
        private readonly List<string> _hits = [];
        private readonly HashSet<string> _hitIds = new(StringComparer.Ordinal);
        private readonly Lock _hitLock = new();
        private Action<string>? _onHit;

        /// <summary>The ids of the job's ignored regions a family dropped a finding on so far, each once, in the order first hit.</summary>
        public IReadOnlyList<string> IgnoredHits()
        {
            lock (_hitLock)
            {
                return [.. _hits];
            }
        }

        private void Hit(string id)
        {
            lock (_hitLock)
            {
                if (_hitIds.Add(id))
                {
                    _hits.Add(id);
                }
            }
        }

        /// <summary>The job's ignored regions in a frame's pixels; a region without a box or with no area is left out.</summary>
        private IReadOnlyList<Tier2Ignored> Ignored(int width, int height)
        {
            if (job.IgnoredRegions.Count == 0)
            {
                return [];
            }

            if (_ignored.Width != width || _ignored.Height != height)
            {
                List<Tier2Ignored> regions = [];
                foreach (IgnoredRegion region in job.IgnoredRegions)
                {
                    if (region.Box is not { } box)
                    {
                        continue;
                    }

                    PixelRect rect = Pixels(new Box(box.X1, box.Y1, box.X2, box.Y2), width, height);
                    if (rect.Width > 0 && rect.Height > 0)
                    {
                        regions.Add(new Tier2Ignored(region.Id, rect));
                    }
                }

                _ignored = (width, height, regions);
            }

            return _ignored.Regions;
        }
        private string _readReason = string.Empty;
        private Tier2JobThread? _thread;
        private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private long _loadTicks;
        private long _waitedTicks;
        private long _modelTicks;

        /// <summary>How far the work got, for the log when its time runs out; read from another thread, so each figure is read whole.</summary>
        public (TimeSpan Load, TimeSpan Waited, int Decoded, int Run, TimeSpan InModels) Progress =>
            (TimeSpan.FromTicks(Interlocked.Read(ref _loadTicks)), TimeSpan.FromTicks(Interlocked.Read(ref _waitedTicks)), Volatile.Read(ref _decoded),
                Volatile.Read(ref _frames), TimeSpan.FromTicks(Interlocked.Read(ref _modelTicks)));

        private static void AddTicks(ref long total, TimeSpan more) => Interlocked.Add(ref total, more.Ticks);

        /// <summary>
        /// The module's own figures after the job, at most <see cref="MaxFigures"/> (the wire's bound; the control host checks them
        /// against the manifest). A module whose figures throw, or that has no models, sends none.
        /// </summary>
        public IEnumerable<ModuleFigure> Figures()
        {
            IReadOnlyList<Tier2Figure> figures;
            try
            {
                figures = _models?.Figures ?? [];
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return [];
            }

            return [.. figures.Take(MaxFigures).Select(figure => new ModuleFigure { Id = figure.Id ?? string.Empty, Value = figure.Value })];
        }

        /// <summary>Done when the job's models are there, or it will not need them any more.</summary>
        public Task Loaded => _loaded.Task;

        /// <summary>How far the work had got when its models were loaded: set before <see cref="Loaded"/> completes, read after.</summary>
        public (TimeSpan Load, TimeSpan Waited, int Decoded, int Run, TimeSpan InModels) ProgressAtLoad { get; private set; }

        /// <summary>Between two steps: background work gives its place to a live job that waits for it.</summary>
        private void StopIfAsked()
        {
            if (lease.ShouldYield)
            {
                throw new YieldedException();
            }
        }

        /// <summary>A piece of the job's computing: on its own low-priority thread when it has one, else here.</summary>
        private Task ComputeAsync(Action piece, CancellationToken cancellation)
        {
            if (_thread is { } thread)
            {
                return thread.RunAsync(() => Counted(piece), cancellation);
            }

            Counted(piece);
            return Task.CompletedTask;
        }

        // Counted while it really computes: not while it waits for its thread or for footage.
        // Background work is also marked for the live frames' slots, so a skip it causes slows the background pace.
        private void Counted(Action piece)
        {
            owner.Computing?.Enter();
            ModuleWorkLedger? background = IsLive(job.Klass) ? null : owner.ModuleWork;
            long began = background?.Began() ?? 0;
            try
            {
                piece();
            }
            finally
            {
                background?.Ended(began);

                // The pace hears each window as the job computes, so what the job does to the live frames slows its next start.
                pace?.Tick();
                owner.Computing?.Exit();
            }
        }

        private void InModels(TimeSpan spent)
        {
            _inModels += spent;
            AddTicks(ref _modelTicks, spent);
        }

        public async Task<Outcome> ExecuteAsync(CancellationToken cancellation)
        {
            _thread = owner.JobThreads?.Invoke();
            try
            {
                try
                {
                    long loading = owner._time.GetTimestamp();
                    // Below the detector a load outlives the job that asked for it, for the next one to use.
                    CancellationToken forLoad = owner.JobThreads is null ? cancellation : CancellationToken.None;
                    await ComputeAsync(() => _models = lease.Models(forLoad), cancellation).ConfigureAwait(false);
                    AddTicks(ref _loadTicks, owner._time.GetElapsedTime(loading));
                    ProgressAtLoad = Progress;
                    _loaded.TrySetResult();
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // A loader's refusal says what to do (install the model, a hash that differs) in words that carry no finding.
                    if (error is DetectorLoadException refused)
                    {
                        AiLog.Tier2ModelsNotLoaded(owner._logger, job.JobId, job.Module, refused.Message);
                    }

                    AiLog.Tier2JobFailed(owner._logger, job.JobId, job.Module, Tier2Reasons.Model, error.GetType().Name);
                    return new Outcome(Tier2States.Failed, Tier2Reasons.Model, [], TimeSpan.Zero, ModuleFault: true);
                }

                if (job.MomentsUnixMs.Count == 0)
                {
                    await ScanAsync(DateTimeOffset.FromUnixTimeMilliseconds(job.FromUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(job.ToUnixMs), cancellation).ConfigureAwait(false);
                }
                else
                {
                    TimeSpan widen = TimeSpan.FromMilliseconds(Math.Max(0, job.WidenMs));
                    foreach (long moment in job.MomentsUnixMs.Distinct().Order())
                    {
                        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(moment);

                        // An unmeasured camera (Task 8): the moment is a short window, since the main stream's frame for it is not known.
                        // A scene (1g D7) is the whole picture at one moment, which the offset hardly moves: one frame, never a window.
                        await (widen > TimeSpan.Zero && !IsScene(job) ? ScanAsync(at - widen, at + widen, cancellation) : MomentAsync(at, cancellation)).ConfigureAwait(false);
                        if (_readReason is "busy" or "not_allowed")
                        {
                            break;
                        }
                    }
                }

                Outcome? finished = null;
                await ComputeAsync(() => finished = Finish(cancellation), cancellation).ConfigureAwait(false);
                return finished!;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // The job's time ran out or its caller went: the answer is given already.
                return new Outcome(Tier2States.Failed, Tier2Reasons.Timeout, [], _inModels);
            }
            catch (YieldedException)
            {
                return new Outcome(Tier2States.Refused, Tier2Reasons.Yielded, [], _inModels);
            }
            catch (ModelFault fault)
            {
                AiLog.Tier2JobFailed(owner._logger, job.JobId, job.Module, Tier2Reasons.Model, fault.InnerException?.GetType().Name ?? nameof(ModelFault));
                return new Outcome(Tier2States.Failed, Tier2Reasons.Model, [], _inModels, ModuleFault: true, Restart: true);
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException or ArgumentException)
            {
                AiLog.Tier2JobFailed(owner._logger, job.JobId, job.Module, Tier2Reasons.Decoder, error.GetType().Name);
                return new Outcome(Tier2States.Failed, Tier2Reasons.Decoder, [], _inModels);
            }
            catch (Exception error) when (error is Grpc.Core.RpcException or IOException)
            {
                AiLog.Tier2JobFailed(owner._logger, job.JobId, job.Module, Tier2Reasons.Read, error.GetType().Name);
                return new Outcome(Tier2States.Failed, Tier2Reasons.Read, [], _inModels);
            }
            catch (Exception error)
            {
                // Anything else (the pictures' encoder, a bug): the job fails and the module answers for it, never the call.
                AiLog.Tier2JobFailed(owner._logger, job.JobId, job.Module, Tier2Reasons.ModuleFailed, error.GetType().Name);
                return new Outcome(Tier2States.Failed, Tier2Reasons.ModuleFailed, [], _inModels, ModuleFault: true, Restart: true);
            }
            finally
            {
                _loaded.TrySetResult();
                _decoder?.Dispose();
                _thread?.Dispose();
            }
        }

        private Outcome Finish(CancellationToken cancellation)
        {
            switch (_readReason)
            {
                case "busy" when _frames == 0:
                    return new Outcome(Tier2States.Refused, Tier2Reasons.ReadBusy, [], _inModels);
                case "not_allowed" when _frames == 0:
                    return new Outcome(Tier2States.Refused, Tier2Reasons.ReadNotAllowed, [], _inModels);
            }

            return _frames == 0
                ? new Outcome(Tier2States.NoFootage, _readReason.Length > 0 ? _readReason : Tier2Reasons.Empty, [], _inModels)
                : new Outcome(Tier2States.Done, _readReason, Conclude(cancellation), _inModels);
        }

        /// <summary>The module's reduction of the job's findings (<see cref="ITier2Models.Conclude"/>), each with its finding's pictures and moment.</summary>
        private List<Enrichment> Conclude(CancellationToken cancellation)
        {
            if (_found.Count == 0)
            {
                return [];
            }

            IReadOnlyList<Tier2Conclusion> conclusions;
            long started = owner._time.GetTimestamp();
            try
            {
                conclusions = _models!.Conclude(_found, cancellation);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                throw new ModelFault(error);
            }
            finally
            {
                InModels(owner._time.GetElapsedTime(started));
            }

            var answer = new List<Enrichment>(conclusions.Count);
            foreach (Tier2Conclusion conclusion in conclusions)
            {
                if (conclusion.Finding < 0 || conclusion.Finding >= _enrichments.Count)
                {
                    throw new ModelFault(new InvalidOperationException("A conclusion names no finding of the job."));
                }

                Enrichment enrichment = _enrichments[conclusion.Finding].Clone();
                enrichment.ValueJson = conclusion.ValueJson;
                enrichment.Confidence = conclusion.Confidence;
                if (conclusion.Kind is { Length: > 0 } kind)
                {
                    enrichment.Kind = kind;
                }

                // 1g D3: a picture's vector goes out unit length, with the models that made it.
                if (conclusion.Vector is { Length: > 0 } vector)
                {
                    double length = Math.Sqrt(vector.Sum(value => (double)value * value));
                    if (!double.IsFinite(length) || length <= 0)
                    {
                        throw new ModelFault(new InvalidOperationException("A conclusion's vector has no length."));
                    }

                    enrichment.Vector.AddRange(vector.Select(value => (float)(value / length)));
                    enrichment.VectorModel = _models!.Model;
                    enrichment.VectorModelVersion = _models.ModelVersion;
                }

                answer.Add(enrichment);
            }

            return answer;
        }

        /// <summary>One moment: its GOP from the keyframe up to it is decoded, and the last frame, the moment's, is run.</summary>
        private async Task MomentAsync(DateTimeOffset moment, CancellationToken cancellation)
        {
            DateTimeOffset main = moment + _offset;
            var units = new List<(StreamFormat? Format, EncodedUnit Unit)>();
            await foreach (RecordedPart part in Read(main, main + TimeSpan.FromMilliseconds(1), cancellation).ConfigureAwait(false))
            {
                StreamFormat? format = part.Format;
                foreach (EncodedUnit unit in part.Units)
                {
                    units.Add((format, unit));
                    format = null;
                }
            }

            StopIfAsked();
            await ComputeAsync(() => DecodeMoment(units, cancellation), cancellation).ConfigureAwait(false);
        }

        /// <summary>
        /// The units before the last few are decoded for their references only, so a full-resolution frame is converted only near the moment.
        /// The last few are decoded whole and the latest frame out is run: the moment's own unit can give none (a unit that does not decode, or
        /// a picture the decoder still holds back for reordering).
        /// </summary>
        private void DecodeMoment(List<(StreamFormat? Format, EncodedUnit Unit)> units, CancellationToken cancellation)
        {
            DecodedFrame? last = null;
            for (int i = 0; i < units.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                (StreamFormat? format, EncodedUnit unit) = units[i];
                Open(format);
                _decoded++;
                if (i < units.Count - WholeAtMoment)
                {
                    _decoder?.DecodeReference(unit);
                }
                else
                {
                    last = _decoder?.Decode(unit) ?? last;
                }
            }

            if (last is not null)
            {
                // The frame's own time on the sub timeline: the box looked up matches its pixels, even when the moment's unit gave no frame.
                RunModels(last, last.At - _offset, cancellation);
            }
        }

        /// <summary>A window on the sub timeline (the job's, or a widened moment's), run every <see cref="Tier2Limits.ScanStep"/>.</summary>
        private async Task ScanAsync(DateTimeOffset subFrom, DateTimeOffset subTo, CancellationToken cancellation)
        {
            DateTimeOffset from = subFrom + _offset;
            DateTimeOffset to = subTo + _offset;
            DateTimeOffset? lastRun = null;
            await foreach (RecordedPart part in Read(from, to, cancellation).ConfigureAwait(false))
            {
                StopIfAsked();
                await ComputeAsync(() => lastRun = ScanPart(part, from, lastRun, cancellation), cancellation).ConfigureAwait(false);
            }
        }

        /// <summary>One part of a scan; returns the moment last run.</summary>
        private DateTimeOffset? ScanPart(RecordedPart part, DateTimeOffset from, DateTimeOffset? lastRun, CancellationToken cancellation)
        {
            Open(part.Format);
            foreach (EncodedUnit unit in part.Units)
            {
                cancellation.ThrowIfCancellationRequested();
                StopIfAsked();
                _decoded++;
                if (unit.At < from || (lastRun is { } before && unit.At - before < owner._limits.ScanStep))
                {
                    // Not one the scan runs: decoded for its references only, never converted.
                    _decoder?.DecodeReference(unit);
                    continue;
                }

                DecodedFrame? frame = _decoder?.Decode(unit);
                if (frame is null || frame.At < from || (lastRun is { } ran && frame.At - ran < owner._limits.ScanStep))
                {
                    continue;
                }

                lastRun = frame.At;
                RunModels(frame, frame.At - _offset, cancellation);
            }

            return lastRun;
        }

        private async IAsyncEnumerable<RecordedPart> Read(DateTimeOffset from, DateTimeOffset to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
        {
            TimeSpan ahead = to - owner._time.GetUtcNow();
            TimeSpan wait = ahead <= TimeSpan.Zero ? TimeSpan.Zero : ahead > MaxWait ? MaxWait : ahead;
            var window = new RecordedWindow(job.CameraId, from, to, wait, job.ReadGrant.Length > 0 ? job.ReadGrant : null, ReadsSub(job) ? RecordedRole.Sub : RecordedRole.Main);
            long asked = owner._time.GetTimestamp();
            await foreach (RecordedPart part in owner._reader!.ReadAsync(window, cancellation).ConfigureAwait(false))
            {
                // The time in the reader: waiting for the footage to be written, and reading it.
                AddTicks(ref _waitedTicks, owner._time.GetElapsedTime(asked));
                yield return part;
                asked = owner._time.GetTimestamp();
                if (part.End)
                {
                    // A later window's reason wins only over none, so a moment that is gone is not hidden by one that was read.
                    if (part.Reason.Length > 0 && (_readReason.Length == 0 || part.Reason is "busy" or "not_allowed"))
                    {
                        _readReason = part.Reason;
                    }

                    yield break;
                }
            }
        }

        private void Open(StreamFormat? format)
        {
            if (format is null || (_format is { } held && held.Codec == format.Codec && held.Width == format.Width && held.Height == format.Height
                && held.AnnexBParameterSets.Count == format.AnnexBParameterSets.Count
                && held.AnnexBParameterSets.Zip(format.AnnexBParameterSets).All(pair => pair.First.Span.SequenceEqual(pair.Second.Span))))
            {
                return;
            }

            _decoder ??= owner._decoders!(hwDecode);
            _decoder.Open(format, format.Width);
            _format = format;
        }

        private void RunModels(DecodedFrame frame, DateTimeOffset subMoment, CancellationToken cancellation)
        {
            _frames++;

            // 1g D17: what is under a privacy mask is black before any family, picture or vector sees the frame.
            MaskFrame.Apply(frame, masks, job.SubWidth, job.SubHeight);
            ITier2Family family = lease.Family;
            Box? tracked = CutOut.At(_path, _pathStart, subMoment);
            Box box = tracked ?? new Box(0f, 0f, 1f, 1f);
            Box mapped = CutOut.Map(box, job.SubWidth, job.SubHeight, frame.Width, frame.Height);
            PixelRect? target = tracked is null ? null : Pixels(mapped, frame.Width, frame.Height);
            TimeSpan slack = TimeSpan.FromMilliseconds(Math.Max(Math.Max(0, job.WidenMs), owner._limits.ReachSlack.TotalMilliseconds));
            PixelRect? reach = CutOut.Reach(_path, _pathStart, subMoment, slack) is { } reached
                ? Pixels(CutOut.Map(reached, job.SubWidth, job.SubHeight, frame.Width, frame.Height), frame.Width, frame.Height)
                : null;
            CutOutArea area = IsScene(job)
                ? new CutOutArea(new PixelRect(0, 0, frame.Width, frame.Height), MathF.Min(1f, (float)family.InputSize / Math.Max(frame.Width, frame.Height)))
                : CutOut.Around(mapped, frame.Width, frame.Height, family.InputSize, family.MaxCutOutSide);
            IReadOnlyList<Tier2Finding> findings;
            long started = owner._time.GetTimestamp();
            try
            {
                IReadOnlyList<Tier2Ignored> ignored = Ignored(frame.Width, frame.Height);
                var input = new Tier2Frame(frame, area, subMoment)
                {
                    Settings = _settings,
                    Target = target,
                    Reach = reach,
                    Label = job.Label,
                    Scene = IsScene(job),
                    Measure = job.Klass == Tier2Frame.MeasureClass,
                    Ignored = ignored,
                    IgnoredHit = ignored.Count == 0 ? null : _onHit ??= Hit,
                };
                findings = _models!.Run(input, cancellation);
                lease.ModelRan(owner._time.GetElapsedTime(started));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                throw new ModelFault(error);
            }
            finally
            {
                InModels(owner._time.GetElapsedTime(started));
            }

            if (findings.Count == 0)
            {
                return;
            }

            byte[] context = owner._jpeg?.Encode(frame, area.Source) ?? [];
            foreach (Tier2Finding finding in findings)
            {
                var enrichment = new Enrichment
                {
                    Kind = finding.Kind,
                    Model = _models.Model,
                    ModelVersion = _models.ModelVersion,
                    ValueJson = finding.ValueJson,
                    Confidence = finding.Confidence,
                    AtUnixMs = subMoment.ToUnixTimeMilliseconds(),
                    ContextJpeg = Google.Protobuf.ByteString.CopyFrom(context),
                };
                if (context.Length > 0)
                {
                    enrichment.ContextWindow.AddRange(Window(area.Source, frame.Width, frame.Height));
                }

                if (finding.Crop.Width > 0 && finding.Crop.Height > 0 && owner._jpeg is { } jpeg)
                {
                    enrichment.CropJpeg = Google.Protobuf.ByteString.CopyFrom(jpeg.Encode(frame, finding.Crop));
                    enrichment.CropWindow.AddRange(Window(finding.Crop, frame.Width, frame.Height));
                }

                _found.Add(finding);
                _enrichments.Add(enrichment);
            }
        }
    }

    /// <summary>
    /// A part of a frame in fractions of it, x, y, width and height: where a crop or a context picture was cut from, so the control host
    /// can lay the camera's privacy masks over that part.
    /// </summary>
    internal static float[] Window(PixelRect rect, int width, int height) =>
        width <= 0 || height <= 0 || FfmpegCropEncoder.CutRect(width, height, rect) is not { } cut
            ? []
            : [(float)cut.X / width, (float)cut.Y / height, (float)cut.Width / width, (float)cut.Height / height];

    /// <summary>A box in fractions of a frame as whole pixels of it.</summary>
    private static PixelRect Pixels(Box box, int width, int height)
    {
        int x1 = (int)MathF.Floor(box.X1 * width), y1 = (int)MathF.Floor(box.Y1 * height);
        int x2 = (int)MathF.Ceiling(box.X2 * width), y2 = (int)MathF.Ceiling(box.Y2 * height);
        return new PixelRect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }

    /// <summary>Background work stopped between two steps for a live job.</summary>
    private sealed class YieldedException : Exception;

    /// <summary>The job's models took longer to load than a job waits.</summary>
    private sealed class ModelsStillLoadingException(Exception inner) : Exception("The models are still loading.", inner);

    /// <summary>The module's models threw: the job fails and the module is restarted.</summary>
    private sealed class ModelFault(Exception inner) : Exception("The tier-2 models failed.", inner);
}
