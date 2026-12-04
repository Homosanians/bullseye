using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The retention strategy upgrade: a box that set a number of days before the strategy existed keeps fixed days; every other box gets the
/// automatic retention.
/// </summary>
public sealed class RetentionUpgradeTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _database;
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly SettingsStore _store;

    public RetentionUpgradeTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _store = new SettingsStore(_database, TimeProvider.System, _meter);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    [Theory]
    [InlineData("total")]
    [InlineData("tiered")]
    [InlineData("high")]
    public void A_box_that_set_any_of_the_days_is_kept_on_fixed_days(string which)
    {
        SettingsLayer layer = which switch
        {
            "total" => new() { RetentionTotalDays = 14 },
            "tiered" => new() { RetentionTiered = false },
            "high" => new() { RetentionHighQualityDays = 7 },
            _ => throw new ArgumentOutOfRangeException(nameof(which)),
        };
        _store.SaveGlobal(layer);

        Assert.True(_store.KeepStoredDays());

        Assert.Equal(RetentionStrategy.Days, _store.ResolveGlobal().Settings.RetentionStrategy);
        Assert.Equal(RetentionStrategy.Days, _store.Global().RetentionStrategy);
    }

    [Fact]
    public void A_new_box_and_a_box_that_never_set_days_get_the_automatic_retention()
    {
        Assert.False(_store.KeepStoredDays());
        _store.SaveGlobal(new SettingsLayer { SpaceLimitPercent = 80, RetentionHighQualityShare = 40 });

        Assert.False(_store.KeepStoredDays());

        Assert.Equal(RetentionStrategy.Space, _store.ResolveGlobal().Settings.RetentionStrategy);
        Assert.Null(_store.Global().RetentionStrategy);
    }

    [Fact]
    public void A_strategy_that_is_stored_is_never_changed_and_the_upgrade_runs_once()
    {
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14, RetentionStrategy = RetentionStrategy.Space });

        Assert.False(_store.KeepStoredDays());
        Assert.Equal(RetentionStrategy.Space, _store.Global().RetentionStrategy);

        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });
        Assert.True(_store.KeepStoredDays());
        Assert.False(_store.KeepStoredDays());
    }
}
