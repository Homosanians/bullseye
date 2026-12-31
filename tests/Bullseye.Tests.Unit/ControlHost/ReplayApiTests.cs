using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The control host's replay API, its one replay per box, its grant and audit, the wakes and values it sends,
/// and the socket it forwards the AI host's batches on.
/// </summary>
public sealed class ReplayApiTests
{
    private const string Model = "yolo11n";

    private static readonly string[] Car = ["vehicle"];

    [Fact]
    public async Task Only_an_admin_who_can_watch_the_camera_replays_it()
    {
        await using ControlHostFixture host = await StartAsync();

        // A viewer and an editor who may watch the camera's recordings are not admins; a live-only viewer may not watch them; a camera
        // outside a viewer's view does not exist for them.
        int octet = 50;
        foreach ((ScopedUser user, string camera, HttpStatusCode expected) in new[]
        {
            (ScopedUser.ViewOnly("vic", "gate"), "gate", HttpStatusCode.Forbidden),
            (ScopedUser.Editor("ed", "gate"), "gate", HttpStatusCode.Forbidden),
            (ScopedUser.LiveOnly("ben", "gate"), "gate", HttpStatusCode.Forbidden),
            (ScopedUser.ViewOnly("val", "gate"), "yard", HttpStatusCode.NotFound),
        })
        {
            HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet++}"));
            await user.SignInAsync(host, client);
            using HttpResponseMessage refused = await client.PostAsJsonAsync($"api/v1/devices/{camera}/replay", Span(host));
            Assert.Equal(expected, refused.StatusCode);
            using HttpResponseMessage notCancelled = await client.DeleteAsync($"api/v1/devices/{camera}/replay/any");
            Assert.Equal(expected, notCancelled.StatusCode);
        }

        Assert.Empty(Ai(host).Replays);

