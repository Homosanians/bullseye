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
        using var two = new CountdownEvent(2);
        using var started = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 3 };
        family.OnRun = _ =>
        {
            started.Set();
            two.Signal();
            hold.Wait(TimeSpan.FromSeconds(10));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);

        Task<Tier2Reply> first = executor.RunAsync(Job("a"), default);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5))); // its models are loaded, and known to run on the CPU
        Task<Tier2Reply> second = executor.RunAsync(Job("b"), default);
        Assert.True(two.Wait(TimeSpan.FromSeconds(10)));
        hold.Set();

        Assert.Equal(Tier2States.Done, (await first).State);
        Assert.Equal(Tier2States.Done, (await second).State);
        Assert.Equal(1, family.Loads);
    }

    [Fact]
    public async Task A_family_that_takes_one_job_refuses_a_second_whatever_the_box_has_free()
    {
        using var hold = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            started.Set();
            hold.Wait(TimeSpan.FromSeconds(10));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);

        Task<Tier2Reply> first = executor.RunAsync(Job("a"), default);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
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
        int runs = 0;
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                hold.Wait(TimeSpan.FromSeconds(20));
            }
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Tier2Job job = Job("a");
        job.MomentsUnixMs.Add(T0.AddMilliseconds(2000).ToUnixTimeMilliseconds());

        Task<Tier2Reply> reply = executor.RunAsync(job, default);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref runs) == 2, TimeSpan.FromSeconds(10)));
        await Task.Delay(100);

        // The first moment was run since the start: the job goes on.
        _time.Advance(new Tier2Limits().JobBound);
        await Task.Delay(200);
        Assert.False(reply.IsCompleted);

        // Nothing more since: it is over.
        _time.Advance(new Tier2Limits().JobBound);
        Tier2Reply answer = await reply.WaitAsync(TimeSpan.FromSeconds(10));
        hold.Set();
        Assert.Equal((Tier2States.Failed, Tier2Reasons.Timeout), (answer.State, answer.Reason));
    }

    [Fact]
    public async Task A_slow_model_load_is_not_a_stuck_job()
    {
        using var hold = new ManualResetEventSlim();
        using var loading = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates")
        {
            OnLoad = () =>
            {
                loading.Set();
                hold.Wait(TimeSpan.FromSeconds(20));
            },
        };
        Tier2Executor executor = Executor(family, jobThreads: true);

        Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
        Assert.True(loading.Wait(TimeSpan.FromSeconds(10)));
        await Task.Delay(100);
        _time.Advance(new Tier2Limits().JobBound * 1.5);
        await Task.Delay(200);
        Assert.False(reply.IsCompleted);
        hold.Set();

        Assert.Equal(Tier2States.Done, (await reply.WaitAsync(TimeSpan.FromSeconds(10))).State);
        Assert.Equal(0, executor.Pool.Status().Single().StuckSinceUnixMs);
    }

    [Fact]
    public async Task A_load_longer_than_a_job_waits_is_answered_and_goes_on_for_the_next_job()
    {
        using var hold = new ManualResetEventSlim();
        using var loading = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates")
        {
            OnLoad = () =>
            {
                loading.Set();
                hold.Wait(TimeSpan.FromSeconds(20));
            },
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
        Assert.True(loading.Wait(TimeSpan.FromSeconds(10)));
        await Task.Delay(100);

        _time.Advance(new Tier2Limits().LoadWait);
        Tier2Reply answer = await reply.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((Tier2States.Refused, Tier2Reasons.Unavailable), (answer.State, answer.Reason));
        Assert.Equal(0, executor.Pool.Status().Single().StuckSinceUnixMs);

        hold.Set();
        Assert.True(SpinWait.SpinUntil(() => executor.Pool.RunningOf("plates") == 0, TimeSpan.FromSeconds(10)));
        Assert.Equal(Tier2States.Done, (await executor.RunAsync(Job("b"), default)).State);
        Assert.Equal(1, family.Loads);
    }

    [Fact]
    public async Task With_one_place_an_alert_takes_it_from_background_work_at_its_next_step()
    {
        using var hold = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates");
        int runs = 0;
        family.OnRun = _ =>
        {
            if (Interlocked.Increment(ref runs) == 1)
            {
                started.Set();
                hold.Wait(TimeSpan.FromSeconds(10));
            }
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Tier2Job background = Job("a");
        background.Klass = "catchup";
        background.MomentsUnixMs.Add(T0.AddMilliseconds(2000).ToUnixTimeMilliseconds());
        Task<Tier2Reply> first = executor.RunAsync(background, default);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        Tier2Job alert = Job("b");
        alert.Klass = "alert";

        Task<Tier2Reply> second = executor.RunAsync(alert, default);
        await Task.Delay(100);
        hold.Set();

        Tier2Reply gaveWay = await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded), (gaveWay.State, gaveWay.Reason));
        Assert.Equal(Tier2States.Done, (await second.WaitAsync(TimeSpan.FromSeconds(10))).State);
        Assert.Equal(2, Volatile.Read(ref runs)); // its one step, and the alert's: its second moment was left
    }

    [Fact]
    public async Task A_job_out_of_time_cuts_its_module_off_only_if_it_never_comes_back()
    {
        using var hold = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates");
        family.OnRun = _ =>
        {
            started.Set();
            hold.Wait(TimeSpan.FromSeconds(20));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        Task<Tier2Reply> reply = executor.RunAsync(Job("a"), default);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        await Task.Delay(100);

        // The first bound saw it get as far as the models; the second saw nothing more.
        _time.Advance(new Tier2Limits().JobBound);
        await Task.Delay(200);
        _time.Advance(new Tier2Limits().JobBound);
        Assert.Equal(Tier2Reasons.Timeout, (await reply.WaitAsync(TimeSpan.FromSeconds(10))).Reason);
        Assert.Equal(0, executor.Pool.Status().Single().StuckSinceUnixMs);

        await Task.Delay(100);
        _time.Advance(new Tier2Limits().SlowJobBound);
        Assert.True(SpinWait.SpinUntil(() => executor.Pool.Status().Single().StuckSinceUnixMs != 0, TimeSpan.FromSeconds(10)));
        hold.Set();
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
        using var two = new CountdownEvent(2);
        using var started = new ManualResetEventSlim();
        var family = new FakeTier2Family("plates") { ConcurrentJobs = 2 };
        family.OnRun = _ =>
        {
            started.Set();
            two.Signal();
            hold.Wait(TimeSpan.FromSeconds(10));
        };
        Tier2Executor executor = Executor(family, jobThreads: true);
        _busyPercent = 100;
        Tier2Job background = Job("a");
        background.Klass = "catchup";
        Task<Tier2Reply> first = executor.RunAsync(background, default);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        Tier2Job alert = Job("b");
        alert.Klass = "alert";

        Task<Tier2Reply> second = executor.RunAsync(alert, default);

        Assert.True(two.Wait(TimeSpan.FromSeconds(10)));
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

    private Tier2Capacity Capacity(int processors) => new(() => Volatile.Read(ref _shed), () => _busyPercent, processors, _time);

    private Tier2ModelPool Pool(FakeTier2Family family)
    {
        var pool = new Tier2ModelPool([family], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        _pools.Add(pool);
        return pool;
    }

    private Tier2Executor Executor(FakeTier2Family family, bool jobThreads)
    {
        AnalysisConfiguration configuration = new()
        {
            HwDecode = "software",
            Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { family.ModuleId } } },
        };
        return new Tier2Executor(Pool(family), _recording, _ => new FakeDecoder(), new Tier2ExecutorTests.FakeJpeg(), () => configuration, new Tier2Limits(), _time, NullLogger.Instance)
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
}
