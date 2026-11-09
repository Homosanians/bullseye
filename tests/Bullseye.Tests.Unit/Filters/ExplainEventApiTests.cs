using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// <c>GET events/{id}/explain?filter=</c>: the filter's conditions re-checked against the stored event, the notices of the
/// event the caller may read, and the event's verdict. Nothing new is kept per event. One event and one filter the caller may both read.
/// </summary>
public sealed class ExplainEventApiTests
{
    private static readonly string[] Gate = ["gate"];
    private static readonly string[] GateAndYard = ["gate", "yard"];
    private static readonly string[] Person = ["person"];
    private static readonly string[] Car = ["car"];
    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];

    private static string Explain(string eventId, string filterId) => $"api/v1/events/{eventId}/explain?filter={filterId}";

    /// <summary>A person on <paramref name="camera"/> at <paramref name="start"/>, 87 %, in the zone <c>z-porch</c>; the event's id.</summary>
    private static string PersonEvent(ControlHostFixture host, string camera, int n, DateTimeOffset start)
    {
        string eventId = EventIds.Prefix(start) + $"{n:x20}";
        host.Services.GetRequiredService<EventStore>().Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, "person", camera, EventSeverity.Info, start, null, "Detector: person", new Dictionary<string, string>()));
        host.Services.GetRequiredService<ObjectStore>().UpsertDetector(new ObjectRow(GlobalIds.Prefix(start) + $"{n:x20}", camera, AnalysisSources.ServerAnalytics, "person", null, start, null, null, 0.87,
            $"site:s:{n}", eventId, null, start, ZonesEntered: ["z-porch"]));
        return eventId;
    }

    private static object Conditions(params object[] all) => new { version = 1, all };

    private static (string Kind, string State) Line(JsonElement line) => (line.GetProperty("kind").GetString()!, line.GetProperty("state").GetString()!);

    private static async Task<(ControlHostFixture Host, HttpClient Vic, string VicId)> HostAsync()
    {
        ControlHostFixture host = await FiltersApiTests.HostAsync();
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", [new Zone("z-porch", "Porch", ZoneKind.Alert, Square, ["person"], null, null, "zone-1")]));
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("yard", [new Zone("z-shed", "Shed corner", ZoneKind.Alert, Square, ["person"], null, null, "zone-1")]));
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        return (host, vic, vicId);
    }

    [Fact]
    public async Task Each_condition_says_whether_it_matched_and_a_stateful_one_was_counted_at_the_time()
    {
        (ControlHostFixture host, _, _) = await HostAsync();
        await using ControlHostFixture hosted = host;
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Gate", "public", Conditions(
            new { kind = "camera", include = Gate, leaveOut = Array.Empty<string>() },
            new { kind = "label", include = Person, leaveOut = Array.Empty<string>(), minConfidence = 0.6 },
            new { kind = "zone", include = new[] { new { id = "z-porch" } }, leaveOut = Array.Empty<object>() },
            new { kind = "kind", include = Car, leaveOut = Array.Empty<string>() },
            new { kind = "dwell", zones = new[] { new { id = "z-porch" } }, seconds = 30 }));
        string e = PersonEvent(host, "gate", 1, host.Time.GetUtcNow().AddHours(1));

        JsonElement body = await FiltersApiTests.JsonOf(await host.Client.GetAsync(Explain(e, filter)));

        JsonElement[] lines = [.. body.GetProperty("conditions").EnumerateArray()];
        Assert.Equal(
            [("camera", "matched"), ("label", "matched"), ("zone", "matched"), ("kind", "not_matched"), ("dwell", "counted_at_the_time")],
            lines.Select(Line));
        Assert.Equal(0.87, lines[1].GetProperty("score").GetDouble());
        Assert.Equal(["Porch"], lines[2].GetProperty("zonesEntered").EnumerateArray().Select(zone => zone.GetString()));
        Assert.Equal(filter, body.GetProperty("filter").GetProperty("id").GetString());
        Assert.False(body.GetProperty("asItIsNow").GetBoolean());
        Assert.Equal(1, body.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task A_filter_edited_after_the_event_is_checked_as_it_is_now()
    {
        (ControlHostFixture host, _, _) = await HostAsync();
        await using ControlHostFixture hosted = host;
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Gate", "public", FiltersApiTests.Cameras("gate"));
        string e = PersonEvent(host, "gate", 1, host.Time.GetUtcNow().AddMinutes(10));
        host.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{filter}", new { name = "Gate", conditions = FiltersApiTests.Cameras("yard") })).StatusCode);

        JsonElement body = await FiltersApiTests.JsonOf(await host.Client.GetAsync(Explain(e, filter)));

        Assert.True(body.GetProperty("asItIsNow").GetBoolean());
        Assert.Equal(2, body.GetProperty("revision").GetInt32());
        Assert.Equal(("camera", "not_matched"), Line(body.GetProperty("conditions")[0]));
    }

    [Fact]
    public async Task The_notices_are_the_callers_own_and_everyones_for_an_admin_with_the_verdict()
    {
        (ControlHostFixture host, HttpClient vic, string vicId) = await HostAsync();
        await using ControlHostFixture hosted = host;
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Gate", "public", FiltersApiTests.Cameras("gate"));
        string e = PersonEvent(host, "gate", 1, host.Time.GetUtcNow().AddHours(1));
        string adminId = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == ControlHostFixture.AdminUser).Id;
        NoticeLogStore log = host.Services.GetRequiredService<NoticeLogStore>();
        DateTimeOffset at = host.Time.GetUtcNow().AddHours(1);
        log.Begin(new NoticeLogRow(at, vicId, "s1", filter, 1, e, "start", "enters", "push", NoticeLevel.Important, "sent"));
        log.Begin(new NoticeLogRow(at, adminId, "s2", filter, 1, e, "start", "enters", "email", NoticeLevel.Normal, "failed"));
        log.Begin(new NoticeLogRow(at, vicId, "s1", filter, 1, "another-event", "start", "enters", "push", NoticeLevel.Normal, "sent"));
        host.Services.GetRequiredService<VerdictStore>().Note(e, new StoredVerdict(new RuleVerdict(NoticeLevel.Critical, true), [filter], [filter]));

        JsonElement mine = await FiltersApiTests.JsonOf(await vic.GetAsync(Explain(e, filter)));
        JsonElement all = await FiltersApiTests.JsonOf(await host.Client.GetAsync(Explain(e, filter)));

        JsonElement notice = mine.GetProperty("notices").EnumerateArray().Single();
        Assert.Equal(("Gate", 1, "push", "sent", true), (notice.GetProperty("filterName").GetString(), notice.GetProperty("filterRevision").GetInt32(),
            notice.GetProperty("channel").GetString(), notice.GetProperty("result").GetString(), notice.GetProperty("mine").GetBoolean()));
        Assert.Equal(
            [(ControlHostFixture.AdminUser, true), ("vic", false)],
            all.GetProperty("notices").EnumerateArray().Select(row => (row.GetProperty("userName").GetString(), row.GetProperty("mine").GetBoolean())).Order());
        Assert.Equal("critical", mine.GetProperty("urgency").GetString());
        Assert.True(mine.GetProperty("keepsFootage").GetBoolean());
    }

    [Fact]
    public async Task A_notice_says_what_the_delivery_settings_did_and_why_one_was_held_or_reached_no_one()
    {
        (ControlHostFixture host, HttpClient vic, string vicId) = await HostAsync();
        await using ControlHostFixture hosted = host;
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Gate", "public", FiltersApiTests.Cameras("gate"));
        string e = PersonEvent(host, "gate", 1, host.Time.GetUtcNow().AddHours(1));
        NoticeLogStore log = host.Services.GetRequiredService<NoticeLogStore>();
        DateTimeOffset at = host.Time.GetUtcNow().AddHours(1);
        DateTimeOffset before = at.AddMinutes(-3);
        log.Begin(new NoticeLogRow(at, vicId, "s1", filter, 1, e, "start", "enters", "push", NoticeLevel.Normal, "skipped",
            Reason: new NoticeReason(NoticeReasons.Break, before, 600)));
        log.Begin(new NoticeLogRow(at, vicId, "s1", filter, 1, e, "start", "enters", "email", NoticeLevel.Normal, "skipped", NoticeDelivery.Held));
        log.Begin(new NoticeLogRow(at, vicId, "s1", filter, 1, e, "start", "enters", "no_channel", NoticeLevel.Normal, "no_channel", NoticeDelivery.NoChannel,
            new NoticeReason(NoticeReasons.NotSetUp)));

        JsonElement[] notices = [.. (await FiltersApiTests.JsonOf(await vic.GetAsync(Explain(e, filter)))).GetProperty("notices").EnumerateArray()];

        Assert.Equal(["sent", "held", "no_channel"], notices.Select(notice => notice.GetProperty("delivery").GetString()));
        JsonElement held = notices[0].GetProperty("reason");
        Assert.Equal(("break", before, 600), (held.GetProperty("code").GetString(), held.GetProperty("since").GetDateTimeOffset(), held.GetProperty("limit").GetInt32()));
        Assert.False(notices[1].TryGetProperty("reason", out _));
        JsonElement none = notices[2].GetProperty("reason");
        Assert.Equal("not_set_up", none.GetProperty("code").GetString());
        Assert.False(none.TryGetProperty("since", out _));
        Assert.False(none.TryGetProperty("limit", out _));
    }

    [Fact]
    public async Task A_camera_the_caller_may_not_see_is_never_named()
    {
        (ControlHostFixture host, HttpClient vic, _) = await HostAsync();
        await using ControlHostFixture hosted = host;
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Around", "public", Conditions(
            new { kind = "camera", include = GateAndYard, leaveOut = Array.Empty<string>() },
            new { kind = "zone", include = new[] { new { id = "z-porch" }, new { id = "z-shed" } }, leaveOut = Array.Empty<object>() }));
        string e = PersonEvent(host, "gate", 1, host.Time.GetUtcNow().AddHours(1));

        using HttpResponseMessage response = await vic.GetAsync(Explain(e, filter));
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("yard", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("z-shed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Shed corner", text, StringComparison.Ordinal);
        JsonElement body = JsonDocument.Parse(text).RootElement;
        Assert.Equal([("camera", "matched"), ("zone", "matched")], body.GetProperty("conditions").EnumerateArray().Select(Line));
    }

    [Fact]
    public async Task An_event_or_filter_the_caller_may_not_read_is_not_found()
    {
        (ControlHostFixture host, HttpClient vic, _) = await HostAsync();
        await using ControlHostFixture hosted = host;
        string everything = await FiltersApiTests.MakeAsync(host.Client, "All", "public");
        string adminsOwn = await FiltersApiTests.MakeAsync(host.Client, "Mine");
        string onGate = PersonEvent(host, "gate", 1, host.Time.GetUtcNow().AddHours(1));
        string onYard = PersonEvent(host, "yard", 2, host.Time.GetUtcNow().AddHours(1));

        Assert.Equal(HttpStatusCode.OK, (await vic.GetAsync(Explain(onGate, everything))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync(Explain("no-such-event", everything))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync(Explain(onGate, "no-such-filter"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync(Explain(onYard, everything))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync(Explain(onGate, adminsOwn))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await vic.GetAsync($"api/v1/events/{onGate}/explain")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(Explain(onYard, everything))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.NewBrowser(IPAddress.Parse("192.0.2.40")).GetAsync(Explain(onGate, everything))).StatusCode);
    }
}
