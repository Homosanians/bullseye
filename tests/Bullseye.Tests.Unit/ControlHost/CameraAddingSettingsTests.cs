using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The settings for adding cameras: certificate trust and the search strategy.</summary>
public sealed class CameraAddingSettingsTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;
    private readonly CameraStore _cameras;
    private readonly Meter _meter;
    private readonly SettingsStore _store;

    public CameraAddingSettingsTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _cameras = new CameraStore(_database, new SecretBox(Key, SecretPurposes.CameraCredential), _time);
        _meter = new Meter("Bullseye.Control");
        _store = new SettingsStore(_database, _time, _meter);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private void AddCamera(string id) =>
        _cameras.Add(
            new CameraRecord(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, Now),
            new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://192.0.2.10/{id}"), null));

    private static Dictionary<string, JsonElement> Changes(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void Certificate_trust_is_set_globally_or_per_camera_but_not_by_a_mode()
    {
        var layer = new SettingsLayer { TlsTrust = CameraTlsTrust.RequireTrusted };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Camera));
        Assert.Equal([SettingPaths.TlsTrust], SettingsValidator.Validate(layer, SettingLayer.Mode).Select(problem => problem.Path));
        Assert.Equal([SettingPaths.TlsTrust], SettingsValidator.Validate(new SettingsLayer { TlsTrust = (CameraTlsTrust)7 }, SettingLayer.Global).Select(problem => problem.Path));
    }

    [Theory]
    [InlineData(SettingLayer.Camera)]
    [InlineData(SettingLayer.Mode)]
    public void The_search_strategy_is_global_only(SettingLayer level)
    {
        var layer = new SettingsLayer { Multicast = false, NetworkScan = true, NetworkScanRange = "192.168.1.0/24" };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        Assert.Equal(
            [SettingPaths.Multicast, SettingPaths.NetworkScan, SettingPaths.NetworkScanRange],
            SettingsValidator.Validate(layer, level).Select(problem => problem.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_camera_overrides_the_global_certificate_trust_and_inherits_it_otherwise()
    {
        AddCamera("gate");
        AddCamera("yard");
        Assert.True(_store.UpdateGlobal(Changes("""{ "cameras.tls_trust": "require_trusted" }""")).IsSaved);
        Assert.True(_store.UpdateCamera("gate", Changes("""{ "cameras.tls_trust": "trust_on_first_use" }""")).IsSaved);

        ResolvedSettings gate = _store.Resolve("gate");
        ResolvedSettings yard = _store.Resolve("yard");

        Assert.Equal((CameraTlsTrust.TrustOnFirstUse, SettingLayer.Camera), (gate.Settings.TlsTrust, gate.Sources[SettingPaths.TlsTrust].Layer));
        Assert.Equal((CameraTlsTrust.RequireTrusted, SettingLayer.Global), (yard.Settings.TlsTrust, yard.Sources[SettingPaths.TlsTrust].Layer));
    }

    [Fact]
    public void A_camera_cannot_have_its_own_search_strategy()
    {
        AddCamera("gate");

        SettingsSaveResult result = _store.UpdateCamera("gate", Changes("""{ "discovery.multicast": false }"""));

        Assert.Equal([SettingPaths.Multicast], result.Problems.Select(problem => problem.Problem.Path));
    }

    [Fact]
    public void None_of_these_settings_takes_a_configuration_version()
    {
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.UpdateGlobal(Changes("""
            { "cameras.tls_trust": "require_trusted", "discovery.multicast": false, "discovery.network_scan": true, "discovery.network_scan_range": "10.1.2.0/23" }
            """));

        Assert.True(result.IsSaved);
        Assert.Null(result.ConfigVersion);
        Assert.Equal(version, _database.ConfigVersion);
        Assert.Equal(4, result.Changes.Count);
        EffectiveSettings settings = _store.ResolveGlobal().Settings;
        Assert.Equal((CameraTlsTrust.RequireTrusted, false, true, "10.1.2.0/23"), (settings.TlsTrust, settings.Multicast, settings.NetworkScan, settings.NetworkScanRange));
    }

    [Theory]
    [InlineData("192.168.1.0/24")]
    [InlineData("10.0.4.0/22")]
    [InlineData("10.0.0.0/16")]
    [InlineData("192.168.1.0/24,192.168.2.0/24")]
    [InlineData("172.16.9.0/32")]
    [InlineData("192.168.1.7")]
    [InlineData("")]
    public void A_scan_range_the_scan_takes_is_saved(string range)
    {
        SettingsSaveResult result = _store.UpdateGlobal(Changes($$"""{ "discovery.network_scan_range": "{{range}}" }"""));

        Assert.True(result.IsSaved, string.Join("; ", result.Problems.Select(problem => problem.Problem.Message)));
        Assert.Equal(range, _store.Global().NetworkScanRange);
    }

    [Theory]
    [InlineData("10.0.0.0/15")]
    [InlineData("192.168.1.0/24,8.8.8.0/24")]
    [InlineData("10.0.0.0/16,192.168.0.0/16")]
    [InlineData("8.8.8.0/24")]
    [InlineData("127.0.0.0/24")]
    [InlineData("169.254.1.0/24")]
    [InlineData("fd00::/120")]
    [InlineData("192.168.1.0/33")]
    [InlineData("not-a-network")]
    [InlineData(" 10.9.8.0/24")]
    public void A_scan_range_the_scan_would_refuse_is_refused_without_repeating_it(string range)
    {
        SettingsSaveResult result = _store.UpdateGlobal(Changes($$"""{ "discovery.network_scan_range": "{{range}}" }"""));

        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal(SettingPaths.NetworkScanRange, problem.Problem.Path);
        Assert.DoesNotContain(range.Trim(), problem.Problem.Message, StringComparison.Ordinal);
        Assert.Equal(string.Empty, _store.ResolveGlobal().Settings.NetworkScanRange);
    }

    [Fact]
    public void Certificate_trust_has_two_values_and_no_accept_any()
    {
        Assert.Equal([CameraTlsTrust.TrustOnFirstUse, CameraTlsTrust.RequireTrusted], Enum.GetValues<CameraTlsTrust>());
        Assert.False(_store.UpdateGlobal(Changes("""{ "cameras.tls_trust": "accept_any" }""")).IsSaved);
    }
}
