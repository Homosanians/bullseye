using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PtzGrantTests : IDisposable
{
    private const string OldEditor = "live,playback,playbackDownload,editDeviceSettings,talk";
    private const string OldFull = "live,playback,playbackDownload,deleteFootage,editDeviceSettings,removeDevice,talk";
    private const string OldViewer = "live,playback,playbackDownload";

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 4, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;
    private readonly KeptAudit _audit = new();

    public PtzGrantTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
    }

    public void Dispose()
    {
        _database.Dispose();
        _meter.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Admins_and_every_set_with_edit_device_settings_gain_ptz_once_and_viewers_do_not()
    {
        UserRecord admin = MakeUser("Ada", Role.Admin, Permissions.All);
        UserRecord editor = MakeUser("Ed", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        UserRecord custom = MakeUser("Cus", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        UserRecord viewer = MakeUser("Vic", Role.Viewer, PermissionRules.DefaultFor(Role.Viewer));
        UserRecord oldRowViewer = MakeUser("Vio", Role.Viewer, PermissionRules.DefaultFor(Role.Viewer));
        Store(admin.Id, OldFull);
        Store(editor.Id, OldEditor);
        Store(custom.Id, "live,editDeviceSettings");
        Store(viewer.Id, OldViewer);
        Store(oldRowViewer.Id, string.Empty);

        Assert.Equal(3, PtzGrant.GrantToExistingUsers(_accounts, _audit));

        Assert.Equal(OldFull + ",ptz", Stored(admin.Id));
        Assert.Equal(OldEditor + ",ptz", Stored(editor.Id));
        Assert.Equal("live,editDeviceSettings,ptz", Stored(custom.Id));
        Assert.Equal(OldViewer, Stored(viewer.Id));
        Assert.Equal(string.Empty, Stored(oldRowViewer.Id));
        Assert.Equal(PermissionRules.DefaultFor(Role.Editor), _accounts.FindUser(editor.Id)!.Permissions);
        Assert.Equal(["Ada", "Cus", "Ed"], _audit.Entries.Select(entry => entry.Target));
        AuditEntry note = _audit.Entries[2];
        Assert.Equal(AuditActions.UserChanged, note.Action);
        Assert.Equal("system", note.ActorKind);
        Assert.Equal(
            "Ed gained the permission to move the camera (PTZ): the update that makes it a permission of its own gives it to everyone who may edit device settings.",
            note.Description);

        // Run again: nothing more. An admin then takes Ptz away on purpose; a later start does not give it back.
        Store(editor.Id, OldEditor);
        Assert.Equal(0, PtzGrant.GrantToExistingUsers(_accounts, _audit));
        Assert.Equal(OldEditor, Stored(editor.Id));
        Assert.Equal(3, _audit.Entries.Count);
    }

    [Fact]
    public void On_a_database_from_before_talk_the_grant_of_talk_runs_first_and_both_are_kept()
    {
        UserRecord editor = MakeUser("Ed", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        Store(editor.Id, "live,playback,playbackDownload,editDeviceSettings");

        Assert.Equal(1, TalkAudit.GrantToExistingUsers(_accounts, _audit));
        Assert.Equal(1, PtzGrant.GrantToExistingUsers(_accounts, _audit));

        Assert.Equal(OldEditor + ",ptz", Stored(editor.Id));
    }

    private UserRecord MakeUser(string name, Role role, Permissions permissions) =>
        _accounts.CreateUser(new NewUser(name, null, role, permissions, CameraScope.All, role == Role.Viewer ? CameraScope.None : CameraScope.All, "correct horse battery"));

    private void Store(string id, string permissions)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE users SET permissions = $p WHERE id = $id;";
        command.Parameters.AddWithValue("$p", permissions);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private string Stored(string id)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT permissions FROM users WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return (string)command.ExecuteScalar()!;
    }

    private sealed class KeptAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry) => Entries.Add(entry);
    }
}
