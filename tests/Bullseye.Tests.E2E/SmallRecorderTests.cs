using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bullseye.Media.Mp4;
using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.E2E;

/// <summary>
/// Phase 1 from the outside, in one story, because every step needs the one before it: a camera
/// is adopted through the API and then records, plays live and plays back.
/// <para>
/// The story ends with a second camera adopted and recording, with its segments open: deploy/e2e.sh
/// then stops the box and checks that it stopped in order within Docker's stop timeout and left
/// every segment complete. Keep that last step when changing the story.
/// </para>
/// </summary>
public class SmallRecorderTests
{
    private const string AdminPassword = "sim-admin-password";

    private static readonly TimeSpan Recorded = TimeSpan.FromSeconds(35);

    /// <summary>
    /// The warnings a test machine's disk earns: it holds less than the 30 days asked for by default
    /// (a CI runner has some 20 GB free), so the space limit is cut to it and does not reach the target.
    /// </summary>
    private static readonly HashSet<string?> SmallDisk = ["retention-limit-unreachable", "retention-target-not-met"];

    [Fact]
    public async Task A_camera_adopted_through_the_api_records_without_gaps_plays_live_and_plays_back()
    {
        if (Box.Url is null)
        {
            // Not started by deploy/e2e.sh: there is no box to test.
            return;
        }

        using var box = new Box();

        // Nothing works without a session; then the admin of the compose file signs in.
        await box.SendAsync(HttpMethod.Get, "devices", expected: HttpStatusCode.Unauthorized);
        await SignInAsync(box);

        // Short segments, so that closed ones exist within the test's half minute.
        await box.SendAsync(HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["recording.segment_length"] = 10 } });

        // The wizard: find by address, log in, test, start recording.
        JsonElement found = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.Camera });
        string cameraId = found.GetProperty("id").GetString()!;
        await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = "not-the-password" }, HttpStatusCode.UnprocessableEntity);
        JsonElement adoption = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        string adoptionId = adoption.GetProperty("id").GetString()!;
        Assert.Equal(2, adoption.GetProperty("profiles").GetArrayLength());

        JsonElement test = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/test");
        Assert.True(test.GetProperty("passed").GetBoolean(), test.GetRawText());
        JsonElement main = test.GetProperty("streams").EnumerateArray().Single(stream => stream.GetProperty("role").GetString() == "main");
        Assert.StartsWith("avc1.", main.GetProperty("codec").GetString(), StringComparison.Ordinal);
        Assert.Equal((1280, 720), (main.GetProperty("width").GetInt32(), main.GetProperty("height").GetInt32()));
        Assert.InRange(main.GetProperty("gopSeconds").GetDouble(), 0.9, 1.1);

        DateTimeOffset adopted = DateTimeOffset.UtcNow;
        JsonElement device = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/confirm", expected: HttpStatusCode.Created);
        string id = device.GetProperty("id").GetString()!;

        // Live: the sub stream over the WebSocket, a description and then MP4, within seconds of adoption.
        await UntilAsync(async () => Status(await box.SendAsync(HttpMethod.Get, "devices"), id) == "online", "the device to be online");
        (string description, List<byte[]> media) = await WatchAsync(box, $"devices/{id}/live/sub", frames: 50);
        Assert.Contains("\"codec\":\"avc1.", description, StringComparison.Ordinal);
        using (var live = new MemoryStream([.. media.SelectMany(bytes => bytes)]))
        {
            FragmentScan scan = FragmentReader.Read(live);
            Assert.True(scan.Fragments.Count >= 48, $"{scan.Fragments.Count} fragments in fifty messages");
            Assert.All(scan.Fragments, fragment => Assert.Equal(1, fragment.SampleCount));
        }

        await Task.Delay(Recorded);
        DateTimeOffset until = DateTimeOffset.UtcNow;

        // The timeline: both streams are covered from a few seconds after adoption to now, in one range each.
        string range = Range(adopted.AddMinutes(-1), until);
        JsonElement coverage = await box.SendAsync(HttpMethod.Get, $"devices/{id}/coverage?{range}");
        Assert.Equal(2, coverage.GetProperty("streams").GetArrayLength());
        foreach (JsonElement stream in coverage.GetProperty("streams").EnumerateArray())
        {
            JsonElement only = Assert.Single(stream.GetProperty("ranges").EnumerateArray());
            Assert.True(only.GetProperty("start").GetDateTimeOffset() < adopted.AddSeconds(10), stream.GetRawText());
            Assert.True(only.GetProperty("end").GetDateTimeOffset() > until.AddSeconds(-5), stream.GetRawText());
        }

        Assert.Empty(coverage.GetProperty("drops").EnumerateArray());

        // Playback: the first closed segment of the main stream comes back whole and is what the index says it is.
        JsonElement segments = (await box.SendAsync(HttpMethod.Get, $"devices/{id}/segments?stream=main&{range}")).GetProperty("items");
        JsonElement closed = segments.EnumerateArray().First(segment => !segment.GetProperty("open").GetBoolean());
        long startMs = closed.GetProperty("start").GetDateTimeOffset().ToUnixTimeMilliseconds();
        using (HttpResponseMessage file = await box.Http.GetAsync($"devices/{id}/recordings/main/{startMs}.mp4"))
        {
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal("video/mp4", file.Content.Headers.ContentType!.MediaType);
            byte[] bytes = await file.Content.ReadAsByteArrayAsync();
            Assert.Equal(closed.GetProperty("sizeBytes").GetInt64(), bytes.Length);
            using var recorded = new MemoryStream(bytes);
            FragmentScan scan = FragmentReader.Read(recorded);
            Assert.False(scan.Truncated);
            uint video = scan.Timescales.Keys.Min();
            double milliseconds = scan.Fragments.Where(fragment => fragment.TrackId == video).Sum(fragment => fragment.Duration) * 1000.0 / scan.Timescales[video];
            long indexed = closed.GetProperty("durationMs").GetInt64();
            Assert.InRange(milliseconds, indexed - 50, indexed + 50);
        }

        using (var partial = new HttpRequestMessage(HttpMethod.Get, $"devices/{id}/recordings/main/{startMs}.mp4"))
        {
            partial.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(4, 7);
            using HttpResponseMessage part = await box.Http.SendAsync(partial);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal("ftyp", Encoding.ASCII.GetString(await part.Content.ReadAsByteArrayAsync()));
        }

        // The files themselves: every stream covers the whole time, with no gap and no overlap.
        GapReport report = GapScanner.Scan(
            Box.Recordings,
            TimeSpan.FromMilliseconds(5),
            adopted.AddSeconds(10),
            until.AddSeconds(-5),
            GapCheckOptions.DefaultStallFactor,
            GapCheckOptions.DefaultStallFloor,
            GapCheckOptions.DefaultMaxStallBuckets,
            GapCheckOptions.DefaultMaxStallEvents);
        Assert.True(report.IsClean, report.Summary());
        Assert.Equal(2, report.Coverage.Count);
        Assert.True(File.Exists(Path.Combine(Box.Recordings, "index.sqlite")));

        // Health has nothing to complain about but the size of the test machine's disk, and knows how full
        // it is once the recorder's retention pass, once a minute, has counted the footage.
        JsonElement health = default;
        await UntilAsync(
            async () => (health = await box.SendAsync(HttpMethod.Get, "health")).GetProperty("storage").GetProperty("usedBytes").GetInt64() > 0,
            "the footage to be counted",
            TimeSpan.FromSeconds(90));
        Assert.All(health.GetProperty("alerts").EnumerateArray(), alert => Assert.True(
            alert.GetProperty("severity").GetString() == "warning" && SmallDisk.Contains(alert.GetProperty("kind").GetString()),
            health.GetRawText()));

        // A live socket lives no longer than its session: signing out closes it with 4401.
        using (ClientWebSocket watched = await box.SocketAsync($"devices/{id}/live/sub"))
        {
            await box.SendAsync(HttpMethod.Delete, "session", expected: HttpStatusCode.NoContent);
            Assert.Equal(4401, (int?)await CloseStatusAsync(watched));
        }

        await box.SendAsync(HttpMethod.Get, "devices", expected: HttpStatusCode.Unauthorized);
        await SignInAsync(box);

        // Removing the camera stops its recording; the footage stays.
        await box.SendAsync(HttpMethod.Delete, $"devices/{id}", expected: HttpStatusCode.NoContent);
        await UntilAsync(async () => (await box.SendAsync(HttpMethod.Get, "devices")).GetProperty("items").GetArrayLength() == 0, "the device to be gone");
        Assert.NotEmpty(Directory.EnumerateFiles(Box.Recordings, "*.mp4", SearchOption.AllDirectories));

        // A camera with one stream, adopted the same way and left recording: the script stops the box while its segment is open.
        JsonElement single = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address = Box.SingleStreamCamera });
        JsonElement second = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId = single.GetProperty("id").GetString(), username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        string secondAdoption = second.GetProperty("id").GetString()!;
        Assert.Equal(1, second.GetProperty("profiles").GetArrayLength());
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
    }

    private static async Task SignInAsync(Box box)
    {
        await box.SendAsync(HttpMethod.Post, "session", new { username = "admin", password = AdminPassword });
        Assert.Equal("signedIn", (await box.SendAsync(HttpMethod.Get, "session")).GetProperty("state").GetString());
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
    private static async Task<WebSocketCloseStatus?> CloseStatusAsync(ClientWebSocket socket)
    {
        byte[] buffer = new byte[1024 * 1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            WebSocketReceiveResult part = await socket.ReceiveAsync(buffer, timeout.Token);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return socket.CloseStatus;
            }
        }
    }

    /// <summary>
    /// Opens a live socket and reads the description (the first text message; later ones say the
    /// camera's clock moved) and the given number of binary messages after the init segment. A
    /// socket the box closes with "try again" is opened again.
    /// </summary>
    private static async Task<(string Description, List<byte[]> Media)> WatchAsync(Box box, string path, int frames)
    {
        for (int attempt = 0; ; attempt++)
        {
            using ClientWebSocket socket = await box.SocketAsync(path);
            byte[] buffer = new byte[4 * 1024 * 1024];
            string? description = null;
            var media = new List<byte[]>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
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

            if (description is not null && media.Count == frames + 1)
            {
                return (description, media);
            }

            Assert.True(attempt < 10, $"The live socket closed with {socket.CloseStatus} ten times before it delivered {frames} frames.");
            await Task.Delay(1000);
        }
    }
}
