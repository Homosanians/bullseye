using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The warning before an access token expires: one open event per token from 14 days before its end, over once the token is given more time,
/// revoked, replaced or has expired. A pass is run by hand, so nothing races the test; one test runs the real loop in the host.
/// </summary>
public sealed class TokenExpiryWatchTests
{
    private static readonly DateTimeOffset Start = LogsHarness.Start;

    private sealed class Rig : IDisposable
    {
        private readonly LogsHarness _logs = new();
        private readonly ControlDatabase _database;
        private readonly string _admin;

        public Rig()
        {
            _database = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
            _admin = new AccountStore(_database, _logs.Time, _logs.Meter, 1_000).CreateFirstAdmin("Ann", "a-long-enough-password")!.Id;
            Tokens = new AccessTokens(_database, _logs.Time);
            Watch = NewWatch(_logs.Open);
        }

        public AccessTokens Tokens { get; }

        public TokenExpiryWatch Watch { get; private set; }

        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

        public ManualTimeProvider Time => _logs.Time;

        public (AccessToken Token, string Key) Make(string name, DateTimeOffset? expires) =>
            Tokens.Create(name, TokenRights.SeeMode, null, expires, _admin, "Ann", out _)!.Value;

        public AccessToken Replace(AccessToken old) =>
            Tokens.Replace(old.Id, old.Name, TokenRights.SeeMode, null, null, stopNow: false, _admin, "Ann", out _)!.Token;

