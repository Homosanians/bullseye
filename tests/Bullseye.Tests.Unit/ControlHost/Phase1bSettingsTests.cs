using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The layered settings of accounts and notifications: the camera-offline delay, the public address, how long logs
/// are kept, the box's time and the camera clocks.
/// </summary>
public sealed class Phase1bSettingsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;
    private readonly CameraStore _cameras;
    private readonly Meter _meter;
    private readonly SettingsStore _store;

    public Phase1bSettingsTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _cameras = new CameraStore(_database, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _time);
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

    private SettingsSaveResult SaveGlobal(string path, string jsonValue) =>
        _store.UpdateGlobal(Changes($$"""{ "{{path}}": {{jsonValue}} }"""));

    [Fact]
    public void Each_phase_1b_setting_has_its_default()
    {
        EffectiveSettings d = BuiltInDefaults.Settings;

        Assert.Equal(TimeSpan.FromSeconds(30), d.StreamDownAfter);
        Assert.Null(d.PublicUrl);
        Assert.Equal(365, d.LogsAuditDays);
        Assert.Equal(90, d.LogsEventDays);
        Assert.Equal(7, d.LogsHostDays);
        Assert.Equal(ClockSyncMode.Box, d.ClockSync);
        Assert.Null(d.ClockNtpServer);
        Assert.NotNull(d.TimeZone);
        Assert.Equal(ClockFormat.H24, d.TimeClockFormat);
        Assert.Equal(DateFormat.Dmy, d.TimeDateFormat);

        ResolvedSettings resolved = _store.ResolveGlobal();
        Assert.Equal(30d, SettingsCodec.ValueOf(resolved.Settings, SettingPaths.HealthStreamDownAfter));
        Assert.Null(SettingsCodec.ValueOf(resolved.Settings, SettingPaths.PublicUrl));
        Assert.Null(SettingsCodec.ValueOf(resolved.Settings, SettingPaths.ClockNtpServer));
        Assert.Equal("box", SettingsCodec.ValueOf(resolved.Settings, SettingPaths.ClockSync));
        Assert.Equal("24h", SettingsCodec.ValueOf(resolved.Settings, SettingPaths.TimeClockFormat));
        Assert.Equal("dmy", SettingsCodec.ValueOf(resolved.Settings, SettingPaths.TimeDateFormat));
        Assert.Equal(SettingLayer.Default, resolved.Sources[SettingPaths.HealthStreamDownAfter].Layer);
    }

    [Theory]
    [InlineData(SettingPaths.HealthStreamDownAfter, "9")]
    [InlineData(SettingPaths.HealthStreamDownAfter, "3601")]
    [InlineData(SettingPaths.LogsAuditDays, "29")]
    [InlineData(SettingPaths.LogsAuditDays, "3651")]
    [InlineData(SettingPaths.LogsEventDays, "6")]
    [InlineData(SettingPaths.LogsEventDays, "3651")]
    [InlineData(SettingPaths.LogsHostDays, "0")]
    [InlineData(SettingPaths.LogsHostDays, "31")]
    [InlineData(SettingPaths.PublicUrl, "\"http://x.example\"")]
    [InlineData(SettingPaths.PublicUrl, "\"https://user:pw@x.example\"")]
    [InlineData(SettingPaths.PublicUrl, "\"https://x.example/?a=1\"")]
    [InlineData(SettingPaths.PublicUrl, "\"https://x.example/#f\"")]
    [InlineData(SettingPaths.PublicUrl, "\"x.example\"")]
    [InlineData(SettingPaths.PublicUrl, "\"\"")]
    public void Each_phase_1b_setting_refuses_a_value_out_of_range(string path, string jsonValue)
    {
        SettingsSaveResult result = SaveGlobal(path, jsonValue);

        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal(path, problem.Problem.Path);
        Assert.False(result.IsSaved);

        // A value that may hold a login is never repeated back.
        Assert.DoesNotContain("pw", problem.Problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("31")]
    [InlineData("3650")]
    public void The_server_log_days_say_their_own_range_not_the_shared_one(string jsonValue)
    {
        SettingsSaveResult result = SaveGlobal(SettingPaths.LogsHostDays, jsonValue);

        Assert.Equal("Must be between 1 and 30 days.", Assert.Single(result.Problems).Problem.Message);
    }

    [Theory]
    [InlineData(SettingPaths.HealthStreamDownAfter, "10")]
    [InlineData(SettingPaths.HealthStreamDownAfter, "3600")]
    [InlineData(SettingPaths.LogsAuditDays, "30")]
    [InlineData(SettingPaths.LogsAuditDays, "3650")]
    [InlineData(SettingPaths.LogsEventDays, "7")]
    [InlineData(SettingPaths.LogsEventDays, "3650")]
    [InlineData(SettingPaths.LogsHostDays, "1")]
    [InlineData(SettingPaths.LogsHostDays, "30")]
    [InlineData(SettingPaths.PublicUrl, "\"https://nvr.example\"")]
    [InlineData(SettingPaths.PublicUrl, "\"https://nvr.example:8443/bullseye\"")]
    public void Each_phase_1b_setting_takes_the_ends_of_its_range(string path, string jsonValue)
    {
        SettingsSaveResult result = SaveGlobal(path, jsonValue);

        Assert.True(result.IsSaved, string.Join("; ", result.Problems.Select(problem => problem.Problem.Message)));
    }

    [Fact]
    public void A_camera_override_of_offline_after_beats_the_global_value()
    {
        AddCamera("gate");
        AddCamera("yard");
        Assert.True(SaveGlobal(SettingPaths.HealthStreamDownAfter, "120").IsSaved);
        Assert.True(_store.UpdateCamera("gate", Changes("""{ "health.stream_down_after": 30 }""")).IsSaved);

        ResolvedSettings gate = _store.Resolve("gate");
        ResolvedSettings yard = _store.Resolve("yard");

        Assert.Equal((TimeSpan.FromSeconds(30), SettingLayer.Camera), (gate.Settings.StreamDownAfter, gate.Sources[SettingPaths.HealthStreamDownAfter].Layer));
        Assert.Equal((TimeSpan.FromSeconds(120), SettingLayer.Global), (yard.Settings.StreamDownAfter, yard.Sources[SettingPaths.HealthStreamDownAfter].Layer));
    }

    [Theory]
    [InlineData("""{ "network.public_url": "https://nvr.example" }""", SettingPaths.PublicUrl)]
    [InlineData("""{ "logs.audit_days": 90 }""", SettingPaths.LogsAuditDays)]
    [InlineData("""{ "logs.event_days": 30 }""", SettingPaths.LogsEventDays)]
    [InlineData("""{ "logs.host_days": 7 }""", SettingPaths.LogsHostDays)]
    [InlineData("""{ "clock.ntp_server": "ntp.example" }""", SettingPaths.ClockNtpServer)]
    [InlineData("""{ "time.zone": "UTC" }""", SettingPaths.TimeZone)]
    [InlineData("""{ "time.clock_format": "12h" }""", SettingPaths.TimeClockFormat)]
    [InlineData("""{ "time.date_format": "ymd" }""", SettingPaths.TimeDateFormat)]
    public void Global_only_settings_cannot_be_set_on_a_camera(string json, string path)
    {
        AddCamera("gate");

        SettingsSaveResult result = _store.UpdateCamera("gate", Changes(json));

        Assert.False(result.IsSaved);
        Assert.Equal([path], result.Problems.Select(problem => problem.Problem.Path));

        // The validator says the same for the layer itself, at the camera and the mode level.
        SettingsLayer layer = SettingsCodec.FromJson(json);
        Assert.Equal([path], SettingsValidator.Validate(layer, SettingLayer.Camera).Select(problem => problem.Path));
        Assert.Equal([path], SettingsValidator.Validate(layer, SettingLayer.Mode).Select(problem => problem.Path));
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
    }

    [Fact]
    public void No_phase_1b_setting_has_a_mode_level()
    {
        string[] paths =
        [
            SettingPaths.HealthStreamDownAfter, SettingPaths.PublicUrl, SettingPaths.LogsAuditDays, SettingPaths.LogsEventDays, SettingPaths.LogsHostDays,
            SettingPaths.ClockSync, SettingPaths.ClockNtpServer, SettingPaths.TimeZone, SettingPaths.TimeClockFormat, SettingPaths.TimeDateFormat,
        ];

        Assert.All(paths, path => Assert.False(SettingCatalog.All.Single(info => info.Path == path).AllowedAt(SettingLayer.Mode), path));
    }

    [Theory]
    [InlineData("https://nvr.example/", "https://nvr.example")]
    [InlineData("https://nvr.example", "https://nvr.example")]
    [InlineData("https://nvr.example/bullseye", "https://nvr.example/bullseye")]
    [InlineData("https://nvr.example/bullseye/", "https://nvr.example/bullseye")]
    public void A_public_url_is_stored_without_a_trailing_slash(string given, string stored)
    {
        Assert.True(SaveGlobal(SettingPaths.PublicUrl, JsonSerializer.Serialize(given)).IsSaved);

        Assert.Equal(stored, _store.Global().PublicUrl);
        ResolvedSettings resolved = _store.ResolveGlobal();
        Assert.Equal(new Uri(stored), resolved.Settings.PublicUrl);
        Assert.Equal(stored, SettingsCodec.ValueOf(resolved.Settings, SettingPaths.PublicUrl));
    }

    [Fact]
    public void An_ntp_server_can_be_unset_again()
    {
        Assert.True(SaveGlobal(SettingPaths.ClockNtpServer, "\"ntp.example\"").IsSaved);
        Assert.True(_store.UpdateGlobal(Changes("{}"), [SettingPaths.ClockNtpServer]).IsSaved);

        Assert.Null(_store.ResolveGlobal().Settings.ClockNtpServer);
        Assert.Null(_store.Global().ClockNtpServer);
    }

    [Fact]
    public void A_public_url_can_be_unset_again()
    {
        Assert.True(SaveGlobal(SettingPaths.PublicUrl, "\"https://nvr.example\"").IsSaved);
        Assert.True(_store.UpdateGlobal(Changes("{}"), [SettingPaths.PublicUrl]).IsSaved);

        Assert.Null(_store.ResolveGlobal().Settings.PublicUrl);
        Assert.Null(_store.Global().PublicUrl);
    }

    [Fact]
    public void A_camera_override_of_clock_sync_beats_the_global_value_and_the_other_time_settings_are_global_only()
    {
        AddCamera("gate");
        AddCamera("yard");
        Assert.True(SaveGlobal(SettingPaths.ClockSync, "\"ntp\"").IsSaved);
        Assert.True(_store.UpdateCamera("gate", Changes("""{ "clock.sync": "off" }""")).IsSaved);

        ResolvedSettings gate = _store.Resolve("gate");
        ResolvedSettings yard = _store.Resolve("yard");

        Assert.Equal((ClockSyncMode.Off, SettingLayer.Camera), (gate.Settings.ClockSync, gate.Sources[SettingPaths.ClockSync].Layer));
        Assert.Equal((ClockSyncMode.Ntp, SettingLayer.Global), (yard.Settings.ClockSync, yard.Sources[SettingPaths.ClockSync].Layer));

        SettingInfo[] others = [.. new[] { SettingCatalog.ClockNtpServer, SettingCatalog.TimeZone, SettingCatalog.TimeClockFormat, SettingCatalog.TimeDateFormat }];
        Assert.All(others, info =>
        {
            Assert.True(info.AllowedAt(SettingLayer.Global), info.Path);
            Assert.False(info.AllowedAt(SettingLayer.Camera), info.Path);
        });
    }

    [Theory]
    [InlineData(SettingPaths.ClockSync, "\"auto\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"ntp://x.example\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"x.example:123\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"user@x.example\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"x.example/path\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"300.1.1.1\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\" x.example\"")]
    [InlineData(SettingPaths.TimeZone, "\"Mars/Base\"")]
    [InlineData(SettingPaths.TimeZone, "\"Pacific Standard Time\"")]
    [InlineData(SettingPaths.TimeZone, "\"posix/Europe/Berlin\"")]
    [InlineData(SettingPaths.TimeZone, "\"\"")]
    [InlineData(SettingPaths.TimeClockFormat, "\"36h\"")]
    [InlineData(SettingPaths.TimeDateFormat, "\"dd-mm\"")]
    public void The_clock_settings_refuse_what_is_not_a_choice_or_a_host(string path, string jsonValue)
    {
        SettingsSaveResult result = SaveGlobal(path, jsonValue);

        Assert.False(result.IsSaved);
        Assert.Equal(path, Assert.Single(result.Problems).Problem.Path);
    }

    [Theory]
    [InlineData(SettingPaths.ClockSync, "\"box\"")]
    [InlineData(SettingPaths.ClockSync, "\"off\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"pool.ntp.org\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"192.0.2.7\"")]
    [InlineData(SettingPaths.ClockNtpServer, "\"2001:db8::7\"")]
    [InlineData(SettingPaths.TimeZone, "\"Europe/Berlin\"")]
    [InlineData(SettingPaths.TimeZone, "\"UTC\"")]
    [InlineData(SettingPaths.TimeClockFormat, "\"12h\"")]
    [InlineData(SettingPaths.TimeDateFormat, "\"ymd\"")]
    public void The_clock_settings_take_a_choice_or_a_host(string path, string jsonValue)
    {
        SettingsSaveResult result = SaveGlobal(path, jsonValue);

        Assert.True(result.IsSaved, string.Join("; ", result.Problems.Select(problem => problem.Problem.Message)));
    }

    [Fact]
    public void A_time_zone_is_resolved_to_its_zone_and_shown_by_its_name()
    {
        Assert.True(SaveGlobal(SettingPaths.TimeZone, "\"Asia/Tokyo\"").IsSaved);

        EffectiveSettings settings = _store.ResolveGlobal().Settings;

        Assert.Equal(TimeSpan.FromHours(9), settings.TimeZone.BaseUtcOffset);
        Assert.Equal("Asia/Tokyo", SettingsCodec.ValueOf(settings, SettingPaths.TimeZone));
    }

    [Fact]
    public void The_time_zone_default_is_the_containers_zone_and_falls_back_to_utc()
    {
        TimeZoneInfo tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        TimeZoneInfo nameless = TimeZoneInfo.CreateCustomTimeZone("Container/Nowhere", TimeSpan.FromHours(3), "Nowhere", "Nowhere");

        Assert.Equal(tokyo.BaseUtcOffset, SettingTimeZones.ContainerZoneOrUtc(tokyo).BaseUtcOffset);
        Assert.Equal(TimeZoneInfo.Utc, SettingTimeZones.ContainerZoneOrUtc(nameless));
        Assert.Equal(TimeZoneInfo.Utc, SettingTimeZones.ContainerZoneOrUtc(TimeZoneInfo.Utc));

        // The shipped default is one of the two: the machine's zone, else UTC.
        Assert.Equal(SettingTimeZones.ContainerZoneOrUtc(TimeZoneInfo.Local), BuiltInDefaults.Settings.TimeZone);
    }

    [Fact]
    public void A_stored_time_zone_the_system_no_longer_knows_falls_back_to_the_default()
    {
        SettingsLayer global = SettingsLayer.Empty with { TimeZone = "Mars/Base" };

        ResolvedSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, global);

        Assert.Equal(BuiltInDefaults.Settings.TimeZone, resolved.Settings.TimeZone);
    }

    [Fact]
    public void None_of_these_settings_takes_a_configuration_version()
    {
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.UpdateGlobal(Changes("""
            { "health.stream_down_after": 45, "network.public_url": "https://nvr.example", "logs.audit_days": 90, "logs.event_days": 30, "logs.host_days": 14,
              "clock.sync": "ntp", "clock.ntp_server": "ntp.example", "time.zone": "Asia/Tokyo", "time.clock_format": "12h", "time.date_format": "mdy" }
            """));

        Assert.True(result.IsSaved, string.Join("; ", result.Problems.Select(problem => problem.Problem.Message)));
        Assert.Null(result.ConfigVersion);
        Assert.Equal(version, _database.ConfigVersion);
        Assert.Equal(10, result.Changes.Count);
    }
}
