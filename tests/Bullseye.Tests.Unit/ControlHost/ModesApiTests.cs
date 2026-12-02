using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>/api/v1/modes</c> (2026-11-23): any signed-in user reads the mode; whoever holds SwitchMode (admins) switches it; admins alone save
/// the schedule. The server stamps a switch's time.
/// </summary>
public sealed class ModesApiTests
{
    private const string Modes = "api/v1/modes";
    private const string Active = "api/v1/modes/active";
    private const string Schedule = "api/v1/modes/schedule";

    private static readonly string[] OneHour = ["home"];

    private static async Task<HttpClient> ViewerAsync(ControlHostFixture host)
    {
        await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "Userf",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient client = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(client, "Userf");
        return client;
    }

    [Fact]
    public async Task A_server_moved_to_subscriptions_before_modes_gets_the_mode_changed_filter_once()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        ControlDatabase database = host.Services.GetRequiredService<ControlDatabase>();
        string id = Bullseye.Control.Domain.Notifications.SystemFilters.IdOf("mode_changed");
        Assert.Contains(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Id == id);
        database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            // As a server that moved before the row existed: the guard that keeps system filters is set aside to take this one away.
            command.CommandText = "DROP TRIGGER filters_system_stay; DELETE FROM filters WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery();
        });
        var step = new ModeSystemFilter(database, host.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.True(step.Run());
        Assert.False(step.Run());
        Assert.Contains(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Id == id);
    }

    [Fact]
    public async Task A_switch_whose_hold_ended_is_no_longer_shown()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        string[] hours = [.. Enumerable.Range(0, 168).Select(i => i % 24 is >= 18 and < 22 ? "away" : "home")];
        await host.Client.PutAsJsonAsync(Schedule, new { hours });
        (_, JsonElement switched) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Active, new { mode = "away", hold = "schedule" }));
        Assert.Equal(JsonValueKind.Object, switched.GetProperty("manual").ValueKind);

        DateTimeOffset until = switched.GetProperty("active").GetProperty("until").GetDateTimeOffset();
        host.Time.Advance(until - host.Time.GetUtcNow());
        (_, JsonElement after) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Modes));

        Assert.Equal("schedule", after.GetProperty("active").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("manual").ValueKind);
    }

    [Fact]
    public async Task GetModesShape()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient userf = await ViewerAsync(host);

        (HttpStatusCode status, JsonElement modes) = await UsersApiTests.ReadAsync(await userf.GetAsync(Modes));

        Assert.Equal(HttpStatusCode.OK, status);
        JsonElement active = modes.GetProperty("active");
        Assert.Equal("home", active.GetProperty("mode").GetString());
        Assert.Equal("schedule", active.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, active.GetProperty("until").ValueKind);
        Assert.Equal(["home", "away"], modes.GetProperty("modes").EnumerateArray().Select(mode => mode.GetProperty("id").GetString()));
        Assert.All(modes.GetProperty("modes").EnumerateArray(), mode => Assert.True(mode.GetProperty("builtIn").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, modes.GetProperty("schedule").ValueKind);
        Assert.Equal(JsonValueKind.Null, modes.GetProperty("manual").ValueKind);
        Assert.Equal(JsonValueKind.Null, modes.GetProperty("nextChange").ValueKind);
    }

    [Fact]
    public async Task PutActiveNeedsSwitchMode()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient userf = await ViewerAsync(host);

        (HttpStatusCode refused, _) = await UsersApiTests.ReadAsync(await userf.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));
        (HttpStatusCode refusedBack, _) = await UsersApiTests.ReadAsync(await userf.DeleteAsync(Active));
        (HttpStatusCode refusedSchedule, _) = await UsersApiTests.ReadAsync(await userf.PutAsJsonAsync(Schedule, new { hours = (string[]?)null }));

        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Equal(HttpStatusCode.Forbidden, refusedBack);
        Assert.Equal(HttpStatusCode.Forbidden, refusedSchedule);

        (HttpStatusCode status, JsonElement switched) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("away", switched.GetProperty("active").GetProperty("mode").GetString());
        Assert.Equal("manual_held", switched.GetProperty("active").GetProperty("reason").GetString());
        JsonElement manual = switched.GetProperty("manual");
        Assert.Equal("indefinite", manual.GetProperty("hold").GetString());
        Assert.Equal("admin", manual.GetProperty("by").GetProperty("name").GetString());

        (HttpStatusCode back, JsonElement after) = await UsersApiTests.ReadAsync(await host.Client.DeleteAsync(Active));
        Assert.Equal(HttpStatusCode.OK, back);
        Assert.Equal("home", after.GetProperty("active").GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("manual").ValueKind);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Equal(2, rows.Count(row => row.Action == AuditActions.SwitchedMode));
        IReadOnlyList<BoxEvent> logged = host.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.ModeChanged, null, null, 10));
        Assert.Equal(
            ["Away, switched by admin, until changed.", "Home, by the schedule, after admin went back to it."],
            logged.Select(e => e.Message).Order(StringComparer.Ordinal));
        Assert.All(logged, e => Assert.DoesNotContain("·", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSessionListsSwitchModeForAdminsOnly()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient userf = await ViewerAsync(host);

        (_, JsonElement admin) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/session"));
        (_, JsonElement viewer) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/session"));

        Assert.Contains("switchMode", admin.GetProperty("me").GetProperty("permissions").EnumerateArray().Select(item => item.GetString()));
        Assert.DoesNotContain("switchMode", viewer.GetProperty("me").GetProperty("permissions").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task PutActiveStampsServerTime()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode withTime, _) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Active, new { mode = "away", hold = "schedule", setAt = "2026-01-01T00:00:00Z" }));
        Assert.Equal(HttpStatusCode.BadRequest, withTime);

        (HttpStatusCode status, JsonElement switched) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Active, new { mode = "away" }));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(host.Time.GetUtcNow(), switched.GetProperty("manual").GetProperty("setAt").GetDateTimeOffset());
        Assert.Equal("schedule", switched.GetProperty("manual").GetProperty("hold").GetString());
        Assert.Equal("manual_no_scheduled_change", switched.GetProperty("active").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task PutActiveRejectsUnknownModeAndHold()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Active, new { mode = "night", hold = "forever" }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(["mode", "hold"], problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
    }

    [Fact]
    public async Task PutScheduleRejectsUnknownMode()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        string[] hours = [.. Enumerable.Repeat("home", 168)];
        hours[5] = "night";

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Schedule, new { hours }));
        (HttpStatusCode short_, _) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Schedule, new { hours = OneHour }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("hours[5]", Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, short_);
        Assert.Null(host.Services.GetRequiredService<ModeStore>().Read().Schedule);
    }

    [Fact]
    public async Task PutScheduleSavesAndAnswersTheNextChange()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        // Away from 18:00 every day, on the server's clock; the fixture's clock is Tuesday 13 October, 08:00 UTC.
        string[] hours = [.. Enumerable.Range(0, 168).Select(i => i % 24 is >= 18 and < 22 ? "away" : "home")];
        (HttpStatusCode status, JsonElement saved) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Schedule, new { hours }));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(hours, saved.GetProperty("schedule").EnumerateArray().Select(item => item.GetString()));
        TimeZoneInfo zone = host.Services.GetRequiredService<ModeClock>().TimeZone;
        DateTimeOffset next = saved.GetProperty("nextChange").GetDateTimeOffset();
        Assert.Equal(new DateTime(2026, 10, 13, 18, 0, 0), TimeZoneInfo.ConvertTime(next, zone).DateTime);

        (HttpStatusCode cleared, JsonElement none) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Schedule, new { hours = (string[]?)null }));
        Assert.Equal(HttpStatusCode.OK, cleared);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("schedule").ValueKind);
    }
}
