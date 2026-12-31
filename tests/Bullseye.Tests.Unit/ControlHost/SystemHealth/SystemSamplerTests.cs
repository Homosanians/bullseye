using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost.SystemHealth;

public sealed class SystemSamplerTests
{
    private static Wire.StreamStatus Stream(string camera, long received) =>
        new() { CameraId = camera, Role = Wire.StreamRole.Main, FramesReceived = received, FramesWritten = received };

    private static string[] CameraKeys(MetricHistory history, string camera) =>
        history.Keys.Where(key => key.StartsWith($"cam.{camera}.", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task The_test_host_has_the_sampler_but_does_not_run_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        Assert.NotNull(host.Services.GetRequiredService<SystemSampler>());
        Assert.DoesNotContain(host.Services.GetServices<IHostedService>(), service => service is SystemSampler);
    }

    [Fact]
    public async Task A_removed_camera_loses_its_series()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Media.Status.Streams.Add(Stream("gate", 0));
        host.Media.Status.Streams.Add(Stream("yard", 0));
        SystemSampler sampler = host.Services.GetRequiredService<SystemSampler>();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        sampler.Start();
        await sampler.SampleOnceAsync(CancellationToken.None);
        Assert.NotEmpty(CameraKeys(history, "gate"));

        host.Services.GetRequiredService<CameraStore>().Delete("gate");
        host.Time.Advance(SystemSampler.Interval);
        await sampler.SampleOnceAsync(CancellationToken.None);

        // The media core still lists the camera for a pass; its series do not come back.
        Assert.Empty(CameraKeys(history, "gate"));
        Assert.NotEmpty(CameraKeys(history, "yard"));
    }

    [Fact]
    public async Task A_media_core_that_is_away_leaves_its_figures_empty_and_sampling_goes_on()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        SystemSampler sampler = host.Services.GetRequiredService<SystemSampler>();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        sampler.Start();
        host.Media.Down = true;

        await sampler.SampleOnceAsync(CancellationToken.None);
        host.Time.Advance(SystemSampler.Interval);
        await sampler.SampleOnceAsync(CancellationToken.None);

        IReadOnlyList<MetricPoint> dropped = history.Read(SeriesKey.Dropped, Tier.Fine, 0);
        Assert.Equal(2, dropped.Count);
        Assert.All(dropped, point => Assert.Null(point.Value));
        Assert.Single(host.Logs.Lines, line => line.Message.Contains("media core did not give its status", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_media_core_that_answers_again_is_logged_once_and_its_figures_come_back()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        SystemSampler sampler = host.Services.GetRequiredService<SystemSampler>();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        sampler.Start();
        host.Media.Down = true;
        await sampler.SampleOnceAsync(CancellationToken.None);
        host.Time.Advance(SystemSampler.Interval);
        await sampler.SampleOnceAsync(CancellationToken.None);

        host.Media.Down = false;
        host.Media.Status.Streams.Add(Stream("gate", 0));
        foreach (long frames in new long[] { 0, 125, 250 })
        {
            host.Media.Status.Streams[0].FramesReceived = frames;
            host.Media.Status.Streams[0].FramesWritten = frames;
            host.Time.Advance(SystemSampler.Interval);
            await sampler.SampleOnceAsync(CancellationToken.None);
        }

        Assert.Single(host.Logs.Lines, line => line.Message.Contains("media core gives its status again", StringComparison.Ordinal));
        IReadOnlyList<MetricPoint> gate = history.Read(SeriesKey.Camera("gate", "received"), Tier.Fine, 0);
        Assert.Equal(new double?[] { null, 25.0, 25.0 }, gate.Select(point => point.Value));
    }

    [Fact]
    public async Task Kept_minutes_load_at_start_without_the_series_of_removed_cameras()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "yard");
        long minute = host.Time.GetUtcNow().ToUnixTimeMilliseconds() - 120_000;
        host.Services.GetRequiredService<HistoryFile>().Append(minute, new Dictionary<string, double?>
        {
            [SeriesKey.Load] = 1.5,
            [SeriesKey.Camera("yard", "received")] = 25,
            [SeriesKey.Camera("gone", "received")] = 25,
        });
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();