        /// <summary>One look, then every warning there has been, oldest first.</summary>
        public BoxEvent[] Pass()
        {
            Watch.Pass();
            return [.. _logs.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.AccessTokenExpiring, null, null, 100)).Reverse()];
        }

        /// <summary>What a restart leaves: the log, and nothing that was in memory.</summary>
        public void Restart() => Watch = NewWatch(new OpenEvents(_logs.Events, _logs.Bus, _logs.Time, _logs.Loggers));

        public void Dispose()
        {
            _database.Dispose();
            _logs.Dispose();
        }

        private TokenExpiryWatch NewWatch(OpenEvents events) => new(Tokens, events, () => Zone, _logs.Time, _logs.Loggers);
    }

    [Theory]
    [InlineData("extend")]
    [InlineData("no end")]
    [InlineData("revoke")]
    [InlineData("replace")]
    public void A_token_that_ends_within_14_days_opens_one_event_and_extending_or_revoking_ends_it(string how)
    {
        using var rig = new Rig();
        (AccessToken token, string key) = rig.Make("Dashboard", Start.AddDays(30));

        rig.Time.Advance(TimeSpan.FromDays(16) - TimeSpan.FromTicks(1));
        Assert.Empty(rig.Pass());
        rig.Time.Advance(TimeSpan.FromTicks(1));
        BoxEvent opened = Assert.Single(rig.Pass());
        Assert.Equal(("access_token_expiring", (string?)null, EventSeverity.Info, (DateTimeOffset?)null), (opened.Kind, opened.CameraId, opened.Severity, opened.EndUtc));
        Assert.Equal("The access token Dashboard stops working on 23 November 2026.", opened.Message);
        Assert.DoesNotContain(key, opened.Message + JsonSerializer.Serialize(opened.Data), StringComparison.Ordinal);

        rig.Time.Advance(TimeSpan.FromDays(3));
        Assert.Equal(opened, Assert.Single(rig.Pass()) with { Data = opened.Data });

        switch (how)
        {
            case "extend":
                rig.Tokens.Extend(token.Id, rig.Time.GetUtcNow().AddDays(30));
                break;
            case "no end":
                rig.Tokens.Extend(token.Id, null);
                break;
            case "revoke":
                rig.Tokens.Revoke(token.Id);
                break;
            default:
                rig.Replace(token);
                break;
        }

        Assert.Equal(rig.Time.GetUtcNow(), Assert.Single(rig.Pass()).EndUtc);
    }

    [Fact]
    public void A_warning_ends_when_its_token_does()
    {
        using var rig = new Rig();
        rig.Make("Dashboard", Start.AddDays(10));
        Assert.Null(Assert.Single(rig.Pass()).EndUtc);

        // Bullseye was off as it expired: the warning ends where the token did.
        rig.Time.Advance(TimeSpan.FromDays(12));
        rig.Restart();
        Assert.Equal(Start.AddDays(10), Assert.Single(rig.Pass()).EndUtc);
        Assert.Single(rig.Pass());
    }

    [Fact]
    public void A_token_without_an_end_or_with_a_chosen_one_is_not_warned_of()
    {
        using var rig = new Rig();
        rig.Make("For good", null);
        rig.Replace(rig.Make("Dashboard", Start.AddDays(60)).Token);

        Assert.Empty(rig.Pass());
        rig.Time.Advance(TimeSpan.FromDays(2));
        Assert.Empty(rig.Pass());
    }

    [Fact]
    public void A_replaced_token_given_more_time_is_warned_of_again()
    {
        using var rig = new Rig();
        (AccessToken old, _) = rig.Make("Dashboard", null);
        rig.Replace(old);
        rig.Tokens.Extend(old.Id, Start.AddDays(30));
        Assert.Empty(rig.Pass());

        rig.Time.Advance(TimeSpan.FromDays(16));

        Assert.Equal("The access token Dashboard (old) stops working on 23 November 2026.", Assert.Single(rig.Pass()).Message);
    }

    [Fact]
    public void Each_token_has_a_warning_of_its_own()
    {
        using var rig = new Rig();
        (AccessToken first, _) = rig.Make("Dashboard", Start.AddDays(10));
        rig.Make("Door keypad", Start.AddDays(12));

        Assert.Equal(2, rig.Pass().Count(e => e.EndUtc is null));
        rig.Tokens.Revoke(first.Id);

        Assert.Equal("The access token Door keypad stops working on 5 November 2026.", Assert.Single(rig.Pass(), e => e.EndUtc is null).Message);
    }

    [Fact]
    public void A_restart_opens_no_second_warning()
    {
        using var rig = new Rig();
        (AccessToken token, _) = rig.Make("Dashboard", Start.AddDays(10));
        string id = Assert.Single(rig.Pass()).Id;

        rig.Restart();
        Assert.Equal(id, Assert.Single(rig.Pass()).Id);

        // Revoked while Bullseye was off: the next look ends it.
        rig.Tokens.Revoke(token.Id);
        rig.Restart();
        Assert.NotNull(Assert.Single(rig.Pass()).EndUtc);
    }

    [Fact]
    public void The_day_is_the_one_on_the_servers_clock()
    {
        using var rig = new Rig { Zone = TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(3), "ahead", "ahead") };
        rig.Make("Dashboard", new DateTimeOffset(2026, 10, 31, 22, 30, 0, TimeSpan.Zero));

        Assert.Equal("The access token Dashboard stops working on 1 November 2026.", Assert.Single(rig.Pass()).Message);
    }

    [Fact]
    public async Task The_running_server_warns_administrators_alone_and_stops_as_soon_as_the_token_has_more_time()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddHostedService<LogServices>());
        await UsersApiTests.SignInAdminAsync(host);
        await UsersApiTests.CreateAsync(host.Client, new { name = "Vera", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient vera = host.NewBrowser(IPAddress.Parse("192.0.2.40"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(vera, "Vera");
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        AccessTokens tokens = host.Services.GetRequiredService<AccessTokens>();
        string id = tokens.Create("Dashboard", TokenRights.SeeMode, null, null, admin.Id, admin.Name, out _)!.Value.Token.Id;

        // No clock is moved: being told of the new end is what makes it look.
        tokens.Extend(id, host.Time.GetUtcNow().AddDays(10));
        OpenEvents open = host.Services.GetRequiredService<OpenEvents>();
        await UntilAsync(() => open.OpenOf(EventSources.System, SystemEventKinds.AccessTokenExpiring).Count == 1);

        foreach (string route in new[] { "api/v1/events", "api/v1/health/problems" })
        {
            Assert.Contains("The access token Dashboard stops working on", await (await host.Client.GetAsync(route)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.DoesNotContain("Dashboard", await (await vera.GetAsync(route)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"api/v1/access-tokens/{id}/expiry", new { expiresInDays = 30 })).StatusCode);
        await UntilAsync(() => open.OpenOf(EventSources.System, SystemEventKinds.AccessTokenExpiring).Count == 0);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }
}
