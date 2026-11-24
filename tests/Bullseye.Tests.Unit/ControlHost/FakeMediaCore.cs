using System.Net.WebSockets;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A media core that remembers what it was told and answers what the test set. No process, no socket.
/// Like the real one (Task 19's model) it refuses a version lower than the one it runs, lists every
/// camera it was given with the version it runs, and answers with copies, so a test that changes
/// <see cref="Status"/> later does not change what a caller already holds.
/// </summary>
internal sealed class FakeMediaCore : IMediaCore
{
    private readonly Lock _gate = new();
    private readonly List<(Func<Wire.DesiredConfiguration, bool> Match, TaskCompletionSource<Wire.DesiredConfiguration> Done)> _waiters = [];
    private int _inFlight;

    public bool Down { get; set; }

    /// <summary>Every configuration applied, oldest first. Read it after the push it waits for.</summary>
    public List<Wire.DesiredConfiguration> Applied { get; } = [];

    public Wire.StatusReply Status { get; set; } = new();

    public HashSet<string> Previews { get; } = new(StringComparer.Ordinal);

    public Func<Wire.PreviewRequest, Wire.PreviewReply> Preview { get; set; } = static _ => new Wire.PreviewReply();

    public Func<Wire.CoverageRequest, Wire.CoverageReply> Coverage { get; set; } = static _ => new Wire.CoverageReply();

    public Func<Wire.SegmentsRequest, Wire.SegmentsReply> Segments { get; set; } = static _ => new Wire.SegmentsReply();

    public Func<Wire.NextFootageRequest, Wire.FootageReply> NextFootage { get; set; } = static _ => new Wire.FootageReply();

    public Func<Wire.PreviousFootageRequest, Wire.FootageReply> PreviousFootage { get; set; } = static _ => new Wire.FootageReply();

    public Func<Wire.ExtentRequest, Wire.ExtentReply> Extent { get; set; } = static _ => new Wire.ExtentReply();

    public Func<Wire.FootageDaysRequest, Wire.FootageDaysReply> FootageDays { get; set; } = static _ => new Wire.FootageDaysReply();

    public Func<string, string, string, WebSocket> Live { get; set; } = static (_, _, _) => throw new MediaUnavailableException();

