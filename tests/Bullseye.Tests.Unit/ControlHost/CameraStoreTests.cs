using System.Collections.Concurrent;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class CameraStoreTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset Created = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Deleted = Created.AddDays(3);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Deleted);
    private readonly ControlDatabase _database;
    private readonly CameraStore _store;

    public CameraStoreTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _store = new CameraStore(_database, new SecretBox(Key, SecretPurposes.CameraCredential), _time);
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void A_streams_restart_counter_is_raised_one_at_a_time_kept_across_a_reopen_and_nobody_elses_changes()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret());
        long version = _database.ConfigVersion;

        Assert.Equal(1UL, _store.BumpRestartGeneration("gate", "main"));
        Assert.Equal(2UL, _store.BumpRestartGeneration("gate", "main"));
        Assert.Equal(1UL, _store.BumpRestartGeneration("gate", "sub"));
        Assert.Null(_store.BumpRestartGeneration("nowhere", "main"));
        Assert.Throws<ArgumentException>(() => _store.BumpRestartGeneration("gate", "third"));

        // Every raise is a change of configuration: the media core is sent the new number.
        Assert.Equal(version + 3, _database.ConfigVersion);
        string path = Path.Combine(_directory.Path, ControlDatabase.FileName);
        _database.Dispose();
        using ControlDatabase again = ControlDatabase.Open(path);
        IReadOnlyDictionary<string, (ulong Main, ulong Sub)> kept = new CameraStore(again, new SecretBox(Key, SecretPurposes.CameraCredential), _time).RestartGenerations();
        Assert.Equal((2UL, 1UL), kept["gate"]);
        Assert.Equal((0UL, 0UL), kept["yard"]);
    }

    private static CameraRecord Camera(string id, string host = "192.0.2.10") =>
        new(id, "Gate", "CameraSim", "H264 Dual", host, new Uri($"http://{host}/onvif/device_service"), "main", "sub", Created);

    private static CameraSecret Secret(string password = "sim-password", string userName = "viewer") =>
        new(userName, password, new Uri("rtsp://192.0.2.10:554/main"), new Uri("rtsp://192.0.2.10:554/sub"));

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

    private byte[] SealedSecret(string id)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT secret FROM cameras WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return (byte[])command.ExecuteScalar()!;
    }

    [Fact]
    public void A_camera_is_stored_with_everything_and_its_secret_opens_again()
    {
        long version = _store.Add(Camera("gate"), Secret());

        Assert.Equal(1, version);
        Assert.Equal(Camera("gate"), _store.Find("gate"));
        Assert.Equal([Camera("gate")], _store.List());
        CameraSecret secret = _store.Secret("gate");
        Assert.Equal(("viewer", "sim-password"), (secret.UserName, secret.Password));
        Assert.Equal(new Uri("rtsp://192.0.2.10:554/main"), secret.MainAddress);
        Assert.Equal(new Uri("rtsp://192.0.2.10:554/sub"), secret.SubAddress);
    }

    [Fact]
    public void A_camera_added_by_its_one_stream_address_has_no_device_service_no_profiles_and_no_login()
    {
        var camera = new CameraRecord("shed", "Shed", string.Empty, string.Empty, "192.0.2.20", null, null, null, Created);
        _store.Add(camera, new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.20/live?channel=1"), null));

        Assert.Equal(camera, _store.Find("shed"));
        CameraSecret secret = _store.Secret("shed");
        Assert.Equal((string.Empty, string.Empty), (secret.UserName, secret.Password));
        Assert.Equal("rtsp://192.0.2.20/live?channel=1", secret.MainAddress.OriginalString);
        Assert.Null(secret.SubAddress);
    }

    [Fact]
    public void The_database_file_does_not_hold_the_password_in_clear()
    {
        _store.Add(Camera("gate"), Secret("a-password-nobody-else-uses", "login-nobody-else-uses"));
        _store.ReplaceSecret("gate", Secret("another-password-nobody-uses", "login-nobody-else-uses"));
        _database.Dispose();

        string[] files = Directory.GetFiles(_directory.Path);
        Assert.Contains(files, file => Path.GetFileName(file) == ControlDatabase.FileName);
        foreach (string file in files)
        {
            string content = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("a-password-nobody-else-uses", content, StringComparison.Ordinal);
            Assert.DoesNotContain("another-password-nobody-uses", content, StringComparison.Ordinal);
            Assert.DoesNotContain("rtsp://", content, StringComparison.Ordinal);
            Assert.DoesNotContain("login-nobody-else-uses", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_same_secret_is_sealed_differently_for_every_camera_and_every_time()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret());
        byte[] first = SealedSecret("gate");
        _store.ReplaceSecret("gate", Secret());

        Assert.NotEqual(first, SealedSecret("yard"));
        Assert.NotEqual(first, SealedSecret("gate"));
    }

    [Fact]
    public void A_secret_copied_onto_another_cameras_row_does_not_open()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret("other"));
        Run("UPDATE cameras SET secret = (SELECT secret FROM cameras WHERE id = 'gate') WHERE id = 'yard';");

        Assert.Throws<SecretBoxException>(() => _store.Secret("yard"));
        Assert.Equal("sim-password", _store.Secret("gate").Password);
    }

    [Fact]
    public void Two_rows_with_their_secrets_swapped_open_neither()
    {
        _store.Add(Camera("gate"), Secret("gate-password"));
        _store.Add(Camera("yard", "192.0.2.11"), Secret("yard-password"));
        _store.Add(Camera("door", "192.0.2.12"), Secret("door-password"));
        byte[] gate = SealedSecret("gate");
        byte[] yard = SealedSecret("yard");
        Run("UPDATE cameras SET secret = $secret WHERE id = 'gate';", ("$secret", yard));
        Run("UPDATE cameras SET secret = $secret WHERE id = 'yard';", ("$secret", gate));

        Assert.Throws<SecretBoxException>(() => _store.Secret("gate"));
        Assert.Throws<SecretBoxException>(() => _store.Secret("yard"));

        // The list is whole: two cameras ask for their login again, the third is untouched.
        IReadOnlyList<StoredCamera> all = _store.ListWithSecrets();
        Assert.Equal(["door", "gate", "yard"], all.Select(camera => camera.Camera.Id));
        Assert.Equal([false, true, true], all.Select(camera => camera.NeedsLogin));
        Assert.Equal("door-password", all[0].Secret!.Password);
        Assert.Null(all[1].Secret);
        Assert.Null(all[2].Secret);
    }

    [Fact]
    public void A_changed_byte_in_one_row_makes_that_camera_need_its_login_and_no_other()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret("other"));
        byte[] changed = SealedSecret("gate");
        changed[^1] ^= 0x01;
        Run("UPDATE cameras SET secret = $secret WHERE id = 'gate';", ("$secret", changed));

        IReadOnlyList<StoredCamera> all = _store.ListWithSecrets();

        Assert.True(all[0].NeedsLogin);
        Assert.Equal(Camera("gate"), all[0].Camera);
        Assert.False(all[1].NeedsLogin);
        Assert.Equal("other", all[1].Secret!.Password);
        Assert.Equal(2, _store.List().Count);
        Assert.Throws<SecretBoxException>(() => _store.Secret("gate"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(28)]
    public void A_sealed_value_cut_short_makes_the_camera_need_its_login(int length)
    {
        _store.Add(Camera("gate"), Secret());
        Run("UPDATE cameras SET secret = $secret WHERE id = 'gate';", ("$secret", SealedSecret("gate")[..length]));

        Assert.True(Assert.Single(_store.ListWithSecrets()).NeedsLogin);
        Assert.Throws<SecretBoxException>(() => _store.Secret("gate"));
    }

    [Fact]
    public void With_another_key_or_another_purpose_every_camera_needs_its_login_and_the_list_is_still_whole()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret("other"));
        byte[] otherKey = [.. Key.Select(b => (byte)(b + 1))];

        foreach (SecretBox box in new[] { new SecretBox(otherKey, SecretPurposes.CameraCredential), new SecretBox(Key, SecretPurposes.AppliedConfiguration) })
        {
            var store = new CameraStore(_database, box);

            Assert.Equal([Camera("gate"), Camera("yard", "192.0.2.11")], store.List());
            Assert.All(store.ListWithSecrets(), camera => Assert.True(camera.NeedsLogin));
            Assert.Throws<SecretBoxException>(() => store.Secret("gate"));
        }
    }

    [Fact]
    public void A_sealed_value_that_opens_and_is_not_a_secret_makes_the_camera_need_its_login()
    {
        _store.Add(Camera("gate"), Secret());
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
        foreach (string content in new[] { "not json", "null", "{}", "{\"User\":\"viewer\",\"Password\":\"p\",\"Main\":\"not an address\"}" })
        {
            Run("UPDATE cameras SET secret = $secret WHERE id = 'gate';", ("$secret", box.Seal(Encoding.UTF8.GetBytes(content), "gate"u8)));

            Assert.True(Assert.Single(_store.ListWithSecrets()).NeedsLogin);
            Assert.Throws<SecretBoxException>(() => _store.Secret("gate"));
        }
    }

    [Fact]
    public void A_new_login_makes_a_camera_that_needed_one_open_again_and_is_a_change_of_configuration()
    {
        _store.Add(Camera("gate"), Secret());
        Run("UPDATE cameras SET secret = x'00' WHERE id = 'gate';");

        long? version = _store.ReplaceSecret("gate", new CameraSecret("operator", "new-password", new Uri("rtsp://192.0.2.10:554/main"), null));

        Assert.Equal(2, version);
        StoredCamera camera = Assert.Single(_store.ListWithSecrets());
        Assert.False(camera.NeedsLogin);
        Assert.Equal(("operator", "new-password"), (camera.Secret!.UserName, camera.Secret.Password));
        Assert.Null(camera.Secret.SubAddress);
        Assert.Null(_store.ReplaceSecret("nobody", Secret()));
        Assert.Equal(2, _database.ConfigVersion);
    }

    [Fact]
    public void Renaming_a_camera_keeps_its_id_its_secret_and_the_configuration_version()
    {
        _store.Add(Camera("gate"), Secret());

        Assert.True(_store.Rename("gate", "Bakery"));

        Assert.Equal(Camera("gate") with { Name = "Bakery" }, Assert.Single(_store.List()));
        Assert.Null(_store.Find("back-yard"));
        Assert.Equal("sim-password", _store.Secret("gate").Password);
        Assert.Equal(1, _database.ConfigVersion);
        Assert.False(_store.Rename("nobody", "Anything"));
    }

    [Fact]
    public void A_second_camera_with_the_same_id_is_refused_and_changes_nothing()
    {
        _store.Add(Camera("gate"), Secret());

        CameraExistsException error = Assert.Throws<CameraExistsException>(() => _store.Add(Camera("gate", "192.0.2.99"), Secret("other")));

        Assert.Equal("gate", error.Id);
        Assert.Equal("192.0.2.10", _store.Find("gate")!.Host);
        Assert.Equal("sim-password", _store.Secret("gate").Password);
        Assert.Equal(1, _database.ConfigVersion);
    }

    [Theory]
    [InlineData("Front Gate")]
    [InlineData("Gate")]
    [InlineData("")]
    [InlineData("../gate")]
    [InlineData("nul")]
    [InlineData("con")]
    [InlineData("com1")]
    [InlineData("lpt9")]
    public void An_id_that_cannot_be_a_directory_name_is_a_bug_of_the_caller(string id)
    {
        Assert.Throws<ArgumentException>(() => _store.Add(Camera(id), Secret()));

        Assert.Empty(_store.List());
        Assert.Equal(0, _database.ConfigVersion);
    }

    [Fact]
    public void A_streams_own_login_is_sealed_with_the_rest_and_a_secret_without_one_dials_with_the_login()
    {
        _store.Add(Camera("gate"), new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10:554/main"), null) { StreamLogin = new StreamCredential("streamer", "a-stream-password") });
        _store.Add(Camera("yard", "192.0.2.11"), Secret());

        CameraSecret gate = _store.ListWithSecrets().Single(camera => camera.Camera.Id == "gate").Secret!;
        CameraSecret yard = _store.ListWithSecrets().Single(camera => camera.Camera.Id == "yard").Secret!;

        Assert.Equal(("viewer", "streamer", "a-stream-password"), (gate.UserName, gate.StreamUserName, gate.StreamPassword));
        Assert.Null(yard.StreamLogin);
        Assert.Equal((yard.UserName, yard.Password), (yard.StreamUserName, yard.StreamPassword));
        Assert.DoesNotContain("a-stream-password", gate.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("a-stream-password", gate.StreamLogin!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_sealed_before_the_streams_own_login_existed_opens_without_one()
    {
        _store.Add(Camera("gate"), Secret());
        // Exactly what a store of the version before stream credentials wrote: no StreamUser, no StreamPassword.
        byte[] old = new SecretBox(Key, SecretPurposes.CameraCredential).Seal(
            Encoding.UTF8.GetBytes("{\"User\":\"viewer\",\"Password\":\"sim-password\",\"Main\":\"rtsp://192.0.2.10:554/main\",\"Sub\":null}"),
            Encoding.UTF8.GetBytes("gate"));
        Run("UPDATE cameras SET secret = $secret WHERE id = 'gate';", ("$secret", old));

        CameraSecret secret = Assert.Single(_store.ListWithSecrets()).Secret!;

        Assert.Null(secret.StreamLogin);
        Assert.Equal(("viewer", "sim-password", "rtsp://192.0.2.10:554/main"), (secret.StreamUserName, secret.StreamPassword, secret.MainAddress.OriginalString));
    }

    [Fact]
    public void A_camera_may_be_named_like_a_device_of_windows_as_long_as_its_id_is_not()
    {
        _store.Add(Camera("nul-camera") with { Name = "NUL" }, Secret());

        Assert.Equal("NUL", _store.Find("nul-camera")!.Name);
    }

    [Fact]
    public void An_address_with_a_login_in_it_is_refused_without_repeating_it()
    {
        var withLogin = new Uri("rtsp://viewer:a-password-in-an-address@192.0.2.10:554/main");

        ArgumentException main = Assert.Throws<ArgumentException>(() => new CameraSecret("viewer", "p", withLogin, null));
        ArgumentException sub = Assert.Throws<ArgumentException>(() => new CameraSecret("viewer", "p", new Uri("rtsp://192.0.2.10/main"), withLogin));
        ArgumentException device = Assert.Throws<ArgumentException>(() => _store.Add(
            Camera("gate") with { DeviceService = new Uri("http://admin:a-password-in-an-address@192.0.2.10/onvif/device_service") },
            Secret()));

        foreach (ArgumentException error in new[] { main, sub, device })
        {
            Assert.DoesNotContain("a-password-in-an-address", error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("192.0.2.10", error.ToString(), StringComparison.Ordinal);
        }

        Assert.Empty(_store.List());
    }

    [Theory]
    [InlineData("admin:secret@192.0.2.30")]
    [InlineData("admin@192.0.2.30")]
    [InlineData("192.0.2.30:8080")]
    [InlineData("192.0.2.30/onvif?password=hunter2")]
    [InlineData("http://192.0.2.30")]
    [InlineData("cam gate")]
    [InlineData(" ")]
    public void A_host_that_is_more_than_a_host_is_refused_without_repeating_it(string host)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => _store.Add(Camera("gate") with { Host = host, DeviceService = null }, Secret()));

        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Empty(_store.List());
        Assert.Equal(0, _database.ConfigVersion);
    }

    [Theory]
    [InlineData("192.0.2.30")]
    [InlineData("Cam-Gate.lan")]
    [InlineData("2001:db8::30")]
    [InlineData("[2001:db8::30]")]
    public void A_bare_host_name_or_address_is_a_host(string host)
    {
        _store.Add(Camera("gate") with { Host = host, DeviceService = null }, Secret());

        Assert.True(_store.HasHost(host));
    }

    [Theory]
    [InlineData("http://192.0.2.10/onvif/device_service?password=hunter2")]
    [InlineData("http://192.0.2.10/onvif/device_service#hunter2")]
    [InlineData("http://admin:hunter2@192.0.2.10/onvif/device_service")]
    [InlineData("file:///etc/passwd")]
    [InlineData("rtsp://192.0.2.10/onvif/device_service")]
    [InlineData("/onvif/device_service")]
    public void A_device_service_address_that_could_carry_a_login_or_is_not_http_is_refused(string address)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => _store.Add(
            Camera("gate") with { DeviceService = new Uri(address, UriKind.RelativeOrAbsolute) },
            Secret()));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Empty(_store.List());
    }

    [Fact]
    public void A_device_service_address_may_be_https_and_have_a_port()
    {
        CameraRecord camera = Camera("gate") with { DeviceService = new Uri("https://192.0.2.10:8443/onvif/device_service") };
        _store.Add(camera, Secret());

        Assert.Equal(camera, _store.Find("gate"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void A_camera_is_not_renamed_to_nothing(string name)
    {
        _store.Add(Camera("gate"), Secret());

        Assert.Throws<ArgumentException>(() => _store.Rename("gate", name));

        Assert.Equal("Gate", _store.Find("gate")!.Name);
    }

    [Fact]
    public void A_name_has_a_longest_length()
    {
        _store.Add(Camera("gate"), Secret());
        string longest = new('n', 200);

        Assert.True(_store.Rename("gate", longest));
        Assert.Throws<ArgumentException>(() => _store.Rename("gate", longest + "n"));
        Assert.Throws<ArgumentException>(() => _store.Add(Camera("yard", "192.0.2.11") with { Name = longest + "n" }, Secret()));
        Assert.Throws<ArgumentException>(() => _store.Add(Camera("yard", "192.0.2.11") with { Name = " " }, Secret()));

        Assert.Equal(longest, Assert.Single(_store.List()).Name);
    }

    [Fact]
    public void A_stream_address_that_is_not_an_rtsp_address_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new CameraSecret("viewer", "p", new Uri("http://192.0.2.10/main"), null));
        Assert.Throws<ArgumentException>(() => new CameraSecret("viewer", "p", new Uri("/main", UriKind.Relative), null));
    }

    [Fact]
    public void Deleting_forgets_the_camera_and_its_secret_and_bumps_the_version_once()
    {
        _store.Add(Camera("gate"), Secret());

        Assert.Equal(2, _store.Delete("gate"));
        Assert.Null(_store.Delete("gate"));

        Assert.Null(_store.Find("gate"));
        Assert.Throws<KeyNotFoundException>(() => _store.Secret("gate"));
        Assert.Empty(_store.ListWithSecrets());
        Assert.Equal(2, _database.ConfigVersion);
    }

    [Fact]
    public void Deleting_a_camera_removes_its_settings_and_nobody_elses()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("gate-2", "192.0.2.11"), Secret());
        foreach (string scope in new[] { "global", "camera:gate", "camera:gate-2" })
        {
            Run("INSERT INTO settings (scope, json, updated_ms) VALUES ($scope, '{}', 0);", ("$scope", scope));
        }

        _store.Delete("gate");

        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(scope, ' ') FROM (SELECT scope FROM settings ORDER BY scope);";
        Assert.Equal("camera:gate-2 global", command.ExecuteScalar());
    }

    [Fact]
    public void The_id_of_a_deleted_camera_is_retired_and_no_new_camera_takes_it()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Delete("gate");

        CameraIdRetiredException error = Assert.Throws<CameraIdRetiredException>(() => _store.Add(Camera("gate", "192.0.2.99"), Secret("other")));

        Assert.Equal("gate", error.Id);
        Assert.Empty(_store.List());
        Assert.Equal(2, _database.ConfigVersion);
        Assert.False(_store.IsIdFree("gate"));
        Assert.Equal([new RetiredCameraId("gate", Deleted, "Gate")], _store.RetiredIds());
    }

    [Fact]
    public void A_live_id_and_a_retired_id_are_refused_differently_and_both_are_taken()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret());
        _store.Delete("yard");

        Assert.Throws<CameraExistsException>(() => _store.Add(Camera("gate"), Secret()));
        Assert.Throws<CameraIdRetiredException>(() => _store.Add(Camera("yard"), Secret()));

        Assert.Equal(["gate", "yard"], _store.TakenIds().Order());
        Assert.False(_store.IsIdFree("gate"));
        Assert.False(_store.IsIdFree("yard"));
        Assert.True(_store.IsIdFree("gate-2"));
        Assert.False(_store.IsIdFree("Gate 2"));
        Assert.False(_store.IsIdFree("nul"));
    }

    [Fact]
    public void A_retired_id_that_is_released_can_be_a_camera_again_and_starts_without_the_old_secret()
    {
        _store.Add(Camera("gate"), Secret("old-password"));
        _store.Delete("gate");

        Assert.True(_store.ReleaseRetiredId("gate"));
        Assert.False(_store.ReleaseRetiredId("gate"));

        // Letting an id go is no change the media core hears of.
        Assert.Equal(2, _database.ConfigVersion);
        Assert.True(_store.IsIdFree("gate"));
        Assert.Empty(_store.RetiredIds());
        Assert.Equal(3, _store.Add(Camera("gate", "192.0.2.99"), Secret("new-password")));
        Assert.Equal("new-password", _store.Secret("gate").Password);
    }

    [Fact]
    public void Releasing_an_id_that_is_a_camera_or_was_never_one_does_nothing()
    {
        _store.Add(Camera("gate"), Secret());

        Assert.False(_store.ReleaseRetiredId("gate"));
        Assert.False(_store.ReleaseRetiredId("nobody"));

        Assert.Single(_store.List());
    }

    [Fact]
    public void An_id_deleted_twice_over_its_life_is_retired_with_the_later_time_and_name()
    {
        _store.Add(Camera("gate"), Secret());
        _store.Delete("gate");
        _store.ReleaseRetiredId("gate");
        _time.Advance(TimeSpan.FromHours(5));
        _store.Add(Camera("gate") with { Name = "Gate 2" }, Secret());
        _store.Delete("gate");

        Assert.Equal([new RetiredCameraId("gate", Deleted.AddHours(5), "Gate 2")], _store.RetiredIds());
    }

    [Fact]
    public void A_deleted_camera_keeps_the_name_it_had_last_with_its_retired_id()
    {
        _store.Add(Camera("gate"), Secret());
        Assert.True(_store.Rename("gate", "Bakery"));
        _store.Delete("gate");

        Assert.Equal("Bakery", Assert.Single(_store.RetiredIds()).Name);
    }

    [Theory]
    [InlineData("device_service", "'not an address'")]
    [InlineData("device_service", "'http://admin:a-password-in-a-column@192.0.2.10/onvif/device_service'")]
    [InlineData("device_service", "'file:///etc/passwd'")]
    [InlineData("device_service", "x'00ff'")]
    [InlineData("created_ms", "9223372036854775807")]
    [InlineData("created_ms", "-9223372036854775808")]
    [InlineData("created_ms", "'soon'")]
    public void A_camera_with_one_column_that_cannot_be_read_is_listed_with_its_problem_beside_the_others(string column, string value)
    {
        _store.Add(Camera("gate"), Secret());
        _store.Add(Camera("yard", "192.0.2.11"), Secret("other"));
        Run($"UPDATE cameras SET {column} = {value} WHERE id = 'gate';");

        IReadOnlyList<CameraRecord> listed = _store.List();
        IReadOnlyList<StoredCamera> withSecrets = _store.ListWithSecrets();
        CameraRecord? found = _store.Find("gate");

        Assert.Equal(["gate", "yard"], listed.Select(camera => camera.Id));
        Assert.Equal(Camera("yard", "192.0.2.11"), listed[1]);
        Assert.Null(listed[1].Problem);
        foreach (CameraRecord gate in new[] { listed[0], withSecrets[0].Camera, found! })
        {
            Assert.NotNull(gate.Problem);
            Assert.DoesNotContain("a-password-in-a-column", gate.ToString(), StringComparison.Ordinal);
            Assert.Equal("Gate", gate.Name);
            Assert.Equal("192.0.2.10", gate.Host);
            Assert.True(column == "device_service" ? gate.DeviceService is null : gate.CreatedUtc == DateTimeOffset.UnixEpoch);
        }

        // What is wrong with the row is not wrong with its secret.
        Assert.Equal("sim-password", withSecrets[0].Secret!.Password);
        Assert.Equal("other", withSecrets[1].Secret!.Password);
    }

    [Fact]
    public void A_host_is_known_whatever_its_letter_case()
    {
        _store.Add(Camera("gate", "Cam-Gate.lan"), Secret());

        Assert.True(_store.HasHost("cam-gate.LAN"));
        Assert.False(_store.HasHost("192.0.2.10"));
    }

    [Fact]
    public void A_value_that_looks_like_a_statement_is_stored_as_a_value()
    {
        const string Name = "Gate'); DROP TABLE cameras; --";
        _store.Add(Camera("gate") with { Name = Name }, Secret());

        Assert.Equal(Name, _store.Find("gate")!.Name);
        Assert.Null(_store.Find("gate' OR '1'='1"));
        Assert.False(_store.HasHost("' OR '1'='1"));
        Assert.True(_store.Rename("gate", "x' WHERE 1=1; --"));
        Assert.Null(_store.Delete("gate' OR '1'='1"));
        Assert.Single(_store.List());
    }

    [Fact]
    public void A_secret_never_prints_itself()
    {
        _store.Add(Camera("gate"), Secret("a-password-nobody-else-uses"));

        Assert.Equal("CameraSecret", Secret().ToString());
        StoredCamera stored = Assert.Single(_store.ListWithSecrets());
        foreach (string text in new[] { stored.ToString(), stored.Camera.ToString(), _store.ToString()! })
        {
            Assert.DoesNotContain("a-password-nobody-else-uses", text, StringComparison.Ordinal);
            Assert.DoesNotContain("viewer", text, StringComparison.Ordinal);
            Assert.DoesNotContain("rtsp", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Cameras_added_from_many_threads_while_others_read_are_all_there_with_a_version_each()
    {
        const int Threads = 8;
        const int Each = 12;
        var versions = new ConcurrentBag<long>();

        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, thread =>
        {
            for (int i = 0; i < Each; i++)
            {
                string id = $"camera-{thread}-{i}";
                versions.Add(_store.Add(Camera(id, $"198.51.100.{(thread * Each) + i}"), Secret(id)));

                // A reader beside the writers sees whole rows only: every secret it meets opens.
                Assert.All(_store.ListWithSecrets(), camera => Assert.Equal(camera.Camera.Id, camera.Secret!.Password));
                Assert.Equal(id, _store.Secret(id).Password);
            }
        });

        Assert.Equal(Enumerable.Range(1, Threads * Each).Select(i => (long)i), versions.Order());
        Assert.Equal(Threads * Each, _store.List().Count);
        Assert.Equal(Threads * Each, _database.ConfigVersion);
    }

    [Fact]
    public void The_same_id_added_from_many_threads_is_stored_once()
    {
        int added = 0;
        int refused = 0;

        Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
        {
            try
            {
                _store.Add(Camera("gate", $"192.0.2.{i + 1}"), Secret($"password-{i}"));
                Interlocked.Increment(ref added);
            }
            catch (CameraExistsException)
            {
                Interlocked.Increment(ref refused);
            }
        });

        Assert.Equal((1, 15), (added, refused));
        CameraRecord stored = Assert.Single(_store.List());

        // The row and its secret are from the same caller.
        Assert.Equal("password-" + (int.Parse(stored.Host.Split('.')[3], System.Globalization.CultureInfo.InvariantCulture) - 1), _store.Secret("gate").Password);
        Assert.Equal(1, _database.ConfigVersion);
    }

    // ---- Scopes follow cameras

    private AccountStore Accounts() => new(_database, _time, new System.Diagnostics.Metrics.Meter("Bullseye.Control"), 1_000);

    private static Bullseye.Control.Host.Store.UserRecord MakeUser(AccountStore accounts, string name, Role role, CameraScope view, CameraScope edit) =>
        accounts.CreateUser(new NewUser(name, null, role, PermissionRules.DefaultFor(role), view, edit, "a-long-enough-password"));

    private void Raw(string sql, params (string Name, object Value)[] parameters)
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
    public void A_new_camera_joins_all_except_scopes_and_stays_out_of_none_except_scopes()
    {
        AccountStore accounts = Accounts();
        var all = MakeUser(accounts, "All", Role.Viewer, CameraScope.AllExcept("old"), CameraScope.None);
        var some = MakeUser(accounts, "Some", Role.Viewer, CameraScope.NoneExcept("old"), CameraScope.None);

        _store.Add(Camera("gate"), Secret());

        Assert.True(accounts.FindUser(all.Id)!.ViewScope.Contains("gate"));
        Assert.False(accounts.FindUser(some.Id)!.ViewScope.Contains("gate"));
        Assert.Equal(CameraScope.AllExcept("old"), accounts.FindUser(all.Id)!.ViewScope);
    }

    [Fact]
    public void A_camera_an_editor_adds_joins_their_edit_scope()
    {
        AccountStore accounts = Accounts();
        var adder = MakeUser(accounts, "Adder", Role.Editor, CameraScope.NoneExcept(), CameraScope.NoneExcept());
        var other = MakeUser(accounts, "Other", Role.Editor, CameraScope.NoneExcept(), CameraScope.NoneExcept());

        _store.Add(Camera("gate"), Secret(), adder.Id);

        Assert.True(accounts.FindUser(adder.Id)!.EditScope.Contains("gate"));
        Assert.True(accounts.FindUser(adder.Id)!.ToAccessUser().EditScope.Contains("gate"));
        Assert.False(accounts.FindUser(other.Id)!.EditScope.Contains("gate"));
    }

    [Fact]
    public void A_deleted_camera_stays_in_the_users_lists_while_its_footage_is_kept_and_leaves_them_and_every_notification_filter_when_its_id_is_released()
    {
        AccountStore accounts = Accounts();
        _store.Add(Camera("gate"), Secret());
        var a = MakeUser(accounts, "A", Role.Editor, CameraScope.AllExcept("gate"), CameraScope.NoneExcept("gate"));
        var b = MakeUser(accounts, "B", Role.Viewer, CameraScope.NoneExcept("gate", "yard"), CameraScope.None);
        Raw("INSERT INTO notification_scopes (user_id, cameras) VALUES ($u, $c);", ("$u", a.Id), ("$c", CameraScopeJson.Write(CameraScope.NoneExcept("gate", "yard"))));
        Raw("INSERT INTO notification_scopes (user_id, cameras) VALUES ($u, $c);", ("$u", b.Id), ("$c", "damaged"));

        _store.Delete("gate");

        // While its id is retired its footage is watched by whoever could watch the camera.
        Assert.Equal(CameraScope.AllExcept("gate"), accounts.FindUser(a.Id)!.ViewScope);
        Assert.Equal(CameraScope.NoneExcept("gate", "yard"), accounts.FindUser(b.Id)!.ViewScope);

        Assert.True(_store.ReleaseRetiredId("gate"));

        Assert.Equal(CameraScope.All, accounts.FindUser(a.Id)!.ViewScope);
        Assert.Equal(CameraScope.None, accounts.FindUser(a.Id)!.EditScope);
        Assert.Equal(CameraScope.NoneExcept("yard"), accounts.FindUser(b.Id)!.ViewScope);
        string Filter(string user)
        {
            using SqliteConnection connection = _database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT cameras FROM notification_scopes WHERE user_id = $u;";
            command.Parameters.AddWithValue("$u", user);
            return (string)command.ExecuteScalar()!;
        }

        Assert.Equal(CameraScope.NoneExcept("yard"), CameraScopeJson.Read(Filter(a.Id)));
        Assert.Equal("damaged", Filter(b.Id));

        // The id is reused later: it starts like any new camera.
        Assert.Equal(CameraScope.AllExcept(), CameraScopeJson.Read(CameraScopeJson.Write(CameraScope.AllExcept())));
    }

    [Fact]
    public void A_scope_is_written_sorted_and_read_back_equal()
    {
        CameraScope scope = CameraScope.NoneExcept("b", "a");

        Assert.Equal("{\"kind\":\"noneExcept\",\"cameras\":[\"a\",\"b\"]}", CameraScopeJson.Write(scope));
        Assert.Equal(scope, CameraScopeJson.Read(CameraScopeJson.Write(scope)));
    }

    [Fact]
    public void A_deleted_camera_leaves_a_modules_list_and_a_later_one_of_its_id_is_not_reached()
    {
        using var meter = new System.Diagnostics.Metrics.Meter("Bullseye.Control");
        var modules = new AddedModuleStore(_database, _time, new AddedModuleStoreTests.KeptAudit());
        UserRecord ann = MakeUser(new AccountStore(_database, _time, meter, 1_000), "Ann", Role.Admin, CameraScope.All, CameraScope.All);
        _store.Add(Camera("dune"), Secret());
        _store.Add(Camera("pantry", "192.0.2.11"), Secret());
        long With(params string[]? cameras)
        {
            long number = modules.Add(ann).Module.Number;
            modules.Change(number, module => module with { Cameras = cameras });
            return number;
        }

        (long both, long one, long all, long early) = (With("dune", "pantry"), With("dune"), With(null), With("fence"));
        IReadOnlyList<string>? CamerasOf(long number) => modules.List().Single(module => module.Number == number).Cameras;
        bool Reaches(long number, string camera) => modules.List().Single(module => module.Number == number).ToActor().Scope?.Contains(camera) ?? true;

        _store.Delete("dune");
        Assert.Equal(["pantry"], CamerasOf(both)!);
        Assert.Empty(CamerasOf(one)!);
        Assert.Null(CamerasOf(all));

        // A new camera takes the id: only a module for every camera reaches it. So with an id a list held before there was such a camera.
        Assert.True(_store.ReleaseRetiredId("dune"));
        _store.Add(Camera("dune"), Secret());
        _store.Add(Camera("fence", "192.0.2.12"), Secret());
        Assert.Equal([false, false, true], new[] { both, one, all }.Select(number => Reaches(number, "dune")));
        Assert.False(Reaches(early, "fence"));
        Assert.Empty(CamerasOf(one)!);
        Assert.Empty(CamerasOf(early)!);
    }
}
