using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bullseye.Media.Mp4;
using Bullseye.Tools.GapCheck;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Bullseye.Tests.E2E;

/// <summary>
/// The small recorder from the outside, in one story, because every step needs the one before it: a camera
/// is adopted through the API and then records, plays live and plays back.
/// <para>
/// The story ends with a second camera adopted and recording, with its segments open: deploy/e2e.sh
/// then stops the box and checks that it stopped in order within Docker's stop timeout and left
/// every segment complete. Keep that last step when changing the story.
/// </para>
/// </summary>
public class SmallRecorderTests(ITestOutputHelper output)
{
    private const string AdminPassword = "sim-admin-password";

    /// <summary>
    /// The space limit the test sets: below the free space of any test machine (a CI runner has some
    /// 19 GB usable), so the limit is one the volume can hold, and far above the test's footage.
    /// </summary>
    private const long SpaceLimit = 4L * 1024 * 1024 * 1024;

    /// <summary>An RFC 6381 codec string of H.264: profile, constraints and level, two hex digits each.</summary>
    private const string AvcCodec = "^avc1\\.[0-9A-F]{6}$";

    private static readonly TimeSpan Recorded = TimeSpan.FromSeconds(35);

    private string _step = "starting";

    [Fact]
    public async Task A_camera_adopted_through_the_api_records_without_gaps_plays_live_and_plays_back()
    {
        if (Box.Url is null)
        {
            // Not started by deploy/e2e.sh: there is no box to test.
            return;
        }

        try
        {
            await StoryAsync();
        }
        catch (Exception error)
        {
            throw new XunitException($"Failed at the step \"{_step}\":{Environment.NewLine}{error}");
        }
    }

