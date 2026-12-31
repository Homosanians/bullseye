using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Media;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>How much a program may ask for.</summary>
public sealed class LimitsTests
{
    private static async Task AskAsync(HttpClient program, int times, string path = "me", HttpStatusCode expected = HttpStatusCode.OK)
    {
        for (int n = 1; n <= times; n++)
        {
            using HttpResponseMessage answer = await program.GetAsync($"{Root}/{path}");
            Assert.Equal((path, n, expected), (path, n, answer.StatusCode));
        }
    }

    /// <summary>The next request is one too many.</summary>
    /// <returns>The seconds the program is told to wait.</returns>
    private static async Task<int> RefusedAsync(HttpClient program, int limit, string path = "me")
    {
        using HttpResponseMessage answer = await program.GetAsync($"{Root}/{path}");
        string? retryAfter = answer.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values) ? values.Single() : null;
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(answer);
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal(Problems.TooManyRequests, problem.GetProperty("type").GetString());
        Assert.Contains($" {limit.ToString(CultureInfo.InvariantCulture)} ", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        return int.Parse(Assert.IsType<string>(retryAfter), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Request_121_in_a_minute_is_429_and_says_when_to_go_on_and_another_token_is_not_affected()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.Read);
        HttpClient other = world.Program(TokenRights.Read);
        await AskAsync(program, 60);
        world.Host.Time.Advance(TimeSpan.FromSeconds(29.5));
        await AskAsync(program, 60);

        Assert.Equal(31, await RefusedAsync(program, 120));
        await AskAsync(other, 1);

        // The minute moves on: the first 60 are out of it, and the later ones are not.
        world.Host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await RefusedAsync(program, 120));
        world.Host.Time.Advance(TimeSpan.FromSeconds(1));
        await AskAsync(program, 60);
        Assert.Equal(29, await RefusedAsync(program, 120));
    }

    [Fact]
    public async Task A_program_that_keeps_asking_while_it_is_refused_still_gets_on_when_its_minute_is_over()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        world.Limit(requests: 10);
        HttpClient program = world.Program(TokenRights.Read);
        await AskAsync(program, 10);
        for (int second = 60; second > 0; second -= 10)
        {
            Assert.Equal(second, await RefusedAsync(program, 10));
            world.Host.Time.Advance(TimeSpan.FromSeconds(10));
        }

        await AskAsync(program, 10);
    }

    [Fact]
    public async Task What_a_token_has_no_right_to_and_what_is_not_there_count_and_the_older_addresses_of_the_mode_do_not()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        world.Limit(requests: 10);
        HttpClient blind = world.Program(TokenRights.SeeMode);
        await AskAsync(blind, 6, "events", HttpStatusCode.Forbidden);
        for (int n = 0; n < 20; n++)
        {
            Assert.Equal(HttpStatusCode.OK, (await blind.GetAsync("api/v1/modes")).StatusCode);
        }

        await AskAsync(blind, 4, "events", HttpStatusCode.Forbidden);
        await RefusedAsync(blind, 10, "events");
        Assert.Equal(HttpStatusCode.OK, (await blind.GetAsync("api/v1/modes")).StatusCode);

        HttpClient reader = world.Program(TokenRights.Read);
        await AskAsync(reader, 10, "events/no-such-event", HttpStatusCode.NotFound);
        await RefusedAsync(reader, 10);
    }

    [Fact]
    public async Task A_stream_counts_once_when_it_opens_however_much_it_tells()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        world.Limit(requests: 10);
        (_, string key) = world.Token(TokenRights.Read);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key);
        await stream.ToLiveAsync();
        for (int n = 1; n <= 20; n++)
        {
            Assert.Equal(world.Tell(world.Event(n)).Id, (await stream.NextAsync("event")).EventId());
        }

        HttpClient program = world.Program(key);
        await AskAsync(program, 9);
        await RefusedAsync(program, 10);
        (HttpStatusCode status, _, string body) = await ProgramStream.RefusedAsync(world, key);
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Contains(Problems.TooManyRequests, body, StringComparison.Ordinal);

        // The one that is open goes on.
        Assert.Equal(world.Tell(world.Event(30)).Id, (await stream.NextAsync("event")).EventId());
    }

    [Fact]
    public async Task An_edited_limit_holds_without_a_restart()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        await world.Host.SignInAsync();
        HttpClient program = world.Program(TokenRights.Read);
        await AskAsync(program, 5);
        world.Host.Time.Advance(TimeSpan.FromSeconds(20));
        await AskAsync(program, 15);

        // Lowered to fewer than were made: the wait is until fewer than that are left, not until the first is out.
        await SaveAsync(new Dictionary<string, object> { ["api.requests_per_minute"] = 10, ["api.streams_per_token"] = 1 });
        Assert.Equal(60, await RefusedAsync(program, 10));
        await SaveAsync(new Dictionary<string, object> { ["api.requests_per_minute"] = 21, ["api.streams_per_token"] = 1 });
        await AskAsync(program, 1);
        Assert.Equal(40, await RefusedAsync(program, 21));

        (_, string key) = world.Token(TokenRights.Read);
        using ProgramStream only = await ProgramStream.OpenAsync(world, key);
        await only.ToLiveAsync();
        (HttpStatusCode status, _, string body) = await ProgramStream.RefusedAsync(world, key);
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Contains(Problems.TooManyStreams, body, StringComparison.Ordinal);
        Assert.Contains(" at most 1 ", body, StringComparison.Ordinal);

        async Task SaveAsync(Dictionary<string, object> values)
        {
            using HttpResponseMessage saved = await world.Host.Client.PatchAsJsonAsync("api/v1/settings", new { values });
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task A_token_over_its_limit_is_in_the_log_once_a_minute_by_its_id()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        world.Limit(requests: 10);
        (AccessToken token, string key) = world.Token(TokenRights.Read);
        HttpClient program = world.Program(key);
        await AskAsync(program, 10);
        for (int n = 0; n < 5; n++)
        {
            await RefusedAsync(program, 10);
        }

        string line = Assert.Single(world.Host.Logs.Lines, line => line.Message.Contains("asks too often", StringComparison.Ordinal)).Message;
        Assert.Contains(token.Id, line, StringComparison.Ordinal);
        Assert.DoesNotContain(token.Name, line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_token_that_asks_for_nothing_any_more_is_forgotten()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var budget = new TokenBudget(() => new ProgramLimits(10, 2, 4), time);
        for (int n = 0; n < 100; n++)
        {
            Assert.Null(budget.Take($"token-{n}"));
        }

        Assert.Equal(100, budget.Tokens);
        time.Advance(TokenBudget.Window);
        Assert.Null(budget.Take("another"));
        Assert.Equal(1, budget.Tokens);
    }
}
