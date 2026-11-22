using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The health pass on a real event log, a clock the test moves and statuses the test writes: five seconds a pass, as the media link
/// polls. Defaults: down after 30 s, told after 60 s more, ended once clear for 5 min.
/// </summary>
public sealed class CameraHealthPassTests : IDisposable
{
    internal static readonly TimeSpan Step = TimeSpan.FromSeconds(5);
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public void ReconnectingCameraOpensOfflineAt30s()
    {
        _rig.Camera("gate");
        DateTimeOffset lastFrame = _rig.Receive(Step, Main);

        // Its stream reconnects every few seconds and never gets a frame.
        _rig.For(TimeSpan.FromSeconds(25), reconnecting: Main);
        Assert.Empty(_rig.OpenHealth());
        _rig.For(Step, reconnecting: Main);

        BoxEvent offline = Assert.Single(_rig.OpenHealth());
        Assert.Equal((SystemEventKinds.CameraOffline, "gate", EventSeverity.Error), (offline.Kind, offline.CameraId, offline.Severity));
        Assert.Equal(lastFrame, offline.StartUtc);
        Assert.Equal("1", offline.Data[HealthData.Count]);
    }

    [Fact]
    public void TellsAfterGroupWindow()
    {
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromSeconds(30));
        Assert.False(Assert.Single(_rig.OpenHealth()).Data.ContainsKey(HealthData.Told));

        _rig.For(TimeSpan.FromSeconds(55));
        Assert.False(Assert.Single(_rig.OpenHealth()).Data.ContainsKey(HealthData.Told));
        _rig.For(Step);

