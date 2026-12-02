using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The camera event watch of the control host against the simulator's event cameras, over real HTTP and real SQLite: it subscribes by
/// PullPoint, takes what the simulator raises into the event log, finds its way back when the camera forgets the subscription, and
/// says plainly when a camera sends no events. Pulls are short (two seconds) so that a test does not wait for the product's twenty.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class CameraEventsComponentTests
{
    private const string CameraId = "events";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [OnvifSimulatorFact]
    public async Task Motion_a_person_and_tamper_raised_on_the_camera_arrive_in_order_with_their_sources_and_kinds()
    {
        await CalmAsync(0);
        using var rig = new Rig(0);
        rig.Watch.Pass();
        await rig.ReceivingAsync();

        await OnvifSim.RaiseEventAsync(0, "motion-start");
        await Rig.UntilAsync(() => rig.Events().Count == 1);
        await OnvifSim.RaiseEventAsync(0, "motion-stop");
        await Rig.UntilAsync(() => rig.Events().All(e => e.EndUtc is not null));
        await OnvifSim.RaiseEventAsync(0, "person");
        await Rig.UntilAsync(() => rig.Events().Count == 2);
        await OnvifSim.RaiseEventAsync(0, "tamper");
        await Rig.UntilAsync(() => rig.Events().Count == 3);

        BoxEvent[] events = [.. rig.Events().OrderBy(e => e.StartUtc).ThenBy(e => e.Id, StringComparer.Ordinal)];
        Assert.Equal(
            [
                (CameraEventSources.ProfileT, CameraEventKinds.Motion, "CameraSim events: motion"),
                (CameraEventSources.ProfileM, CameraEventKinds.Person, "CameraSim events: person"),
                (CameraEventSources.ProfileT, CameraEventKinds.Tamper, "CameraSim events: tamper"),
            ],
            events.Select(e => (e.Source, e.Kind, e.Message)));
        Assert.NotNull(events[0].EndUtc);
        Assert.Equal("person", events[1].Data[CameraEventData.ObjectClass]);
        Assert.Equal(CameraEventData.FromArrival, events[0].Data[CameraEventData.TimeSource]);
        Assert.Equal(EventSeverity.Warning, events[2].Severity);
        Assert.Equal(("pullpoint", "receiving"), (rig.Paths.Find(CameraId)!.Path, rig.Paths.Find(CameraId)!.State));
        Assert.NotNull(rig.Paths.Find(CameraId)!.LastEventAt);
    }

    [OnvifSimulatorFact]
    public async Task A_camera_with_no_events_service_has_path_none_and_says_it_sends_no_events()
    {
        using var rig = new Rig(2);

        rig.Watch.Pass();
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { Path: "none" });

        CameraEventPathModel path = rig.Paths.Find(CameraId)!;
        Assert.Equal(("none", "none", "This camera sends no events"), (path.Path, path.State, path.Reason));
        Assert.Empty(rig.Events());
    }

    /// <summary>
    /// The simulator's camera with Basic Notification only, subscribed over real HTTP: it takes the subscription, and the consumer address it
    /// is given is the box's loopback address on port 1, where nothing listens and which the camera in its container could not reach anyway.
    /// No box receives here. What this shows is the loop's side only: Subscribe is accepted, no first notification comes within the window,
    /// the camera is blocked (no path) with the reason, and the id is let go. It has events; the box cannot take them, so it is never
    /// none (2026-10-31). (That a notification the camera posts becomes an event is <c>BasicNotificationTests</c>, with the simulator's
    /// camera in process and the host on real sockets.)
    /// </summary>
    [OnvifSimulatorFact]
    public async Task A_camera_with_basic_notification_only_that_cannot_reach_the_box_is_blocked_and_says_why()
    {
        var basic = new BasicNotificationSubscriptions(() => 1, BasicNotificationSubscriptions.FindRouteAsync);
        using var rig = new Rig(OnvifSim.EventsDeviceService(1), new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero, FirstNotificationWithin = TimeSpan.FromSeconds(3) }, basic);

        rig.Watch.Pass();
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { State: "blocked" });

        CameraEventPathModel path = rig.Paths.Find(CameraId)!;
        Assert.Equal((null, "blocked", CameraEventPaths.BasicNeedsReachReason), (path.Path, path.State, path.Reason));
        await Rig.UntilAsync(() => basic.Count == 0);
    }

    [OnvifSimulatorFact]
    public async Task The_event_of_a_camera_twelve_seconds_ahead_starts_at_the_corrected_time()
    {
        // The real clock watch reads the camera's clock (its setting is Off, so it is read and not set): the simulator's really is 12 s ahead.
        await CalmAsync(3);
        await OnvifSim.SetClockAsync(OnvifSim.EventsDeviceService(3), offsetSeconds: 12, refuseSet: false);
        using var rig = new Rig(3);
        await rig.Clocks.SyncNowAsync(CameraId, CancellationToken.None);
        Assert.InRange(rig.Clocks.OffsetOf(CameraId)!.Value.TotalSeconds, 10, 14);
        rig.Watch.Pass();
        await rig.ReceivingAsync();

        DateTimeOffset before = DateTimeOffset.UtcNow;
        await OnvifSim.RaiseEventAsync(3, "motion-start");
        await Rig.UntilAsync(() => rig.Events().Count == 1);
        DateTimeOffset after = DateTimeOffset.UtcNow;

        BoxEvent e = Assert.Single(rig.Events());
        Assert.Equal(CameraEventData.FromCamera, e.Data[CameraEventData.TimeSource]);
        Assert.InRange(e.StartUtc, before - TimeSpan.FromSeconds(2), after);
    }

    [OnvifSimulatorFact]
    public async Task When_the_camera_forgets_its_subscriptions_the_box_subscribes_again_and_the_next_event_arrives()
    {
        await CalmAsync(0);
        using var rig = new Rig(0);
        rig.Watch.Pass();
        await rig.ReceivingAsync();
        await OnvifSim.RaiseEventAsync(0, "motion-start");
        await Rig.UntilAsync(() => rig.Events().Count == 1);

        await OnvifSim.ForgetSubscriptionsAsync(0);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId)?.State == "failing");
        await rig.ReceivingAsync();
        await OnvifSim.RaiseEventAsync(0, "motion-stop");
        await Rig.UntilAsync(() => rig.Events().All(e => e.EndUtc is not null));

        Assert.Single(rig.Events());
    }

    [OnvifHeldPullsSimulatorFact]
    public async Task A_camera_that_holds_empty_pulls_and_says_motion_twice_records_motion_on_and_off_once_without_subscribing_again()
    {
        // The plan's own times (a 20 s pull, a 10 s margin): the camera holds every empty pull 25 s, whatever it was asked.
        Uri camera = OnvifSim.EventsHeldPullsDeviceService;
        await OnvifSim.RaiseEventAsync(camera, "motion-stop");
        using var rig = new Rig(camera, new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero });
        List<string?> states = [];
        rig.Watch.Pass();
        await rig.ReceivingAsync();

        // Its Initialized burst (motion off on both topics, processor usage, last reset) is no event; then an empty pull is held to the end.
        DateTimeOffset held = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(28);
        while (DateTimeOffset.UtcNow < held)
        {
            states.Add(rig.Paths.Find(CameraId)?.State);
            await Task.Delay(200);
        }

        Assert.Empty(rig.Events());
        await OnvifSim.RaiseEventAsync(camera, "motion-start");
        await Rig.UntilAsync(() => rig.Events().Count == 1);
        await OnvifSim.RaiseEventAsync(camera, "motion-stop");
        await Rig.UntilAsync(() => rig.Events().All(e => e.EndUtc is not null));
        await Task.Delay(TimeSpan.FromSeconds(1));
        states.Add(rig.Paths.Find(CameraId)?.State);

        BoxEvent motion = Assert.Single(rig.Events());
        Assert.Equal((CameraEventSources.ProfileT, CameraEventKinds.Motion), (motion.Source, motion.Kind));
        Assert.Equal(CameraEventData.FromArrival, motion.Data[CameraEventData.TimeSource]);
        Assert.NotNull(motion.EndUtc);
        Assert.All(states, state => Assert.Equal("receiving", state));
    }

    /// <summary>
    /// Puts the properties the simulator remembers (it replays them to a new subscription) back to false, so that a test does not start with
    /// an event an earlier one raised. The simulator keeps its state from one test to the next.
    /// </summary>
    private static async Task CalmAsync(int camera)
    {
        await OnvifSim.RaiseEventAsync(camera, "motion-stop");
        await OnvifSim.RaiseEventAsync(camera, "tamper-stop");
    }

    /// <summary>A real watch on real stores in a temporary folder, taking the events of one of the simulator's event cameras.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-events-" + Guid.NewGuid().ToString("N"));
        private readonly Meter _meter = new("Bullseye.Tests.CameraEvents");
        private readonly NullLoggerFactory _loggers = NullLoggerFactory.Instance;
        private readonly ControlDatabase _control;
        private readonly LogDatabase _logs;
        private readonly EventBus _bus;
        private readonly EventStore _store;

        public Rig(int camera)
            : this(OnvifSim.EventsDeviceService(camera), new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero, PullTimeout = TimeSpan.FromSeconds(2), CallLimit = TimeSpan.FromSeconds(10), PullMargin = TimeSpan.FromSeconds(10) })
        {
        }

        public Rig(Uri deviceService, CameraEventOptions options, BasicNotificationSubscriptions? basic = null)
        {
            Directory.CreateDirectory(_directory);
            _control = ControlDatabase.Open(Path.Combine(_directory, "control.sqlite"));
            _logs = LogDatabase.Open(Path.Combine(_directory, LogDatabase.FileName), TimeProvider.System, _loggers.CreateLogger("test"));
            _store = new EventStore(_logs, TimeProvider.System);
            _bus = new EventBus(_loggers, _meter);
            var open = new OpenEvents(_store, _bus, TimeProvider.System, _loggers);
            var settings = new SettingsStore(_control, TimeProvider.System, _meter);
            Assert.True(settings.SaveGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off, TimeZone = "Europe/Berlin" }).IsSaved);
            var cameras = new CameraStore(_control, new SecretBox(new byte[32], SecretPurposes.CameraCredential), TimeProvider.System);
            cameras.Add(
                new CameraRecord(CameraId, "CameraSim events", "CameraSim", "H264 Events", "192.0.2.10", deviceService, null, null, DateTimeOffset.UtcNow),
                new CameraSecret(CameraSim.User, CameraSim.Password, new Uri("rtsp://192.0.2.10/events"), null));
            Paths = new CameraEventPaths(TimeProvider.System);

            Clocks = new CameraClockWatch(cameras, settings, _ => new SocketsHttpHandler(), _bus, TimeProvider.System, _loggers);
            var connector = new OnvifCameraEvents(_ => new SocketsHttpHandler(), TimeProvider.System, _loggers);
            Watch = new CameraEventWatch(
                cameras,
                open,
                connector.OpenAsync,
                TopicMaps.Builtin(),
                new CameraClockOffsets(Clocks),
                Paths,
                options,
                TimeProvider.System,
                _loggers,
                _meter,
                basic: basic);
        }

        public CameraEventWatch Watch { get; }

        public CameraEventPaths Paths { get; }

        public CameraClockWatch Clocks { get; }

        public IReadOnlyList<BoxEvent> Events() => _store.List(new EventQuery(null, null, null, null, null, null, 100));

        /// <summary>Until a pull has been answered: the subscription is alive, and an event raised now will be heard.</summary>
        public Task ReceivingAsync() => UntilAsync(() => Paths.Find(CameraId)?.State == "receiving");

        public static async Task UntilAsync(Func<bool> condition)
        {
            DateTimeOffset giveUp = DateTimeOffset.UtcNow + Patience;
            while (!condition())
            {
                Assert.True(DateTimeOffset.UtcNow < giveUp, "What the test waited for did not happen.");
                await Task.Delay(50);
            }
        }

        public void Dispose()
        {
            Watch.StopLoopsAsync().GetAwaiter().GetResult();
            _bus.Dispose();
            _logs.Dispose();
            _control.Dispose();
            _meter.Dispose();
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // The temporary folder is flushed on this machine anyway.
            }
        }
    }
}
