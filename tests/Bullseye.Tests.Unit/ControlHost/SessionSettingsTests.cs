using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>"Sign out after inactivity" (<c>sessions.idle_limit</c>) and "Longest session" (<c>sessions.longest</c>): global only.</summary>
public sealed class SessionSettingsTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 19, 8, 0, 0, TimeSpan.Zero));
    private readonly ControlDatabase _database;
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly SettingsStore _store;

    public SessionSettingsTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _store = new SettingsStore(_database, _time, _meter);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private SettingsSaveResult Save(string json) =>
        _store.UpdateGlobal(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!);

    [Fact]
    public void The_defaults_are_the_limits_sessions_had_before_they_were_settings()
    {
        EffectiveSettings d = BuiltInDefaults.Settings;

        Assert.Equal((TimeSpan.FromDays(30), TimeSpan.FromDays(90)), (d.SessionIdleLimit, d.SessionLongest));
        Assert.Equal((AccountStore.SessionIdleLimit, AccountStore.SessionLifetime), (d.SessionIdleLimit, d.SessionLongest));
        ResolvedSettings resolved = _store.ResolveGlobal();
        Assert.Equal(2_592_000d, SettingsCodec.ValueOf(resolved.Settings, SettingPaths.SessionIdleLimit));
        Assert.Equal(7_776_000d, SettingsCodec.ValueOf(resolved.Settings, SettingPaths.SessionLongest));
    }

    [Theory]
    [InlineData(SettingPaths.SessionIdleLimit, "3599")]
    [InlineData(SettingPaths.SessionLongest, "3599")]
    [InlineData(SettingPaths.SessionLongest, "31536001")]
    public void A_value_out_of_range_is_refused_in_words(string path, string value)
    {
        SettingsSaveResult result = Save($$"""{ "{{path}}": {{value}} }""");

        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal((path, "Must be between 1 hour and 365 days."), (problem.Problem.Path, problem.Problem.Message));
    }

    [Theory]
    [InlineData("""{ "sessions.idle_limit": 3600 }""")]
    [InlineData("""{ "sessions.idle_limit": 31536000, "sessions.longest": 31536000 }""")]
    [InlineData("""{ "sessions.longest": 2592000 }""")]
    public void The_ends_of_the_range_are_taken(string json)
    {
        SettingsSaveResult result = Save(json);

        Assert.True(result.IsSaved, string.Join("; ", result.Problems.Select(problem => problem.Problem.Message)));
    }

    [Fact]
    public void Inactivity_longer_than_the_longest_session_is_refused_also_against_the_stored_value()
    {
        Assert.Equal(
            SettingPaths.SessionIdleLimit,
            Assert.Single(Save("""{ "sessions.idle_limit": 8640000 }""").Problems).Problem.Path);

        // The saved ten days of inactivity against five days edited in: both rows say why.
        Assert.True(Save("""{ "sessions.idle_limit": 864000 }""").IsSaved);
        Assert.Equal(
            [
                (SettingPaths.SessionIdleLimit, "Must be at most the longest session (sessions.longest)."),
                (SettingPaths.SessionLongest, "Must be at least the time of inactivity (sessions.idle_limit)."),
            ],
            Save("""{ "sessions.longest": 432000 }""").Problems.Select(problem => (problem.Problem.Path, problem.Problem.Message)).Order());
        // A layer that holds only the longest session is measured against the built-in thirty days.
        Assert.Equal(
            [SettingPaths.SessionLongest],
            SettingsValidator.Validate(SettingsCodec.FromJson("""{ "sessions.longest": 432000 }"""), SettingLayer.Global).Select(problem => problem.Path));

        Assert.True(Save("""{ "sessions.idle_limit": 432000, "sessions.longest": 432000 }""").IsSaved);
        EffectiveSettings saved = _store.ResolveGlobal().Settings;
        Assert.Equal((TimeSpan.FromDays(5), TimeSpan.FromDays(5)), (saved.SessionIdleLimit, saved.SessionLongest));
    }

    [Theory]
    [InlineData("""{ "sessions.idle_limit": 3600 }""", SettingPaths.SessionIdleLimit)]
    [InlineData("""{ "sessions.longest": 15552000 }""", SettingPaths.SessionLongest)]
    public void They_are_global_only(string json, string path)
    {
        SettingsLayer layer = SettingsCodec.FromJson(json);

        Assert.Equal([path], SettingsValidator.Validate(layer, SettingLayer.Camera).Select(problem => problem.Path));
        Assert.Equal([path], SettingsValidator.Validate(layer, SettingLayer.Mode).Select(problem => problem.Path));
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
    }
}
