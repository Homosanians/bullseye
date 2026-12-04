using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public class MediaLinkTests
{
    private const string MadeUpPassword = "p-5d2e-made-up-camera-password";

    internal static long AddCamera(ControlHostFixture host, string id) => host.Services.GetRequiredService<CameraStore>().Add(
        new CameraRecord(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow()),
        new CameraSecret("viewer", MadeUpPassword, new Uri($"rtsp://192.0.2.10/{id}"), null));

    /// <summary>Spoils a camera's sealed login, as a key file that is not the one it was sealed with would.</summary>
    internal static void SpoilLogin(ControlHostFixture host, string id)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE cameras SET secret = randomblob(64) WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    /// <summary>
    /// A host whose only timer on the test clock is the link's, for the tests that read the link's waits from the clock. The PTZ home
    /// tracker polls on that clock, autotrack ticks on it every 200 ms, the scene scheduler every second, the scene sweep every ten minutes,
    /// a person's pending delete is tried again on it every minute, face retention sweeps on it hourly and the modes clock wakes on it at
    /// least hourly, and their tests need them, so they are left out here rather than in the fixture.
    /// They are told by what the host builds, not by how it is registered: a service registered behind a condition (face retention
    /// runs only when a module owns the galleries) is built as an <see cref="Microsoft.Extensions.Hosting.IHostedService"/>.
    /// </summary>
    private static Task<ControlHostFixture> StartWithOnlyTheLinksTimerAsync() => ControlHostFixture.StartAsync(services =>
    {
        for (int i = 0; i < services.Count; i++)
        {
            if (services[i] is { ServiceType: var type, ImplementationFactory: { } build } && type == typeof(Microsoft.Extensions.Hosting.IHostedService))
            {
                services[i] = ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService>(provider => build(provider) switch
                {
                    Bullseye.Control.Host.Analysis.PtzHomeTracker or Bullseye.Control.Host.Autotrack.AutotrackService
                        or NeedsLogs<Bullseye.Control.Host.Faces.FaceRetentionSweep> or NeedsLogs<Bullseye.Control.Host.Faces.IdentityDeletionResume>
                        or Bullseye.Control.Host.HomeAway.ModeClock
                        or NeedsLogs<Bullseye.Control.Host.Tier2.SceneScheduler> or NeedsLogs<Bullseye.Control.Host.SmartSearch.SceneSweep>
                        or Bullseye.Control.Host.Updates.AutoUpdate => new LeftOut(),
                    var hosted => (Microsoft.Extensions.Hosting.IHostedService)hosted,
                });
            }
        }
    });

    /// <summary>The place of a hosted service with a timer on the test clock, left out of <see cref="StartWithOnlyTheLinksTimerAsync"/>.</summary>
    private sealed class LeftOut : Microsoft.Extensions.Hosting.IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task The_media_core_is_brought_to_the_control_planes_version_and_then_left_alone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLink link = host.Services.GetRequiredService<MediaLink>();
        AddCamera(host, "gate");

        await link.SyncOnceAsync(CancellationToken.None);
        await link.SyncOnceAsync(CancellationToken.None);

        Assert.Equal(1, Assert.Single(host.Media.Applied).Version);
        Assert.Equal("gate", Assert.Single(host.Media.Applied[0].Cameras).Id);
        Assert.Equal(Wire.ContractRevision.Current, host.Media.Applied[0].ContractRevision);
        Assert.True(link.Reachable);
        Assert.Equal((1L, PushOutcome.Applied), (link.Snapshot.LastPush!.Version, link.Snapshot.LastPush.Outcome));
    }

    [Fact]
    public void A_clip_may_be_locked_only_while_a_media_core_of_the_right_revision_answers()
    {
        MediaLinkSnapshot answering(int revision) => MediaLinkSnapshot.Initial with { Reachable = true, Status = new Wire.StatusReply { ContractRevision = revision } };

        Assert.False(MediaLinkSnapshot.Initial.CoreKeepsLockedFootage);
        Assert.False(answering(1).CoreKeepsLockedFootage);
        Assert.True(answering(2).CoreKeepsLockedFootage);
        Assert.False((answering(2) with { Reachable = false }).CoreKeepsLockedFootage);
    }

    [Fact]
    public async Task Nothing_is_pushed_while_nothing_was_ever_configured()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        await host.SyncAsync();

        Assert.Empty(host.Media.Applied);
        Assert.True(host.Link.Reachable);
    }

    [Fact]
    public async Task A_media_core_that_was_down_gets_the_newest_configuration_when_it_is_back()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLink link = host.Services.GetRequiredService<MediaLink>();
        host.Media.Down = true;
        AddCamera(host, "gate");
        await link.SyncOnceAsync(CancellationToken.None);
        Assert.False(link.Reachable);
        AddCamera(host, "yard");

        host.Media.Down = false;
        await link.SyncOnceAsync(CancellationToken.None);

        Assert.Equal(2, Assert.Single(host.Media.Applied).Version);
        Assert.Equal(["gate", "yard"], host.Media.Applied[0].Cameras.Select(camera => camera.Id));
    }

    [Fact]
    public async Task At_every_reconnect_the_configuration_is_pushed_again_whatever_the_versions_say()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        await host.SyncAsync();

        host.Media.Down = true;
        await host.SyncAsync();
        host.Media.Down = false;
        await host.SyncAsync();
        await host.SyncAsync();

        Assert.Equal([1L, 1L], host.Media.Applied.Select(desired => desired.Version));
    }

    [Fact]
    public async Task A_media_core_that_runs_a_newer_version_than_the_database_knows_is_told_the_databases()
    {
        // The database was restored from a backup; the media core still runs what it was last told.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Status.AppliedVersion = 40;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "gate", RunsVersion = 40 });
        AddCamera(host, "gate");

        await host.Services.GetRequiredService<MediaLink>().SyncOnceAsync(CancellationToken.None);

        Assert.Equal(41, Assert.Single(host.Media.Applied).Version);
        Assert.Equal(41, host.Services.GetRequiredService<ControlDatabase>().ConfigVersion);
        Assert.NotNull(host.Link.Snapshot.DatabaseBehindAt);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("newer than this database's 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_media_core_ahead_that_runs_no_camera_is_passed_without_a_warning()
    {
        // A media core started from a file says version 1 and may run nothing: there is nothing to replace.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Status.AppliedVersion = 1;
        AddCamera(host, "gate");
        host.Services.GetRequiredService<CameraStore>().Delete("gate");

        // The database is at 2 now; make the media core run 5 with nothing in it.
        host.Media.Status.AppliedVersion = 5;
        await host.SyncAsync();

        Assert.Equal(6, Assert.Single(host.Media.Applied).Version);
        Assert.Null(host.Link.Snapshot.DatabaseBehindAt);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("newer than this database", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_database_behind_whose_configuration_would_stop_recording_is_held_until_an_admin_confirms()
    {
        // A wiped database, or one restored from a backup made before "gate" was added.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Media.Status.AppliedVersion = 12;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "gate", RunsVersion = 12 });
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "yard", RunsVersion = 12 });
        AddCamera(host, "yard");

        await host.SyncAsync();
        host.Link.Changed();
        await host.SyncAsync();

        Assert.Empty(host.Media.Applied);
        Assert.Equal(1, host.Services.GetRequiredService<ControlDatabase>().ConfigVersion);
        ReplacementHold hold = host.Link.Snapshot.ReplacementHeld!;
        Assert.Equal((12L, 1L, false), (hold.Runs, hold.Database, hold.AnotherControlPlane));
        Assert.Equal(["gate"], hold.WouldStop);

        await AuditHooksTests.StartAuditAsync(host);
        using HttpResponseMessage confirmed = await host.Client.PostAsync("api/v1/media/replace", null);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, confirmed.StatusCode);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(_ => true);

        Assert.Equal((13L, "yard"), (pushed.Version, Assert.Single(pushed.Cameras).Id));
        Assert.Contains(await AuditHooksTests.FlushAuditAsync(host), row => row.Action == "media_replaced" && row.Description == "admin let this database's configuration replace the recorder's.");
        Assert.Null(host.Link.Snapshot.ReplacementHeld);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("admin confirmed at", StringComparison.Ordinal) && line.Message.Contains("1 camera(s) it records will stop", StringComparison.Ordinal));
    }

    /// <summary>A media core at version 2 that records "old", facing a database that does not list it.</summary>
    private static async Task<ControlHostFixture> HeldAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Media.Status.AppliedVersion = 2;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "old", RunsVersion = 2 });
        await host.SyncAsync();
        Assert.NotNull(host.Link.Snapshot.ReplacementHeld);
        return host;
    }

    private static async Task EditAsync(ControlHostFixture host, string camera)
    {
        AddCamera(host, camera);
        host.Link.Changed();
        await host.SyncAsync();
    }

    [Fact]
    public async Task A_held_replacement_stays_held_through_edits_that_take_the_database_past_the_media_cores_version()
    {
        await using ControlHostFixture host = await HeldAsync();

        // Each edit raises the database's version by one: 1, 2 (the media core's), 3, 4.
        foreach (string camera in new[] { "new1", "new2", "new3", "new4" })
        {
            await EditAsync(host, camera);
        }

        Assert.Empty(host.Media.Applied);
        Assert.Equal(4, host.Services.GetRequiredService<ControlDatabase>().ConfigVersion);
        Assert.Equal((2L, "old"), (host.Link.Snapshot.ReplacementHeld!.Runs, Assert.Single(host.Link.Snapshot.ReplacementHeld.WouldStop)));

        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await host.Client.PostAsync("api/v1/media/replace", null)).StatusCode);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(_ => true);

        Assert.Equal(["new1", "new2", "new3", "new4"], pushed.Cameras.Select(camera => camera.Id));
        Assert.Null(host.Services.GetRequiredService<ControlDatabase>().ReplacementHold());
    }

    [Fact]
    public async Task A_held_replacement_stays_held_across_a_restart_of_the_control_plane()
    {
        await using ControlHostFixture host = await HeldAsync();
        await EditAsync(host, "new1");
        await EditAsync(host, "new2");
        await EditAsync(host, "new3");

        // A new link on the same database: what a restarted control plane has, with nothing in memory.
        using var meter = new Meter("restart-test");
        using var restarted = new MediaLink(
            host.Media,
            host.Services.GetRequiredService<ControlDatabase>(),
            host.Services.GetRequiredService<CameraStore>(),
            host.Services.GetRequiredService<SettingsStore>(),
            host.Time,
            host.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
            meter);
        await restarted.SyncOnceAsync(CancellationToken.None);

        Assert.Empty(host.Media.Applied);
        Assert.Equal(["old"], restarted.Snapshot.ReplacementHeld!.WouldStop);
    }

    [Fact]
    public async Task A_held_replacement_ends_by_itself_once_nothing_would_stop()
    {
        await using ControlHostFixture host = await HeldAsync();

        // The admin adds the camera again: the push stops nothing any more.
        await EditAsync(host, "old");

        Wire.DesiredConfiguration pushed = Assert.Single(host.Media.Applied);
        Assert.Equal((3L, "old"), (pushed.Version, Assert.Single(pushed.Cameras).Id));
        Assert.Null(host.Link.Snapshot.ReplacementHeld);
        Assert.Null(host.Services.GetRequiredService<ControlDatabase>().ReplacementHold());
    }

    [Fact]
    public async Task A_confirmation_is_for_the_version_held_and_a_media_core_that_moved_on_is_held_anew()
    {
        await using ControlHostFixture host = await HeldAsync();
        host.Media.HoldStatus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await host.Client.PostAsync("api/v1/media/replace", null)).StatusCode);

        // Before the link's next pass, the media core runs another version, still with "old".
        host.Media.Status.AppliedVersion = 5;
        host.Media.Status.Cameras[0].RunsVersion = 5;
        host.Media.HoldStatus.SetResult();
        await host.SyncAsync();
        await host.SyncAsync();

        Assert.Empty(host.Media.Applied);
        Assert.Equal(5, host.Link.Snapshot.ReplacementHeld!.Runs);
        Assert.Equal(5, host.Services.GetRequiredService<ControlDatabase>().ReplacementHold()!.Runs);
    }

    [Fact]
    public async Task A_confirmation_with_nothing_held_is_404_and_arms_nothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage answer = await host.Client.PostAsync("api/v1/media/replace", null);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, answer.StatusCode);
    }

    [Fact]
    public async Task A_held_replacement_is_decided_again_after_a_restart_since_the_version_was_not_raised()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Status.AppliedVersion = 12;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "gate", RunsVersion = 12 });

        await host.SyncAsync();

        // Nothing pushed, nothing raised: the database at 0 still, so a new control plane process holds the same.
        Assert.Empty(host.Media.Applied);
        Assert.Equal(0, host.Services.GetRequiredService<ControlDatabase>().ConfigVersion);
        Assert.NotNull(host.Link.Snapshot.ReplacementHeld);
    }

    [Fact]
    public async Task A_second_control_plane_pushing_to_the_same_media_core_is_not_fought_but_held()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Status.AppliedVersion = 40;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "gate", RunsVersion = 40 });
        AddCamera(host, "gate");
        await host.SyncAsync();
        Assert.Equal(41, Assert.Single(host.Media.Applied).Version);

        // The other control plane pushes its own, newer version.
        host.Media.Status.AppliedVersion = 50;
        for (int pass = 0; pass < 4; pass++)
        {
            host.Link.Changed();
            await host.SyncAsync();
        }

        Assert.Single(host.Media.Applied);
        Assert.True(host.Link.Snapshot.ReplacementHeld!.AnotherControlPlane);
        Assert.Empty(host.Link.Snapshot.ReplacementHeld.WouldStop);
    }

    [Fact]
    public async Task An_answer_that_a_newer_version_runs_is_met_with_a_version_past_it_once()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        host.Media.NewerArrives = 60;

        await host.SyncAsync();

        Assert.Equal(61, Assert.Single(host.Media.Applied).Version);
        Assert.Equal(61, host.Services.GetRequiredService<ControlDatabase>().ConfigVersion);
        Assert.Equal(2, host.Media.ApplyCalls);
    }

    [Fact]
    public async Task An_answer_of_older_version_at_or_below_what_was_sent_raises_past_both()
    {
        // A newer version waits in the media core: what runs is older than what was sent.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        AddCamera(host, "yard");
        host.Media.OlderOnce = 1;

        await host.SyncAsync();

        Assert.Equal(3, Assert.Single(host.Media.Applied).Version);
    }

    [Fact]
    public async Task A_media_core_that_always_answers_a_newer_version_gets_exactly_two_applies_a_pass()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        host.Media.AlwaysNewer = true;

        await host.SyncAsync();

        Assert.Equal(2, host.Media.ApplyCalls);
        Assert.Equal(PushOutcome.OlderVersion, host.Link.Snapshot.LastPush!.Outcome);

        // And then it is held as another control plane, not fought every pass.
        host.Link.Changed();
        await host.SyncAsync();
        Assert.Equal(2, host.Media.ApplyCalls);
        Assert.True(host.Link.Snapshot.ReplacementHeld!.AnotherControlPlane);
    }

    [Fact]
    public async Task A_pass_asked_for_while_the_links_own_pass_holds_an_apply_waits_its_turn()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.HoldApply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AddCamera(host, "gate");
        host.Link.Changed();
        await host.Media.ApplyBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        AddCamera(host, "yard");

        Task second = host.Link.SyncOnceAsync(CancellationToken.None);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, host.Media.ApplyCalls);
        host.Media.HoldApply.SetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, host.Media.MostInFlight);
        Assert.Equal([1L, 2L], host.Media.Applied.Select(desired => desired.Version));
    }

    [Fact]
    public async Task A_media_core_started_again_between_two_passes_is_a_connect_and_gets_the_push_again()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Status.StartedUnixMs = 1_791_878_400_000;
        AddCamera(host, "gate");
        await host.SyncAsync();
        await host.SyncAsync();
        Assert.Single(host.Media.Applied);

        // Started again by its supervisor within one interval, at the same version.
        host.Media.Status.StartedUnixMs = 1_791_878_460_000;
        await host.SyncAsync();

        Assert.Equal([1L, 1L], host.Media.Applied.Select(desired => desired.Version));
    }

    [Fact]
    public async Task A_configuration_refused_whole_is_not_sent_again_until_something_changes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        host.Media.RefuseWhole = "No.";

        await host.SyncAsync();
        await host.SyncAsync();
        await host.SyncAsync();
        Assert.Equal(1, host.Media.ApplyCalls);
        Assert.Single(host.Logs.Lines, line => line.Message.Contains("was refused whole", StringComparison.Ordinal));

        host.Link.Changed();
        await host.SyncAsync();
        Assert.Equal(2, host.Media.ApplyCalls);
    }

    [Fact]
    public async Task The_cameras_the_media_core_refuses_are_known_by_id_with_its_reason()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        AddCamera(host, "yard");
        host.Media.Refuse["yard"] = "The stream address is not one the recorder can use.";

        await host.SyncAsync();

        PushResult push = host.Link.Snapshot.LastPush!;
        Assert.Equal(PushOutcome.Applied, push.Outcome);
        Assert.Equal(new CameraRefusal("yard", "The stream address is not one the recorder can use."), Assert.Single(push.Refused));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("Camera yard was refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_answer_that_a_newer_push_was_applied_instead_is_recorded_as_superseded_with_its_refusals()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        host.Media.AnswerOutcome = Wire.ApplyOutcome.Superseded;
        host.Media.Refuse["gate"] = "Refused in the newer one.";

        await host.SyncAsync();

        Assert.True(host.Link.Reachable);
        Assert.Equal((PushOutcome.Superseded, "gate"), (host.Link.Snapshot.LastPush!.Outcome, Assert.Single(host.Link.Snapshot.LastPush.Refused).CameraId));
        Assert.Equal(1, host.Media.ApplyCalls);
    }

    [Fact]
    public async Task A_configuration_refused_whole_leaves_the_media_core_reachable_and_says_why()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        host.Media.RefuseWhole = "The segment length must be 2 to 600 seconds.";

        await host.SyncAsync();

        Assert.True(host.Link.Reachable);
        Assert.Equal((PushOutcome.Refused, "The segment length must be 2 to 600 seconds."), (host.Link.Snapshot.LastPush!.Outcome, host.Link.Snapshot.LastPush.Reason));
    }

    [Fact]
    public async Task A_change_is_pushed_on_the_links_own_task_and_changes_while_a_push_runs_make_one_more_with_the_newest()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.HoldApply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AddCamera(host, "gate");
        host.Link.Changed();
        await host.Media.ApplyBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // Three changes while the first push is held.
        AddCamera(host, "yard");
        host.Link.Changed();
        AddCamera(host, "door");
        host.Link.Changed();
        AddCamera(host, "shed");
        host.Link.Changed();
        host.Media.HoldApply.SetResult();

        Wire.DesiredConfiguration last = await host.Media.AppliedAsync(desired => desired.Version == 4);

        Assert.Equal(["door", "gate", "shed", "yard"], last.Cameras.Select(camera => camera.Id));
        Assert.Equal([1L, 4L], host.Media.Applied.Select(desired => desired.Version));
        Assert.Equal(1, host.Media.MostInFlight);
    }

    [Fact]
    public async Task The_api_is_never_held_up_by_a_media_core_that_does_not_answer()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        AddCamera(host, "gate");
        host.Media.HoldStatus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var giveUp = new CancellationTokenSource();
        Task stuck = host.Link.SyncOnceAsync(giveUp.Token);

        // A bound for a failing test only: a route that waits for the media core waits for good here.
        TimeSpan bound = TimeSpan.FromSeconds(5);
        using HttpResponseMessage devices = await host.Client.GetAsync("api/v1/devices").WaitAsync(bound);
        using HttpResponseMessage health = await host.Client.GetAsync("api/v1/health").WaitAsync(bound);
        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/devices/gate").WaitAsync(bound);

        Assert.Equal((System.Net.HttpStatusCode.OK, System.Net.HttpStatusCode.OK, System.Net.HttpStatusCode.NoContent), (devices.StatusCode, health.StatusCode, deleted.StatusCode));
        Assert.False(stuck.IsCompleted);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stuck);
    }

    [Fact]
    public async Task While_the_media_core_does_not_answer_it_is_asked_again_after_a_wait_that_doubles_up_to_a_bound()
    {
        await using ControlHostFixture host = await StartWithOnlyTheLinksTimerAsync();
        host.Media.Down = true;
        var waits = new List<TimeSpan>();

        // The link waits its interval after the first pass; each pass that finds the media core down waits longer.
        Assert.Equal(MediaLink.Interval, await host.Time.NextDelayAsync());
        host.Time.Advance(MediaLink.Interval);
        for (int i = 0; i < 7; i++)
        {
            TimeSpan wait = await host.Time.NextDelayAsync();
            waits.Add(wait);
            host.Time.Advance(wait);
        }

        Assert.Equal([1, 2, 4, 8, 16, 30, 30], waits.Select(wait => (int)wait.TotalSeconds));
        Assert.False(host.Link.Reachable);

        host.Media.Down = false;
        host.Time.Advance(await host.Time.NextDelayAsync());
        Assert.Equal(MediaLink.Interval, await host.Time.NextDelayAsync());
        Assert.True(host.Link.Reachable);
    }

    [Fact]
    public async Task A_change_while_the_media_core_is_away_does_not_make_the_link_ask_again_without_a_wait()
    {
        await using ControlHostFixture host = await StartWithOnlyTheLinksTimerAsync();
        Assert.Equal(MediaLink.Interval, await host.Time.NextDelayAsync());
        host.Media.Down = true;
        AddCamera(host, "gate");

        host.Link.Changed();

        // The change cuts the interval short; the pass finds the media core away and the link waits the backoff.
        Assert.Equal(TimeSpan.FromSeconds(1), await host.Time.NextDelayAsync());
        host.Link.Changed();
        Assert.Equal(2, host.Media.StatusCalls);
        Assert.Empty(host.Media.Applied);
    }

    [Fact]
    public async Task A_push_that_finds_the_media_core_gone_does_not_make_the_link_ask_again_without_a_wait()
    {
        await using ControlHostFixture host = await StartWithOnlyTheLinksTimerAsync();
        Assert.Equal(MediaLink.Interval, await host.Time.NextDelayAsync());
        host.Media.DownAtApply = true;
        AddCamera(host, "gate");

        host.Link.Changed();

        Assert.Equal(TimeSpan.FromSeconds(1), await host.Time.NextDelayAsync());
        Assert.Equal(2, host.Media.StatusCalls);
        Assert.Equal(1, host.Media.ApplyCalls);

        // The change is not lost: it is pushed when the media core answers again.
        host.Media.DownAtApply = false;
        host.Media.Down = false;
        host.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("gate", Assert.Single((await host.Media.AppliedAsync(_ => true)).Cameras).Id);
    }

    [Fact]
    public async Task A_camera_whose_login_does_not_open_is_kept_as_it_runs_and_every_other_change_goes_through()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        AddCamera(host, "yard");
        await host.SyncAsync();
        SpoilLogin(host, "gate");

        AddCamera(host, "door");
        host.Link.Changed();
        await host.SyncAsync();

        Wire.DesiredConfiguration pushed = host.Media.Applied[^1];
        Assert.Equal(["door", "yard"], pushed.Cameras.Select(camera => camera.Id));
        Assert.Equal(["gate"], pushed.KeptCameras);
        Assert.Equal((PushOutcome.Applied, "gate"), (host.Link.Snapshot.LastPush!.Outcome, Assert.Single(host.Link.Snapshot.LastPush.Kept)));
        Assert.Contains("gate", host.Link.Snapshot.NeedsLogin);

        // The fake, like the core, goes on running it with the version it had.
        Assert.Equal(2, host.Media.Status.Cameras.Single(camera => camera.CameraId == "gate").RunsVersion);

        host.Services.GetRequiredService<CameraStore>().Delete("gate");
        host.Link.Changed();
        await host.SyncAsync();

        Assert.Equal(["door", "yard"], host.Media.Applied[^1].Cameras.Select(camera => camera.Id));
    }

    [Fact]
    public async Task A_camera_whose_login_does_not_open_and_that_the_media_core_does_not_run_is_only_listed_as_kept()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        AddCamera(host, "yard");
        SpoilLogin(host, "gate");

        await host.SyncAsync();

        Assert.Equal(["yard"], Assert.Single(host.Media.Applied).Cameras.Select(camera => camera.Id));
        Assert.Equal(["gate"], host.Media.Applied[0].KeptCameras);
        Assert.Contains("gate", host.Link.Snapshot.NeedsLogin);
    }

    [Fact]
    public async Task The_id_of_a_deleted_camera_is_released_once_the_media_core_holds_no_footage_under_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AddCamera(host, "gate");
        await host.SyncAsync();
        cameras.Delete("gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300 };
        var footage = new List<Wire.Segment> { new() { StartUnixMs = 1, DurationMs = 60_000, SizeBytes = 10 } };
        host.Media.Segments = request => new Wire.SegmentsReply { Segments = { request.CameraId == "gate" && request.Role == Wire.StreamRole.Sub ? footage : [] } };

        host.Time.StepWallClock(MediaLink.RetiredCheckInterval);
        host.Time.Advance(MediaLink.RetiredCheckInterval);
        await host.SyncAsync();
        Assert.Contains(cameras.RetiredIds(), id => id.Id == "gate");

        footage.Clear();
        host.Time.StepWallClock(MediaLink.RetiredCheckInterval);
        host.Time.Advance(MediaLink.RetiredCheckInterval);
        await host.SyncAsync();
        Assert.DoesNotContain(cameras.RetiredIds(), id => id.Id == "gate");
        Assert.True(cameras.IsIdFree("gate"));
    }

    [Fact]
    public async Task The_id_of_a_camera_deleted_only_just_now_is_not_released_even_with_no_footage_listed()
    {
        // Its last segment may still be open, and an open segment has no index row yet.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AddCamera(host, "gate");
        await host.SyncAsync();
        host.Time.Advance(MediaLink.RetiredCheckInterval);
        cameras.Delete("gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300 };

        await host.SyncAsync();

        Assert.Contains(cameras.RetiredIds(), id => id.Id == "gate");
    }

    [Theory]
    [InlineData("index-rebuilt")]
    [InlineData("filesystem-unreadable")]
    [InlineData("storage-failing")]
    [InlineData("index-row-invalid")]
    [InlineData("index-incomplete")]
    public async Task No_id_is_released_while_the_media_core_says_its_index_may_not_be_whole(string kind)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AddCamera(host, "gate");
        await host.SyncAsync();
        cameras.Delete("gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300 };
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = kind, Severity = Wire.AlertSeverity.Warning, Message = "Something about the index." });

        host.Time.StepWallClock(MediaLink.RetiredCheckInterval);
        host.Time.Advance(MediaLink.RetiredCheckInterval);
        await host.SyncAsync();

        Assert.Contains(cameras.RetiredIds(), id => id.Id == "gate");
    }

    [Fact]
    public async Task No_id_is_released_by_a_media_core_that_cannot_list_segments()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AddCamera(host, "gate");
        await host.SyncAsync();
        cameras.Delete("gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300 };
        host.Media.Segments = _ => throw new MediaUnavailableException("The media core did not answer (Unimplemented).");

        host.Time.StepWallClock(MediaLink.RetiredCheckInterval);
        host.Time.Advance(MediaLink.RetiredCheckInterval);
        await host.SyncAsync();

        Assert.Contains(cameras.RetiredIds(), id => id.Id == "gate");
        Assert.True(host.Link.Reachable);
    }

    [Fact]
    public async Task No_id_is_released_on_an_empty_list_the_media_core_says_may_be_incomplete()
    {
        // While the index is still scanning the volume, "no segments" says nothing about the footage under the id:
        // the link must treat it as it does a refusal, and never ask for a partial list in the first place.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AddCamera(host, "gate");
        await host.SyncAsync();
        cameras.Delete("gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300 };
        var asked = new List<Wire.SegmentsRequest>();
        host.Media.Segments = request =>
        {
            asked.Add(request.Clone());
            return new Wire.SegmentsReply { IndexIncomplete = true };
        };

        host.Time.StepWallClock(MediaLink.RetiredCheckInterval);
        host.Time.Advance(MediaLink.RetiredCheckInterval);
        await host.SyncAsync();

        Assert.Contains(cameras.RetiredIds(), id => id.Id == "gate");
        Assert.False(cameras.IsIdFree("gate"));
        Assert.NotEmpty(asked);
        Assert.All(asked, request => Assert.False(request.AcceptIncomplete));
    }

    [Fact]
    public async Task No_log_line_holds_a_camera_password_and_nothing_the_link_keeps_does()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        host.Media.Refuse["gate"] = "Refused for the test.";
        await host.SyncAsync();
        host.Media.Down = true;
        await host.SyncAsync();

        Assert.DoesNotContain(MadeUpPassword, host.Logs.Text, StringComparison.Ordinal);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("Configuration version 1", StringComparison.Ordinal));
        Assert.DoesNotContain(MadeUpPassword, host.Link.Snapshot.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_link_does_is_measured_and_no_tag_holds_an_address_or_a_login()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using var readings = new MeterReadings(host.Services.GetRequiredService<Meter>());
        AddCamera(host, "gate");
        await host.SyncAsync();

        readings.Collect();

        Assert.Equal(1, readings.Sum("bullseye.control.media.pushes", "outcome", "applied"));
        Assert.Equal(1, readings.Last("bullseye.control.media.reachable"));
        Assert.Equal(1, readings.Last("bullseye.control.media.applied.version"));
        Assert.DoesNotContain(readings.Tags, tag => $"{tag.Value}".Contains("192.0.2.10", StringComparison.Ordinal) || $"{tag.Value}".Contains(MadeUpPassword, StringComparison.Ordinal) || $"{tag.Value}".Contains("viewer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_settings_layer_is_pushed_as_it_resolves()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        SettingsSaveResult saved = host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 90 });
        Assert.NotNull(saved.ConfigVersion);

        host.Link.Changed();
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Version == saved.ConfigVersion);

        Assert.Equal(90, pushed.Cameras[0].Retention.TotalDays);
    }
}
