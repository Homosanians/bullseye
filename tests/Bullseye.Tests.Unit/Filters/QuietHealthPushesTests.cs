using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The admins of a box made before the quieter health defaults were subscribed by push to a camera recording its sub stream only and to every
/// camera's own recovery. Once, at start, those subscriptions are taken back, but only the ones still exactly as they were made.
/// </summary>
public sealed class QuietHealthPushesTests
{
    private static readonly string[] Quieted =
    [
        NotificationTriggers.RecordingDegraded,
        NotificationTriggers.RecordingDegradedEnded,
        NotificationTriggers.CameraStreamDownEnded,
        NotificationTriggers.CameraStreamFlappingEnded,
        NotificationTriggers.RecordingGapsEnded,
    ];

    private static string AddUser(ControlHostFixture host, string name, Role role) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, role, PermissionRules.DefaultFor(role), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    private static string AdminId(ControlHostFixture host) =>
        host.Services.GetRequiredService<AccountStore>().ListUsers().First(user => user.Role == Role.Admin).Id;

    private static QuietHealthPushes Run(ControlHostFixture host) =>
        new(host.Services.GetRequiredService<ControlDatabase>(), NullLogger.Instance);

    /// <summary>A subscription as the old defaults made it: push only, its own channels, never changed since.</summary>
    private static void AsMade(ControlHostFixture host, string user, string trigger, string channels = "[\"push\"]", long createdMs = 1_000, long updatedMs = 1_000) =>
        Execute(host, "INSERT INTO subscriptions (id, user_id, filter_id, channels, level, set_by, created_ms, updated_ms) "
            + $"VALUES ('{user}-{trigger}', '{user}', '{SystemFilters.IdOf(trigger)}', '{channels}', 'normal', 'self', {createdMs}, {updatedMs}) "
            + "ON CONFLICT (user_id, filter_id) DO UPDATE SET channels = excluded.channels, created_ms = excluded.created_ms, updated_ms = excluded.updated_ms;");

    private static void NotDone(ControlHostFixture host) => Execute(host, $"DELETE FROM meta WHERE key = '{QuietHealthPushes.DoneKey}';");

    private static string? Channels(ControlHostFixture host, string user, string trigger) =>
        host.Services.GetRequiredService<SubscriptionStore>().Of(user, SystemFilters.IdOf(trigger)) is { } s ? string.Join(",", s.Channels) : null;

    private static void Execute(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    [Fact]
    public async Task An_admins_untouched_old_default_rows_are_taken_back_and_nothing_else()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string admin = AdminId(host);
        string edited = AddUser(host, "edna", Role.Admin);
        string viewer = AddUser(host, "vic", Role.Viewer);
        foreach (string trigger in Quieted)
        {
            AsMade(host, admin, trigger);
        }

        // Changed by its user since it was made, or set to more than push: theirs, kept.
        AsMade(host, edited, NotificationTriggers.RecordingDegraded, updatedMs: 2_000);
        AsMade(host, edited, NotificationTriggers.RecordingGapsEnded, channels: "[\"push\",\"email\"]");

        // Not an admin's: the old defaults never made it, so whoever made it chose it.
        AsMade(host, viewer, NotificationTriggers.RecordingDegraded);

        // A loss of footage is still pushed.
        AsMade(host, admin, NotificationTriggers.RecordingGaps);
        NotDone(host);

        Assert.Equal(5, Run(host).Run());

        Assert.All(Quieted, trigger => Assert.Null(Channels(host, admin, trigger)));
        Assert.Equal("push", Channels(host, admin, NotificationTriggers.RecordingGaps));
        Assert.Equal("push", Channels(host, edited, NotificationTriggers.RecordingDegraded));
        Assert.Equal("push,email", Channels(host, edited, NotificationTriggers.RecordingGapsEnded));
        Assert.Equal("push", Channels(host, viewer, NotificationTriggers.RecordingDegraded));
    }

    [Fact]
    public async Task A_row_set_by_an_admin_following_its_level_paused_or_with_quiet_hours_is_kept()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string admin = AdminId(host);
        AsMade(host, admin, NotificationTriggers.RecordingDegraded);
        AsMade(host, admin, NotificationTriggers.RecordingDegradedEnded);
        AsMade(host, admin, NotificationTriggers.CameraStreamDownEnded);
        AsMade(host, admin, NotificationTriggers.CameraStreamFlappingEnded);
        Execute(host, $"UPDATE subscriptions SET set_by = 'admin' WHERE filter_id = '{SystemFilters.IdOf(NotificationTriggers.RecordingDegraded)}';");
        Execute(host, $"UPDATE subscriptions SET follows_level = 1 WHERE filter_id = '{SystemFilters.IdOf(NotificationTriggers.RecordingDegradedEnded)}';");
        Execute(host, $"UPDATE subscriptions SET paused_until_ms = 9000000000000 WHERE filter_id = '{SystemFilters.IdOf(NotificationTriggers.CameraStreamDownEnded)}';");
        Execute(host, $"UPDATE subscriptions SET quiet_hours = '22:00-07:00' WHERE filter_id = '{SystemFilters.IdOf(NotificationTriggers.CameraStreamFlappingEnded)}';");
        NotDone(host);

        Assert.Equal(0, Run(host).Run());

        Assert.Equal("push", Channels(host, admin, NotificationTriggers.RecordingDegraded));
        Assert.Equal("push", Channels(host, admin, NotificationTriggers.RecordingDegradedEnded));
        Assert.Equal("push", Channels(host, admin, NotificationTriggers.CameraStreamDownEnded));
        Assert.Equal("push", Channels(host, admin, NotificationTriggers.CameraStreamFlappingEnded));
    }

    [Fact]
    public async Task Before_the_health_filters_were_made_it_waits_and_takes_nothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string admin = AdminId(host);
        AsMade(host, admin, NotificationTriggers.RecordingDegraded);
        NotDone(host);
        Execute(host, $"DELETE FROM meta WHERE key = '{HealthSystemFilters.DoneKey}';");

        Assert.Null(Run(host).Run());
        Assert.Equal("push", Channels(host, admin, NotificationTriggers.RecordingDegraded));

        // Once they were, the next start takes it.
        Execute(host, $"INSERT INTO meta (key, value) VALUES ('{HealthSystemFilters.DoneKey}', '1');");
        Assert.Equal(1, Run(host).Run());
    }

    [Fact]
    public async Task It_runs_once_so_a_row_the_admin_turns_back_on_stays()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string admin = AdminId(host);
        AsMade(host, admin, NotificationTriggers.RecordingDegraded);
        NotDone(host);
        Assert.Equal(1, Run(host).Run());

        // The admin wants it back, exactly as it was: a second start takes nothing.
        AsMade(host, admin, NotificationTriggers.RecordingDegraded);
        Assert.Null(Run(host).Run());

        Assert.Equal("push", Channels(host, admin, NotificationTriggers.RecordingDegraded));
    }

    [Fact]
    public async Task A_new_box_has_nothing_to_take_back_and_is_marked_done()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        // The host ran it at start: a new box's admin never had these rows.
        Assert.Null(Run(host).Run());
        Assert.All(Quieted, trigger => Assert.Null(Channels(host, AdminId(host), trigger)));
    }
}
