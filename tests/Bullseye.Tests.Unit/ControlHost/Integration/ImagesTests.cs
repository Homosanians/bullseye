using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Control.Host.Tokens;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>The pictures of events and cameras, as a program gets them.</summary>
public sealed class ImagesTests
{
    /// <summary>The bytes that stand for a best frame, and for a crop of a plate or a face. Neither is a picture of anything.</summary>
    private static readonly byte[] BestFrameBytes = [0xFF, 0xD8, 0xBE, 0x57, 0xFF, 0xD9], CropBytes = [0xFF, 0xD8, 0xC0, 0x9E, 0xFF, 0xD9];

    private static readonly string BestFrame = Convert.ToHexString(BestFrameBytes), Recorded = Convert.ToHexString(FakeStillEncoder.Picture);

    /// <summary>Keeps an object that began with the event, made from it unless <paramref name="made"/> is false, and with a best frame, unless told not to.</summary>
    /// <returns>The object's id and when its best frame was taken.</returns>
    private static (string Id, DateTimeOffset At) Object(IntegrationWorld world, BoxEvent e, string? camera = null, bool made = true, bool frame = true)
    {
        camera ??= e.CameraId!;
        string id = IdOf(e);
        DateTimeOffset at = e.StartUtc.AddSeconds(7.25);
        string? reference = frame ? world.Host.Services.GetRequiredService<BestFrameStore>().Write(camera, id, e.StartUtc, BestFrameBytes) : null;
        Assert.NotNull(world.Host.Services.GetRequiredService<ObjectStore>().UpsertDetector(new ObjectRow(id, camera, AnalysisSources.ServerAnalytics, "vehicle", null, e.StartUtc, null, null, 0.8, "site:s:1",
            made ? e.Id : null, null, e.StartUtc, BestFrameAt: frame ? at : null, BestFrameRef: reference, Stream: "sub", Model: "m", ModelVersion: "1")));
        return (id, at);
    }

    private static string IdOf(BoxEvent e) => GlobalIds.Prefix(e.StartUtc) + $"{e.StartUtc.ToUnixTimeMilliseconds():x20}";

    /// <summary>The event, naming the object that <see cref="Object"/> keeps for it, as a read of a plate or a face names the one it was read from.</summary>
    private static BoxEvent Naming(BoxEvent e) => e with { Data = new Dictionary<string, string>(e.Data) { [EnrichmentIngest.ObjectData] = IdOf(e) } };

    private static void Mask(IntegrationWorld world, string camera) => Assert.True(world.Host.Services.GetRequiredService<ZoneStore>().Replace(
        camera, [new Zone("p1", "Window", ZoneKind.PrivacyMask, [new ZonePoint(0.1, 0.1), new ZonePoint(0.4, 0.1), new ZonePoint(0.4, 0.5)], [], null, null, "series-2")]));

