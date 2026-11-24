using System.Diagnostics.Metrics;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Replay;
using Bullseye.Ai.Inference;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// D3: the replay's frames go through the live worker at the lowest priority. The worker's thread is driven by hand
/// (<see cref="InferenceWorker.Step"/>), so the order it serves is the test's to see.
/// </summary>
public sealed class ReplaySlotTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeDetectorFactory _factory = new();
    private readonly Meter _meter = new("replay-slot-tests");
    private readonly InferenceWorker _worker;

    public ReplaySlotTests()
    {
        _worker = new InferenceWorker(_factory, new DetectorMetrics(_meter), TimeProvider.System, NullLogger.Instance);
    }

    public void Dispose()
    {
        _worker.Dispose();
        _meter.Dispose();
    }

    private static DecodedFrame Frame(double seconds)
    {
        byte[] bgr = new byte[64 * 36 * 3];
        byte[] grey = new byte[160 * 90];
        return new DecodedFrame(Start.AddSeconds(seconds), 64, 36, bgr, new GreyPlane(160, 90, grey));
    }

    private void RunWorker()
    {
        while (_worker.Step())
        {
        }
    }

    [Fact]
    public async Task A_replay_frame_waits_while_any_live_slot_has_a_frame()
    {
        _ = _worker.UseModelAsync("blob-a");
        var served = new List<string>();
        using var replay = new ReplaySlot("gate", _worker);

        // The replay's frame is the oldest of all: priority, not age, puts it last.
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), CancellationToken.None);
        long order = 1;
        foreach ((string camera, DetectionPriority priority) in (ReadOnlySpan<(string, DetectionPriority)>)
                 [("tier0", DetectionPriority.TierZero), ("confirmed", DetectionPriority.ConfirmedTrack), ("alert", DetectionPriority.AlertZoneTrack)])
        {
            var slot = new LatestFrameSlot(camera);
            _worker.Add(slot, (frame, _, _, _) =>
            {
                served.Add(slot.CameraId);
                Assert.False(detect.IsCompleted, $"the replay was served before {slot.CameraId}");
                slot.Return(frame);
            });
            slot.Offer(Frame(1), priority, ++order);
        }

        // One frame per step: the live ones first, each while the replay's still waits.
        _worker.Step();
        _worker.Step();
        _worker.Step();
        Assert.Equal(["alert", "confirmed", "tier0"], served);
        Assert.False(detect.IsCompleted);

        _worker.Step();
        (_, DetectorIdentity model) = await detect;
        Assert.Equal("blob-a", model.Model);
    }

    [Theory]
    [InlineData(DetectionPriority.TierZero, 10)]
    [InlineData(DetectionPriority.ConfirmedTrack, 10)]
    [InlineData(DetectionPriority.TierZero, 25)]
    public void A_replay_with_a_share_gets_it_while_live_cameras_keep_the_detector_busy(DetectionPriority live, int share)
    {
        (int replayed, int served, bool passedOver) = Saturate(live, share, steps: 200);

        // About its share of the detector's time (every inference takes as long here), and live keeps the rest.
        double got = replayed * 100.0 / 200;
        Assert.InRange(got, share - 2, share + 2);
        Assert.Equal(200 - replayed, served);
        Assert.True(passedOver);
    }

    [Fact]
    public void A_replay_never_goes_before_a_camera_with_a_track_in_an_alert_zone()
    {
        (int replayed, int served, _) = Saturate(DetectionPriority.AlertZoneTrack, share: 100, steps: 50);

        Assert.Equal(0, replayed);
        Assert.Equal(50, served);
    }

    [Fact]
    public void A_replay_without_a_share_waits_behind_live_as_before()
    {
        (int replayed, _, _) = Saturate(DetectionPriority.TierZero, share: 0, steps: 50);

        Assert.Equal(0, replayed);
    }

    [Fact]
    public void An_alert_burst_leaves_the_replay_no_debt_to_take_back_to_back_afterwards()
    {
        // Review of PR 449: counted from when the replay joined, a minute of alerts piled up six seconds of debt, which the replay then
        // took back to back ahead of every tier-0 and confirmed-track frame.
        using var rig = new ShareRig(share: 10, live: TimeSpan.FromMilliseconds(300), replay: TimeSpan.FromMilliseconds(100));
        rig.Live = DetectionPriority.AlertZoneTrack;
        rig.Run(200);
        Assert.Equal(0, rig.Replayed);

        rig.Live = DetectionPriority.TierZero;
        rig.Ran.Clear();
        rig.Run(200);

        Assert.True(rig.LongestReplayRun <= 2, $"the replay ran {rig.LongestReplayRun} frames back to back after the burst");
        Assert.InRange(rig.ReplayTimeShare, 8, 12);
    }

    [Theory]
    [InlineData(50, 400)]
    [InlineData(400, 50)]
    [InlineData(120, 120)]
    public void The_share_is_of_the_detectors_time_whatever_each_inference_takes(int liveMs, int replayMs)
    {
        using var rig = new ShareRig(share: 10, live: TimeSpan.FromMilliseconds(liveMs), replay: TimeSpan.FromMilliseconds(replayMs));
        rig.Live = DetectionPriority.TierZero;
        rig.Run(1000);

        Assert.InRange(rig.ReplayTimeShare, 8, 12);
        Assert.True(rig.LongestReplayRun <= 2, $"the replay ran {rig.LongestReplayRun} frames back to back");
    }

    [Fact]
    public void Time_the_replay_had_the_idle_detector_to_itself_is_no_credit_against_live()
    {
        // Review of PR 449: with the detector idle the replay banked credit, then waited minutes once live cameras were busy again.
        using var rig = new ShareRig(share: 10, live: TimeSpan.FromMilliseconds(300), replay: TimeSpan.FromMilliseconds(100));
        rig.Live = null;
        rig.Run(300);
        Assert.Equal(300, rig.Replayed);

        rig.Live = DetectionPriority.TierZero;
        rig.Ran.Clear();
        rig.Run(400);

        int firstReplay = rig.Ran.IndexOf("replay");
        Assert.InRange(firstReplay, 0, 5);
        Assert.InRange(rig.ReplayTimeShare, 8, 12);
    }

    /// <summary>
    /// A worker stepped by hand on a clock of the test's: a live camera whose slot is filled again as soon as its frame is taken (none while
    /// <see cref="Live"/> is null), and a replay on its own model asking for one frame after another. Live and replay inferences take the
    /// times given.
    /// </summary>
    private sealed class ShareRig : IDisposable
    {
        private readonly Bullseye.Tests.Unit.Media.ManualTimeProvider _time = new(Start);
        private readonly InferenceWorker _worker;
        private readonly LatestFrameSlot _camera = new("busy");
        private readonly ReplaySlot _replay;
        private readonly TimeSpan _liveTime;
        private readonly TimeSpan _replayTime;
        private long _order;
        private Task _detect;

        public ShareRig(int share, TimeSpan live, TimeSpan replay)
        {
            _liveTime = live;
            _replayTime = replay;
            var factory = new FakeDetectorFactory { OnDetect = () => _time.Advance(replay) };
            _worker = new InferenceWorker(factory, null, _time, NullLogger.Instance);
            IDetector own = _worker.LoadOwn("blob-b", CancellationToken.None);
            factory.OnDetect = () => _time.Advance(live);
            _ = _worker.UseModelAsync("blob-a");
            _worker.Add(_camera, (frame, _, _, _) =>
            {
                _camera.Return(frame);
                Ran.Add("live");
                Offer();
            });
            _replay = new ReplaySlot("gate", _worker, detector: own, share: share);
            _detect = _replay.DetectAsync(Frame(0), CancellationToken.None);
        }

        /// <summary>The live camera's priority; null: it has no frame.</summary>
        public DetectionPriority? Live
        {
            get;
            set
            {
                bool had = field is not null;
                field = value;
                if (!had)
                {
                    Offer();
                }
            }
        }

        public List<string> Ran { get; } = [];

        public int Replayed => Ran.Count(one => one == "replay");

        public int LongestReplayRun
        {
            get
            {
                int longest = 0, run = 0;
                foreach (string one in Ran)
                {
                    run = one == "replay" ? run + 1 : 0;
                    longest = Math.Max(longest, run);
                }

                return longest;
            }
        }

        /// <summary>The replay's percent of the detector's time over <see cref="Ran"/>.</summary>
        public double ReplayTimeShare
        {
            get
            {
                double replay = Replayed * _replayTime.TotalMilliseconds;
                return replay * 100 / (replay + ((Ran.Count - Replayed) * _liveTime.TotalMilliseconds));
            }
        }

        public void Run(int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                _worker.Step();
                if (_detect.IsCompleted)
                {
                    _detect.GetAwaiter().GetResult();
                    Ran.Add("replay");
                    _detect = _replay.DetectAsync(Frame(0), CancellationToken.None);
                }
            }
        }

        public void Dispose()
        {
            _replay.Dispose();
            _worker.Dispose();
        }

        private void Offer()
        {
            if (Live is { } priority && _camera.Waiting is null)
            {
                _camera.Offer(Frame(1), priority, ++_order);
            }
        }
    }

    // A live camera whose slot is filled again as soon as its frame is taken, and a replay asking for one frame after another, on a worker
    // whose every inference takes 100 ms of a clock of the test's. The worker is stepped by hand.
    private static (int Replayed, int Served, bool PassedOver) Saturate(DetectionPriority live, int share, int steps)
    {
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(Start);
        var factory = new FakeDetectorFactory { OnDetect = () => time.Advance(TimeSpan.FromMilliseconds(100)) };
        using var worker = new InferenceWorker(factory, null, time, NullLogger.Instance);
        _ = worker.UseModelAsync("blob-a");
        long order = 0;
        int served = 0;
        var camera = new LatestFrameSlot("busy");
        worker.Add(camera, (frame, _, _, _) =>
        {
            camera.Return(frame);
            served++;
            camera.Offer(Frame(1), live, ++order);
        });
        camera.Offer(Frame(1), live, ++order);
        bool passedOver = false;
        using var replay = new ReplaySlot("gate", worker, share: share, passedOver: () => passedOver = true);
        int replayed = 0;
        Task detect = replay.DetectAsync(Frame(0), CancellationToken.None);
        for (int i = 0; i < steps; i++)
        {
            worker.Step();

            // Its answer is set on the worker's thread, inside the step: the next frame is asked at once, as the decoding thread would.
            if (detect.IsCompleted)
            {
                detect.GetAwaiter().GetResult();
                replayed++;
                detect = replay.DetectAsync(Frame(0), CancellationToken.None);
            }
        }

        return (replayed, served, passedOver);
    }

    [Fact]
    public async Task A_replay_frame_is_taken_when_live_slots_are_empty()
    {
        _ = _worker.UseModelAsync("blob-a");
        var live = new LatestFrameSlot("gate");
        _worker.Add(live, (frame, _, _, _) => live.Return(frame));
        using var replay = new ReplaySlot("gate", _worker);

        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), CancellationToken.None);
        RunWorker();

        (IReadOnlyList<Detection> found, DetectorIdentity model) = await detect;
        Assert.NotNull(found);
        Assert.Equal(new DetectorIdentity("blob-a", "1"), model);
        Assert.Equal(1, Assert.Single(_factory.Built).Calls);
    }

    [Fact]
    public async Task A_replay_on_its_own_model_runs_beside_live_which_keeps_its_model_and_its_order()
    {
        _ = _worker.UseModelAsync("blob-a");
        var served = new List<string>();
        var liveModels = new List<string>();
        var live = new LatestFrameSlot("gate");
        _worker.Add(live, (frame, _, model, _) =>
        {
            served.Add("live");
            liveModels.Add(model.Model);
            live.Return(frame);
        });

        IDetector own = _worker.LoadOwn("blob-b", CancellationToken.None);
        using var replay = new ReplaySlot("gate", _worker, detector: own);
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), CancellationToken.None);
        live.Offer(Frame(1), DetectionPriority.TierZero, 1);

        // Still below every live camera: the live frame first, on the live model.
        _worker.Step();
        Assert.Equal(["live"], served);
        Assert.False(detect.IsCompleted);
        RunWorker();

        (_, DetectorIdentity model) = await detect;
        Assert.Equal(new DetectorIdentity("blob-b", "2"), model);
        Assert.Equal(["blob-a"], liveModels);
        Assert.Equal("blob-a", _worker.Status.Model);
        Assert.Equal(1, _factory.Built.Single(d => d.Model == "blob-a").Calls);
        Assert.Equal(1, _factory.Built.Single(d => d.Model == "blob-b").Calls);
    }

    [Fact]
    public async Task A_replays_own_model_is_released_on_the_workers_thread_once_the_replay_leaves()
    {
        _ = _worker.UseModelAsync("blob-a");
        IDetector own = _worker.LoadOwn("blob-b", CancellationToken.None);
        var replay = new ReplaySlot("gate", _worker, detector: own);
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), CancellationToken.None);
        RunWorker();
        await detect;
        FakeDetector built = _factory.Built.Single(d => d.Model == "blob-b");

        replay.Dispose();
        Assert.False(built.Disposed);
        RunWorker();

        Assert.True(built.Disposed);
        Assert.Equal(0, _factory.Built.Count(d => d.Model == "blob-a" && d.Disposed));
    }

    [Fact]
    public void A_replays_own_model_left_with_the_worker_is_released_when_the_worker_stops()
    {
        IDetector own = _worker.LoadOwn("blob-b", CancellationToken.None);
        _ = new ReplaySlot("gate", _worker, detector: own);

        _worker.Dispose();

        Assert.True(Assert.Single(_factory.Built).Disposed);
    }

    [Fact]
    public async Task A_replay_frame_is_never_shed()
    {
        _ = _worker.UseModelAsync("blob-a");
        using var replay = new ReplaySlot("gate", _worker);

        for (int i = 0; i < 100; i++)
        {
            Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(i), CancellationToken.None);
            RunWorker();
            await detect;
        }

        Assert.Equal(0, replay.Shed);
        Assert.Equal(100, Assert.Single(_factory.Built).Calls);
    }

    [Fact]
    public async Task A_cancelled_detect_returns_the_buffer()
    {
        _ = _worker.UseModelAsync("blob-a");
        RunWorker();
        using var replay = new ReplaySlot("gate", _worker);
        using var cancel = new CancellationTokenSource();

        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detect);

        // Nothing is left for the worker, and the next call reuses the one buffer: nothing replaced, nothing shed.
        Assert.False(_worker.Step());
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> next = replay.DetectAsync(Frame(1), CancellationToken.None);
        RunWorker();
        await next;
        Assert.Equal(0, replay.Shed);
        Assert.Equal(1, replay.Buffers);
        Assert.Equal(1, Assert.Single(_factory.Built).Calls);
    }

    [Fact]
    public async Task A_detect_cancelled_while_inferred_does_not_answer_the_next_call()
    {
        using var held = new ManualResetEventSlim(false);
        var factory = new FakeDetectorFactory { DetectGate = held };
        using var worker = new InferenceWorker(factory, null, TimeProvider.System, NullLogger.Instance);
        _ = worker.UseModelAsync("blob-a");
        using var replay = new ReplaySlot("gate", worker);
        using var cancel = new CancellationTokenSource();
        worker.Start();

        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> first = replay.DetectAsync(Frame(0), cancel.Token);
        RuntimeRig.Until(() => factory.Built.Count == 1 && !replay.Waiting, "the worker to take the first frame");
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // The first frame is empty; the second holds a walker the detector finds.
        DecodedFrame walker = new Bullseye.Tests.Unit.Ai.SceneRenderer().Frame(Start.AddSeconds(1), Bullseye.Tests.Unit.Ai.PipelineRig.Walker(0.3));
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> second = replay.DetectAsync(walker, CancellationToken.None);
        held.Set();
        (IReadOnlyList<Detection> found, _) = await second.WaitAsync(TimeSpan.FromSeconds(10));

        // Answered by its own inference, not by the cancelled frame's late delivery.
        Assert.NotEmpty(found);
    }

    [Fact]
    public async Task A_detect_with_no_model_fails_rather_than_waiting()
    {
        using var replay = new ReplaySlot("gate", _worker);

        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), CancellationToken.None);
        RunWorker();

        await Assert.ThrowsAsync<DetectorUnavailableException>(() => detect);
        Assert.Equal(0, replay.Shed);
    }

    [Fact]
    public async Task A_detector_failure_on_a_replay_frame_fails_the_call_and_is_not_the_cameras()
    {
        var logged = new List<string>();
        using var worker = new InferenceWorker(_factory, null, TimeProvider.System, new ListLogger(logged));
        _ = worker.UseModelAsync("blob-a");
        var live = new LatestFrameSlot("gate");
        worker.Add(live, (frame, _, _, _) => live.Return(frame));
        live.Offer(Frame(0), DetectionPriority.TierZero, 1);
        while (worker.Step())
        {
        }

        using var replay = new ReplaySlot("gate", worker);
        Assert.Single(_factory.Built).Broken = true;
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(1), CancellationToken.None);
        while (worker.Step())
        {
        }

        await Assert.ThrowsAsync<DetectorUnavailableException>(() => detect);
        Assert.Empty(logged);
        Assert.Equal(0, replay.Shed);

        // The same failure on the live camera's own frame is its to log.
        live.Offer(Frame(2), DetectionPriority.TierZero, 2);
        while (worker.Step())
        {
        }

        Assert.Single(logged);
    }

    private sealed class ListLogger(List<string> lines) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception));
    }

    [Fact]
    public void One_call_at_a_time()
    {
        using var replay = new ReplaySlot("gate", _worker);

        _ = replay.DetectAsync(Frame(0), CancellationToken.None);

        // Refused at the call, not through the task.
        Assert.Throws<InvalidOperationException>(() => { _ = replay.DetectAsync(Frame(1), CancellationToken.None); });
    }

    [Fact]
    public async Task A_replay_inference_is_not_in_the_cameras_inference_series()
    {
        var cameras = new List<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter == _meter && instrument.Name == "bullseye.ai.inference.duration")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "camera" && tag.Value is string camera)
                {
                    cameras.Add(camera);
                }
            }
        });
        listener.Start();
        _ = _worker.UseModelAsync("blob-a");
        var live = new LatestFrameSlot("gate");
        _worker.Add(live, (frame, _, _, _) => live.Return(frame));
        using var replay = new ReplaySlot("gate", _worker);

        live.Offer(Frame(0), DetectionPriority.TierZero, 1);
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(1), CancellationToken.None);
        RunWorker();
        await detect;

        Assert.Equal(["gate"], cameras);
    }

    [Fact]
    public async Task A_disposed_slot_is_no_longer_served()
    {
        _ = _worker.UseModelAsync("blob-a");
        RunWorker();
        var replay = new ReplaySlot("gate", _worker);
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> detect = replay.DetectAsync(Frame(0), CancellationToken.None);

        replay.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detect);
        Assert.False(_worker.Step());
        Assert.Empty(_factory.Built);
    }
}
