using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class MediaLinkEventFootageTests
{
    private const string Motion = "motion";
    private const string Person = "person";

    /// <summary>A host whose own link is stopped (each test drives its passes), with a media core of the current revision and two cameras.</summary>
    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.Link.StopAsync(CancellationToken.None);
        host.Media.Status.ContractRevision = Wire.ContractRevision.Current;
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        return host;
    }

    private static BoxEvent Insert(ControlHostFixture host, string? camera, string source, string kind, TimeSpan startAgo, TimeSpan? endAgo)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        var e = new BoxEvent(EventIds.New(now - startAgo, RandomNumberGenerator.Create()), source, kind, camera, EventSeverity.Info, now - startAgo, endAgo is { } end ? now - end : null, "A message.", new Dictionary<string, string>());
        host.Events.Insert(e);
        return e;
    }

    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();

    private static Wire.CameraEventFootage Camera(Wire.EventFootage footage, string id) => Assert.Single(footage.Cameras, camera => camera.CameraId == id);

    /// <summary>A link of its own, as after a restart of the control plane, with the bus it subscribes to.</summary>
    private static MediaLink NewLink(ControlHostFixture host, IEventBus? bus = null) => new(
        host.Media,
        host.Services.GetRequiredService<ControlDatabase>(),
        host.Services.GetRequiredService<CameraStore>(),
        host.Services.GetRequiredService<SettingsStore>(),
        host.Time,
        host.Services.GetRequiredService<ILoggerFactory>(),
        host.Services.GetRequiredService<Meter>(),
        null,
        host.Events,
        bus);

    [Fact]
    public async Task The_counted_events_of_stored_cameras_are_sent_with_their_rolls_and_an_open_event_has_no_end()
    {
        await using ControlHostFixture host = await StartAsync();
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { PreRoll = TimeSpan.FromSeconds(20), PostRoll = TimeSpan.FromSeconds(30) }).IsSaved);
        BoxEvent person = Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(59));
        BoxEvent open = Insert(host, "yard", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(10), null);
        Insert(host, "gate", CameraEventSources.ProfileT, Motion, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(29));
        Insert(host, "gone", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(29));
        Insert(host, null, EventSources.System, SystemEventKinds.RecorderUnreachable, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(29));

        await host.SyncAsync();

        Wire.EventFootage sent = Assert.Single(host.Media.FootageSent);
        Assert.Equal(["gate", "yard"], sent.Cameras.Select(camera => camera.CameraId));
        Wire.CameraEventFootage gate = Camera(sent, "gate");
        Assert.Equal([Ms(person.StartUtc) - 20_000], gate.StartUnixMs);
        Assert.Equal([Ms(person.EndUtc!.Value) + 30_000], gate.EndUnixMs);
        Assert.False(gate.HasOpenFromUnixMs);
        Wire.CameraEventFootage yard = Camera(sent, "yard");
        Assert.Empty(yard.StartUnixMs);
        Assert.Equal(Ms(open.StartUtc) - 5_000, yard.OpenFromUnixMs);
        Assert.Equal(sent.Digest, ByteString.CopyFrom(SHA256.HashData(new Wire.EventFootage { Cameras = { sent.Cameras } }.ToByteArray())));
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_media_core_of_revision_two()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Media.Status.ContractRevision = 2;
        Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(59));

        await host.SyncAsync();
        host.Media.Down = true;
        await host.SyncAsync();
        host.Media.Down = false;
        await host.SyncAsync();

        Assert.Equal(0, host.Media.FootageCalls);
    }

    [Fact]
    public async Task The_set_is_sent_again_only_when_the_media_core_holds_another_digest()
    {
        await using ControlHostFixture host = await StartAsync();
        Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(59));
        await host.SyncAsync();
        await host.SyncAsync();
        Assert.Single(host.Media.FootageSent);

        // The media core started again without its saved set.
        host.Media.Status.StartedUnixMs = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        await host.SyncAsync();
        Assert.Single(host.Media.FootageSent);
        host.Media.Status.EventFootageDigest = ByteString.Empty;
        host.Media.Status.StartedUnixMs += 1_000;
        await host.SyncAsync();
        Assert.Equal(2, host.Media.FootageSent.Count);
        Assert.Equal(host.Media.FootageSent[0], host.Media.FootageSent[1]);

        // The control plane started again: the same set is not sent, a changed one is.
        using (MediaLink restarted = NewLink(host))
        {
            await restarted.SyncOnceAsync(CancellationToken.None);
        }

        Assert.Equal(2, host.Media.FootageSent.Count);
        Insert(host, "yard", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(4));
        using (MediaLink again = NewLink(host))
        {
            await again.SyncOnceAsync(CancellationToken.None);
        }

        Assert.Equal(3, host.Media.FootageSent.Count);
        Assert.Equal(["gate", "yard"], host.Media.FootageSent[2].Cameras.Select(camera => camera.CameraId));
    }

    [Fact]
    public async Task On_a_first_boot_the_link_that_reads_before_the_conversion_takes_the_boxs_own_wider_list_never_the_defaults()
    {
        // The media link may build the footage before the camera alarms conversion takes events.counted. Its first read
        // takes the list from the stored settings itself, so a list wider than the defaults (plain motion) protects its footage from the start.
        await using ControlHostFixture host = await StartAsync();
        Run(host, $$"""
            DELETE FROM meta WHERE key IN ('{{Bullseye.Control.Domain.Filters.CountedLists.MetaKey}}', '{{Bullseye.Control.Host.Alerts.CameraAlarmsMigration.DoneKey}}');
            INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"events.counted":[{"source":"onvif_profile_t"},{"source":"onvif_profile_m"}]}', 0)
                ON CONFLICT (scope) DO UPDATE SET json = excluded.json;
            """);
        host.Services.GetRequiredService<SettingsStore>().ForgetCountedBefore();
        BoxEvent motion = Insert(host, "gate", CameraEventSources.ProfileT, Motion, TimeSpan.FromHours(2), TimeSpan.FromHours(2) - TimeSpan.FromMinutes(1));

        using MediaLink link = NewLink(host);
        await link.SyncOnceAsync(CancellationToken.None);

        Assert.Equal([Ms(motion.StartUtc) - 5_000], Camera(host.Media.FootageSent[^1], "gate").StartUnixMs);
        Assert.Contains("onvif_profile_t", Scalar(host, $"SELECT value FROM meta WHERE key = '{Bullseye.Control.Domain.Filters.CountedLists.MetaKey}';"), StringComparison.Ordinal);
    }

    private static void Run(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private static string Scalar(ControlHostFixture host, string sql)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)command.ExecuteScalar()!;
    }

    [Fact]
    public async Task After_the_camera_alarms_conversion_a_keep_footage_rule_keeps_new_events_and_one_from_before_keeps_as_it_counted()
    {
        // The camera alarms conversion: the box converted at its start (the default list: the camera's analytics, our detector, tamper). An event from before keeps
        // its footage as events.counted said; a later one when a keep-footage rule's filter passed it ("Camera alarms": tamper, not motion).
        await using ControlHostFixture host = await StartAsync();
        Assert.NotNull(host.Services.GetRequiredService<Bullseye.Control.Host.Alerts.CameraAlarmsState>().ConvertedAt);
        BoxEvent before = Insert(host, "gate", CameraEventSources.ProfileT, "tamper", TimeSpan.FromHours(2), TimeSpan.FromHours(2) - TimeSpan.FromMinutes(1));
        Insert(host, "gate", CameraEventSources.ProfileT, Motion, TimeSpan.FromHours(1), TimeSpan.FromHours(1) - TimeSpan.FromMinutes(1));
        host.Time.Advance(TimeSpan.FromMinutes(5));
        var rules = host.Services.GetRequiredService<Bullseye.Control.Host.Alerts.EventRules>();
        BoxEvent tamper = Insert(host, "yard", CameraEventSources.ProfileT, "tamper", TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));
        BoxEvent motion = Insert(host, "yard", CameraEventSources.ProfileT, Motion, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));
        Assert.True(rules.Note(tamper).KeepsFootage);
        Assert.False(rules.Note(motion).KeepsFootage);

        await host.SyncAsync();
        Wire.EventFootage sent = host.Media.FootageSent[^1];
        Assert.Equal([Ms(before.StartUtc) - 5_000], Camera(sent, "gate").StartUnixMs);
        Assert.Equal([Ms(tamper.StartUtc) - 5_000], Camera(sent, "yard").StartUnixMs);
        Assert.Equal([Ms(tamper.EndUtc!.Value) + 10_000], Camera(sent, "yard").EndUnixMs);
    }

    [Fact]
    public async Task Camera_events_mark_the_set_changed_and_changes_within_thirty_seconds_give_one_rebuild()
    {
        await using ControlHostFixture host = await StartAsync();
        var bus = new DirectBus();
        using MediaLink link = NewLink(host, bus);
        await link.SyncOnceAsync(CancellationToken.None);
        Assert.Single(host.Media.FootageSent);

        bus.Publish(new EventChange(Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(4)), EventPhase.Ended));
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await link.SyncOnceAsync(CancellationToken.None);
        bus.Publish(new EventChange(Insert(host, "yard", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(3), null), EventPhase.Started));
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await link.SyncOnceAsync(CancellationToken.None);
        Assert.Single(host.Media.FootageSent);

        host.Time.Advance(MediaLink.EventFootageMinRebuild - TimeSpan.FromSeconds(20));
        await link.SyncOnceAsync(CancellationToken.None);
        await link.SyncOnceAsync(CancellationToken.None);
        Assert.Equal(2, host.Media.FootageSent.Count);
        Assert.Equal(["gate", "yard"], host.Media.FootageSent[1].Cameras.Select(camera => camera.CameraId));

        // An event of the box marks nothing: a camera event logged without a change waits for the regular rebuild.
        Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));
        bus.Publish(new EventChange(Insert(host, null, EventSources.System, SystemEventKinds.RecorderUnreachable, TimeSpan.FromMinutes(1), null), EventPhase.Started));
        host.Time.Advance(MediaLink.EventFootageMinRebuild);
        await link.SyncOnceAsync(CancellationToken.None);
        Assert.Equal(2, host.Media.FootageSent.Count);

        host.Time.Advance(MediaLink.EventFootageRefresh);
        await link.SyncOnceAsync(CancellationToken.None);
        Assert.Equal(3, host.Media.FootageSent.Count);
        Assert.Equal(2, Camera(host.Media.FootageSent[2], "gate").StartUnixMs.Count);
    }

    [Fact]
    public async Task A_refused_set_is_said_once_and_not_sent_again_until_it_changes()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Media.RefuseFootage = "Too many ranges.";
        Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(59));
        await host.SyncAsync();
        host.Link.EventFootageChanged();
        host.Time.Advance(MediaLink.EventFootageMinRebuild);
        await host.SyncAsync();
        Assert.Equal(1, host.Media.FootageCalls);

        Insert(host, "yard", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(4));
        host.Link.EventFootageChanged();
        host.Time.Advance(MediaLink.EventFootageMinRebuild);
        await host.SyncAsync();

        Assert.Equal(2, host.Media.FootageCalls);
        Assert.Equal(2, host.Logs.Lines.Count(line => line.Message.Contains("refused whole by the media core, which keeps the set it holds", StringComparison.Ordinal)));
        Assert.True(host.Link.Reachable);

        // A media core that comes back (upgraded, say) is offered the set again.
        host.Media.RefuseFootage = null;
        host.Media.Down = true;
        await host.SyncAsync();
        host.Media.Down = false;
        await host.SyncAsync();
        Assert.Equal(3, host.Media.FootageCalls);
        Assert.Single(host.Media.FootageSent);
    }

    [Fact]
    public async Task An_event_log_that_cannot_be_read_leaves_the_media_core_reachable_and_its_configuration_alone()
    {
        await using ControlHostFixture host = await StartAsync();
        Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(59));
        await host.SyncAsync();
        int applied = host.Media.Applied.Count;
        Assert.Single(host.Media.FootageSent);
        Insert(host, "gate", CameraEventSources.ProfileM, Person, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(4));
        RenameEvents(host, "events", "events_away");

        host.Link.EventFootageChanged();
        host.Time.Advance(MediaLink.EventFootageMinRebuild);
        await host.SyncAsync();
        await host.SyncAsync();

        Assert.True(host.Link.Reachable);
        Assert.Equal(applied, host.Media.Applied.Count);
        Assert.Single(host.Media.FootageSent);
        Assert.Single(host.Logs.Lines, line => line.Message.Contains("could not be built or sent", StringComparison.Ordinal));

        // The mark is kept: once the log reads again, the next eligible pass sends the change.
        RenameEvents(host, "events_away", "events");
        host.Time.Advance(MediaLink.EventFootageMinRebuild);
        await host.SyncAsync();
        Assert.Equal(2, host.Media.FootageSent.Count);
        Assert.Equal(2, Camera(host.Media.FootageSent[1], "gate").StartUnixMs.Count);
    }

    private static void RenameEvents(ControlHostFixture host, string from, string to)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"ALTER TABLE {from} RENAME TO {to};";
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Starts_are_floored_and_ends_ceiled_to_the_millisecond_and_the_digest_is_stable()
    {
        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        TimeSpan half = TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2);
        var set = new EventFootageSet(
            [new CameraEventFootage("gate", [new EventFootageRange(at + half, at + TimeSpan.FromSeconds(1) + half), new EventFootageRange(at + TimeSpan.FromSeconds(5), at + TimeSpan.FromSeconds(6))], at + TimeSpan.FromSeconds(9) + half)],
            false);

        Wire.EventFootage footage = MediaLink.ToWire(set);

        Wire.CameraEventFootage gate = Assert.Single(footage.Cameras);
        Assert.Equal([Ms(at), Ms(at) + 5_000], gate.StartUnixMs);
        Assert.Equal([Ms(at) + 1_001, Ms(at) + 6_000], gate.EndUnixMs);
        Assert.Equal(Ms(at) + 9_000, gate.OpenFromUnixMs);
        Assert.Equal(footage.Digest, MediaLink.ToWire(set).Digest);
        Assert.Equal(32, footage.Digest.Length);
    }

    /// <summary>A bus that calls its one subscriber at once, on the publisher's thread.</summary>
    private sealed class DirectBus : IEventBus
    {
        private Func<EventChange, CancellationToken, ValueTask>? _handler;

        public void Publish(EventChange change) => _handler?.Invoke(change, CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler)
        {
            _handler = handler;
            return new Unsubscribe(this);
        }

        private sealed class Unsubscribe(DirectBus bus) : IDisposable
        {
            public void Dispose() => bus._handler = null;
        }
    }
}
