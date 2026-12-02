using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class TalkAuditTests : IDisposable
{
    private const string OldEditor = "live,playback,playbackDownload,editDeviceSettings";
    private const string OldFull = "live,playback,playbackDownload,deleteFootage,editDeviceSettings,removeDevice";

    private static readonly CameraRecord Porch = new("porch", "Porch", "Maker", "Model", "192.0.2.10", null, null, null, DateTimeOffset.UnixEpoch);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;
    private readonly MediaTickets _tickets;
    private readonly KeptAudit _audit = new();

    public TalkAuditTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
        _tickets = new MediaTickets(Path.Combine(_directory.Path, MediaTickets.FileName), _time, NullLogger.Instance);
    }

    public void Dispose()
    {
        _database.Dispose();
        _meter.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void A_user_without_talk_is_refused_a_talk_ticket_and_the_refusal_is_audited()
    {
        UserRecord viewer = MakeUser("Userf", Role.Viewer, PermissionRules.DefaultFor(Role.Viewer));

        string? ticket = TalkAudit.TryIssueTicket(viewer, null, Porch, _tickets, _audit, "192.0.2.50");

        Assert.Null(ticket);
        AuditEntry row = Assert.Single(_audit.Entries);
        Assert.Equal(AuditActions.TalkRefused, row.Action);
        Assert.Equal("refused", row.Outcome);
        Assert.Equal(viewer.Id, row.ActorId);
        Assert.Equal("Userf", row.ActorName);
        Assert.Equal("porch", row.CameraId);
        Assert.Equal("Userf was refused talking through Porch (no talk permission).", row.Description);
        Assert.NotNull(row.FoldKey);
    }

    [Fact]
    public void An_editor_gets_a_talk_ticket_that_opens_talk_only_and_nothing_is_audited()
    {
        UserRecord editor = MakeUser("Ed", Role.Editor, PermissionRules.DefaultFor(Role.Editor));

        string? ticket = TalkAudit.TryIssueTicket(editor, null, Porch, _tickets, _audit, null);

        Assert.NotNull(ticket);
        Assert.Empty(_audit.Entries);
        Assert.True(_tickets.Signer.TryRead(ticket, "porch", MediaTicket.TalkStream, MediaTicket.UseTalk, out _));
        Assert.False(_tickets.Signer.TryRead(ticket, "porch", MediaTicket.TalkStream, MediaTicket.UseLive, out _));
    }

    [Fact]
    public void A_talk_session_is_one_audit_row_with_user_camera_how_and_seconds()
    {
        UserRecord editor = MakeUser("Ed", Role.Editor, PermissionRules.DefaultFor(Role.Editor));

        AuditEntry row = TalkAudit.Session(editor, Porch, TalkAudit.HowBackchannel, TimeSpan.FromSeconds(12.4), "192.0.2.50");
        AuditEntry vendor = TalkAudit.Session(editor, Porch, TalkAudit.HowVendor, TimeSpan.FromSeconds(3.5), null);

        Assert.Equal(AuditActions.TalkSession, row.Action);
        Assert.Equal("done", row.Outcome);
        Assert.Equal(editor.Id, row.ActorId);
        Assert.Equal("porch", row.CameraId);
        Assert.Equal("Ed talked through Porch for 12 s, over its ONVIF backchannel.", row.Description);
        Assert.Equal("Ed talked through Porch for 4 s, over its audio API.", vendor.Description);
        Assert.Null(row.FoldKey);
        Assert.Throws<ArgumentException>(() => TalkAudit.Session(editor, Porch, "smoke_signals", TimeSpan.FromSeconds(1), null));
    }

    [Fact]
    public void The_talk_audit_actions_are_in_the_contract_list()
    {
        Assert.Equal(["talk_session", "talk_refused"], AuditActions.All.SkipWhile(name => name != "talk_session").Take(2));
    }

    [Fact]
    public void An_existing_editor_keeps_the_editor_preset_and_gains_talk_once()
    {
        UserRecord editor = MakeUser("Ed", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        Store(editor.Id, OldEditor);

        Assert.Equal(1, TalkAudit.GrantToExistingUsers(_accounts, _audit));

        Assert.Equal(OldEditor + ",talk", Stored(editor.Id));
        Assert.Equal(PermissionRules.EditorBeforeTalk | Permissions.Talk, _accounts.FindUser(editor.Id)!.Permissions);
        AuditEntry note = Assert.Single(_audit.Entries);
        Assert.Equal(AuditActions.UserChanged, note.Action);
        Assert.Equal("system", note.ActorKind);
        Assert.Equal("Ed", note.Target);
        Assert.Equal("Ed gained the talk permission: the update to two-way audio gives it to the editor's default set.", note.Description);

        // Run again: nothing more. An admin then takes talk away on purpose; a later start does not give it back.
        Assert.Equal(0, TalkAudit.GrantToExistingUsers(_accounts, _audit));
        Store(editor.Id, OldEditor);
        Assert.Equal(0, TalkAudit.GrantToExistingUsers(_accounts, _audit));
        Assert.Equal(OldEditor, Stored(editor.Id));
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public void Full_sets_and_empty_admin_and_editor_rows_gain_talk_and_every_other_set_is_unchanged()
    {
        UserRecord admin = MakeUser("Ada", Role.Admin, Permissions.All);
        UserRecord custom = MakeUser("Cus", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        UserRecord fullEditor = MakeUser("Fey", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        UserRecord oldRowEditor = MakeUser("Old", Role.Editor, PermissionRules.DefaultFor(Role.Editor));
        UserRecord viewer = MakeUser("Vic", Role.Viewer, PermissionRules.DefaultFor(Role.Viewer));
        UserRecord oldRowViewer = MakeUser("Vio", Role.Viewer, PermissionRules.DefaultFor(Role.Viewer));
        Store(admin.Id, OldFull);
        Store(custom.Id, "live,playback,editDeviceSettings");
        Store(fullEditor.Id, OldFull);
        Store(oldRowEditor.Id, string.Empty);
        Store(oldRowViewer.Id, string.Empty);
        string viewerBefore = Stored(viewer.Id);

        Assert.Equal(3, TalkAudit.GrantToExistingUsers(_accounts, _audit));

        Assert.Equal(OldFull + ",talk", Stored(admin.Id));
        Assert.Equal(OldFull + ",talk", Stored(fullEditor.Id));
        Assert.Equal(OldEditor + ",talk", Stored(oldRowEditor.Id));
        Assert.Equal("live,playback,editDeviceSettings", Stored(custom.Id));
        Assert.Equal(viewerBefore, Stored(viewer.Id));
        Assert.Equal(string.Empty, Stored(oldRowViewer.Id));
        Assert.Equal(["Ada", "Fey", "Old"], _audit.Entries.Select(entry => entry.Target));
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
