using System.Diagnostics.Metrics;
using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Recording gaps: a camera that records always and misses more than <c>health.lost_minutes_per_hour</c> (2) of the last hour. The
/// coverage is the test's, in absolute times; a pass is run by hand.
/// </summary>
public sealed class RecordingGapsWatchTests : IDisposable
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static long LostSeconds(BoxEvent e) => long.Parse(e.Data[HealthData.LostSeconds], CultureInfo.InvariantCulture);

    [Fact]
    public async Task ThreeMinutesMissingOpensGaps()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-27), now));

        await _rig.PassAsync();

        BoxEvent gaps = Assert.Single(_rig.Open());
        Assert.Equal((SystemEventKinds.RecordingGaps, "gate", EventSeverity.Warning), (gaps.Kind, gaps.CameraId, gaps.Severity));
        Assert.Equal(180, LostSeconds(gaps));
        Assert.Equal("main", gaps.Data[HealthData.Role]);

        // Never grouped, so told at once.
        Assert.Equal(HealthData.Yes, gaps.Data[HealthData.Told]);
        Assert.Contains(_rig.Bus.Changes, change => change.Phase == EventPhase.Updated && change.NewFacts.Contains(HealthData.Told));
    }

    [Fact]
    public async Task OneMinuteMissingOpensNothing()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-29), now));

        await _rig.PassAsync();

        Assert.Empty(_rig.Open());
    }

    [Fact]
    public async Task TheFragmentBeingWrittenIsNoGap()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-29), now.AddSeconds(-10)));

        await _rig.PassAsync();

        Assert.Empty(_rig.Open());
    }

    [Fact]
    public async Task EventsOnlyIsSkipped()
    {
        _rig.Settings.SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.EventsOnly });

        await _rig.PassAsync();

        Assert.Empty(_rig.Open());
    }

    [Fact]
    public async Task GapsWaitForOpenProblems()
    {
        // Bakery's legacy offline, open for days: no recording gaps beside it, though nothing is recorded.
        _rig.Events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Warning, "Gate stopped sending video.", startUtc: _rig.Now.AddDays(-5));

        await _rig.PassAsync();

        Assert.Single(_rig.Open());
        Assert.DoesNotContain(_rig.Open(), e => e.Kind == SystemEventKinds.RecordingGaps);
    }

    [Fact]
    public async Task AProblemThatEndedBeforeARestartStillShortensWindow()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.", startUtc: now.AddMinutes(-40));
        _rig.Events.Close(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", now.AddMinutes(-10));

        // The control host restarts: its first pass never saw the offline open, which already counted that footage as lost.
        _rig.NewProcess();
        _rig.Covered((now.AddMinutes(-10), now));
        await _rig.PassAsync();

        Assert.DoesNotContain(_rig.Open(), e => e.Kind == SystemEventKinds.RecordingGaps);
    }

    [Fact]
    public async Task ABurstOfOtherEventsDoesNotHideTheLastEnd()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.", startUtc: now.AddMinutes(-40));
        _rig.Events.Close(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", now.AddMinutes(-10));

        // After it, more of the camera's other system events than one page of the log.
        using var random = System.Security.Cryptography.RandomNumberGenerator.Create();
        for (int i = 0; i < 300; i++)
        {
            DateTimeOffset start = now.AddMinutes(-9).AddSeconds(i);
            _rig.Logs.Events.Insert(new BoxEvent(EventIds.New(start, random), EventSources.System, SystemEventKinds.RecorderUnreachable, "gate", EventSeverity.Info,
                start, start.AddMilliseconds(500), "A message.", new Dictionary<string, string> { ["key"] = "k" + i.ToString(CultureInfo.InvariantCulture) }));
        }

        _rig.NewProcess();
        _rig.Covered((now.AddMinutes(-10), now));
        await _rig.PassAsync();

        Assert.DoesNotContain(_rig.Open(), e => e.Kind == SystemEventKinds.RecordingGaps);
    }

    [Fact]
    public async Task ALogRowLeftWithoutAnEndHoldsNothing()
    {
        // An offline whose end was never written: the log still has it open, but it is not open any more.
        DateTimeOffset now = _rig.Now;
        _rig.Logs.Events.Insert(new BoxEvent(EventIds.New(now.AddDays(-3), System.Security.Cryptography.RandomNumberGenerator.Create()), EventSources.System, SystemEventKinds.CameraOffline, "gate",
            EventSeverity.Error, now.AddDays(-3), null, "Gate stopped sending video.", new Dictionary<string, string> { ["key"] = "stale" }));
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-27), now));

        await _rig.PassAsync();

        Assert.Contains(_rig.Open(), e => e.Kind == SystemEventKinds.RecordingGaps);
    }

    [Fact]
    public async Task AnUnrecordedStreamDownHoldsNothing()
    {
        // The sub stream feeds detection only and is down: that warning counts no recorded footage.
        DateTimeOffset now = _rig.Now;
        _rig.Events.Ensure(EventSources.System, SystemEventKinds.CameraStreamDown, "gate", "sub", EventSeverity.Warning, "The sub stream of Gate sends no video.", startUtc: now.AddHours(-2));
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-27), now));

        await _rig.PassAsync();

        Assert.Contains(_rig.Open(), e => e.Kind == SystemEventKinds.RecordingGaps);
    }

    [Fact]
    public async Task AProblemThatEndedShortensWindow()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.", startUtc: now.AddMinutes(-40));
        await _rig.PassAsync();
        _rig.Events.Close(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", now.AddMinutes(-10));

        // Nothing while it was offline, then all of the last 10 minutes.
        _rig.Covered((now.AddMinutes(-10), now));
        await _rig.PassAsync();

        Assert.DoesNotContain(_rig.Open(), e => e.Kind == SystemEventKinds.RecordingGaps);
    }

    [Fact]
    public async Task ModeChangeMidHourShortensWindow()
    {
        _rig.Settings.SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.EventsOnly });
        await _rig.PassAsync();
        _rig.Advance(TimeSpan.FromMinutes(40));
        DateTimeOffset changed = _rig.Now;
        _rig.Settings.SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.Always });
        await _rig.PassAsync();
        _rig.Advance(TimeSpan.FromMinutes(20));

        // Recording on events left the 40 minutes before empty; since it records always, 3 minutes are missing.
        _rig.Covered((changed, changed.AddMinutes(5)), (changed.AddMinutes(8), _rig.Now));
        await _rig.PassAsync();

        BoxEvent gaps = Assert.Single(_rig.Open());
        Assert.Equal(180, LostSeconds(gaps));
    }

    [Fact]
    public async Task MediaCoreRestartShortensWindow()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Media.Status.StartedUnixMs = now.AddMinutes(-20).ToUnixTimeMilliseconds();

        // Nothing before the media core started (an update), then 3 minutes missing.
        _rig.Covered((now.AddMinutes(-20), now.AddMinutes(-10)), (now.AddMinutes(-7), now));
        await _rig.PassAsync();

        BoxEvent gaps = Assert.Single(_rig.Open());
        Assert.Equal(180, LostSeconds(gaps));
    }

    [Fact]
    public async Task ClearsThenEndsAfterMergeWithin()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-27), now.AddHours(5)));
        await _rig.PassAsync();
        Assert.Single(_rig.Open());

        // The hole leaves the hour.
        _rig.Advance(TimeSpan.FromMinutes(34));
        await _rig.PassAsync();
        BoxEvent cleared = Assert.Single(_rig.Open());
        Assert.True(HealthData.IsCleared(cleared));
        DateTimeOffset clearedAt = _rig.Now;

        _rig.Advance(TimeSpan.FromMinutes(5));
        await _rig.PassAsync();

        Assert.Empty(_rig.Open());
        BoxEvent ended = Assert.Single(_rig.Logs.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.RecordingGaps, "gate", null, 10)));
        Assert.Equal(clearedAt, ended.EndUtc);
    }

    [Fact]
    public async Task ACameraSetToNeverEndsItsGapsQuietly()
    {
        DateTimeOffset now = _rig.Now;
        _rig.Covered((now.AddHours(-3), now.AddMinutes(-30)), (now.AddMinutes(-27), now));
        await _rig.PassAsync();
        Assert.Single(_rig.Open());

        _rig.Settings.SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.Never });
        await _rig.PassAsync();

        Assert.Empty(_rig.Open());
        BoxEvent ended = Assert.Single(_rig.Logs.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.RecordingGaps, "gate", null, 10)));
        Assert.Equal(HealthData.NotExpected, ended.Data[HealthData.EndedBecause]);
    }

    private sealed class Rig : IDisposable
    {
        private readonly Meter _meter = new("Bullseye.Control.Tests.Gaps");
        private readonly ControlDatabase _control;
        private (DateTimeOffset From, DateTimeOffset To)[] _covered = [];

        public Rig()
        {
            Logs = new LogsHarness();
            _control = ControlDatabase.Open(Path.Combine(Logs.Directory.Path, ControlDatabase.FileName));
            Cameras = new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), Logs.Time);
            Settings = new SettingsStore(_control, Logs.Time, _meter);
            Media = new FakeMediaCore
            {
                Coverage = request => new Wire.CoverageReply
                {
                    Streams =
                    {
                        new Wire.StreamCoverage
                        {
                            Role = Wire.StreamRole.Main,
                            Ranges =
                            {
                                _covered
                                    .Select(range => (From: Math.Max(range.From.ToUnixTimeMilliseconds(), request.FromUnixMs), To: Math.Min(range.To.ToUnixTimeMilliseconds(), request.ToUnixMs)))
                                    .Where(range => range.To > range.From)
                                    .Select(range => new Wire.TimeRange { StartUnixMs = range.From, EndUnixMs = range.To }),
                            },
                        },
                        new Wire.StreamCoverage { Role = Wire.StreamRole.Sub },
                    },
                },
            };
            Cameras.Add(
                new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, Logs.Time.GetUtcNow()),
                new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/gate"), null));

            // The camera was added long ago, and records the main stream only.
            Logs.Time.Advance(TimeSpan.FromDays(1));
            Settings.SaveGlobal(new SettingsLayer { Streams = RecordedStreams.Main });
            Events = new OpenEvents(Logs.Events, Bus, Logs.Time, Logs.Loggers);
            Watch = new RecordingGapsWatch(Media, Cameras, Settings, Events, Logs.Events, Logs.Time, Logs.Loggers);
        }

        public LogsHarness Logs { get; }

        public CameraStore Cameras { get; }

        public SettingsStore Settings { get; }

        public FakeMediaCore Media { get; }

        public RecordingGapsWatch Watch { get; private set; }

        /// <summary>A new control host on the same logs: the watch remembers nothing.</summary>
        public void NewProcess() => Watch = new RecordingGapsWatch(Media, Cameras, Settings, Events, Logs.Events, Logs.Time, Logs.Loggers);

        public DateTimeOffset Now => Logs.Time.GetUtcNow();

        public void Covered(params (DateTimeOffset From, DateTimeOffset To)[] ranges) => _covered = ranges;

        public void Advance(TimeSpan by) => Logs.Time.Advance(by);

        public Task PassAsync() => Watch.PassAsync(CancellationToken.None);

        public IReadOnlyList<BoxEvent> Open() => Events.Open();

        public CameraHealthPassTests.RecordingBus Bus { get; } = new();

        public OpenEvents Events { get; }

        public void Dispose()
        {
            _control.Dispose();
            Logs.Dispose();
            _meter.Dispose();
        }
    }
}
