using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using MediaWire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>1f Task 9: the persistent queue, the scheduler, the budget and the read grants each job is sent with.</summary>
public sealed class Tier2QueueTests : IDisposable
{
    private static readonly DateTimeOffset Start = LogsHarness.Start; // 08:00 UTC

    private readonly LogsHarness _logs = new();
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly Tier2JobStore _jobs;
    private readonly Runner _runner = new();
    private readonly Audits _audit = new();
    private readonly FakeMediaCore _media = new();
    private readonly string _keys;
    private readonly ReadGrants _grants;
    private readonly Tier2Dispatcher _dispatcher;

    public Tier2QueueTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _logs.Meter);
        Global(new SettingsLayer { TimeZone = "Etc/UTC" });
        _jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(_keys);
        _grants = new ReadGrants(_keys, _logs.Time, _audit, _logs.Meter);
        _dispatcher = NewDispatcher();
    }

    public void Dispose()
    {
        _dispatcher.Dispose();
        _control.Dispose();
        _directory.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public async Task An_alert_job_runs_before_older_detection_jobs()
    {
        Enqueue(Tier2Classes.Detection);
        _logs.Time.Advance(TimeSpan.FromMinutes(1));
        Enqueue(Tier2Classes.Detection);
        Tier2QueuedJob alert = Enqueue(Tier2Classes.Alert);

        await PassAsync();

        Assert.Equal([alert.Id], _runner.Ran.Select(job => job.JobId));
    }

    [Fact]
    public async Task A_spent_hourly_cap_holds_detection_jobs_but_not_alert_jobs()
    {
        Global(new SettingsLayer { TimeZone = "Etc/UTC", Tier2HourlySeconds = 10 });
        _runner.Wall = 20;
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        Assert.Single(_runner.Ran);

        Tier2QueuedJob held = Enqueue(Tier2Classes.Detection);
        Tier2QueuedJob alert = Enqueue(Tier2Classes.Alert);
        await PassAsync();
        await PassAsync();

        Assert.Equal(alert.Id, _runner.Ran[^1].JobId);
        Assert.DoesNotContain(_runner.Ran, job => job.JobId == held.Id);
        Assert.Equal(1, Assert.Single(_jobs.Backlog()).Held);

        // Alerts are counted against the cap and shown: two jobs of 20 s in the hour.
        Tier2BacklogModel backlog = Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow());
        Assert.Equal(40, backlog.Hour.UsedSeconds);
        Assert.Equal(10, backlog.Hour.CapSeconds);

        // An hour later the cap has room again.
        _logs.Time.Advance(TimeSpan.FromHours(1));
        await PassAsync();
        Assert.Equal(held.Id, _runner.Ran[^1].JobId);
    }

    [Fact]
    public async Task A_spent_cap_says_when_held_work_resumes()
    {
        // A cap of 30 s, the night 01:00-06:00 UTC; it is 08:00. Two jobs of 20 s, ten minutes apart, spend the hour.
        Global(new SettingsLayer { TimeZone = "Etc/UTC", Tier2HourlySeconds = 30, OvernightFrom = "01:00", OvernightTo = "06:00", OvernightSeconds = 3600 });
        _runner.Wall = 20;
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        Assert.Null(Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow()).Hour.ResumesAt);

        _logs.Time.Advance(TimeSpan.FromMinutes(10));
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        Enqueue(Tier2Classes.Detection);
        await PassAsync();

        // The first job's 20 s leave the hour at 09:00, and 20 s is under the cap: before the night.
        Tier2BacklogModel backlog = Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow());
        Assert.Equal(1, backlog.Rows.Single().Held[Tier2Classes.Detection]);
        Assert.Equal(Start.AddHours(1), backlog.Hour.ResumesAt);
    }

    [Fact]
    public void With_no_hourly_room_held_work_resumes_at_the_next_night()
    {
        var settings = new Tier2BudgetSettings(TimeSpan.Zero, _ => TimeSpan.Zero, new TimeOnly(1, 0), new TimeOnly(6, 0), TimeSpan.FromHours(1), TimeZoneInfo.Utc);
        var budget = new Tier2Budget();
        DateTimeOffset now = new(2026, 11, 9, 8, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero), budget.ResumesAt(now, settings));
        // In the night with its budget left nothing is held; with no night and no cap it never resumes.
        Assert.Null(budget.ResumesAt(new DateTimeOffset(2026, 11, 9, 2, 0, 0, TimeSpan.Zero), settings));
        Assert.Null(budget.ResumesAt(now, settings with { NightBudget = TimeSpan.Zero }));
    }

    [Fact]
    public void Held_work_resumes_at_the_next_night_in_the_boxs_zone()
    {
        // Moscow is UTC+3 with no DST; the night 23:00-06:00 local crosses midnight; no hourly room.
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        var settings = new Tier2BudgetSettings(TimeSpan.Zero, _ => TimeSpan.Zero, new TimeOnly(23, 0), new TimeOnly(6, 0), TimeSpan.FromHours(1), zone);
        var budget = new Tier2Budget();

        // 15:00 local: tonight's start, 23:00 local, 20:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 20, 0, 0, TimeSpan.Zero), budget.ResumesAt(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero), settings));
    }

    [Fact]
    public void Inside_a_night_whose_budget_is_spent_held_work_resumes_at_the_next_nights_start()
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        var settings = new Tier2BudgetSettings(TimeSpan.Zero, _ => TimeSpan.Zero, new TimeOnly(23, 0), new TimeOnly(6, 0), TimeSpan.FromHours(1), zone);
        var budget = new Tier2Budget();
        // 04:00 local on the 9th, in the night that began at 23:00 on the 8th; its hour is spent.
        DateTimeOffset now = new(2026, 11, 9, 1, 0, 0, TimeSpan.Zero);
        budget.Record(new Tier2Spend(now.AddMinutes(-90), "gate", "plates", TimeSpan.FromHours(1), Tier2Allowance.Night));

        Assert.Equal(Tier2Allowance.Held, budget.Allow(Tier2Classes.Catchup, null, now, settings));
        // Not the night it is in: the next one, 23:00 local on the 9th.
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 20, 0, 0, TimeSpan.Zero), budget.ResumesAt(now, settings));
    }

    [Fact]
    public async Task A_cameras_own_cap_holds_its_work_and_not_another_cameras()
    {
        new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _logs.Time).Add(
            new CameraRecord("gate", "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, _logs.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));
        Assert.True(_settings.SaveCamera("gate", new SettingsLayer { Tier2HourlySeconds = 5 }).IsSaved);
        _runner.Wall = 10;
        Enqueue(Tier2Classes.Detection, camera: "gate");
        await PassAsync();
        Tier2QueuedJob gate = Enqueue(Tier2Classes.Detection, camera: "gate");
        Tier2QueuedJob yard = Enqueue(Tier2Classes.Detection, camera: "yard");

        await PassAsync();
        await PassAsync();

        Assert.Contains(_runner.Ran, job => job.JobId == yard.Id);
        Assert.DoesNotContain(_runner.Ran, job => job.JobId == gate.Id);
        Tier2BacklogModel backlog = Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow());
        Tier2BacklogRowModel gateRow = backlog.Rows.Single(row => row.Camera == "gate");
        Assert.Equal(5, gateRow.CapSeconds);
        Assert.Equal(1, gateRow.Held[Tier2Classes.Detection]);
        Assert.Equal(10, gateRow.UsedSeconds);
    }

    [Fact]
    public async Task Held_jobs_run_in_the_overnight_window_within_its_budget()
    {
        // No hourly room at all; the night is 09:00-10:00 UTC with 30 s; each job takes 20 s.
        Global(new SettingsLayer { TimeZone = "Etc/UTC", Tier2HourlySeconds = 0, OvernightFrom = "09:00", OvernightTo = "10:00", OvernightSeconds = 30 });
        _runner.Wall = 20;
        for (int i = 0; i < 3; i++)
        {
            Enqueue(Tier2Classes.Catchup);
        }

        await PassAsync();
        Assert.Empty(_runner.Ran);

        _logs.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(5));
        await PassAsync();
        await PassAsync();
        await PassAsync();

        Assert.Equal(2, _runner.Ran.Count);
        Assert.Equal(1, Assert.Single(_jobs.Backlog()).Count);
        Tier2BacklogModel backlog = Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow());
        Assert.Equal(40, backlog.Tonight.UsedSeconds);
        Assert.Equal("09:00", backlog.Tonight.From);
    }

    [Fact]
    public void The_night_window_wraps_past_midnight_in_the_boxs_zone()
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"); // UTC+3, no DST
        var settings = new Tier2BudgetSettings(TimeSpan.Zero, _ => TimeSpan.Zero, new TimeOnly(23, 0), new TimeOnly(6, 0), TimeSpan.FromHours(1), zone);

        (DateTimeOffset Start, DateTimeOffset End)? night = Tier2Budget.Night(new DateTimeOffset(2026, 11, 9, 1, 0, 0, TimeSpan.Zero), settings);

        Assert.Equal(new DateTimeOffset(2026, 11, 8, 20, 0, 0, TimeSpan.Zero), night!.Value.Start);
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 3, 0, 0, TimeSpan.Zero), night.Value.End);
        Assert.Null(Tier2Budget.Night(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero), settings));
    }

    [Fact]
    public async Task A_job_whose_footage_goes_before_it_could_run_is_dropped_and_counted()
    {
        _media.Extent = _ => new MediaWire.ExtentReply
        {
            Streams = { new MediaWire.StreamExtent { Role = MediaWire.StreamRole.Main, Range = new MediaWire.TimeRange { StartUnixMs = Start.AddMinutes(-10).ToUnixTimeMilliseconds(), EndUnixMs = Start.ToUnixTimeMilliseconds() } } },
        };
        Enqueue(Tier2Classes.Catchup, from: Start.AddMinutes(-30));
        Tier2QueuedJob kept = Enqueue(Tier2Classes.Catchup, from: Start.AddMinutes(-5), module: "faces");

        await PassAsync();

        Assert.Equal([kept.Id], _runner.Ran.Select(job => job.JobId));

        // A reply that the footage went while it waited is dropped and counted too.
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "no_footage", Reason = "gone" };
        Enqueue(Tier2Classes.Catchup, from: Start.AddMinutes(-5));
        await PassAsync();

        Assert.Empty(_jobs.Backlog());
        Tier2BacklogModel backlog = Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow());
        Assert.Equal(2, backlog.Rows.Single(row => row.Module == "plates").SkippedFootageGone);
    }

    [Fact]
    public async Task The_queue_survives_a_control_host_restart()
    {
        string path = Path.Combine(_directory.Path, "restart", LogDatabase.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Tier2QueuedJob waiting;
        Tier2QueuedJob running;
        using (LogDatabase before = LogDatabase.Open(path, _logs.Time, NullLogger.Instance))
        {
            var jobs = new Tier2JobStore(before, _logs.Time);
            DateTimeOffset start = Start.AddMinutes(-2);
            waiting = jobs.Enqueue(null, "gate", "plates", Tier2Classes.Detection, start, start.AddSeconds(10));
            running = jobs.Enqueue(null, "gate", "faces", Tier2Classes.Alert, start, start.AddSeconds(10));
            Assert.NotNull(jobs.Claim(running.Id));
        }

        // A new process: the file opened again by a new database and store; what was running is queued again, its attempt not counted.
        using LogDatabase reopened = LogDatabase.Open(path, _logs.Time, NullLogger.Instance);
        var after = new Tier2JobStore(reopened, _logs.Time);
        Assert.Equal(1, after.RequeueRunning());
        using Tier2Dispatcher dispatcher = NewDispatcher(after);
        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Equal(new[] { running.Id, waiting.Id }.Order(StringComparer.Ordinal), _runner.Ran.Select(job => job.JobId).Order(StringComparer.Ordinal));
        Assert.All(_runner.Ran, job => Assert.NotEmpty(job.ReadGrant));
    }

    [Fact]
    public async Task A_module_off_answer_drops_the_job_only_when_the_control_host_has_the_module_off_too()
    {
        bool on = true;
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance) { ModuleOn = (_, _) => on };
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "module_off" };
        Enqueue(Tier2Classes.Detection);

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();
        Assert.Equal(1, Assert.Single(_jobs.Backlog()).Count);

        on = false;
        _logs.Time.Advance(Tier2Dispatcher.ModuleOffAfter);
        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();
        Assert.Empty(_jobs.Backlog());
        Assert.Equal(1, Assert.Single(_jobs.Usage(Start)).Skipped[Tier2JobStore.ModuleOff]);
    }

    [Fact]
    public void A_job_carries_its_module_s_own_settings_for_its_camera()
    {
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            ModuleSettings = (camera, module) => new Dictionary<string, string> { ["plates.min_height"] = camera + "/" + module },
        };

        Tier2Job wire = dispatcher.ToWire(Enqueue(Tier2Classes.Detection));

        Assert.Equal(new Dictionary<string, string> { ["plates.min_height"] = wire.CameraId + "/" + wire.Module }, wire.Settings);
    }

    [Fact]
    public void The_job_carries_the_cameras_mask_revision()
    {
        Bullseye.Control.Domain.Analysis.ZonePoint[] window = [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)];
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Masks = camera => camera == "gate" ? new PrivacyMaskSet([window], "rev-1") : PrivacyMaskSet.None,
        };

        Tier2Job wire = dispatcher.ToWire(Enqueue(Tier2Classes.Detection));
        Tier2Job yard = dispatcher.ToWire(Enqueue(Tier2Classes.Detection, camera: "yard"));
        Tier2Job offset = dispatcher.ToWire(Enqueue(Tier2Classes.Offset, module: "_core"));

        // Every module's job gets them (the plates' too), as fractions of the picture, x then y.
        Assert.Equal("rev-1", wire.MaskRevision);
        Assert.Equal([0.1f, 0.1f, 0.4f, 0.1f, 0.4f, 0.5f], Assert.Single(wire.PrivacyMasks).Xy);
        Assert.Empty(yard.PrivacyMasks);
        Assert.Equal(string.Empty, yard.MaskRevision);

        // The core's offset job reads no picture for a module: it goes without them.
        Assert.Empty(offset.PrivacyMasks);
    }

    [Fact]
    public void A_tracks_job_carries_its_label_and_a_scene_job_none()
    {
        DateTimeOffset start = _logs.Time.GetUtcNow().AddMinutes(-2);
        var person = new ObjectRow("obj-1", "gate", "local", "person", null, start, null, null, 0.9, "t1", null, null, start,
            BoxPath: Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([(0, new Bullseye.Ai.Domain.Detection.Box(0.4f, 0.4f, 0.6f, 0.6f)), (500, new Bullseye.Ai.Domain.Detection.Box(0.4f, 0.4f, 0.6f, 0.6f))]));
        var pathless = person with { Id = "obj-2", Label = "vehicle", BoxPath = null };
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Objects = id => id == "obj-1" ? person : id == "obj-2" ? pathless : null,
        };

        Tier2Job track = dispatcher.ToWire(_jobs.Enqueue("obj-1", "gate", "smart_search", Tier2Classes.Detection, start, start.AddSeconds(10)));
        Tier2Job noPath = dispatcher.ToWire(_jobs.Enqueue("obj-2", "gate", "smart_search", Tier2Classes.Detection, start, start.AddSeconds(10)));
        Tier2Job scene = dispatcher.ToWire(Enqueue(Tier2Classes.Detection, module: "smart_search"));

        Assert.Equal("person", track.Label);
        Assert.Equal("vehicle", noPath.Label);
        Assert.Equal(string.Empty, scene.Label);
    }

    [Fact]
    public async Task An_older_ai_host_or_none_answers_a_sentence_unavailable()
    {
        TextEmbedReply none = await new NoTier2Runner().EmbedTextAsync(new TextEmbedRequest { Text = "a red car", Model = "m" }, CancellationToken.None);
        TextEmbedReply fake = await ((ITier2Runner)_runner).EmbedTextAsync(new TextEmbedRequest { Text = "a red car", Model = "m" }, CancellationToken.None);

        Assert.Equal("unavailable", none.Refused);
        Assert.Equal("unavailable", fake.Refused);
        Assert.Empty(none.Vector);
    }

    [Fact]
    public void The_module_s_settings_go_as_invariant_text_and_only_its_own()
    {
        ModuleManifest plates = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().Find("plates")!;

        IReadOnlyDictionary<string, string> values = ModuleSettingValues.For(plates, BuiltInDefaults.Settings);

        Assert.Equal(plates.Settings.Order(StringComparer.Ordinal), values.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("38", values[SettingPaths.PlateMinHeight]);
        Assert.Equal("0.6", values[SettingPaths.PlateMinConfidence]);
    }

    [Fact]
    public void A_damaged_grant_key_is_replaced_and_stops_neither_host()
    {
        string keys = Path.Combine(_directory.Path, "damaged");
        Directory.CreateDirectory(keys);
        File.WriteAllBytes(Path.Combine(keys, ReadGrantKeys.FileName), [1, 2, 3]);

        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(keys), _logs.Time);
        var grants = new ReadGrants(keys, _logs.Time, _audit, _logs.Meter);
        string grant = grants.ForJob(new Tier2Job { JobId = "j", CameraId = "gate", Klass = Tier2Classes.Detection, FromUnixMs = 1_000, ToUnixMs = 2_000 });

        Assert.True(verifier.TryRead(grant, out _));
    }

    [Fact]
    public async Task A_failed_job_retries_twice_then_is_counted_failed()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "failed", Reason = "decoder", WallSeconds = 1 };
        Enqueue(Tier2Classes.Detection);

        for (int i = 0; i < 3; i++)
        {
            await PassAsync();
            _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        }

        Assert.Equal(3, _runner.Ran.Count);
        Assert.Empty(_jobs.Backlog());
        Assert.Equal(1, Assert.Single(_jobs.Usage(Start)).Skipped[Tier2JobStore.Failed]);
    }

    [Fact]
    public async Task A_job_that_hangs_past_its_bound_is_charged_and_dropped_after_its_retries()
    {
        _runner.Reply = _ => throw new Tier2MayHaveRunException(AiHostClient.Tier2Timeout, new AiHostUnavailableException("The AI host did not answer in time."));
        Enqueue(Tier2Classes.Detection);

        for (int i = 0; i < 5; i++)
        {
            await PassAsync();
            _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        }

        Assert.Equal(Tier2JobStore.MaxAttempts, _runner.Ran.Count);
        Assert.Empty(_jobs.Backlog());
        Tier2UsageRow usage = Assert.Single(_jobs.Usage(Start));
        Assert.Equal(1, usage.Skipped[Tier2JobStore.Failed]);
        Assert.Equal(Tier2JobStore.MaxAttempts * AiHostClient.Tier2Timeout.TotalSeconds, usage.WallSeconds);
    }

    [Fact]
    public async Task A_job_refused_its_read_waits_for_the_grant_counting_no_attempt_and_runs_once_it_comes()
    {
        // The media core does not open the camera's recordings yet (its configuration lags, or a key rotated): a configuration refusal,
        // not a failed job. It waits, is logged once, and runs when the grant arrives.
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, new Microsoft.Extensions.Logging.Logger<Tier2Dispatcher>(_logs.Loggers), _media);
        bool granted = false;
        _runner.Reply = job => granted
            ? new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 }
            : new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "read_not_allowed" };
        Enqueue(Tier2Classes.Catchup, module: "smart_search");

        for (int i = 0; i < Tier2JobStore.MaxAttempts + 2; i++)
        {
            await dispatcher.PassAsync(CancellationToken.None);
            await dispatcher.IdleAsync();
            _logs.Time.Advance(Tier2Dispatcher.ModuleOffAfter);
        }

        Assert.Equal(Tier2JobStore.MaxAttempts + 2, _runner.Ran.Count);
        Assert.Equal(1, Assert.Single(_jobs.Backlog()).Count);
        Assert.Single(_logs.Logs.Lines, line => line.Message.Contains("read grant", StringComparison.Ordinal));

        granted = true;
        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Empty(_jobs.Backlog());
        Assert.DoesNotContain(_jobs.Usage(Start), row => row.Skipped.ContainsKey(Tier2JobStore.Failed));
    }

    [Fact]
    public async Task A_job_refused_its_read_while_its_module_is_off_for_the_camera_is_cancelled_not_failed()
    {
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media) { ModuleOn = (_, _) => false };
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "read_not_allowed" };
        Enqueue(Tier2Classes.Detection);

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Empty(_jobs.Backlog());
        IReadOnlyDictionary<string, int> skipped = Assert.Single(_jobs.Usage(Start)).Skipped;
        Assert.Equal(1, skipped[Tier2JobStore.ModuleOff]);
        Assert.False(skipped.ContainsKey(Tier2JobStore.Failed));
    }

    [Fact]
    public async Task A_job_of_a_deleted_camera_refused_its_read_is_cancelled_not_failed()
    {
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media) { CameraKnown = camera => camera != "gate" };
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "read_not_allowed" };
        Enqueue(Tier2Classes.Detection);

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Empty(_jobs.Backlog());
        IReadOnlyDictionary<string, int> skipped = Assert.Single(_jobs.Usage(Start)).Skipped;
        Assert.Equal(1, skipped[Tier2JobStore.CameraGone]);
        Assert.False(skipped.ContainsKey(Tier2JobStore.Failed));
    }

    [Fact]
    public void A_rotation_that_cannot_take_the_key_lock_keeps_the_key_in_use_and_the_start_goes_on()
    {
        var grants = new ReadGrants(_keys, _logs.Time, _audit, _logs.Meter, _logs.Loggers.CreateLogger("test"))
        {
            RotateKeys = _ => throw new IOException("The lock beside the file stayed taken."),
        };
        string before = grants.KeyId;

        Assert.False(grants.TryRotate());

        Assert.Equal(before, grants.KeyId);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        Assert.True(verifier.TryRead(grants.ForJob(new Tier2Job { JobId = "j", CameraId = "gate", Klass = Tier2Classes.Detection, FromUnixMs = 1_000, ToUnixMs = 2_000 }), out _));
        Assert.Contains(_logs.Logs.Lines, line => line.Message.Contains("not rotated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_busy_refusal_or_a_missing_ai_host_counts_no_attempt()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "read_busy" };
        Enqueue(Tier2Classes.Detection);
        for (int i = 0; i < 5; i++)
        {
            await PassAsync();
            _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        }

        _runner.Reply = _ => throw new AiHostUnavailableException();
        await PassAsync();

        Assert.Equal(6, _runner.Ran.Count);
        Assert.Equal(1, Assert.Single(_jobs.Backlog()).Count);
    }

    [Fact]
    public async Task The_backlog_answer_counts_per_camera_module_and_class_with_the_oldest_age()
    {
        Tier2QueuedJob first = Enqueue(Tier2Classes.Detection, camera: "gate");
        _logs.Time.Advance(TimeSpan.FromMinutes(3));
        Enqueue(Tier2Classes.Detection, camera: "gate");
        Enqueue(Tier2Classes.Catchup, camera: "gate");
        Enqueue(Tier2Classes.Detection, camera: "yard", module: "faces");

        Tier2BacklogModel backlog = Tier2Api.Build(_jobs, _dispatcher, _settings, _logs.Time.GetUtcNow());

        Tier2BacklogRowModel gate = backlog.Rows.Single(row => row.Camera == "gate");
        Assert.Equal("plates", gate.Module);
        Assert.Equal(2, gate.Queued[Tier2Classes.Detection]);
        Assert.Equal(1, gate.Queued[Tier2Classes.Catchup]);
        Assert.Equal(0, gate.Queued[Tier2Classes.Alert]);
        Assert.Equal(first.Enqueued, gate.OldestAt);
        Assert.Null(gate.CapSeconds);
        Assert.Equal(1, backlog.Rows.Single(row => row.Camera == "yard").Queued[Tier2Classes.Detection]);
        Assert.Equal(600, backlog.Hour.CapSeconds);
        Assert.Equal(3600, backlog.Tonight.BudgetSeconds);
    }

    [Fact]
    public void Purging_an_object_removes_its_jobs()
    {
        // The purge itself is Task 10's (ModuleStoresTests.Purging_an_object_removes_its_enrichments_and_jobs); here the queue's own rows.
        Run(_logs.Database, """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'gate', 'info', 1, 2, 'm', 2);
            INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('car', 'gate', 'server_analytics', 'vehicle', 1, '000000000001aaaa', 1);
            """);
        _jobs.Enqueue("car", "gate", "plates", Tier2Classes.Detection, Start.AddMinutes(-2), Start.AddMinutes(-1));

        Assert.Equal(1, _logs.Events.Purge(Start, keepAtMost: 1000));

        Assert.Empty(_jobs.Backlog());
    }

    [Fact]
    public async Task Within_one_class_two_modules_take_turns_by_least_used()
    {
        _runner.Wall = 5;
        _runner.Hold = true;
        Enqueue(Tier2Classes.Detection, module: "plates");
        Enqueue(Tier2Classes.Detection, module: "plates");
        _logs.Time.Advance(TimeSpan.FromMinutes(1));
        Enqueue(Tier2Classes.Detection, module: "faces");

        // One job in flight per module: both modules start at once.
        await _dispatcher.PassAsync(CancellationToken.None);
        Assert.Equal(["faces", "plates"], _runner.Started.Select(job => job.Module).Order(StringComparer.Ordinal));
        _runner.Release();
        await _dispatcher.IdleAsync();

        // Pure: with plates having used more of the hour, faces' younger job goes first.
        var budget = new Tier2Budget();
        budget.Record(new Tier2Spend(Start, "gate", "plates", TimeSpan.FromSeconds(30), Tier2Allowance.Hourly));
        Tier2Candidate older = new("a", "gate", "plates", Tier2Classes.Detection, Start.AddMinutes(-10));
        Tier2Candidate younger = new("b", "gate", "faces", Tier2Classes.Detection, Start.AddMinutes(-1));
        Tier2Pick? pick = Tier2Scheduler.Next([older, younger], new HashSet<string>(), _ => Tier2Allowance.Hourly, module => budget.ModuleUsedInHour(Start, module));
        Assert.Equal("b", pick!.Value.Job.Id);
    }

    [Fact]
    public async Task A_job_whose_window_ends_in_the_future_waits_until_not_before_and_is_not_retried_as_failed()
    {
        Tier2QueuedJob job = Enqueue(Tier2Classes.Alert, from: Start.AddSeconds(10), to: Start.AddSeconds(30));
        Assert.Equal(Start.AddSeconds(20), job.NotBefore);

        await PassAsync();
        Assert.Empty(_runner.Ran);

        _logs.Time.Advance(TimeSpan.FromSeconds(20));
        await PassAsync();
        Assert.Single(_runner.Ran);
        Assert.Empty(_jobs.Backlog());
    }

    [Fact]
    public async Task Each_job_goes_with_a_job_grant_over_exactly_what_it_reads()
    {
        Tier2QueuedJob job = Enqueue(Tier2Classes.Detection, from: Start.AddSeconds(-20), to: Start.AddSeconds(-10));
        await PassAsync();

        Tier2Job sent = Assert.Single(_runner.Ran);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        Assert.True(verifier.TryRead(sent.ReadGrant, out ReadGrant? grant));
        Assert.Equal(ReadGrant.Job, grant.Kind);
        Assert.Equal("gate", grant.CameraId);
        Assert.Equal(_logs.Time.GetUtcNow() + ReadGrants.JobLifetime, grant.Expires);
        DateTimeOffset from = DateTimeOffset.FromUnixTimeMilliseconds(sent.FromUnixMs);
        DateTimeOffset to = DateTimeOffset.FromUnixTimeMilliseconds(sent.ToUnixMs);
        Assert.True(grant.Covers("gate", ReadGrant.Main, from, to));
        Assert.False(grant.Covers("gate", ReadGrant.Main, from, to.AddMilliseconds(1)));
        Assert.False(grant.Covers("gate", ReadGrant.Sub, from, to));
        Assert.Equal(job.Id, sent.JobId);

        // An offset measurement's grant: the sub window and the main window widened by StreamOffsets.MaxLag.
        IReadOnlyList<RecordedExtent> reads = Tier2ReadWindows.Of(Tier2Classes.Offset, Start, Start.AddSeconds(20), TimeSpan.Zero, TimeSpan.Zero, []);
        Assert.Equal(StreamOffsets.Reads(Start, Start.AddSeconds(20)), reads);

        // Moments on an unmeasured camera are scanned either side.
        IReadOnlyList<RecordedExtent> moments = Tier2ReadWindows.Of(
            Tier2Classes.Detection, Start, Start.AddSeconds(20), TimeSpan.Zero, TimeSpan.FromMilliseconds(500), [Start.AddSeconds(2), Start.AddSeconds(5)]);
        Assert.Equal(new RecordedExtent("main", Start.AddSeconds(1.5), Start.AddSeconds(5.5).AddMilliseconds(1)), Assert.Single(moments));
    }

    [Fact]
    public void Range_and_all_grants_are_audited_and_job_grants_are_not()
    {
        _grants.ForJob(new Tier2Job { JobId = "j", CameraId = "gate", Klass = Tier2Classes.Detection, FromUnixMs = 1_000, ToUnixMs = 2_000 });
        Assert.Empty(_audit.Entries);

        string range = _grants.ForRange("gate", Start.AddHours(-3), Start, new GrantRequester("u1", "Ann", "192.0.2.5"));
        string all = _grants.ForAll(["gate", "yard"], Start.AddDays(-1), Start, new GrantRequester("u1", "Ann", "192.0.2.5"))!;

        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, entry => Assert.Equal(AuditActions.ReadGrantIssued, entry.Action));
        Assert.Equal("gate", _audit.Entries.First().CameraId);
        Assert.Null(_audit.Entries.Last().CameraId);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        Assert.True(verifier.TryRead(all, out ReadGrant? wide));
        Assert.True(wide.Covers("yard", ReadGrant.Sub, Start.AddHours(-2), Start.AddHours(-1)));
        Assert.False(wide.Covers("porch", ReadGrant.Sub, Start.AddHours(-2), Start.AddHours(-1)));
        Assert.True(verifier.TryRead(range, out ReadGrant? one));
        Assert.False(one.Covers("yard", ReadGrant.Main, Start.AddHours(-2), Start.AddHours(-1)));
    }

    [Fact]
    public async Task When_the_worker_says_it_takes_more_several_cameras_of_a_module_run_at_once()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 0.1, ParallelJobs = 2 };
        Enqueue(Tier2Classes.Detection, camera: "gate");
        await PassAsync();
        _runner.Started.Clear();

        _runner.Hold = true;
        Enqueue(Tier2Classes.Detection, camera: "gate");
        Enqueue(Tier2Classes.Detection, camera: "yard");
        Enqueue(Tier2Classes.Detection, camera: "door");
        await _dispatcher.PassAsync(CancellationToken.None);
        await WaitForStartedAsync(2);

        Assert.Equal(2, _runner.Started.Count);
        Assert.Equal(2, _runner.Started.Select(job => job.CameraId).Distinct().Count());
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task One_camera_never_has_two_jobs_of_a_module_at_once()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 0.1, ParallelJobs = 3 };
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        _runner.Started.Clear();

        _runner.Hold = true;
        Enqueue(Tier2Classes.Detection);
        Enqueue(Tier2Classes.Detection);
        await _dispatcher.PassAsync(CancellationToken.None);
        await WaitForStartedAsync(1);
        await _dispatcher.PassAsync(CancellationToken.None);

        Assert.Single(_runner.Started);
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task Work_on_old_footage_leaves_the_last_place_to_live_work()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 0.1, ParallelJobs = 2 };
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        _runner.Started.Clear();

        _runner.Hold = true;
        Enqueue(Tier2Classes.Catchup, camera: "gate");
        Enqueue(Tier2Classes.Catchup, camera: "yard");
        await _dispatcher.PassAsync(CancellationToken.None);
        await WaitForStartedAsync(1);
        await _dispatcher.PassAsync(CancellationToken.None);
        Assert.Single(_runner.Started);

        Enqueue(Tier2Classes.Detection, camera: "door");
        await _dispatcher.PassAsync(CancellationToken.None);
        await WaitForStartedAsync(2);
        Assert.Contains(_runner.Started, job => job.Klass == Tier2Classes.Detection);
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task While_the_detector_is_busy_work_is_spaced_out_background_work_the_most_and_alerts_not_at_all()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 10, DetectorBusy = true };
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        _runner.Ran.Clear();

        Enqueue(Tier2Classes.Catchup);
        Enqueue(Tier2Classes.Detection, camera: "yard");
        await PassAsync();
        Assert.Empty(_runner.Ran);

        Enqueue(Tier2Classes.Alert, camera: "door");
        await PassAsync();
        Assert.Equal([Tier2Classes.Alert], _runner.Ran.Select(job => job.Klass));
        _runner.Ran.Clear();

        _logs.Time.Advance(TimeSpan.FromSeconds(11));
        await PassAsync();
        Assert.Equal([Tier2Classes.Detection], _runner.Ran.Select(job => job.Klass));
        _runner.Ran.Clear();

        _logs.Time.Advance(TimeSpan.FromSeconds(31));
        await PassAsync();
        Assert.Equal([Tier2Classes.Catchup], _runner.Ran.Select(job => job.Klass));
    }

    [Fact]
    public async Task An_alert_is_sent_at_once_past_a_background_job_of_the_same_camera()
    {
        _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 0.1, ParallelJobs = 1 };
        Enqueue(Tier2Classes.Detection);
        await PassAsync();
        _runner.Started.Clear();

        _runner.Hold = true;
        Enqueue(Tier2Classes.Catchup, camera: "gate");
        await _dispatcher.PassAsync(CancellationToken.None);
        await WaitForStartedAsync(1);
        Enqueue(Tier2Classes.Alert, camera: "gate");
        Enqueue(Tier2Classes.Catchup, camera: "door");
        await _dispatcher.PassAsync(CancellationToken.None);
        await WaitForStartedAsync(2);

        Assert.Equal([Tier2Classes.Catchup, Tier2Classes.Alert], _runner.Started.Select(job => job.Klass));
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task The_next_job_starts_when_one_ends_not_at_the_next_tick()
    {
        // The pace never moves, so nothing but a job's end can start another.
        using Tier2Dispatcher dispatcher = new(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media)
        {
            Pace = new ManualTimeProvider(Start),
        };
        for (int i = 0; i < 5; i++)
        {
            Enqueue(Tier2Classes.Detection);
        }

        await dispatcher.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => !_jobs.Any(), TimeSpan.FromSeconds(20)));
            Assert.Equal(5, _runner.Ran.Count);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }
    }

    private async Task WaitForStartedAsync(int count)
    {
        for (int i = 0; i < 500 && _runner.Started.Count < count; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(_runner.Started.Count >= count);
    }

    private Tier2Dispatcher NewDispatcher(Tier2JobStore? jobs = null) =>
        new(jobs ?? _jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media);

    private async Task PassAsync()
    {
        await _dispatcher.PassAsync(CancellationToken.None);
        await _dispatcher.IdleAsync();
    }

    private Tier2QueuedJob Enqueue(string klass, string camera = "gate", string module = "plates", DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        DateTimeOffset start = from ?? _logs.Time.GetUtcNow().AddMinutes(-2);
        return _jobs.Enqueue(null, camera, module, klass, start, to ?? start.AddSeconds(10));
    }

    private void Global(SettingsLayer layer) => Assert.True(_settings.SaveGlobal(layer).IsSaved);

    private static void Run(LogDatabase database, string sql) => database.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private sealed class Runner : ITier2Runner
    {
        private TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<Tier2Job> Ran { get; } = [];

        public ConcurrentQueue<Tier2Job> Started { get; } = new();

        public double Wall { get; set; } = 1;

        public bool Hold { get; set; }

        public Func<Tier2Job, Tier2Reply>? Reply { get; set; }

        public void Release() => _gate.TrySetResult();

        public async Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            Started.Enqueue(job);
            lock (Ran)
            {
                Ran.Add(job);
            }

            if (Hold)
            {
                await _gate.Task.WaitAsync(cancellation);
            }

            return Reply?.Invoke(job) ?? new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = Wall, AcceleratorSeconds = Wall / 4 };
        }
    }

    private sealed class Audits : IAuditLog
    {
        public ConcurrentQueue<AuditEntry> Entries { get; } = new();

        public void Write(AuditEntry entry) => Entries.Enqueue(entry);
    }
}
