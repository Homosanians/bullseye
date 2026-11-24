using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The video routes against the in-memory host and the fake media core: what each route asks the
/// media core, with which ticket, and what the browser gets back. The transport itself (TLS to the
/// media core, HTTP/2, real backpressure) is in <see cref="VideoRelayKestrelTests"/> and <see cref="VideoRelayTests"/>.
/// </summary>
public class VideoApiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private const string Range = "from=2026-10-13T08:00:00Z&to=2026-10-13T09:00:00Z";

    private static async Task<ControlHostFixture> HostAsync(bool signedIn = true)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        if (signedIn)
        {
            await host.SignInAsync();
        }

        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return host;
    }

    /// <summary>Two connected sockets: what the media core would hand the relay, and the test's end of it, the media core.</summary>
    private static (WebSocket ForRelay, WebSocket Core) Pair()
    {
        var pipe = new DuplexPipe();
        return (WebSocket.CreateFromStream(pipe.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero }), WebSocket.CreateFromStream(pipe.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero }));
    }

    /// <summary>A browser's socket with the session cookie and the page's own Origin, as the web app opens it.</summary>
    private static Task<WebSocket> BrowserAsync(ControlHostFixture host, string path, string? origin = "http://bullseye.test", bool withCookie = true)
    {
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            if (withCookie)
            {
                request.Headers.Cookie = host.Cookies.GetCookieHeader(host.BaseAddress);
            }

            if (origin is not null)
            {
                request.Headers.Origin = origin;
            }
        };
        return client.ConnectAsync(new Uri("ws://bullseye.test/api/v1/" + path), CancellationToken.None);
    }

    /// <summary>The status a refused upgrade answered with: the in-memory client says it in its message.</summary>
    private static async Task<string> RefusedAsync(Func<Task> connect)
    {
        Exception error = await Assert.ThrowsAnyAsync<Exception>(connect);
        return error.Message;
    }

    private static MediaTicket ReadTicket(ControlHostFixture host)
    {
        Assert.True(host.Services.GetRequiredService<MediaTickets>().Signer.TryRead(host.Media.LastTicket, out MediaTicket? ticket));
        return ticket;
    }

    [Fact]
    public async Task Coverage_and_segments_are_the_media_cores_in_utc_times_with_milliseconds()
    {
        await using ControlHostFixture host = await HostAsync();
        long t0 = T0.ToUnixTimeMilliseconds();
        Wire.CoverageRequest? askedCoverage = null;
        Wire.SegmentsRequest? askedSegments = null;
        host.Media.Coverage = request =>
        {
            askedCoverage = request;
            return new Wire.CoverageReply
            {
                Streams =
                {
                    new Wire.StreamCoverage { Role = Wire.StreamRole.Main, Ranges = { new Wire.TimeRange { StartUnixMs = t0, EndUnixMs = t0 + 5_000 }, new Wire.TimeRange { StartUnixMs = t0 + 9_000, EndUnixMs = t0 + 60_000 } } },
                    new Wire.StreamCoverage { Role = Wire.StreamRole.Sub, Ranges = { new Wire.TimeRange { StartUnixMs = t0, EndUnixMs = t0 + 90_000 } } },

                    // A role the contract does not name is skipped, never read as main.
                    new Wire.StreamCoverage { Role = Wire.StreamRole.Unspecified, Ranges = { new Wire.TimeRange { StartUnixMs = t0, EndUnixMs = t0 + 1 } } },
                },
                Drops =
                {
                    new Wire.DroppedRange { Role = Wire.StreamRole.Main, Range = new Wire.TimeRange { StartUnixMs = t0 + 5_000, EndUnixMs = t0 + 9_000 }, Cause = Wire.DropCause.WriterBehind },
                    new Wire.DroppedRange { Role = Wire.StreamRole.Sub, Range = new Wire.TimeRange { StartUnixMs = t0 + 1_000, EndUnixMs = t0 + 1_250 }, Cause = Wire.DropCause.LoneKeyframe },

                    // An older media core says no cause: its drops were all of a disk too slow.
                    new Wire.DroppedRange { Role = Wire.StreamRole.Main, Range = new Wire.TimeRange { StartUnixMs = t0 + 70_000, EndUnixMs = t0 + 71_000 } },
                    new Wire.DroppedRange { Role = Wire.StreamRole.Main },
                },
            };
        };
        host.Media.Segments = request =>
        {
            askedSegments = request;
            return new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = t0 + 250, DurationMs = 60_000, SizeBytes = 4_000_000 }, new Wire.Segment { StartUnixMs = t0 + 60_250, DurationMs = 12_000, SizeBytes = 800_000, Open = true } } };
        };

        JsonElement coverage = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/coverage?" + Range)).RootElement;
        JsonElement segments = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/segments?stream=sub&" + Range)).RootElement;

        Assert.Equal(("gate", t0, t0 + 3_600_000), (askedCoverage!.CameraId, askedCoverage.FromUnixMs, askedCoverage.ToUnixMs));
        Assert.Equal(("gate", Wire.StreamRole.Sub, t0, t0 + 3_600_000), (askedSegments!.CameraId, askedSegments.Role, askedSegments.FromUnixMs, askedSegments.ToUnixMs));
        Assert.Equal(
            """{"streams":[{"role":"main","ranges":[{"start":"2026-10-13T08:00:00.000Z","end":"2026-10-13T08:00:05.000Z"},{"start":"2026-10-13T08:00:09.000Z","end":"2026-10-13T08:01:00.000Z"}]},{"role":"sub","ranges":[{"start":"2026-10-13T08:00:00.000Z","end":"2026-10-13T08:01:30.000Z"}]}],"drops":[{"role":"main","start":"2026-10-13T08:00:05.000Z","end":"2026-10-13T08:00:09.000Z","cause":"writerBehind"},{"role":"sub","start":"2026-10-13T08:00:01.000Z","end":"2026-10-13T08:00:01.250Z","cause":"loneKeyframe"},{"role":"main","start":"2026-10-13T08:01:10.000Z","end":"2026-10-13T08:01:11.000Z","cause":"writerBehind"}]}""",
            coverage.GetRawText());
        Assert.Equal(
            """{"items":[{"start":"2026-10-13T08:00:00.250Z","durationMs":60000,"sizeBytes":4000000,"open":false,"audio":null},{"start":"2026-10-13T08:01:00.250Z","durationMs":12000,"sizeBytes":800000,"open":true,"audio":null}],"indexIncomplete":false}""",
            segments.GetRawText());
    }

    [Fact]
    public async Task Playback_takes_the_segments_indexed_so_far_while_the_index_is_rebuilt_and_is_told_the_list_may_be_incomplete()
    {
        await using ControlHostFixture host = await HostAsync();
        long t0 = T0.ToUnixTimeMilliseconds();
        Wire.SegmentsRequest? asked = null;
        host.Media.Segments = request =>
        {
            asked = request;
            return new Wire.SegmentsReply { IndexIncomplete = true, Segments = { new Wire.Segment { StartUnixMs = t0 + 250, DurationMs = 60_000, SizeBytes = 4_000_000 } } };
        };

        JsonElement segments = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/segments?stream=main&" + Range)).RootElement;

        Assert.True(asked!.AcceptIncomplete);
        Assert.True(segments.GetProperty("indexIncomplete").GetBoolean());
        Assert.Equal(1, segments.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData(Wire.DropCause.StorageFailure, "storageFailure")]
    [InlineData(Wire.DropCause.WriterBehind, "writerBehind")]
    [InlineData(Wire.DropCause.GroupRefused, "groupRefused")]
    [InlineData(Wire.DropCause.GroupOversize, "groupOversize")]
    [InlineData(Wire.DropCause.LoneKeyframe, "loneKeyframe")]
    [InlineData(Wire.DropCause.Unspecified, "writerBehind")]
    [InlineData((Wire.DropCause)77, "unknown")]
    public async Task Every_drop_cause_has_the_web_apps_name(Wire.DropCause cause, string name)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Coverage = request => new Wire.CoverageReply { Drops = { new Wire.DroppedRange { Role = Wire.StreamRole.Sub, Range = new Wire.TimeRange { StartUnixMs = request.FromUnixMs, EndUnixMs = request.FromUnixMs + 1 }, Cause = cause } } };

        JsonElement coverage = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/coverage?" + Range)).RootElement;

        Assert.Equal(name, coverage.GetProperty("drops")[0].GetProperty("cause").GetString());
    }

    [Theory]
    [InlineData("devices/gate/coverage?from=yesterday&to=2026-10-13T09:00:00Z", HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/coverage?to=2026-10-13T09:00:00Z", HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/coverage?from=2026-10-13T09:00:00Z&to=2026-10-13T08:00:00Z", HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/coverage?from=2026-10-13T08:00:00Z&to=2026-10-13T08:00:00Z", HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/coverage?from=2025-01-01T00:00:00Z&to=2026-10-13T08:00:00Z", HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/coverage?from=1999-12-31T23:00:00Z&to=2000-01-01T01:00:00Z", HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/segments?stream=third&" + Range, HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/gate/segments?" + Range, HttpStatusCode.UnprocessableEntity)]
    [InlineData("devices/yard/coverage?" + Range, HttpStatusCode.NotFound)]
    [InlineData("devices/yard/segments?stream=sub&" + Range, HttpStatusCode.NotFound)]

    // An id that is not a camera id at all is refused by the access decision itself, as on every camera route.
    [InlineData("devices/Gate/coverage?" + Range, HttpStatusCode.Forbidden)]
    public async Task A_range_that_cannot_be_used_and_a_device_that_does_not_exist_are_problems_before_the_media_core_is_asked(string path, HttpStatusCode expected)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Coverage = _ => throw new InvalidOperationException("the media core must not be asked");
        host.Media.Segments = _ => throw new InvalidOperationException("the media core must not be asked");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/" + path);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Coverage_answers_31_days_at_most_and_beyond_is_the_same_validation_problem_as_the_segments_cap()
    {
        await using ControlHostFixture host = await HostAsync();
        int asked = 0;
        host.Media.Coverage = _ =>
        {
            asked++;
            return new Wire.CoverageReply();
        };

        using HttpResponseMessage longest = await host.Client.GetAsync("api/v1/devices/gate/coverage?from=2026-09-12T08:00:00Z&to=2026-10-13T08:00:00Z");
        using HttpResponseMessage longer = await host.Client.GetAsync("api/v1/devices/gate/coverage?from=2026-09-12T07:59:59.999Z&to=2026-10-13T08:00:00Z");
        JsonElement problem = JsonDocument.Parse(await longer.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity, 1), (longest.StatusCode, longer.StatusCode, asked));
        Assert.Equal(Problems.Validation, problem.GetProperty("type").GetString());
        Assert.Equal("to", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Contains("at most 31 days", problem.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Next_and_previous_footage_are_the_media_cores_ranges_in_utc_times_with_milliseconds()
    {
        await using ControlHostFixture host = await HostAsync();
        long t0 = T0.ToUnixTimeMilliseconds();
        Wire.NextFootageRequest? next = null;
        Wire.PreviousFootageRequest? previous = null;
        host.Media.NextFootage = request =>
        {
            next = request;
            return new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = t0 + 250, EndUnixMs = t0 + 60_000 }, new Wire.TimeRange { StartUnixMs = t0 + 90_000, EndUnixMs = t0 + 95_500 } } };
        };
        host.Media.PreviousFootage = request =>
        {
            previous = request;
            return new Wire.FootageReply();
        };

        JsonElement found = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/footage/next?stream=sub&after=2026-10-13T08:00:00.100Z&count=2")).RootElement;
        JsonElement none = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/footage/previous?stream=main&before=2026-10-13T08:00:00Z")).RootElement;

        Assert.Equal(("gate", Wire.StreamRole.Sub, t0 + 100, 2), (next!.CameraId, next.Role, next.AfterUnixMs, next.Count));
        Assert.Equal(("gate", Wire.StreamRole.Main, t0, 1), (previous!.CameraId, previous.Role, previous.BeforeUnixMs, previous.Count));
        Assert.Equal(
            """{"items":[{"start":"2026-10-13T08:00:00.250Z","end":"2026-10-13T08:01:00.000Z"},{"start":"2026-10-13T08:01:30.000Z","end":"2026-10-13T08:01:35.500Z"}]}""",
            found.GetRawText());

        // An empty list: no footage that way.
        Assert.Equal("""{"items":[]}""", none.GetRawText());
    }

    [Fact]
    public async Task The_extent_is_each_streams_oldest_start_and_newest_end_and_a_stream_without_footage_is_not_listed()
    {
        await using ControlHostFixture host = await HostAsync();
        long t0 = T0.ToUnixTimeMilliseconds();
        Wire.ExtentRequest? asked = null;
        host.Media.Extent = request =>
        {
            asked = request;
            return new Wire.ExtentReply
            {
                Streams =
                {
                    new Wire.StreamExtent { Role = Wire.StreamRole.Main, Range = new Wire.TimeRange { StartUnixMs = t0 - 86_400_000, EndUnixMs = t0 + 250 } },

                    // Skipped: a role the contract does not name, and an entry without a range.
                    new Wire.StreamExtent { Role = Wire.StreamRole.Unspecified, Range = new Wire.TimeRange { StartUnixMs = t0, EndUnixMs = t0 + 1 } },
                    new Wire.StreamExtent { Role = Wire.StreamRole.Sub },
                },
            };
        };

        JsonElement extent = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/footage/extent")).RootElement;

        Assert.Equal("gate", asked!.CameraId);
        Assert.Equal("""{"streams":[{"role":"main","start":"2026-10-12T08:00:00.000Z","end":"2026-10-13T08:00:00.250Z"}]}""", extent.GetRawText());
    }

    [Theory]
    [InlineData("devices/gate/footage/next?after=2026-10-13T08:00:00Z", HttpStatusCode.UnprocessableEntity, "stream")]
    [InlineData("devices/gate/footage/next?stream=third&after=2026-10-13T08:00:00Z", HttpStatusCode.UnprocessableEntity, "stream")]
    [InlineData("devices/gate/footage/next?stream=main", HttpStatusCode.UnprocessableEntity, "after")]
    [InlineData("devices/gate/footage/next?stream=main&after=yesterday", HttpStatusCode.UnprocessableEntity, "after")]
    [InlineData("devices/gate/footage/next?stream=main&after=1999-12-31T23:59:59Z", HttpStatusCode.UnprocessableEntity, "after")]
    [InlineData("devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z&count=0", HttpStatusCode.UnprocessableEntity, "count")]
    [InlineData("devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z&count=11", HttpStatusCode.UnprocessableEntity, "count")]
    [InlineData("devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z&count=-1", HttpStatusCode.UnprocessableEntity, "count")]
    [InlineData("devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z&count=two", HttpStatusCode.UnprocessableEntity, "count")]
    [InlineData("devices/gate/footage/previous?stream=sub&after=2026-10-13T08:00:00Z", HttpStatusCode.UnprocessableEntity, "before")]
    [InlineData("devices/gate/footage/previous?stream=sub&before=2026-10-13T08:00:00Z&count=1.5", HttpStatusCode.UnprocessableEntity, "count")]
    [InlineData("devices/yard/footage/next?stream=main&after=2026-10-13T08:00:00Z", HttpStatusCode.NotFound, null)]
    [InlineData("devices/yard/footage/previous?stream=main&before=2026-10-13T08:00:00Z", HttpStatusCode.NotFound, null)]
    [InlineData("devices/yard/footage/extent", HttpStatusCode.NotFound, null)]
    [InlineData("devices/Gate/footage/extent", HttpStatusCode.Forbidden, null)]
    public async Task A_footage_lookup_that_cannot_be_used_is_a_problem_before_the_media_core_is_asked(string path, HttpStatusCode expected, string? field)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.NextFootage = _ => throw new InvalidOperationException("the media core must not be asked");
        host.Media.PreviousFootage = _ => throw new InvalidOperationException("the media core must not be asked");
        host.Media.Extent = _ => throw new InvalidOperationException("the media core must not be asked");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/" + path);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        if (field is not null)
        {
            JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal((Problems.Validation, field), (problem.GetProperty("type").GetString(), problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public async Task A_footage_lookup_asks_for_1_to_10_ranges(int count)
    {
        await using ControlHostFixture host = await HostAsync();
        var asked = new List<int>();
        host.Media.NextFootage = request =>
        {
            asked.Add(request.Count);
            return new Wire.FootageReply();
        };
        host.Media.PreviousFootage = request =>
        {
            asked.Add(request.Count);
            return new Wire.FootageReply();
        };

        using HttpResponseMessage next = await host.Client.GetAsync($"api/v1/devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z&count={count}");
        using HttpResponseMessage previous = await host.Client.GetAsync($"api/v1/devices/gate/footage/previous?stream=main&before=2026-10-13T08:00:00Z&count={count}");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (next.StatusCode, previous.StatusCode));
        Assert.Equal([count, count], asked);
    }

    [Fact]
    public async Task A_footage_lookup_far_back_is_one_request_with_no_range_cap()
    {
        await using ControlHostFixture host = await HostAsync();
        Wire.NextFootageRequest? asked = null;
        host.Media.NextFootage = request =>
        {
            asked = request;
            return new Wire.FootageReply();
        };

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/next?stream=main&after=2000-01-01T00:00:00Z");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), asked!.AfterUnixMs);
    }

    [Fact]
    public async Task A_moment_the_media_core_refuses_is_a_validation_problem()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.NextFootage = _ => throw new MediaRefusedException("The camera id, the role, the moment or the count cannot be used.");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z");
        JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "after"), (response.StatusCode, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Fact]
    public async Task An_extent_the_media_core_refuses_is_a_validation_problem_as_for_coverage()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Extent = _ => throw new MediaRefusedException("The camera id cannot be used.");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/extent");
        JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.Validation, "id"), (response.StatusCode, problem.GetProperty("type").GetString(), problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Fact]
    public async Task The_segment_list_answers_eight_days_at_most_and_says_why_beyond()
    {
        await using ControlHostFixture host = await HostAsync();
        int asked = 0;
        host.Media.Segments = _ =>
        {
            asked++;
            return new Wire.SegmentsReply();
        };

        using HttpResponseMessage longest = await host.Client.GetAsync("api/v1/devices/gate/segments?stream=main&from=2026-10-05T08:00:00Z&to=2026-10-13T08:00:00Z");
        using HttpResponseMessage longer = await host.Client.GetAsync("api/v1/devices/gate/segments?stream=main&from=2026-10-05T07:59:59.999Z&to=2026-10-13T08:00:00Z");
        JsonElement problem = JsonDocument.Parse(await longer.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity, 1), (longest.StatusCode, longer.StatusCode, asked));
        Assert.Equal(Problems.Validation, problem.GetProperty("type").GetString());
        Assert.Contains("at most 8 days", problem.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_the_media_core_is_down_coverage_and_segments_say_so()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Down = true;

        foreach (string path in (string[])["devices/gate/coverage?" + Range, "devices/gate/segments?stream=main&" + Range, "devices/gate/footage/next?stream=main&after=2026-10-13T08:00:00Z", "devices/gate/footage/previous?stream=main&before=2026-10-13T08:00:00Z", "devices/gate/footage/extent"])
        {
            using HttpResponseMessage response = await host.Client.GetAsync("api/v1/" + path);
            JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable), (response.StatusCode, problem.GetProperty("type").GetString()));
        }
    }

    [Fact]
    public async Task Live_video_is_relayed_with_a_ticket_for_exactly_that_camera_and_stream()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        (string Camera, string Stream)? asked = null;
        host.Media.Live = (id, stream, _) =>
        {
            asked = (id, stream);
            return forRelay;
        };

        using WebSocket browser = await BrowserAsync(host, "devices/gate/live/sub");
        await core.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"init\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
        await core.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        byte[] buffer = new byte[64];
        WebSocketReceiveResult text = await browser.ReceiveAsync(buffer, CancellationToken.None);
        string init = Encoding.UTF8.GetString(buffer, 0, text.Count);
        WebSocketReceiveResult binary = await browser.ReceiveAsync(buffer, CancellationToken.None);

        Assert.Equal(("gate", "sub"), asked);
        Assert.Equal((WebSocketMessageType.Text, "{\"type\":\"init\"}"), (text.MessageType, init));
        Assert.Equal((WebSocketMessageType.Binary, 3), (binary.MessageType, binary.Count));
        MediaTicket ticket = ReadTicket(host);
        Assert.Equal(("gate", "sub", MediaTicket.UseLive), (ticket.CameraId, ticket.Stream, ticket.Use));
        Assert.Equal(host.Time.GetUtcNow() + MediaTickets.Lifetime, ticket.ExpiresUtc);

        // The media core's close code reaches the browser, so it knows to connect again.
        await core.CloseOutputAsync((WebSocketCloseStatus)4001, null, CancellationToken.None);
        WebSocketReceiveResult close = await browser.ReceiveAsync(buffer, CancellationToken.None);
        Assert.Equal((WebSocketCloseStatus)4001, close.CloseStatus);
        Assert.DoesNotContain(host.Media.LastTicket!, host.Logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("devices/yard/live/main?keyframe=1", true)]
    [InlineData("devices/yard/live/main", false)]
    [InlineData("devices/gate/live/main?keyframe=1", false)]
    public async Task A_live_socket_that_asks_for_a_keyframe_has_the_camera_asked_and_the_media_core_told(string path, bool asked)
    {
        await using ControlHostFixture host = await HostAsync();

        // An ONVIF camera; "gate" was added by its stream addresses and has nobody to ask.
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("yard", "Yard", "CameraSim", "H264 GOP15", "192.0.2.11", new Uri("http://192.0.2.11:8589/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.11/main"), new Uri("rtsp://192.0.2.11/sub")));
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.Live = (_, _, _) => forRelay;

        using WebSocket browser = await BrowserAsync(host, path);
        await core.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"init\",\"keyframe\":\"missed\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
        byte[] buffer = new byte[64];
        WebSocketReceiveResult text = await browser.ReceiveAsync(buffer, CancellationToken.None);

        Assert.Equal(asked, host.Media.LastKeyframeAsked);

        // The description reaches the browser as the media core sent it.
        Assert.Equal("{\"type\":\"init\",\"keyframe\":\"missed\"}", Encoding.UTF8.GetString(buffer, 0, text.Count));
    }

    [Fact]
    public async Task A_session_lasts_past_its_tickets_life_the_media_core_checks_the_ticket_once_at_the_upgrade()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.Live = (_, _, _) => forRelay;
        using WebSocket browser = await BrowserAsync(host, "devices/gate/live/main");

        host.Time.Advance(TimeSpan.FromHours(2));
        await core.SendAsync(new byte[] { 9 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        WebSocketReceiveResult frame = await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal((WebSocketMessageType.Binary, 1), (frame.MessageType, frame.Count));
    }

    [Theory]
    [InlineData("signed out")]
    [InlineData("password changed")]
    [InlineData("lapsed")]
    [InlineData("signed out, preview")]
    public async Task A_socket_ends_with_session_ended_when_the_session_that_opened_it_ends(string how)
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.Live = (_, _, _) => forRelay;
        host.Media.PreviewLive = (_, _, _) => forRelay;
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        string token = host.CookieValue(host.Cookies, SessionMiddleware.CookieName)!;
        string path = how.EndsWith("preview", StringComparison.Ordinal) ? $"adoptions/{await ManualAdoptionAsync(host, oneStream: false)}/preview/main" : "devices/gate/live/sub";
        using WebSocket browser = await BrowserAsync(host, path);
        await core.SendAsync(new byte[] { 1 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        switch (how)
        {
            case "password changed":
                // Another browser of the user changes the password: every other session ends, this one with it.
                Assert.True(accounts.ChangePassword(accounts.FindSession(token)!.Id, "another-made-up-password-9", keepSessionToken: null));
                break;
            case "lapsed":
                // Nothing tells the socket; its watch looks again every minute. Holding the socket open is not a use.
                // The wall clock jumps past the limit (Advance would fire every timer of the running host for 30 days and never finish),
                // then one watch interval passes for the watch to find the lapse.
                host.Time.StepWallClock(AccountStore.SessionIdleLimit);
                host.Time.Advance(SessionWatch.Interval);
                break;
            default:
                using (var signOut = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session"))
                {
                    Assert.Equal(HttpStatusCode.NoContent, (await host.Client.SendAsync(signOut)).StatusCode);
                }

                break;
        }

        WebSocketReceiveResult atBrowser = await browser.ReceiveAsync(new byte[64], CancellationToken.None);
        WebSocketReceiveResult atCore = await core.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal(((WebSocketCloseStatus)VideoRelay.SessionEndedCode, "session ended"), (atBrowser.CloseStatus, atBrowser.CloseStatusDescription));
        Assert.Equal(WebSocketCloseStatus.NormalClosure, atCore.CloseStatus);
        Assert.Contains("401", await RefusedAsync(() => BrowserAsync(host, path)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_users_or_browsers_sign_out_leaves_the_socket_open()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.Live = (_, _, _) => forRelay;
        using WebSocket browser = await BrowserAsync(host, "devices/gate/live/sub");
        using HttpClient other = host.NewBrowser();
        using HttpResponseMessage signedIn = await other.PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword });

        using (var signOut = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session"))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await other.SendAsync(signOut)).StatusCode);
        }

        host.Time.Advance(SessionWatch.Interval);
        await core.SendAsync(new byte[] { 2 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        WebSocketReceiveResult frame = await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal((WebSocketMessageType.Binary, 1), (frame.MessageType, frame.Count));
    }

    [Fact]
    public async Task While_the_media_core_is_down_the_upgrade_is_refused_with_503_and_nothing_is_accepted()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Down = true;

        string refused = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub"));

        Assert.Contains("503", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("devices/yard/live/sub")]
    [InlineData("devices/gate/live/third")]
    public async Task A_camera_or_stream_that_does_not_exist_is_refused_with_404_before_the_media_core_is_asked(string path)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Live = (_, _, _) => throw new InvalidOperationException("the relay must not get this far");

        string refused = await RefusedAsync(() => BrowserAsync(host, path));

        Assert.Contains("404", refused, StringComparison.Ordinal);
        Assert.Null(host.Media.LastTicket);
    }

    [Fact]
    public async Task A_live_address_asked_for_without_a_websocket_is_a_problem()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/live/sub");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(host.Media.LastTicket);
    }

    [Fact]
    public async Task A_page_on_another_site_and_a_browser_without_a_session_cannot_open_the_live_socket()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Live = (_, _, _) => throw new InvalidOperationException("the relay must not get this far");

        string otherSite = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub", origin: "https://evil.example"));
        string noSession = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub", withCookie: false));

        Assert.Contains("403", otherSite, StringComparison.Ordinal);
        Assert.Contains("401", noSession, StringComparison.Ordinal);
        Assert.Null(host.Media.LastTicket);
    }

    [Fact]
    public async Task A_ticket_the_media_core_refuses_has_the_key_read_again_and_the_stream_asked_for_once_more()
    {
        await using ControlHostFixture host = await HostAsync();
        MediaTickets tickets = host.Services.GetRequiredService<MediaTickets>();
        string keyFile = Path.Combine(host.DataDirectory, "keys", MediaTickets.FileName);

        // The media core replaced the key (it found it damaged at its start) and checks with the new one.
        await File.WriteAllBytesAsync(keyFile, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var coreSigner = new MediaTicketSigner(await File.ReadAllBytesAsync(keyFile), host.Time);
        (WebSocket forRelay, WebSocket core) = Pair();
        int asked = 0;
        host.Media.Live = (_, _, ticket) =>
        {
            asked++;
            return coreSigner.TryRead(ticket, "gate", "sub", MediaTicket.UseLive, out _) ? forRelay : throw new MediaStreamRefusedException { Status = 401 };
        };

        using WebSocket browser = await BrowserAsync(host, "devices/gate/live/sub");
        await core.SendAsync(new byte[] { 1 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        WebSocketReceiveResult frame = await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal((2, 1, 1), (asked, tickets.Reloads, frame.Count));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("was read again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_ticket_still_refused_after_the_key_was_read_is_503_and_the_key_is_read_at_most_once_a_minute()
    {
        await using ControlHostFixture host = await HostAsync();
        MediaTickets tickets = host.Services.GetRequiredService<MediaTickets>();
        int asked = 0;
        host.Media.Live = (_, _, _) =>
        {
            asked++;
            throw new MediaStreamRefusedException { Status = 401 };
        };

        string first = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub"));
        string second = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub"));
        host.Time.Advance(MediaTickets.ReloadInterval);
        await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub"));

        // Not the browser's 401: its session is fine. The recorder's side did not take the relay's ticket.
        Assert.Contains("503", first, StringComparison.Ordinal);
        Assert.Contains("503", second, StringComparison.Ordinal);
        Assert.Equal((2, 3), (tickets.Reloads, asked));
    }

    [Fact]
    public async Task A_stream_the_media_core_does_not_know_is_404_and_any_other_refusal_503()
    {
        await using ControlHostFixture host = await HostAsync();
        int status = 404;
        host.Media.Live = (_, _, _) => throw new MediaStreamRefusedException { Status = status };

        string missing = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub"));
        status = 400;
        string other = await RefusedAsync(() => BrowserAsync(host, "devices/gate/live/sub"));

        Assert.Contains("404", missing, StringComparison.Ordinal);
        Assert.Contains("503", other, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_segment_file_is_relayed_with_its_range_status_and_headers_and_a_ticket_for_recordings()
    {
        await using ControlHostFixture host = await HostAsync();
        (string Camera, string Stream, long StartMs, string? Range)? asked = null;
        host.Media.Segment = (camera, stream, startMs, range) =>
        {
            asked = (camera, stream, startMs, range);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent([10, 11, 12, 13]) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(4, 7, 100);
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.TryAddWithoutValidation("Cache-Control", "private, max-age=3600");
            response.Headers.TryAddWithoutValidation("X-Media-Core", "internal");
            return response;
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices/gate/recordings/main/1791878400250.mp4");
        request.Headers.Range = new RangeHeaderValue(4, 7);

        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal([10, 11, 12, 13], await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(("video/mp4", "bytes 4-7/100", 4L), (response.Content.Headers.ContentType!.MediaType, response.Content.Headers.ContentRange!.ToString(), response.Content.Headers.ContentLength!.Value));
        Assert.Equal(("bytes", "private, max-age=3600"), (response.Headers.NonValidated["Accept-Ranges"].ToString(), response.Headers.NonValidated["Cache-Control"].ToString()));
        Assert.False(response.Headers.Contains("X-Media-Core"));
        Assert.Equal(("gate", "main", 1_791_878_400_250, "bytes=4-7"), asked);
        MediaTicket ticket = ReadTicket(host);
        Assert.Equal(("gate", "main", MediaTicket.UseRecordings), (ticket.CameraId, ticket.Stream, ticket.Use));
        Assert.DoesNotContain(host.Media.LastTicket!, response.Headers.ToString() + response.Content.Headers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_end_of_what_is_written_is_416_with_its_length_and_no_body_and_a_growing_segment_is_not_stored()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Segment = (_, _, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new ByteArrayContent([]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(100);
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.TryAddWithoutValidation("Cache-Control", "no-store");
            return response;
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices/gate/recordings/sub/1791878400250.mp4");
        request.Headers.Range = new RangeHeaderValue(100, null);

        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        Assert.Equal("bytes */100", response.Content.Headers.ContentRange!.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, Problems.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable)]
    public async Task What_the_media_core_refuses_is_answered_with_the_web_apps_problem_types(HttpStatusCode core, HttpStatusCode expected, string type)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(core) { Content = new StringContent("""{"type":"about:blank","title":"x","status":0}""", Encoding.UTF8, "application/problem+json") };

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/recordings/main/1791878400250.mp4");
        JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal((expected, type), (response.StatusCode, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_segment_while_the_media_core_is_down_is_503()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Down = true;

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/recordings/main/1791878400250.mp4");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("devices/yard/recordings/main/1791878400250.mp4")]
    [InlineData("devices/gate/recordings/third/1791878400250.mp4")]
    [InlineData("devices/gate/recordings/main/-5.mp4")]
    [InlineData("devices/gate/recordings/main/later.mp4")]
    [InlineData("devices/gate/recordings/main/1791878400250")]
    public async Task A_recording_of_no_camera_stream_or_time_is_404_before_the_media_core_is_asked(string path)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Segment = (_, _, _, _) => throw new InvalidOperationException("the media core must not be asked");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/" + path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(host.Media.LastTicket);
    }

    [Fact]
    public async Task A_session_has_at_most_eight_recordings_relayed_at_once_and_the_ninth_is_told_to_wait()
    {
        await using ControlHostFixture host = await HostAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Media.Segment = (_, _, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HeldStream(release.Task)) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            return response;
        };

        // Eight files whose first bytes came and whose rest waits: the player holds them open.
        List<HttpResponseMessage> open = [];
        for (int i = 0; i < RecordingRelayLimit.PerSession; i++)
        {
            open.Add(await host.Client.GetAsync($"api/v1/devices/gate/recordings/main/{1_791_878_400_000 + i}.mp4", HttpCompletionOption.ResponseHeadersRead));
        }

        using HttpResponseMessage ninth = await host.Client.GetAsync("api/v1/devices/gate/recordings/main/1791878500000.mp4");
        JsonElement problem = JsonDocument.Parse(await ninth.Content.ReadAsStringAsync()).RootElement;

        // Another session is not held to this one's count.
        using HttpClient other = host.NewBrowser();
        using HttpResponseMessage signedIn = await other.PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword });
        using HttpResponseMessage others = await other.GetAsync("api/v1/devices/gate/recordings/main/1791878500000.mp4", HttpCompletionOption.ResponseHeadersRead);

        Assert.All(open, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRecordings, "1"), (ninth.StatusCode, problem.GetProperty("type").GetString(), ninth.Headers.RetryAfter?.ToString()));
        Assert.Equal(HttpStatusCode.OK, others.StatusCode);

        // The files finish: their places are given back, and the session is forgotten.
        release.SetResult();
        foreach (HttpResponseMessage response in open)
        {
            Assert.Equal(HeldStream.Total, (await response.Content.ReadAsByteArrayAsync()).Length);
            response.Dispose();
        }

        await others.Content.ReadAsByteArrayAsync();
        using HttpResponseMessage again = await host.Client.GetAsync("api/v1/devices/gate/recordings/main/1791878500000.mp4");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(0, host.Services.GetRequiredService<RecordingRelayLimit>().Sessions);
    }

    [Fact]
    public async Task A_preview_is_relayed_from_the_media_cores_preview_route_with_a_preview_ticket()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = await ManualAdoptionAsync(host, oneStream: false);
        (WebSocket forRelay, WebSocket core) = Pair();
        (string Preview, string Stream)? asked = null;
        host.Media.PreviewLive = (preview, stream, _) =>
        {
            asked = (preview, stream);
            return forRelay;
        };
        host.Media.Live = (_, _, _) => throw new InvalidOperationException("a preview never goes through the live route");

        using WebSocket browser = await BrowserAsync(host, $"adoptions/{id}/preview/sub");
        await core.SendAsync(new byte[] { 5, 6 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        WebSocketReceiveResult frame = await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal(("p" + id, "sub"), asked);
        Assert.Equal(2, frame.Count);
        MediaTicket ticket = ReadTicket(host);
        Assert.Equal(("p" + id, "sub", MediaTicket.UsePreview), (ticket.CameraId, ticket.Stream, ticket.Use));
    }

    [Fact]
    public async Task Before_the_first_test_the_media_cores_4004_reaches_the_wizard()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = await ManualAdoptionAsync(host, oneStream: false);
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.PreviewLive = (_, _, _) => forRelay;

        // The media core accepts and has nothing to show yet.
        await core.CloseOutputAsync((WebSocketCloseStatus)4004, null, CancellationToken.None);
        using WebSocket browser = await BrowserAsync(host, $"adoptions/{id}/preview/main");
        WebSocketReceiveResult close = await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal((WebSocketCloseStatus)4004, close.CloseStatus);
    }

    [Theory]
    [InlineData("adoptions/0123456789abcdef01234567/preview/main")]
    [InlineData("adoptions/{id}/preview/third")]
    [InlineData("adoptions/{one}/preview/sub")]
    public async Task A_preview_of_no_adoption_no_stream_or_the_sub_of_a_one_stream_camera_is_404(string path)
    {
        await using ControlHostFixture host = await HostAsync();
        string two = await ManualAdoptionAsync(host, oneStream: false);
        string one = await ManualAdoptionAsync(host, oneStream: true);
        host.Media.PreviewLive = (_, _, _) => throw new InvalidOperationException("the relay must not get this far");

        string refused = await RefusedAsync(() => BrowserAsync(host, path.Replace("{id}", two, StringComparison.Ordinal).Replace("{one}", one, StringComparison.Ordinal)));

        Assert.Contains("404", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_main_preview_of_a_one_stream_camera_is_relayed()
    {
        await using ControlHostFixture host = await HostAsync();
        string one = await ManualAdoptionAsync(host, oneStream: true);
        (WebSocket forRelay, _) = Pair();
        host.Media.PreviewLive = (_, _, _) => forRelay;

        using WebSocket browser = await BrowserAsync(host, $"adoptions/{one}/preview/main");

        Assert.Equal(WebSocketState.Open, browser.State);
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("expired")]
    [InlineData("confirmed")]
    [InlineData("pushed out")]
    public async Task The_preview_socket_closes_with_going_away_when_its_adoption_ends(string how)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Preview = request => new Wire.PreviewReply
        {
            Streams = { request.Streams.Select(stream => new Wire.PreviewStream { Role = stream.Role, Connected = true, Codec = "avc1.64001F", Width = 1280, Height = 720, FramesPerSecond = 25, GopSeconds = 1, BitsPerSecond = 1_000_000 }) },
        };
        string id = await ManualAdoptionAsync(host, oneStream: false);
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.PreviewLive = (_, _, _) => forRelay;
        using WebSocket browser = await BrowserAsync(host, $"adoptions/{id}/preview/main");

        switch (how)
        {
            case "cancelled":
                Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/adoptions/{id}")).StatusCode);
                break;
            case "expired":
                host.Time.Advance(AdoptionService.Lifetime + TimeSpan.FromSeconds(1));
                break;
            case "confirmed":
                Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"api/v1/adoptions/{id}/test", null)).StatusCode);
                Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsync($"api/v1/adoptions/{id}/confirm", null)).StatusCode);
                break;
            default:
                // The oldest is pushed out: each new one a second younger than the one before.
                for (int i = 0; i < AdoptionService.MaxOpen; i++)
                {
                    host.Time.Advance(TimeSpan.FromSeconds(1));
                    await ManualAdoptionAsync(host, oneStream: true);
                }

                break;
        }

        WebSocketReceiveResult atBrowser = await browser.ReceiveAsync(new byte[8], CancellationToken.None);
        WebSocketReceiveResult atCore = await core.ReceiveAsync(new byte[8], CancellationToken.None);

        Assert.Equal((WebSocketCloseStatus)VideoRelay.GoingAway, atBrowser.CloseStatus);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, atCore.CloseStatus);
    }

    [Fact]
    public async Task Sockets_close_with_going_away_when_the_host_stops()
    {
        ControlHostFixture host = await HostAsync();
        string id = await ManualAdoptionAsync(host, oneStream: false);
        (WebSocket forLive, WebSocket liveCore) = Pair();
        (WebSocket forPreview, WebSocket previewCore) = Pair();
        host.Media.Live = (_, _, _) => forLive;
        host.Media.PreviewLive = (_, _, _) => forPreview;
        using WebSocket live = await BrowserAsync(host, "devices/gate/live/sub");
        using WebSocket preview = await BrowserAsync(host, $"adoptions/{id}/preview/main");

        Task stopping = host.StopAsync();
        WebSocketReceiveResult atLive = await live.ReceiveAsync(new byte[8], CancellationToken.None);
        WebSocketReceiveResult atPreview = await preview.ReceiveAsync(new byte[8], CancellationToken.None);
        await live.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await preview.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await liveCore.ReceiveAsync(new byte[8], CancellationToken.None);
        await previewCore.ReceiveAsync(new byte[8], CancellationToken.None);
        await stopping;
        await host.DisposeAsync();

        Assert.Equal(((WebSocketCloseStatus)VideoRelay.GoingAway, (WebSocketCloseStatus)VideoRelay.GoingAway), (atLive.CloseStatus, atPreview.CloseStatus));
    }

    [Fact]
    public async Task Without_a_session_no_video_route_answers_anything_but_401()
    {
        await using ControlHostFixture host = await HostAsync(signedIn: false);

        foreach (string path in (string[])["devices/gate/coverage?" + Range, "devices/gate/segments?stream=sub&" + Range, "devices/gate/footage/next?stream=sub&after=2026-10-13T08:00:00Z", "devices/gate/footage/previous?stream=sub&before=2026-10-13T08:00:00Z", "devices/gate/footage/extent", "devices/gate/recordings/sub/1.mp4", "devices/gate/live/sub", "adoptions/x/preview/main"])
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("api/v1/" + path)).StatusCode);
        }

        Assert.Null(host.Media.LastTicket);
    }

    [Fact]
    public async Task Each_video_route_asks_the_access_decision_for_its_own_action_over_http1_and_http2()
    {
        await using ControlHostFixture host = await HostAsync();
        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<Access.ActionMetadata>() is not null)
            .ToDictionary(endpoint => $"{string.Join(",", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)} {endpoint.RoutePattern.RawText}", endpoint => endpoint.Metadata.GetMetadata<Access.ActionMetadata>()!.Action);

        Assert.Equal(AccessAction.ViewRecordings, routes["GET api/v1/devices/{id}/coverage"]);
        Assert.Equal(AccessAction.ViewRecordings, routes["GET api/v1/devices/{id}/segments"]);
        Assert.Equal(AccessAction.ViewRecordings, routes["GET api/v1/devices/{id}/footage/next"]);
        Assert.Equal(AccessAction.ViewRecordings, routes["GET api/v1/devices/{id}/footage/previous"]);
        Assert.Equal(AccessAction.ViewRecordings, routes["GET api/v1/devices/{id}/footage/extent"]);
        Assert.Equal(AccessAction.ViewRecordings, routes["GET api/v1/devices/{id}/recordings/{stream}/{start:long}.mp4"]);
        Assert.Equal(AccessAction.ViewLive, routes["GET api/v1/devices/{id}/live/{stream}"]);
        Assert.Equal(AccessAction.ViewLive, routes["CONNECT api/v1/devices/{id}/live/{stream}"]);

        // An adoption's id is not a camera's: whoever may add a camera may watch its test.
        Assert.Equal(AccessAction.AddCamera, routes["GET api/v1/adoptions/{id}/preview/{stream}"]);
        Assert.Equal(AccessAction.AddCamera, routes["CONNECT api/v1/adoptions/{id}/preview/{stream}"]);
        Assert.False(AccessControl.ConcernsCamera(AccessAction.AddCamera));

        // The camera actions are decided for the camera in the route, by the route value named id:
        // a viewer of one camera (Phase 5) gets that camera's video and no other's.
        var viewer = new Principal(new User("u2", Role.Viewer, CameraScope.NoneExcept("gate"), CameraScope.None));
        Assert.True(AccessControl.Decide(viewer, AccessAction.ViewLive, "gate").Allowed);
        Assert.False(AccessControl.Decide(viewer, AccessAction.ViewLive, "yard").Allowed);
        Assert.False(AccessControl.Decide(viewer, AccessAction.ViewRecordings, "yard").Allowed);
        Assert.False(AccessControl.Decide(viewer, AccessAction.AddCamera).Allowed);
    }

    /// <summary>An adoption by stream addresses; one stream or two. Its id.</summary>
    private static async Task<string> ManualAdoptionAsync(ControlHostFixture host, bool oneStream)
    {
        using HttpResponseMessage response = await host.Client.PostAsJsonAsync("api/v1/adoptions/manual", new
        {
            name = "Porch",
            mainAddress = "rtsp://192.0.2.80/main",
            subAddress = oneStream ? null : "rtsp://192.0.2.80/sub",
            username = "someone",
            password = "made-up",
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>A body of <see cref="Total"/> bytes whose first part comes at once and the rest when released.</summary>
    private sealed class HeldStream(Task release) : Stream
    {
        public const int Total = 2048;

        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= Total)
            {
                return 0;
            }

            if (_position > 0)
            {
                await release.WaitAsync(cancellationToken);
            }

            int count = Math.Min(buffer.Length, Total / 2);
            buffer.Span[..count].Fill(0x42);
            _position += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
