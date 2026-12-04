using System.Diagnostics;
using System.Runtime.CompilerServices;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A host disposed without a stop (as every test's host is) ends what it started: disposing a host only disposes its services, so a
/// background service ends then only if the container disposes it. One left running on the wall clock keeps the whole host, its
/// database and its routes alive until its timer fires; a full test run kept hundreds of hosts and gigabytes that way.
/// </summary>
public sealed class HostDisposalTests
{
    [Fact]
    public async Task A_service_made_for_the_logs_ends_when_its_container_is_disposed()
    {
        using var directory = new TempDirectory();
        using LogDatabase logs = LogDatabase.Open(Path.Combine(directory.Path, LogDatabase.FileName), TimeProvider.System, NullLogger.Instance);
        var waiting = new WaitsForStop();
        var services = new ServiceCollection();
        services.AddHostedService(_ => new NeedsLogs<WaitsForStop>(logs, () => waiting));
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IHostedService>().StartAsync(CancellationToken.None);

        await provider.DisposeAsync();

        Task ended = waiting.ExecuteTask!;
        Assert.Same(ended, await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(10))));
    }

    [Fact]
    public async Task A_control_host_disposed_without_a_stop_is_let_go()
    {
        WeakReference services = await StartAndDisposeAsync();

        var clock = Stopwatch.StartNew();
        while (services.IsAlive && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (services.IsAlive)
            {
                // What the host's cancelled services still have to run (their last continuations) runs on the pool.
                await Task.Delay(20);
            }
        }

        Assert.False(services.IsAlive, "the disposed host is still held");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> StartAndDisposeAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        var services = new WeakReference(host.Services);
        await host.DisposeAsync();
        return services;
    }

    /// <summary>Waits for its stop and nothing else, as the sweeps do between their passes.</summary>
    private sealed class WaitsForStop : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }
}