    /// <summary>The newest footage: a closed minute, and the one that is being written, from <paramref name="start"/> on.</summary>
    private static void Footage(IntegrationWorld world, long start, bool closed = true, Wire.StreamRole? only = null)
    {
        long now = world.Host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        world.Host.Media.PreviousFootage = asked => only is { } role && asked.Role != role || asked.BeforeUnixMs <= start
            ? new Wire.FootageReply()
            : new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = start, EndUnixMs = now } } };
        world.Host.Media.Segments = _ =>
        {
            var reply = new Wire.SegmentsReply();
            if (closed)
            {
                reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = 60_000, SizeBytes = 10 });
            }

            reply.Segments.Add(new Wire.Segment { StartUnixMs = closed ? start + 60_000 : start, DurationMs = 5_000, SizeBytes = 5, Open = true });
            return reply;
        };
    }

    private static async Task<(string Jpeg, DateTimeOffset At)> PictureAsync(HttpClient program, string path)
    {
        using HttpResponseMessage response = await program.GetAsync($"{Root}/{path}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} -> {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("private, no-cache", response.Headers.NonValidated["Cache-Control"].ToString());
        string at = Assert.Single(response.Headers.GetValues(IntegrationPictures.TakenAtHeader));
        Assert.EndsWith("Z", at, StringComparison.Ordinal);
        return (Convert.ToHexString(await response.Content.ReadAsByteArrayAsync()), DateTimeOffset.Parse(at, CultureInfo.InvariantCulture));
    }

    private static async Task<(HttpStatusCode Status, string? Type, int? RetryAfter)> RefusedAsync(HttpClient program, string path)
    {
        using HttpResponseMessage response = await program.GetAsync($"{Root}/{path}");
        int? retryAfter = response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values) ? int.Parse(values.Single(), NumberStyles.None, CultureInfo.InvariantCulture) : null;
        Assert.False(response.Headers.Contains(IntegrationPictures.TakenAtHeader));
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(response);
        return (status, problem.GetProperty("type").GetString(), retryAfter);
    }

    [Fact]
    public async Task An_events_picture_is_the_best_frame_of_its_object_and_says_when_it_was_taken()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        BoxEvent e = world.Put(world.Event(1));
        (_, DateTimeOffset at) = Object(world, e);

        Assert.Equal((BestFrame, at), await PictureAsync(world.Program(TokenRights.Read | TokenRights.Images), $"events/{e.Id}/image"));

        Assert.Empty(world.Host.Media.StillRequests);
    }

    [Fact]
    public async Task An_event_with_no_best_frame_shows_the_recording_at_its_start()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        BoxEvent none = world.Put(world.Event(1) with { StartUtc = world.Start.AddMinutes(1).AddMilliseconds(400) });
        BoxEvent lost = world.Put(world.Event(2));
        (string id, _) = Object(world, lost);
        File.Delete(world.Host.Services.GetRequiredService<BestFrameStore>().PathOf(world.Host.Services.GetRequiredService<ObjectStore>().Find(id)!.BestFrameRef!)!);
        BoxEvent strange = world.Put(Naming(world.Event(3)));
        Object(world, strange, Two, made: false);

        // The time is the keyframe's, not the one that was asked for.
        Assert.Equal((Recorded, world.Start.AddMinutes(1)), await PictureAsync(program, $"events/{none.Id}/image"));
        Assert.All(world.Host.Media.StillRequests, asked => Assert.Equal(none.StartUtc.ToUnixTimeMilliseconds(), asked.AtMs));
        Assert.Equal((Recorded, lost.StartUtc), await PictureAsync(program, $"events/{lost.Id}/image"));

        // The frame of another camera's object is never the picture of this one's event.
        Assert.Equal((Recorded, strange.StartUtc), await PictureAsync(program, $"events/{strange.Id}/image"));
    }

    [Fact]
    public async Task The_picture_of_a_face_or_a_plate_is_the_whole_frame_and_never_the_crop()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRightRules.All);
        BoxEvent plate = world.Put(Naming(world.Plate(1)));
        BoxEvent face = world.Put(Naming(world.NamedFace(2)));
        EnrichmentCropStore crops = world.Host.Services.GetRequiredService<EnrichmentCropStore>();
        EnrichmentStore reads = world.Host.Services.GetRequiredService<EnrichmentStore>();
        foreach ((BoxEvent e, string module, string kind) in new[] { (plate, "plates", "plate"), (face, "faces", "face") })
        {
            (string of, _) = Object(world, e, made: false, frame: false);
            string id = reads.NewId();
            string crop = crops.Write(module, One, e.StartUtc, id, CropBytes, CropBytes);
            Assert.True(reads.Add(new Enrichment(id, of, module, kind, "recorded", "m", "v1", "{}", 0.9, null, crop, e.StartUtc, e.StartUtc, null)));
        }

        // Only a crop is kept of either: the recording is shown.
        Assert.Equal((Recorded, plate.StartUtc), await PictureAsync(program, $"events/{plate.Id}/image"));
        Assert.Equal((Recorded, face.StartUtc), await PictureAsync(program, $"events/{face.Id}/image"));

        // The object the plate was read from has a best frame, and that is all of what the camera saw.
        (_, DateTimeOffset at) = Object(world, plate, made: false);
        Assert.Equal((BestFrame, at), await PictureAsync(program, $"events/{plate.Id}/image"));
    }

    [Fact]
    public async Task The_cameras_privacy_masks_lie_over_every_picture_as_they_do_in_the_app()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        world.Limit(images: 8);
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        Mask(world, One);
        Footage(world, world.Start.ToUnixTimeMilliseconds() - 90_000);
        BoxEvent framed = world.Put(world.Event(1)), recorded = world.Put(world.Event(2)), open = world.Put(world.Event(3, Two));
        Object(world, framed);
        Object(world, open);

        (string jpeg, _) = await PictureAsync(program, $"events/{framed.Id}/image");
        Assert.Equal(BestFrame + Convert.ToHexString(FakeStillEncoder.MaskedMark), jpeg);
        await PictureAsync(program, $"events/{recorded.Id}/image");
        await PictureAsync(program, $"cameras/{One}/image");
        await PictureAsync(program, $"cameras/{One}/image?at=2026-10-01T08:00:00Z");
        Assert.Equal(4, world.Encoder.Masks.Count);
        Assert.All(world.Encoder.Masks, mask => Assert.StartsWith("data:image/png;base64,", mask, StringComparison.Ordinal));

        // The other camera has none.
        Assert.Equal(BestFrame, (await PictureAsync(program, $"events/{open.Id}/image")).Jpeg);

        // A frame that cannot be masked is not shown: what is shown then is made with the masks as well.
        world.Encoder.MaskAnswer = new StillEncoding.Failed("made up");
        Mask(world, One);
        BoxEvent failing = world.Put(world.Event(4));
        Object(world, failing);
        Assert.Equal(Recorded, (await PictureAsync(program, $"events/{failing.Id}/image")).Jpeg);
        Assert.NotNull(world.Encoder.Masks[^1]);
    }

    [Fact]
    public async Task What_the_token_may_not_see_answers_as_what_does_not_exist_and_a_missing_right_comes_first()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        BoxEvent hidden = world.Put(world.Event(1, Two));
        Object(world, hidden);
        BoxEvent weak = world.Put(world.Event(2, data: [(WeakDetections.Data, WeakDetections.Yes)]));
        BoxEvent ofNoCamera = world.Put(world.Event(3, camera: null));
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images, One);

        string noEvent = await RawAsync(program, "events/no-such-event/image");
        Assert.StartsWith("404 ", noEvent, StringComparison.Ordinal);
        foreach (BoxEvent e in new[] { hidden, weak, ofNoCamera })
        {
            Assert.Equal(noEvent, await RawAsync(program, $"events/{e.Id}/image"));
        }

        string noCamera = await RawAsync(program, "cameras/cam-9/image");
        Assert.StartsWith("404 ", noCamera, StringComparison.Ordinal);
        Assert.Equal(noCamera, await RawAsync(program, $"cameras/{Two}/image"));
        Assert.Equal(noCamera, await RawAsync(program, $"cameras/{Two}/image?at=2026-10-01T08:00:00Z"));
        Assert.Equal(noCamera, await RawAsync(program, "cameras/" + Uri.EscapeDataString("Not a camera id!") + "/image"));
        Assert.Empty(world.Host.Media.StillRequests);

        // Without the right nothing is said of what is there and what is not.
        HttpClient blind = world.Program(TokenRights.Read | TokenRights.Names, One);
        string refused = await RawAsync(blind, "events/no-such-event/image");
        Assert.StartsWith("403 ", refused, StringComparison.Ordinal);
        Assert.Contains("\"right\":\"images\"", refused, StringComparison.Ordinal);
        Assert.Equal(refused, await RawAsync(blind, $"events/{hidden.Id}/image"));
        Assert.Equal(refused, await RawAsync(blind, $"cameras/{One}/image"));
        Assert.Equal(refused, await RawAsync(blind, $"cameras/{Two}/image"));
    }

    [Fact]
    public async Task Without_a_time_a_cameras_picture_is_the_last_one_that_is_fully_written_and_with_one_the_one_of_then()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        long start = world.Start.ToUnixTimeMilliseconds() - 90_000;
        Footage(world, start);

        // The last keyframe of the closed minute; the one that is being written is not touched.
        Assert.Equal((Recorded, DateTimeOffset.FromUnixTimeMilliseconds(start + 59_000)), await PictureAsync(program, $"cameras/{One}/image"));
        Assert.All(world.Host.Media.StillRequests, asked => Assert.Equal(start + 59_999, asked.AtMs));
        Assert.Equal([640], world.Encoder.Widths);

        DateTimeOffset then = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
        Assert.Equal((Recorded, then), await PictureAsync(program, $"cameras/{One}/image?at=2026-10-01T10:00:00.700%2B02:00"));
    }

    [Fact]
    public async Task A_camera_that_records_its_main_stream_alone_has_pictures_too()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        BoxEvent e = world.Put(world.Event(1));
        long start = world.Start.ToUnixTimeMilliseconds() - 90_000;
        Footage(world, start, only: Wire.StreamRole.Main);
        world.Host.Media.Still = (_, stream, at, head) => stream != "main" ? StillAnswers.Status(HttpStatusCode.NotFound)
            : head ? StillAnswers.Place(at / 1000 * 1000) : StillAnswers.Bytes(at / 1000 * 1000);

        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(start + 59_000), (await PictureAsync(program, $"cameras/{One}/image")).At);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero), (await PictureAsync(program, $"cameras/{One}/image?at=2026-10-01T08:00:00Z")).At);
        Assert.Equal(e.StartUtc, (await PictureAsync(program, $"events/{e.Id}/image")).At);
    }

    [Fact]
    public async Task Small_footage_of_long_ago_does_not_pass_for_the_last_picture_while_the_main_stream_records_on()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        long start = world.Start.ToUnixTimeMilliseconds() - 90_000, longAgo = start - 86_400_000;
        world.Host.Media.PreviousFootage = asked => (asked.Role == Wire.StreamRole.Main ? start : longAgo) is var began && asked.BeforeUnixMs <= began
            ? new Wire.FootageReply()
            : new Wire.FootageReply { Ranges = { new Wire.TimeRange { StartUnixMs = began, EndUnixMs = began + 60_000 } } };
        world.Host.Media.Segments = asked => new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = asked.Role == Wire.StreamRole.Main ? start : longAgo, DurationMs = 60_000, SizeBytes = 10 } } };

        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(start + 59_000), (await PictureAsync(program, $"cameras/{One}/image")).At);
    }

    [Fact]
    public async Task A_picture_that_is_still_being_written_is_409_and_says_when_it_will_be_there()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        world.Host.Media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.Conflict);
        BoxEvent e = world.Put(world.Event(0));
        world.Host.Time.Advance(TimeSpan.FromSeconds(20));

        // A segment is a minute long and may have begun with the event: it is written 40 seconds from now at the latest.
        Assert.Equal((HttpStatusCode.Conflict, Problems.StillNotYet, 40), await RefusedAsync(program, $"events/{e.Id}/image"));
        Assert.Equal((HttpStatusCode.Conflict, Problems.StillNotYet, 40), await RefusedAsync(program, $"cameras/{One}/image?at={e.StartUtc.UtcDateTime:yyyy-MM-ddTHH:mm:ss}Z"));

        // A camera whose first segment is being written has no picture yet, and will have one.
        Footage(world, world.Host.Time.GetUtcNow().ToUnixTimeMilliseconds() - 5_000, closed: false);
        Assert.Equal((HttpStatusCode.Conflict, Problems.StillNotYet, 60), await RefusedAsync(program, $"cameras/{One}/image"));

        // Written and not found out about yet: asked again in a moment, never at once.
        world.Host.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal((HttpStatusCode.Conflict, Problems.StillNotYet, 1), await RefusedAsync(program, $"events/{e.Id}/image"));

        // A time that is yet to come is waited for, and asked for again once a day at the least.
        Assert.Equal((HttpStatusCode.Conflict, Problems.StillNotYet, 86_400), await RefusedAsync(program, $"cameras/{One}/image?at=9999-12-31T23:59:59Z"));
    }

    [Fact]
    public async Task A_camera_that_does_not_record_has_no_picture_of_now_and_keeps_those_of_then()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);

        // Nothing was ever recorded.
        Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound, null), await RefusedAsync(program, $"cameras/{One}/image"));

        // Recording is switched off, and what is left is from before.
        Footage(world, world.Start.ToUnixTimeMilliseconds() - 90_000);
        world.Host.Services.GetRequiredService<SettingsStore>().SaveCamera(One, new SettingsLayer { Mode = RecordingMode.Never });
        Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound, null), await RefusedAsync(program, $"cameras/{One}/image"));
        Assert.Empty(world.Host.Media.StillRequests);
        await PictureAsync(program, $"cameras/{One}/image?at=2026-10-01T08:00:00Z");

        // A moment nobody recorded, and an event whose recording is gone.
        world.Host.Media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.NotFound);
        BoxEvent e = world.Put(world.Event(1));
        Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound, null), await RefusedAsync(program, $"cameras/{One}/image?at=2026-10-02T08:00:00Z"));
        Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound, null), await RefusedAsync(program, $"events/{e.Id}/image"));
    }

    [Theory]
    [InlineData("yesterday")]
    [InlineData("")]
    [InlineData("1791878400250")]
    [InlineData("1969-12-31T23:59:59Z")]
    public async Task A_time_that_is_none_is_422(string at)
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();

        (HttpStatusCode status, string? type, _) = await RefusedAsync(world.Program(TokenRights.Read | TokenRights.Images), $"cameras/{One}/image?at={at}");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.Validation), (status, type));
        Assert.Empty(world.Host.Media.StillRequests);
    }

    [Fact]
    public async Task A_deleted_cameras_events_have_no_picture_because_its_privacy_masks_went_with_it()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        Mask(world, One);
        BoxEvent framed = world.Put(world.Event(1)), recorded = world.Put(world.Event(2));
        Object(world, framed);
        world.Host.Services.GetRequiredService<CameraStore>().Delete(One);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(program, $"events/{framed.Id}")).Status);
        Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound, null), await RefusedAsync(program, $"events/{framed.Id}/image"));
        Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound, null), await RefusedAsync(program, $"events/{recorded.Id}/image"));
        Assert.Empty(world.Host.Media.StillRequests);
    }

    [Fact]
    public async Task A_recorder_that_does_not_answer_or_a_picture_that_cannot_be_made_is_503()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);
        BoxEvent e = world.Put(world.Event(1));
        world.Encoder.Answer = new StillEncoding.Failed("made up");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.StillUnavailable, null), await RefusedAsync(program, $"events/{e.Id}/image"));

        world.Host.Media.Down = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await RefusedAsync(program, $"events/{e.Id}/image")).Status);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await RefusedAsync(program, $"cameras/{One}/image")).Status);
    }

    [Fact]
    public async Task Looking_at_pictures_is_audited_once_for_a_camera_and_not_when_there_was_none_to_see()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        await AuditHooksTests.StartAuditAsync(world.Host);
        (AccessToken token, string key) = world.Token(TokenRightRules.All);
        HttpClient program = world.Program(key);
        BoxEvent face = world.Put(world.NamedFace(1)), plate = world.Put(world.Plate(2)), other = world.Put(world.Event(3, Two));

        await PictureAsync(program, $"events/{face.Id}/image");
        await PictureAsync(program, $"events/{plate.Id}/image");
        await PictureAsync(program, $"cameras/{One}/image?at=2026-10-01T08:00:00Z");
        await PictureAsync(program, $"events/{other.Id}/image");
        world.Host.Media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.NotFound);
        await RefusedAsync(program, $"cameras/{Two}/image?at=2026-10-02T08:00:00Z");

        StoredAudit[] rows = [.. (await AuditHooksTests.FlushAuditAsync(world.Host)).Where(row => row.Action == AuditActions.PlaybackViewed).OrderBy(row => row.CameraId, StringComparer.Ordinal)];
        Assert.Equal([(One, 3), (Two, 1)], rows.Select(row => (row.CameraId, row.Count)));
        Assert.All(rows, row => Assert.Equal(("token", token.Id, token.Name, "done"), (row.ActorKind, row.ActorId, row.ActorName, row.Outcome)));
        Assert.Equal($"{token.Name} looked at pictures of Camera 1.", rows[0].Description);
    }

    [Fact]
    public async Task A_picture_of_an_event_that_names_someone_says_nothing_of_it()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        BoxEvent face = world.Put(world.NamedFace(1)), plate = world.Put(world.Plate(2));
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Images);

        foreach (BoxEvent e in new[] { face, plate })
        {
            using HttpResponseMessage answer = await program.GetAsync($"{Root}/events/{e.Id}/image");
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            string headers = string.Join('\n', answer.Headers.Concat(answer.Content.Headers).Select(header => $"{header.Key}: {string.Join(',', header.Value)}"));
            Assert.All([PersonName, PlateText, e.Id, "object-of-the-plate", "Content-Disposition"], value => Assert.DoesNotContain(value, headers, StringComparison.OrdinalIgnoreCase));
        }

        Assert.DoesNotContain(PersonName, world.Host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(PlateText, world.Host.Logs.Text, StringComparison.Ordinal);
    }
}
