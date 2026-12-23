using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>Only the detector is real time. Tier-2 work runs below it, gives way to it, and uses the cores it leaves idle.</summary>
public sealed class Tier2PriorityTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    // How long a test may hang before it fails: never a time the code under test is measured against.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly Tier2ExecutorTests.FakeRecording _recording = new();
    private readonly List<Tier2ModelPool> _pools = [];
    private long _shed;
    private double? _busyPercent = 0;

    public void Dispose()
    {
        foreach (Tier2ModelPool pool in _pools)
        {
            pool.Dispose();
        }
    }

    [Fact]
    public async Task A_job_thread_runs_below_the_detector_and_leaves_other_threads_as_they_are()
    {
        int? niceBefore = BackgroundPriority.NiceOfCurrentThread();
        using var thread = new Tier2JobThread();
        (ThreadPriority Priority, int? Nice) seen = default;

        await thread.RunAsync(() => seen = (Thread.CurrentThread.Priority, BackgroundPriority.NiceOfCurrentThread()), default);

        Assert.Equal(ThreadPriority.Lowest, seen.Priority);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(BackgroundPriority.LinuxNice, seen.Nice);
        }

        Assert.Equal(niceBefore, BackgroundPriority.NiceOfCurrentThread());
    }

    [Fact]
    public async Task What_waits_for_a_job_thread_is_queued_by_another_thread()
    {
        // A pool that has no free thread starts one from whichever thread queues to it, and on Linux that one inherits nice 19 for good.
        using var thread = new Tier2JobThread();
        using var release = new ManualResetEventSlim();
        var queued = new QueueingThread();

        Task done = thread.RunAsync(() => release.Wait(Guard), default);
        Task after = done.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, queued);
        release.Set();
        await after.WaitAsync(Guard);

        Assert.NotEqual("tier2-job", queued.Name);
        if (OperatingSystem.IsLinux())
        {
            Assert.NotEqual(BackgroundPriority.LinuxNice, queued.Nice);
        }
    }

    [Fact]
    public async Task A_job_thread_hands_back_what_its_work_threw()
    {
        using var thread = new Tier2JobThread();

        await Assert.ThrowsAsync<InvalidDataException>(() => thread.RunAsync(() => throw new InvalidDataException("bad"), default));
    }

    [Fact]
    public async Task A_jobs_models_run_on_its_low_priority_thread()
    {
        var family = new FakeTier2Family("plates");
        string? threadName = null;
        family.OnRun = _ => threadName = Thread.CurrentThread.Name;
        Tier2Executor executor = Executor(family, jobThreads: true);

        Tier2Reply reply = await executor.RunAsync(Job("a"), default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal("tier2-job", threadName);
    }

    [Fact]
    public void One_job_at_a_time_while_the_detector_skips_frames()
    {
        Tier2Capacity capacity = Capacity(processors: 8);
        Assert.Equal(3, capacity.ParallelJobs(familyLimit: 3, running: 0)); // the first reading: nothing skipped yet
        _time.Advance(TimeSpan.FromSeconds(1));
        _shed += 3;

        Assert.True(capacity.DetectorBusy);
        Assert.Equal(1, capacity.ParallelJobs(3, 0));

        _time.Advance(Tier2Capacity.QuietAfter);
        Assert.False(capacity.DetectorBusy);
        Assert.Equal(3, capacity.ParallelJobs(3, 0));
    }

    [Theory]
    [InlineData(4, 0d, 0, 3, 2)] // four idle cores: half the box at most
    [InlineData(4, 80d, 1, 3, 1)] // less than a core idle: what runs stays
    [InlineData(4, 50d, 1, 3, 2)] // two idle cores beside the one job
    [InlineData(4, 0d, 0, 1, 1)] // a family that takes one job
    [InlineData(16, 0d, 0, 3, 3)] // never more than three
    [InlineData(1, 0d, 0, 3, 1)]
    public void Jobs_are_added_for_idle_cores_within_the_limits(int processors, double busy, int running, int family, int expected)
    {
        _busyPercent = busy;

        Assert.Equal(expected, Capacity(processors).ParallelJobs(family, running));
    }

    [Fact]
    public void Not_knowing_the_cpu_means_one_job()
    {
        _busyPercent = null;

        Assert.Equal(1, Capacity(8).ParallelJobs(3, 0));
    }

    [Fact]
    public async Task Jobs_of_a_family_that_allows_it_run_together_on_one_copy_of_the_models()
    {
        using var hold = new ManualResetEventSlim();
        var started = Signal();
        var two = Signal();
        int running = 0;
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 3 };
        family.OnRun = _ =>
        {
            started.TrySetResult();
            if (Interlocked.Increment(ref running) == 2)
            {
                two.TrySetResult();
            }

            hold.Wait(TimeSpan.FromSeconds(10));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);

        Task<Tier2Reply> first = executor.RunAsync(Job("a"), default);
        await started.Task.WaitAsync(Guard); // its models are loaded, and known to run on the CPU
        Task<Tier2Reply> second = executor.RunAsync(Job("b"), default);
        await two.Task.WaitAsync(Guard);
        hold.Set();

        Assert.Equal(Tier2States.Done, (await first).State);
        Assert.Equal(Tier2States.Done, (await second).State);
        Assert.Equal(1, family.Loads);
    }

    [Fact]
    public async Task A_family_that_takes_one_job_refuses_a_second_whatever_the_box_has_free()
    {
        using var hold = new ManualResetEventSlim();
        var started = Signal();
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            started.TrySetResult();
            hold.Wait(TimeSpan.FromSeconds(10));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);

        Task<Tier2Reply> first = executor.RunAsync(Job("a"), default);
        await started.Task.WaitAsync(Guard);
        Tier2Reply second = await executor.RunAsync(Job("b"), default);
        hold.Set();
        await first;

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Busy), (second.State, second.Reason));
        Assert.Equal(1, second.ParallelJobs);
    }

    [Fact]
    public async Task A_slow_job_that_gets_on_is_given_time_and_one_that_stopped_is_not()
    {
        using var hold = new ManualResetEventSlim();
        var second = Signal();
        int runs = 0;
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                second.TrySetResult();
                hold.Wait(TimeSpan.FromSeconds(20));
            }
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Tier2Job job = Job("a");
        job.MomentsUnixMs.Add(T0.AddMilliseconds(2000).ToUnixTimeMilliseconds());

        try
        {
            Task<Tier2Reply> reply = executor.RunAsync(job, default);
            await second.Task.WaitAsync(Guard);
            await Armed(new Tier2Limits().JobBound);

            // The first moment was run since the start: the job goes on, to another bound.
            _time.Advance(new Tier2Limits().JobBound);
            await Armed(new Tier2Limits().JobBound);
            Assert.False(reply.IsCompleted);

            // Nothing more since: it is over.
            _time.Advance(new Tier2Limits().JobBound);
            Tier2Reply answer = await reply.WaitAsync(Guard);
            Assert.Equal((Tier2States.Failed, Tier2Reasons.Timeout), (answer.State, answer.Reason));
        }
        finally
        {
            hold.Set();
        }
    }

    [Fact]
    public async Task A_slow_model_load_is_not_a_stuck_job()
    {
        using var hold = new ManualResetEventSlim();
        var loading = Signal();
        var family = new FakeTier2Family("plates")
        {
            OnLoad = () =>
            {
                loading.TrySetResult();
                hold.Wait(TimeSpan.FromSeconds(20));
            },
        };
        Tier2Executor executor = Executor(family, jobThreads: true);

        Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
        await loading.Task.WaitAsync(Guard);
        await Armed(new Tier2Limits().LoadWait);

        // Past a job's bound but within the wait for its models: nothing is due.
        _time.Advance(new Tier2Limits().JobBound * 1.5);
        Assert.False(reply.IsCompleted);
        hold.Set();

        Assert.Equal(Tier2States.Done, (await reply.WaitAsync(TimeSpan.FromSeconds(10))).State);
        Assert.Equal(0, executor.Pool.Status().Single().StuckSinceUnixMs);
    }

    [Fact]
    public async Task A_load_longer_than_a_job_waits_is_answered_and_goes_on_for_the_next_job()
    {
        using var hold = new ManualResetEventSlim();
        var loading = Signal();
        var family = new FakeTier2Family("plates")
        {
            OnLoad = () =>
            {
                loading.TrySetResult();
                hold.Wait(TimeSpan.FromSeconds(20));
            },
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
        await loading.Task.WaitAsync(Guard);
        await Armed(new Tier2Limits().LoadWait);

        _time.Advance(new Tier2Limits().LoadWait);
        Tier2Reply answer = await reply.WaitAsync(Guard);
        Assert.Equal((Tier2States.Refused, Tier2Reasons.Unavailable), (answer.State, answer.Reason));
        Assert.Equal(0, executor.Pool.Status().Single().StuckSinceUnixMs);

        // The load ends and the job's work with it: its place is given back, and the models' idle unload set.
        hold.Set();
        await _time.UntilAsync(_ => executor.Pool.RunningOf("plates") == 0);
        Assert.Equal(Tier2States.Done, (await executor.RunAsync(Job("b"), default)).State);
        Assert.Equal(1, family.Loads);
    }

    [Fact]
    public async Task With_one_place_an_alert_takes_it_from_background_work_at_its_next_step()
    {
        using var hold = new ManualResetEventSlim();
        var started = Signal();
        var family = new FakeTier2Family("plates");
        int runs = 0;
        family.OnRun = _ =>
        {
            if (Interlocked.Increment(ref runs) == 1)
            {
                started.TrySetResult();
                hold.Wait(TimeSpan.FromSeconds(10));
            }
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Tier2Job background = Job("a");
        background.Klass = "catchup";
        background.MomentsUnixMs.Add(T0.AddMilliseconds(2000).ToUnixTimeMilliseconds());
        Task<Tier2Reply> first = executor.RunAsync(background, default);
        await started.Task.WaitAsync(Guard);
        Tier2Job alert = Job("b");
        alert.Klass = "alert";

        // The alert has asked the background job to give way, and waits for its place.
        Task<Tier2Reply> second = executor.RunAsync(alert, default);
        await Armed(new Tier2Limits().YieldWait);
        hold.Set();

        Tier2Reply gaveWay = await first.WaitAsync(Guard);
        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded), (gaveWay.State, gaveWay.Reason));
        Assert.Equal(Tier2States.Done, (await second.WaitAsync(Guard)).State);
        Assert.Equal(2, Volatile.Read(ref runs)); // its one step, and the alert's: its second moment was left
    }

    [Fact]
    public async Task A_job_out_of_time_cuts_its_module_off_only_if_it_never_comes_back()
    {
        using var hold = new ManualResetEventSlim();
        var started = Signal();
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            started.TrySetResult();
            hold.Wait(TimeSpan.FromSeconds(20));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        try
        {
            Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
            await started.Task.WaitAsync(Guard);
            await Armed(new Tier2Limits().JobBound);

            // The first bound saw it get as far as the models; the second saw nothing more.
            _time.Advance(new Tier2Limits().JobBound);
            await Armed(new Tier2Limits().JobBound);
            _time.Advance(new Tier2Limits().JobBound);
            Assert.Equal(Tier2Reasons.Timeout, (await reply.WaitAsync(Guard)).Reason);
            Assert.Equal(0, executor.Pool.Status().Single().StuckSinceUnixMs);

            // Still out a slow job's bound later: stuck.
            await Armed(new Tier2Limits().SlowJobBound);
            _time.Advance(new Tier2Limits().SlowJobBound);
            await Eventually(() => executor.Pool.Status().Single().StuckSinceUnixMs != 0);
        }
        finally
        {
            hold.Set();
        }
    }

    [Fact]
    public async Task A_job_that_got_as_far_as_its_models_before_its_bound_was_watched_still_goes_on()
    {
        // A job's first bound runs from the end of its load. The watch over it resumes on the thread pool after the load, and the job's own thread
        // may get as far as its models first: that is progress within the first bound all the same, as in the test above, only watched late.
        using var hold = new ManualResetEventSlim();
        using var inModels = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            inModels.Set();
            hold.Wait(TimeSpan.FromSeconds(20));
        };
        Tier2Executor executor = Executor(family, jobThreads: true, clock: new WatchedLate(_time, inModels));
        try
        {
            Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
            await Armed(new Tier2Limits().JobBound);

            _time.Advance(new Tier2Limits().JobBound);
            Task wentOn = Armed(new Tier2Limits().JobBound);
            if (await Task.WhenAny(wentOn, reply) == reply)
            {
                Tier2Reply answer = await reply;
                Assert.Fail($"answered {answer.State} ({answer.Reason}) at its first bound");
            }
        }
        finally
        {
            hold.Set();
        }
    }

    [Fact]
    public void No_new_job_starts_on_models_that_are_to_be_dropped()
    {
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 2 };
        Tier2ModelPool pool = Pool(family);
        Tier2ModelPool.Lease one = pool.TryTake("plates", 2).Lease!;
        one.Models(default);
        Tier2ModelPool.Lease two = pool.TryTake("plates", 2).Lease!;
        pool.ModelsChanged();

        Assert.Equal(Tier2Reasons.Busy, pool.TryTake("plates", 2).Reason);
        one.Dispose();
        Assert.Equal(Tier2Reasons.Busy, pool.TryTake("plates", 2).Reason);
        two.Dispose();

        Assert.Equal(1, family.Unloads);
        pool.TryTake("plates", 2).Lease!.Dispose();
    }

    [Fact]
    public void Models_on_another_device_run_one_job_at_a_time()
    {
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 3, Device = "openvino-gpu" };
        Tier2ModelPool pool = Pool(family);
        using Tier2ModelPool.Lease one = pool.TryTake("plates", 3).Lease!;
        one.Models(default);

        Assert.Equal(1, pool.LimitOf("plates"));
        Assert.Null(pool.TryTake("plates", 3).Lease);
    }

    [Fact]
    public async Task A_live_job_goes_beside_a_background_job_when_the_detector_holds_the_box_to_one()
    {
        using var hold = new ManualResetEventSlim();
        var started = Signal();
        var two = Signal();
        int running = 0;
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 2 };
        family.OnRun = _ =>
        {
            started.TrySetResult();
            if (Interlocked.Increment(ref running) == 2)
            {
                two.TrySetResult();
            }

            hold.Wait(TimeSpan.FromSeconds(10));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        _busyPercent = 100;
        Tier2Job background = Job("a");
        background.Klass = "catchup";
        Task<Tier2Reply> first = executor.RunAsync(background, default);
        await started.Task.WaitAsync(Guard);
        Tier2Job alert = Job("b");
        alert.Klass = "alert";

        Task<Tier2Reply> second = executor.RunAsync(alert, default);

        await two.Task.WaitAsync(Guard);
        hold.Set();
        Assert.Equal(Tier2States.Done, (await second).State);
        await first;
    }

    [Fact]
    public async Task A_thread_the_system_lowered_says_nothing()
    {
        int said = 0;
        using (var thread = new Tier2JobThread(() => Interlocked.Increment(ref said)))
        {
            await thread.RunAsync(() => { }, default);
        }

        Assert.Equal(0, said);
    }

    [Fact]
    public void Models_that_failed_are_dropped_only_when_the_last_job_on_them_ends()
    {
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 2 };
        Tier2ModelPool pool = Pool(family);
        Tier2ModelPool.Lease one = pool.TryTake("plates", 2).Lease!;
        one.Models(default);
        Tier2ModelPool.Lease two = pool.TryTake("plates", 2).Lease!;

        one.Failed(restart: true);
        one.Dispose();
        Assert.Equal(0, family.Unloads);

        two.Dispose();
        Assert.Equal(1, family.Unloads);
    }

    [Fact]
    public async Task An_answer_says_what_the_worker_would_take_and_whether_the_detector_is_busy()
    {
        Tier2Executor executor = Executor(new FakeTier2Family("plates") { ConcurrentJobs = 3 }, jobThreads: false);
        Assert.False(executor.Capacity!.DetectorBusy);
        _time.Advance(TimeSpan.FromSeconds(1));

        Tier2Reply idle = await executor.RunAsync(Job("a"), default);
        Assert.Equal((2, false), (idle.ParallelJobs, idle.DetectorBusy));

        _shed++;
        _time.Advance(TimeSpan.FromSeconds(1));
        Tier2Reply busy = await executor.RunAsync(Job("b"), default);
        Assert.Equal((1, true), (busy.ParallelJobs, busy.DetectorBusy));
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Completes once the code under test has set a wait of <paramref name="due"/> on the clock (a bound, a load's wait, a yield's wait): only then
    /// is moving the clock past it a test of what it does when that time runs out. Each wait set is read once, in order.
    /// </summary>
    private async Task Armed(TimeSpan due)
    {
        while (await _time.NextDelayAsync() != due)
        {
        }
    }

    // For an outcome the code under test gives no signal of: polled, with only how long the test may hang bounded.
    private static async Task Eventually(Func<bool> condition)
    {
        using var guard = new CancellationTokenSource(Guard);
        while (!condition())
        {
            await Task.Delay(5, guard.Token);
        }
    }

    private Tier2Capacity Capacity(int processors) => new(() => Volatile.Read(ref _shed), () => _busyPercent, processors, _time);

    private Tier2ModelPool Pool(FakeTier2Family family, TimeProvider? clock = null)
    {
        var pool = new Tier2ModelPool([family], new Tier2Limits(), clock ?? _time, NullLogger.Instance, residentBytes: () => 0);
        _pools.Add(pool);
        return pool;
    }

    private Tier2Executor Executor(FakeTier2Family family, bool jobThreads, TimeProvider? clock = null)
    {
        AnalysisConfiguration configuration = new()
        {
            HwDecode = "software",
            Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { family.ModuleId } } },
        };
        return new Tier2Executor(
            Pool(family, clock), _recording, _ => new FakeDecoder(), new Tier2ExecutorTests.FakeJpeg(), () => configuration, new Tier2Limits(), clock ?? _time, NullLogger.Instance)
        {
            JobThreads = jobThreads ? () => new Tier2JobThread() : null,
            Capacity = Capacity(4),
        };
    }

    private static Tier2Job Job(string id)
    {
        var job = new Tier2Job
        {
            JobId = id,
            Module = "plates",
            CameraId = "gate",
            ObjectId = "object",
            Klass = "detection",
            FromUnixMs = T0.AddSeconds(1).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(3).ToUnixTimeMilliseconds(),
            SubWidth = 640,
            SubHeight = 360,
            PathStartUnixMs = T0.ToUnixTimeMilliseconds(),
            BoxPath = ByteString.CopyFrom(PathCodec.WriteBoxes([(0, new Box(0.4f, 0.4f, 0.6f, 0.6f))])),
        };
        job.MomentsUnixMs.Add(T0.AddMilliseconds(1000).ToUnixTimeMilliseconds());
        return job;
    }

    /// <summary>
    /// The test's clock, but the executor's watch over a job's bound, as it begins, reads the clock only once <paramref name="late"/> is set: the
    /// order a busy thread pool can give.
    /// </summary>
    private sealed class WatchedLate(ManualTimeProvider time, ManualResetEventSlim late) : TimeProvider
    {
        private int _held;

        public override long TimestampFrequency => time.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => time.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => time.CreateTimer(callback, state, dueTime, period);

        public override long GetTimestamp()
        {
            if (Volatile.Read(ref _held) == 0 && Watching() && Interlocked.Exchange(ref _held, 1) == 0)
            {
                late.Wait(TimeSpan.FromSeconds(10));
            }

            return time.GetTimestamp();
        }

        private static bool Watching() =>
            new System.Diagnostics.StackTrace().GetFrames().Any(frame => frame.GetMethod()?.DeclaringType?.Name.Contains("WaitForWorkAsync", StringComparison.Ordinal) == true);
    }

    /// <summary>Runs what it is given on the pool, and notes the thread that queued it.</summary>
    private sealed class QueueingThread : TaskScheduler
    {
        public string? Name { get; private set; }

        public int? Nice { get; private set; }

        protected override void QueueTask(Task task)
        {
            Name = Thread.CurrentThread.Name;
            Nice = BackgroundPriority.NiceOfCurrentThread();
            ThreadPool.UnsafeQueueUserWorkItem(_ => TryExecuteTask(task), null);
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        protected override IEnumerable<Task> GetScheduledTasks() => [];
    }
}
