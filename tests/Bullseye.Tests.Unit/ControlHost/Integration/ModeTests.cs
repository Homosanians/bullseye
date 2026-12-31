using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>The mode, as a program sees and switches it.</summary>
public sealed class ModeTests
{
    private const string Address = Root + "/mode";

    /// <summary>Away from 18:00 to 22:00 every day, on the server's clock; the world begins at 08:00 UTC.</summary>
    private static readonly string[] Evenings = [.. Enumerable.Range(0, 168).Select(hour => hour % 24 is >= 18 and < 22 ? "away" : "home")];

    private static async Task<(string? Mode, DateTimeOffset? Until, bool Manual)> OkAsync(HttpResponseMessage response)
    {
        (HttpStatusCode status, JsonElement answer) = await UsersApiTests.ReadAsync(response);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["mode", "until", "manual"], answer.EnumerateObject().Select(property => property.Name));
        JsonElement until = answer.GetProperty("until");
        return (answer.GetProperty("mode").GetString(), until.ValueKind == JsonValueKind.Null ? null : until.GetDateTimeOffset(), answer.GetProperty("manual").GetBoolean());
    }

    [Fact]
    public async Task A_program_reads_and_switches_the_mode_and_gives_it_back_to_the_schedule()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        ModeClock clock = world.Host.Services.GetRequiredService<ModeClock>();
        HttpClient program = world.Program(TokenRights.SeeMode | TokenRights.SwitchMode);

        // No schedule: home, and nothing will change it.
        Assert.Equal(("home", null, false), await OkAsync(await program.GetAsync(Address)));
        Assert.Equal(("away", null, true), await OkAsync(await program.PutAsJsonAsync(Address, new { mode = "away" })));
        Assert.Equal(("home", null, false), await OkAsync(await program.DeleteAsync(Address)));

        await world.Host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await world.Host.Client.PutAsJsonAsync("api/v1/modes/schedule", new { hours = Evenings })).StatusCode);
        DateTimeOffset evening = clock.NextScheduledChange()!.Value;
        Assert.Equal(("home", evening, false), await OkAsync(await program.GetAsync(Address)));
        Assert.Equal(("away", evening, true), await OkAsync(await program.PutAsJsonAsync(Address, new { mode = "away", hold = "schedule" })));
        Assert.Equal(("away", null, true), await OkAsync(await program.PutAsJsonAsync(Address, new { mode = "away", hold = "indefinite" })));
        Assert.Equal(("away", null, true), await OkAsync(await program.GetAsync(Address)));
        Assert.Equal("away", clock.Current.Mode);
        Assert.Equal(("home", evening, false), await OkAsync(await program.DeleteAsync(Address)));

        world.Host.Time.Advance(evening - world.Host.Time.GetUtcNow());
        (string? mode, DateTimeOffset? until, bool manual) = await OkAsync(await program.GetAsync(Address));
        Assert.Equal(("away", evening.AddHours(4), false), (mode, until, manual));
    }

    [Fact]
    public async Task The_answer_never_says_who_switched_it()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        await world.Host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await world.Host.Client.PutAsJsonAsync("api/v1/modes/active", new { mode = "away", hold = "indefinite" })).StatusCode);
        (AccessToken token, string key) = world.Token(TokenRights.SeeMode | TokenRights.SwitchMode);
        HttpClient other = world.Program(TokenRights.SeeMode | TokenRights.SwitchMode);
        HttpClient program = world.Program(key);

        string afterAPerson = await (await other.GetAsync(Address)).Content.ReadAsStringAsync();
        string switched = await (await program.PutAsJsonAsync(Address, new { mode = "home", hold = "indefinite" })).Content.ReadAsStringAsync();
        string afterAProgram = await (await other.GetAsync(Address)).Content.ReadAsStringAsync();

        Assert.Equal("""{"mode":"away","until":null,"manual":true}""", afterAPerson);
        Assert.Equal("""{"mode":"home","until":null,"manual":true}""", switched);
        Assert.Equal(switched, afterAProgram);
        Assert.All([afterAPerson, afterAProgram], answer => Assert.DoesNotContain(token.Name, answer, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_switch_is_audited_as_on_the_older_addresses()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        await AuditHooksTests.StartAuditAsync(world.Host);
        (AccessToken token, string key) = world.Token(TokenRights.SeeMode | TokenRights.SwitchMode);
        HttpClient program = world.Program(key);

        Assert.Equal(HttpStatusCode.OK, (await program.PutAsJsonAsync(Address, new { mode = "away", hold = "indefinite" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await program.DeleteAsync(Address)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await program.PutAsJsonAsync("api/v1/modes/active", new { mode = "away", hold = "indefinite" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await program.DeleteAsync("api/v1/modes/active")).StatusCode);

        StoredAudit[] rows = [.. (await AuditHooksTests.FlushAuditAsync(world.Host)).Where(row => row.Action == AuditActions.SwitchedMode).OrderBy(row => row.Id)];
        Assert.Equal(4, rows.Length);
        Assert.All(rows, row => Assert.Equal(("token", token.Id, token.Name), (row.ActorKind, row.ActorId, row.ActorName)));
        Assert.Equal([rows[0].Description, rows[1].Description], [rows[2].Description, rows[3].Description]);
        Assert.Equal(rows[0].SourceAddress, rows[2].SourceAddress);
    }

    [Fact]
    public async Task What_is_no_switch_changes_nothing()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.SeeMode | TokenRights.SwitchMode);

        foreach ((object body, string field) in new (object, string)[] { (new { }, "mode"), (new { mode = "holiday" }, "mode"), (new { mode = "away", hold = "an hour" }, "hold") })
        {
            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await program.PutAsJsonAsync(Address, body));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
            Assert.Equal([field], problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await program.PutAsJsonAsync(Address, new { mode = "away", until = "2026-01-01T00:00:00Z" })).StatusCode);
        Assert.Equal("home", world.Host.Services.GetRequiredService<ModeClock>().Current.Mode);
    }

    [Fact]
    public async Task A_token_that_only_sees_the_mode_does_not_switch_it()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient panel = world.Program(TokenRights.SeeMode);

        Assert.Equal(HttpStatusCode.OK, (await panel.GetAsync(Address)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await panel.PutAsJsonAsync(Address, new { mode = "away" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await panel.DeleteAsync(Address)).StatusCode);
        Assert.Equal("home", world.Host.Services.GetRequiredService<ModeClock>().Current.Mode);
    }
}
