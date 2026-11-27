using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Enrolling from an uploaded photo (1h Q6, the faces docs' second gap). The browser decodes the photo and sends only its pixels, as a
/// multipart request under the model test's picture limits; the AI host's faces detector counts every face and embeds exactly one. The
/// photo is refused with no face, two faces, or a face under <c>faces.min_size</c> (and the 80 px floor); a preview comes first, then the
/// save, which keeps only the crop, with no metadata, as a sample of source <c>upload</c> and no camera. It needs faces manage on every
/// camera, is audited, idempotent, and follows the 20-sample cap. Synthetic faces only: a fake worker and made-up vectors.
/// </summary>
public sealed class FacePhotoUploadTests
{
    private const string Check = "api/v1/faces/photos/check";
    private const string Enrol = "api/v1/faces/photos/enrol";
    private const string People = "api/v1/faces/identities";
    private const string Location = "GPS 55.7558N 37.6173E";

    /// <summary>A JPEG the worker sends back with an EXIF segment and a comment in it, which must never reach the disk.</summary>
    internal static readonly byte[] CropWithMetadata = BuildJpeg();

    private static byte[] BuildJpeg()
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        void Segment(byte marker, byte[] body)
        {
            bytes.AddRange([0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)((body.Length + 2) & 0xFF)]);
            bytes.AddRange(body);
        }

        Segment(0xE0, [.. "JFIF\0"u8.ToArray(), 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        Segment(0xE1, [.. "Exif\0\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(Location)]);
        Segment(0xFE, Encoding.ASCII.GetBytes("Phone XYZ"));
        Segment(0xDB, new byte[65]);
        Segment(0xDA, [1, 1, 0, 0, 63, 0]);
        bytes.AddRange([0x12, 0x34, 0x56, 0xFF, 0xD9]);
        return [.. bytes];
    }

    /// <summary>The worker's faces models, faked: what it answers is set by the test; every request is kept.</summary>
    private sealed class PhotoWorker : ITier2Runner
    {
        public List<FacePhotoRequest> Asked { get; } = [];

        public int Faces { get; set; } = 1;

        public int SizePx { get; set; } = 140;

        public double Quality { get; set; } = 0.8;

        public string Refused { get; set; } = string.Empty;

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation) =>
            Task.FromException<Tier2Reply>(new AiHostUnavailableException("No jobs here."));

        public Task<FacePhotoReply> ReadFacePhotoAsync(FacePhotoRequest request, CancellationToken cancellation)
        {
            lock (Asked)
            {
                Asked.Add(request);
            }

            var reply = new FacePhotoReply { Refused = Refused, Faces = Faces };
            if (Refused.Length == 0 && Faces == 1)
            {
                reply.ValueJson = $$"""{"box":[10,10,{{SizePx}},{{SizePx}}],"quality":{{Quality.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"size_px":{{SizePx}}}""";
                reply.Confidence = 0.9;
                reply.CropJpeg = ByteString.CopyFrom(CropWithMetadata);
                reply.Model = "arcface";
                reply.ModelVersion = "1";
                reply.Vector.AddRange(FaceSightingsApiTests.FaceOf(5));
            }

            return Task.FromResult(reply);
        }
    }

    private static async Task<(ControlHostFixture Host, PhotoWorker Worker)> StartAsync()
    {
        var worker = new PhotoWorker();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton(FacesApiTests.FacesAvailable());
            services.AddSingleton<ITier2Runner>(worker);
        });
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();
        return (host, worker);
    }

    private static MultipartFormDataContent Photo(int width = 64, int height = 48, int? bytes = null)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(width.ToString(System.Globalization.CultureInfo.InvariantCulture)), "width" },
            { new StringContent(height.ToString(System.Globalization.CultureInfo.InvariantCulture)), "height" },
        };
        var pixels = new ByteArrayContent(new byte[bytes ?? (width * height * 3)]);
        pixels.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(pixels, "pixels", "pixels.bgr");
        return form;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static async Task<string> CheckAsync(HttpClient client) =>
        (await Json(await client.PostAsync(Check, Photo()), HttpStatusCode.OK)).GetProperty("token").GetString()!;

    private static async Task<HttpClient> UserAsync(ControlHostFixture host, ScopedUser user, byte octet)
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet}"));
        await user.SignInAsync(host, client);
        return client;
    }

    private static string[] Files(ControlHostFixture host) =>
        [.. Directory.EnumerateFiles(host.DataDirectory, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith("-wal", StringComparison.Ordinal) && !path.EndsWith("-shm", StringComparison.Ordinal) && !path.EndsWith(".db", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

    [Fact]
    public async Task A_photo_with_one_face_is_previewed_then_enrolled_keeping_only_its_crop_with_no_metadata()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            await AuditHooksTests.StartAuditAsync(host);
            string[] before = Files(host);

            JsonElement preview = await Json(await host.Client.PostAsync(Check, Photo()), HttpStatusCode.OK);

            // Only the pixels went to the worker, at their size; the preview is the face's crop, and nothing is on the disk yet.
            FacePhotoRequest asked = Assert.Single(worker.Asked);
            Assert.Equal("faces", asked.Module);
            Assert.Equal((64, 48, 64 * 48 * 3), (asked.Width, asked.Height, asked.Bgr.Length));
            Assert.StartsWith("data:image/jpeg;base64,", preview.GetProperty("crop").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Exif", Encoding.ASCII.GetString(Convert.FromBase64String(preview.GetProperty("crop").GetString()!["data:image/jpeg;base64,".Length..])), StringComparison.Ordinal);
            Assert.Equal(140, preview.GetProperty("sizePx").GetInt32());
            Assert.False(preview.TryGetProperty("vector", out _));
            Assert.Equal(before, Files(host));

            JsonElement person = await Json(await host.Client.PostAsJsonAsync(Enrol, new { token = preview.GetProperty("token").GetString(), name = "Person U" }),
                HttpStatusCode.Created);

            string id = person.GetProperty("id").GetString()!;
            FaceSample sample = Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(id));
            Assert.Equal("upload", sample.Source);
            Assert.Null(sample.CameraId);
            Assert.Null(sample.SourceObjectId);
            // One new file: the crop, its metadata stripped. The photo itself was never sent, and nothing else is kept of it.
            string crop = Assert.Single(Files(host).Except(before));
            byte[] kept = await File.ReadAllBytesAsync(crop);
            string text = Encoding.ASCII.GetString(kept);
            Assert.DoesNotContain("Exif", text, StringComparison.Ordinal);
            Assert.DoesNotContain("GPS", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Phone", text, StringComparison.Ordinal);
            Assert.Equal([0xFF, 0xD8], kept[..2]);
            Assert.Equal([0xFF, 0xD9], kept[^2..]);

            IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
            Assert.Single(audit, entry => entry.Target == AuditTargets.Identity(id) && entry.Description.Contains("uploaded photo", StringComparison.Ordinal));
            Assert.DoesNotContain("Person U", host.Logs.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_photo_added_to_a_chosen_person_once_however_often_it_is_saved()
    {
        (ControlHostFixture host, _) = await StartAsync();
        await using (host)
        {
            await AuditHooksTests.StartAuditAsync(host);
            string person = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person A" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            string token = await CheckAsync(host.Client);

            JsonElement added = await Json(await host.Client.PostAsJsonAsync(Enrol, new { token, identityId = person }), HttpStatusCode.OK);
            JsonElement again = await Json(await host.Client.PostAsJsonAsync(Enrol, new { token, identityId = person }), HttpStatusCode.OK);

            Assert.Equal(person, added.GetProperty("id").GetString());
            Assert.Equal(added.GetProperty("samples")[0].GetProperty("id").GetString(), again.GetProperty("samples")[0].GetProperty("id").GetString());
            Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(person));
            IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
            Assert.Single(audit, entry => entry.Target == AuditTargets.Identity(person) && entry.Description.Contains("uploaded photo", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task A_photo_without_exactly_one_face_is_refused_and_leaves_nothing(int faces)
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            worker.Faces = faces;
            string[] before = Files(host);

            using HttpResponseMessage refused = await host.Client.PostAsync(Check, Photo());

            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            string body = await refused.Content.ReadAsStringAsync();
            Assert.Contains(faces == 0 ? "No face" : "2 faces", body, StringComparison.Ordinal);
            Assert.Equal(before, Files(host));
            Assert.Empty(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
        }
    }

    [Fact]
    public async Task A_face_under_faces_min_size_or_the_floor_or_too_blurred_is_refused()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { FaceMinSize = 120 });
            worker.SizePx = 100;
            using HttpResponseMessage underSetting = await host.Client.PostAsync(Check, Photo());
            host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { FaceMinSize = 40 });
            worker.SizePx = 60;
            using HttpResponseMessage underFloor = await host.Client.PostAsync(Check, Photo());
            worker.SizePx = 140;
            worker.Quality = 0.1;
            using HttpResponseMessage blurred = await host.Client.PostAsync(Check, Photo());

            Assert.Equal(HttpStatusCode.UnprocessableEntity, underSetting.StatusCode);
            Assert.Contains("120", await underSetting.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, underFloor.StatusCode);
            Assert.Contains("80", await underFloor.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, blurred.StatusCode);
        }
    }

    [Fact]
    public async Task Uploads_need_faces_manage_on_every_camera()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 61);
            HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 62);
            HttpClient ann = await UserAsync(host, ScopedUser.ViewOnly("ann", "gate", "yard") with { Features = FaceAccessTests.Manages }, 63);
            string token = await CheckAsync(host.Client);

            using HttpResponseMessage viewer = await vic.PostAsync(Check, Photo());
            using HttpResponseMessage someCameras = await max.PostAsync(Check, Photo());
            using HttpResponseMessage someCamerasSave = await max.PostAsJsonAsync(Enrol, new { token, name = "Person M" });
            using HttpResponseMessage everyCamera = await ann.PostAsync(Check, Photo());
            // A preview is its maker's: another manager's save of it finds nothing.
            using HttpResponseMessage notTheirs = await ann.PostAsJsonAsync(Enrol, new { token, name = "Person N" });

            Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, someCameras.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, someCamerasSave.StatusCode);
            Assert.Equal(HttpStatusCode.OK, everyCamera.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, notTheirs.StatusCode);
            // The refused ones never reached the worker.
            Assert.Equal(2, worker.Asked.Count);
            Assert.Empty(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
        }
    }

    [Fact]
    public async Task The_upload_is_multipart_within_the_picture_limits()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            using HttpResponseMessage json = await host.Client.PostAsJsonAsync(Check, new { width = 64, height = 48 });
            // Said in Content-Length: refused before a byte is read.
            using var huge = new StreamContent(new MemoryStream(new byte[16]));
            huge.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=x");
            huge.Headers.ContentLength = FacePhotoLimitsBytes + 1;
            using HttpResponseMessage tooLarge = await host.Client.PostAsync(Check, huge);
            // Chunked, with no length: refused once it passes the cap.
            using MultipartFormDataContent overCap = Photo(width: 1280, height: 960, bytes: (int)FacePhotoLimitsBytes);
            using var chunked = new HttpRequestMessage(HttpMethod.Post, Check) { Content = overCap };
            chunked.Headers.TransferEncodingChunked = true;
            using HttpResponseMessage tooLong = await host.Client.SendAsync(chunked);
            using HttpResponseMessage wrongRows = await host.Client.PostAsync(Check, Photo(bytes: (64 * 48 * 3) - 1));
            using HttpResponseMessage wide = await host.Client.PostAsync(Check, Photo(width: ModelLimits.MaxTestSide + 1, height: 2));
            using HttpResponseMessage many = await host.Client.PostAsync(Check, Photo(width: 1280, height: 1280, bytes: 3));
            using HttpResponseMessage nothing = await host.Client.PostAsync(Check, new MultipartFormDataContent { { new StringContent("64"), "width" } });

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, json.StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLong.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongRows.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, wide.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, many.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, nothing.StatusCode);
            Assert.Empty(worker.Asked);
        }
    }

    [Fact]
    public async Task A_photo_from_another_site_is_refused()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            using var crossSite = new HttpRequestMessage(HttpMethod.Post, Check) { Content = Photo() };
            crossSite.Headers.Add("Origin", "http://198.51.100.20");

            using HttpResponseMessage refused = await host.Client.SendAsync(crossSite);

            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Empty(worker.Asked);
        }
    }

    [Fact]
    public async Task A_photo_follows_the_twenty_sample_cap_replacing_only_a_worse_sample()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            string person = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person A" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            FaceSampleStore samples = host.Services.GetRequiredService<FaceSampleStore>();
            var crops = host.Services.GetRequiredService<EnrichmentCropStore>();
            for (int n = 0; n < FaceSampleStore.MostPerIdentity; n++)
            {
                string crop = crops.Write("faces_gallery", person, host.Time.GetUtcNow(), $"s{n}", [0xFF, 0xD8, (byte)n, 0xFF, 0xD9]);
                Assert.NotNull(samples.Add(person, crop, "upload", null, 0.5 + (n * 0.01), "arcface", "1", FaceSightingsApiTests.FaceOf(5), "admin"));
            }

            worker.Quality = 0.4;
            string worse = await CheckAsync(host.Client);
            using HttpResponseMessage refused = await host.Client.PostAsJsonAsync(Enrol, new { token = worse, identityId = person });
            worker.Quality = 0.95;
            string better = await CheckAsync(host.Client);
            await Json(await host.Client.PostAsJsonAsync(Enrol, new { token = better, identityId = person }), HttpStatusCode.OK);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            IReadOnlyList<FaceSample> kept = samples.Samples(person);
            Assert.Equal(FaceSampleStore.MostPerIdentity, kept.Count);
            Assert.Equal(0.95, kept.Max(sample => sample.Quality), 4);
            Assert.DoesNotContain(kept, sample => sample.Quality < 0.505);
        }
    }

    [Fact]
    public async Task A_saved_photo_is_never_enrolled_again_once_its_person_is_deleted()
    {
        // PR 512 review B1: a token replayed after its person was deleted must not bring the deleted face back, into anyone.
        (ControlHostFixture host, _) = await StartAsync();
        await using (host)
        {
            string q = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person Q" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            string[] before = Files(host);
            string token = await CheckAsync(host.Client);
            string p = (await Json(await host.Client.PostAsJsonAsync(Enrol, new { token, name = "Person P" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            using (HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{p}?confirm={p}"))
            {
                Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            }

            using HttpResponseMessage again = await host.Client.PostAsJsonAsync(Enrol, new { token, name = "Person P" });
            using HttpResponseMessage elsewhere = await host.Client.PostAsJsonAsync(Enrol, new { token, identityId = q });

            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
            Assert.Equal(["Person Q"], host.Services.GetRequiredService<IdentityStore>().List("faces", "person").Select(person => person.Name));
            Assert.Empty(host.Services.GetRequiredService<FaceSampleStore>().Samples(q));
            Assert.Equal(before, Files(host));
        }
    }

    [Fact]
    public async Task A_saved_photo_is_never_enrolled_again_once_its_person_is_merged_away()
    {
        // PR 512 review B1, after PR 511: P merged into Q takes P's face with it; the token never adds it a second time, to anyone.
        (ControlHostFixture host, _) = await StartAsync();
        await using (host)
        {
            string q = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person Q" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            string token = await CheckAsync(host.Client);
            string p = (await Json(await host.Client.PostAsJsonAsync(Enrol, new { token, name = "Person P" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            await Json(await host.Client.PostAsJsonAsync($"{People}/{q}/merge", new { from = p, confirm = "Person P" }), HttpStatusCode.OK);
            string[] merged = Files(host);

            using HttpResponseMessage again = await host.Client.PostAsJsonAsync(Enrol, new { token, name = "Person P" });
            using HttpResponseMessage into = await host.Client.PostAsJsonAsync(Enrol, new { token, identityId = q });

            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, into.StatusCode);
            Assert.Equal(["Person Q"], host.Services.GetRequiredService<IdentityStore>().List("faces", "person").Select(person => person.Name));
            Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(q));
            Assert.Equal(merged, Files(host));
        }
    }

    [Fact]
    public async Task A_saved_photo_replayed_for_another_person_is_refused()
    {
        (ControlHostFixture host, _) = await StartAsync();
        await using (host)
        {
            string a = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person A" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            string b = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person B" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
            string token = await CheckAsync(host.Client);
            await Json(await host.Client.PostAsJsonAsync(Enrol, new { token, identityId = a }), HttpStatusCode.OK);

            using HttpResponseMessage other = await host.Client.PostAsJsonAsync(Enrol, new { token, identityId = b });
            using HttpResponseMessage named = await host.Client.PostAsJsonAsync(Enrol, new { token, name = "Person N" });

            Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, named.StatusCode);
            Assert.Empty(host.Services.GetRequiredService<FaceSampleStore>().Samples(b));
            Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(a));
            Assert.Equal(2, host.Services.GetRequiredService<IdentityStore>().List("faces", "person").Count);
        }
    }

    [Fact]
    public async Task A_preview_expires_and_a_manager_holds_only_a_few()
    {
        (ControlHostFixture host, _) = await StartAsync();
        await using (host)
        {
            string old = await CheckAsync(host.Client);
            host.Time.Advance(FacePhotoHolds.HeldFor + TimeSpan.FromSeconds(1));
            using HttpResponseMessage expired = await host.Client.PostAsJsonAsync(Enrol, new { token = old, name = "Person E" });

            string[] tokens = [.. await Task.WhenAll(Enumerable.Range(0, FacePhotoHolds.MostPerUser + 1).Select(_ => CheckAsync(host.Client)))];
            int kept = 0;
            foreach (string token in tokens)
            {
                using HttpResponseMessage saved = await host.Client.PostAsJsonAsync(Enrol, new { token, name = $"Person {kept}" });
                kept += saved.StatusCode == HttpStatusCode.Created ? 1 : 0;
            }

            Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
            Assert.Equal(FacePhotoHolds.MostPerUser, kept);
            // On an idle server the held faces leave memory by themselves once they expire.
            host.Time.Advance(FacePhotoHolds.HeldFor + FacePhotoHolds.SweepEvery);
            Assert.Equal(0, host.Services.GetRequiredService<FacePhotoHolds>().Count);
        }
    }

    [Fact]
    public async Task A_check_waits_its_turn_only_a_while_then_answers_busy()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            FacePhotoHolds holds = host.Services.GetRequiredService<FacePhotoHolds>();
            holds.WaitFor = TimeSpan.FromMilliseconds(200);
            await holds.ReadAlone.WaitAsync();
            try
            {
                using HttpResponseMessage busy = await host.Client.PostAsync(Check, Photo());

                Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
                Assert.Contains("busy", await busy.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
                Assert.Empty(worker.Asked);
            }
            finally
            {
                holds.ReadAlone.Release();
            }
        }
    }

    [Fact]
    public async Task A_photo_that_arrives_too_slowly_is_refused_and_frees_the_turn()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            FacePhotoHolds holds = host.Services.GetRequiredService<FacePhotoHolds>();
            holds.ReadFor = TimeSpan.FromMilliseconds(300);
            using var slow = new StreamContent(new StallingStream("--x\r\nContent-Disposition: form-data; name=\"width\"\r\n\r\n64\r\n"u8.ToArray()));
            slow.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=x");
            using var request = new HttpRequestMessage(HttpMethod.Post, Check) { Content = slow };
            request.Headers.TransferEncodingChunked = true;

            using HttpResponseMessage refused = await host.Client.SendAsync(request);
            using HttpResponseMessage next = await host.Client.PostAsync(Check, Photo());

            Assert.Equal(HttpStatusCode.RequestTimeout, refused.StatusCode);
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
            Assert.Single(worker.Asked);
        }
    }

    [Fact]
    public async Task A_width_or_height_sent_again_after_the_pixels_is_refused()
    {
        (ControlHostFixture host, PhotoWorker worker) = await StartAsync();
        await using (host)
        {
            using MultipartFormDataContent form = Photo();
            form.Add(new StringContent("32"), "width");

            using HttpResponseMessage refused = await host.Client.PostAsync(Check, form);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Empty(worker.Asked);
        }
    }

    /// <summary>A body that sends its first bytes and then nothing more until the request is given up.</summary>
    private sealed class StallingStream(byte[] first) : Stream
    {
        private bool _sent;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                first.CopyTo(buffer);
                return first.Length;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>The upload's cap: the largest picture's rows and the form around them.</summary>
    private const long FacePhotoLimitsBytes = Bullseye.Control.Host.Faces.FacePhotos.MaxRequestBytes;
}