    public Func<string, string, long, string?, HttpResponseMessage> Segment { get; set; } = static (_, _, _, _) => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);

    /// <summary>The answer to a still request: camera, stream, moment in Unix milliseconds, and whether only the place (HEAD) is asked.</summary>
    public Func<string, string, long, bool, HttpResponseMessage> Still { get; set; } = static (_, _, _, _) => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);

    /// <summary>Every still request made, oldest first: the moment and whether it was a HEAD.</summary>
    public List<(long AtMs, bool Head)> StillRequests { get; } = [];

    /// <summary>The keyframe answer for a camera, stream and moments; 404 unless a test sets one.</summary>
    public Func<string, string, IReadOnlyList<long>, HttpResponseMessage> Keyframes { get; set; } = static (_, _, _) => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);

    /// <summary>Every keyframe request: its stream and moments.</summary>
    public List<(string Stream, long[] Moments)> KeyframeRequests { get; } = [];

    /// <summary>The ticket of the last live or segment request, for tests that read it.</summary>
    public string? LastTicket { get; private set; }

    /// <summary>Cameras to refuse in every apply, with the reason.</summary>
    public Dictionary<string, string> Refuse { get; } = new(StringComparer.Ordinal);

    /// <summary>Set: an apply is refused whole (INVALID_ARGUMENT) with this reason.</summary>
    public string? RefuseWhole { get; set; }

    /// <summary>Set: the next apply finds that this newer version was applied meanwhile, and answers older version.</summary>
    public long? NewerArrives { get; set; }

    /// <summary>Set: the media core goes away as an apply reaches it; the apply and everything after it find it down.</summary>
    public bool DownAtApply { get; set; }

    /// <summary>Set: an apply that is applied answers with this outcome instead of applied (superseded, say).</summary>
    public Wire.ApplyOutcome? AnswerOutcome { get; set; }

    /// <summary>Set: the next apply answers older version with this as what runs, though it is not above what was sent.</summary>
    public long? OlderOnce { get; set; }

    /// <summary>Set: every apply finds a version one above it applied meanwhile, as when a second control plane pushes.</summary>
    public bool AlwaysNewer { get; set; }

    /// <summary>Set: an apply waits for it before it does anything.</summary>
    public TaskCompletionSource? HoldApply { get; set; }

    /// <summary>Set: a status call waits for it, or for the caller to give up.</summary>
    public TaskCompletionSource? HoldStatus { get; set; }

    /// <summary>Completes when an apply has begun (and waits at <see cref="HoldApply"/>, if set).</summary>
    public TaskCompletionSource ApplyBegun { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int StatusCalls { get; private set; }

    public int ApplyCalls { get; private set; }

    /// <summary>The most applies that were ever in flight at once.</summary>
    public int MostInFlight { get; private set; }

    /// <summary>Completes with the first configuration applied, from now or before, that matches.</summary>
    public Task<Wire.DesiredConfiguration> AppliedAsync(Func<Wire.DesiredConfiguration, bool> match)
    {
        lock (_gate)
        {
            if (Applied.FirstOrDefault(match) is { } already)
            {
                return Task.FromResult(already);
            }

            var done = new TaskCompletionSource<Wire.DesiredConfiguration>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((match, done));

            // A bound for a failing test only; a passing one never waits for it.
            return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    public async Task<Wire.StatusReply> GetStatusAsync(CancellationToken cancellation)
    {
        lock (_gate)
        {
            StatusCalls++;
        }

        if (HoldStatus is { } hold)
        {
            await hold.Task.WaitAsync(cancellation);
        }

        ThrowWhenDown();
        lock (_gate)
        {
            return Status.Clone();
        }
    }

    public async Task<Wire.ApplyReply> ApplyAsync(Wire.DesiredConfiguration desired, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(desired);
        lock (_gate)
        {
            // Every apply that reaches the media core, answered or not.
            ApplyCalls++;
        }

        if (DownAtApply)
        {
            Down = true;
        }

        ThrowWhenDown();

        // The caller may clear what it sent once this returns; the fake keeps its own copy.
        Wire.DesiredConfiguration copy = desired.Clone();
        lock (_gate)
        {
            _inFlight++;
            MostInFlight = Math.Max(MostInFlight, _inFlight);
        }

        try
        {
            ApplyBegun.TrySetResult();
            if (HoldApply is { } hold)
            {
                await hold.Task.WaitAsync(cancellation);
            }

            ThrowWhenDown();
            if (RefuseWhole is { } reason)
            {
                throw new MediaRefusedException(reason);
            }

            List<(Func<Wire.DesiredConfiguration, bool>, TaskCompletionSource<Wire.DesiredConfiguration>)> met;
            Wire.ApplyReply reply;
            lock (_gate)
            {
                if (OlderOnce is { } waiting)
                {
                    // A newer version waits its turn in the media core: what runs is this one, older than what was sent.
                    OlderOnce = null;
                    return new Wire.ApplyReply { AppliedVersion = waiting, Outcome = Wire.ApplyOutcome.OlderVersion };
                }

                if (AlwaysNewer)
                {
                    NewerArrives = Math.Max(copy.Version, Status.AppliedVersion) + 1;
                }

                if (NewerArrives is { } newer)
                {
                    NewerArrives = null;
                    Status.AppliedVersion = newer;
                }

                if (copy.Version < Status.AppliedVersion)
                {
                    return new Wire.ApplyReply { AppliedVersion = Status.AppliedVersion, Outcome = Wire.ApplyOutcome.OlderVersion };
                }

                Applied.Add(copy);
                Status.AppliedVersion = copy.Version;
                var before = Status.Cameras.ToDictionary(camera => camera.CameraId, StringComparer.Ordinal);
                Status.Cameras.Clear();
                reply = new Wire.ApplyReply { AppliedVersion = copy.Version, Outcome = AnswerOutcome ?? Wire.ApplyOutcome.Applied };
                foreach (Wire.CameraSettings camera in copy.Cameras)
                {
                    var state = new Wire.CameraState { CameraId = camera.Id };
                    if (Refuse.TryGetValue(camera.Id, out string? why))
                    {
                        reply.Refused.Add(new Wire.CameraRefusal { CameraId = camera.Id, Reason = why });
                        state.RefusedReason = why;
                        if (before.TryGetValue(camera.Id, out Wire.CameraState? earlier) && earlier.HasRunsVersion)
                        {
                            state.RunsVersion = earlier.RunsVersion;
                        }
                    }
                    else
                    {
                        state.RunsVersion = copy.Version;
                        reply.StreamsStarted += camera.Streams.Count;
                    }

                    Status.Cameras.Add(state);
                }

                // Kept as it runs: what ran stays, with the version it came from; what ran nothing stays absent.
                foreach (string kept in copy.KeptCameras)
                {
                    if (before.TryGetValue(kept, out Wire.CameraState? earlier) && earlier.HasRunsVersion)
                    {
                        Status.Cameras.Add(new Wire.CameraState { CameraId = kept, RunsVersion = earlier.RunsVersion, RefusedReason = "Kept as it ran: the control plane cannot open its login." });
                    }
                }

                met = [.. _waiters.Where(waiter => waiter.Match(copy))];
                _waiters.RemoveAll(waiter => met.Contains(waiter));
            }

            foreach ((_, TaskCompletionSource<Wire.DesiredConfiguration> done) in met)
            {
                done.TrySetResult(copy);
            }

            return reply;
        }
        finally
        {
            lock (_gate)
            {
                _inFlight--;
            }
        }
    }

    /// <summary>A new <see cref="ApplyBegun"/>, to wait for the next apply.</summary>
    /// <summary>Copies of every event footage set taken, oldest first. A set taken sets the status's digest, as the media core does.</summary>
    public List<Wire.EventFootage> FootageSent { get; } = [];

    /// <summary>Every event footage call that reached the media core, taken or refused.</summary>
    public int FootageCalls { get; private set; }

    /// <summary>Set: every event footage set is refused whole with this reason.</summary>
    public string? RefuseFootage { get; set; }

    public Task<Wire.EventFootageReply> SetEventFootageAsync(Wire.EventFootage footage, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(footage);
        lock (_gate)
        {
            FootageCalls++;
        }

        ThrowWhenDown();
        if (RefuseFootage is { } reason)
        {
            throw new MediaRefusedException(reason);
        }

        lock (_gate)
        {
            FootageSent.Add(footage.Clone());
            Status.EventFootageDigest = footage.Digest;
        }

        return Task.FromResult(new Wire.EventFootageReply());
    }

    /// <summary>The ids of every outage acknowledgement that reached the media core, in order.</summary>
    public List<string> OutagesAcknowledged { get; } = [];

    /// <summary>Thrown by every outage acknowledgement while set, as a failure other than the media core being away.</summary>
    public Exception? AcknowledgeFailure { get; set; }

    public Task<Wire.AcknowledgeOutagesReply> AcknowledgeOutagesAsync(Wire.AcknowledgeOutagesRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowWhenDown();
        if (AcknowledgeFailure is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            OutagesAcknowledged.AddRange(request.Ids);
            foreach (string id in request.Ids)
            {
                for (int i = Status.Outages.Count - 1; i >= 0; i--)
                {
                    if (Status.Outages[i].Id == id)
                    {
                        Status.Outages.RemoveAt(i);
                    }
                }
            }
        }

        return Task.FromResult(new Wire.AcknowledgeOutagesReply());
    }

    public void ExpectApply() => ApplyBegun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Wire.CoverageReply> GetCoverageAsync(Wire.CoverageRequest request, CancellationToken cancellation) => Task.FromResult(Up(() => Coverage(request)));

    public Task<Wire.SegmentsReply> ListSegmentsAsync(Wire.SegmentsRequest request, CancellationToken cancellation) => Task.FromResult(Up(() => Segments(request)));

    public Task<Wire.FootageReply> GetNextFootageAsync(Wire.NextFootageRequest request, CancellationToken cancellation) => Task.FromResult(Up(() => NextFootage(request)));

    public Task<Wire.FootageReply> GetPreviousFootageAsync(Wire.PreviousFootageRequest request, CancellationToken cancellation) => Task.FromResult(Up(() => PreviousFootage(request)));

    /// <summary>The answer to a deletion of a deleted camera's footage; deletes nothing unless a test sets one.</summary>
    public Func<Wire.DeleteCameraFootageRequest, Wire.DeleteCameraFootageReply> DeleteFootage { get; set; } = static _ => new Wire.DeleteCameraFootageReply();

    /// <summary>Every deletion of a deleted camera's footage asked for, in order (copies).</summary>
    public List<Wire.DeleteCameraFootageRequest> FootageDeletions { get; } = [];

    public Task<Wire.DeleteCameraFootageReply> DeleteCameraFootageAsync(Wire.DeleteCameraFootageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(Up(() =>
        {
            lock (_gate)
            {
                FootageDeletions.Add(request.Clone());
            }

            return DeleteFootage(request);
        }));
    }

    public Task<Wire.ExtentReply> GetExtentAsync(Wire.ExtentRequest request, CancellationToken cancellation) => Task.FromResult(Up(() => Extent(request)));

    public Task<Wire.FootageDaysReply> GetFootageDaysAsync(Wire.FootageDaysRequest request, CancellationToken cancellation) => Task.FromResult(Up(() => FootageDays(request)));

    /// <summary>What a backchannel probe answers, by address; an address not listed answers that the camera has none.</summary>
    public Dictionary<string, Wire.BackchannelProbeReply> Backchannels { get; } = [];

    /// <summary>The addresses probed for a backchannel, in order.</summary>
    public List<string> Probed { get; } = [];

    /// <summary>How many probes were asked for.</summary>
    public int ProbeCount
    {
        get
        {
            lock (_gate)
            {
                return Probed.Count;
            }
        }
    }

    /// <summary>The addresses whose probe never answers: it waits until it is cancelled, as a hung stream does.</summary>
    public HashSet<string> HungProbes { get; } = [];

    public async Task<Wire.BackchannelProbeReply> ProbeBackchannelAsync(Wire.BackchannelProbeRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool hung;
        lock (_gate)
        {
            Probed.Add(request.Address);
            hung = HungProbes.Contains(request.Address);
        }

        ThrowWhenDown();
        if (hung)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }

        return Backchannels.GetValueOrDefault(request.Address) ?? new Wire.BackchannelProbeReply { Answered = true };
    }

    public async Task<Wire.PreviewReply> StartPreviewAsync(Wire.PreviewRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        TaskCompletionSource begun;
        lock (_gate)
        {
            PreviewCalls++;
            PreviewRequests.Add(request.Clone());
            begun = PreviewBegun;
        }

        ThrowWhenDown();
        begun.TrySetResult();
        if (HoldPreview is { } hold)
        {
            try
            {
                await hold.Task.WaitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    PreviewsCancelled++;
                }

                throw;
            }
        }

        ThrowWhenDown();
        lock (_gate)
        {
            Previews.Add(request.PreviewId);
            return Preview(request);
        }
    }

    public Task StopPreviewAsync(string previewId, CancellationToken cancellation)
    {
        ThrowWhenDown();
        lock (_gate)
        {
            Previews.Remove(previewId);
            StoppedPreviews.Add(previewId);
        }

        return Task.CompletedTask;
    }

    /// <summary>Set: a preview waits for it, or for the caller to give up.</summary>
    public TaskCompletionSource? HoldPreview { get; set; }

    /// <summary>Completes when a preview has begun (and waits at <see cref="HoldPreview"/>, if set).</summary>
    public TaskCompletionSource PreviewBegun { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A new <see cref="PreviewBegun"/>, to wait for the next preview.</summary>
    public void ExpectPreview()
    {
        lock (_gate)
        {
            PreviewBegun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Every preview asked for, answered or not.</summary>
    public int PreviewCalls { get; private set; }

    /// <summary>Previews whose caller gave up while they waited at <see cref="HoldPreview"/>.</summary>
    public int PreviewsCancelled { get; private set; }

    /// <summary>Copies of every preview request, oldest first. They hold the login the test gave.</summary>
    public List<Wire.PreviewRequest> PreviewRequests { get; } = [];

    /// <summary>Every preview id the media core was told to stop, oldest first.</summary>
    public List<string> StoppedPreviews { get; } = [];

    /// <summary>How often the preview was told to stop; safe while stops still arrive.</summary>
    public int TimesStopped(string previewId)
    {
        lock (_gate)
        {
            return StoppedPreviews.Count(stopped => stopped == previewId);
        }
    }

    /// <summary>Whether the last live socket was opened with the camera asked for a keyframe.</summary>
    public bool LastKeyframeAsked { get; private set; }

    public Task<WebSocket> OpenLiveAsync(string camera, string stream, string ticket, bool keyframeAsked, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        LastKeyframeAsked = keyframeAsked;
        return Live(camera, stream, ticket);
    }));

    /// <summary>What a live audio socket opens: the camera, the stream, the codec, the start in Unix ms and the ticket. Refused as the media core is down unless set.</summary>
    public Func<string, string, string, decimal, string, WebSocket> LiveAudio { get; set; } = static (_, _, _, _, _) => throw new MediaUnavailableException();

    public Task<WebSocket> OpenLiveAudioAsync(string camera, string stream, string codec, decimal fromMs, string ticket, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        return LiveAudio(camera, stream, codec, fromMs, ticket);
    }));

    /// <summary>What a talk socket opens: the camera and the ticket. Refused as the media core is down unless set.</summary>
    public Func<string, string, WebSocket> Talk { get; set; } = static (_, _) => throw new MediaUnavailableException();

    public Task<WebSocket> OpenTalkAsync(string camera, string ticket, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        return Talk(camera, ticket);
    }));

    /// <summary>What a preview socket opens: the preview id, the stream and the ticket. Refused as the media core is down unless set.</summary>
    public Func<string, string, string, WebSocket> PreviewLive { get; set; } = static (_, _, _) => throw new MediaUnavailableException();

    public Task<WebSocket> OpenPreviewAsync(string previewId, string stream, string ticket, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        return PreviewLive(previewId, stream, ticket);
    }));

    public Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, CancellationToken cancellation) =>
        GetSegmentAsync(camera, stream, startMs, ticket, range, view: null, cancellation);

    /// <summary>The view the last segment request asked the media core for (null: the default).</summary>
    public RecordingView? LastSegmentView { get; private set; }

    public Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, RecordingView? view, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        LastSegmentView = view;
        return Segment(camera, stream, startMs, range);
    }));

    public Task<HttpResponseMessage> GetStillAsync(string camera, string stream, long atMs, string ticket, bool head, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        lock (_gate)
        {
            StillRequests.Add((atMs, head));
        }

        return Still(camera, stream, atMs, head);
    }));

    public Task<HttpResponseMessage> GetKeyframesAsync(string camera, string stream, IReadOnlyList<long> moments, string ticket, CancellationToken cancellation) => Task.FromResult(Up(() =>
    {
        LastTicket = ticket;
        lock (_gate)
        {
            KeyframeRequests.Add((stream, [.. moments]));
        }

        return Keyframes(camera, stream, moments);
    }));

    private T Up<T>(Func<T> answer)
    {
        ThrowWhenDown();
        return answer();
    }

    private void ThrowWhenDown()
    {
        if (Down)
        {
            throw new MediaUnavailableException();
        }
    }
}
