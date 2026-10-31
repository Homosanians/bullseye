using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Stills;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The zone editor's picture, <c>GET devices/{id}/snapshot</c>, against the in-memory host, the fake media core and a fake encoder.</summary>
public sealed class SnapshotTests
{
    private const string Path = "api/v1/devices/gate/snapshot";

    /// <summary>The footage of <c>gate</c>'s sub stream: two closed minutes, then the minute being written, up to now.</summary>
    private static long OldStart(ControlHostFixture host) => host.Time.GetUtcNow().ToUnixTimeMilliseconds() - 150_000;

    private static async Task<ControlHostFixture> HostAsync()
    {
        var encoder = new FakeStillEncoder();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<IStillEncoder>(encoder));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        long start = OldStart(host);
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Media.PreviousFootage = _ => new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = start, EndUnixMs = now } } };
        host.Media.Segments = _ => new Wire.SegmentsReply
        {
            Segments =
            {
                new Wire.Segment { StartUnixMs = start, DurationMs = 60_000, SizeBytes = 10 },
                new Wire.Segment { StartUnixMs = start + 60_000, DurationMs = 60_000, SizeBytes = 10 },
                new Wire.Segment { StartUnixMs = start + 120_000, DurationMs = 30_000, SizeBytes = 5, Open = true },
            },
        };

        // The media core answers a place for any moment it is asked: the keyframe is the moment, rounded down to a second.
        host.Media.Still = (_, _, at, head) => head ? StillAnswers.Place(at / 1000 * 1000) : StillAnswers.Bytes(at / 1000 * 1000);
        return host;
    }

    private static FakeStillEncoder EncoderOf(ControlHostFixture host) => (FakeStillEncoder)host.Services.GetRequiredService<IStillEncoder>();

    [Fact]
    public async Task A_live_only_user_is_refused_the_snapshot()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.31"));
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);
        HttpClient cora = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        await ScopedUser.Custom("cora", Permissions.Live | Permissions.EditDeviceSettings, "gate").SignInAsync(host, cora);
        int lookups = 0;
        Func<Wire.PreviousFootageRequest, Wire.FootageReply> footage = host.Media.PreviousFootage;
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> segments = host.Media.Segments;
        host.Media.PreviousFootage = request =>
        {
            Interlocked.Increment(ref lookups);
            return footage(request);
        };
        host.Media.Segments = request =>
        {
            Interlocked.Increment(ref lookups);
            return segments(request);
        };

        using HttpResponseMessage refused = await ben.GetAsync(Path);
        using HttpResponseMessage hidden = await ben.GetAsync("api/v1/devices/yard/snapshot");

        // A camera the user sees, with no right to its recordings: refused, and the media core is never asked.
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Empty(host.Media.StillRequests);
        Assert.Equal(0, Volatile.Read(ref lookups));

        // Whoever may edit the camera may have its picture without the right to watch recordings (the zone editor).
        using HttpResponseMessage editor = await cora.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, editor.StatusCode);
    }

    [Fact]
    public async Task The_snapshot_is_the_newest_closed_segment_keyframe_never_the_open_one()
    {
        await using ControlHostFixture host = await HostAsync();
        long start = OldStart(host);
        long openStart = start + 120_000;

        using HttpResponseMessage response = await host.Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);

        // The moment asked is the last millisecond of the second, closed minute: its last keyframe. Nothing of the open one is asked.
        Assert.All(host.Media.StillRequests, request => Assert.Equal(openStart - 1, request.AtMs));
        Assert.NotEmpty(host.Media.StillRequests);

        // The newest picture changes as the camera records, so the browser asks again each time.
        Assert.Equal("private, no-cache", response.Headers.NonValidated["Cache-Control"].ToString());
    }

    [Fact]
    public async Task When_the_newest_footage_is_only_the_open_segment_the_footage_before_it_gives_the_picture()
    {
        await using ControlHostFixture host = await HostAsync();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        long openStart = now - 20_000;
        var asked = new List<long>();
        host.Media.PreviousFootage = request =>
        {
            asked.Add(request.BeforeUnixMs);
            return request.BeforeUnixMs > openStart
                ? new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = openStart, EndUnixMs = now } } }
                : new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = openStart - 600_000, EndUnixMs = openStart - 300_000 } } };
        };
        host.Media.Segments = request => request.ToUnixMs > openStart
            ? new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = openStart, DurationMs = 20_000, Open = true } } }
            : new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = openStart - 360_000, DurationMs = 60_000 } } };

        using HttpResponseMessage response = await host.Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([now, openStart], asked);
        Assert.All(host.Media.StillRequests, request => Assert.Equal(openStart - 300_001, request.AtMs));

        // With no closed segment at all, there is no picture and the media core's stills are never asked.
        host.Media.StillRequests.Clear();
        host.Media.Segments = _ => new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = openStart, DurationMs = 20_000, Open = true } } };
        host.Media.PreviousFootage = _ => new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = openStart, EndUnixMs = now } } };
        using HttpResponseMessage none = await host.Client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Empty(host.Media.StillRequests);
    }

    [Fact]
    public async Task A_width_of_six_hundred_forty_gives_a_six_hundred_forty_pixel_jpeg()
    {
        await using ControlHostFixture host = await HostAsync();
        EncoderOf(host).Sized = true;

        using HttpResponseMessage wide = await host.Client.GetAsync(Path + "?width=640");
        using HttpResponseMessage plain = await host.Client.GetAsync(Path);
        using HttpResponseMessage wideAgain = await host.Client.GetAsync(Path + "?width=640");
        using HttpResponseMessage odd = await host.Client.GetAsync(Path + "?width=1000");

        Assert.Equal(HttpStatusCode.OK, wide.StatusCode);
        Assert.Equal(640, FakeStillEncoder.WidthOf(await wide.Content.ReadAsByteArrayAsync()));
        Assert.Equal(320, FakeStillEncoder.WidthOf(await plain.Content.ReadAsByteArrayAsync()));

        // Each width is a picture of its own in the cache: the second 640 is served from it, and the 320 never was.
        Assert.Equal(640, FakeStillEncoder.WidthOf(await wideAgain.Content.ReadAsByteArrayAsync()));
        Assert.Equal([640, 320], EncoderOf(host).Widths);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, odd.StatusCode);
    }
}