        Assert.Equal("true", Assert.Single(_rig.OpenHealth()).Data[HealthData.Told]);
        Assert.Single(_rig.Bus.Changes, change => change.Phase == EventPhase.Updated && change.NewFacts.Contains(HealthData.Told));
    }

    [Fact]
    public void RecoveryWaitsForMergeWithin()
    {
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromMinutes(2) - Step);

        // Frames return at 2 min.
        DateTimeOffset back = _rig.Receive(Step, Main);
        BoxEvent cleared = Assert.Single(_rig.OpenHealth());
        Assert.Equal(back.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), cleared.Data[HealthData.ClearedAt]);

        _rig.Receive(TimeSpan.FromMinutes(5) - Step, Main);
        Assert.Single(_rig.OpenHealth());
        _rig.Receive(Step, Main);

        Assert.Empty(_rig.OpenHealth());
        BoxEvent ended = Assert.Single(_rig.Logged());
        Assert.Equal(back, ended.EndUtc);
    }

    [Fact]
    public void ReconnectStormIsOneEvent()
    {
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        for (int cycle = 0; cycle < 30; cycle++)
        {
            _rig.For(TimeSpan.FromSeconds(45), reconnecting: Main);
            _rig.Receive(TimeSpan.FromSeconds(75), Main);
        }

        BoxEvent storm = Assert.Single(_rig.Logged());
        Assert.Null(storm.EndUtc);
        Assert.Equal("30", storm.Data[HealthData.Count]);
        Assert.Single(_rig.Bus.Changes, change => change.Phase == EventPhase.Started);
        Assert.DoesNotContain(_rig.Bus.Changes, change => change.Phase == EventPhase.Ended);
    }

    [Fact]
    public void MediaCoreRestartStartsFreshDelays()
    {
        _rig.Camera("gate");
        _rig.Receive(TimeSpan.FromMinutes(1), Main);

        // The media core is away for 2 minutes, then restarts: its counters begin again and no stream has a frame yet.
        _rig.Time.Advance(TimeSpan.FromMinutes(2));
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromSeconds(25));
        Assert.Empty(_rig.OpenHealth());

        _rig.Receive(Step, Main);
        _rig.Receive(TimeSpan.FromMinutes(2), Main);
        Assert.Empty(_rig.Logged());
    }

    [Fact]
    public void RestartClearsNoOpenProblem()
    {
        // A dead camera with its problem open, told, and an old one from before the health rules beside it.
        _rig.Camera("gate");
        _rig.Camera("back");
        _rig.Legacy("back", TimeSpan.FromDays(5));
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromMinutes(2));
        Assert.Equal(2, _rig.OpenHealth().Count);
        int changes = _rig.Bus.Changes.Count;

        // A deploy: the media core goes away, comes back with a new lifetime, and the streams are still dead.
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromMinutes(2));

        Assert.Equal(2, _rig.OpenHealth().Count);
        Assert.All(_rig.OpenHealth(), open => Assert.Equal(string.Empty, open.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty)));
        Assert.Equal(2, _rig.Logged().Count);
        Assert.Equal(changes, _rig.Bus.Changes.Count);
    }

    [Fact]
    public void ControlHostRestartClearsNoOpenProblem()
    {
        _rig.Camera("gate");
        _rig.Camera("back");
        _rig.Legacy("back", TimeSpan.FromDays(5));
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromMinutes(2));
        Assert.Equal(2, _rig.OpenHealth().Count);

        // A new control host: the same log, a new tracker and pass, nothing else carried over.
        _rig.NewProcess();
        int changes = _rig.Bus.Changes.Count;
        _rig.For(TimeSpan.FromMinutes(2));

        Assert.Equal(2, _rig.OpenHealth().Count);
        Assert.All(_rig.OpenHealth(), open => Assert.Equal(string.Empty, open.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty)));
        Assert.Equal(2, _rig.Logged().Count);
        Assert.Equal(changes, _rig.Bus.Changes.Count);
    }

    [Fact]
    public void ClockJumpOpensNothing()
    {
        _rig.Camera("gate");
        _rig.Receive(TimeSpan.FromMinutes(1), Main);

        // Each step of the wall clock comes in a 20-second gap without frames: a tracker on the wall clock would call the stream down.
        _rig.Time.StepWallClock(TimeSpan.FromHours(1));
        _rig.For(TimeSpan.FromSeconds(20));
        _rig.Receive(TimeSpan.FromMinutes(1), Main);
        _rig.Time.StepWallClock(TimeSpan.FromHours(-2));
        _rig.For(TimeSpan.FromSeconds(20));
        _rig.Receive(TimeSpan.FromMinutes(1), Main);

        Assert.Empty(_rig.Logged());
    }

    [Fact]
    public void LegacyOpenOfflineIsAdopted()
    {
        _rig.Camera("back");
        BoxEvent legacy = _rig.Legacy("back", TimeSpan.FromDays(5));
        int changes = _rig.Bus.Changes.Count;

        _rig.For(TimeSpan.FromMinutes(3));

        BoxEvent adopted = Assert.Single(_rig.Logged());
        Assert.Equal(legacy.Id, adopted.Id);
        Assert.Equal(HealthData.Before, adopted.Data[HealthData.Told]);
        Assert.Equal("1", adopted.Data[HealthData.Count]);
        Assert.Equal(EventSeverity.Warning, adopted.Severity);
        Assert.Equal(changes, _rig.Bus.Changes.Count);
    }

    [Fact]
    public void NeverCameraEndsQuietly()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(40), receiving: [Sub]);
        Assert.Equal(SystemEventKinds.RecordingDegraded, Assert.Single(_rig.OpenHealth()).Kind);

        _rig.Set("gate", new SettingsLayer { Mode = RecordingMode.Never });
        _rig.For(Step, receiving: [Sub]);

        Assert.Empty(_rig.OpenHealth());
        BoxEvent ended = Assert.Single(_rig.Logged());
        Assert.Equal(HealthData.NotExpected, ended.Data[HealthData.EndedBecause]);
    }

    [Fact]
    public void DeletedCameraEndsQuietly()
    {
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromSeconds(40));
        Assert.Single(_rig.OpenHealth());

        _rig.Cameras.Clear();
        _rig.Pass.EndDeleted(new HashSet<string>(StringComparer.Ordinal));

        Assert.Empty(_rig.OpenHealth());
        Assert.Equal(HealthData.NotExpected, Assert.Single(_rig.Logged()).Data[HealthData.EndedBecause]);
    }

    [Fact]
    public void EscalationSupersedes()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(100), receiving: [Sub]);
        BoxEvent degraded = Assert.Single(_rig.OpenHealth());
        Assert.Equal((SystemEventKinds.RecordingDegraded, "true"), (degraded.Kind, degraded.Data[HealthData.Told]));

        // The sub stream goes too, for 2 min.
        _rig.For(TimeSpan.FromMinutes(2));

        BoxEvent closed = Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.RecordingDegraded);
        Assert.Equal(HealthData.Superseded, closed.Data[HealthData.EndedBecause]);
        Assert.NotNull(closed.EndUtc);
        BoxEvent offline = Assert.Single(_rig.OpenHealth());
        Assert.Equal((SystemEventKinds.CameraOffline, "true"), (offline.Kind, offline.Data[HealthData.Told]));
    }

    [Fact]
    public void ShortSubDipDoesNotEscalate()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(100), receiving: [Sub]);
        BoxEvent degraded = Assert.Single(_rig.OpenHealth());

        _rig.For(TimeSpan.FromSeconds(40));
        _rig.For(TimeSpan.FromSeconds(30), receiving: [Sub]);

        BoxEvent still = Assert.Single(_rig.OpenHealth());
        Assert.Equal(degraded.Id, still.Id);
        Assert.Equal(string.Empty, still.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty));
        Assert.Single(_rig.Logged());
    }

    [Fact]
    public void DatacenterIncidentIsOneToldProblem()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);

        // The main stream sends nothing for 90 min; the sub stream drops for 40 s every 3 min.
        for (TimeSpan spent = TimeSpan.Zero; spent < TimeSpan.FromMinutes(90); spent += TimeSpan.FromMinutes(3))
        {
            _rig.For(TimeSpan.FromSeconds(140), receiving: [Sub]);
            _rig.For(TimeSpan.FromSeconds(40));
        }

        BoxEvent degraded = Assert.Single(_rig.Logged());
        Assert.Equal(SystemEventKinds.RecordingDegraded, degraded.Kind);
        Assert.Single(_rig.Bus.Changes, change => change.NewFacts.Contains(HealthData.Told));

        // The main stream comes back: the problem ends once, 5 min later, where it cleared.
        DateTimeOffset back = _rig.Receive(Step, Main, Sub);
        _rig.Receive(TimeSpan.FromMinutes(5), Main, Sub);

        BoxEvent ended = Assert.Single(_rig.Logged());
        Assert.Equal(back, ended.EndUtc);
        Assert.Single(_rig.Bus.Changes, change => change.Phase == EventPhase.Ended);
    }

    [Fact]
    public void CameraMissingFromStatusGoesOffline()
    {
        _rig.Camera("gate", inStatus: false);
        _rig.For(Step);
        _rig.For(TimeSpan.FromSeconds(25));
        Assert.Empty(_rig.OpenHealth());

        _rig.For(Step);

        Assert.Equal(SystemEventKinds.CameraOffline, Assert.Single(_rig.OpenHealth()).Kind);
    }

    [Fact]
    public void LostSecondsCountRecordedDowntime()
    {
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromSeconds(30));
        Assert.Single(_rig.OpenHealth());

        // Counted each pass, written once a minute.
        _rig.For(TimeSpan.FromSeconds(50));
        Assert.False(Assert.Single(_rig.OpenHealth()).Data.ContainsKey(HealthData.LostSeconds));
        _rig.For(TimeSpan.FromSeconds(10));

        Assert.Equal("60", Assert.Single(_rig.OpenHealth()).Data[HealthData.LostSeconds]);
    }

    [Fact]
    public void LostSecondsAreWrittenWhenTheProblemEnds()
    {
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromSeconds(30));
        _rig.For(TimeSpan.FromSeconds(20));

        _rig.Set("gate", new SettingsLayer { Mode = RecordingMode.Never });
        _rig.For(Step);

        Assert.Equal("20", Assert.Single(_rig.Logged()).Data[HealthData.LostSeconds]);
    }

    [Fact]
    public void OfflineThenTheSubStreamBackIsLowQualityAtOnce()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(40));
        Assert.Equal(SystemEventKinds.CameraOffline, Assert.Single(_rig.OpenHealth()).Kind);

        // The sub stream comes back, the main one does not: low quality only, from this pass, and offline clears.
        DateTimeOffset back = _rig.For(Step, receiving: [Sub]);
        Assert.Equal(SystemEventKinds.RecordingDegraded, Assert.Single(_rig.OpenHealth(), e => !e.Data.ContainsKey(HealthData.ClearedAt) || e.Data[HealthData.ClearedAt].Length == 0).Kind);

        // Once offline has stayed away for its merge window, it ends where it cleared, without being "back".
        _rig.For(TimeSpan.FromMinutes(5), receiving: [Sub]);
        Assert.Equal(SystemEventKinds.RecordingDegraded, Assert.Single(_rig.OpenHealth()).Kind);
        BoxEvent offline = Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.CameraOffline);
        Assert.Equal(back, offline.EndUtc);
        Assert.Equal(HealthData.Superseded, offline.Data[HealthData.EndedBecause]);
    }

    [Fact]
    public void MainDeadAndTheSubStreamDroppingIsOneOfflineProblem()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(40));

        // For 10 minutes the main stream sends nothing, and the sub stream comes for 30 s, then goes for longer than the down delay and
        // the group window together.
        for (TimeSpan spent = TimeSpan.Zero; spent < TimeSpan.FromMinutes(10); spent += TimeSpan.FromSeconds(130))
        {
            _rig.For(TimeSpan.FromSeconds(30), receiving: [Sub]);
            _rig.For(TimeSpan.FromSeconds(100));
        }

        Assert.Single(_rig.Bus.Changes, change => change.Phase == EventPhase.Started && change.Event.Kind == SystemEventKinds.CameraOffline);
        BoxEvent offline = Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.CameraOffline);
        Assert.Null(offline.EndUtc);
        Assert.True(int.Parse(offline.Data[HealthData.Count], CultureInfo.InvariantCulture) > 1);
    }

    [Fact]
    public void OfflineAgainWithinMergeWithinIsTheSameEventAtOnce()
    {
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(40));
        BoxEvent offline = Assert.Single(_rig.OpenHealth());

        // A storm on the sub stream while main stays dead: back for 30 s, then gone for 40 s, which is past the down delay and short of the
        // group window. Each time it goes, the camera is that same offline again from the pass it goes, never a wait for an escalation.
        for (int cycle = 0; cycle < 5; cycle++)
        {
            _rig.For(TimeSpan.FromSeconds(30), receiving: [Sub]);
            _rig.For(TimeSpan.FromSeconds(40));

            BoxEvent again = Assert.Single(_rig.OpenHealth(), e => e.Kind == SystemEventKinds.CameraOffline);
            Assert.Equal(offline.Id, again.Id);
            Assert.Equal(string.Empty, again.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty));
            Assert.Equal((cycle + 2).ToString(CultureInfo.InvariantCulture), again.Data[HealthData.Count]);
            Assert.DoesNotContain(_rig.OpenHealth(), e => e.Kind == SystemEventKinds.RecordingDegraded);
        }

        Assert.Single(_rig.Bus.Changes, change => change.Phase == EventPhase.Started && change.Event.Kind == SystemEventKinds.CameraOffline);
    }

    [Fact]
    public void AProblemKeepsWhatItsNoticeSays()
    {
        // A stream that keeps dropping, though video gets through: its drops and the window they were counted in.
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromSeconds(20), receiving: [Main], reconnecting: Main);
        BoxEvent flapping = Assert.Single(_rig.OpenHealth());
        Assert.Equal(SystemEventKinds.CameraStreamFlapping, flapping.Kind);
        Assert.Equal(("600", "main"), (flapping.Data[HealthData.FlapWindow], flapping.Data[HealthData.Recorded]));
        Assert.True(int.Parse(flapping.Data[HealthData.Drops], CultureInfo.InvariantCulture) >= 3);

        // The main stream keeps dropping while the sub stream carries the recording: low quality, dropping rather than silent.
        _rig.Camera("yard", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.Set("gate", new SettingsLayer { Mode = RecordingMode.Never });
        _rig.For(TimeSpan.FromSeconds(20), receiving: [Main, Sub], reconnecting: Main);
        BoxEvent degraded = Assert.Single(_rig.OpenHealth(), e => e.CameraId == "yard");
        Assert.Equal((SystemEventKinds.RecordingDegraded, "true"), (degraded.Kind, degraded.Data[HealthData.Dropping]));

        // An offline names the stream whose footage it loses.
        _rig.Set("yard", new SettingsLayer { Mode = RecordingMode.Never });
        _rig.Camera("door");
        _rig.Receive(Step, Main);
        _rig.Dead.Add("door");
        _rig.For(TimeSpan.FromSeconds(40), receiving: [Main]);
        BoxEvent offline = Assert.Single(_rig.OpenHealth(), e => e.CameraId == "door");
        Assert.Equal((SystemEventKinds.CameraOffline, "main"), (offline.Kind, offline.Data[HealthData.Recorded]));
        Assert.False(offline.Data.ContainsKey(HealthData.DetectionOnly));
    }

    [Fact]
    public void ARecorderRestartSoonAfterAShortOfflineTellsNothing()
    {
        // Offline for 40 s, never told, then back.
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromSeconds(40));
        _rig.Receive(TimeSpan.FromMinutes(1), Main);
        Assert.NotEqual(string.Empty, Assert.Single(_rig.OpenHealth()).Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty));

        // Within its merge window the recorder restarts, and the camera is dark for 50 s before its video comes back.
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromSeconds(50));
        _rig.Receive(TimeSpan.FromMinutes(10), Main);

        Assert.DoesNotContain(_rig.Bus.Changes, change => change.NewFacts.Contains(HealthData.Told));
        BoxEvent ended = Assert.Single(_rig.Logged());
        Assert.NotNull(ended.EndUtc);
        Assert.Equal("1", ended.Data[HealthData.Count]);
    }

    private IReadOnlyList<string?> Told() => [.. _rig.Bus.Changes.Select(NotificationRules.TriggerOf).Where(trigger => trigger is not null)];

    [Fact]
    public void ACameraToldOfflineThatStaysDarkAfterARestartIsNeverBack()
    {
        // Told offline, back, then the recorder restarts within the merge window and the camera never sends again.
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromMinutes(2));
        _rig.Receive(TimeSpan.FromMinutes(1), Main);
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromMinutes(15));

        Assert.Equal([NotificationTriggers.CameraOffline], Told());
        BoxEvent offline = Assert.Single(_rig.Logged());
        Assert.Null(offline.EndUtc);
        Assert.Equal(string.Empty, offline.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty));
    }

    [Fact]
    public void LostFootageCountsWhileACameraIsHeldAfterARestart()
    {
        // Offline from 30 s, dead for 2 min; the recorder restarts and the camera stays dark for 60 s, held, before its video comes back.
        _rig.Camera("gate");
        _rig.Receive(Step, Main);
        _rig.For(TimeSpan.FromMinutes(2));
        long before = long.Parse(Assert.Single(_rig.OpenHealth()).Data[HealthData.LostSeconds], CultureInfo.InvariantCulture);
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromSeconds(60));
        _rig.Receive(Step, Main);
        _rig.Receive(Step, Main);

        // The held minute counts too (but the first pass after the restart, which has no pass before it to measure from).
        long after = long.Parse(Assert.Single(_rig.OpenHealth()).Data[HealthData.LostSeconds], CultureInfo.InvariantCulture);
        Assert.True(after - before >= 55, $"lost {before} s before the restart and {after} s after it");
    }

    [Fact]
    public void LowQualityOnlyHoldsThroughARestart()
    {
        // Low quality only, told; the recorder restarts and the sub stream is back 50 s later, the main one still dead.
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromSeconds(100), receiving: [Sub]);
        BoxEvent degraded = Assert.Single(_rig.OpenHealth());
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromSeconds(50));
        _rig.For(TimeSpan.FromMinutes(10), receiving: [Sub]);

        BoxEvent still = Assert.Single(_rig.OpenHealth());
        Assert.Equal(degraded.Id, still.Id);
        Assert.Equal([NotificationTriggers.RecordingDegraded], Told());
    }

    [Fact]
    public void LowQualityOnlyThenARestartAndDarkIsNeverFullQualityAgain()
    {
        // Offline and told, the sub stream back (low quality only, offline clear), then a restart and the camera dark for good.
        _rig.Camera("gate", withSub: true);
        _rig.Receive(Step, Main, Sub);
        _rig.For(TimeSpan.FromMinutes(2));
        _rig.For(TimeSpan.FromMinutes(2), receiving: [Sub]);
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.For(TimeSpan.FromMinutes(15));

        Assert.DoesNotContain(Told(), trigger => trigger is NotificationTriggers.RecordingDegradedEnded or NotificationTriggers.CameraOnline);
        Assert.Single(Told(), trigger => trigger == NotificationTriggers.CameraOffline);
        Assert.Equal(SystemEventKinds.CameraOffline, Assert.Single(_rig.OpenHealth()).Kind);
    }

    [Fact]
    public void ADeletedCameraIsForgottenWithoutAProblem()
    {
        _rig.Camera("gate");
        _rig.Receive(TimeSpan.FromSeconds(20), Main);
        Assert.Contains("gate", _rig.Facts.KnownCameras());

        _rig.Pass.EndDeleted(new HashSet<string>(StringComparer.Ordinal));

        Assert.DoesNotContain("gate", _rig.Facts.KnownCameras());
    }

    private static StreamRole Main => StreamRole.Main;

    private static StreamRole Sub => StreamRole.Sub;

    /// <summary>The event log, the tracker and the pass, and the media core's status as the test writes it.</summary>
    internal sealed class Rig : IDisposable
    {
        private readonly LogsHarness _logs = new();
        private readonly Dictionary<(string Camera, StreamRole Role), (long Frames, long Reconnects)> _counters = [];
        private readonly Dictionary<string, SettingsLayer> _layers = new(StringComparer.Ordinal);
        private long _started = 1_700_000_000_000;

        public Rig()
        {
            Bus = new RecordingBus();
            Events = new OpenEvents(_logs.Events, Bus, _logs.Time, _logs.Loggers);
            Facts = new StreamFactsTracker(_logs.Time);
            Pass = new CameraHealthPass(Facts, Events, _logs.Time, _logs.Loggers);
        }

        public ManualTimeProvider Time => _logs.Time;

        public RecordingBus Bus { get; }

        public OpenEvents Events { get; private set; }

        public StreamFactsTracker Facts { get; private set; }

        public CameraHealthPass Pass { get; private set; }

        public List<CameraRecord> Cameras { get; } = [];

        /// <summary>Cameras whose streams get no frames, whatever a pass is told to receive.</summary>
        public HashSet<string> Dead { get; } = new(StringComparer.Ordinal);

        public void Camera(string id, bool withSub = false, bool inStatus = true)
        {
            Cameras.Add(new CameraRecord(id, char.ToUpperInvariant(id[0]) + id[1..], "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, _logs.Time.GetUtcNow()));
            if (inStatus)
            {
                _counters[(id, StreamRole.Main)] = (100, 0);
                if (withSub)
                {
                    _counters[(id, StreamRole.Sub)] = (100, 0);
                }
            }
        }

        public void Set(string camera, SettingsLayer layer) => _layers[camera] = layer;

        /// <summary>An offline event as the box opened it before the health rules: a warning, keyed "camera", with no count and no told.</summary>
        public BoxEvent Legacy(string camera, TimeSpan ago) =>
            Events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, camera, "camera", EventSeverity.Warning, "Back stopped sending video.", startUtc: _logs.Time.GetUtcNow() - ago);

        /// <summary>The media core started again: a new lifetime whose counters begin at nothing.</summary>
        public void NewLifetime()
        {
            _started += 60_000;
            foreach ((string Camera, StreamRole Role) key in _counters.Keys.ToList())
            {
                _counters[key] = (0, 0);
            }
        }

        /// <summary>A new control host on the same log: a new tracker, pass and open-event set, nothing else carried over.</summary>
        public void NewProcess()
        {
            Events = new OpenEvents(_logs.Events, Bus, _logs.Time, _logs.Loggers);
            Facts = new StreamFactsTracker(_logs.Time);
            Pass = new CameraHealthPass(Facts, Events, _logs.Time, _logs.Loggers);
        }

        /// <summary>Passes every 5 s for <paramref name="span"/>, with frames on the streams in <paramref name="receiving"/>; returns the time of the first pass.</summary>
        public DateTimeOffset Receive(TimeSpan span, params StreamRole[] receiving) => For(span, receiving);

        public DateTimeOffset For(TimeSpan span, StreamRole[]? receiving = null, StreamRole? reconnecting = null)
        {
            DateTimeOffset? first = null;
            for (TimeSpan spent = TimeSpan.Zero; spent < span; spent += Step)
            {
                _logs.Time.Advance(Step);
                first ??= _logs.Time.GetUtcNow();
                foreach ((string Camera, StreamRole Role) key in _counters.Keys.ToList())
                {
                    (long frames, long reconnects) = _counters[key];
                    _counters[key] = (
                        receiving?.Contains(key.Role) == true && !Dead.Contains(key.Camera) ? frames + 125 : frames,
                        reconnecting == key.Role ? reconnects + 1 : reconnects);
                }

                Run();
            }

            return first ?? _logs.Time.GetUtcNow();
        }

        public void Run()
        {
            var status = new Wire.StatusReply { StartedUnixMs = _started };
            foreach (((string camera, StreamRole role), (long frames, long reconnects)) in _counters)
            {
                status.Streams.Add(new Wire.StreamStatus
                {
                    CameraId = camera,
                    Role = role == StreamRole.Main ? Wire.StreamRole.Main : Wire.StreamRole.Sub,
                    FramesReceived = frames,
                    Reconnects = reconnects,
                });
            }

            var stored = new StoredSettings(SettingsLayer.Empty, _layers, [], new Dictionary<string, long>());
            Pass.Run(_logs.Time.GetUtcNow(), status, Cameras, stored);
        }

        public IReadOnlyList<BoxEvent> OpenHealth() => [.. Events.Open().Where(e => SystemEventKinds.Health.Contains(e.Kind))];

        public IReadOnlyList<BoxEvent> Logged() => _logs.Events.List(new EventQuery(null, null, null, null, null, null, 100));

        public void Dispose() => _logs.Dispose();
    }

    /// <summary>Keeps every change published, in order, on the publisher's thread.</summary>
    internal sealed class RecordingBus : IEventBus
    {
        private readonly Lock _gate = new();
        private readonly List<EventChange> _changes = [];

        public IReadOnlyList<EventChange> Changes
        {
            get
            {
                lock (_gate)
                {
                    return [.. _changes];
                }
            }
        }

        public void Publish(EventChange change)
        {
            lock (_gate)
            {
                _changes.Add(change);
            }
        }

        public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler) => throw new NotSupportedException();
    }
}
