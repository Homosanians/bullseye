using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// How notices reach a person: a user's own delivery settings, their own e-mail address and their own devices' names. Only
/// your own; an admin reads another user's and changes their address in Users, as before. Every change is audited, never with its values.
/// </summary>
public sealed class DeliveryApiTests
{
    private const string Delivery = "api/v1/notifications/delivery";
    private const string Email = "api/v1/notifications/email";
    private const string Devices = "api/v1/notifications/push/subscriptions";

    /// <summary>A box with push and e-mail, as the real one registers them (the fixture has none).</summary>
    private static Task<ControlHostFixture> StartAsync() => ControlHostFixture.StartAsync(services =>
    {
        services.AddSingleton<Bullseye.Control.Host.Notifications.INotificationChannel>(new FakeNotificationChannel("push"));
        services.AddSingleton<Bullseye.Control.Host.Notifications.INotificationChannel>(new FakeNotificationChannel("email"));
    });

    private static readonly string[] AllQuiet = [.. Enumerable.Repeat(new string('1', 24), 7)];
    private static readonly string[] PushOnly = ["push"];
    private static readonly string[] Both = ["push", "email"];
    private static readonly string[] Sms = ["sms"];
    private static readonly string[] OneHour = ["1"];

    private static async Task<(HttpClient Client, string Id)> VeraAsync(ControlHostFixture host, string name = "Userf", string address = "192.0.2.20")
    {
        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new
        {
            name,
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient client = host.NewBrowser(IPAddress.Parse(address));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(client, name);
        return (client, made.GetProperty("user").GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task The_defaults_are_every_channel_for_every_level_and_no_quiet_hours_or_pause()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpClient userf, _) = await VeraAsync(host);

        (HttpStatusCode status, JsonElement mine) = await UsersApiTests.ReadAsync(await userf.GetAsync(Delivery));

        Assert.Equal(HttpStatusCode.OK, status);
        foreach (string level in new[] { "normal", "important", "critical" })
        {
            Assert.Equal(["push", "email"], mine.GetProperty("channels").GetProperty(level).EnumerateArray().Select(item => item.GetString()));
        }

        Assert.Equal(JsonValueKind.Null, mine.GetProperty("quietHours").ValueKind);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("timeZone").ValueKind);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("pausedUntil").ValueKind);
        Assert.False(string.IsNullOrEmpty(mine.GetProperty("boxTimeZone").GetString()));
        Assert.Equal(["push", "email"], mine.GetProperty("available").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task The_settings_say_which_channels_cannot_reach_the_user_and_why_and_still_list_every_channel()
    {
        var push = new FakeNotificationChannel("push") { Unavailable = "No device of this user is set up for push." };
        var email = new FakeNotificationChannel("email") { Unavailable = "No mail server is set up." };
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton<Bullseye.Control.Host.Notifications.INotificationChannel>(email);
            services.AddSingleton<Bullseye.Control.Host.Notifications.INotificationChannel>(push);
        });
        await UsersApiTests.SignInAdminAsync(host);
        static IEnumerable<(string?, string?)> Unreachable(JsonElement settings) => settings.GetProperty("unreachable").EnumerateArray()
            .Select(one => (one.GetProperty("channel").GetString(), one.GetProperty("reason").GetString()));

