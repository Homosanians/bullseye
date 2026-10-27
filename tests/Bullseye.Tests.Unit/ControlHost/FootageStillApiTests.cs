using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The still route against the in-memory host, the fake media core and a fake encoder.</summary>
public sealed class FootageStillApiTests
{
    private const long Moment = 1_791_878_403_500;
    private const long Keyframe = 1_791_878_402_000;
    private const string Path = "api/v1/devices/gate/footage/still?at=1791878403500&stream=sub";

    private static async Task<ControlHostFixture> HostAsync()
    {
        var encoder = new FakeStillEncoder();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<IStillEncoder>(encoder));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        host.Media.Still = StillAnswers.KeyframeAt(Keyframe);
        return host;
    }

    private static FakeStillEncoder EncoderOf(ControlHostFixture host) => (FakeStillEncoder)host.Services.GetRequiredService<IStillEncoder>();

    private static async Task<JsonElement> ProblemOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task The_answer_is_a_jpeg_with_only_the_still_headers()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FakeStillEncoder.Picture, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(FakeStillEncoder.Picture.Length, response.Content.Headers.ContentLength);
        Assert.Equal(Keyframe.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-Bullseye-Still-At")));
        Assert.Equal("private, max-age=3600", response.Headers.NonValidated["Cache-Control"].ToString());

        // Nothing of the media core's answer is passed on: no range, no tag, and no header of ours but the keyframe's time (the host-wide security headers apart).
        Assert.Null(response.Headers.ETag);
        Assert.Empty(response.Headers.AcceptRanges);
        string[] names = [.. response.Headers.Select(header => header.Key).Where(name => name.StartsWith("X-", StringComparison.OrdinalIgnoreCase) && name is not ("X-Content-Type-Options" or "X-Frame-Options"))];
        Assert.Equal(["X-Bullseye-Still-At"], names);
    }

    [Fact]
    public async Task The_stream_is_sub_unless_the_request_says_main()
    {
        await using ControlHostFixture host = await HostAsync();
        var asked = new List<string>();
        host.Media.Still = (_, stream, _, head) =>
        {
            asked.Add(stream);
            return head ? StillAnswers.Place(Keyframe) : StillAnswers.Bytes(Keyframe);
        };

        (await host.Client.GetAsync("api/v1/devices/gate/footage/still?at=1791878403500")).Dispose();
        (await host.Client.GetAsync("api/v1/devices/gate/footage/still?at=1791878403500&stream=main")).Dispose();

        Assert.Equal(["sub", "sub", "main", "main"], asked);
    }

    [Fact]
    public async Task A_live_only_user_is_refused_the_still()
    {
        await using ControlHostFixture host = await HostAsync();
        using HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.31"), out _);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);

        using HttpResponseMessage response = await ben.GetAsync(Path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(host.Media.StillRequests);
    }

    [Fact]
    public async Task A_camera_out_of_scope_is_refused_like_a_recording()
    {
        await using ControlHostFixture host = await HostAsync();
        using HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"), out _);
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        using HttpResponseMessage still = await vic.GetAsync("api/v1/devices/yard/footage/still?at=1791878403500&stream=sub");
        using HttpResponseMessage recording = await vic.GetAsync("api/v1/devices/yard/recordings/sub/1791878403500.mp4");
        using HttpResponseMessage allowed = await vic.GetAsync(Path);

        Assert.Equal(recording.StatusCode, still.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(2, host.Media.StillRequests.Count);
    }

    [Fact]
    public async Task A_camera_that_does_not_exist_is_not_found()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/nowhere/footage/still?at=1791878403500&stream=sub");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(host.Media.StillRequests);
    }

    [Theory]
    [InlineData("at=1791878403500&stream=third")]
    [InlineData("at=1791878403500&stream=")]
    public async Task A_stream_other_than_main_or_sub_is_not_found(string query)
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/still?" + query);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(host.Media.StillRequests);
    }

    [Theory]
    [InlineData("stream=sub")]
    [InlineData("at=soon&stream=sub")]
    [InlineData("at=-5&stream=sub")]
    [InlineData("at=1.5&stream=sub")]
    public async Task A_moment_that_is_not_a_whole_number_is_unprocessable_on_at(string query)
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/still?" + query);
        JsonElement problem = await ProblemOf(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("at", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Empty(host.Media.StillRequests);
    }

    [Fact]
    public async Task A_fourth_still_at_once_for_one_session_is_429()
    {
        await using ControlHostFixture host = await HostAsync();
        FakeStillEncoder encoder = EncoderOf(host);
        // Each moment is its own keyframe here: asks for one keyframe at once share one run (single-flight), and this counts runs.
        host.Media.Still = (_, _, at, head) => head ? StillAnswers.Place(at) : StillAnswers.Bytes(at);
        encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new List<Task<HttpResponseMessage>>();
        for (int i = 0; i < StillRelayLimit.PerSession; i++)
        {
            running.Add(host.Client.GetAsync($"api/v1/devices/gate/footage/still?at={Moment + i}&stream=sub"));
        }

        Assert.True(SpinWait.SpinUntil(() => encoder.Active == StillRelayLimit.PerSession, TimeSpan.FromSeconds(10)), "three runs never began");

        using HttpResponseMessage fourth = await host.Client.GetAsync(Path);
        JsonElement problem = await ProblemOf(fourth);

        // Another session is not held to this one's count.
        using HttpClient other = host.NewBrowser();
        (await other.PostAsync("api/v1/session", JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }))).EnsureSuccessStatusCode();
        Task<HttpResponseMessage> others = other.GetAsync($"api/v1/devices/gate/footage/still?at={Moment + 10}&stream=sub");
        Assert.True(SpinWait.SpinUntil(() => encoder.Active == StillRelayLimit.PerSession + 1, TimeSpan.FromSeconds(10)), "the other session's run never began");

        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRecordings, "1"), (fourth.StatusCode, problem.GetProperty("type").GetString(), fourth.Headers.RetryAfter?.ToString()));

        // The three finish: their places are given back and the session is forgotten.
        encoder.Hold.SetResult();
        foreach (HttpResponseMessage response in await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            response.Dispose();
        }

        (await others).Dispose();
        using HttpResponseMessage again = await host.Client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(0, host.Services.GetRequiredService<StillRelayLimit>().Sessions);
    }

    [Fact]
    public async Task The_media_cores_503_becomes_429_with_retry_after()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.ServiceUnavailable);

        using HttpResponseMessage response = await host.Client.GetAsync(Path);
        JsonElement problem = await ProblemOf(response);

        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRecordings, "1"), (response.StatusCode, problem.GetProperty("type").GetString(), response.Headers.RetryAfter?.ToString()));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, HttpStatusCode.Conflict, Problems.StillNotYet)]
    [InlineData(HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, Problems.StillTooLarge)]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, Problems.NotFound)]
    public async Task The_media_cores_refusals_keep_their_status_and_name_their_problem(HttpStatusCode media, HttpStatusCode expected, string type)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Still = (_, _, _, _) => StillAnswers.Status(media);

        using HttpResponseMessage response = await host.Client.GetAsync(Path);
        JsonElement problem = await ProblemOf(response);

        Assert.Equal((expected, type), (response.StatusCode, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_failed_encoder_is_503_still_unavailable()
    {
        await using ControlHostFixture host = await HostAsync();
        FakeStillEncoder encoder = EncoderOf(host);
        encoder.Answer = new StillEncoding.Failed("exit");

        using HttpResponseMessage response = await host.Client.GetAsync(Path);
        JsonElement problem = await ProblemOf(response);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.StillUnavailable), (response.StatusCode, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_busy_encoder_is_429_with_retry_after()
    {
        await using ControlHostFixture host = await HostAsync();
        FakeStillEncoder encoder = EncoderOf(host);
        encoder.Answer = new StillEncoding.Busy();

        using HttpResponseMessage response = await host.Client.GetAsync(Path);

        Assert.Equal((HttpStatusCode.TooManyRequests, "1"), (response.StatusCode, response.Headers.RetryAfter?.ToString()));
    }

    [Fact]
    public async Task A_media_core_that_is_down_is_503_and_the_route_asks_with_a_recordings_ticket()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage ok = await host.Client.GetAsync(Path);
        Assert.True(host.Services.GetRequiredService<MediaTickets>().Signer.TryRead(host.Media.LastTicket, out MediaTicket? ticket));
        host.Media.Down = true;
        using HttpResponseMessage down = await host.Client.GetAsync(Path);

        Assert.Equal(("gate", "sub", MediaTicket.UseRecordings), (ticket.CameraId, ticket.Stream, ticket.Use));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
    }

    [Fact]
    public async Task The_route_states_view_recordings_and_carries_the_footage_mark()
    {
        await using ControlHostFixture host = await HostAsync();

        Microsoft.AspNetCore.Routing.RouteEndpoint route = RouteRequests.ApiRoutes(host).Single(candidate => RouteRequests.KeyOf(candidate) == "GET api/v1/devices/{id}/footage/still");

        Assert.Equal(AccessAction.ViewRecordings, route.Metadata.GetMetadata<Access.ActionMetadata>()?.Action);
        Assert.NotNull(route.Metadata.GetMetadata<Footage.ServesFootageMetadata>());
    }
}
