using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// AI load (2026-11-15): the AI host accounts every module's work itself, around the jobs it runs, so a module cannot leave one out.
/// </summary>
public sealed class ModuleLoadAccountingTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly WaitingRecording _recording;
    private readonly FakeTier2Family _plates = new("plates") { Device = "openvino-gpu" };
    private readonly FakeTier2Family _faces = new("faces", "face");
    private readonly Tier2ModelPool _pool;
    private readonly Tier2Executor _executor;
    private readonly AnalysisConfiguration _configuration = new()
    {
        HwDecode = "software",
        Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { "plates", "faces" } } },
    };

    public ModuleLoadAccountingTests()
    {
        _recording = new WaitingRecording(_time);
        _pool = new Tier2ModelPool([_plates, _faces], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        _executor = new Tier2Executor(_pool, _recording, _ => new FakeDecoder(), new Tier2ExecutorTests.FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public async Task Each_module_is_accounted_its_own_jobs_and_time_while_jobs_run_at_once()
    {
        using var running = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _plates.OnRun = _ =>
        {
            // 200 ms inside the plates' models, on the GPU; then held while the other jobs come.
            _time.Advance(TimeSpan.FromMilliseconds(200));
            running.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        _faces.OnRun = _ => _time.Advance(TimeSpan.FromMilliseconds(50));

        Task<Tier2Reply> plates = _executor.RunAsync(Job("plates"), default);
        Assert.True(running.Wait(TimeSpan.FromSeconds(30)));

        // The plates' slot is taken: a second plates job is refused; faces runs alongside.
        Assert.Equal(Tier2Reasons.Busy, (await _executor.RunAsync(Job("plates"), default)).Reason);
        Tier2Reply faces = await _executor.RunAsync(Job("faces"), default);
        Assert.Equal(Tier2States.Done, faces.State);

        release.Set();
        Assert.Equal(Tier2States.Done, (await plates.WaitAsync(TimeSpan.FromSeconds(30))).State);

        ModuleStatus platesStatus = Status("plates");
        Assert.Equal((1, 0, 1), (platesStatus.JobsDoneTotal, platesStatus.JobsFailedTotal, platesStatus.JobsRefusedTotal));
        // Its call into the models lasted 250 ms of the clock (the faces job's 50 ms passed while it was held there), all on the GPU,
        // and nothing outside them: its accounts are its own job's, never the other module's.
        Assert.Equal(0.25, platesStatus.AcceleratorSecondsTotal, 3);
        Assert.Equal(0, platesStatus.CpuSecondsTotal, 3);

        ModuleStatus facesStatus = Status("faces");
        Assert.Equal((1, 0, 0), (facesStatus.JobsDoneTotal, facesStatus.JobsFailedTotal, facesStatus.JobsRefusedTotal));

        // Faces runs on the CPU: its time inside the models is CPU time, and no accelerator time.
        Assert.Equal(0.05, facesStatus.CpuSecondsTotal, 3);
        Assert.Equal(0, facesStatus.AcceleratorSecondsTotal);
        Assert.Equal(50, facesStatus.JobMsP50, 3);
        Assert.Equal(0, facesStatus.JobMsP95);
    }

    [Fact]
    public async Task The_wait_for_footage_is_never_counted_as_the_modules_work()
    {
        _recording.Wait = TimeSpan.FromSeconds(4);
        _faces.OnRun = _ => _time.Advance(TimeSpan.FromMilliseconds(30));

        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job("faces"), default)).State);

        ModuleStatus status = Status("faces");
        Assert.Equal(0.03, status.CpuSecondsTotal, 3);
        Assert.Equal(4030, status.JobMsP50, 3);
    }

    [Fact]
    public async Task Background_jobs_time_is_counted_apart_within_the_modules_totals_and_live_jobs_never_are()
    {
        _faces.OnRun = _ => _time.Advance(TimeSpan.FromMilliseconds(50));
        _plates.OnRun = _ => _time.Advance(TimeSpan.FromMilliseconds(200));

        // A re-index and a catch-up job read old footage: background. A live job is not.
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job("faces", "reindex"), default)).State);
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job("faces", "catchup"), default)).State);
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job("faces"), default)).State);
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job("plates"), default)).State);

        ModuleStatus faces = Status("faces");
        Assert.Equal(0.15, faces.CpuSecondsTotal, 3);
        Assert.Equal(0.10, faces.BackgroundSecondsTotal, 3);

        // Its time on the accelerator counts the same way; only live work here.
        ModuleStatus plates = Status("plates");
        Assert.Equal(0.2, plates.AcceleratorSecondsTotal, 3);
        Assert.Equal(0, plates.BackgroundSecondsTotal);
    }

    [Fact]
    public async Task Failed_jobs_count_as_errors_and_a_name_the_worker_does_not_run_makes_no_figure()
    {
        _faces.Throws = new InvalidOperationException("broken");

        Assert.Equal(Tier2States.Failed, (await _executor.RunAsync(Job("faces"), default)).State);
        Assert.Equal(Tier2Reasons.UnknownModule, (await _executor.RunAsync(Job("lpr-x"), default)).Reason);

        Assert.Equal(1, Status("faces").JobsFailedTotal);
        Assert.Equal(["faces", "plates"], _pool.Status().Select(m => m.Module));
        Assert.All(_pool.Status(), m => Assert.Equal(0, m.JobsRefusedTotal));
    }

    [Fact]
    public async Task A_modules_own_figures_go_back_with_the_job_at_most_eight_and_none_when_they_throw()
    {
        _faces.Figures = [.. Enumerable.Range(0, 10).Select(i => new Tier2Figure($"m{i}", i))];

        Tier2Reply reply = await _executor.RunAsync(Job("faces"), default);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"m{i}"), reply.Figures.Select(f => f.Id));

        _faces.FiguresThrow = new InvalidOperationException("broken figures");
        Tier2Reply quiet = await _executor.RunAsync(Job("faces"), default);
        Assert.Equal(Tier2States.Done, quiet.State);
        Assert.Empty(quiet.Figures);
    }

    [Fact]
    public void Percentiles_are_of_the_last_jobs_only()
    {
        var times = new RecentTimes(4);
        Assert.Equal(0, times.Percentile(0.5));
        foreach (double ms in new double[] { 1000, 1000, 10, 20, 30, 40 })
        {
            times.Add(ms);
        }

        Assert.Equal(20, times.Percentile(0.5));
        Assert.Equal(40, times.Percentile(0.95));
    }

    private ModuleStatus Status(string module) => _pool.Status().Single(m => m.Module == module);

    private static Tier2Job Job(string module, string klass = "detection")
    {
        var job = new Tier2Job
        {
            JobId = "job-" + module,
            Module = module,
            CameraId = "gate",
            ObjectId = "obj-1",
            Klass = klass,
            FromUnixMs = T0.AddSeconds(1).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(3).ToUnixTimeMilliseconds(),
            SubWidth = 640,
            SubHeight = 360,
        };
        job.MomentsUnixMs.Add(T0.AddSeconds(2).ToUnixTimeMilliseconds());
        return job;
    }

    /// <summary>A recording whose read waits <see cref="Wait"/> on the clock first: footage still being written.</summary>
    private sealed class WaitingRecording(ManualTimeProvider time) : IRecordedReader
    {
        private readonly Tier2ExecutorTests.FakeRecording _inner = new(T0);

        public TimeSpan Wait { get; set; }

        public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
        {
            if (Wait > TimeSpan.Zero)
            {
                time.Advance(Wait);
            }

            await foreach (RecordedPart part in _inner.ReadAsync(window, cancellation).ConfigureAwait(false))
            {
                yield return part;
            }
        }
    }
}
