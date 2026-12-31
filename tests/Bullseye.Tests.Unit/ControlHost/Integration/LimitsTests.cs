using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;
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

    private static async Task<int> TooManyPicturesAsync(HttpResponseMessage answer)
    {
        string? retryAfter = answer.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values) ? values.Single() : null;
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(answer);
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyPictures), (status, problem.GetProperty("type").GetString()));
        return int.Parse(Assert.IsType<string>(retryAfter), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    /// <summary>The picture of a camera, of a moment of its own for each <paramref name="n"/>.</summary>
    private static string PictureAt(int n) => $"{Root}/cameras/{One}/image?at=2026-10-01T08:00:{n:00}Z";

    /// <summary>The same moment of the same camera, as the app asks for it.</summary>
    private static string InTheApp(int n) => $"api/v1/devices/{One}/footage/still?at={new DateTimeOffset(2026, 10, 1, 8, 0, n, TimeSpan.Zero).ToUnixTimeMilliseconds()}";

    [Fact]
    public async Task A_third_picture_at_once_is_429_whichever_token_asks_and_a_person_still_gets_theirs()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        await world.Host.SignInAsync();
        HttpClient one = world.Program(TokenRights.Read | TokenRights.Images), other = world.Program(TokenRights.Read | TokenRights.Images);
        TaskCompletionSource held = world.Hold();
        Task<HttpResponseMessage> first = one.GetAsync(PictureAt(1));
        await ClockRig.UntilAsync(() => world.Encoder.Active == 1);
        Task<HttpResponseMessage> second = other.GetAsync(PictureAt(2));
        await ClockRig.UntilAsync(() => world.Pictures.Asked == 2);

        Assert.True(await TooManyPicturesAsync(await one.GetAsync(PictureAt(3))) > 0);
        Assert.True(await TooManyPicturesAsync(await other.GetAsync(PictureAt(3))) > 0);

        // A person's picture does not count with them, not even the one a program is waiting for.
        world.Encoder.Hold = null;
        Assert.Equal(HttpStatusCode.OK, (await world.Host.Client.GetAsync(InTheApp(2)).WaitAsync(TimeSpan.FromSeconds(30))).StatusCode);

        held.SetResult();
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), ((await first).StatusCode, (await second).StatusCode));
        Assert.Equal(HttpStatusCode.OK, (await one.GetAsync(PictureAt(3))).StatusCode);
        Assert.Equal(0, world.Pictures.Asked);
    }

    [Fact]
    public async Task Programs_never_hold_the_encoders_last_place_and_do_not_wait_in_its_line()
    {
        // A clock for the line alone: the other services of the host start and end timers on theirs whenever they come to it.
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        await using IntegrationWorld world = await StartWithPicturesAsync(services => services.AddSingleton(host => ActivatorUtilities.CreateInstance<ProgramPictures>(host, clock)));
        await world.Host.SignInAsync();
        world.Limit(images: 8);
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        TaskCompletionSource held = world.Hold();
        Task<HttpResponseMessage>[] asked = [.. Enumerable.Range(0, 8).Select(n => program.GetAsync(PictureAt(n)))];
        await ClockRig.UntilAsync(() => world.Encoder.Active == ProgramPictures.PlacesToMake && world.Pictures.Waiting == 8 - ProgramPictures.PlacesToMake);

        // All of them ask, and the encoder knows of its share alone.
        Assert.InRange(ProgramPictures.PlacesToMake, 1, FfmpegStillEncoder.MaxRuns - 1);
        Assert.Equal(ProgramPictures.PlacesToMake, world.Encoder.Calls);
        world.Encoder.Hold = null;
        Assert.Equal(HttpStatusCode.OK, (await world.Host.Client.GetAsync(InTheApp(1)).WaitAsync(TimeSpan.FromSeconds(30))).StatusCode);

        // Nor does a person wait for a program that is having the very same picture made.
        StillService stills = world.Host.Services.GetRequiredService<StillService>();
        for (int n = 0; n < 8; n++)
        {
            long at = new DateTimeOffset(2026, 10, 1, 8, 0, n, TimeSpan.Zero).ToUnixTimeMilliseconds();
            Assert.IsType<StillResult.Picture>(await stills.GetAsync("a person", One, "sub", at, StillWidths.Large, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        }

        // Those that found no place are told so in a moment, and do not wait without end.
        Assert.Equal(8 - ProgramPictures.PlacesToMake, clock.ActiveTimers);
        clock.Advance(FfmpegStillEncoder.WaitForPlace);
        await ClockRig.UntilAsync(() => asked.Count(each => each.IsCompleted) == 8 - ProgramPictures.PlacesToMake);
        foreach (Task<HttpResponseMessage> refused in asked.Where(each => each.IsCompleted))
        {
            Assert.True(await TooManyPicturesAsync(await refused) > 0);
        }

        // One that is given a place leaves its timer before it is due, so it has to be ended: those above ran out by themselves.
        Task<HttpResponseMessage> next = program.GetAsync(PictureAt(8));
        await ClockRig.UntilAsync(() => world.Pictures.Waiting == 1);
        held.SetResult();
        HttpResponseMessage[] answers = await Task.WhenAll(asked);
        Assert.Equal(ProgramPictures.PlacesToMake, answers.Count(answer => answer.StatusCode == HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.OK, (await next).StatusCode);
        Assert.True(clock.ActiveTimers == 0, "A wait that is over left its timer.");
    }

    [Fact]
    public async Task Programs_read_the_slice_of_one_picture_at_a_time_and_a_refused_one_reads_no_slice()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        world.Limit(images: 8);
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        TaskCompletionSource held = world.Hold();
        Task<HttpResponseMessage>[] asked = [.. Enumerable.Range(0, 8).Select(n => program.GetAsync(PictureAt(n)))];
        await ClockRig.UntilAsync(() => world.Encoder.Active == ProgramPictures.PlacesToMake && world.Pictures.Waiting == 8 - ProgramPictures.PlacesToMake);
        Assert.Equal(ProgramPictures.PlacesToMake, SlicesRead());

        world.Host.Time.Advance(FfmpegStillEncoder.WaitForPlace);
        await ClockRig.UntilAsync(() => asked.Count(each => each.IsCompleted) == 8 - ProgramPictures.PlacesToMake);
        foreach (Task<HttpResponseMessage> refused in asked.Where(each => each.IsCompleted))
        {
            await TooManyPicturesAsync(await refused);
        }

        held.SetResult();
        await Task.WhenAll(asked);
        Assert.Equal(ProgramPictures.PlacesToMake, SlicesRead());

        // The place is given back: the next picture is read and made.
        Assert.Equal(HttpStatusCode.OK, (await program.GetAsync(PictureAt(20))).StatusCode);
        Assert.Equal(ProgramPictures.PlacesToMake + 1, SlicesRead());

        // The slices alone. Where the keyframe is, is asked for every picture, without a place too, and that may take a read of its own.
        int SlicesRead() => world.Host.Media.StillRequests.ToArray().Count(request => !request.Head);
    }

    [Fact]
    public async Task The_limits_are_those_of_the_last_save_from_the_moment_it_is_stored()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        SettingsStore settings = world.Host.Services.GetRequiredService<SettingsStore>();
        Func<ProgramLimits>? limits = null;
        var seen = new List<int>();

        // Told of each save before whoever follows the settings from now on.
        settings.Changed += () => seen.Add(limits!().RequestsPerMinute);
        limits = ProgramLimits.Follow(settings);
        Assert.Equal(120, limits().RequestsPerMinute);

        world.Limit(requests: 10);
        world.Limit(requests: 20);

        Assert.Equal([10, 20], seen);
        Assert.Equal(20, limits().RequestsPerMinute);
    }

    [Fact]
    public async Task A_picture_that_is_ready_does_not_wait_for_one_that_is_being_made()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        Assert.Equal(HttpStatusCode.OK, (await program.GetAsync(PictureAt(1))).StatusCode);
        TaskCompletionSource held = world.Hold();
        Task<HttpResponseMessage> making = program.GetAsync(PictureAt(2));
        await ClockRig.UntilAsync(() => world.Encoder.Active == 1);

        Assert.Equal(HttpStatusCode.OK, (await program.GetAsync(PictureAt(1)).WaitAsync(TimeSpan.FromSeconds(30))).StatusCode);

        held.SetResult();
        Assert.Equal(HttpStatusCode.OK, (await making).StatusCode);
    }

    [Fact]
    public async Task A_program_that_hangs_up_keeps_its_place_until_the_picture_is_done_and_the_limit_follows_the_setting()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        world.Limit(images: 1);
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        TaskCompletionSource held = world.Hold();
        using var gone = new CancellationTokenSource();
        Task<HttpResponseMessage> left = program.GetAsync(PictureAt(1), gone.Token);
        await ClockRig.UntilAsync(() => world.Encoder.Active == 1);
        await gone.CancelAsync();

        await TooManyPicturesAsync(await program.GetAsync(PictureAt(2)));
        held.SetResult();

        // The test server tells the program so only now.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        await ClockRig.UntilAsync(() => world.Pictures.Asked == 0);
        Assert.Equal(HttpStatusCode.OK, (await program.GetAsync(PictureAt(2))).StatusCode);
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
