using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// A model sent or taken out changes what a module loads (the admin chose another model in the library, 2026-11-16): models already
/// loaded are dropped, at once when idle and when its job ends when one runs, so the next job loads what the cache holds now.
/// </summary>
public sealed class Tier2ModelsChangedTests : IDisposable
{
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeTier2Family _family = new("smart_search", "appearance");
    private readonly Tier2ModelPool _pool;

    public Tier2ModelsChangedTests() =>
        _pool = new Tier2ModelPool([_family], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);

    public void Dispose() => _pool.Dispose();

    [Fact]
    public void Idle_models_are_dropped_at_once_and_loaded_again_by_the_next_job()
    {
        Run();
        Assert.Equal((1, 0), (_family.Loads, _family.Unloads));

        _pool.ModelsChanged();
        Assert.Equal(1, _family.Unloads);

        Run();
        Assert.Equal(2, _family.Loads);
    }

    [Fact]
    public void Models_a_job_runs_on_are_dropped_when_it_ends()
    {
        (Tier2ModelPool.Lease? lease, _) = _pool.TryTake("smart_search");
        Assert.NotNull(lease);
        lease.Models(CancellationToken.None);

        _pool.ModelsChanged();
        Assert.Equal(0, _family.Unloads);

        lease.Dispose();
        Assert.Equal(1, _family.Unloads);

        Run();
        Assert.Equal(2, _family.Loads);
    }

    private void Run()
    {
        (Tier2ModelPool.Lease? lease, _) = _pool.TryTake("smart_search");
        Assert.NotNull(lease);
        using (lease)
        {
            lease.Models(CancellationToken.None);
        }
    }
}
