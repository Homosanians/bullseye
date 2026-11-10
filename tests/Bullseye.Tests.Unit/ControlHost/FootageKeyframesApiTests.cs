using System.Net;
using System.Net.Http.Headers;
using Bullseye.Contracts.Media;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The keyframe route (trick play) against the in-memory host and the fake media core: rights, limits and the relay.</summary>
public sealed class FootageKeyframesApiTests
{
    private const string Path = "api/v1/devices/gate/footage/keyframes?at=1791878403500,1791878407500";
    private static readonly byte[] Answer = [.. "BKF1"u8, KeyframeWire.End, 0, 0, 0, 1, 0];

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        host.Media.Keyframes = (_, _, _) => Ok();
        return host;
    }

    private static HttpResponseMessage Ok()
    {
        var content = new ByteArrayContent(Answer);
        content.Headers.ContentType = new MediaTypeHeaderValue(KeyframeWire.ContentType);
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return response;
    }

    [Fact]
    public async Task The_media_cores_answer_is_relayed_as_it_is_for_the_sub_stream_by_default()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(KeyframeWire.ContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Answer, await response.Content.ReadAsByteArrayAsync());
        (string stream, long[] moments) = Assert.Single(host.Media.KeyframeRequests);
        Assert.Equal("sub", stream);
        Assert.Equal([1_791_878_403_500L, 1_791_878_407_500L], moments);
    }

    [Fact]
    public async Task A_live_only_user_is_refused_and_the_media_core_is_not_asked()
    {
        await using ControlHostFixture host = await HostAsync();
        using HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.41"), out _);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);

        using HttpResponseMessage response = await ben.GetAsync(Path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(host.Media.KeyframeRequests);
    }

    [Fact]
    public async Task A_camera_out_of_scope_is_refused_like_a_recording()
    {
        await using ControlHostFixture host = await HostAsync();
        using HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.42"), out _);
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        using HttpResponseMessage keyframes = await vic.GetAsync("api/v1/devices/yard/footage/keyframes?at=1791878403500");
        using HttpResponseMessage recording = await vic.GetAsync("api/v1/devices/yard/recordings/sub/1791878403500.mp4");
        using HttpResponseMessage allowed = await vic.GetAsync(Path);

        Assert.Equal(recording.StatusCode, keyframes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Single(host.Media.KeyframeRequests);
    }

    [Theory]
    [InlineData("api/v1/devices/gate/footage/keyframes")]
    [InlineData("api/v1/devices/gate/footage/keyframes?at=12,x")]
    [InlineData("api/v1/devices/gate/footage/keyframes?at=1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17")]
    public async Task Moments_that_are_not_a_list_of_one_to_sixteen_are_refused(string path)
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(host.Media.KeyframeRequests);
    }

    [Fact]
    public async Task A_busy_media_core_is_a_wait_and_ask_again_and_a_silent_one_is_media_down()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Keyframes = (_, _, _) =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return busy;
        };

        using HttpResponseMessage busy = await host.Client.GetAsync(Path);
        host.Media.Down = true;
        using HttpResponseMessage down = await host.Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
    }

    [Fact]
    public void A_session_has_two_answers_under_way_at_once()
    {
        var limit = new KeyframeRelayLimit();

        IDisposable? first = limit.TryEnter("token-a");
        IDisposable? second = limit.TryEnter("token-a");
        IDisposable? third = limit.TryEnter("token-a");
        IDisposable? other = limit.TryEnter("token-b");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(third);
        Assert.NotNull(other);
        first!.Dispose();
        Assert.NotNull(limit.TryEnter("token-a"));
    }

    [Fact]
    public async Task The_keyframe_relay_keeps_the_servers_least_response_rate_so_a_stalled_reader_is_cut_off()
    {
        var rate = new RateFeature();
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpMinResponseDataRateFeature>(rate);
        context.Response.Body = new MemoryStream();
        using HttpResponseMessage answer = Ok();

        CopyEnd end = await VideoRelay.CopyAsync(answer, context.Response, CancellationToken.None, readerMayPause: false);

        Assert.Equal(CopyEnd.Done, end);
        Assert.False(rate.Cleared);
        Assert.True(FootageSearchApi.KeyframeRelayDeadline <= TimeSpan.FromSeconds(30));

        // A player's segment, which pauses its reads, still turns it off.
        using HttpResponseMessage segment = Ok();
        await VideoRelay.CopyAsync(segment, context.Response, CancellationToken.None);
        Assert.True(rate.Cleared);
    }

    private sealed class RateFeature : IHttpMinResponseDataRateFeature
    {
        private MinDataRate? _rate = new(240, TimeSpan.FromSeconds(5));

        public bool Cleared { get; private set; }

        public MinDataRate? MinDataRate
        {
            get => _rate;
            set
            {
                _rate = value;
                Cleared = value is null;
            }
        }
    }
}
