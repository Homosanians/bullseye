using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SettingsStoreTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;
    private readonly CameraStore _cameras;
    private readonly Meter _meter;
    private readonly SettingsStore _store;

    public SettingsStoreTests()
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

    private long AddCamera(string id)
    {
        var camera = new CameraRecord(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, Now);
        return _cameras.Add(camera, new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://192.0.2.10/{id}"), null));
    }

    private static Dictionary<string, JsonElement> Changes(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private string? StoredJson(string scope)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM settings WHERE scope = $scope;";
        command.Parameters.AddWithValue("$scope", scope);
        return command.ExecuteScalar() as string;
    }

    private void Run(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    [Fact]
    public void Nothing_stored_is_an_empty_layer_and_resolves_to_the_defaults()
    {
        Assert.Equal(SettingsLayer.Empty, _store.Global());
        Assert.Equal(SettingsLayer.Empty, _store.Camera("gate"));
        Assert.Empty(_store.Cameras());
        ResolvedSettings resolved = _store.Resolve("gate");
        Assert.Equal(30, resolved.Settings.RetentionTotalDays);
        Assert.Equal(new SettingSource(SettingLayer.Default, SettingPaths.RetentionTotalDays), resolved.Sources[SettingPaths.RetentionTotalDays]);
    }

    [Fact]
    public void A_saved_layer_is_read_back_and_a_change_the_recorder_must_hear_takes_a_configuration_version()
    {
        AddCamera("gate");

        SettingsSaveResult first = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14, SpaceLimitPercent = 80 });
        SettingsSaveResult second = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90 });
        SettingsSaveResult third = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 7, SpaceLimitPercent = 80 });

        Assert.True(first.IsSaved);
        Assert.Equal([2L, 3L, 4L], [first.ConfigVersion, second.ConfigVersion, third.ConfigVersion]);
        Assert.Equal(4, _database.ConfigVersion);
        Assert.Equal(7, _store.Global().RetentionTotalDays);
        Assert.Equal(90, _store.Camera("gate").RetentionTotalDays);
        Assert.Equal(["gate"], _store.Cameras().Keys);
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 7, SpaceLimitPercent = 80 }, third.Layer);
    }

    [Fact]
    public void The_layer_is_stored_as_the_same_text_every_time()
    {
        _store.SaveGlobal(new SettingsLayer { SpaceLimitPercent = 80, RetentionTotalDays = 14, SlowDiskPriority = SlowDiskPriority.Equal });

        Assert.Equal("""{"retention.total_days":14,"storage.space_limit_percent":80,"storage.slow_disk_priority":"equal"}""", StoredJson(SettingsStore.GlobalScope));
    }

    [Fact]
    public void Saving_what_is_stored_already_writes_nothing_and_takes_no_version()
    {
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });
        long version = _database.ConfigVersion;

        SettingsSaveResult again = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });

        Assert.True(again.IsSaved);
        Assert.Null(again.ConfigVersion);
        Assert.Empty(again.Changes);
        Assert.Equal(version, _database.ConfigVersion);
    }

    [Fact]
    public void A_layer_that_changes_nothing_the_recorder_hears_is_stored_without_a_version()
    {
        // 30 days is what the defaults say already: the stored layer changes, what is resolved does not.
        SettingsSaveResult result = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 30 });

        Assert.True(result.IsSaved);
        Assert.Null(result.ConfigVersion);
        Assert.Equal(30, _store.Global().RetentionTotalDays);
        Assert.Equal(0, _database.ConfigVersion);
    }

    [Fact]
    public void A_layer_with_a_problem_changes_nothing_and_every_problem_is_returned_with_its_path()
    {
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 0, SpaceLimitPercent = 101 });

        Assert.False(result.IsSaved);
        Assert.Null(result.ConfigVersion);
        Assert.Equal(
            [SettingPaths.RetentionTotalDays, SettingPaths.SpaceLimitPercent],
            result.Problems.Select(problem => problem.Problem.Path).Order());
        Assert.All(result.Problems, problem => Assert.Null(problem.CameraId));
        Assert.Equal(14, _store.Global().RetentionTotalDays);
        Assert.Equal(version, _database.ConfigVersion);
    }

    [Fact]
    public void A_setting_on_a_level_it_does_not_belong_to_is_a_problem_naming_the_camera()
    {
        AddCamera("gate");

        SettingsSaveResult result = _store.SaveCamera("gate", new SettingsLayer { SegmentLength = TimeSpan.FromSeconds(30) });

        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal(("gate", SettingPaths.SegmentLength), (problem.CameraId, problem.Problem.Path));
        Assert.Empty(_store.Cameras());
    }

    [Fact]
    public void A_global_change_that_makes_a_camera_invalid_is_refused_and_names_the_camera()
    {
        AddCamera("gate");
        AddCamera("yard");
        _store.SaveCamera("gate", new SettingsLayer { Streams = RecordedStreams.Main });
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.SaveGlobal(new SettingsLayer { RetentionTiered = true });

        Assert.False(result.IsSaved);
        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal(("gate", SettingPaths.RetentionTiered), (problem.CameraId, problem.Problem.Path));
        Assert.NotEmpty(problem.Problem.Sources!);
        Assert.Equal(SettingsLayer.Empty, _store.Global());
        Assert.Equal(version, _database.ConfigVersion);
    }

    [Fact]
    public void A_camera_change_that_breaks_a_rule_against_the_global_layer_is_refused()
    {
        AddCamera("gate");
        _store.SaveGlobal(new SettingsLayer { RetentionTiered = true, RetentionHighQualityDays = 7 });

        SettingsSaveResult result = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 3 });

        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal(("gate", SettingPaths.RetentionHighQualityDays), (problem.CameraId, problem.Problem.Path));
        Assert.Empty(_store.Cameras());
    }

    [Fact]
    public void A_problem_a_layer_already_had_elsewhere_does_not_stop_a_save_that_did_not_cause_it()
    {
        AddCamera("gate");
        AddCamera("yard");
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:yard', '{\"retention.total_days\":0}', 0);");

        SettingsSaveResult result = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 5 });

        Assert.True(result.IsSaved);
        Assert.Equal(5, _store.Camera("gate").RetentionTotalDays);
    }

    [Fact]
    public void A_stored_global_value_of_a_setting_now_per_camera_only_is_dropped_by_the_next_global_update()
    {
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{\"ptz.move_mode\":\"fov\",\"retention.total_days\":14}', 0);");

        SettingsSaveResult result = _store.UpdateGlobal(Changes("""{"retention.total_days":10}"""));

        Assert.True(result.IsSaved);
        Assert.Equal("""{"retention.total_days":10}""", StoredJson(SettingsStore.GlobalScope));
    }

    [Fact]
    public void A_move_mode_is_refused_at_the_global_level_and_kept_on_a_camera()
    {
        AddCamera("gate");

        SettingsSaveResult global = _store.UpdateGlobal(Changes("""{"ptz.move_mode":"fov"}"""));
        SettingsSaveResult camera = _store.UpdateCamera("gate", Changes("""{"ptz.move_mode":"fov"}"""));

        Assert.Equal(SettingPaths.PtzMoveMode, Assert.Single(global.Problems).Problem.Path);
        Assert.True(camera.IsSaved);
        Assert.Equal(PtzMoveMode.Fov, _store.Camera("gate").PtzMoveMode);
    }

    [Fact]
    public void A_camera_stored_with_the_removed_generic_move_mode_reads_as_no_value_with_nothing_unreadable_and_loses_it_at_the_next_save()
    {
        AddCamera("gate");
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:gate', '{\"ptz.move_mode\":\"generic\",\"retention.total_days\":14}', 0);");

        Assert.Null(_store.Camera("gate").PtzMoveMode);
        Assert.Equal(14, _store.Camera("gate").RetentionTotalDays);
        Assert.Empty(_store.Snapshot().Unreadable);

        SettingsSaveResult saved = _store.UpdateCamera("gate", Changes("""{"retention.total_days":10}"""));

        Assert.True(saved.IsSaved);
        Assert.Equal("""{"retention.total_days":10}""", StoredJson("camera:gate"));
    }

    [Fact]
    public void A_new_save_of_the_removed_generic_move_mode_is_refused()
    {
        AddCamera("gate");

        SettingsSaveResult camera = _store.UpdateCamera("gate", Changes("""{"ptz.move_mode":"generic"}"""));

        Assert.False(camera.IsSaved);
        Assert.Equal(SettingPaths.PtzMoveMode, Assert.Single(camera.Problems).Problem.Path);
        Assert.Null(_store.Camera("gate").PtzMoveMode);
    }

    [Fact]
    public void Events_only_is_saved_globally_and_per_camera_with_the_cameras_own_mode_beating_the_global_one()
    {
        AddCamera("gate");
        AddCamera("yard");

        SettingsSaveResult global = _store.SaveGlobal(new SettingsLayer { Mode = RecordingMode.EventsOnly, HoldWindow = TimeSpan.FromMinutes(15) });
        SettingsSaveResult camera = _store.SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.Always });
        SettingsSaveResult yard = _store.SaveCamera("yard", new SettingsLayer { Mode = RecordingMode.EventsOnly, HoldWindow = TimeSpan.FromMinutes(5) });

        Assert.True(global.IsSaved && camera.IsSaved && yard.IsSaved);
        StoredSettings stored = _store.Snapshot();
        Assert.Equal(RecordingMode.Always, stored.Resolve("gate").Settings.Mode);
        Assert.Equal((RecordingMode.EventsOnly, TimeSpan.FromMinutes(5)), (stored.Resolve("yard").Settings.Mode, stored.Resolve("yard").Settings.HoldWindow));
        Assert.Equal((RecordingMode.EventsOnly, TimeSpan.FromMinutes(15)), (stored.ResolveGlobal().Settings.Mode, stored.ResolveGlobal().Settings.HoldWindow));
    }

    [Fact]
    public void Settings_of_a_camera_that_does_not_exist_are_refused()
    {
        SettingsSaveResult result = _store.SaveCamera("ghost", new SettingsLayer { RetentionTotalDays = 5 });

        InstallationProblem problem = Assert.Single(result.Problems);
        Assert.Equal("ghost", problem.CameraId);
        Assert.Empty(_store.Cameras());
    }

    [Fact]
    public void Saving_an_empty_layer_for_a_camera_removes_its_overrides_and_the_recorder_hears_of_it()
    {
        AddCamera("gate");
        _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90 });
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.SaveCamera("gate", SettingsLayer.Empty);

        Assert.Equal(version + 1, result.ConfigVersion);
        Assert.Empty(_store.Cameras());
        Assert.Equal("{}", StoredJson("camera:gate"));
        Assert.Equal(30, _store.Resolve("gate").Settings.RetentionTotalDays);
    }

    [Fact]
    public void A_change_reports_which_sessions_it_restarts()
    {
        AddCamera("gate");

        SettingsSaveResult result = _store.SaveCamera("gate", new SettingsLayer { Streams = RecordedStreams.Main, RetentionTotalDays = 3 });

        Assert.Contains(result.Changes, change => change.CameraId == "gate" && change.Change.Path == SettingPaths.Streams && change.Change.Impact == ChangeImpact.RestartsSession);
        Assert.Contains(result.Changes, change => change.CameraId == "gate" && change.Change.Path == SettingPaths.RetentionTotalDays && change.Change.Impact == ChangeImpact.Live);
    }

    [Fact]
    public void The_resolved_settings_say_where_each_value_came_from()
    {
        AddCamera("gate");
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14, SpaceLimitBytes = 5_000_000_000 });
        _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90, RetentionMaxDays = OptionalValue.Unset<int>() });

        ResolvedSettings gate = _store.Resolve("gate");
        ResolvedSettings global = _store.ResolveGlobal();

        Assert.Equal(90, gate.Settings.RetentionTotalDays);
        Assert.Equal(SettingLayer.Camera, gate.Sources[SettingPaths.RetentionTotalDays].Layer);
        Assert.Equal(SettingLayer.Global, gate.Sources[SettingPaths.SpaceLimitBytes].Layer);
        Assert.Equal(SettingLayer.Camera, gate.Sources[SettingPaths.RetentionMaxDays].Layer);
        Assert.Equal(SettingLayer.Default, gate.Sources[SettingPaths.SlowDiskPriority].Layer);
        Assert.Equal(14, global.Settings.RetentionTotalDays);
    }

    [Fact]
    public void An_update_applies_the_changes_to_what_is_stored_and_keeps_the_rest()
    {
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14, SpaceLimitPercent = 80 });

        SettingsSaveResult result = _store.UpdateGlobal(Changes("""{ "retention.total_days": 21, "storage.space_limit_bytes": null }"""));

        Assert.True(result.IsSaved);
        SettingsLayer stored = _store.Global();
        Assert.Equal(21, stored.RetentionTotalDays);
        Assert.Equal(80, stored.SpaceLimitPercent);
        Assert.Equal(OptionalValue.Unset<long>(), stored.SpaceLimitBytes);
    }

    [Fact]
    public void An_update_can_send_a_setting_back_to_inherit()
    {
        AddCamera("gate");
        _store.SaveGlobal(new SettingsLayer { RetentionMaxDays = 90 });
        _store.UpdateCamera("gate", Changes("""{ "retention.max_days": null }"""));
        Assert.Equal(OptionalValue.Unset<int>(), _store.Camera("gate").RetentionMaxDays);

        SettingsSaveResult result = _store.UpdateCamera("gate", new Dictionary<string, JsonElement>(), [SettingPaths.RetentionMaxDays]);

        Assert.True(result.IsSaved);
        Assert.Empty(_store.Cameras());
        Assert.Equal(90, _store.Resolve("gate").Settings.RetentionMaxDays);
    }

    [Fact]
    public void An_update_with_a_typo_or_a_wrong_kind_changes_nothing_and_says_where()
    {
        AddCamera("gate");
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.UpdateCamera("gate", Changes("""{ "retention.totl_days": 7, "retention.tiered": "yes", "retention.total_days": 5 }"""), ["no.such.setting"]);

        Assert.False(result.IsSaved);
        Assert.Equal(
            [("gate", "no.such.setting"), ("gate", "retention.tiered"), ("gate", "retention.totl_days")],
            result.Problems.Select(problem => (problem.CameraId, problem.Problem.Path)).Order());
        Assert.Empty(_store.Cameras());
        Assert.Equal(version, _database.ConfigVersion);
    }

    [Fact]
    public async Task Two_updates_at_the_same_time_both_keep_their_change()
    {
        AddCamera("gate");
        var tasks = new List<Task>();
        for (int i = 0; i < 8; i++)
        {
            int day = i + 1;
            string path = i % 2 == 0 ? SettingPaths.RetentionTotalDays : SettingPaths.RetentionHighQualityDays;
            tasks.Add(Task.Run(() => _store.UpdateGlobal(Changes($"{{ \"{path}\": {day} }}"))));
            tasks.Add(Task.Run(() => _store.UpdateGlobal(Changes($"{{ \"events.pre_roll\": {day} }}"))));
        }

        await Task.WhenAll(tasks);

        SettingsLayer global = _store.Global();
        Assert.NotNull(global.RetentionTotalDays);
        Assert.NotNull(global.RetentionHighQualityDays);
        Assert.NotNull(global.PreRoll);
    }

    [Fact]
    public void Deleting_a_camera_takes_its_settings_with_it()
    {
        AddCamera("gate");
        _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90 });
        Assert.Equal(["gate"], _store.Cameras().Keys);

        _cameras.Delete("gate");

        Assert.Empty(_store.Cameras());
        Assert.Null(StoredJson("camera:gate"));
        Assert.StartsWith(SettingsStore.CameraScopePrefix, "camera:gate", StringComparison.Ordinal);
    }

    [Fact]
    public void A_stored_layer_that_cannot_be_read_whole_is_reported_and_the_rest_of_it_is_still_served()
    {
        AddCamera("gate");
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{\"retention.total_days\":14,\"retention.totl_days\":7}', 0);");
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:gate', 'not json', 0);");

        StoredSettings stored = _store.Snapshot();

        Assert.Equal(14, stored.Global.RetentionTotalDays);
        Assert.Equal(
            [(null, "retention.totl_days"), ("gate", string.Empty)],
            stored.Unreadable.Select(problem => (problem.CameraId, problem.Problem.Path)).OrderBy(pair => pair.CameraId));
    }

    [Fact]
    public void Every_save_is_counted_by_what_came_of_it()
    {
        AddCamera("gate");
        var counted = new List<(long Value, string Outcome, string? Camera)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            // This store's own meter only: the API tests save settings through hosts of their own at the same time.
            if (ReferenceEquals(instrument.Meter, _meter) && instrument.Name == "bullseye.control.settings.saves")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string outcome = string.Empty;
            string? camera = null;
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "outcome")
                {
                    outcome = (string)tag.Value!;
                }
                else if (tag.Key == "camera")
                {
                    camera = (string?)tag.Value;
                }
            }

            lock (counted)
            {
                counted.Add((value, outcome, camera));
            }
        });
        listener.Start();

        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14, RetentionMaxDays = OptionalValue.Unset<int>() });
        _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 0 });

        Assert.Equal(["pushed", "unchanged", "stored", "refused"], counted.Select(entry => entry.Outcome));
        Assert.All(counted, entry => Assert.Equal(1, entry.Value));
        Assert.Equal("gate", counted[^1].Camera);
    }

    [Fact]
    public void A_change_only_the_control_plane_cares_about_takes_no_version_but_is_stored_and_reported()
    {
        AddCamera("gate");
        long version = _database.ConfigVersion;

        SettingsSaveResult jurisdiction = _store.SaveGlobal(new SettingsLayer { Jurisdiction = "eu-gdpr" });
        SettingsSaveResult alerts = _store.SaveGlobal(new SettingsLayer { Jurisdiction = "eu-gdpr", LogRules = [new LogRuleSetting(LogSeverity.Debug)] });

        Assert.True(jurisdiction.IsSaved && alerts.IsSaved);
        Assert.Null(jurisdiction.ConfigVersion);
        Assert.Null(alerts.ConfigVersion);
        Assert.Contains(jurisdiction.Changes, change => change.Change.Path == SettingPaths.Jurisdiction);
        Assert.Equal(version, _database.ConfigVersion);
        Assert.Equal("eu-gdpr", _store.Global().Jurisdiction);
    }

    [Fact]
    public void A_camera_value_equal_to_the_inherited_one_takes_no_version()
    {
        AddCamera("gate");
        _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 });
        long version = _database.ConfigVersion;

        SettingsSaveResult result = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 14 });

        Assert.True(result.IsSaved);
        Assert.Null(result.ConfigVersion);
        Assert.Equal(version, _database.ConfigVersion);
        Assert.Equal(14, _store.Camera("gate").RetentionTotalDays);
    }

    [Fact]
    public void A_damaged_row_is_not_saved_over_unless_the_caller_says_to_discard_it()
    {
        AddCamera("gate");
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:gate', '{\"retention.total_days\":14,\"retention.totl_days\":7}', 0);");

        SettingsSaveResult refused = _store.UpdateCamera("gate", Changes("""{ "events.pre_roll": 3 }"""));
        SettingsSaveResult refusedWhole = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 14 });

        Assert.False(refused.IsSaved);
        Assert.False(refusedWhole.IsSaved);
        Assert.Contains("retention.totl_days", Assert.Single(refused.Problems).Problem.Message, StringComparison.Ordinal);
        Assert.Equal("gate", refused.Problems[0].CameraId);
        Assert.Contains("retention.totl_days", StoredJson("camera:gate"), StringComparison.Ordinal);

        SettingsSaveResult discarded = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 14 }, discardUnreadable: true);

        Assert.True(discarded.IsSaved);
        Assert.Equal("""{"retention.total_days":14}""", StoredJson("camera:gate"));
        Assert.Empty(_store.Snapshot().Unreadable);
    }

    [Fact]
    public void A_damaged_global_row_blocks_only_saves_of_the_global_layer()
    {
        AddCamera("gate");
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('global', 'not json', 0);");

        Assert.False(_store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 5 }).IsSaved);
        Assert.True(_store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 5 }).IsSaved);
        Assert.True(_store.UpdateGlobal(Changes("""{ "retention.total_days": 5 }"""), discardUnreadable: true).IsSaved);
    }

    [Fact]
    public void A_whole_layer_save_made_on_an_old_revision_is_stale_and_changes_nothing()
    {
        AddCamera("gate");
        Assert.Equal(0, _store.Snapshot().RevisionOf(null));
        SettingsSaveResult first = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 14 }, expectedRevision: 0);
        SettingsSaveResult other = _store.UpdateGlobal(Changes("""{ "retention.total_days": 20 }"""));

        SettingsSaveResult stale = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 99 }, expectedRevision: first.Revision);
        SettingsSaveResult current = _store.SaveGlobal(new SettingsLayer { RetentionTotalDays = 99 }, expectedRevision: other.Revision);

        Assert.Equal((1L, 2L), (first.Revision, other.Revision));
        Assert.True(stale.IsStale);
        Assert.False(stale.IsSaved);
        Assert.Empty(stale.Problems);
        Assert.Equal(2, stale.Revision);
        Assert.True(current.IsSaved);
        Assert.Equal(3, current.Revision);
        Assert.Equal(99, _store.Global().RetentionTotalDays);
        Assert.Equal(3, _store.Snapshot().RevisionOf(null));
    }

    [Fact]
    public void A_save_that_changes_nothing_keeps_the_revision_and_an_emptied_camera_layer_keeps_counting()
    {
        AddCamera("gate");
        SettingsSaveResult one = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90 });
        SettingsSaveResult same = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90 }, expectedRevision: 1);
        SettingsSaveResult emptied = _store.SaveCamera("gate", SettingsLayer.Empty, expectedRevision: 1);
        SettingsSaveResult stale = _store.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 5 }, expectedRevision: 1);

        Assert.Equal((1L, 1L, 2L), (one.Revision, same.Revision, emptied.Revision));
        Assert.True(stale.IsStale);
        Assert.Empty(_store.Cameras());
    }

    [Fact]
    public void An_update_made_on_an_old_revision_is_stale_before_it_is_checked_and_changes_nothing()
    {
        AddCamera("gate");
        SettingsSaveResult first = _store.UpdateGlobal(Changes("""{ "retention.total_days": 14 }"""), expectedRevision: 0);
        SettingsSaveResult camera = _store.UpdateCamera("gate", Changes("""{ "retention.total_days": 90 }"""), expectedRevision: 0);
        long version = _database.ConfigVersion;

        SettingsSaveResult stale = _store.UpdateGlobal(Changes("""{ "retention.total_days": 0 }"""), expectedRevision: 0);
        SettingsSaveResult staleCamera = _store.UpdateCamera("gate", Changes("""{ "retention.total_days": 5 }"""), expectedRevision: 7);

        Assert.True(first.IsSaved);
        Assert.True(camera.IsSaved);
        Assert.True(stale.IsStale);
        Assert.Empty(stale.Problems);
        Assert.Equal(1, stale.Revision);
        Assert.True(staleCamera.IsStale);
        Assert.Equal((14, 90), (_store.Global().RetentionTotalDays, _store.Camera("gate").RetentionTotalDays));
        Assert.Equal(version, _database.ConfigVersion);
    }

    [Fact]
    public void A_refusal_for_damage_says_so_apart_from_other_problems_and_comes_after_a_stale_revision()
    {
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{\"retention.totl_days\":7}', 0);");

        SettingsSaveResult damaged = _store.UpdateGlobal(Changes("""{ "retention.total_days": 0 }"""));
        SettingsSaveResult stale = _store.UpdateGlobal(Changes("""{ "retention.total_days": 5 }"""), expectedRevision: 9);
        SettingsSaveResult invalid = _store.UpdateGlobal(Changes("""{ "retention.total_days": 0 }"""), discardUnreadable: true);

        Assert.True(damaged.IsUnreadable);
        Assert.False(damaged.IsSaved);
        Assert.True(stale.IsStale);
        Assert.False(stale.IsUnreadable);
        Assert.False(invalid.IsUnreadable);
        Assert.Equal(SettingPaths.RetentionTotalDays, Assert.Single(invalid.Problems).Problem.Path);
    }

    [Theory]
    [InlineData("""{ "retention.total_days": null }""", SettingPaths.RetentionTotalDays)]
    [InlineData("""{ "events.counted": null }""", SettingPaths.CountedEvents)]
    [InlineData("""{ "privacy.jurisdiction": null }""", SettingPaths.Jurisdiction)]
    public void A_null_is_refused_for_a_setting_that_always_has_a_value(string json, string path)
    {
        _store.UpdateGlobal(Changes("""{ "retention.total_days": 14 }"""));

        SettingsSaveResult result = _store.UpdateGlobal(Changes(json));

        Assert.Equal(path, Assert.Single(result.Problems).Problem.Path);
        Assert.Equal(14, _store.Global().RetentionTotalDays);
    }

    [Fact]
    public void A_null_unsets_an_optional_setting_here_and_inherit_takes_it_back_to_inheriting()
    {
        AddCamera("gate");
        _store.UpdateGlobal(Changes("""{ "retention.max_days": 60 }"""));

        _store.UpdateCamera("gate", Changes("""{ "retention.max_days": null }"""));
        ResolvedSettings unset = _store.Resolve("gate");
        _store.UpdateCamera("gate", Changes("{}"), [SettingPaths.RetentionMaxDays]);
        ResolvedSettings inherited = _store.Resolve("gate");

        Assert.Equal((null, SettingLayer.Camera), (unset.Settings.RetentionMaxDays, unset.Sources[SettingPaths.RetentionMaxDays].Layer));
        Assert.Equal((60, SettingLayer.Global), (inherited.Settings.RetentionMaxDays, inherited.Sources[SettingPaths.RetentionMaxDays].Layer));
    }

    [Fact]
    public void A_setting_both_given_a_value_and_inherited_is_refused_and_so_is_an_empty_entry_to_inherit()
    {
        SettingsSaveResult both = _store.UpdateGlobal(Changes("""{ "retention.total_days": 14 }"""), [SettingPaths.RetentionTotalDays]);
        SettingsSaveResult empty = _store.UpdateGlobal(Changes("{}"), [null!]);

        Assert.Equal(SettingPaths.RetentionTotalDays, Assert.Single(both.Problems).Problem.Path);
        Assert.Equal("inherit", Assert.Single(empty.Problems).Problem.Path);
        Assert.Equal(SettingsLayer.Empty, _store.Global());
    }

    [Fact]
    public void Every_refused_path_of_an_update_is_reported_at_once()
    {
        SettingsSaveResult result = _store.UpdateGlobal(
            Changes("""{ "retention.total_days": null, "retention.totl_days": 7, "recording.audio": "yes", "events.pre_roll": 3 }"""),
            [SettingPaths.PreRoll, "no.such.setting", null!]);

        Assert.Equal(
            [SettingPaths.PreRoll, "inherit", "no.such.setting", SettingPaths.Audio, SettingPaths.RetentionTotalDays, "retention.totl_days"],
            result.Problems.Select(problem => problem.Problem.Path).Order(StringComparer.Ordinal));
        Assert.Equal(SettingsLayer.Empty, _store.Global());
    }

    [Fact]
    public void A_save_hands_back_the_installation_as_its_own_transaction_left_it()
    {
        AddCamera("gate");
        _store.UpdateGlobal(Changes("""{ "retention.total_days": 20 }"""));
        Run("INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:gate', '{\"retention.totl_days\":7}', 0);");

        SettingsSaveResult saved = _store.UpdateCamera("gate", Changes("""{ "events.pre_roll": 3 }"""), discardUnreadable: true);
        _store.UpdateGlobal(Changes("""{ "retention.total_days": 25 }"""));
        SettingsSaveResult refused = _store.UpdateCamera("gate", Changes("""{ "retention.total_days": 0 }"""));

        StoredSettings stored = Assert.IsType<StoredSettings>(saved.Stored);
        Assert.Equal(saved.Revision, stored.RevisionOf("gate"));
        Assert.Empty(stored.Unreadable);
        Assert.Equal((20, 3d), (stored.Resolve("gate").Settings.RetentionTotalDays, stored.Resolve("gate").Settings.PreRoll.TotalSeconds));
        Assert.Null(refused.Stored);
    }
}
