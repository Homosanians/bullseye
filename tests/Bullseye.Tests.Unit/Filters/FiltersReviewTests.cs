using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>PR 137's review: hidden cameras and zones, rules on public filters only, the preview's cost, the dwell thresholds per user, one rule write.</summary>
public sealed class FiltersReviewTests
{
    private const string Filters = FiltersApiTests.Filters;

    private static readonly string[] Push = ["push"];
    private static readonly string[] Yard = ["yard"];
    private static readonly string[] GateAndYard = ["gate", "yard"];

    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];

    private static object Conditions(params object[] all) => new { version = 1, all };

    private static object Dwell(int seconds, string zone = "z-gate") => Conditions(new { kind = "dwell", zones = new[] { new { id = zone } }, seconds });

    [Fact]
    public async Task A_public_filter_counts_what_its_reader_may_not_see_condition_by_condition_and_an_owners_own_is_never_cut()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("yard", [new Zone("z-yard", "Yard", ZoneKind.Alert, Square, ["person"], null, null, "zone-1")]));
        string yardOnly = await FiltersApiTests.MakeAsync(host.Client, "Yard only", "public", Conditions(
            new { kind = "camera", include = Yard, leaveOut = Array.Empty<string>() },
            new { kind = "zone", include = new[] { new { id = "z-yard" } }, leaveOut = Array.Empty<object>() }));
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement seen = await FiltersApiTests.JsonOf(await vic.GetAsync($"{Filters}/{yardOnly}"));
        JsonElement camera = seen.GetProperty("conditions").GetProperty("all")[0];
        JsonElement zone = seen.GetProperty("conditions").GetProperty("all")[1];

        // An include of only hidden cameras never reads as "any camera": the condition says how many it holds that the reader may not see.
        Assert.Empty(camera.GetProperty("include").EnumerateArray());
        Assert.Equal(1, camera.GetProperty("hidden").GetInt32());
        Assert.Empty(zone.GetProperty("include").EnumerateArray());
        Assert.Equal(1, zone.GetProperty("hidden").GetInt32());
        Assert.DoesNotContain("yard", seen.GetProperty("conditions").ToString(), StringComparison.OrdinalIgnoreCase);

        // Vic's own private filter is hers: never cut, even where it names a camera she no longer sees, and saving it keeps it.
        object both = Conditions(new { kind = "camera", include = GateAndYard, leaveOut = Array.Empty<string>() });
        string mine = await FiltersApiTests.MakeAsync(vic, "Mine", conditions: both);
        JsonElement own = await FiltersApiTests.JsonOf(await vic.GetAsync($"{Filters}/{mine}"));
        Assert.Equal(["gate", "yard"], own.GetProperty("conditions").GetProperty("all")[0].GetProperty("include").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(0, own.GetProperty("hiddenCameras").GetInt32());
        (await vic.PutAsJsonAsync($"{Filters}/{mine}", new { name = "Mine", conditions = own.GetProperty("conditions") })).EnsureSuccessStatusCode();
        Assert.Equal(1, host.Services.GetRequiredService<FilterStore>().Find(mine)!.Revision);
    }

    [Fact]
    public async Task Rules_go_on_public_filters_only()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        string mine = await FiltersApiTests.MakeAsync(host.Client, "Mine");

        using HttpResponseMessage refused = await host.Client.PostAsJsonAsync($"{Filters}/{mine}/rules", new { kind = "keep_footage" });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:bullseye:problem:rules-public-only", (await FiltersApiTests.JsonOf(refused)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_rule_change_writes_its_params_and_its_switch_together_or_neither()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        string rule = (await FiltersApiTests.JsonOf(await host.Client.PostAsJsonAsync($"{Filters}/{door}/rules", new { kind = "priority", @params = new { level = "urgent" } })))
            .GetProperty("id").GetString()!;
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TRIGGER no_switch BEFORE UPDATE OF enabled ON filter_rules WHEN NEW.enabled <> OLD.enabled BEGIN SELECT RAISE(ABORT, 'test'); END;";
            command.ExecuteNonQuery();
            return 0;
        });

        await host.Client.PutAsJsonAsync($"{Filters}/{door}/rules/{rule}", new { on = false, @params = new { level = "normal" } });

        FilterRule stored = host.Services.GetRequiredService<FilterRuleStore>().Of(door).Single();
        Assert.Equal((true, (FilterRuleParams)new UrgencyParams(Bullseye.Control.Domain.Notifications.NoticeLevel.Critical)), (stored.On, stored.Params!));
    }

    [Fact]
    public async Task Previews_run_two_at_a_time_and_the_rest_wait_then_are_asked_to_come_back()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        FilterPreviewGate gate = host.Services.GetRequiredService<FilterPreviewGate>();
        Assert.Equal(2, FilterPreviewGate.MaxAtOnce);
        Assert.True(await gate.EnterAsync(CancellationToken.None));
        Assert.True(await gate.EnterAsync(CancellationToken.None));
        try
        {
            using HttpResponseMessage saved = await host.Client.GetAsync($"{Filters}/{door}/preview");
            using HttpResponseMessage draft = await host.Client.PostAsJsonAsync($"{Filters}/preview", new { conditions = FiltersApiTests.Everything });

            Assert.Equal(HttpStatusCode.TooManyRequests, saved.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, draft.StatusCode);
            Assert.NotNull(saved.Headers.RetryAfter);
        }
        finally
        {
            gate.Leave();
            gate.Leave();
        }

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Filters}/{door}/preview")).StatusCode);
    }

    [Fact]
    public async Task The_previews_reads_are_a_range_of_the_key_never_a_scan_of_the_log()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        var filter = new Filter("f", "F", null, FilterVisibility.Public, null,
            FilterConditions.FromJson("""{"version":1,"all":[{"kind":"label","include":["person"],"leaveOut":[],"minConfidence":0.5},{"kind":"dwell","zones":[{"id":"z-gate"}],"seconds":10}]}""")!,
            1, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        FilterContext box = FilterEvents.Box(host.Services.GetRequiredService<CameraStore>(), host.Services.GetRequiredService<ZoneStore>(), host.Services.GetRequiredService<SettingsStore>());

        IReadOnlyList<string> plan = host.Services.GetRequiredService<FilterQuery>().PlanPreview(filter, FilterReader.Admin, box, host.Time.GetUtcNow().AddDays(-1));

        Assert.Contains(plan, line => line.StartsWith("SEARCH e ", StringComparison.Ordinal) && line.Contains("(id>?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN e", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Public_filters_hold_eight_dwell_thresholds_per_zone_and_each_user_two_more_of_their_own()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        HttpClient ed = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, ed);
        static async Task<HttpResponseMessage> SubscribeAsync(HttpClient client, string filter) =>
            await client.PutAsJsonAsync($"{Filters}/{filter}/subscription", new { channels = Push, level = "normal" });

        for (int seconds = 5; seconds < 13; seconds++)
        {
            (await SubscribeAsync(host.Client, await FiltersApiTests.MakeAsync(host.Client, $"Stays {seconds} s", "public", Dwell(seconds)))).EnsureSuccessStatusCode();
        }

        // Ed's own two, beyond the public eight: his, not counted against Vic.
        (await SubscribeAsync(ed, await FiltersApiTests.MakeAsync(ed, "Ed 40", conditions: Dwell(40)))).EnsureSuccessStatusCode();
        (await SubscribeAsync(ed, await FiltersApiTests.MakeAsync(ed, "Ed 41", conditions: Dwell(41)))).EnsureSuccessStatusCode();

        // Vic's own two; a third is refused, naming the public thresholds and her own, never Ed's.
        (await SubscribeAsync(vic, await FiltersApiTests.MakeAsync(vic, "Vic 30", conditions: Dwell(30)))).EnsureSuccessStatusCode();
        (await SubscribeAsync(vic, await FiltersApiTests.MakeAsync(vic, "Vic 31", conditions: Dwell(31)))).EnsureSuccessStatusCode();
        using HttpResponseMessage third = await SubscribeAsync(vic, await FiltersApiTests.MakeAsync(vic, "Vic 32", conditions: Dwell(32)));
        string message = (await FiltersApiTests.JsonOf(third)).GetProperty("errors")[0].GetProperty("message").GetString()!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, third.StatusCode);
        Assert.Contains("5, 6, 7, 8, 9, 10, 11, 12 s", message, StringComparison.Ordinal);
        Assert.Contains("30, 31 s", message, StringComparison.Ordinal);
        Assert.DoesNotContain("40", message, StringComparison.Ordinal);

        // A public ninth is refused, naming the public ones only; a threshold in use adds none.
        using HttpResponseMessage ninth = await SubscribeAsync(host.Client, await FiltersApiTests.MakeAsync(host.Client, "Stays 13 s", "public", Dwell(13)));
        string publicMessage = (await FiltersApiTests.JsonOf(ninth)).GetProperty("errors")[0].GetProperty("message").GetString()!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ninth.StatusCode);
        Assert.DoesNotContain("30", publicMessage, StringComparison.Ordinal);
        (await SubscribeAsync(vic, await FiltersApiTests.MakeAsync(vic, "Vic 5", conditions: Dwell(5)))).EnsureSuccessStatusCode();
    }
}
