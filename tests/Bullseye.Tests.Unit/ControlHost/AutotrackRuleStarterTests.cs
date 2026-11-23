using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Google.Protobuf;
using Zone = Bullseye.Control.Domain.Analysis.Zone;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The automatic start from a filter (1k Task 11, D13): the whole control host in memory, a simulated PTZ camera <c>gate</c> with a zone Drive (and Lawn), a
/// plain camera <c>yard</c>, a public filter "Dune people" (a person in Drive) carrying a <c>ptz_autotrack</c> rule for <c>gate</c>, and tracks fed through
/// the ingest as the AI host sends them. Firings are waited for on the starter; a check that something started nothing is closed by a later track that does.
/// </summary>
public class AutotrackRuleStarterTests
{
    private const string Drive = "z-drive";
    private const string Lawn = "z-lawn";

    private static readonly PtzOptions FastOptions = new()
    {
        MinInterval = TimeSpan.Zero,
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,
        HeldCameraTimeout = TimeSpan.Zero,
        HeldRefresh = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
    };

    private sealed record Rig(ControlHostFixture Host, string Filter, string Site, DateTimeOffset Start) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public AutotrackService Autotrack => Host.Services.GetRequiredService<AutotrackService>();

        public AutotrackRuleStarter Starter => Host.Services.GetRequiredService<AutotrackRuleStarter>();

        public FakeAiHost Ai => (FakeAiHost)Host.Services.GetRequiredService<IAiHost>();

        public List<AutotrackChangeModel> Changes { get; } = [];

        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public string TrackId(int n) => $"{Site}:{AnalysisResultsIngestTests.S1}:{n}";

        /// <summary>Each track's label as fed, for an AI host that answers it.</summary>
        public ConcurrentDictionary<string, string> Labels { get; } = new(StringComparer.Ordinal);

        public string LabelOf(string trackId) => Labels.GetValueOrDefault(trackId, "person");

        /// <summary>When a track began, where not at the rig's start.</summary>
        public ConcurrentDictionary<int, DateTimeOffset> Starts { get; } = new();

        public void Set(Dictionary<string, object> values)
        {
            SettingsSaveResult saved = Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", values.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value)));
            Assert.True(saved.IsSaved, string.Join(", ", saved.Problems.Select(problem => problem.Problem.ToString())));
        }

        /// <summary>One change of track <paramref name="n"/> on <paramref name="camera"/>, fed to the ingest as the AI host sends it.</summary>
        public void Track(string phase, int n, string label = "person", string? entered = null, string camera = "gate", bool ended = false, byte[]? ground = null, bool ptzAway = false)
        {
            DateTimeOffset now = Host.Time.GetUtcNow();
            Labels[TrackId(n)] = label;
            var change = new TrackChange
            {
                CameraId = camera,
                TrackId = TrackId(n),
                Phase = phase,
                Label = label,
                MaxScore = 0.8,
                StartUnixMs = Starts.GetValueOrDefault(n, Start).ToUnixTimeMilliseconds(),
                EndUnixMs = ended ? now.ToUnixTimeMilliseconds() : 0,
                BoxPath = ByteString.CopyFrom(BoxPathAt(0.6, 0.4, 0.7, 0.8)),
                GroundPointPath = ByteString.CopyFrom(ground ?? [9]),
                BestFrameAtUnixMs = Start.AddSeconds(1).ToUnixTimeMilliseconds(),
                BestFrameJpeg = phase == "confirmed" ? ByteString.CopyFrom([0xff, 0xd8, 0xff, 0xe0, (byte)n]) : ByteString.Empty,
                Model = "yolo11n",
                ModelVersion = "2026.10",
                PtzAway = ptzAway,
            };
            if (entered is not null)
            {
                change.EnteredNow.Add(entered);
                change.Zones.Add(new ZoneVisit { ZoneId = entered, InUnixMs = now.ToUnixTimeMilliseconds() });
            }

            Host.Services.GetRequiredService<AnalysisResultsIngest>().Apply(new AnalysisResult { Track = change });
        }

        /// <summary>A person confirmed on the gate and walking into Drive: the filter's match.</summary>
        public void Walk(int n, string label = "person", string zone = Drive, string camera = "gate")
        {
            Track("confirmed", n, label, camera: camera);
            Track("updated", n, label, zone, camera);
        }

        public IReadOnlyList<AutotrackRuleFiring> FiringsOf(int n) => [.. Starter.Firings.Where(firing => firing.TrackId == TrackId(n))];

