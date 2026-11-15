using System.Net;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ObjectsApiTests
{
    private static readonly byte[] Jpeg = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 3];

    /// <summary>A host with the cameras gate and yard, and one detector object with a best frame on each; the ids of the two objects.</summary>
    private static async Task<(ControlHostFixture Host, string Gate, string Yard)> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        return (host, Object(host, "gate", 1), Object(host, "yard", 2));
    }

    internal static string Object(ControlHostFixture host, string camera, int n)
    {
        DateTimeOffset start = LogsHarness.Start;
        string eventId = EventIds.Prefix(start) + $"{n:x20}";
        string id = GlobalIds.Prefix(start) + $"{n:x20}";
        host.Services.GetRequiredService<EventStore>().Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, "person", camera, EventSeverity.Info, start, null, "Detector: person", new Dictionary<string, string>()));
        string reference = host.Services.GetRequiredService<BestFrameStore>().Write(camera, id, start, Jpeg);
        host.Services.GetRequiredService<ObjectStore>().UpsertDetector(new ObjectRow(id, camera, AnalysisSources.ServerAnalytics, "person", null, start, null, null, 0.8, "site:s:1", eventId, null, start,
            BestFrameAt: start, BestFrameRef: reference, Stream: "sub", Model: "m", ModelVersion: "1"));
        return id;
    }

    /// <summary>A problem's type, title and detail: what tells one answer from another (the trace id differs per request).</summary>
    private static async Task<string> ProblemAsync(HttpResponseMessage response)
    {
        using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string Read(string name) => problem.RootElement.TryGetProperty(name, out System.Text.Json.JsonElement value) ? value.ToString() : "-";
        return $"{Read("type")}|{Read("title")}|{Read("detail")}";
    }

    [Fact]
    public async Task A_best_frame_of_a_camera_with_a_privacy_mask_is_answered_with_the_mask_laid_over_it_on_the_box()
    {
        var encoder = new FakeStillEncoder();
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<Bullseye.Control.Host.Stills.IStillEncoder>(encoder));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        string gate = Object(host, "gate", 1);
        string yard = Object(host, "yard", 2);
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Zone("p1", "Window", ZoneKind.PrivacyMask, [new ZonePoint(0.1, 0.1), new ZonePoint(0.4, 0.1), new ZonePoint(0.4, 0.5)], [], null, null, "series-2")]));
        await host.SignInAsync();

        byte[] masked = await host.Client.GetByteArrayAsync($"api/v1/objects/{gate}/best-frame");
        byte[] again = await host.Client.GetByteArrayAsync($"api/v1/objects/{gate}/best-frame");
        byte[] plain = await host.Client.GetByteArrayAsync($"api/v1/objects/{yard}/best-frame");

        Assert.Equal([.. Jpeg, .. FakeStillEncoder.MaskedMark], masked);
        Assert.Equal(masked, again);
        Assert.Equal(Jpeg, plain);
        // Made once, then kept: a page of best frames costs one run each.
        Assert.Single(encoder.Masked);
        Assert.StartsWith("data:image/png;base64,", Assert.Single(encoder.Masks), StringComparison.Ordinal);

        // A change of the masks makes it again; the encoder full is asked again later, never the frame unmasked.
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Zone("p1", "Window", ZoneKind.PrivacyMask, [new ZonePoint(0.2, 0.1), new ZonePoint(0.4, 0.1), new ZonePoint(0.4, 0.5)], [], null, null, "series-2")]));
        encoder.MaskAnswer = new Bullseye.Control.Host.Stills.StillEncoding.Busy();
        using HttpResponseMessage busy = await host.Client.GetAsync($"api/v1/objects/{gate}/best-frame");
        Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
    }

    [Fact]
    public async Task A_live_only_user_is_refused_the_best_frame()
    {
        (ControlHostFixture host, string gate, string yard) = await HostAsync();
        await using (host)
        {
            using HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.31"), out _);
            await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);

            using HttpResponseMessage visible = await ben.GetAsync($"api/v1/objects/{gate}/best-frame");
            using HttpResponseMessage hidden = await ben.GetAsync($"api/v1/objects/{yard}/best-frame");
            using HttpResponseMessage unknown = await ben.GetAsync($"api/v1/objects/{new string('0', 32)}/best-frame");

            // A camera the user sees without playback is refused; one outside the view answers as an object that does not exist.
            Assert.Equal(HttpStatusCode.Forbidden, visible.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Equal(await ProblemAsync(unknown), await ProblemAsync(hidden));
        }
    }

    [Fact]
    public async Task A_best_frame_answers_image_jpeg_for_a_user_with_playback()
    {
        (ControlHostFixture host, string gate, string yard) = await HostAsync();
        await using (host)
        {
            using HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"), out _);
            await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

            using HttpResponseMessage response = await vic.GetAsync($"api/v1/objects/{gate}/best-frame");
            using HttpResponseMessage other = await vic.GetAsync($"api/v1/objects/{yard}/best-frame");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Jpeg, await response.Content.ReadAsByteArrayAsync());
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        }
    }
}
