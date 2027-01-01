using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The filters routes against the in-memory host: who reads and writes filters, places, subscriptions, rules and the notice
/// log; the 422s; the camera scope; the revision; the audit.
/// </summary>
public sealed class FiltersApiTests
{
    internal const string Filters = "api/v1/filters";

    internal static readonly object Everything = new { version = 1, all = Array.Empty<object>() };

    private static readonly string[] Push = ["push"];
    private static readonly string[] Email = ["email"];
    private static readonly string[] PushAndEmail = ["push", "email"];
    private static readonly string[] Pigeon = ["pigeon"];
    private static readonly string[] OneHour = ["1"];
    private static readonly string[] PaddedGate = [" gate"];
    private static readonly string[] Person = ["person"];

    internal static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        return host;
    }

    internal static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    internal static string[] ErrorPaths(JsonElement problem) =>
        [.. problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()!)];

    internal static object Cameras(params string[] cameras) => new
    {
        version = 1,
        all = new object[] { new { kind = "camera", include = cameras, leaveOut = Array.Empty<string>() } },
    };

    internal static async Task<string> MakeAsync(HttpClient client, string name, string visibility = "private", object? conditions = null)
    {
        using HttpResponseMessage made = await client.PostAsJsonAsync(Filters, new { name, visibility, conditions = conditions ?? Everything });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        return (await JsonOf(made)).GetProperty("id").GetString()!;
    }

    private static async Task<(HttpClient Vic, string VicId, HttpClient Ed, HttpClient Out)> UsersAsync(ControlHostFixture host)
    {
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        HttpClient ed = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, ed);
        return (vic, vicId, ed, host.NewBrowser(IPAddress.Parse("192.0.2.34")));
    }

    [Fact]
    public async Task Each_kind_of_user_reaches_what_decision_76_gives_them()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, _, HttpClient ed, HttpClient signedOut) = await UsersAsync(host);

        // Anyone signed in makes private filters; only an admin makes a public one.
        string vicsOwn = await MakeAsync(vic, "My cars");
        await MakeAsync(ed, "Ed's");
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PostAsJsonAsync(Filters, new { name = "For all", visibility = "public", conditions = Everything })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ed.PostAsJsonAsync(Filters, new { name = "For all", visibility = "public", conditions = Everything })).StatusCode);
        string door = await MakeAsync(host.Client, "Front door", "public");

        // Only an admin changes or deletes a public filter.
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PutAsJsonAsync($"{Filters}/{door}", new { name = "Mine now", conditions = Everything })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ed.DeleteAsync($"{Filters}/{door}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Filters}/{door}", new { name = "Door", conditions = Everything })).StatusCode);

        // A private filter is its owner's: another user never finds it; an admin lists it apart, and does not write it.
        Assert.Equal(HttpStatusCode.NotFound, (await ed.GetAsync($"{Filters}/{vicsOwn}")).StatusCode);
        JsonElement adminList = await JsonOf(await host.Client.GetAsync(Filters));
        Assert.DoesNotContain(vicsOwn, adminList.GetProperty("filters").EnumerateArray().Select(filter => filter.GetProperty("id").GetString()));
        Assert.Contains(vicsOwn, adminList.GetProperty("others").EnumerateArray().Select(filter => filter.GetProperty("id").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Filters}/{vicsOwn}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PutAsJsonAsync($"{Filters}/{vicsOwn}", new { name = "Taken", conditions = Everything })).StatusCode);
        JsonElement vicList = await JsonOf(await vic.GetAsync(Filters));
        Assert.False(vicList.TryGetProperty("others", out JsonElement others) && others.ValueKind != JsonValueKind.Null);
        // The built-ins, the camera alarms conversion's two (the Alert and Keep footage columns, made in one moment, in either
        // order), then in the order they came: her own, then the public one an admin made after it.
        string[] listed =
        [
            .. vicList.GetProperty("filters").EnumerateArray().Where(filter => filter.GetProperty("builtIn").ValueKind == JsonValueKind.Null || !filter.GetProperty("builtIn").GetString()!.StartsWith("system:", StringComparison.Ordinal))
                .Select(filter => filter.GetProperty("name").GetString()!),
        ];
        Assert.Equal(["All events", "Detections"], listed[..2]);
        Assert.Equal(["Bullseye detections, footage kept", "Camera alarms"], listed[2..4].Order(StringComparer.Ordinal));
        Assert.Equal(["My cars", "Door"], listed[4..]);

        // The admin-only routes.
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.GetAsync("api/v1/subscriptions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ed.GetAsync($"{Filters}/{door}/rules")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PostAsJsonAsync($"{Filters}/{door}/rules", new { kind = "keep_footage" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("api/v1/subscriptions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Filters}/{door}/rules")).StatusCode);

        // Everyone's own.
        foreach (HttpClient client in new[] { vic, ed, host.Client })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/v1/notice-log")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Filters}/places")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Filters}/{door}/preview")).StatusCode);
            JsonElement none = await JsonOf(await client.GetAsync($"{Filters}/{door}/subscription"));
            Assert.Equal(JsonValueKind.Null, none.GetProperty("subscription").ValueKind);
        }

        // Signed out: nothing.
        foreach (string route in new[] { Filters, $"{Filters}/{door}", $"{Filters}/places", $"{Filters}/{door}/preview", $"{Filters}/{door}/subscription", "api/v1/notice-log", "api/v1/subscriptions", $"{Filters}/{door}/rules" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await signedOut.GetAsync(route)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await signedOut.PostAsJsonAsync(Filters, new { name = "X", conditions = Everything })).StatusCode);
    }

    [Fact]
    public async Task A_refused_filter_names_its_field()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        async Task<string[]> RefusedAsync(object body)
        {
            using HttpResponseMessage response = await vic.PostAsJsonAsync(Filters, body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            return ErrorPaths(await JsonOf(response));
        }

        Assert.Equal(["name"], await RefusedAsync(new { name = "", conditions = Everything }));
        Assert.Equal(["name"], await RefusedAsync(new { name = new string('a', 61), conditions = Everything }));
        Assert.Equal(["name"], await RefusedAsync(new { name = " padded", conditions = Everything }));
        Assert.Equal(["visibility"], await RefusedAsync(new { name = "A", visibility = "secret", conditions = Everything }));
        Assert.Equal(["conditions"], await RefusedAsync(new { name = "A", conditions = new { version = 2, all = Array.Empty<object>() } }));
        Assert.Equal(["conditions"], await RefusedAsync(new { name = "A", conditions = new { version = 1, all = new object[] { new { kind = "teleport" } } } }));
        Assert.Equal(["conditions.all[0].include"], await RefusedAsync(new { name = "A", conditions = new { version = 1, all = new object[] { new { kind = "camera", include = PaddedGate, leaveOut = Array.Empty<string>() } } } }));

        // At most 32 conditions.
        object[] many = [.. Enumerable.Range(0, 33).Select(_ => new { kind = "kind", include = Person, leaveOut = Array.Empty<string>() })];
        Assert.Equal(["conditions"], await RefusedAsync(new { name = "A", conditions = new { version = 1, all = many } }));

        // A name the user has already, whatever its case.
        await MakeAsync(vic, "Cars");
        Assert.Equal(["name"], await RefusedAsync(new { name = "CARS", conditions = Everything }));
    }

    [Fact]
    public async Task The_hundred_and_first_private_filter_is_refused_at_its_name_with_the_count()
    {
        await using ControlHostFixture host = await HostAsync();
        for (int i = 0; i < FilterLimits.MaxPrivatePerUser; i++)
        {
            await MakeAsync(host.Client, $"Mine {i}");
        }

        using HttpResponseMessage refused = await host.Client.PostAsJsonAsync(Filters, new { name = "One more", conditions = Everything });
        JsonElement problem = await JsonOf(refused);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        JsonElement error = problem.GetProperty("errors").EnumerateArray().Single();
        Assert.Equal("name", error.GetProperty("path").GetString());
        Assert.Contains("100", error.GetProperty("message").GetString(), StringComparison.Ordinal);

        // Public filters do not count.
        await MakeAsync(host.Client, "For everyone", "public");
    }

    [Fact]
    public async Task Built_ins_stay_and_a_public_filter_is_never_made_private()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");

        foreach (string builtIn in new[] { BuiltInFilters.AllEventsId, BuiltInFilters.DetectionsId, SystemFilters.IdOf(NotificationTriggers.All[0]) })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await host.Client.DeleteAsync($"{Filters}/{builtIn}")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PutAsJsonAsync($"{Filters}/{builtIn}", new { name = "Renamed", conditions = Everything })).StatusCode);
        }

        using HttpResponseMessage toPrivate = await host.Client.PutAsJsonAsync($"{Filters}/{door}", new { name = "Door", visibility = "private", conditions = Everything });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, toPrivate.StatusCode);
        Assert.Equal(["visibility"], ErrorPaths(await JsonOf(toPrivate)));
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Filters}/{door}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Filters}/{door}")).StatusCode);
    }

    [Fact]
    public async Task A_conditions_change_raises_the_revision_and_a_rename_does_not()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = await MakeAsync(host.Client, "Gate", conditions: Cameras("gate"));

        JsonElement renamed = await JsonOf(await host.Client.PutAsJsonAsync($"{Filters}/{id}", new { name = "The gate", conditions = Cameras("gate") }));
        JsonElement changed = await JsonOf(await host.Client.PutAsJsonAsync($"{Filters}/{id}", new { name = "The gate", conditions = Cameras("gate", "yard") }));

        Assert.Equal(1, renamed.GetProperty("revision").GetInt32());
        Assert.Equal(2, changed.GetProperty("revision").GetInt32());
        Assert.Equal("The gate", changed.GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_public_filter_names_only_the_cameras_its_reader_sees_and_counts_the_rest()
    {
        await using ControlHostFixture host = await HostAsync();
        string both = await MakeAsync(host.Client, "Both", "public", Cameras("gate", "yard"));
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement filter = await JsonOf(await vic.GetAsync($"{Filters}/{both}"));

        Assert.Equal(["gate"], filter.GetProperty("conditions").GetProperty("all")[0].GetProperty("include").EnumerateArray().Select(camera => camera.GetString()));
        Assert.Equal(1, filter.GetProperty("hiddenCameras").GetInt32());
        Assert.DoesNotContain("yard", filter.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Places_keep_each_users_order_pins_and_hides()
    {
        await using ControlHostFixture host = await HostAsync();
        string mine = await MakeAsync(host.Client, "Mine");
        string door = await MakeAsync(host.Client, "Door", "public");

        object[] order =
        [
            new { filterId = door, pinned = true, hidden = false },
            new { filterId = BuiltInFilters.AllEventsId, pinned = false, hidden = false },
            new { filterId = mine, pinned = false, hidden = false },
            new { filterId = BuiltInFilters.DetectionsId, pinned = false, hidden = true },
        ];
        using HttpResponseMessage put = await host.Client.PutAsJsonAsync($"{Filters}/places", new { places = order });
        JsonElement places = await JsonOf(await host.Client.GetAsync($"{Filters}/places"));
        JsonElement listed = await JsonOf(await host.Client.GetAsync(Filters));

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal([door, BuiltInFilters.AllEventsId, mine, BuiltInFilters.DetectionsId], places.EnumerateArray().Select(place => place.GetProperty("filterId").GetString()));
        Assert.True(places[0].GetProperty("pinned").GetBoolean());
        Assert.True(places[3].GetProperty("hidden").GetBoolean());
        Assert.Equal([door, BuiltInFilters.AllEventsId, mine, BuiltInFilters.DetectionsId], listed.GetProperty("filters").EnumerateArray().Take(4).Select(filter => filter.GetProperty("id").GetString()));

        // Another user's private filter, a system filter, or one filter twice: refused.
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await vic.PutAsJsonAsync($"{Filters}/places", new { places = new[] { new { filterId = mine, pinned = false, hidden = false } } })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await vic.PutAsJsonAsync($"{Filters}/places", new { places = new[] { new { filterId = SystemFilters.IdOf(NotificationTriggers.All[0]), pinned = false, hidden = false } } })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await vic.PutAsJsonAsync($"{Filters}/places", new { places = new[] { new { filterId = door, pinned = false, hidden = false }, new { filterId = door, pinned = true, hidden = false } } })).StatusCode);
    }

    [Fact]
    public async Task My_subscription_is_one_per_filter_and_mine_to_leave()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        string sub = $"{Filters}/{door}/subscription";

        JsonElement made = await JsonOf(await vic.PutAsJsonAsync(sub, new { channels = Push, level = "critical", breakSeconds = 60 }));
        JsonElement changed = await JsonOf(await vic.PutAsJsonAsync(sub, new { channels = PushAndEmail, level = "normal" }));
        JsonElement read = (await JsonOf(await vic.GetAsync(sub))).GetProperty("subscription");

        Assert.Equal(made.GetProperty("id").GetString(), changed.GetProperty("id").GetString());
        Assert.Equal(("self", "may_leave", "normal"), (read.GetProperty("setBy").GetString(), read.GetProperty("policy").GetString(), read.GetProperty("level").GetString()));
        Assert.Equal(["push", "email"], read.GetProperty("channels").EnumerateArray().Select(channel => channel.GetString()));
        Assert.Single(host.Services.GetRequiredService<SubscriptionStore>().List(null, door));

        async Task<string[]> RefusedAsync(object body)
        {
            using HttpResponseMessage response = await vic.PutAsJsonAsync(sub, body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            return ErrorPaths(await JsonOf(response));
        }

        Assert.Equal(["channels"], await RefusedAsync(new { channels = Array.Empty<string>(), level = "normal" }));
        Assert.Equal(["channels[0]"], await RefusedAsync(new { channels = Pigeon, level = "normal" }));
        Assert.Equal(["level"], await RefusedAsync(new { channels = Push, level = "loud" }));
        Assert.Equal(["breakSeconds"], await RefusedAsync(new { channels = Push, level = "normal", breakSeconds = 3601 }));

        // A subscription's quiet hours are deprecated (the delivery settings hold them): an older app's are taken and ignored, never a 422.
        using (HttpResponseMessage old = await vic.PutAsJsonAsync(sub, new { channels = Push, level = "normal", quietHours = OneHour }))
        {
            Assert.Equal(HttpStatusCode.OK, old.StatusCode);
            Assert.Equal(JsonValueKind.Null, (await JsonOf(old)).GetProperty("quietHours").ValueKind);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await vic.DeleteAsync(sub)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonOf(await vic.GetAsync(sub))).GetProperty("subscription").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.DeleteAsync(sub)).StatusCode);
    }

    [Fact]
    public async Task An_admin_subscribes_others_may_leave_only_and_is_audited()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string door = await MakeAsync(host.Client, "Door", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        HttpClient ed = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, ed);
        string edsOwn = await MakeAsync(ed, "Ed's");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync("api/v1/subscriptions", new { userId = vicId, filterId = door, channels = Push, level = "normal", policy = "mandatory" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsJsonAsync("api/v1/subscriptions", new { userId = vicId, filterId = edsOwn, channels = Push, level = "normal" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PostAsJsonAsync("api/v1/subscriptions", new { userId = vicId, filterId = door, channels = Push, level = "normal" })).StatusCode);
        using HttpResponseMessage set = await host.Client.PostAsJsonAsync("api/v1/subscriptions", new { userId = vicId, filterId = door, channels = Email, level = "important" });
        JsonElement made = await JsonOf(set);
        JsonElement listed = await JsonOf(await host.Client.GetAsync($"api/v1/subscriptions?user={vicId}"));
        JsonElement vicsView = (await JsonOf(await vic.GetAsync($"{Filters}/{door}/subscription"))).GetProperty("subscription");

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(("admin", "may_leave"), (made.GetProperty("setBy").GetString(), made.GetProperty("policy").GetString()));
        Assert.Equal(made.GetProperty("id").GetString(), listed.EnumerateArray().Single(row => row.GetProperty("filterId").GetString() == door).GetProperty("id").GetString());
        Assert.True(vicsView.GetProperty("mayLeave").GetBoolean());

        // May leave: the user leaves it.
        Assert.Equal(HttpStatusCode.NoContent, (await vic.DeleteAsync($"{Filters}/{door}/subscription")).StatusCode);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.SubscriptionChanged && row.Description == "admin subscribed vic to the filter Door." && row.Target == door);
    }

    [Fact]
    public async Task The_list_says_each_filters_urgency_which_a_new_subscription_follows()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        string gate = await MakeAsync(host.Client, "Gate", "public");
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync($"{Filters}/{door}/rules", new { kind = "urgency", @params = new { level = "critical" } });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);

        JsonElement listed = (await JsonOf(await host.Client.GetAsync(Filters))).GetProperty("filters");

        string? UrgencyOf(string id) => listed.EnumerateArray().Single(filter => filter.GetProperty("id").GetString() == id).GetProperty("urgency").GetString();
        Assert.Equal(("critical", "normal"), (UrgencyOf(door), UrgencyOf(gate)));
    }

    [Fact]
    public async Task Rules_are_an_admins_one_of_a_kind_per_filter_and_audited()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string door = await MakeAsync(host.Client, "Door", "public");
        string rules = $"{Filters}/{door}/rules";

        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(rules, new { kind = "urgency", @params = new { level = "critical" } });
        string ruleId = (await JsonOf(made)).GetProperty("id").GetString()!;
        using HttpResponseMessage again = await host.Client.PostAsJsonAsync(rules, new { kind = "priority", @params = new { level = "urgent" } });
        using HttpResponseMessage unknown = await host.Client.PostAsJsonAsync(rules, new { kind = "siren" });
        using HttpResponseMessage badLevel = await host.Client.PostAsJsonAsync(rules, new { kind = "keep_footage", @params = new { level = 3 } });
        using HttpResponseMessage off = await host.Client.PutAsJsonAsync($"{rules}/{ruleId}", new { on = false, @params = new { level = "normal" } });
        JsonElement listed = await JsonOf(await host.Client.GetAsync(rules));

        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Created, badLevel.StatusCode);
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        JsonElement priority = listed.EnumerateArray().Single(rule => rule.GetProperty("kind").GetString() == "urgency");
        Assert.False(priority.GetProperty("on").GetBoolean());
        Assert.Equal("normal", priority.GetProperty("params").GetProperty("level").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{rules}/{ruleId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{rules}/{ruleId}")).StatusCode);

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Equal(
            ["admin created the filter Door."],
            audit.Where(row => row.Action == AuditActions.FilterChanged).Select(row => row.Description));
        Assert.Equal(
            [
                "admin added the urgency rule to the filter Door.",
                "admin added the keep_footage rule to the filter Door.",
                "admin changed the urgency rule of the filter Door.",
                "admin removed the urgency rule of the filter Door.",
            ],
            audit.Where(row => row.Action == AuditActions.FilterRuleChanged).Select(row => row.Description));
        Assert.DoesNotContain(audit, row => row.Action == AuditActions.AlertRuleChanged);
    }

    [Fact]
    public async Task Every_filter_write_is_audited_with_its_id()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        string own = await MakeAsync(vic, "Mine");
        (await vic.PutAsJsonAsync($"{Filters}/{own}", new { name = "Still mine", conditions = Cameras("gate") })).EnsureSuccessStatusCode();
        (await vic.DeleteAsync($"{Filters}/{own}")).EnsureSuccessStatusCode();
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.Equal(
            ["vic created the filter Mine.", "vic changed the filter Still mine.", "vic deleted the filter Still mine."],
            rows.Where(row => row.Action == AuditActions.FilterChanged).Select(row => row.Description));
        Assert.All(rows.Where(row => row.Action == AuditActions.FilterChanged), row => Assert.Equal(own, row.Target));
    }

    [Fact]
    public async Task A_ninth_live_dwell_threshold_on_a_zone_is_refused_naming_the_zone_and_those_in_use()
    {
        await using ControlHostFixture host = await HostAsync();
        static object Dwell(int seconds) => new { version = 1, all = new object[] { new { kind = "dwell", zones = new[] { new { id = "z-gate" } }, seconds } } };
        async Task<HttpResponseMessage> SubscribeAsync(string filter) =>
            await host.Client.PutAsJsonAsync($"{Filters}/{filter}/subscription", new { channels = Push, level = "normal" });

        for (int seconds = 5; seconds < 5 + FilterLimits.MaxDwellThresholdsPerZone; seconds++)
        {
            (await SubscribeAsync(await MakeAsync(host.Client, $"Stays {seconds} s", "public", Dwell(seconds)))).EnsureSuccessStatusCode();
        }

        // Not live yet: saved as any other filter. Made live: refused, with the zone and the thresholds in use.
        string ninth = await MakeAsync(host.Client, "Stays 30 s", "public", Dwell(30));
        using HttpResponseMessage refused = await SubscribeAsync(ninth);
        JsonElement error = (await JsonOf(refused)).GetProperty("errors").EnumerateArray().Single();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("conditions", error.GetProperty("path").GetString());
        Assert.Contains("z-gate", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("5, 6, 7, 8, 9, 10, 11, 12 s", error.GetProperty("message").GetString(), StringComparison.Ordinal);

        // A threshold in use already adds none, and a live filter moved onto a ninth is refused too.
        (await SubscribeAsync(await MakeAsync(host.Client, "Also 5 s", "public", Dwell(5)))).EnsureSuccessStatusCode();
        string live = (await JsonOf(await host.Client.GetAsync(Filters))).GetProperty("filters").EnumerateArray().First(filter => filter.GetProperty("name").GetString() == "Stays 5 s").GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PutAsJsonAsync($"{Filters}/{live}", new { name = "Stays 5 s", conditions = Dwell(31) })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync($"{Filters}/{ninth}/rules", new { kind = "keep_footage" })).StatusCode);
    }

    [Fact]
    public async Task The_notice_log_is_mine_and_all_of_it_for_an_admin()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        NoticeLogStore log = host.Services.GetRequiredService<NoticeLogStore>();
        DateTimeOffset at = new(2026, 10, 13, 7, 0, 0, TimeSpan.Zero);
        log.Begin(new NoticeLogRow(at, vicId, "s1", "f1", 3, "e1", "start", "alert_rule.f1", "push", NoticeLevel.Important, "sent"));
        log.Begin(new NoticeLogRow(at, "someone-else", "s2", "f1", 3, "e1", "start", "alert_rule.f1", "push", NoticeLevel.Normal, "sent"));

        JsonElement mine = await JsonOf(await vic.GetAsync("api/v1/notice-log"));
        JsonElement all = await JsonOf(await host.Client.GetAsync("api/v1/notice-log"));
        JsonElement onlyVic = await JsonOf(await host.Client.GetAsync($"api/v1/notice-log?user={vicId}"));

        JsonElement row = mine.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(("f1", 3, "important", "sent"), (row.GetProperty("filterId").GetString(), row.GetProperty("filterRevision").GetInt32(), row.GetProperty("level").GetString(), row.GetProperty("result").GetString()));
        Assert.Equal(2, all.GetProperty("items").GetArrayLength());
        Assert.Single(onlyVic.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.GetAsync("api/v1/notice-log?user=someone-else")).StatusCode);
    }

    [Fact]
    public async Task The_filters_that_notify_about_a_camera_are_the_ones_its_events_reach()
    {
        await using ControlHostFixture host = await HostAsync();
        string gateOnly = await MakeAsync(host.Client, "Gate only", "public", Cameras("gate"));
        string yardOnly = await MakeAsync(host.Client, "Yard only", "public", Cameras("yard"));
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        string vicsOwn = await MakeAsync(vic, "Mine", "private", Cameras("gate"));
        Assert.Equal(HttpStatusCode.OK, (await vic.PutAsJsonAsync($"{Filters}/{gateOnly}/subscription", new { channels = Push, level = "normal" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Filters}/{gateOnly}/subscription", new { channels = Push, level = "normal" })).StatusCode);

        static string[] Ids(JsonElement answer) => [.. answer.GetProperty("filterIds").EnumerateArray().Select(id => id.GetString()!)];
        JsonElement vics = await JsonOf(await vic.GetAsync($"{Filters}/notifying?camera=gate"));
        JsonElement admins = await JsonOf(await host.Client.GetAsync($"{Filters}/notifying?camera=gate"));
        JsonElement yard = await JsonOf(await host.Client.GetAsync($"{Filters}/notifying?camera=yard"));

        // Her own and the public ones of the gate, every camera's (All events), camera offline and back online; never the yard's, nor a box-wide notice.
        Assert.Equal("gate", vics.GetProperty("cameraId").GetString());
        Assert.Contains(gateOnly, Ids(vics));
        Assert.Contains(vicsOwn, Ids(vics));
        Assert.Contains(BuiltInFilters.AllEventsId, Ids(vics));
        Assert.Contains(SystemFilters.IdOf(NotificationTriggers.CameraOffline), Ids(vics));
        Assert.Contains(SystemFilters.IdOf(NotificationTriggers.CameraOnline), Ids(vics));
        Assert.DoesNotContain(yardOnly, Ids(vics));
        Assert.DoesNotContain(SystemFilters.IdOf(NotificationTriggers.StorageProblem), Ids(admins));
        Assert.DoesNotContain(vicsOwn, Ids(admins));
        Assert.Contains(yardOnly, Ids(yard));
        Assert.DoesNotContain(gateOnly, Ids(yard));

        // An admin also reads how many other people each one notifies; anyone else never does.
        Assert.False(vics.TryGetProperty("others", out JsonElement none) && none.ValueKind != JsonValueKind.Null);
        Assert.Equal(1, admins.GetProperty("others").GetProperty(gateOnly).GetInt32());

        // A camera out of her scope, or none at all, is not found.
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync($"{Filters}/notifying?camera=yard")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Filters}/notifying?camera=nowhere")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Filters}/notifying")).StatusCode);

        // A camera left out of the cameras I want to hear about (the dispatcher's own check): said, the rows and the others' count kept.
        Assert.True(admins.GetProperty("heard").GetBoolean());
        string adminId = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        host.Services.GetRequiredService<NotificationStore>().Save(adminId, [], CameraScope.AllExcept("gate"));
        JsonElement unheard = await JsonOf(await host.Client.GetAsync($"{Filters}/notifying?camera=gate"));
        Assert.False(unheard.GetProperty("heard").GetBoolean());
        Assert.Contains(gateOnly, Ids(unheard));
        Assert.Equal(1, unheard.GetProperty("others").GetProperty(gateOnly).GetInt32());
        Assert.True((await JsonOf(await host.Client.GetAsync($"{Filters}/notifying?camera=yard"))).GetProperty("heard").GetBoolean());
    }
}