        public Bullseye.Control.Host.Events.EventBus Bus => Host.Services.GetRequiredService<Bullseye.Control.Host.Events.EventBus>();

        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Notes a follow's change (started, ended): what a wait on work outside the bus and the starter (the PTZ camera's moves) waits for.</summary>
        public void Changed() => Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        /// <summary>
        /// Waits until every change fed so far has reached the starter, every start it made has come to its outcome and every follow has taken what it
        /// was given, again while that published more: no real time passes, only the work done.
        /// </summary>
        public async Task QuietAsync()
        {
            for (int round = 0; round < 100; round++)
            {
                await Bus.SettledAsync("autotrack-rules").WaitAsync(TimeSpan.FromSeconds(30));
                await Starter.SettledAsync().WaitAsync(TimeSpan.FromSeconds(30));
                await Autotrack.SettledAsync();
                if (Bus.IsSettled("autotrack-rules") && Starter.SettledAsync().IsCompleted)
                {
                    return;
                }
            }

            Assert.Fail("the starter never settled");
        }

        /// <summary>
        /// Waits for <paramref name="done"/>, checked each time the work moved on: the bus delivered what was fed and the follows took what they were
        /// given; then a start under way ended, a follow changed or the AI host was asked; with nothing under way, the fake clock moved on by
        /// <paramref name="step"/> where given. Never a sleep: a deadline only bounds a wait for something that never comes. Once it holds, the work is
        /// left settled (<see cref="QuietAsync"/>), so a change fed next is never dropped as one arriving while a start is under way; a test that holds a
        /// start on purpose passes <paramref name="settle"/> false.
        /// </summary>
        public async Task UntilAsync(Func<bool> done, string what, TimeSpan? step = null, bool settle = true)
        {
            try
            {
                for (int i = 0; i < 400; i++)
                {
                    Task changed = Volatile.Read(ref _changed).Task;
                    await Bus.SettledAsync("autotrack-rules").WaitAsync(TimeSpan.FromSeconds(30));
                    await Autotrack.SettledAsync();
                    if (done())
                    {
                        if (settle)
                        {
                            await QuietAsync();
                        }

                        return;
                    }

                    Task starting = Starter.SettledAsync();
                    if (!starting.IsCompleted)
                    {
                        await Task.WhenAny(starting, changed).WaitAsync(TimeSpan.FromSeconds(10));
                    }
                    else if (step is { } advance)
                    {
                        Host.Time.Advance(advance);
                    }
                    else
                    {
                        await changed.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                }
            }
            catch (TimeoutException)
            {
                // Nothing moved on: the check below says what never came.
            }

            Assert.True(done(), what);
        }

        /// <summary>
        /// A change of track <paramref name="n"/> (its confirmation first, then a zone entry), sent again until it fires, each one only once the one
        /// before came to its outcome, so a resend is never a sighting too many. Every change before it on the bus was then handled.
        /// </summary>
        public async Task FireAsync(int n, string label = "person")
        {
            int before = FiringsOf(n).Count;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                await QuietAsync();
                if (!Labels.ContainsKey(TrackId(n)))
                {
                    Track("confirmed", n, label);
                }
                else
                {
                    Track("updated", n, label, attempt % 2 == 0 ? Lawn : Drive);
                }

                await QuietAsync();

                if (FiringsOf(n).Count > before)
                {
                    return;
                }
            }

            Assert.Fail($"track {n} fired");
        }

        /// <summary>Waits until track <paramref name="n"/> has fired: every change before it on the bus was handled.</summary>
        public Task FiredAsync(int n) => UntilAsync(() => FiringsOf(n).Count > 0, $"track {n} fired");

        public async Task<HttpResponseMessage> AddRuleAsync(string filterId, string camera = "gate", HttpClient? client = null) =>
            await (client ?? Client).PostAsJsonAsync($"api/v1/filters/{filterId}/rules", new { kind = "ptz_autotrack", @params = new { camera_id = camera } });

        public AutotrackChangeModel? Last(string state)
        {
            lock (Changes)
            {
                return Changes.LastOrDefault(change => change.State == state);
            }
        }
    }

    /// <summary>A D8 box path of one record: version 1, then int32 ms and the box's corners as uint16 fractions × 65535.</summary>
    private static byte[] BoxPathAt(double x1, double y1, double x2, double y2)
    {
        byte[] bytes = new byte[13];
        bytes[0] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(5), (ushort)Math.Round(x1 * 65535));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(7), (ushort)Math.Round(y1 * 65535));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(9), (ushort)Math.Round(x2 * 65535));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(11), (ushort)Math.Round(y2 * 65535));
        return bytes;
    }

    private static async Task<Rig> RigAsync(bool withRule = true)
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz() }, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            var handler = new SimulatedCameraHandler(responder);
            services.AddSingleton<OnvifConnector>(_ => _ => handler);
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(FastOptions);
        });
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        cameras.Add(
            new CameraRecord("gate", "Gate", "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        cameras.Add(
            new CameraRecord("yard", "Yard", "Vendor", "Model", "192.0.2.11", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.11/live"), null));
        host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", new PtzCapabilities
        {
            CanMove = true,
            CanReportPosition = true,
            CanAbsolute = true,
            CanSavePreset = true,
            CanRemovePreset = true,
            HomeWorks = true,
            CanMoveDiagonally = true,
            TestedAt = host.Time.GetUtcNow(),
        });
        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
        [
            new Zone(Drive, "Drive", ZoneKind.Zone, square, ["person", "vehicle"], null, null, "zone-1"),
            new Zone(Lawn, "Lawn", ZoneKind.Zone, square, ["person", "vehicle"], null, null, "zone-2"),
        ]));

        // A person in Drive, on any camera.
        var conditions = new FilterConditions([new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ById(Drive)))]);
        Filter filter = host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Dune people", conditions).Filter!;
        var rig = new Rig(host, filter.Id, host.Services.GetRequiredService<ControlDatabase>().SiteId(), host.Time.GetUtcNow().AddMinutes(-1));
        rig.Set(new() { ["autotrack.enabled"] = true, ["detection.enabled"] = true });
        rig.Ai.FollowReply = request => new FollowReply
        {
            TrackId = request.TrackId.Length > 0 ? request.TrackId : "gate:clicked",
            Label = "person",
            Box = new FrameBox { X1 = 0.46f, Y1 = 0.4f, X2 = 0.54f, Y2 = 0.7f },
        };
        rig.Autotrack.Subscribe(change =>
        {
            lock (rig.Changes)
            {
                rig.Changes.Add(change);
            }

            rig.Changed();
        });
        rig.Ai.Asked = rig.Changed;
        if (withRule)
        {
            using HttpResponseMessage made = await rig.AddRuleAsync(filter.Id);
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        return rig;
    }

    [Fact]
    public async Task A_filter_match_on_the_PTZ_camera_starts_following_that_track()
    {
        await using Rig rig = await RigAsync();

        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "a follow started");

        // That track, by its id: no pick by point, at autotrack's priority, named by the filter for Live's badge.
        FollowRequest asked = Assert.Single(rig.Ai.Follows, request => !request.Stop);
        Assert.Equal(rig.TrackId(1), asked.TrackId);
        AutotrackChangeModel started = rig.Last("started")!;
        Assert.Equal((rig.TrackId(1), "filter", rig.Filter, "Dune people"), (started.TrackId, started.StartedBy, started.FilterId, started.FilterName));
        Assert.Equal(PtzLeases.AutotrackPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
        Assert.Equal(AutotrackRuleOutcome.Started, rig.FiringsOf(1)[^1].Outcome);
        Assert.Equal("Dune people", rig.Autotrack.State("gate").FilterName);
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains("Autotrack rule of filter", StringComparison.Ordinal) && line.ToString().Contains("started", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_read_condition_starts_a_follow_on_a_calibrated_read_only(bool uncalibrated, bool follows)
    {
        // A filter of a plate text: the track's event carrying the text passes it, unless its read is marked uncalibrated, which alerts no one.
        await using Rig rig = await RigAsync(withRule: false);
        Filter byPlate = rig.Host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Grey van", new FilterConditions([new TextMatchCondition("QX7KZ93")])).Filter!;
        using (HttpResponseMessage made = await rig.AddRuleAsync(byPlate.Id))
        {
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        rig.Track("confirmed", 1);
        await rig.Starter.SettledAsync();
        ObjectRow row = rig.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", rig.TrackId(1), rig.Start)!;
        Bullseye.Control.Domain.Events.BoxEvent detection = rig.Host.Events.Find(row.EventId!)!;
        var data = new Dictionary<string, string>(detection.Data, StringComparer.Ordinal) { [TextMatchCondition.DataKey] = "QX7KZ93" };
        if (uncalibrated)
        {
            data[FilterEvent.UncalibratedKey] = "true";
        }

        await rig.Starter.HandleAsync(new Bullseye.Control.Domain.Events.EventChange(detection with { Data = data }, Bullseye.Control.Domain.Events.EventPhase.Updated), default);
        await rig.Starter.SettledAsync();
        if (follows)
        {
            await rig.FiredAsync(1);
        }
        else
        {
            Assert.Empty(rig.FiringsOf(1));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task An_enrichment_starts_a_follow_only_for_a_filter_that_was_waiting_for_it(bool asksForIt, bool follows)
    {
        await using Rig rig = await RigAsync(withRule: false);
        Assert.True(rig.Host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new Bullseye.Control.Domain.Settings.SettingsLayer { SmartSearch = true }).IsSaved);
        rig.Track("confirmed", 1);
        await rig.Starter.SettledAsync();
        FilterCondition condition = asksForIt ? new AttributeCondition("upper_color", ["red"]) : new LabelCondition(Pick.Only("person"), null);
        Filter filter = rig.Host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "People", new FilterConditions([condition])).Filter!;
        using (HttpResponseMessage made = await rig.AddRuleAsync(filter.Id))
        {
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        ObjectRow row = rig.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", rig.TrackId(1), rig.Start)!;
        Bullseye.Control.Domain.Events.BoxEvent enriched = rig.Host.Services.GetRequiredService<Bullseye.Control.Host.Events.OpenEvents>().Enrich(row.EventId!, EnrichedEvents.Key,
            EnrichedEvents.PartOf(new Dictionary<string, string> { ["upper_color"] = "red" }, new Dictionary<string, double> { ["upper_color"] = 0.9 }))!;

        await rig.Starter.HandleAsync(new Bullseye.Control.Domain.Events.EventChange(enriched, Bullseye.Control.Domain.Events.EventPhase.Updated) { Enrichment = true }, CancellationToken.None);
        await rig.Starter.SettledAsync();

        if (follows)
        {
            await rig.FiredAsync(1);
        }
        else
        {
            Assert.Empty(rig.FiringsOf(1));
        }
    }

    [Fact]
    public async Task A_describes_rule_starts_a_follow_once_the_enrichment_makes_the_event_match()
    {
        const string Sentence = "a person in a red jacket", Model = "siglip2-b16-224", Version = "2026-11-16-6233b0d8";
        float[] vector = [1, 0, 0, 0, 0, 0, 0, 0];
        await using Rig rig = await RigAsync(withRule: false);
        IServiceProvider services = rig.Host.Services;
        Assert.True(services.GetRequiredService<SettingsStore>().SaveGlobal(new Bullseye.Control.Domain.Settings.SettingsLayer { SmartSearch = true }).IsSaved);
        services.GetRequiredService<Bullseye.Control.Host.SmartSearch.TextVectorCache>().Put(Sentence, Model, Version, vector);
        Filter filter = services.GetRequiredService<FilterStore>().AddPublic("admin", "Red jacket",
            new FilterConditions([new DescribesCondition(Sentence, Bullseye.Control.Domain.SmartSearch.StrengthWords.Good)])).Filter!;
        using (HttpResponseMessage made = await rig.AddRuleAsync(filter.Id))
        {
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        rig.Track("confirmed", 1);
        await rig.Starter.SettledAsync();
        Assert.Empty(rig.FiringsOf(1));
        ObjectRow row = services.GetRequiredService<ObjectStore>().ByTrack("gate", rig.TrackId(1), rig.Start)!;
        services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                VALUES ('v-follow', 'object', $owner, 'smart_search', 'image', $model, $version, 8, $vector, 1);
                """;
            command.Parameters.AddWithValue("$owner", row.Id);
            command.Parameters.AddWithValue("$model", Model);
            command.Parameters.AddWithValue("$version", Version);
            command.Parameters.AddWithValue("$vector", Bullseye.Control.Host.Store.EmbeddingVectors.Encode(vector));
            return command.ExecuteNonQuery();
        });

        services.GetRequiredService<Bullseye.Control.Host.Events.OpenEvents>().Enrich(row.EventId!, EnrichedEvents.Key,
            EnrichedEvents.PartOf(new Dictionary<string, string>(), new Dictionary<string, double>()));

        await rig.FiredAsync(1);
    }

    [Fact]
    public async Task A_track_kept_late_starts_no_follow_where_the_same_live_event_does()
    {
        // The rule comes after the walk, so the walk itself started nothing; then its event is read as it would be marked kept late, and as it is.
        await using Rig rig = await RigAsync(withRule: false);
        rig.Walk(1);
        using (HttpResponseMessage made = await rig.AddRuleAsync(rig.Filter))
        {
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        ObjectRow row = rig.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", rig.TrackId(1), rig.Start)!;
        BoxEvent live = rig.Host.Events.Find(row.EventId!)!;
        BoxEvent late = live with { Data = new Dictionary<string, string>(live.Data) { [LateKept.Data] = LateKept.Yes } };

        await rig.Starter.HandleAsync(new EventChange(late, EventPhase.Updated), CancellationToken.None);
        await rig.Starter.SettledAsync();
        Assert.Empty(rig.FiringsOf(1));

        await rig.Starter.HandleAsync(new EventChange(live, EventPhase.Updated), CancellationToken.None);
        await rig.FiredAsync(1);
        Assert.Equal(AutotrackRuleOutcome.Started, rig.FiringsOf(1)[^1].Outcome);
    }

    [Fact]
    public async Task A_match_outside_the_filters_zone_starts_nothing()
    {
        await using Rig rig = await RigAsync();

        // Confirmed with no zone, then into Lawn: the filter asks for Drive.
        rig.Walk(1, zone: Lawn);
        rig.Walk(2);
        await rig.FiredAsync(2);

        Assert.Empty(rig.FiringsOf(1));
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(1));
        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
    }

    [Fact]
    public async Task A_match_of_a_type_the_filter_lacks_starts_nothing()
    {
        await using Rig rig = await RigAsync();

        // A vehicle in Drive: the filter asks for a person.
        rig.Walk(1, label: "vehicle");
        rig.Walk(2);
        await rig.FiredAsync(2);

        Assert.Empty(rig.FiringsOf(1));
        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
    }

    [Fact]
    public async Task A_match_on_another_camera_does_nothing()
    {
        await using Rig rig = await RigAsync();
        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(rig.Host.Services.GetRequiredService<ZoneStore>().Replace("yard", [new Zone("z-yard-drive", "Drive", ZoneKind.Zone, square, ["person"], null, null, "zone-1")]));

        // The yard's person passes the filter (any camera), but the rule names the gate: handoff is Phase 3.
        rig.Walk(1, zone: "z-yard-drive", camera: "yard");
        rig.Walk(2);
        await rig.FiredAsync(2);

        Assert.DoesNotContain(rig.Starter.Firings, firing => firing.CameraId == "yard");
        Assert.All(rig.Ai.Follows.Where(request => !request.Stop), request => Assert.Equal("gate", request.CameraId));
    }

    [Fact]
    public async Task A_second_match_while_following_keeps_the_current_target_and_is_logged()
    {
        await using Rig rig = await RigAsync();
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");

        rig.Walk(2);
        await rig.FiredAsync(2);

        // Each of its event's changes on the bus is a firing (its start and its update into Drive), every one keeping the target.
        Assert.All(rig.FiringsOf(2), second => Assert.Equal((AutotrackRuleOutcome.Running, rig.TrackId(1)), (second.Outcome, second.FollowedTrackId)));
        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains($"already following track {rig.TrackId(1)}", StringComparison.Ordinal));

        // Said once per track, however often its event is updated.
        rig.Track("updated", 2, entered: Lawn);
        await rig.QuietAsync();
        rig.Walk(3);
        await rig.FiredAsync(3);
        Assert.Single(rig.Host.Logs.Lines, line => line.ToString().Contains($"track {rig.TrackId(2)}", StringComparison.Ordinal) && line.ToString().Contains("already following", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_click_replaces_a_rule_started_target()
    {
        await using Rig rig = await RigAsync();
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the rule's follow started");

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/follow") { Content = JsonContent.Create(new { x = 0.5, y = 0.5 }) };
        request.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
        using HttpResponseMessage clicked = await rig.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, clicked.StatusCode);
        await rig.UntilAsync(() => rig.Autotrack.State("gate").TrackId == "gate:clicked", "the click's target followed");
        Assert.Equal("person", rig.Autotrack.State("gate").StartedBy);
        Assert.Null(rig.Autotrack.State("gate").FilterName);
    }

    [Fact]
    public async Task No_automatic_start_until_back_at_the_return_point_and_the_cooldown_passed()
    {
        await using Rig rig = await RigAsync();
        rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.cooldown"] = 30 });
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");

        // Not seen: lost, then back home, and the end is said once the camera is back.
        await rig.UntilAsync(() => rig.Last("ended") is not null, "the follow ended", TimeSpan.FromMilliseconds(200));
        Assert.Equal("lost", rig.Last("ended")!.Reason);

        rig.Walk(2);
        await rig.FiredAsync(2);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(2)[^1].Outcome);

        // A Stop leaves the camera where it is: not back, however long after.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(31));
        rig.Track("updated", 2, entered: Drive);
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(2), "the cooldown passed: the second follow started");
        using (HttpResponseMessage stopped = await rig.Client.PostAsync("api/v1/devices/gate/ptz/follow/stop", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        }

        rig.Host.Time.Advance(TimeSpan.FromSeconds(31));
        rig.Walk(3);
        await rig.FiredAsync(3);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(3)[^1].Outcome);

        // Sent home by anyone, it is back; once the cooldown has passed from there (and the person's own hold has run out), the next one starts.
        using (var home = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/home/go"))
        {
            home.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage went = await rig.Client.SendAsync(home);
            Assert.True(went.IsSuccessStatusCode, await went.Content.ReadAsStringAsync());
        }

        rig.Host.Time.Advance(TimeSpan.FromSeconds(20));
        rig.Walk(4);
        await rig.FiredAsync(4);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(4)[^1].Outcome);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(11));
        rig.Track("updated", 4, entered: Drive);
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(4), "back home and the cooldown passed: started");
    }

    [Fact]
    public async Task A_follow_that_ended_starts_no_new_follow_from_the_tracks_seen_while_the_camera_turned_once_it_is_home()
    {
        // PR 396 review: while the camera turned, a filter's zone stood for the whole picture. That never starts a follow, and once home the zone
        // judges the tracks again; the track followed before is not followed again.
        await using Rig rig = await RigAsync();
        rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.cooldown"] = 5 });
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");

        // During the follow: the followed person and a passer-by seen with the camera turned, in no zone.
        rig.Track("updated", 1, ptzAway: true);
        rig.Track("confirmed", 2, ptzAway: true);
        rig.Track("updated", 2, ptzAway: true);
        await rig.UntilAsync(() => rig.Last("ended") is not null, "the follow ended", TimeSpan.FromMilliseconds(200));

        // Back home and past the cooldown: their changes, at home or turned again, start nothing; the followed person in Drive neither.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(10));
        rig.Track("updated", 2);
        rig.Track("updated", 2, ptzAway: true);
        rig.Track("updated", 1);
        rig.Track("updated", 1, entered: Drive);

        // A new person walking into Drive at home does: the starter was free all along.
        rig.Walk(3);
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(3), "the new person followed");
        Assert.Single(rig.Ai.Follows, request => !request.Stop && request.TrackId == rig.TrackId(1));
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
        Assert.Equal(2, rig.Changes.Count(change => change.State == "started"));
    }

    [Fact]
    public async Task A_click_is_not_held_by_the_cooldown()
    {
        await using Rig rig = await RigAsync();
        rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.cooldown"] = 600 });
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the rule's follow started");
        await rig.UntilAsync(() => rig.Last("ended") is not null, "the follow ended", TimeSpan.FromMilliseconds(200));

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/follow") { Content = JsonContent.Create(new { x = 0.5, y = 0.5 }) };
        request.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
        using HttpResponseMessage clicked = await rig.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, clicked.StatusCode);
        Assert.Equal("following", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task A_person_holding_the_camera_skips_the_start_and_the_firing_says_ptz_busy()
    {
        await using Rig rig = await RigAsync();
        using (var move = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/move") { Content = JsonContent.Create(new { pan = 0.5, tilt = 0, zoom = 0 }) })
        {
            move.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage moved = await rig.Client.SendAsync(move);
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        }

        rig.Walk(1);
        await rig.FiredAsync(1);

        Assert.Equal(AutotrackRuleOutcome.Busy, rig.FiringsOf(1)[^1].Outcome);
        Assert.Null(rig.Last("started"));
        Assert.DoesNotContain(rig.Ai.Follows, request => !request.Stop);
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains("skipped (ptz-busy)", StringComparison.Ordinal));
        Assert.Equal(PtzLeases.ManualPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
    }

    [Fact]
    public async Task Only_admins_make_the_rule()
    {
        await using Rig rig = await RigAsync(withRule: false);
        using HttpClient editor = rig.Host.NewBrowser(IPAddress.Parse("192.0.2.34"), out _);
        await ScopedUser.Editor("ed", "gate").SignInAsync(rig.Host, editor);

        using HttpResponseMessage refused = await rig.AddRuleAsync(rig.Filter, client: editor);
        using HttpResponseMessage card = await editor.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = rig.Filter });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, card.StatusCode);
        Assert.Empty(rig.Host.Services.GetRequiredService<FilterRuleStore>().Of(rig.Filter));
        using HttpResponseMessage made = await rig.AddRuleAsync(rig.Filter);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
    }

    [Fact]
    public async Task A_rule_on_a_camera_with_autotrack_off_is_refused_in_plain_words()
    {
        await using Rig rig = await RigAsync(withRule: false);
        rig.Set(new() { ["autotrack.enabled"] = false });

        using HttpResponseMessage refused = await rig.AddRuleAsync(rig.Filter);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        string body = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Autotrack is off for Gate. Switch on Autotrack in the camera's PTZ settings first.", body, StringComparison.Ordinal);

        // A camera the filter leaves out is refused as plainly.
        rig.Set(new() { ["autotrack.enabled"] = true });
        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        Filter yardOnly = filters.AddPublic("admin", "Yard people", new FilterConditions([new CameraCondition(Pick.Only("yard"))])).Filter!;
        using HttpResponseMessage leftOut = await rig.AddRuleAsync(yardOnly.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, leftOut.StatusCode);
        Assert.Contains("This filter leaves out Gate", await leftOut.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cameras_card_writes_the_same_rule_on_the_filter_and_moves_it_between_filters()
    {
        await using Rig rig = await RigAsync(withRule: false);
        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        FilterRuleStore rules = rig.Host.Services.GetRequiredService<FilterRuleStore>();
        Filter everyone = filters.AddPublic("admin", "Anyone at the gate", new FilterConditions([new CameraCondition(Pick.Only("gate")), new LabelCondition(Pick.Only("person"), null)])).Filter!;
        filters.AddPublic("admin", "Yard people", new FilterConditions([new CameraCondition(Pick.Only("yard"))]));

        CameraFollowRuleRead none = (await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>("api/v1/devices/gate/ptz/follow/rule"))!;
        Assert.Null(none.FilterId);
        Assert.Contains(none.Filters, choice => choice.FilterId == rig.Filter);
        Assert.Contains(none.Filters, choice => choice.FilterId == everyone.Id);
        Assert.DoesNotContain(none.Filters, choice => choice.Name == "Yard people");

        // A built-in is never offered and never takes the rule: the filter's rules card, where the rule shows too, is not drawn on one.
        Assert.DoesNotContain(none.Filters, choice => choice.FilterId == BuiltInFilters.DetectionsId);
        using (HttpResponseMessage builtIn = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = BuiltInFilters.DetectionsId }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, builtIn.StatusCode);
            Assert.Contains("is built in, so it cannot start a follow", await builtIn.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (HttpResponseMessage set = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = rig.Filter }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        // One source of truth: the rule on the filter, as filters/{id}/rules shows it.
        FilterRule rule = Assert.Single(rules.Of(rig.Filter));
        Assert.Equal((FilterRuleKinds.PtzAutotrack, new PtzAutotrackParams("gate")), (rule.Kind, (PtzAutotrackParams)rule.Params!));

        // Another filter for the same camera: the rule moves, never two.
        using (HttpResponseMessage moved = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = everyone.Id }))
        {
            CameraFollowRuleRead read = (await moved.Content.ReadFromJsonAsync<CameraFollowRuleRead>())!;
            Assert.Equal(everyone.Id, read.FilterId);
        }

        Assert.Empty(rules.Of(rig.Filter));
        Assert.Single(rules.Of(everyone.Id));

        // Through the filter's own route, a second filter for the gate is refused in words.
        using (HttpResponseMessage second = await rig.AddRuleAsync(rig.Filter))
        {
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains("Gate already follows by Anyone at the gate", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (HttpResponseMessage off = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = (string?)null }))
        {
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        }

        Assert.DoesNotContain(rules.All(), one => one.Kind == FilterRuleKinds.PtzAutotrack);
    }

    [Fact]
    public async Task Two_admins_choosing_two_filters_for_one_camera_at_once_leave_one_filter_starting_it()
    {
        await using Rig rig = await RigAsync(withRule: false);
        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        FilterRuleStore rules = rig.Host.Services.GetRequiredService<FilterRuleStore>();
        var gatePeople = new FilterConditions([new CameraCondition(Pick.Only("gate")), new LabelCondition(Pick.Only("person"), null)]);
        string[] made = [.. Enumerable.Range(0, 6).Select(i => filters.AddPublic("admin", $"Gate people {i}", gatePeople).Filter!.Id)];

        for (int round = 0; round < 3; round++)
        {
            // The camera card's route and the filters' own route, all at once.
            HttpResponseMessage[] answers = await Task.WhenAll(made.Select((id, i) => i % 2 == 0
                ? rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = id })
                : rig.AddRuleAsync(id)));
            foreach (HttpResponseMessage answer in answers)
            {
                Assert.True(answer.IsSuccessStatusCode || answer.StatusCode == HttpStatusCode.Conflict, $"{answer.StatusCode}: {await answer.Content.ReadAsStringAsync()}");
                answer.Dispose();
            }

            Assert.Single(rules.All(), rule => rule.Params is PtzAutotrackParams { CameraId: "gate" });
        }
    }

    [Fact]
    public async Task A_slow_pick_does_not_hold_the_bus_and_a_match_meanwhile_is_dropped_not_queued()
    {
        await using Rig rig = await RigAsync();
        var release = new TaskCompletionSource<FollowReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Ai.FollowAnswer = (request, token) => request.TrackId == rig.TrackId(1) ? release.Task.WaitAsync(token) : Task.FromResult(new FollowReply { TrackId = request.TrackId, Label = "person" });

        rig.Walk(1);
        await rig.UntilAsync(() => rig.Ai.Follows.Any(request => request.TrackId == rig.TrackId(1)), "the first pick asked", settle: false);

        // The bus goes on while the pick waits: the second match is handled, and dropped, since a start is under way on the camera.
        rig.Walk(2);
        await rig.UntilAsync(() => rig.Starter.Dropped > 0, "the second match handled while the first pick waits", settle: false);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));

        release.SetResult(new FollowReply { TrackId = rig.TrackId(1), Label = "person" });
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");
        Assert.Equal(rig.TrackId(1), rig.Last("started")!.TrackId);
    }

    [Fact]
    public async Task A_track_the_AI_host_no_longer_has_is_not_asked_for_again()
    {
        await using Rig rig = await RigAsync();
        rig.Ai.FollowReply = _ => new FollowReply { Refused = "nothing_there" };

        rig.Walk(1);
        await rig.FiredAsync(1);
        Assert.Equal(AutotrackRuleOutcome.NothingThere, rig.FiringsOf(1)[^1].Outcome);
        int asked = rig.Ai.Follows.Count(request => request.TrackId == rig.TrackId(1));

        rig.Track("updated", 1, entered: Lawn);
        rig.Track("updated", 1, entered: Drive);
        rig.Walk(2);
        await rig.FiredAsync(2);
        Assert.Equal(asked, rig.Ai.Follows.Count(request => request.TrackId == rig.TrackId(1)));
    }

    [Fact]
    public async Task A_rule_start_sends_the_tracks_place_and_an_older_AI_host_picking_another_object_is_told_to_stop()
    {
        await using Rig rig = await RigAsync();

        // An AI host that does not know track_id picks by the point: here, another object.
        rig.Ai.FollowReply = request => request.Stop ? new FollowReply() : new FollowReply { TrackId = "gate:someone-else", Label = "person" };
        rig.Walk(1);
        await rig.FiredAsync(1);

        FollowRequest asked = rig.Ai.Follows.First(request => request.TrackId == rig.TrackId(1));
        Assert.Equal((0.65, 0.6), (Math.Round(asked.X, 2), Math.Round(asked.Y, 2)));
        Assert.Equal(AutotrackRuleOutcome.NothingThere, rig.FiringsOf(1)[^1].Outcome);
        Assert.True(rig.Ai.Follows[^1].Stop, "the AI host is told to follow nothing");
        Assert.Null(rig.Last("started"));
        Assert.Null(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));
    }

    [Fact]
    public async Task A_rule_start_on_a_camera_that_turns_by_pulses_follows_by_pulses()
    {
        await using Rig rig = await RigAsync();
        rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, Pulses = PtzStepVerdict.Works });

        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the follow started");

        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains("moving in pulses", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rule_start_on_a_camera_nothing_turns_is_refused_and_its_rule_cannot_be_made()
    {
        await using Rig rig = await RigAsync();
        rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, Pulses = PtzStepVerdict.Ignored });

        rig.Walk(1);
        await rig.FiredAsync(1);

        Assert.Equal(AutotrackRuleOutcome.Off, rig.FiringsOf(1)[^1].Outcome);
        Assert.DoesNotContain(rig.Ai.Follows, request => !request.Stop);
        Assert.Null(rig.Last("started"));

        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        Filter other = filters.AddPublic("admin", "Anyone at the gate", new FilterConditions([new CameraCondition(Pick.Only("gate"))])).Filter!;
        using HttpResponseMessage refused = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = other.Id });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("has no PTZ move that turns it", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_a_Stop_the_camera_sent_to_its_return_preset_is_back_and_the_card_said_it_waited()
    {
        await using Rig rig = await RigAsync();
        (await rig.Client.GetAsync("api/v1/devices/gate/ptz/presets")).Dispose();
        rig.Set(new() { ["autotrack.return_preset"] = "slot:1", ["autotrack.cooldown"] = 0 });
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");
        using (HttpResponseMessage stopped = await rig.Client.PostAsync("api/v1/devices/gate/ptz/follow/stop", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        }

        // Left where it was: the rule waits, and the camera's card says so.
        CameraFollowRuleRead waiting = (await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>("api/v1/devices/gate/ptz/follow/rule"))!;
        Assert.True(waiting.WaitingForReturn);
        rig.Walk(2);
        await rig.FiredAsync(2);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(2)[^1].Outcome);

        // Sent to the return preset by a person: back.
        using (var go = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/presets/slot:1/go"))
        {
            go.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage went = await rig.Client.SendAsync(go);
            Assert.True(went.IsSuccessStatusCode, await went.Content.ReadAsStringAsync());
        }

        CameraFollowRuleRead back = (await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>("api/v1/devices/gate/ptz/follow/rule"))!;
        Assert.False(back.WaitingForReturn);

        // Once the person's own hold has run out, the next match starts.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(16));
        rig.Walk(3);
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(3), "back at the return preset: started");
    }

    [Fact]
    public async Task A_filter_edited_to_leave_the_camera_out_is_flagged_on_the_cameras_card()
    {
        await using Rig rig = await RigAsync();
        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        Filter filter = filters.Find(rig.Filter)!;
        filters.Change(filter.Id, filter.Name, new FilterConditions([new CameraCondition(Pick.Only("yard"))]), filter.Visibility);

        CameraFollowRuleRead read = (await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>("api/v1/devices/gate/ptz/follow/rule"))!;

        Assert.Equal(rig.Filter, read.FilterId);
        Assert.False(read.Covers);
    }

    /// <summary>
    /// The owner's follow of anything (2026-11-16): a filter that takes every object at the gate, an AI host that answers each track's own label, and one that
    /// has nothing at a point (so a lost follow does not retake another object meanwhile).
    /// </summary>
    private static async Task<Rig> AnythingRigAsync()
    {
        Rig rig = await RigAsync(withRule: false);
        Filter anything = rig.Host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Anything at the gate", new FilterConditions([new CameraCondition(Pick.Only("gate"))])).Filter!;
        using HttpResponseMessage made = await rig.AddRuleAsync(anything.Id);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        rig.Set(new() { ["autotrack.lost_after"] = 60 });
        rig.Ai.FollowReply = request => request.Stop ? new FollowReply()
            : request.TrackId.Length == 0 ? new FollowReply { Refused = "nothing_there" }
            : new FollowReply { TrackId = request.TrackId, Label = rig.LabelOf(request.TrackId), Box = new FrameBox { X1 = 0.6f, Y1 = 0.4f, X2 = 0.7f, Y2 = 0.8f } };
        return rig;
    }

    [Fact]
    public async Task A_followed_car_gives_way_to_a_person_seen_twice_after_the_least_time_on_it()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "the car followed");

        // Seen once: not yet. Seen twice, but the car was only just reached: not yet.
        await rig.FireAsync(2);
        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        await rig.FireAsync(2);
        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.All(rig.FiringsOf(2), firing => Assert.Equal((AutotrackRuleOutcome.Running, rig.TrackId(1)), (firing.Outcome, firing.FollowedTrackId)));

        // Past the least time on the car, the person's next change moves the follow to them.
        rig.Host.Time.Advance(AutotrackTargets.MinOnTarget + TimeSpan.FromSeconds(1));
        await rig.FireAsync(2);
        await rig.UntilAsync(() => rig.Autotrack.State("gate").TrackId == rig.TrackId(2), "the follow moved to the person");

        Assert.Equal(AutotrackRuleOutcome.Started, rig.FiringsOf(2)[^1].Outcome);
        Assert.Equal((rig.TrackId(1), "stopped"), (rig.Last("ended")!.TrackId, rig.Last("ended")!.Reason));
        Assert.Equal((rig.TrackId(2), "filter"), (rig.Last("started")!.TrackId, rig.Last("started")!.StartedBy));

        // In the old follow's place: the camera kept at autotrack's priority, the AI host never told to stop, no cooldown left behind.
        Assert.Equal(PtzLeases.AutotrackPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.Stop);
        Assert.False(rig.Autotrack.WaitingForReturn("gate"));
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains($"moved from track {rig.TrackId(1)}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_followed_person_stays_followed_when_a_car_appears()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the person followed");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(10));

        // The car's changes ask for the person followed already: nothing to say. A later person's change closes the check.
        rig.Track("confirmed", 2, "vehicle");
        rig.Track("updated", 2, "vehicle", Drive);
        await rig.FireAsync(3);

        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
        Assert.Single(rig.Changes, change => change.State == "started");
    }

    [Fact]
    public async Task Two_people_do_not_take_the_follow_from_each_other()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first person followed");

        for (int round = 0; round < 3; round++)
        {
            rig.Host.Time.Advance(TimeSpan.FromSeconds(4));
            await rig.FireAsync(2);
            rig.Track("updated", 1, entered: round % 2 == 0 ? Lawn : Drive);
        }

        await rig.FireAsync(3);

        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2) || request.TrackId == rig.TrackId(3));
        Assert.Single(rig.Changes, change => change.State == "started");
        Assert.All(rig.FiringsOf(2).Concat(rig.FiringsOf(3)), firing => Assert.Equal((AutotrackRuleOutcome.Running, rig.TrackId(1)), (firing.Outcome, firing.FollowedTrackId)));
    }

    [Fact]
    public async Task With_a_car_and_a_person_both_in_view_the_follow_starts_on_the_person()
    {
        await using Rig rig = await AnythingRigAsync();

        // A person holds the camera while both come into view: neither starts.
        using (var move = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/move") { Content = JsonContent.Create(new { pan = 0.5, tilt = 0, zoom = 0 }) })
        {
            move.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage moved = await rig.Client.SendAsync(move);
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        }

        await rig.FireAsync(1, "vehicle");
        await rig.FireAsync(2);
        Assert.Equal(AutotrackRuleOutcome.Busy, rig.FiringsOf(2)[^1].Outcome);
        Assert.Null(rig.Last("started"));

        // Their hold run out, the car's change comes first: the person is followed.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(16));
        await rig.Starter.SettledAsync();
        rig.Track("updated", 1, "vehicle", Drive);
        await rig.UntilAsync(() => rig.Last("started") is not null, "a follow started");

        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(1));
    }

    [Fact]
    public async Task A_lost_follow_gives_way_at_once_to_a_new_person()
    {
        // Dune, 2026-11-22: track 33 followed and never seen again; a new confirmed person about 8 s on was skipped, "already following track 33".
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first person followed");

        rig.Host.Time.Advance(TimeSpan.FromSeconds(8));
        rig.Starts[2] = rig.Host.Time.GetUtcNow();

        // Seen once: not yet, as for a switch. Seen twice: it takes the follow.
        await rig.FireAsync(2);
        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        await rig.FireAsync(2);
        await rig.UntilAsync(() => rig.Autotrack.State("gate").TrackId == rig.TrackId(2), "the new person took the lost follow");

        Assert.Equal((rig.TrackId(1), "stopped"), (rig.Last("ended")!.TrackId, rig.Last("ended")!.Reason));
        Assert.Equal(PtzLeases.AutotrackPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
    }

    [Fact]
    public async Task A_lost_persons_follow_is_not_taken_by_a_new_car()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the person followed");

        rig.Host.Time.Advance(TimeSpan.FromSeconds(8));
        rig.Starts[2] = rig.Host.Time.GetUtcNow();
        rig.Track("confirmed", 2, "vehicle");
        rig.Track("updated", 2, "vehicle", Drive);

        // A later change of a person there before the loss, standing, closes the check: it takes nothing either.
        await rig.FireAsync(3);

        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
    }

    [Fact]
    public async Task With_people_first_switched_off_a_followed_car_is_kept()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Set(new() { ["autotrack.prefer_people"] = false });
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "the car followed");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(5));

        await rig.FireAsync(2);
        await rig.FireAsync(2);
        await rig.FireAsync(2);

        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
    }

    [Fact]
    public async Task A_car_follow_that_ends_on_its_own_during_the_persons_pick_leaves_the_AI_host_following_nothing()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "the car followed");
        rig.Host.Time.Advance(AutotrackTargets.MinOnTarget + TimeSpan.FromSeconds(1));

        // While the person is picked, autotrack is switched off on the camera: the car's follow ends by itself, its word to the AI host perhaps first.
        int answered = -1;
        rig.Ai.FollowAnswer = async (request, token) =>
        {
            if (request.TrackId == rig.TrackId(2))
            {
                rig.Set(new() { ["autotrack.enabled"] = false });
                for (int i = 0; i < 300 && rig.Last("ended") is null; i++)
                {
                    await Task.Delay(10, token);
                }

                answered = rig.Ai.Follows.Count;
            }

            return new FollowReply { TrackId = request.TrackId, Label = rig.LabelOf(request.TrackId) };
        };
        await rig.FireAsync(2);
        await rig.FireAsync(2);
        await rig.UntilAsync(() => rig.FiringsOf(2)[^1].Outcome != AutotrackRuleOutcome.Running, "the switch came to its outcome");

        // No follow owns the person's pick: once it is answered, the AI host is told to stop, and nothing follows.
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(2)[^1].Outcome);
        List<FollowRequest> asked = [.. rig.Ai.Follows];
        Assert.True(answered >= 0, "the person was picked");
        Assert.Contains(asked.Skip(answered), request => request.Stop);
        Assert.True(asked[^1].Stop, "the last word to the AI host is a stop");
        Assert.DoesNotContain("gate", rig.Autotrack.Following);
        Assert.Equal(rig.TrackId(1), rig.Last("started")!.TrackId);
    }

    [Fact]
    public async Task A_person_the_AI_host_refuses_is_not_asked_for_again()
    {
        await using Rig rig = await AnythingRigAsync();
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "the car followed");
        rig.Host.Time.Advance(AutotrackTargets.MinOnTarget + TimeSpan.FromSeconds(1));
        rig.Ai.FollowReply = request => request.TrackId == rig.TrackId(2)
            ? new FollowReply { Refused = "nothing_there" }
            : new FollowReply { TrackId = request.TrackId, Label = rig.LabelOf(request.TrackId) };

        await rig.FireAsync(2);
        await rig.FireAsync(2);
        Assert.Equal(AutotrackRuleOutcome.NothingThere, rig.FiringsOf(2)[^1].Outcome);

        // Its later changes ask for nothing; a later person's change closes the check.
        rig.Track("updated", 2, entered: Drive);
        rig.Track("updated", 2, entered: Lawn);
        await rig.FireAsync(3);

        Assert.Single(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
        Assert.NotEqual(rig.TrackId(2), rig.Autotrack.State("gate").TrackId);
    }

    [Fact]
    public async Task What_the_starter_keeps_of_a_track_goes_when_it_ends_though_the_rule_is_gone()
    {
        await using Rig rig = await AnythingRigAsync();
        await rig.FireAsync(1);
        await rig.FireAsync(2);
        Assert.Contains("gate", rig.Starter.Remembering);

        using (HttpResponseMessage off = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = (string?)null }))
        {
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        }

        rig.Track("ended", 1, ended: true);
        rig.Track("ended", 2, ended: true);
        await rig.UntilAsync(() => rig.Starter.Remembering.Count == 0, "both tracks let go");
    }

    [Fact]
    public async Task What_the_starter_keeps_of_a_camera_goes_with_the_camera()
    {
        await using Rig rig = await AnythingRigAsync();
        await rig.FireAsync(1);
        await rig.FireAsync(2);
        Assert.Contains("gate", rig.Starter.Remembering);

        rig.Host.Services.GetRequiredService<CameraStore>().Delete("gate");

        Assert.Empty(rig.Starter.Remembering);
    }

    /// <summary>The gate with no filter's rule, its Follow automatically set to Everything, and an AI host that follows any track by its id.</summary>
    private static async Task<Rig> EverythingRigAsync()
    {
        Rig rig = await RigAsync(withRule: false);
        rig.Set(new() { ["autotrack.lost_after"] = 60 });
        rig.Ai.FollowReply = request => request.Stop ? new FollowReply()
            : request.TrackId.Length == 0 ? new FollowReply { Refused = "nothing_there" }
            : new FollowReply { TrackId = request.TrackId, Label = rig.LabelOf(request.TrackId), Box = new FrameBox { X1 = 0.6f, Y1 = 0.4f, X2 = 0.7f, Y2 = 0.8f } };
        using HttpResponseMessage set = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { everything = true });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        return rig;
    }

    [Fact]
    public async Task Everything_starts_a_follow_on_any_object_of_the_camera_with_no_filter_and_no_zone()
    {
        await using Rig rig = await EverythingRigAsync();

        // A car, in no zone: no filter would pass it ("Dune people" wants a person in Drive), Everything follows it.
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "a follow started");

        AutotrackChangeModel started = rig.Last("started")!;
        Assert.Equal((rig.TrackId(1), "everything", (string?)null, (string?)null), (started.TrackId, started.StartedBy, started.FilterId, started.FilterName));
        Assert.Equal(PtzLeases.AutotrackPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
        AutotrackRuleFiring firing = rig.FiringsOf(1)[^1];
        Assert.Equal((AutotrackRuleOutcome.Started, (string?)null), (firing.Outcome, firing.FilterId));

        // Another camera's object never starts the gate's follow.
        rig.Track("confirmed", 2, camera: "yard");
        await rig.Starter.SettledAsync();
        Assert.Empty(rig.FiringsOf(2));
    }

    /// <summary>A D8 ground-point path: version 1, then int32 ms and the point as uint16 fractions × 65535.</summary>
    private static byte[] GroundAt(params (int Ms, double X, double Y)[] points)
    {
        byte[] bytes = new byte[1 + (points.Length * 8)];
        bytes[0] = 1;
        for (int i = 0; i < points.Length; i++)
        {
            Span<byte> span = bytes.AsSpan(1 + (i * 8));
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span, points[i].Ms);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[4..], (ushort)Math.Round(points[i].X * 65535));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[6..], (ushort)Math.Round(points[i].Y * 65535));
        }

        return bytes;
    }

    [Fact]
    public async Task Everything_never_starts_on_an_object_that_stands_still()
    {
        await using Rig rig = await EverythingRigAsync();

        // A car that stands where it was confirmed (its ground point never travels): seen standing, as a filter's Moving condition reads it.
        rig.Track("confirmed", 1, "vehicle", ground: GroundAt((0, 0.5, 0.8)));
        rig.Track("updated", 1, "vehicle", Lawn, ground: GroundAt((2000, 0.5, 0.8), (4000, 0.501, 0.8)));
        rig.Track("updated", 1, "vehicle", Drive, ground: GroundAt((6000, 0.5, 0.801)));

        // A car that drives in: followed. Every change before it was handled.
        rig.Track("confirmed", 2, "vehicle", ground: GroundAt((0, 0.2, 0.8)));
        rig.Track("updated", 2, "vehicle", Lawn, ground: GroundAt((2000, 0.3, 0.8)));
        await rig.UntilAsync(() => rig.Last("started") is not null, "the moving car followed");

        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
        Assert.Empty(rig.FiringsOf(1));
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(1));
    }

    [Fact]
    public async Task Everything_follows_a_parked_car_once_not_again_after_the_cooldown_and_the_return()
    {
        await using Rig rig = await EverythingRigAsync();
        rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.cooldown"] = 5 });

        // It drove in and parked: followed once, then lost (it sends no more boxes), and the camera goes back.
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "the car followed");
        await rig.UntilAsync(() => rig.Last("ended") is not null, "the follow ended", TimeSpan.FromMilliseconds(200));

        // Back and past the cooldown: the parked car's changes start nothing; a new car's does.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(10));
        rig.Track("updated", 1, "vehicle", Lawn);
        rig.Track("updated", 1, "vehicle", Drive);
        rig.Track("confirmed", 2, "vehicle");
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(2), "the new car followed");

        Assert.Single(rig.Ai.Follows, request => !request.Stop && request.TrackId == rig.TrackId(1));
        Assert.Equal(2, rig.Changes.Count(change => change.State == "started"));
    }

    [Fact]
    public async Task Everything_starts_on_the_person_when_a_car_and_a_person_are_both_in_view()
    {
        await using Rig rig = await EverythingRigAsync();

        // A person holds the camera while both come into view: neither starts.
        using (var move = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/move") { Content = JsonContent.Create(new { pan = 0.5, tilt = 0, zoom = 0 }) })
        {
            move.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage moved = await rig.Client.SendAsync(move);
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        }

        await rig.FireAsync(1, "vehicle");
        await rig.FireAsync(2);
        Assert.Equal(AutotrackRuleOutcome.Busy, rig.FiringsOf(2)[^1].Outcome);
        Assert.Null(rig.Last("started"));

        // Their hold run out, the car's change comes first (a zone it walks into, which Everything does not look at): the person is followed.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(16));
        await rig.Starter.SettledAsync();
        rig.Track("updated", 1, "vehicle", Lawn);
        await rig.UntilAsync(() => rig.Last("started") is not null, "a follow started");

        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(1));
    }

    [Fact]
    public async Task Everything_moves_a_followed_car_to_a_person_and_a_click_is_never_taken_over()
    {
        await using Rig rig = await EverythingRigAsync();
        rig.Track("confirmed", 1, "vehicle");
        await rig.UntilAsync(() => rig.Last("started") is not null, "the car followed");

        rig.Host.Time.Advance(AutotrackTargets.MinOnTarget + TimeSpan.FromSeconds(1));
        await rig.FireAsync(2);
        await rig.FireAsync(2);
        await rig.UntilAsync(() => rig.Autotrack.State("gate").TrackId == rig.TrackId(2), "the follow moved to the person");
        Assert.Equal((rig.TrackId(2), "everything"), (rig.Last("started")!.TrackId, rig.Last("started")!.StartedBy));

        // A click on a car: Everything never takes it over, not even for a person.
        rig.Labels["gate:clicked"] = "vehicle";
        Func<FollowRequest, FollowReply> byId = rig.Ai.FollowReply!;
        rig.Ai.FollowReply = request => request.TrackId.Length == 0 && !request.Stop
            ? new FollowReply { TrackId = "gate:clicked", Label = "vehicle", Box = new FrameBox { X1 = 0.46f, Y1 = 0.4f, X2 = 0.54f, Y2 = 0.7f } }
            : byId(request);
        using (var click = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/follow") { Content = JsonContent.Create(new { x = 0.5, y = 0.5 }) })
        {
            click.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage clicked = await rig.Client.SendAsync(click);
            Assert.Equal(HttpStatusCode.OK, clicked.StatusCode);
        }

        await rig.UntilAsync(() => rig.Autotrack.State("gate").TrackId == "gate:clicked", "the click's target followed");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(10));
        await rig.FireAsync(3);
        await rig.FireAsync(3);
        Assert.Equal(("gate:clicked", "person"), (rig.Autotrack.State("gate").TrackId, rig.Autotrack.State("gate").StartedBy));
        Assert.All(rig.FiringsOf(3), one => Assert.Equal(AutotrackRuleOutcome.Running, one.Outcome));
    }

    [Fact]
    public async Task Off_after_Everything_starts_nothing_and_a_filter_chosen_then_still_starts_its_follows()
    {
        await using Rig rig = await EverythingRigAsync();
        using (HttpResponseMessage off = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = (string?)null }))
        {
            CameraFollowRuleRead read = (await off.Content.ReadFromJsonAsync<CameraFollowRuleRead>())!;
            Assert.Equal((HttpStatusCode.OK, false, (string?)null), (off.StatusCode, read.Everything, read.FilterId));
        }

        rig.Track("confirmed", 1, "vehicle");
        rig.Track("confirmed", 2);
        await rig.Starter.SettledAsync();

        using (HttpResponseMessage set = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = rig.Filter }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        // The filter's match starts the follow: the car and the person outside Drive, seen while Off, started nothing.
        rig.Walk(3);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the filter's follow started");
        Assert.Equal((rig.TrackId(3), "filter", rig.Filter), (rig.Last("started")!.TrackId, rig.Last("started")!.StartedBy, rig.Last("started")!.FilterId));
        Assert.Empty(rig.FiringsOf(1));
        Assert.Empty(rig.FiringsOf(2));
        Assert.Single(rig.Changes, change => change.State == "started");
    }

    [Fact]
    public async Task Everything_round_trips_through_the_follow_rule_route_and_never_stands_beside_a_filter()
    {
        await using Rig rig = await RigAsync();
        FilterRuleStore rules = rig.Host.Services.GetRequiredService<FilterRuleStore>();
        SettingsStore settings = rig.Host.Services.GetRequiredService<SettingsStore>();
        const string Route = "api/v1/devices/gate/ptz/follow/rule";

        CameraFollowRuleRead before = (await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>(Route))!;
        Assert.Equal((rig.Filter, false), (before.FilterId, before.Everything));

        // Everything takes the filter's place: the rule goes, the camera's setting is on, and a read says so.
        using (HttpResponseMessage set = await rig.Client.PutAsJsonAsync(Route, new { everything = true }))
        {
            CameraFollowRuleRead read = (await set.Content.ReadFromJsonAsync<CameraFollowRuleRead>())!;
            Assert.Equal((HttpStatusCode.OK, true, (string?)null, (string?)null), (set.StatusCode, read.Everything, read.FilterId, read.RuleId));
        }

        Assert.DoesNotContain(rules.All(), one => one.Kind == FilterRuleKinds.PtzAutotrack);
        Assert.True(settings.Resolve("gate").Settings.AutotrackFollowEverything);
        Assert.True((await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>(Route))!.Everything);

        // A filter's own rules card cannot add a follow of the gate beside it.
        using (HttpResponseMessage beside = await rig.AddRuleAsync(rig.Filter))
        {
            Assert.Equal(HttpStatusCode.Conflict, beside.StatusCode);
            Assert.Contains("Gate follows everything", await beside.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // A filter chosen: Everything goes off, the rule is back.
        using (HttpResponseMessage chosen = await rig.Client.PutAsJsonAsync(Route, new { filterId = rig.Filter }))
        {
            CameraFollowRuleRead read = (await chosen.Content.ReadFromJsonAsync<CameraFollowRuleRead>())!;
            Assert.Equal((rig.Filter, false), (read.FilterId, read.Everything));
        }

        Assert.False(settings.Resolve("gate").Settings.AutotrackFollowEverything);
        Assert.Single(rules.Of(rig.Filter));

        // Nor does the settings route switch Everything on beside the filter.
        using (var patch = new HttpRequestMessage(HttpMethod.Patch, "api/v1/devices/gate/settings") { Content = JsonContent.Create(new { values = new Dictionary<string, object> { ["autotrack.follow_everything"] = true } }) })
        {
            using HttpResponseMessage refused = await rig.Client.SendAsync(patch);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("Gate follows by Dune people", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // Both at once is no choice; a camera that may not follow is refused in the box's words.
        using (HttpResponseMessage both = await rig.Client.PutAsJsonAsync(Route, new { filterId = rig.Filter, everything = true }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, both.StatusCode);
        }

        rig.Set(new() { ["autotrack.enabled"] = false });
        using (HttpResponseMessage off = await rig.Client.PutAsJsonAsync(Route, new { everything = true }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, off.StatusCode);
            Assert.Contains("Autotrack is off for Gate", await off.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Single(rules.Of(rig.Filter));
    }

    private sealed record CameraFollowRuleRead(string? FilterId, string? FilterName, string? RuleId, bool On, List<Choice> Filters, bool Covers = true, bool WaitingForReturn = false, bool Everything = false);

    private sealed record Choice(string FilterId, string Name);
}