    private async Task StoryAsync()
    {
        using var box = new Box();

        Step("nothing works without a session; then the admin of the compose file signs in");
        await box.SendAsync(HttpMethod.Get, "devices", expected: HttpStatusCode.Unauthorized);
        await SignInAsync(box);

        Step("short segments, so that closed ones exist within the test's half minute, and a space limit the disk can hold");
        await box.SendAsync(HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["recording.segment_length"] = 10, ["storage.space_limit_bytes"] = SpaceLimit } });

        Step("the wizard: a camera given by its host alone is found on a known ONVIF port other than 80");
        JsonElement moved = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.CameraHost });
        Assert.True(moved.GetProperty("port").GetInt32() == 8899, moved.GetRawText());
        Assert.True(moved.GetProperty("tried").EnumerateArray().Any(port => port.GetProperty("port").GetInt32() == 8899 && port.GetProperty("answer").GetString() == "onvif"), moved.GetRawText());

        Step("the wizard: a camera over HTTPS with a self-signed certificate is trusted on first use, and only then logged in to");
        JsonElement untrusted = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.HttpsCamera }, HttpStatusCode.UnprocessableEntity);
        Assert.True(untrusted.GetProperty("type").GetString() == "urn:bullseye:problem:camera-certificate-untrusted" && untrusted.GetProperty("canTrust").GetBoolean(), untrusted.GetRawText());
        string httpsCameraId = untrusted.GetProperty("cameraId").GetString()!;
        string fingerprint = untrusted.GetProperty("certificate").GetProperty("sha256").GetString()!;
        Assert.Matches("^[0-9A-F]{64}$", fingerprint);
        JsonElement trusted = await box.SendAsync(HttpMethod.Post, $"discovery/cameras/{httpsCameraId}/certificate", new { sha256 = fingerprint });
        Assert.True(trusted.GetProperty("secure").GetBoolean() && trusted.GetProperty("certificate").GetProperty("sha256").GetString() == fingerprint, trusted.GetRawText());
        JsonElement httpsAdoption = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId = httpsCameraId, username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        Assert.True(httpsAdoption.GetProperty("profiles").GetArrayLength() == 2, httpsAdoption.GetRawText());
        await box.SendAsync(HttpMethod.Delete, $"adoptions/{httpsAdoption.GetProperty("id").GetString()}", expected: HttpStatusCode.NoContent);

        Step("the wizard: find the camera by its address, refuse a wrong login, take the right one");
        JsonElement found = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.Camera });
        string cameraId = found.GetProperty("id").GetString()!;
        await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = "not-the-password" }, HttpStatusCode.UnprocessableEntity);
        JsonElement adoption = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        string adoptionId = adoption.GetProperty("id").GetString()!;
        Assert.True(adoption.GetProperty("profiles").GetArrayLength() == 2, adoption.GetRawText());

        Step("the stream test");
        JsonElement test = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/test");
        Assert.True(test.GetProperty("passed").GetBoolean(), test.GetRawText());
        JsonElement main = test.GetProperty("streams").EnumerateArray().Single(stream => stream.GetProperty("role").GetString() == "main");
        Assert.Matches(AvcCodec, main.GetProperty("codec").GetString());
        Assert.True((main.GetProperty("width").GetInt32(), main.GetProperty("height").GetInt32()) == (1280, 720), test.GetRawText());
        Assert.InRange(main.GetProperty("gopSeconds").GetDouble(), 0.9, 1.1);

        Step("start recording");
        DateTimeOffset adopted = DateTimeOffset.UtcNow;
        JsonElement device = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/confirm", expected: HttpStatusCode.Created);
        string id = device.GetProperty("id").GetString()!;

        Step("live: the sub stream over the WebSocket, a description and then MP4, frame after frame");
        await UntilAsync(async () => Status(await box.SendAsync(HttpMethod.Get, "devices"), id) == "online", "the device to be online");
        (string description, List<byte[]> media) = await WatchAsync(box, $"devices/{id}/live/sub", frames: 50);
        using (JsonDocument init = JsonDocument.Parse(description))
        {
            Assert.True(init.RootElement.GetProperty("type").GetString() == "init", description);
            Assert.Matches(AvcCodec, init.RootElement.GetProperty("codec").GetString());
        }

        using (var live = new MemoryStream([.. media.SelectMany(bytes => bytes)]))
        {
            FragmentScan scan = FragmentReader.Read(live);
            Assert.True(scan.Fragments.Count >= 48, $"{scan.Fragments.Count} fragments in fifty messages");
            Assert.All(scan.Fragments, fragment => Assert.Equal(1, fragment.SampleCount));
            // Each frame starts where the one before ended, and lasts one frame of 25 fps.
            uint timescale = scan.Timescales[scan.Fragments[0].TrackId];
            for (int i = 1; i < scan.Fragments.Count; i++)
            {
                Fragment before = scan.Fragments[i - 1];
                Assert.True(scan.Fragments[i].BaseDecodeTime == before.BaseDecodeTime + before.Duration, $"live fragment {i} starts at {scan.Fragments[i].BaseDecodeTime}, not where fragment {i - 1} ended ({before.BaseDecodeTime + before.Duration})");
            }

            double frameMs = scan.Fragments.Average(fragment => fragment.Duration * 1000.0 / timescale);
            Assert.True(frameMs is > 35 and < 45, $"live frames last {frameMs:F1} ms on average, not 40");
        }

        Step("recording for half a minute of footage");
        // Footage reaches a moment when it has been recorded and indexed, not when the clock gets there: on a loaded machine the
        // camera runs behind the clock and the index behind the camera, by seconds. So the wait is for both streams' footage
        // to reach half a minute after the adoption, and "now" below is how far it got.
        DateTimeOffset until = default;
        await UntilAsync(
            async () =>
            {
                JsonElement reached = await box.SendAsync(HttpMethod.Get, $"devices/{id}/coverage?{Range(adopted.AddMinutes(-1), DateTimeOffset.UtcNow)}");
                DateTimeOffset?[] ends = [.. reached.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("ranges").EnumerateArray().Select(range => (DateTimeOffset?)range.GetProperty("end").GetDateTimeOffset()).LastOrDefault())];
                if (ends.Length != 2 || ends.Any(end => end is null) || ends.Min(end => end!.Value) < adopted + Recorded)
                {
                    return false;
                }

                until = ends.Min(end => end!.Value);
                return true;
            },
            "both streams to have recorded half a minute of footage",
            Recorded + TimeSpan.FromSeconds(90));

        Step("the timeline: both streams are covered from a few seconds after adoption to now, in one range each");
        string range = Range(adopted.AddMinutes(-1), until);
        JsonElement coverage = await box.SendAsync(HttpMethod.Get, $"devices/{id}/coverage?{range}");
        Assert.True(coverage.GetProperty("streams").GetArrayLength() == 2, coverage.GetRawText());
        foreach (JsonElement stream in coverage.GetProperty("streams").EnumerateArray())
        {
            JsonElement[] ranges = [.. stream.GetProperty("ranges").EnumerateArray()];
            Assert.True(ranges.Length == 1, stream.GetRawText());
            Assert.True(ranges[0].GetProperty("start").GetDateTimeOffset() < adopted.AddSeconds(10), stream.GetRawText());
            Assert.True(ranges[0].GetProperty("end").GetDateTimeOffset() > until.AddSeconds(-5), stream.GetRawText());
        }

        Assert.True(coverage.GetProperty("drops").GetArrayLength() == 0, coverage.GetRawText());

        Step("playback: the first closed segment of the main stream comes back whole and is what the index says it is");
        JsonElement segments = (await box.SendAsync(HttpMethod.Get, $"devices/{id}/segments?stream=main&{range}")).GetProperty("items");
        JsonElement[] closedSegments = [.. segments.EnumerateArray().Where(segment => !segment.GetProperty("open").GetBoolean())];
        Assert.True(closedSegments.Length > 0, $"no closed segment of the main stream: {segments.GetRawText()}");
        JsonElement closed = closedSegments[0];
        long startMs = closed.GetProperty("start").GetDateTimeOffset().ToUnixTimeMilliseconds();
        using (HttpResponseMessage file = await box.Http.GetAsync($"devices/{id}/recordings/main/{startMs}.mp4"))
        {
            Assert.True(file.StatusCode == HttpStatusCode.OK, $"the segment at {startMs} answered {(int)file.StatusCode}");
            Assert.True(file.Content.Headers.ContentType?.MediaType == "video/mp4", $"the segment came as {file.Content.Headers.ContentType}");
            byte[] bytes = await file.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length == closed.GetProperty("sizeBytes").GetInt64(), $"{bytes.Length} bytes came, the index says {closed.GetRawText()}");
            using var recorded = new MemoryStream(bytes);
            FragmentScan scan = FragmentReader.Read(recorded);
            Assert.False(scan.Truncated, "the closed segment that came back is cut short");
            uint video = scan.Timescales.Keys.Min();
            double milliseconds = scan.Fragments.Where(fragment => fragment.TrackId == video).Sum(fragment => fragment.Duration) * 1000.0 / scan.Timescales[video];
            long indexed = closed.GetProperty("durationMs").GetInt64();
            Assert.InRange(milliseconds, indexed - 50, indexed + 50);
        }

        using (var partial = new HttpRequestMessage(HttpMethod.Get, $"devices/{id}/recordings/main/{startMs}.mp4"))
        {
            partial.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(4, 7);
            using HttpResponseMessage part = await box.Http.SendAsync(partial);
            Assert.True(part.StatusCode == HttpStatusCode.PartialContent, $"a range of the segment answered {(int)part.StatusCode}, not 206");
            Assert.Equal("ftyp", Encoding.ASCII.GetString(await part.Content.ReadAsByteArrayAsync()));
        }

        Step("search stills: the recorded keyframe of the H.264 main and sub streams comes back as a 320 px JPEG, made by the image's own ffmpeg");
        await AssertStillAsync(box, id, "main", startMs, startMs + 3000);
        long subStartMs = (await box.SendAsync(HttpMethod.Get, $"devices/{id}/segments?stream=sub&{range}")).GetProperty("items").EnumerateArray()
            .First(segment => !segment.GetProperty("open").GetBoolean()).GetProperty("start").GetDateTimeOffset().ToUnixTimeMilliseconds();
        await AssertStillAsync(box, id, "sub", subStartMs, subStartMs + 3000);

        Step("the files themselves: every stream covers the whole time, with no gap, no overlap and no stall");
        // This camera's alone: the cameras of other checks on the same box leave their footage, and the expected time is this camera's.
        GapReport report = GapScanner.Scan(
            Box.Recordings,
            TimeSpan.FromMilliseconds(5),
            adopted.AddSeconds(10),
            until.AddSeconds(-5),
            GapCheckOptions.DefaultStallFactor,
            GapCheckOptions.DefaultStallFloor,
            GapCheckOptions.DefaultMaxStallBuckets,
            GapCheckOptions.DefaultMaxStallEvents,
            camera => camera == id);
        output.WriteLine(report.Summary());
        Assert.True(report.IsClean, report.Summary());
        Assert.True(report.Stalls.Count == 0, report.Summary());
        Assert.True(report.Coverage.Count == 2, report.Summary());
        Assert.True(File.Exists(Path.Combine(Box.Recordings, "index.sqlite")), "no index.sqlite in the recordings");

        Step("health: nothing to complain about but what is true of the test machine, and the footage counted");
        // Both figures are the recorder's retention pass's, which runs once a minute: footage of an earlier check may be counted
        // already while the limit set above is not in force yet. Before the first pass there are no figures at all.
        JsonElement health = default;
        await UntilAsync(
            async () => (health = await box.SendAsync(HttpMethod.Get, "health")).GetProperty("storage") is { ValueKind: JsonValueKind.Object } counted
                && counted.GetProperty("usedBytes").GetInt64() > 0 && counted.GetProperty("limitBytes").GetInt64() <= SpaceLimit,
            "the footage to be counted under the limit set",
            TimeSpan.FromSeconds(90));
        output.WriteLine($"health: {health.GetRawText()}");
        JsonElement storage = health.GetProperty("storage");
        // The limit in force is the one set, less the recorder's margin for what is being written.
        long limit = storage.GetProperty("limitBytes").GetInt64();
        Assert.True(limit <= SpaceLimit && limit > SpaceLimit * 0.95, health.GetRawText());
        // The camera writes some 25 GB a day, so 4 GiB holds less than a day. The default retention is the automatic one (decision
        // 42): the box manages the proportion, so "not enough space for the days asked" is never said; what health may say is the
        // info alert that the low quality history is short, and only once the camera has an hour of data to measure.
        Assert.Equal("space", storage.GetProperty("strategy").GetString());
        Assert.All(health.GetProperty("alerts").EnumerateArray(), alert => Assert.True(
            alert.GetProperty("kind").GetString() == "retention-short-history" && alert.GetProperty("severity").GetString() == "info",
            health.GetRawText()));

        Step("a live socket lives no longer than its session: signing out closes it with 4401");
        using (ClientWebSocket watched = await box.SocketAsync($"devices/{id}/live/sub"))
        {
            await box.SendAsync(HttpMethod.Delete, "session", expected: HttpStatusCode.NoContent);
            WebSocketCloseStatus? closedWith = await CloseStatusAsync(watched, "signing out");
            Assert.True((int?)closedWith == 4401, $"signing out closed the live socket with {closedWith}, not 4401");
        }

        await box.SendAsync(HttpMethod.Get, "devices", expected: HttpStatusCode.Unauthorized);
        await SignInAsync(box);

        Step("search stills of H.265: a second camera records, and the keyframe of its first closed segment comes back as a JPEG");
        JsonElement hevcFound = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.HevcCamera });
        JsonElement hevcAdoption = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId = hevcFound.GetProperty("id").GetString(), username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        string hevcAdoptionId = hevcAdoption.GetProperty("id").GetString()!;
        JsonElement hevcTest = await box.SendAsync(HttpMethod.Post, $"adoptions/{hevcAdoptionId}/test");
        Assert.True(hevcTest.GetProperty("passed").GetBoolean(), hevcTest.GetRawText());
        string hevcCodec = hevcTest.GetProperty("streams").EnumerateArray().Single(stream => stream.GetProperty("role").GetString() == "main").GetProperty("codec").GetString() ?? "";
        Assert.True(hevcCodec.StartsWith("hvc1", StringComparison.OrdinalIgnoreCase) || hevcCodec.StartsWith("hev1", StringComparison.OrdinalIgnoreCase), $"The second camera's main stream is H.265 (hvc1 or hev1), not {hevcCodec}.");
        DateTimeOffset hevcAdopted = DateTimeOffset.UtcNow;
        string hevcId = (await box.SendAsync(HttpMethod.Post, $"adoptions/{hevcAdoptionId}/confirm", expected: HttpStatusCode.Created)).GetProperty("id").GetString()!;
        long hevcStartMs = 0;
        await UntilAsync(
            async () =>
            {
                JsonElement listed = (await box.SendAsync(HttpMethod.Get, $"devices/{hevcId}/segments?stream=main&{Range(hevcAdopted.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1))}")).GetProperty("items");
                JsonElement[] done = [.. listed.EnumerateArray().Where(segment => !segment.GetProperty("open").GetBoolean() && segment.GetProperty("durationMs").GetInt64() >= 4000)];
                if (done.Length == 0)
                {
                    return false;
                }

                hevcStartMs = done[0].GetProperty("start").GetDateTimeOffset().ToUnixTimeMilliseconds();
                return true;
            },
            "the H.265 camera to have a closed segment",
            TimeSpan.FromSeconds(90));
        await AssertStillAsync(box, hevcId, "main", hevcStartMs, hevcStartMs + 3000);
        await box.SendAsync(HttpMethod.Delete, $"devices/{hevcId}", expected: HttpStatusCode.NoContent);

        Step("removing the camera stops its recording; the footage stays");
        await box.SendAsync(HttpMethod.Delete, $"devices/{id}", expected: HttpStatusCode.NoContent);
        await UntilAsync(async () => (await box.SendAsync(HttpMethod.Get, "devices")).GetProperty("items").GetArrayLength() == 0, "the device to be gone");
        Assert.True(Directory.EnumerateFiles(Path.Combine(Box.Recordings, id), "*.mp4", SearchOption.AllDirectories).Any(), "the footage went with the camera");

        Step("a camera with one stream, adopted the same way and left recording: the script stops the box while its segment is open");
        JsonElement single = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.SingleStreamCamera });
        JsonElement second = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId = single.GetProperty("id").GetString(), username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        string secondAdoption = second.GetProperty("id").GetString()!;
        Assert.True(second.GetProperty("profiles").GetArrayLength() == 1, second.GetRawText());
        JsonElement secondTest = await box.SendAsync(HttpMethod.Post, $"adoptions/{secondAdoption}/test");
        Assert.True(secondTest.GetProperty("passed").GetBoolean(), secondTest.GetRawText());
        DateTimeOffset secondAdopted = DateTimeOffset.UtcNow;
        string secondId = (await box.SendAsync(HttpMethod.Post, $"adoptions/{secondAdoption}/confirm", expected: HttpStatusCode.Created)).GetProperty("id").GetString()!;
        Assert.NotEqual(id, secondId);
        await UntilAsync(
            async () =>
            {
                JsonElement listed = (await box.SendAsync(HttpMethod.Get, $"devices/{secondId}/segments?stream=main&{Range(secondAdopted.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1))}")).GetProperty("items");
                return listed.EnumerateArray().Any(segment => segment.GetProperty("open").GetBoolean() && segment.GetProperty("sizeBytes").GetInt64() > 0);
            },
            "the second camera to have an open segment");
        Step("done");
    }

    /// <summary>
    /// Asks for the still of a moment inside a closed segment and checks what came: a JPEG 320 px wide, made from the keyframe
    /// the answer names (which lies in the segment, at or before the moment); and that the same ask again gives the same bytes
    /// (from the cache). The picture is made by the ffmpeg in the image from the fragment our own recorder wrote.
    /// </summary>
    private static async Task AssertStillAsync(Box box, string id, string stream, long segmentStartMs, long atMs)
    {
        string path = $"devices/{id}/footage/still?stream={stream}&at={atMs}";
        byte[] first;
        using (HttpResponseMessage response = await box.Http.GetAsync(path))
        {
            string text = response.StatusCode == HttpStatusCode.OK ? string.Empty : await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"the {stream} still at {atMs} answered {(int)response.StatusCode}: {text}");
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
            long keyframe = long.Parse(response.Headers.GetValues("X-Bullseye-Still-At").Single(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(keyframe, segmentStartMs, atMs);
            first = await response.Content.ReadAsByteArrayAsync();
        }

        Assert.True(first.Length > 4 && first[0] == 0xFF && first[1] == 0xD8, $"the {stream} still is not a JPEG ({first.Length} bytes)");
        Assert.Equal(320, JpegWidth(first));
        using HttpResponseMessage again = await box.Http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first, await again.Content.ReadAsByteArrayAsync());
    }

    /// <summary>The width in the first start-of-frame marker of a JPEG.</summary>
    private static int JpegWidth(byte[] jpeg)
    {
        int at = 2;
        while (at + 9 < jpeg.Length)
        {
            if (jpeg[at] != 0xFF)
            {
                at++;
                continue;
            }

            byte marker = jpeg[at + 1];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return (jpeg[at + 7] << 8) | jpeg[at + 8];
            }

            at += 2 + ((jpeg[at + 2] << 8) | jpeg[at + 3]);
        }

        throw new InvalidOperationException("No start-of-frame marker in the picture.");
    }

    private void Step(string step)
    {
        _step = step;
        output.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {step}");
    }

    private static async Task SignInAsync(Box box)
    {
        await box.SendAsync(HttpMethod.Post, "session", new { username = "admin", password = AdminPassword });
        JsonElement session = await box.SendAsync(HttpMethod.Get, "session");
        Assert.True(session.GetProperty("state").GetString() == "signedIn", session.GetRawText());
    }

    private static string Range(DateTimeOffset from, DateTimeOffset to) =>
        $"from={Uri.EscapeDataString(from.ToString("o"))}&to={Uri.EscapeDataString(to.ToString("o"))}";

    private static string? Status(JsonElement devices, string id) =>
        devices.GetProperty("items").EnumerateArray().Where(device => device.GetProperty("id").GetString() == id).Select(device => device.GetProperty("status").GetString()).FirstOrDefault();

    private static async Task UntilAsync(Func<Task<bool>> condition, string what, TimeSpan? longest = null)
    {
        TimeSpan wait = longest ?? TimeSpan.FromSeconds(30);
        DateTimeOffset deadline = DateTimeOffset.UtcNow + wait;
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, $"Waited {wait.TotalSeconds:0} s for {what}.");
            await Task.Delay(500);
        }
    }

    /// <summary>Reads and drops what a socket sends until the box closes it; the code it closed with.</summary>
    private static async Task<WebSocketCloseStatus?> CloseStatusAsync(ClientWebSocket socket, string after)
    {
        byte[] buffer = new byte[1024 * 1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                WebSocketReceiveResult part = await socket.ReceiveAsync(buffer, timeout.Token);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return socket.CloseStatus;
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            Assert.Fail($"The box did not close the live socket within 10 s of {after}.");
            throw;
        }
    }

    /// <summary>
    /// Opens a live socket and reads the description (the first text message; later ones say the
    /// camera's clock moved) and the given number of binary messages after the init segment. A
    /// socket the box closes with "try again", or that delivers too little within 20 s, is opened again.
    /// </summary>
    private static async Task<(string Description, List<byte[]> Media)> WatchAsync(Box box, string path, int frames)
    {
        string outcome = "nothing yet";
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(1000);
            }

            using ClientWebSocket socket = await box.SocketAsync(path);
            byte[] buffer = new byte[4 * 1024 * 1024];
            string? description = null;
            var media = new List<byte[]>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                while (media.Count < frames + 1)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await socket.ReceiveAsync(buffer, timeout.Token);
                        message.Write(buffer, 0, part.Count);
                    }
                    while (!part.EndOfMessage);

                    if (part.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    if (part.MessageType == WebSocketMessageType.Text)
                    {
                        description ??= Encoding.UTF8.GetString(message.ToArray());
                    }
                    else
                    {
                        media.Add(message.ToArray());
                    }
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                outcome = $"{media.Count} messages within 20 s";
                continue;
            }

            if (description is not null && media.Count == frames + 1)
            {
                return (description, media);
            }

            outcome = $"closed with {socket.CloseStatus} after {media.Count} messages";
        }

        Assert.Fail($"The live socket {path} did not deliver {frames} frames in ten tries; the last one: {outcome}.");
        throw new InvalidOperationException("unreachable");
    }
}