        HttpClient admin = host.NewBrowser(IPAddress.Parse("192.0.2.70"));
        await ScopedUser.Admin("amy").SignInAsync(host, admin);
        using HttpResponseMessage started = await admin.PostAsJsonAsync("api/v1/devices/gate/replay", Span(host));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
    }

    [Fact]
    public async Task A_span_over_the_cap_is_refused()
    {
        await using ControlHostFixture host = await StartAsync();
        DateTimeOffset from = host.Time.GetUtcNow().AddHours(-1);

        JsonElement tooLong = await RefusedAsync(host, new { from, to = from.AddSeconds(121) }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(Problems.ReplayTooLong, tooLong.GetProperty("type").GetString());
        Assert.Equal(120, tooLong.GetProperty("maxSeconds").GetInt32());

        // Exactly the cap runs; the pre-roll before it is not counted.
        using (HttpResponseMessage atCap = await host.Client.PostAsJsonAsync("api/v1/devices/gate/replay", new { from, to = from.AddSeconds(120) }))
        {
            Assert.Equal(HttpStatusCode.Created, atCap.StatusCode);
            Assert.Equal(from.AddSeconds(-5).ToUnixTimeMilliseconds(), Assert.Single(Ai(host).Replays).PrerollFromUnixMs);
        }

        await CancelAsync(host, Assert.Single(Ai(host).Replays).ReplayId);
        Assert.Equal(Problems.Validation, (await RefusedAsync(host, new { from, to = from }, HttpStatusCode.UnprocessableEntity)).GetProperty("type").GetString());
        Assert.Equal(Problems.Validation, (await RefusedAsync(host, new { from, to = from.AddSeconds(10), stream = "sub" }, HttpStatusCode.UnprocessableEntity)).GetProperty("type").GetString());
        JsonElement badValue = await RefusedAsync(host, new { from, to = from.AddSeconds(10), values = new { minScore = 5.0 } }, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("detection.min_score", badValue.GetProperty("errors")[0].GetProperty("path").GetString(), StringComparison.Ordinal);
        Assert.Single(Ai(host).Replays);
    }

    [Fact]
    public async Task A_replay_reads_only_through_a_range_grant_for_that_camera_and_span()
    {
        await using ControlHostFixture host = await StartAsync(services => services.AddHostedService<Bullseye.Control.Host.Events.LogServices>());
        DateTimeOffset from = host.Time.GetUtcNow().AddHours(-1);
        DateTimeOffset to = from.AddSeconds(60);
        (await StartReplayAsync(host, new { from, to })).Dispose();

        ReplayRequest sent = Assert.Single(Ai(host).Replays);
        Assert.NotEmpty(sent.Grant);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(host.Services.GetRequiredService<ControlOptions>().Keys), host.Time);
        Assert.True(verifier.TryRead(sent.Grant, out ReadGrant? grant));
        Assert.Equal(ReadGrant.Replay, grant.Kind);
        Assert.Equal("gate", grant.CameraId);
        (DateTimeOffset grantFrom, DateTimeOffset grantTo) = ReplayPlan.GrantWindow(from, to, TimeSpan.FromSeconds(5));
        Assert.True(grant.Covers("gate", ReadGrant.Sub, grantFrom, grantTo));
        Assert.True(grant.Covers("gate", ReadGrant.Main, grantFrom, grantTo));
        Assert.False(grant.Covers("gate", ReadGrant.Sub, grantFrom.AddMinutes(-1), grantFrom));
        Assert.False(grant.Covers("yard", ReadGrant.Sub, grantFrom, grantTo));
        Assert.Equal(host.Time.GetUtcNow() + ReplayPlan.GrantLifetime(from, to, TimeSpan.FromSeconds(5)), grant.Expires);

        // Cancelling writes nothing more: the grant's line is the replay's one audit line.
        await CancelAsync(host, sent.ReplayId);
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.True(audit.Count(entry => entry.Action == AuditActions.ReadGrantIssued) == 1, string.Join(", ", audit.Select(entry => entry.Action)));
        StoredAudit line = audit.Single(entry => entry.Action == AuditActions.ReadGrantIssued);
        Assert.Contains(ReadGrants.ReplayPurpose, line.Description, StringComparison.Ordinal);
        Assert.Equal("gate", line.CameraId);
        Assert.Contains("minutes", line.Description, StringComparison.Ordinal);
        Assert.DoesNotContain(audit, entry => entry.Action.Contains("replay", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_replay_is_refused_busy_naming_who_replays()
    {
        await using ControlHostFixture host = await StartAsync();
        (await StartReplayAsync(host, Span(host))).Dispose();

        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        await ScopedUser.Admin("zoe").SignInAsync(host, other);
        using HttpResponseMessage busy = await other.PostAsJsonAsync("api/v1/devices/yard/replay", Span(host));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        JsonElement problem = await JsonAsync(busy);
        Assert.Equal(Problems.ReplayBusy, problem.GetProperty("type").GetString());
        Assert.Equal(ControlHostFixture.AdminUser, problem.GetProperty("replayingUser").GetString());
        Assert.Single(Ai(host).Replays);
    }

    [Fact]
    public async Task Replay_again_from_the_same_session_replaces_its_own_replay()
    {
        await using ControlHostFixture host = await StartAsync();
        string first = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;

        // "Replay again": the panel's cancel of the first may arrive after the second start.
        string second = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        Assert.NotEqual(first, second);
        Assert.Equal(second, Sessions(host).Current?.Id);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
        using HttpResponseMessage late = await host.Client.DeleteAsync($"api/v1/devices/gate/replay/{first}");
        Assert.Equal(HttpStatusCode.NotFound, late.StatusCode);
        Assert.Equal(second, Sessions(host).Current?.Id);
    }

    [Fact]
    public async Task A_start_still_waiting_for_the_ai_host_is_taken_over_by_the_same_users_next_start()
    {
        // The owner closed the panel while the replay was starting (no replay id yet, so no DELETE), then started again: his own
        // replay, still waiting for its first batch, must give way at once, never answer "<his name> is replaying now".
        await using ControlHostFixture host = await StartAsync();
        int calls = 0;
        Ai(host).RunReplay = (request, cancellation) => Interlocked.Increment(ref calls) == 1 ? Silent(cancellation) : FakeAiHost.Endless(request, cancellation);
        Task<HttpResponseMessage> waiting = StartReplayAsync(host, Span(host));
        await UntilAsync(() => Ai(host).Replays.Count == 1);

        string second = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        Assert.Equal(second, Sessions(host).Current?.Id);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
        using HttpResponseMessage first = await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotEqual(HttpStatusCode.InternalServerError, first.StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(second, Sessions(host).Current?.Id);
    }

    [Fact]
    public async Task The_same_user_from_another_tab_or_after_a_reload_takes_over_his_own_replay()
    {
        await using ControlHostFixture host = await StartAsync();
        string first = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;

        // A new session of the same user (a reload that signed in again, another browser).
        HttpClient again = host.NewBrowser(IPAddress.Parse("192.0.2.73"));
        using (HttpResponseMessage signIn = await again.PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }))
        {
            signIn.EnsureSuccessStatusCode();
        }

        using HttpResponseMessage started = await again.PostAsJsonAsync("api/v1/devices/gate/replay", Span(host));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        string second = (await JsonAsync(started)).GetProperty("replayId").GetString()!;
        Assert.NotEqual(first, second);
        Assert.Equal(second, Sessions(host).Current?.Id);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
    }

    [Fact]
    public async Task A_progress_batch_starts_the_replay_and_reaches_the_socket()
    {
        // The AI host says it waits (its own model loading, the detector busy with live cameras) before any footage: the replay has
        // started, and the panel says what it waits for rather than failing after a minute.
        await using ControlHostFixture host = await StartAsync();
        Ai(host).RunReplay = (request, cancellation) => Progressing(request, cancellation);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);

        JsonElement loading = await NextAsync(socket);
        Assert.Equal("loading_model", loading.GetProperty("progress").GetProperty("phase").GetString());
        Assert.Equal("blob-b", loading.GetProperty("progress").GetProperty("model").GetString());
        Assert.False(loading.TryGetProperty("start", out _));
        JsonElement waiting = await NextAsync(socket);
        Assert.Equal("waiting_detector", waiting.GetProperty("progress").GetProperty("phase").GetString());
        JsonElement first = await NextAsync(socket);
        Assert.False(first.TryGetProperty("progress", out _));
        Assert.Equal(Model, first.GetProperty("start").GetProperty("model").GetString());
    }

    [Fact]
    public async Task A_replay_whose_ai_host_goes_silent_before_its_first_footage_ends_as_not_started()
    {
        // Review of PR 449: a progress word starts the replay, so a hung AI host would show "Loading model" until the grant lapsed.
        // Silent for ProgressMissed beats before any footage, the replay ends failed, not_started, and frees Bullseye.
        await using ControlHostFixture host = await StartAsync();
        Ai(host).RunReplay = (_, cancellation) => OneWordThenSilence(cancellation);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        Assert.Equal("loading_model", (await NextAsync(socket)).GetProperty("progress").GetProperty("phase").GetString());

        // Under the silence, it holds on.
        host.Time.Advance(ReplayLimits.ProgressSilence - TimeSpan.FromSeconds(1));
        await Task.Delay(100);
        Assert.Equal(replayId, Sessions(host).Current?.Id);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (Sessions(host).Current is not null)
        {
            host.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, timeout.Token);
        }

        JsonElement end = (await NextAsync(socket)).GetProperty("end");
        Assert.Equal(("failed", ReplayEndReasons.NotStarted), (end.GetProperty("state").GetString(), end.GetProperty("reason").GetString()));
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
    }

    [Fact]
    public async Task An_ai_host_that_says_nothing_at_all_is_given_up_after_the_silence_not_a_minute()
    {
        // Re-review of PR 449: the AI host says a word as soon as it takes a replay, so the silence limit holds from the start;
        // StartWithin stays the ceiling.
        await using ControlHostFixture host = await StartAsync();
        Ai(host).RunReplay = (_, cancellation) => Silent(cancellation);
        Task<HttpResponseMessage> starting = StartReplayAsync(host, Span(host));
        await UntilAsync(() => Ai(host).Replays.Count == 1);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        TimeSpan advanced = TimeSpan.Zero;
        while (!starting.IsCompleted)
        {
            host.Time.Advance(TimeSpan.FromSeconds(1));
            advanced += TimeSpan.FromSeconds(1);
            await Task.Delay(20, timeout.Token);
        }

        using HttpResponseMessage response = await starting;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.InRange(advanced, ReplayLimits.ProgressSilence, ReplayLimits.ProgressSilence + TimeSpan.FromSeconds(3));
        Assert.Null(Sessions(host).Current);
    }

    [Fact]
    public async Task Repeated_words_keep_a_waiting_replay_alive_past_the_silence()
    {
        await using ControlHostFixture host = await StartAsync();
        var beat = new SemaphoreSlim(0);
        Ai(host).RunReplay = (_, cancellation) => WordsOnBeat(beat, cancellation);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        for (int i = 0; i < 2 * ReplayLimits.ProgressMissed; i++)
        {
            Assert.Equal("waiting_detector", (await NextAsync(socket)).GetProperty("progress").GetProperty("phase").GetString());
            host.Time.Advance(ReplayLimits.ProgressEvery);
            beat.Release();
        }

        Assert.Equal("waiting_detector", (await NextAsync(socket)).GetProperty("progress").GetProperty("phase").GetString());

        Assert.Equal(replayId, Sessions(host).Current?.Id);
    }

    [Fact]
    public async Task The_live_impact_setting_reaches_the_ai_host_as_the_replays_share()
    {
        await using ControlHostFixture host = await StartAsync();
        (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString();
        Assert.Equal(10, Assert.Single(Ai(host).Replays).LiveImpactPercent);
    }

    [Fact]
    public async Task Closing_the_panel_frees_the_box_for_the_next_replay()
    {
        await using ControlHostFixture host = await StartAsync();
        string first = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;

        // Only that camera's replay is cancelled by its route.
        using (HttpResponseMessage wrongCamera = await host.Client.DeleteAsync($"api/v1/devices/yard/replay/{first}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, wrongCamera.StatusCode);
        }

        await CancelAsync(host, first);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
        Assert.Null(Sessions(host).Current);

        string second = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        Assert.NotEqual(first, second);
        using HttpResponseMessage again = await host.Client.DeleteAsync($"api/v1/devices/gate/replay/{first}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task The_bound_socket_closing_cancels_the_replay()
    {
        await using ControlHostFixture host = await StartAsync();
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        Assert.Equal("replayTrace", (await NextAsync(socket)).GetProperty("type").GetString());

        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None);
        await UntilAsync(() => Sessions(host).Current is null);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
        Assert.Equal(HttpStatusCode.Created, (await StartReplayAsync(host, Span(host))).StatusCode);
    }

    [Fact]
    public async Task A_cancel_sends_its_own_cancelled_end_on_the_socket()
    {
        await using ControlHostFixture host = await StartAsync();
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        Assert.True((await NextAsync(socket)).TryGetProperty("start", out _));

        await CancelAsync(host, replayId);
        JsonElement end = await NextAsync(socket);
        Assert.Equal(replayId, end.GetProperty("replayId").GetString());
        Assert.Equal("cancelled", end.GetProperty("end").GetProperty("state").GetString());
        Assert.Equal(string.Empty, end.GetProperty("end").GetProperty("reason").GetString());
        Assert.Equal(0, end.GetProperty("end").GetProperty("fragmentsSkipped").GetInt32());
        Assert.False(end.TryGetProperty("start", out _));
    }

    [Fact]
    public async Task An_unbound_replay_is_dropped_after_ten_seconds()
    {
        await using ControlHostFixture host = await StartAsync();
        (await StartReplayAsync(host, Span(host))).Dispose();
        host.Time.Advance(ReplaySessions.BindWithin - TimeSpan.FromSeconds(1));
        Assert.NotNull(Sessions(host).Current);

        host.Time.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => Sessions(host).Current is null);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
    }

    [Fact]
    public async Task Only_the_starting_session_can_bind()
    {
        await using ControlHostFixture host = await StartAsync();
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;

        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.72"), out CookieContainer jar);
        await ScopedUser.Admin("zoe").SignInAsync(host, other);
        await Assert.ThrowsAnyAsync<Exception>(() => ReplaySocketAsync(host, replayId, jar));
        await Assert.ThrowsAnyAsync<Exception>(() => ReplaySocketAsync(host, "no-such-replay"));

        using WebSocket mine = await ReplaySocketAsync(host, replayId);
        Assert.Equal(replayId, (await NextAsync(mine)).GetProperty("replayId").GetString());

        // Once: a second socket of the same session is refused, and the first keeps the replay.
        await Assert.ThrowsAnyAsync<Exception>(() => ReplaySocketAsync(host, replayId));
        Assert.NotNull(Sessions(host).Current);
    }

    [Fact]
    public async Task A_bound_socket_carries_only_replay_messages_in_the_webs_field_names()
    {
        await using ControlHostFixture host = await StartAsync();
        var batches = System.Threading.Channels.Channel.CreateUnbounded<ReplayBatch>();
        Ai(host).RunReplay = (_, cancellation) => batches.Reader.ReadAllAsync(cancellation);
        DateTimeOffset from = host.Time.GetUtcNow().AddHours(-1);
        long at = from.ToUnixTimeMilliseconds();
        batches.Writer.TryWrite(new ReplayBatch { Start = new ReplayStart { Stream = "sub", Width = 640, Height = 360, Model = Model, ModelVersion = "8" } });
        string replayId = (await StartedAsync(host, new { from, to = from.AddSeconds(30) })).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);

        JsonElement start = await NextAsync(socket);
        Assert.Equal("8", start.GetProperty("start").GetProperty("modelVersion").GetString());
        Assert.Equal(0, start.GetProperty("records").GetArrayLength());
        Assert.False(start.TryGetProperty("end", out _));

        // An event opening meanwhile is not this socket's.
        host.Events.Insert(new BoxEvent("ev-1", CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", EventSeverity.Info, host.Time.GetUtcNow(), null, "Motion", new Dictionary<string, string>()));
        var batch = new ReplayBatch { ReachedUnixMs = at + 1000 };
        batch.Records.Add(new TraceRecord { AtUnixMs = at, Stage = "motion", Code = "active", Value = 0.25f, Line = 0.1f, Cells = Google.Protobuf.ByteString.CopyFrom(new byte[18]) });
        batch.Records.Add(new TraceRecord { AtUnixMs = at, Stage = "track", Code = "confirmed", Track = 1 });
        var detected = new TraceRecord { AtUnixMs = at + 200, Stage = "detector", Code = "detected", Value = 0.5f, ZoneId = string.Empty };
        detected.Boxes.Add(new TraceBox { X1 = 0.1f, Y1 = 0.2f, X2 = 0.3f, Y2 = 0.4f, Score = 0.5f, Label = "person", Code = "matched_high", Track = 1 });
        batch.Records.Add(detected);
        batches.Writer.TryWrite(batch);
        batches.Writer.TryWrite(new ReplayBatch { ReachedUnixMs = at + 30_000, End = new ReplayEnd { State = "done", Reason = "gone", FragmentsSkipped = 2 } });

        JsonElement records = await NextAsync(socket);
        Assert.Equal("replayTrace", records.GetProperty("type").GetString());
        Assert.Equal(at + 1000, records.GetProperty("reachedMs").GetInt64());
        JsonElement motion = records.GetProperty("records")[0];
        Assert.Equal(at, motion.GetProperty("atMs").GetInt64());
        Assert.Equal(Convert.ToBase64String(new byte[18]), motion.GetProperty("cells").GetString());
        Assert.Equal(0.25, motion.GetProperty("value").GetDouble(), 3);
        Assert.Equal(string.Empty, motion.GetProperty("zoneId").GetString());
        Assert.Equal(0, motion.GetProperty("track").GetInt64());
        Assert.False(motion.GetProperty("weak").GetBoolean());
        Assert.Equal("none", records.GetProperty("records")[1].GetProperty("hold").GetString());
        JsonElement box = records.GetProperty("records")[2].GetProperty("boxes")[0];
        Assert.Equal("person", box.GetProperty("label").GetString());
        Assert.Equal(1, box.GetProperty("track").GetInt64());

        JsonElement end = await NextAsync(socket);
        Assert.Equal("done", end.GetProperty("end").GetProperty("state").GetString());
        Assert.Equal("gone", end.GetProperty("end").GetProperty("reason").GetString());
        Assert.Equal(2, end.GetProperty("end").GetProperty("fragmentsSkipped").GetInt32());

        // The end closes the socket and frees the box.
        WebSocketReceiveResult closed = await socket.ReceiveAsync(new byte[256], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(WebSocketMessageType.Close, closed.MessageType);
        await UntilAsync(() => Sessions(host).Current is null);
    }

    [Fact]
    public async Task A_slow_replay_socket_waits_and_is_not_closed()
    {
        await using ControlHostFixture host = await StartAsync();
        int sent = 0;
        int count = (ReplaySessions.QueueLength * 4) + 1;
        Ai(host).RunReplay = (request, cancellation) => Many(request, count, () => Interlocked.Increment(ref sent), cancellation);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;

        // Nothing reads yet: the AI host's stream backs up behind the full queue; nothing is dropped and nothing is closed.
        await UntilAsync(() => Volatile.Read(ref sent) >= ReplaySessions.QueueLength);
        await Task.Delay(200);
        Assert.InRange(Volatile.Read(ref sent), ReplaySessions.QueueLength, ReplaySessions.QueueLength + 2);
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        for (int i = 0; i < count; i++)
        {
            JsonElement message = await NextAsync(socket);
            Assert.Equal(i, message.GetProperty("records")[0].GetProperty("track").GetInt64());
        }

        Assert.Equal("done", (await NextAsync(socket)).GetProperty("end").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Nothing_from_a_replay_is_written_to_the_event_log()
    {
        await using ControlHostFixture host = await StartAsync();
        (long events, long objects) before = Counts(host);
        Ai(host).RunReplay = (request, cancellation) => TracksAndMotion(request, cancellation);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        while (!(await NextAsync(socket)).TryGetProperty("end", out _))
        {
        }

        await UntilAsync(() => Sessions(host).Current is null);
        Assert.Equal(before, Counts(host));
    }

    [Fact]
    public async Task Stored_camera_events_become_wakes_on_the_clock_of_the_stream_read()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionWake = [DetectorWake.CameraEvents] });
        DateTimeOffset from = host.Time.GetUtcNow().AddHours(-1);
        DateTimeOffset seen = from.AddSeconds(2);
        host.Events.Insert(new BoxEvent(EventIds.Prefix(seen) + "0000000000000001", CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", EventSeverity.Info, seen, seen.AddSeconds(3), "Motion", new Dictionary<string, string>()));

        // Begun before the span, by less than events.max_duration, and still open in it.
        DateTimeOffset early = from.AddMinutes(-2);
        host.Events.Insert(new BoxEvent(EventIds.Prefix(early) + "0000000000000000", CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", EventSeverity.Info, early, from.AddSeconds(1), "Motion", new Dictionary<string, string>()));

        JsonElement onSub = await StartedAsync(host, new { from, to = from.AddSeconds(30) });
        ReplayRequest sub = Ai(host).Replays[^1];
        Assert.Contains(sub.Wakes, wake => wake.AtUnixMs == seen.ToUnixTimeMilliseconds() && wake.UntilUnixMs == seen.AddSeconds(10).ToUnixTimeMilliseconds());
        Assert.Contains(sub.Wakes, wake => wake.AtUnixMs < from.ToUnixTimeMilliseconds() && wake.UntilUnixMs > from.AddSeconds(-5).ToUnixTimeMilliseconds());
        await CancelAsync(host, onSub.GetProperty("replayId").GetString()!);

        // Only main was recorded: the wakes move by the measured offset onto main's clock (main = sub + offset).
        new StreamOffsetStore(host.Services.GetRequiredService<ControlDatabase>()).Put(new StreamOffsetRecord("gate", TimeSpan.FromMilliseconds(300), host.Time.GetUtcNow(), null));
        host.Media.Coverage = request => Coverage(request, sub: false, main: true);
        await UntilAsync(() => Sessions(host).Current is null);
        JsonElement onMain = await StartedAsync(host, new { from, to = from.AddSeconds(30) });
        Assert.Equal("main_scaled", onMain.GetProperty("stream").GetString());
        Assert.Equal(300, onMain.GetProperty("offsetMs").GetInt64());
        ReplayRequest main = Ai(host).Replays[^1];
        Assert.Equal("main_scaled", main.Stream);
        Assert.Contains(main.Wakes, wake => wake.AtUnixMs == seen.AddMilliseconds(300).ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task The_start_message_carries_stream_offset_and_notes()
    {
        await using ControlHostFixture host = await StartAsync();
        JsonElement started = await StartedAsync(host, Span(host));
        Assert.Equal("sub", started.GetProperty("stream").GetString());
        Assert.Equal(JsonValueKind.Null, started.GetProperty("offsetMs").ValueKind);
        string[] notes = [.. started.GetProperty("notes").EnumerateArray().Select(note => note.GetString()!)];
        Assert.Equal(["detection_off", "offset_unmeasured"], notes);
        Assert.Equal(Ai(host).Replays[^1].Stream, started.GetProperty("stream").GetString());
        Assert.Equal(Model, Ai(host).Replays[^1].Model);
        await CancelAsync(host, started.GetProperty("replayId").GetString()!);

        // Main at full size, asked for: its own note; asked with no main footage, refused in words, never another stream.
        await UntilAsync(() => Sessions(host).Current is null);
        JsonElement full = await StartedAsync(host, new { from = host.Time.GetUtcNow().AddHours(-1), to = host.Time.GetUtcNow().AddHours(-1).AddSeconds(10), stream = "main_full" });
        Assert.Equal("main_full", full.GetProperty("stream").GetString());
        Assert.Contains("main_full_not_live", full.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));
        await CancelAsync(host, full.GetProperty("replayId").GetString()!);
        await UntilAsync(() => Sessions(host).Current is null);

        host.Media.Coverage = request => Coverage(request, sub: true, main: false);
        JsonElement none = await RefusedAsync(host, new { from = host.Time.GetUtcNow().AddHours(-1), to = host.Time.GetUtcNow().AddHours(-1).AddSeconds(10), stream = "main_full" }, HttpStatusCode.NotFound);
        Assert.Equal("none", none.GetProperty("reason").GetString());
        host.Media.Coverage = request => Coverage(request, sub: false, main: false);
        JsonElement nothing = await RefusedAsync(host, Span(host), HttpStatusCode.NotFound);
        Assert.False(nothing.TryGetProperty("reason", out _));
        Assert.Null(Sessions(host).Current);
    }

    [Fact]
    public async Task A_replay_on_a_box_with_detection_off_starts_the_ai_host()
    {
        await using ControlHostFixture host = await StartAsync();
        FakeAiHost ai = Ai(host);
        AnalysisSupervisorMarker marker = host.Services.GetRequiredService<AnalysisSupervisorMarker>();
        ai.Status = null;
        Assert.False(marker.IsWanted);

        Task<HttpResponseMessage> starting = host.Client.PostAsJsonAsync("api/v1/devices/gate/replay", Span(host));
        await UntilAsync(() => marker.IsReplaying);
        Assert.True(marker.IsWanted);

        // The pusher gives the AI host the box's configuration, so it has a model in force; then it answers.
        AnalysisConfiguration pushed = await ai.NextAsync(configuration => configuration.Model.Length > 0);
        Assert.DoesNotContain(pushed.Cameras, camera => camera.Detector);
        ai.Status = new AiStatusReply { Model = Model, ModelLoaded = true };
        host.Time.Advance(TimeSpan.FromSeconds(1));
        using HttpResponseMessage started = await starting.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);

        await CancelAsync(host, Ai(host).Replays[^1].ReplayId);
        Assert.False(marker.IsReplaying);
        await UntilAsync(() => !marker.IsWanted);

        // An AI host that does not start within a minute: 503, and the box is free.
        ai.Status = null;
        Task<HttpResponseMessage> waiting = host.Client.PostAsJsonAsync("api/v1/devices/gate/replay", Span(host));
        await UntilAsync(() => marker.IsReplaying);
        for (int second = 0; second <= 61 && !waiting.IsCompleted; second++)
        {
            await host.Time.UntilAsync(time => time.ActiveTimers > 0 || waiting.IsCompleted);
            host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        using HttpResponseMessage down = await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Equal(Problems.AiUnavailable, (await JsonAsync(down)).GetProperty("type").GetString());
        Assert.Null(Sessions(host).Current);
        Assert.False(marker.IsReplaying);
    }

    [Fact]
    public async Task A_chosen_installed_detector_reaches_the_ai_host_for_the_replay_alone_and_live_keeps_its_model()
    {
        await using ControlHostFixture host = await StartAsync(WithTestCatalogue);
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        StoredSettings before = settings.Snapshot();

        JsonElement started = await StartedAsync(host, new { from = host.Time.GetUtcNow().AddHours(-1), to = host.Time.GetUtcNow().AddHours(-1).AddSeconds(20), model = "base" });

        ReplayRequest sent = Ai(host).Replays[^1];
        Assert.Equal("base", sent.ReplayModel);
        Assert.Equal(Model, sent.Model);
        Assert.Equal("base", started.GetProperty("model").GetString());
        Assert.Equal(Model, started.GetProperty("liveModel").GetString());
        Assert.Contains("model_tried", started.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));

        // Nothing saved: detection.model and its revision are as they were.
        StoredSettings after = settings.Snapshot();
        Assert.Equal(before.Global, after.Global);
        Assert.Equal(before.RevisionOf(null), after.RevisionOf(null));
    }

    [Fact]
    public async Task Without_a_model_the_replay_runs_on_the_live_one_and_says_so()
    {
        await using ControlHostFixture host = await StartAsync();
        JsonElement started = await StartedAsync(host, Span(host));

        Assert.Equal(string.Empty, Ai(host).Replays[^1].ReplayModel);
        Assert.Equal(Model, started.GetProperty("model").GetString());
        Assert.Equal(Model, started.GetProperty("liveModel").GetString());
        Assert.DoesNotContain("model_tried", started.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));
    }

    [Fact]
    public async Task A_model_not_installed_or_not_a_detector_is_refused_in_words_before_anything_starts()
    {
        await using ControlHostFixture host = await StartAsync(WithTestCatalogue);
        foreach ((string model, string words) in ((string, string)[])[("beta", "not installed"), ("no-such-model", "not installed"), ("plate-finder", "not a detector"), ("bad name!", "name")])
        {
            JsonElement problem = await RefusedAsync(host, new { from = host.Time.GetUtcNow().AddHours(-1), to = host.Time.GetUtcNow().AddHours(-1).AddSeconds(20), model }, HttpStatusCode.UnprocessableEntity);
            JsonElement error = problem.GetProperty("errors")[0];
            Assert.Equal("model", error.GetProperty("path").GetString());
            Assert.Contains(words, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        Assert.Empty(Ai(host).Replays);
        Assert.Null(Sessions(host).Current);
    }

    private static void WithTestCatalogue(IServiceCollection services)
    {
        services.RemoveAll<Bullseye.Control.Host.Library.ModelLibrary>();
        services.AddSingleton(provider => new Bullseye.Control.Host.Library.ModelLibrary(
            Path.Combine(provider.GetRequiredService<ControlOptions>().DataDirectory, "models"),
            new Bullseye.Control.Host.Library.ModelCatalogue(ModelLibraryTests.Catalogue())));
    }

    [Fact]
    public async Task Tried_values_reach_the_ai_host_and_nothing_is_saved()
    {
        await using ControlHostFixture host = await StartAsync();
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", new SettingsLayer { DetectionMinScore = 0.5, MotionLookbackSeconds = 2 });
        StoredSettings before = settings.Snapshot();

        JsonElement started = await StartedAsync(host, new
        {
            from = host.Time.GetUtcNow().AddHours(-1),
            to = host.Time.GetUtcNow().AddHours(-1).AddSeconds(20),
            values = new { minScore = 0.7, minBoxHeight = 4.0, motionSensitivity = 80, rateFps = 3, labels = Car, keepWeak = true },
        });

        CameraAnalysis camera = Ai(host).Replays[^1].Camera;
        Assert.Equal(0.7, camera.MinScore, 6);
        Assert.Equal(4.0, camera.MinBoxHeight, 6);
        Assert.Equal(80, camera.MotionSensitivity);
        Assert.Equal(3, camera.RateFps);
        Assert.Equal("vehicle", Assert.Single(camera.Labels));
        Assert.True(camera.WeakFloor > 0);
        Assert.True(camera.Detector);

        // A per-camera field live gets reaches the replay through the same wire mapping (PR 222's motion look-back).
        Assert.Equal(2, camera.MotionLookbackSeconds, 6);
        JsonElement used = started.GetProperty("settings");
        Assert.Equal(0.7, used.GetProperty("minScore").GetDouble(), 6);
        Assert.True(used.GetProperty("keepWeak").GetBoolean());
        Assert.Contains("values_tried", started.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));

        // The values were copies: the stored layers, their revisions and what live analysis is pushed are as they were.
        StoredSettings after = settings.Snapshot();
        Assert.Equal(before.Global, after.Global);
        Assert.Equal(before.Cameras["gate"], after.Cameras["gate"]);
        Assert.Equal(before.RevisionOf(null), after.RevisionOf(null));
        Assert.Equal(before.RevisionOf("gate"), after.RevisionOf("gate"));
        Assert.Equal(0.5, after.Resolve("gate").Settings.DetectionMinScore, 6);
    }

    [Fact]
    public async Task A_request_the_ai_host_refuses_is_a_422_and_an_ai_host_away_a_503()
    {
        await using ControlHostFixture host = await StartAsync();
        Ai(host).RunReplay = (_, _) => Throwing(new ReplayRefusedException("The replay's camera settings do not parse."));
        JsonElement refused = await RefusedAsync(host, Span(host), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(Problems.Validation, refused.GetProperty("type").GetString());
        Assert.Null(Sessions(host).Current);

        Ai(host).RunReplay = (_, _) => Throwing(new AiHostUnavailableException());
        JsonElement away = await RefusedAsync(host, Span(host), HttpStatusCode.ServiceUnavailable);
        Assert.Equal(Problems.AiUnavailable, away.GetProperty("type").GetString());
        Assert.Null(Sessions(host).Current);
        Assert.False(host.Services.GetRequiredService<AnalysisSupervisorMarker>().IsReplaying);

        // The AI host's own "another replay runs" is the same 409 the box answers.
        Ai(host).RunReplay = (_, _) => Batches(new ReplayBatch { End = new ReplayEnd { State = "failed", Reason = "busy" } });
        JsonElement busy = await RefusedAsync(host, Span(host), HttpStatusCode.Conflict);
        Assert.Equal(Problems.ReplayBusy, busy.GetProperty("type").GetString());
        Assert.Null(Sessions(host).Current);
    }

    [Fact]
    public async Task A_span_picked_on_main_while_sub_is_read_lands_shifted_by_the_offset()
    {
        await using ControlHostFixture host = await StartAsync();
        new StreamOffsetStore(host.Services.GetRequiredService<ControlDatabase>()).Put(new StreamOffsetRecord("gate", TimeSpan.FromMilliseconds(300), host.Time.GetUtcNow(), null));
        DateTimeOffset from = host.Time.GetUtcNow().AddHours(-1);

        JsonElement started = await StartedAsync(host, new { from, to = from.AddSeconds(30), playerStream = "main" });
        Assert.Equal("sub", started.GetProperty("stream").GetString());
        ReplayRequest sent = Ai(host).Replays[^1];
        Assert.Equal(from.AddMilliseconds(-300).ToUnixTimeMilliseconds(), sent.FromUnixMs);
        Assert.Equal(from.AddSeconds(30).AddMilliseconds(-300).ToUnixTimeMilliseconds(), sent.ToUnixMs);
        Assert.Equal(from.AddMilliseconds(-300).AddSeconds(-5).ToUnixTimeMilliseconds(), sent.PrerollFromUnixMs);
        await CancelAsync(host, sent.ReplayId);

        // Picked on the stream read: nothing moves.
        await StartedAsync(host, new { from, to = from.AddSeconds(30), playerStream = "sub" });
        Assert.Equal(from.ToUnixTimeMilliseconds(), Ai(host).Replays[^1].FromUnixMs);
        await CancelAsync(host, Ai(host).Replays[^1].ReplayId);

        // A player stream that is neither, and a field the route does not know, are refused.
        Assert.Equal(Problems.Validation, (await RefusedAsync(host, new { from, to = from.AddSeconds(30), playerStream = "main_full" }, HttpStatusCode.UnprocessableEntity)).GetProperty("type").GetString());
        Assert.Equal(Problems.Validation, (await RefusedAsync(host, new { from, to = from.AddSeconds(30), speed = 2 }, HttpStatusCode.UnprocessableEntity)).GetProperty("type").GetString());
        Assert.Equal(Problems.Validation, (await RefusedAsync(host, new { from, to = from.AddSeconds(30), values = new { minScor = 0.5 } }, HttpStatusCode.UnprocessableEntity)).GetProperty("type").GetString());
        Assert.Equal(2, Ai(host).Replays.Count);
    }

    [Fact]
    public async Task A_replay_is_cancelled_when_its_grant_lapses_whatever_its_reader_does()
    {
        await using ControlHostFixture host = await StartAsync();
        DateTimeOffset from = host.Time.GetUtcNow().AddHours(-1);
        string replayId = (await StartedAsync(host, new { from, to = from.AddSeconds(30) })).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        Assert.True((await NextAsync(socket)).TryGetProperty("start", out _));

        // The socket stays bound and nothing more comes from the AI host: the grant's lifetime ends it and frees the box.
        TimeSpan lifetime = ReplayPlan.GrantLifetime(from, from.AddSeconds(30), TimeSpan.FromSeconds(5));
        host.Time.Advance(lifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(Sessions(host).Current);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("cancelled", (await NextAsync(socket)).GetProperty("end").GetProperty("state").GetString());
        await UntilAsync(() => Sessions(host).Current is null);
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);
    }

    [Fact]
    public async Task A_reader_that_stops_reading_is_let_go_after_the_send_limit()
    {
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(DateTimeOffset.UnixEpoch);
        using var stalled = new StalledSocket();
        using var ended = new CancellationTokenSource();
        Task sending = Bullseye.Control.Host.Api.EventsApi.SendWithinAsync(stalled, [1, 2, 3], time, CancellationToken.None, ended.Token);
        await time.UntilAsync(clock => clock.ActiveTimers > 0);
        time.Advance(Bullseye.Control.Host.Api.EventsApi.ReplaySendWithin - TimeSpan.FromSeconds(1));
        Assert.False(sending.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => sending.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(stalled.Aborted);
    }

    [Fact]
    public async Task A_natural_end_then_a_new_start_leaves_the_ai_host_held_for_the_new_replay()
    {
        await using ControlHostFixture host = await StartAsync();
        AnalysisSupervisorMarker marker = host.Services.GetRequiredService<AnalysisSupervisorMarker>();
        Ai(host).RunReplay = (request, _) => Batches(
            new ReplayBatch { Start = new ReplayStart { Stream = request.Stream }, ReachedUnixMs = request.FromUnixMs },
            new ReplayBatch { ReachedUnixMs = request.ToUnixMs, End = new ReplayEnd { State = "done" } });
        (await StartReplayAsync(host, Span(host))).Dispose();
        await UntilAsync(() => Sessions(host).Current is null);
        Assert.False(marker.IsReplaying);

        Ai(host).RunReplay = null;
        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.73"));
        await ScopedUser.Admin("zoe").SignInAsync(host, other);
        using HttpResponseMessage started = await other.PostAsJsonAsync("api/v1/devices/gate/replay", Span(host));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        Assert.True(marker.IsReplaying);
        Assert.True(marker.IsWanted);
    }

    [Fact]
    public async Task Replacing_its_own_replay_never_lets_the_ai_host_go()
    {
        await using ControlHostFixture host = await StartAsync();
        AnalysisSupervisorMarker marker = host.Services.GetRequiredService<AnalysisSupervisorMarker>();
        string first = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        marker.ReplayChanged += () => seen.Enqueue(marker.IsReplaying);

        string second = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        await UntilAsync(() => Ai(host).ReplaysCancelled == 1);

        // The first replay's own end comes after the second took the box: it changes nothing.
        Assert.NotEqual(first, second);
        Assert.DoesNotContain(false, seen);
        Assert.True(marker.IsReplaying);
        Assert.True(marker.IsWanted);
    }

    [Fact]
    public async Task Only_the_callers_own_replay_is_cancelled_and_each_replay_ends_once()
    {
        await using ControlHostFixture host = await StartAsync();
        var batches = System.Threading.Channels.Channel.CreateUnbounded<ReplayBatch>();
        Ai(host).RunReplay = (_, cancellation) => batches.Reader.ReadAllAsync(cancellation);
        batches.Writer.TryWrite(new ReplayBatch { Start = new ReplayStart { Stream = "sub" } });
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;

        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.74"));
        await ScopedUser.Admin("zoe").SignInAsync(host, other);
        using (HttpResponseMessage notTheirs = await other.DeleteAsync($"api/v1/devices/gate/replay/{replayId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, notTheirs.StatusCode);
        }

        Assert.Equal(replayId, Sessions(host).Current?.Id);

        // The AI host's end and the user's cancel meet: whichever came first is the one end the socket carries.
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        batches.Writer.TryWrite(new ReplayBatch { End = new ReplayEnd { State = "done" } });
        using (HttpResponseMessage cancelled = await host.Client.DeleteAsync($"api/v1/devices/gate/replay/{replayId}"))
        {
            Assert.True(cancelled.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound);
        }

        int ends = 0;
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            if (received.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            ends += JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count)).RootElement.TryGetProperty("end", out _) ? 1 : 0;
        }

        Assert.Equal(1, ends);
    }

    [Fact]
    public async Task A_cancel_that_meets_an_end_still_waiting_for_room_in_the_queue_leaves_the_replay_one_end()
    {
        await using ControlHostFixture host = await StartAsync();
        var queueFull = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendTheEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Ai(host).RunReplay = (request, _) => FullQueueThenEnd(request, queueFull, sendTheEnd.Task);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        await queueFull.Task.WaitAsync(TimeSpan.FromSeconds(30));
        ReplaySessions.Replay replay = Sessions(host).Current!;

        // No socket reads the queue: the AI host's end comes when there is no room for it, and then the user cancels.
        sendTheEnd.SetResult();
        await Task.Delay(200);
        Assert.True(Sessions(host).Cancel(replayId, "gate"));

        int ends = 0;
        while (replay.Messages.TryRead(out byte[]? message))
        {
            ends += IsEnd(message);
        }

        ends += replay.Final is { } last ? IsEnd(last) : 0;
        Assert.Equal(1, ends);

        static int IsEnd(byte[] message) => JsonDocument.Parse(message).RootElement.TryGetProperty("end", out _) ? 1 : 0;
    }

    [Fact]
    public async Task A_forwarding_that_breaks_still_ends_the_replay_failed()
    {
        await using ControlHostFixture host = await StartAsync();
        Ai(host).RunReplay = (request, _) => BreakAfterStart(request);
        string replayId = (await StartedAsync(host, Span(host))).GetProperty("replayId").GetString()!;
        using WebSocket socket = await ReplaySocketAsync(host, replayId);
        Assert.True((await NextAsync(socket)).TryGetProperty("start", out _));
        JsonElement end = (await NextAsync(socket)).GetProperty("end");
        Assert.Equal("failed", end.GetProperty("state").GetString());
        Assert.Equal("pipeline", end.GetProperty("reason").GetString());
        await UntilAsync(() => Sessions(host).Current is null);
    }

    [Fact]
    public async Task The_admin_refusal_is_audited_on_the_camera_and_a_replay_that_did_not_start_says_so()
    {
        await using ControlHostFixture host = await StartAsync(services => services.AddHostedService<Bullseye.Control.Host.Events.LogServices>());
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.75"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, viewer);
        using (HttpResponseMessage refused = await viewer.PostAsJsonAsync("api/v1/devices/gate/replay", Span(host)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        Ai(host).RunReplay = (_, _) => Throwing(new ReplayRefusedException("No camera."));
        await RefusedAsync(host, Span(host), HttpStatusCode.UnprocessableEntity);

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit refusal = Assert.Single(audit, entry => entry.Action == AuditActions.AccessRefused && entry.ActorName == "vic");
        Assert.Equal("gate", refusal.CameraId);
        StoredAudit grant = Assert.Single(audit, entry => entry.Action == AuditActions.ReadGrantIssued);
        Assert.Contains("did not start", grant.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_admin_whose_stored_view_leaves_a_camera_out_still_replays_it_as_access_decides()
    {
        // Admins see every camera (AccessControl: an admin's view scope is all); the stored scope does not narrow it.
        await using ControlHostFixture host = await StartAsync();
        HttpClient admin = host.NewBrowser(IPAddress.Parse("192.0.2.76"));
        var scoped = new ScopedUser("ada", Bullseye.Control.Domain.Access.Role.Admin, Bullseye.Control.Domain.Access.Permissions.All,
            Bullseye.Control.Domain.Access.CameraScope.NoneExcept("gate"), Bullseye.Control.Domain.Access.CameraScope.NoneExcept("gate"));
        await scoped.SignInAsync(host, admin);
        using HttpResponseMessage started = await admin.PostAsJsonAsync("api/v1/devices/yard/replay", Span(host));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
    }

    private static async Task<ControlHostFixture> StartAsync(Action<IServiceCollection>? services = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services);
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        Ai(host).Status = new AiStatusReply { Model = Model, ModelLoaded = true };
        host.Media.Coverage = request => Coverage(request, sub: true, main: true);
        return host;
    }

    private static Wire.CoverageReply Coverage(Wire.CoverageRequest request, bool sub, bool main)
    {
        var reply = new Wire.CoverageReply();
        foreach ((Wire.StreamRole role, bool has) in new[] { (Wire.StreamRole.Sub, sub), (Wire.StreamRole.Main, main) })
        {
            var stream = new Wire.StreamCoverage { Role = role };
            if (has)
            {
                stream.Ranges.Add(new Wire.TimeRange { StartUnixMs = request.FromUnixMs - 60_000, EndUnixMs = request.ToUnixMs + 60_000 });
            }

            reply.Streams.Add(stream);
        }

        return reply;
    }

    private static object Span(ControlHostFixture host) => new { from = host.Time.GetUtcNow().AddHours(-1), to = host.Time.GetUtcNow().AddHours(-1).AddSeconds(30) };

    private static FakeAiHost Ai(ControlHostFixture host) => (FakeAiHost)host.Services.GetRequiredService<IAiHost>();

    private static ReplaySessions Sessions(ControlHostFixture host) => host.Services.GetRequiredService<ReplaySessions>();

    private static Task<HttpResponseMessage> StartReplayAsync(ControlHostFixture host, object body) =>
        host.Client.PostAsJsonAsync("api/v1/devices/gate/replay", body);

    private static async Task<JsonElement> StartedAsync(ControlHostFixture host, object body)
    {
        using HttpResponseMessage response = await StartReplayAsync(host, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> RefusedAsync(ControlHostFixture host, object body, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await StartReplayAsync(host, body);
        Assert.Equal(expected, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task CancelAsync(ControlHostFixture host, string replayId)
    {
        using HttpResponseMessage response = await host.Client.DeleteAsync($"api/v1/devices/gate/replay/{replayId}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<WebSocket> ReplaySocketAsync(ControlHostFixture host, string replayId, CookieContainer? jar = null)
    {
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = (jar ?? host.Cookies).GetCookieHeader(host.BaseAddress);
            request.Headers.Origin = "http://bullseye.test";
        };
        return await client.ConnectAsync(new Uri($"ws://bullseye.test/api/v1/events/stream?replay={replayId}"), CancellationToken.None);
    }

    private static async Task<JsonElement> NextAsync(WebSocket socket)
    {
        byte[] buffer = new byte[64 * 1024];
        WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(WebSocketMessageType.Text, received.MessageType);
        Assert.True(received.EndOfMessage);
        JsonElement message = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count)).RootElement.Clone();
        Assert.Equal("replayTrace", message.GetProperty("type").GetString());
        return message;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static (long Events, long Objects) Counts(ControlHostFixture host)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM events), (SELECT COUNT(*) FROM objects);";
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static async IAsyncEnumerable<ReplayBatch> Many(ReplayRequest request, int count, Action sent, [EnumeratorCancellation] CancellationToken cancellation)
    {
        for (int i = 0; i < count; i++)
        {
            var batch = new ReplayBatch { ReachedUnixMs = request.FromUnixMs + (i * 1000) };
            batch.Records.Add(new TraceRecord { AtUnixMs = request.FromUnixMs + (i * 1000), Stage = "track", Code = "updated", Track = i });
            sent();
            yield return batch;
            cancellation.ThrowIfCancellationRequested();
        }

        await Task.Yield();
        yield return new ReplayBatch { ReachedUnixMs = request.ToUnixMs, End = new ReplayEnd { State = "done" } };
    }

    private static async IAsyncEnumerable<ReplayBatch> TracksAndMotion(ReplayRequest request, [EnumeratorCancellation] CancellationToken cancellation)
    {
        await Task.Yield();
        cancellation.ThrowIfCancellationRequested();
        var batch = new ReplayBatch { Start = new ReplayStart { Stream = request.Stream, Model = request.Model }, ReachedUnixMs = request.FromUnixMs + 1000 };
        batch.Records.Add(new TraceRecord { AtUnixMs = request.FromUnixMs, Stage = "motion", Code = "active", Value = 0.4f });
        batch.Records.Add(new TraceRecord { AtUnixMs = request.FromUnixMs, Stage = "track", Code = "confirmed", Track = 1 });
        batch.Records.Add(new TraceRecord { AtUnixMs = request.FromUnixMs + 500, Stage = "track", Code = "reported", Track = 1 });
        batch.Records.Add(new TraceRecord { AtUnixMs = request.FromUnixMs + 900, Stage = "zone", Code = "entered", Track = 1, ZoneId = "z1" });
        yield return batch;
        yield return new ReplayBatch { ReachedUnixMs = request.ToUnixMs, End = new ReplayEnd { State = "done" } };
    }

    /// <summary>An AI host that has not sent its first batch yet: nothing until the call is cancelled.</summary>
    private static async IAsyncEnumerable<ReplayBatch> Silent([EnumeratorCancellation] CancellationToken cancellation)
    {
        await Task.Delay(Timeout.Infinite, cancellation);
        yield break;
    }

    private static async IAsyncEnumerable<ReplayBatch> OneWordThenSilence([EnumeratorCancellation] CancellationToken cancellation)
    {
        await Task.Yield();
        yield return new ReplayBatch { Progress = new ReplayProgress { Phase = "loading_model", Model = "blob-b" } };
        await Task.Delay(Timeout.Infinite, cancellation);
    }

    private static async IAsyncEnumerable<ReplayBatch> WordsOnBeat(SemaphoreSlim beat, [EnumeratorCancellation] CancellationToken cancellation)
    {
        await Task.Yield();
        while (true)
        {
            yield return new ReplayBatch { Progress = new ReplayProgress { Phase = "waiting_detector" } };
            await beat.WaitAsync(cancellation);
        }
    }

    private static async IAsyncEnumerable<ReplayBatch> Progressing(ReplayRequest request, [EnumeratorCancellation] CancellationToken cancellation)
    {
        await Task.Yield();
        yield return new ReplayBatch { Progress = new ReplayProgress { Phase = "loading_model", Model = "blob-b" } };
        yield return new ReplayBatch { Progress = new ReplayProgress { Phase = "waiting_detector" } };
        yield return new ReplayBatch { Start = new ReplayStart { Stream = request.Stream, Model = request.Model }, ReachedUnixMs = request.FromUnixMs + 1000 };
        await Task.Delay(Timeout.Infinite, cancellation);
    }

    // As many batches as the queue holds, then, once <paramref name="sendTheEnd"/> is done, the end.
    private static async IAsyncEnumerable<ReplayBatch> FullQueueThenEnd(ReplayRequest request, TaskCompletionSource queueFull, Task sendTheEnd)
    {
        await Task.Yield();
        yield return new ReplayBatch { Start = new ReplayStart { Stream = request.Stream }, ReachedUnixMs = request.FromUnixMs };
        for (int batch = 1; batch < ReplaySessions.QueueLength; batch++)
        {
            yield return new ReplayBatch { ReachedUnixMs = request.FromUnixMs + batch };
        }

        queueFull.TrySetResult();
        await sendTheEnd;
        yield return new ReplayBatch { End = new ReplayEnd { State = ReplayEndStates.Done } };
    }

    private static async IAsyncEnumerable<ReplayBatch> BreakAfterStart(ReplayRequest request)
    {
        await Task.Yield();
        yield return new ReplayBatch { Start = new ReplayStart { Stream = request.Stream }, ReachedUnixMs = request.FromUnixMs };
        throw new InvalidDataException("A batch that cannot be read.");
    }

    /// <summary>A socket whose browser never takes what is sent.</summary>
    private sealed class StalledSocket : WebSocket
    {
        public bool Aborted { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => Aborted ? WebSocketState.Aborted : WebSocketState.Open;

        public override string? SubProtocol => null;

        public override void Abort() => Aborted = true;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Dispose()
        {
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => new WebSocketReceiveResult(0, WebSocketMessageType.Close, true), TaskScheduler.Default);

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private static async IAsyncEnumerable<ReplayBatch> Batches(params ReplayBatch[] batches)
    {
        foreach (ReplayBatch batch in batches)
        {
            await Task.Yield();
            yield return batch;
        }
    }

#pragma warning disable CS1998 // It throws at its first step, as the AI host's call does.
    private static async IAsyncEnumerable<ReplayBatch> Throwing(Exception error)
    {
        throw error;
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }
#pragma warning restore CS1998
}