        host.Services.GetRequiredService<SystemSampler>().Start();

        Assert.Single(history.Read(SeriesKey.Load, Tier.Minute, 0));
        Assert.Single(history.Read(SeriesKey.Camera("yard", "received"), Tier.Minute, 0));
        Assert.Empty(history.Read(SeriesKey.Camera("gone", "received"), Tier.Minute, 0));
    }

    [Fact]
    public async Task A_late_reply_does_not_turn_the_next_quick_sample_into_a_spike()
    {
        // On the box, a sample that ran over its five seconds was followed at once by the next tick: the counters had moved
        // over the whole stall, the samples' own stamps were a fraction of a second apart, and the skipped frames read
        // 150,000 a minute from cameras that make 10,000. Here the AI host's reply arrives five seconds late; the next
        // sample comes 100 ms after it. Both cameras count 10 frames a second throughout.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.Status.Streams.Add(Stream("gate", 0));
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        DateTimeOffset start = host.Time.GetUtcNow();
        long FramesSoFar() => (long)Math.Round((host.Time.GetUtcNow() - start).TotalSeconds * 10);
        ai.StatusNow = () =>
        {
            var reply = new AiStatusReply { StartId = "run-1" };
            reply.Cameras.Add(new CameraAnalysisStatus { CameraId = "gate", DecodedFps = 10, RateInForce = 10, ShedFramesTotal = FramesSoFar() });
            return reply;
        };

        // Late for the first sample alone. Other services of the host ask for the status too, whenever they come to it, and a reply that was late for
        // one of them would let the five seconds pass before the sample is even stamped.
        var late = new AsyncLocal<bool>();
        ai.AfterStatus = () =>
        {
            if (late.Value)
            {
                late.Value = false;
                host.Time.Advance(SystemSampler.Interval);
            }
        };
        SystemSampler sampler = host.Services.GetRequiredService<SystemSampler>();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        sampler.Start();

        // As another service may, just before the sample.
        await ai.StatusAsync(CancellationToken.None);
        late.Value = true;
        await sampler.SampleOnceAsync(CancellationToken.None);
        late.Value = false;
        host.Time.Advance(TimeSpan.FromMilliseconds(100));
        host.Media.Status.Streams[0].FramesReceived = FramesSoFar();
        host.Media.Status.Streams[0].FramesWritten = FramesSoFar();
        await sampler.SampleOnceAsync(CancellationToken.None);

        // At most the true rate (10 a second, 600 a minute), measured over the longest the interval can have been.
        double? skipped = history.Read(SeriesKey.Skipped, Tier.Fine, 0)[^1].Value;
        double? received = history.Read(SeriesKey.Camera("gate", "received"), Tier.Fine, 0)[^1].Value;
        Assert.NotNull(skipped);
        Assert.InRange(skipped.Value, 500, 600);
        Assert.NotNull(received);
        Assert.InRange(received.Value, 8, 10);
    }

    [Fact]
    public async Task Run_as_a_service_it_adds_a_point_every_five_seconds_and_stops_quietly()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();

        // The sampler runs on a clock of its own: the host's other services arm timers on the host's clock on their own tasks, so a
        // new timer there need not be the sampler's, and a tick given before the sampler armed its timer is lost.
        var clock = new ManualTimeProvider(host.Time.GetUtcNow());
        SystemSampler sampler = ActivatorUtilities.CreateInstance<SystemSampler>(host.Services, (TimeProvider)clock);

        await sampler.StartAsync(CancellationToken.None);
        await clock.UntilAsync(time => time.ActiveTimers > 0);
        clock.Advance(SystemSampler.Interval);

        // The tick's sample runs on its own task; a bound for a failing test only.
        using var bound = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (history.Read(SeriesKey.Load, Tier.Fine, 0).Count == 0)
        {
            await Task.Delay(10, bound.Token);
        }

        await sampler.StopAsync(CancellationToken.None);

        Assert.Single(history.Read(SeriesKey.Load, Tier.Fine, 0));
        Assert.DoesNotContain(host.Logs.Lines, line => line.Level >= LogLevel.Warning && line.Category.Contains("SystemHealth", StringComparison.Ordinal));
    }
}
