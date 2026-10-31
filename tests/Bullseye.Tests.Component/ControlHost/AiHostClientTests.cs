using System.Diagnostics.Metrics;
using System.Globalization;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Component.AiHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component.ControlHost;

/// <summary>
/// The control host's client against a real AI host on a Unix socket in a temporary directory, with the kernel's own word about the peer
/// (<c>SO_PEERCRED</c>): both ends are this process, so the supervisor's pid file names it. Linux only.
/// </summary>
public sealed class AiHostClientTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bc-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Meter _meter = new("test.ai.client");

    public void Dispose()
    {
        _meter.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Cleaned later.
        }
    }

    [LinuxFact]
    public async Task The_client_reconnects_and_watches_again_after_the_ai_host_restarts()
    {
        Directory.CreateDirectory(_root);
        string pidFile = Path.Combine(_root, "bullseye-ai.pid");
        await File.WriteAllTextAsync(pidFile, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        var options = new ControlOptions
        {
            DataDirectory = Path.Combine(_root, "control"),
            KeyDirectory = Path.Combine(_root, "keys"),
            AiSocketPath = Path.Combine(_root, "run", "ai.sock"),
            AiPidFile = pidFile,
        };
        var marker = new AnalysisSupervisorMarker(null, NullLogger.Instance);
        marker.Update(true);
        await using var client = new AiHostClient(options, marker, TimeProvider.System, NullLoggerFactory.Instance, _meter);
        int connections = 0;
        client.Connected += () => Interlocked.Increment(ref connections);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using IAsyncEnumerator<AnalysisResult> results = client.WatchAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);

        WebApplication first = await StartAiHostAsync();
        Offer(first, "before");
        Assert.True(await results.MoveNextAsync());
        Assert.Equal("before", results.Current.Motion.CameraId);
        await first.StopAsync();
        await first.DisposeAsync();

        // Any socket file the first host left behind goes first: what is tested is the client, not how Kestrel cleans up.
        File.Delete(Path.Combine(_root, "run", "ai.sock"));
        await using WebApplication second = await StartAiHostAsync();
        Offer(second, "after");
        Assert.True(await results.MoveNextAsync());
        Assert.Equal("after", results.Current.Motion.CameraId);
        Assert.True(Volatile.Read(ref connections) >= 2);
        await second.StopAsync();
    }

    private async Task<WebApplication> StartAiHostAsync()
    {
        var options = new AiHostOptions
        {
            DataDirectory = Path.Combine(_root, "ai"),
            KeyDirectory = Path.Combine(_root, "keys"),
            SocketPath = Path.Combine(_root, "run", "ai.sock"),
            FeedOff = true,
            ControlPid = () => Environment.ProcessId,
            LogLevel = Microsoft.Extensions.Logging.LogLevel.Warning,
        };
        WebApplication app = AiComposition.Build(options, console: TextWriter.Null);
        await app.StartAsync();
        return app;
    }

    private static void Offer(WebApplication app, string camera) =>
        app.Services.GetRequiredService<ResultQueue>().Offer(new AnalysisResult { Motion = new MotionChange { CameraId = camera, Started = true, AtUnixMs = 1 } });
}
