using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The control host's side of D19's recording views (Phase 1e, Task 7): the recording relay checks <c>tracks</c>,
/// <c>audio</c> and <c>after</c>, asks the media core with a query of its own making, and passes the answer's
/// <c>Bullseye-Fragments</c> and 415 through; the segment listing says which segments have sound. Recorded audio is footage
/// (D12): whoever may not play back the camera hears none of it.
/// </summary>
public sealed class RecordingViewsRelayTests
{
    private static readonly IPAddress BenAddress = IPAddress.Parse("192.0.2.33");

    private const string Recording = "api/v1/devices/gate/recordings/main/1791878400250.mp4";

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        return host;
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, byte[] body, string? fragments = null)
    {
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        response.Headers.TryAddWithoutValidation("Cache-Control", "no-store");
        if (fragments is not null)
        {
            response.Headers.TryAddWithoutValidation("Bullseye-Fragments", fragments);
        }

        return response;
    }

    [Fact]
    public async Task A_live_only_user_is_refused_both_views()
    {
        await using ControlHostFixture host = await HostAsync();
        int asked = 0;
        host.Media.Segment = (_, _, _, _) =>
        {
            asked++;
            return Answer(HttpStatusCode.OK, [1, 2, 3]);
        };
        using HttpClient ben = host.NewBrowser(BenAddress, out _);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);

        using HttpResponseMessage plain = await ben.GetAsync(Recording);
        using HttpResponseMessage pass = await ben.GetAsync(Recording + "?tracks=all&audio=pass");
        using HttpResponseMessage format = await ben.GetAsync(Recording + "?tracks=all&audio=aac@16000/1&after=2");

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (plain.StatusCode, pass.StatusCode, format.StatusCode));
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task The_view_is_asked_of_the_media_core_and_its_fragment_count_comes_back()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Segment = (_, _, _, range) => Answer(HttpStatusCode.OK, [7, 8, 9], fragments: "12");

        using HttpResponseMessage format = await host.Client.GetAsync(Recording + "?tracks=all&audio=aac@16000/1&after=9");
        RecordingView? formatView = host.Media.LastSegmentView;
        using HttpResponseMessage pass = await host.Client.GetAsync(Recording + "?tracks=all&audio=pass");
        RecordingView? passView = host.Media.LastSegmentView;
        using HttpResponseMessage plain = await host.Client.GetAsync(Recording + "?tracks=video");
        RecordingView? plainView = host.Media.LastSegmentView;

        Assert.Equal(HttpStatusCode.OK, format.StatusCode);
        Assert.Equal([7, 8, 9], await format.Content.ReadAsByteArrayAsync());
        Assert.Equal("12", format.Headers.GetValues("Bullseye-Fragments").Single());
        Assert.Equal("tracks=all&audio=aac%4016000%2F1&after=9", formatView!.Query);
        Assert.Equal("tracks=all&audio=pass", passView!.Query);
        Assert.Null(plainView);
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
    }

    [Theory]
    [InlineData("?tracks=all")]
    [InlineData("?tracks=all&audio=pass&after=1")]
    [InlineData("?audio=pass")]
    [InlineData("?tracks=all&audio=aac@16000/1&after=-1")]
    [InlineData("?tracks=all&audio=aac%2016000/1")]
    [InlineData("?tracks=all&audio=../../x@1/1")]
    [InlineData("?tracks=all&audio=aac@0/1")]
    [InlineData("?tracks=all&audio=aac@16000/9")]
    [InlineData("?tracks=all&audio=aac@16000/0")]
    [InlineData("?tracks=all&audio=aac@999999/1")]
    public async Task A_view_that_cannot_be_one_is_a_validation_problem_before_the_media_core_is_asked(string query)
    {
        await using ControlHostFixture host = await HostAsync();
        int asked = 0;
        host.Media.Segment = (_, _, _, _) =>
        {
            asked++;
            return Answer(HttpStatusCode.OK, []);
        };

        using HttpResponseMessage response = await host.Client.GetAsync(Recording + query);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task A_silent_view_says_so_in_its_audio_header_through_the_relay()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Segment = (_, _, _, _) =>
        {
            HttpResponseMessage answer = Answer(HttpStatusCode.OK, [1], fragments: "3");
            answer.Headers.TryAddWithoutValidation("Bullseye-Audio", "silent");
            return answer;
        };

        using HttpResponseMessage silent = await host.Client.GetAsync(Recording + "?tracks=all&audio=aac@16000/1");
        host.Media.Segment = (_, _, _, _) => Answer(HttpStatusCode.OK, [1], fragments: "3");
        using HttpResponseMessage heard = await host.Client.GetAsync(Recording + "?tracks=all&audio=aac@16000/1");

        Assert.Equal("silent", silent.Headers.GetValues("Bullseye-Audio").Single());
        Assert.False(heard.Headers.Contains("Bullseye-Audio"));
    }

    [Fact]
    public async Task A_format_the_media_core_cannot_make_is_415_with_its_own_problem_type()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType) { Content = new StringContent("""{"type":"about:blank","title":"x","status":415}""", Encoding.UTF8, "application/problem+json") };

        using HttpResponseMessage response = await host.Client.GetAsync(Recording + "?tracks=all&audio=aac@8000/1");
        JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(Problems.AudioFormatUnavailable, problem.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Segments_list_their_audio_and_whether_it_expired()
    {
        await using ControlHostFixture host = await HostAsync();
        long t0 = new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        host.Media.Segments = _ => new Wire.SegmentsReply
        {
            Segments =
            {
                new Wire.Segment { StartUnixMs = t0, DurationMs = 60_000, SizeBytes = 1 },
                new Wire.Segment { StartUnixMs = t0 + 60_000, DurationMs = 60_000, SizeBytes = 2, AudioCodec = "AAC", AudioSampleRate = 16000, AudioChannels = 1 },
                new Wire.Segment { StartUnixMs = t0 + 120_000, DurationMs = 60_000, SizeBytes = 3, AudioCodec = "PCMA", AudioSampleRate = 8000, AudioChannels = 1, AudioExpiredUnixMs = t0 + 999_000 },
            },
        };

        JsonElement segments = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/segments?stream=main&from=2026-10-13T08:00:00Z&to=2026-10-13T09:00:00Z")).RootElement;

        Assert.Equal(
            """[null,{"codec":"AAC","sampleRate":16000,"channels":1,"expired":false},{"codec":"PCMA","sampleRate":8000,"channels":1,"expired":true}]""",
            "[" + string.Join(",", segments.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("audio").GetRawText())) + "]");
    }
}