        (_, JsonElement none) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Delivery));
        Assert.Equal([("push", push.Unavailable), ("email", email.Unavailable)], Unreachable(none));
        Assert.Equal(["push", "email"], none.GetProperty("available").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["push", "email"], none.GetProperty("channels").GetProperty("normal").EnumerateArray().Select(item => item.GetString()));

        // A device set up since: only e-mail is left, in the answer to a save too.
        push.Unavailable = null;
        (_, JsonElement saved) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Delivery, new { quietHours = AllQuiet }));
        Assert.Equal([("email", email.Unavailable)], Unreachable(saved));

        email.Unavailable = null;
        (_, JsonElement both) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Delivery));
        Assert.Empty(Unreachable(both));
    }

    [Fact]
    public async Task A_user_saves_their_own_settings_and_the_change_is_audited_without_its_values()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpClient userf, string veraId) = await VeraAsync(host);
        DateTimeOffset until = host.Time.GetUtcNow().AddHours(2);

        (HttpStatusCode status, JsonElement saved) = await UsersApiTests.ReadAsync(await userf.PutAsJsonAsync(Delivery, new
        {
            channels = new { normal = PushOnly, important = Both, critical = Both },
            quietHours = AllQuiet,
            timeZone = "Europe/Berlin",
            pausedUntil = until,
        }));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["push"], saved.GetProperty("channels").GetProperty("normal").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(AllQuiet, saved.GetProperty("quietHours").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("Europe/Berlin", saved.GetProperty("timeZone").GetString());
        Assert.Equal(until.ToUnixTimeMilliseconds(), saved.GetProperty("pausedUntil").GetDateTimeOffset().ToUnixTimeMilliseconds());

        // Stored for Userf alone; the admin's are still the defaults.
        Assert.False(host.Services.GetRequiredService<DeliverySettingsStore>().Of(veraId).Delivers(Bullseye.Control.Domain.Notifications.NoticeLevel.Normal, "email"));
        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Delivery));
        Assert.Equal(JsonValueKind.Null, admins.GetProperty("quietHours").ValueKind);

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit entry = Assert.Single(audit, row => row.Action == AuditActions.DeliveryChanged);
        Assert.Equal("Userf changed how notices reach them: channels, quiet hours, pause.", entry.Description);
        Assert.DoesNotContain("Berlin", entry.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pause_that_has_ended_is_none_and_the_same_settings_again_are_not_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpClient userf, _) = await VeraAsync(host);

        (_, JsonElement saved) = await UsersApiTests.ReadAsync(await userf.PutAsJsonAsync(Delivery, new { pausedUntil = host.Time.GetUtcNow().AddMinutes(-1) }));

        Assert.Equal(JsonValueKind.Null, saved.GetProperty("pausedUntil").ValueKind);
        Assert.DoesNotContain(await AuditHooksTests.FlushAuditAsync(host), row => row.Action == AuditActions.DeliveryChanged);
    }

    [Fact]
    public async Task Settings_that_cannot_be_read_are_422_by_field()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Delivery, new
        {
            channels = new { normal = Sms },
            quietHours = OneHour,
            timeZone = "Mars/Olympus",
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        string text = problem.GetRawText();
        Assert.Contains("channels.normal", text, StringComparison.Ordinal);
        Assert.Contains("quietHours", text, StringComparison.Ordinal);
        Assert.Contains("timeZone", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_save_leaves_out_keeps_what_is_stored_and_null_clears_it()
    {
        await using ControlHostFixture host = await StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await host.Client.PutAsJsonAsync(Delivery, new
        {
            channels = new { normal = PushOnly },
            quietHours = AllQuiet,
            timeZone = "Europe/Berlin",
            pausedUntil = host.Time.GetUtcNow().AddHours(1),
        });

        (_, JsonElement kept) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Delivery, new { channels = new { important = PushOnly } }));

        Assert.Equal(["push"], kept.GetProperty("channels").GetProperty("normal").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["push"], kept.GetProperty("channels").GetProperty("important").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(AllQuiet, kept.GetProperty("quietHours").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("Europe/Berlin", kept.GetProperty("timeZone").GetString());
        Assert.NotEqual(JsonValueKind.Null, kept.GetProperty("pausedUntil").ValueKind);

        (_, JsonElement cleared) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Delivery, new { quietHours = (string[]?)null, pausedUntil = (DateTimeOffset?)null }));

        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("quietHours").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("pausedUntil").ValueKind);
        Assert.Equal("Europe/Berlin", cleared.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task Critical_keeps_at_least_one_channel()
    {
        await using ControlHostFixture host = await StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Delivery, new
        {
            channels = new { normal = Array.Empty<string>(), critical = Array.Empty<string>() },
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Contains("channels.critical", problem.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("channels.normal", problem.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_sets_and_clears_their_own_address_under_the_account_rules()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpClient userf, string veraId) = await VeraAsync(host);
        (HttpClient userb, _) = await VeraAsync(host, "Userb", "192.0.2.21");

        (HttpStatusCode set, JsonElement mine) = await UsersApiTests.ReadAsync(await userf.PutAsJsonAsync(Email, new { email = " userf@example.com " }));
        Assert.Equal(HttpStatusCode.OK, set);
        Assert.Equal("userf@example.com", mine.GetProperty("email").GetString());
        Assert.Equal("userf@example.com", host.Services.GetRequiredService<AccountStore>().FindUser(veraId)!.Email);

        // Not an address, and another user's: the same 422s as Users.
        (HttpStatusCode bad, _) = await UsersApiTests.ReadAsync(await userb.PutAsJsonAsync(Email, new { email = "not an address" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad);
        (HttpStatusCode taken, JsonElement problem) = await UsersApiTests.ReadAsync(await userb.PutAsJsonAsync(Email, new { email = "USERF@example.com" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken);
        Assert.Contains("used by another user", problem.GetRawText(), StringComparison.Ordinal);

        (_, JsonElement cleared) = await UsersApiTests.ReadAsync(await userf.PutAsJsonAsync(Email, new { email = (string?)null }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("email").ValueKind);

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Equal(2, audit.Count(row => row.Action == AuditActions.UserChanged && row.Description == "Userf changed Userf: email." && row.Target == "Userf"));
        Assert.DoesNotContain(audit, row => row.Action == AuditActions.DeliveryChanged);
        Assert.DoesNotContain(audit, row => row.Description.Contains("example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_user_names_only_their_own_devices_and_the_name_outlives_a_new_subscribe()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpClient userf, _) = await VeraAsync(host);
        using var phone = new PushTestDevice();
        object body = new { endpoint = "https://web.push.apple.com/userf", keys = new { p256dh = phone.P256dhText, auth = phone.AuthText }, label = "Safari on iPhone" };
        (_, JsonElement device) = await UsersApiTests.ReadAsync(await userf.PostAsJsonAsync(Devices, body));
        string id = device.GetProperty("id").GetString()!;

        (HttpStatusCode renamed, JsonElement named) = await UsersApiTests.ReadAsync(await userf.PatchAsJsonAsync($"{Devices}/{id}", new { label = " Kitchen iPad " }));
        Assert.Equal(HttpStatusCode.OK, renamed);
        Assert.Equal("Kitchen iPad", named.GetProperty("label").GetString());

        // The browser subscribes again with its own label: the user's name stays.
        (_, JsonElement again) = await UsersApiTests.ReadAsync(await userf.PostAsJsonAsync(Devices, body));
        Assert.Equal("Kitchen iPad", again.GetProperty("label").GetString());

        // Not Userf's to name for the admin: as if it were not there. An empty name is 422.
        (HttpStatusCode others, _) = await UsersApiTests.ReadAsync(await host.Client.PatchAsJsonAsync($"{Devices}/{id}", new { label = "Mine now" }));
        Assert.Equal(HttpStatusCode.NotFound, others);
        (HttpStatusCode empty, _) = await UsersApiTests.ReadAsync(await userf.PatchAsJsonAsync($"{Devices}/{id}", new { label = "  " }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty);

        Assert.Single(await AuditHooksTests.FlushAuditAsync(host), row => row.Action == AuditActions.DeliveryChanged && row.Description == "Userf renamed a push device.");
    }

    [Fact]
    public async Task The_notice_log_says_what_the_delivery_settings_did_with_each_notice()
    {
        await using ControlHostFixture host = await StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Bullseye.Control.Domain.Access.Role.Admin).Id;
        Assert.True(host.Services.GetRequiredService<NoticeLogStore>().Begin(new NoticeLogRow(host.Time.GetUtcNow(), admin, "s1", "f1", 1, "e1", "start",
            "onvif_profile_t.tamper", "push", Bullseye.Control.Domain.Notifications.NoticeLevel.Normal, DeliveryStates.Skipped,
            Bullseye.Control.Domain.Notifications.NoticeDelivery.Held)));

        (HttpStatusCode status, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notice-log"));

        Assert.Equal(HttpStatusCode.OK, status);
        JsonElement row = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(("skipped", "held"), (row.GetProperty("result").GetString(), row.GetProperty("delivery").GetString()));
    }

    [Fact]
    public async Task An_admin_reads_another_users_delivery_and_a_viewer_reads_no_ones()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpClient userf, string veraId) = await VeraAsync(host);
        await userf.PutAsJsonAsync(Delivery, new { quietHours = AllQuiet });
        await userf.PutAsJsonAsync(Email, new { email = "userf@example.com" });

        (HttpStatusCode status, JsonElement read) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/users/{veraId}/delivery"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(AllQuiet, read.GetProperty("delivery").GetProperty("quietHours").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("userf@example.com", read.GetProperty("email").GetString());
        Assert.Empty(read.GetProperty("devices").EnumerateArray());

        (HttpStatusCode refused, _) = await UsersApiTests.ReadAsync(await userf.GetAsync($"api/v1/users/{veraId}/delivery"));
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        (HttpStatusCode missing, _) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/users/nobody/delivery"));
        Assert.Equal(HttpStatusCode.NotFound, missing);
    }
}
