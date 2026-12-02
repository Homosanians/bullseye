using System.Net;
using System.Net.Http.Json;
using Bullseye.Control.Host.Stills;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The pictures the box makes carry the cameras' privacy masks: the zone editor's picture and the stills of footage are
/// made with the masks laid over them, and a change of the masks throws away every picture made before it. Against the in-memory host,
/// the fake media core and a fake encoder that records the masks' picture it was given.
/// </summary>
public sealed class PrivacyMaskPicturesTests
{
    private const string GateZones = "api/v1/devices/gate/zones";

    private static readonly object[] Window =
    [
        new { name = "Window", kind = "privacy_mask", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.4, y = 0.1 }, new { x = 0.4, y = 0.5 } }, labels = Array.Empty<string>(), color = "series-2" },
    ];

    private static async Task<ControlHostFixture> HostAsync()
    {
        var encoder = new FakeStillEncoder();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<IStillEncoder>(encoder));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        long start = now - 150_000;
        host.Media.PreviousFootage = _ => new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = start, EndUnixMs = now } } };
        host.Media.Segments = _ => new Wire.SegmentsReply
        {
            Segments =
            {
                new Wire.Segment { StartUnixMs = start, DurationMs = 60_000, SizeBytes = 10 },
                new Wire.Segment { StartUnixMs = start + 60_000, DurationMs = 60_000, SizeBytes = 10, Open = true },
            },
        };
        host.Media.Still = (_, _, at, head) => head ? StillAnswers.Place(at / 1000 * 1000) : StillAnswers.Bytes(at / 1000 * 1000);
        return host;
    }

    private static FakeStillEncoder EncoderOf(ControlHostFixture host) => (FakeStillEncoder)host.Services.GetRequiredService<IStillEncoder>();

    private static string StillOf(ControlHostFixture host, string camera) =>
        $"api/v1/devices/{camera}/footage/still?at={host.Time.GetUtcNow().ToUnixTimeMilliseconds() - 120_000}";

    [Fact]
    public async Task A_camera_with_a_privacy_mask_has_it_laid_over_its_snapshot_and_stills_and_another_camera_has_none()
    {
        await using ControlHostFixture host = await HostAsync();
        using (HttpResponseMessage saved = await host.Client.PutAsJsonAsync(GateZones, Window))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        using HttpResponseMessage snapshot = await host.Client.GetAsync("api/v1/devices/gate/snapshot");
        using HttpResponseMessage still = await host.Client.GetAsync(StillOf(host, "gate"));
        using HttpResponseMessage other = await host.Client.GetAsync(StillOf(host, "yard"));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK], new[] { snapshot.StatusCode, still.StatusCode, other.StatusCode });
        FakeStillEncoder encoder = EncoderOf(host);
        Assert.Equal(3, encoder.Masks.Count);
        Assert.All(encoder.Masks.Take(2), mask => Assert.StartsWith("data:image/png;base64,", mask, StringComparison.Ordinal));
        Assert.Null(encoder.Masks[2]);
    }

    [Fact]
    public async Task A_change_of_the_masks_throws_away_the_pictures_made_before_it()
    {
        await using ControlHostFixture host = await HostAsync();
        string still = StillOf(host, "gate");
        (await host.Client.GetAsync(still)).Dispose();
        (await host.Client.GetAsync(still)).Dispose();
        FakeStillEncoder encoder = EncoderOf(host);
        Assert.Equal([null], encoder.Masks);

        // The picture made without a mask is not served once a mask is drawn: it is made again, with the mask.
        (await host.Client.PutAsJsonAsync(GateZones, Window)).Dispose();
        (await host.Client.GetAsync(still)).Dispose();

        Assert.Equal(2, encoder.Masks.Count);
        Assert.NotNull(encoder.Masks[1]);
        Assert.Equal(0, host.Services.GetRequiredService<StillCache>().DeleteCamera("yard"));
    }

    [Fact]
    public async Task Every_viewer_of_a_camera_gets_its_privacy_masks_with_the_device_to_black_out_its_video()
    {
        await using ControlHostFixture host = await HostAsync();
        (await host.Client.PutAsJsonAsync(GateZones, Window)).Dispose();
        HttpClient userc = host.NewBrowser(IPAddress.Parse("192.0.2.72"));
        await ScopedUser.LiveOnly("userc", "gate").SignInAsync(host, userc);

        System.Text.Json.JsonElement devices = await userc.GetFromJsonAsync<System.Text.Json.JsonElement>("api/v1/devices");
        System.Text.Json.JsonElement gate = Assert.Single(devices.GetProperty("items").EnumerateArray());
        System.Text.Json.JsonElement mask = Assert.Single(gate.GetProperty("privacyMasks").EnumerateArray());
        Assert.Equal([0.1, 0.4, 0.4], mask.EnumerateArray().Select(point => point.GetProperty("x").GetDouble()));

        System.Text.Json.JsonElement all = await host.Client.GetFromJsonAsync<System.Text.Json.JsonElement>("api/v1/devices");
        System.Text.Json.JsonElement yard = all.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "yard");
        Assert.True(!yard.TryGetProperty("privacyMasks", out System.Text.Json.JsonElement none) || none.ValueKind == System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task A_camera_that_turns_takes_no_privacy_mask_and_its_other_zones_are_kept()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Services.GetRequiredService<Bullseye.Control.Host.Store.PtzStore>().SaveCapabilities("gate", new Bullseye.Control.Domain.Ptz.PtzCapabilities { CanMove = true });

        using HttpResponseMessage refused = await host.Client.PutAsJsonAsync(GateZones, Window);
        using HttpResponseMessage zone = await host.Client.PutAsJsonAsync(GateZones, new object[]
        {
            new { name = "Drive", kind = "zone", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.4, y = 0.1 }, new { x = 0.4, y = 0.5 } }, color = "series-1" },
        });
        using HttpResponseMessage fixedCamera = await host.Client.PutAsJsonAsync("api/v1/devices/yard/zones", Window);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        string problem = await refused.Content.ReadAsStringAsync();
        Assert.Contains("zones[0].kind", problem, StringComparison.Ordinal);
        Assert.Contains("A camera that turns cannot have a privacy mask yet", problem, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, zone.StatusCode);
        Assert.Equal(HttpStatusCode.OK, fixedCamera.StatusCode);
    }

    [Fact]
    public async Task Whoever_may_watch_a_camera_live_or_recorded_gets_its_masks_from_their_route()
    {
        await using ControlHostFixture host = await HostAsync();
        (await host.Client.PutAsJsonAsync(GateZones, Window)).Dispose();
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.72"));
        await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, userf);
        HttpClient pat = host.NewBrowser(IPAddress.Parse("192.0.2.73"));
        await ScopedUser.Custom("pat", Bullseye.Control.Domain.Access.Permissions.Playback, "gate").SignInAsync(host, pat);
        string recordings = $"api/v1/devices/gate/footage/still?at={host.Time.GetUtcNow().ToUnixTimeMilliseconds() - 120_000}";

        // A viewer with playback: the masks from the route, as from the list of devices.
        System.Text.Json.JsonElement masks = await userf.GetFromJsonAsync<System.Text.Json.JsonElement>("api/v1/devices/gate/privacy-masks");
        Assert.Single(masks.GetProperty("masks").EnumerateArray());

        // Playback with no live right (a stored user): a right holds only with the one it needs (playback needs live), so this user
        // reaches neither the recordings nor the masks; no user plays back what they get no masks for.
        using HttpResponseMessage patMasks = await pat.GetAsync("api/v1/devices/gate/privacy-masks");
        using HttpResponseMessage patFootage = await pat.GetAsync(recordings);
        Assert.Equal(HttpStatusCode.NotFound, patMasks.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, patFootage.StatusCode);

        // Neither right on a camera: it is not there.
        HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.74"));
        await ScopedUser.LiveOnly("ben", "yard").SignInAsync(host, ben);
        using HttpResponseMessage hidden = await ben.GetAsync("api/v1/devices/gate/privacy-masks");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await ben.GetAsync(recordings)).StatusCode);
        Assert.Empty((await host.Client.GetFromJsonAsync<System.Text.Json.JsonElement>("api/v1/devices/yard/privacy-masks")).GetProperty("masks").EnumerateArray());
    }

    [Fact]
    public void An_export_is_encoded_again_as_h264_with_the_masks_and_no_sound_streaming_as_it_is_made()
    {
        const string Mask = "data:image/png;base64,iVBORw0KGgo=";

        IReadOnlyList<string> arguments = Bullseye.Control.Host.Cases.FfmpegClipMasker.ArgumentsFor("clip.mp4", Mask, 4_000_000);

        Assert.Equal(["-threads", "2", "-i", "clip.mp4", "-f", "png_pipe", "-i", Mask], arguments.Skip(4).Take(8));
        Assert.Contains("[0:v]split[v][r];" + FfmpegStillEncoder.VideoMaskOver, arguments);
        Assert.Equal(
            ["-an", "-filter_threads", "2", "-c:v", "libopenh264", "-threads", "2", "-b:v", "4000000", "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", "pipe:1"],
            arguments.Skip(14));
        Assert.Equal(TimeSpan.FromMinutes(5), Bullseye.Control.Host.Cases.FfmpegClipMasker.TimeLimit(TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.FromMinutes(120), Bullseye.Control.Host.Cases.FfmpegClipMasker.TimeLimit(TimeSpan.FromMinutes(30)));
        Assert.Throws<ArgumentException>(() => Bullseye.Control.Host.Cases.FfmpegClipMasker.ArgumentsFor("clip.mp4", "mask.png", 1));
        Assert.Equal(1_000_000, Bullseye.Control.Host.Cases.FfmpegClipMasker.BitRateOf(10, TimeSpan.FromMinutes(1)));
        Assert.Equal(4_000_000, Bullseye.Control.Host.Cases.FfmpegClipMasker.BitRateOf(30_000_000, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task A_privacy_mask_is_saved_and_answered_as_one_with_no_labels()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage saved = await host.Client.PutAsJsonAsync(GateZones, Window);
        System.Text.Json.JsonElement zone = (await saved.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())[0];

        Assert.Equal("privacy_mask", zone.GetProperty("kind").GetString());
        Assert.Equal(0, zone.GetProperty("labels").GetArrayLength());
    }
}
