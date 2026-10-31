using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AnalysisSupervisorMarkerTests
{
    [Fact]
    public async Task With_no_camera_on_our_detector_the_ai_host_marker_is_absent()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        string marker = MarkerOf(host);

        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);

        Assert.False(File.Exists(marker));
        Assert.Empty(((FakeAiHost)host.Services.GetRequiredService<IAiHost>()).Applied);
    }

    [Fact]
    public async Task Turning_one_camera_on_writes_the_marker_and_off_removes_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        var pusher = host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        string marker = MarkerOf(host);

        settings.SaveCamera("yard", new SettingsLayer { DetectionEnabled = true });
        await pusher.SyncOnceAsync(CancellationToken.None);
        Assert.True(File.Exists(marker));

        settings.SaveCamera("yard", SettingsLayer.Empty);
        await pusher.SyncOnceAsync(CancellationToken.None);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task With_no_camera_on_our_detector_the_client_makes_no_connection_attempt()
    {
        using var directory = new TempDirectory();
        using var meter = new Meter("test.ai.link");
        var marker = new AnalysisSupervisorMarker(Path.Combine(directory.Path, "ai", "run"), NullLogger.Instance);
        var options = new ControlOptions
        {
            DataDirectory = directory.Path,
            KeyDirectory = Path.Combine(directory.Path, "keys"),
            AiSocketPath = Path.Combine(directory.Path, "run", "ai.sock"),
        };
        int dials = 0;
        var dialled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new AiHostClient(options, marker, TimeProvider.System, NullLoggerFactory.Instance, meter)
        {
            Dialling = () =>
            {
                Interlocked.Increment(ref dials);
                dialled.TrySetResult();
            },
        };
        marker.Update(false);

        using var watching = new CancellationTokenSource();
        Task watch = Task.Run(async () =>
        {
            await foreach (var _ in client.WatchAsync(watching.Token))
            {
            }
        });
        Assert.Null(await client.StatusAsync(CancellationToken.None));
        await client.TriggerAsync("gate", DateTimeOffset.UnixEpoch, "onvif", "motion", CancellationToken.None);
        await Assert.ThrowsAsync<AiHostUnavailableException>(() => client.ApplyAsync(new Bullseye.Contracts.Ai.AnalysisConfiguration(), CancellationToken.None));
        Assert.Equal(0, Volatile.Read(ref dials));

        // The same client dials as soon as one camera is on: the count above is not zero for want of trying.
        marker.Update(true);
        await dialled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await watching.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch);
    }

    [Fact]
    public async Task Turning_the_last_camera_off_closes_the_open_link_to_the_ai_host()
    {
        // A remote AI host, which no supervisor stops: only the client can let go of it.
        await using AiHost.AiLinkRig rig = await AiHost.AiLinkRig.StartTcpAsync();
        string address = rig.App.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
        using var meter = new Meter("test.ai.close");
        var marker = new AnalysisSupervisorMarker(null, NullLogger.Instance);
        var options = new ControlOptions { DataDirectory = rig.Root, KeyDirectory = rig.Keys, AiAddress = new Uri(address) };
        await using var client = new AiHostClient(options, marker, TimeProvider.System, NullLoggerFactory.Instance, meter);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int connections = 0;
        client.Connected += () => (Interlocked.Increment(ref connections) == 1 ? first : second).TrySetResult();
        marker.Update(true);

        using var watching = new CancellationTokenSource();
        Task watch = Task.Run(async () =>
        {
            await foreach (var _ in client.WatchAsync(watching.Token))
            {
            }
        });
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Off, then on again: a second connection is made only because the first one was closed.
        marker.Update(false);
        marker.Update(true);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await watching.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch);
    }

    private static string MarkerOf(ControlHostFixture host) => Path.Combine(host.Services.GetRequiredService<ControlOptions>().DataDirectory, "ai", "run");
}
