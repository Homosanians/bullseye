using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit.Abstractions;
using Xunit.Sdk;
using static Bullseye.Tests.E2E.BoxRig;

namespace Bullseye.Tests.E2E;

/// <summary>
/// Access, notices and the camera clock from the outside, through the real stack that deploy/e2e.sh starts: the live-only rule through the real relay,
/// e-mail through a real SMTP server with STARTTLS (mailpit), push through the real sender to a listener that decrypts
/// it, camera events from CameraSim's event cameras, and the camera clock. The share link in a browser is
/// web/e2e-full/people-and-sharing.spec.ts; that no log line holds a secret of the run is checked by deploy/e2e.sh after the tests,
/// against the markers they write (<see cref="BoxRig.Marker"/>).
/// <para>
/// Each check adopts its own cameras under names of its own and removes them, and every setting it changes it puts back:
/// <see cref="SmallRecorderTests"/> runs on the same box and expects it as it found it.
/// </para>
/// </summary>
public class AccessAndNoticesTests(ITestOutputHelper output)
{
    /// <summary>The words of a GET route of the OpenAPI document that serves footage (the brief's list, and <c>/clip</c>, a footage download it does not name).</summary>
    private static readonly Regex FootagePath = new("coverage|footage|segments|recordings|download|shared|/clip$", RegexOptions.CultureInvariant);

    private const string AdminEmail = "admin@example.com";

    private static readonly string[] HealthPaths = ["health.stream_down_after", "health.group_window", "health.merge_within"];

    private static readonly string[] ClockSyncPath = ["clock.sync"];

    private string _step = "starting";

    [Fact]
    public async Task A_live_only_user_reaches_no_footage_through_the_real_relay() => await RunAsync(LiveOnlyAsync);

    [Fact]
    public async Task A_camera_offline_reaches_the_admins_mail_and_push() => await RunAsync(OfflineAsync);

    [Fact]
    public async Task A_camera_event_from_the_simulator_reaches_the_log_the_timeline_and_the_matrix() => await RunAsync(CameraEventAsync);

    [Fact]
    public async Task A_camera_with_a_clock_12_seconds_out_is_put_right_and_its_events_are_dated_by_the_box() => await RunAsync(ClockAsync);

    [Fact]
    public async Task A_basic_notification_camera_and_a_camera_without_events_are_reported_as_they_are() => await RunAsync(BasicAndNoneAsync);

    private async Task RunAsync(Func<Box, Task> check)
    {
        if (Box.Url is null)
        {
            // Not started by deploy/e2e.sh: there is no box to test.
            return;
        }

        using var box = new Box();
        try
        {
            await SignInAsync(box);
            await check(box);
        }
        catch (Exception error)
        {
            throw new XunitException($"Failed at the step \"{_step}\":{Environment.NewLine}{error}");
        }
    }

    private async Task LiveOnlyAsync(Box admin)
    {
        string? id = null;
        string? benId = null;
        string? caseId = null;
        try
        {
            Step("a camera of the check's own records");
            DateTimeOffset adopted = DateTimeOffset.UtcNow;
            id = await AdoptAsync(admin, Box.Camera, "Walk live only");
            await WaitOnlineAsync(admin, id);

            Step("a case with a clip of it, shared by link: the link's token is a secret of the run");
            await UntilAsync(
                async () => (await admin.SendAsync(HttpMethod.Get, $"devices/{id}/coverage?{Range(adopted.AddMinutes(-1), DateTimeOffset.UtcNow)}"))
                    .GetProperty("streams").EnumerateArray().Any(stream => stream.GetProperty("ranges").GetArrayLength() > 0),
                "the camera to have footage",
                TimeSpan.FromSeconds(60));
            caseId = (await admin.SendAsync(HttpMethod.Post, "cases", new { title = "Walk shared" }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
            await admin.SendAsync(HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = id, stream = "main", start = adopted, end = DateTimeOffset.UtcNow, note = "e2e" }, HttpStatusCode.Created);
            JsonElement share = await admin.SendAsync(HttpMethod.Post, $"cases/{caseId}/shares", new { expiresIn = "1d", maxViewers = 1 }, HttpStatusCode.Created);
            string link = share.GetProperty("link").GetString()!;
            Marker("share-token", link[(link.LastIndexOf('/') + 1)..]);

            Step("the live-only user ben, for this camera alone, sets his own password");
            string first = NewSecret("first-");
            string own = NewSecret("own-");
            JsonElement created = await admin.SendAsync(
                HttpMethod.Post,
                "users",
                new
                {
                    name = "ben",
                    level = "liveOnly",
                    viewScope = new { kind = "noneExcept", cameras = new[] { id } },
                    editScope = new { kind = "noneExcept", cameras = Array.Empty<string>() },
                    password = first,
                },
                HttpStatusCode.Created);
            benId = created.GetProperty("user").GetProperty("id").GetString()!;
            using var ben = new Box();
            await SignInAsync(ben, "ben", first);
            // Made with a password by an admin, ben must change it first; until then every route is refused for that, not for footage.
            await ben.SendAsync(HttpMethod.Put, "session/password", new { currentPassword = first, newPassword = own }, HttpStatusCode.NoContent);
            JsonElement me = (await ben.SendAsync(HttpMethod.Get, "session")).GetProperty("me");
            Assert.True(me.GetProperty("level").GetString() == "liveOnly" && !me.GetProperty("mustChangePassword").GetBoolean(), me.GetRawText());

            Step("every GET route of the served OpenAPI document that serves footage refuses ben");
            using HttpResponseMessage served = await admin.Http.GetAsync("/openapi/v1.json");
            Assert.True(served.StatusCode == HttpStatusCode.OK, $"the OpenAPI document answered {(int)served.StatusCode} (BULLSEYE_OPENAPI=1 in deploy/docker-compose.e2e.yml)");
            using JsonDocument document = JsonDocument.Parse(await served.Content.ReadAsStringAsync());
            string[] footage =
            [
                .. document.RootElement.GetProperty("paths").EnumerateObject()
                    .Where(path => path.Value.TryGetProperty("get", out _) && FootagePath.IsMatch(path.Name))
                    .Select(path => path.Name),
            ];
            output.WriteLine($"footage routes: {string.Join(", ", footage)}");
            foreach (string known in new[] { "/api/v1/devices/{id}/coverage", "/api/v1/devices/{id}/segments", "/api/v1/devices/{id}/recordings/{stream}/{start}.mp4", "/api/v1/devices/{id}/footage/still", "/api/v1/shared" })
            {
                Assert.Contains(known, footage);
            }

            long startMs = adopted.ToUnixTimeMilliseconds();
            foreach (string template in footage)
            {
                string path = template.Replace("/api/v1/", string.Empty, StringComparison.Ordinal)
                    .Replace("{id}", id, StringComparison.Ordinal)
                    .Replace("{stream}", "main", StringComparison.Ordinal)
                    .Replace("{start}", startMs.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("{caseId}", caseId, StringComparison.Ordinal)
                    .Replace("{clipId}", "0", StringComparison.Ordinal);
                Assert.DoesNotContain("{", path);
                using HttpResponseMessage answer = await ben.Http.GetAsync(path);
                string body = await answer.Content.ReadAsStringAsync();
                string type = ProblemType(body);
                if (template.Contains("/shared", StringComparison.Ordinal))
                {
                    // No share token in the header: refused as a link that does not open, whoever is signed in.
                    Assert.True(answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && type != "urn:bullseye:problem:password-change-required", $"GET {path} as ben without a token answered {(int)answer.StatusCode} {type}");
                }
                else
                {
                    Assert.True(answer.StatusCode == HttpStatusCode.Forbidden && type == "urn:bullseye:problem:forbidden", $"GET {path} as ben answered {(int)answer.StatusCode} {type}, not 403 forbidden");
                }
            }

            Step("ben's live socket of the camera delivers frames");
            int frames = await CountFramesAsync(ben, $"devices/{id}/live/sub", 10);
            Assert.True(frames >= 10, $"ben's live socket delivered {frames} frames");
        }
        finally
        {
            if (benId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"users/{benId}");
            }

            if (caseId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"cases/{caseId}");
            }

            await RemoveQuietlyAsync(admin, id);
        }
    }

    private async Task OfflineAsync(Box admin)
    {
        string name = "Walk offline " + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        string? id = null;
        string? deviceId = null;
        JsonElement me = (await admin.SendAsync(HttpMethod.Get, "session")).GetProperty("me");
        string adminId = me.GetProperty("id").GetString()!;
        string? emailBefore = me.TryGetProperty("email", out JsonElement email) && email.ValueKind == JsonValueKind.String ? email.GetString() : null;
        await using PushListener push = await PushListener.StartAsync();
        using var mail = new Mailpit();
        try
        {
            Step("the mail server is mailpit, STARTTLS on 1025, trusted through the run's test CA; the admin has an e-mail");
            string password = NewSecret("mail-");
            Marker("mail-password", password);
            JsonElement server = await admin.SendAsync(HttpMethod.Put, "notifications/mail", new { host = "mailpit", port = 1025, security = "starttls", userName = "bullseye", password, fromAddress = "bullseye@example.com" });
            Assert.True(server.GetProperty("configured").GetBoolean() && server.GetProperty("passwordSet").GetBoolean(), server.GetRawText());
            await admin.SendAsync(HttpMethod.Patch, $"users/{adminId}", new { email = AdminEmail });
            JsonElement tested = await admin.SendAsync(HttpMethod.Post, "notifications/test", new { channel = "email" });
            Assert.True(tested.GetProperty("sent").GetInt32() == 1, $"the test e-mail through mailpit: {tested.GetRawText()}");

            Step("a push device of the admin's, served by the test's own listener");
            Marker("push-path", push.Path);
            deviceId = (await admin.SendAsync(HttpMethod.Post, "notifications/push/subscriptions", new { endpoint = push.Endpoint, keys = new { p256dh = push.P256dh, auth = push.Auth }, label = "e2e listener" }, HttpStatusCode.Created))
                .GetProperty("id").GetString()!;

            Step("a camera of the check's own records; a camera counts as offline after 10 s, is told after 10 s more, and is back at once");
            id = await AdoptAsync(admin, Box.Camera, name);
            await WaitOnlineAsync(admin, id);
            // Told once no group of cameras formed around it; back once it stayed clear for the merge window.
            await admin.SendAsync(HttpMethod.Patch, "settings", new
            {
                values = new Dictionary<string, object> { ["health.stream_down_after"] = 10, ["health.group_window"] = 10, ["health.merge_within"] = 0 },
            });

            Step("the camera's stream stops: its streams are pointed at a path CameraSim does not serve");
            // CameraSim has no control that stops one camera's stream, and its streams are shared with every run that uses it;
            // the box's own Replace login route (the camera's panel) takes the camera's video away from this box alone.
            await admin.SendAsync(HttpMethod.Put, $"devices/{id}/login", new { username = "viewer", password = "sim-password", mainAddress = "rtsp://camera:8554/cam9/main", subAddress = "rtsp://camera:8554/cam9/sub" }, HttpStatusCode.NoContent);

            Step("within 60 s, mailpit has the admin's \"is offline\" and the listener its push");
            PushReceived offline = await push.WaitForAsync(title => title == $"{name} is offline", "saying the camera is offline", TimeSpan.FromSeconds(60));
            output.WriteLine($"push: {offline.Payload.GetRawText()}");
            await UntilAsync(
                async () => (await mail.SubjectsToAsync(AdminEmail)).Any(subject => subject.EndsWith("is offline", StringComparison.Ordinal) && subject.Contains(name, StringComparison.Ordinal)),
                "mailpit to hold the admin's mail that the camera is offline",
                TimeSpan.FromSeconds(30));

            Step("the stream comes back: \"is recording again\" arrives by push");
            await admin.SendAsync(HttpMethod.Put, $"devices/{id}/login", new { username = "viewer", password = "sim-password", mainAddress = "rtsp://camera:8554/cam1/main", subAddress = "rtsp://camera:8554/cam1/sub" }, HttpStatusCode.NoContent);
            await push.WaitForAsync(title => title == $"{name} is recording again", "saying the camera is recording again", TimeSpan.FromSeconds(60));
        }
        finally
        {
            using (HttpResponseMessage _ = await admin.Http.PatchAsJsonAsync("settings", new { inherit = HealthPaths }))
            {
            }

            if (deviceId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"notifications/push/subscriptions/{deviceId}");
            }

            using (HttpResponseMessage _ = await admin.Http.DeleteAsync("notifications/mail"))
            {
            }

            using (HttpResponseMessage _ = await admin.Http.PatchAsJsonAsync($"users/{adminId}", new { email = emailBefore }))
            {
            }

            await RemoveQuietlyAsync(admin, id);
        }
    }

    private async Task CameraEventAsync(Box admin)
    {
        string name = "Walk events " + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        string? id = null;
        string? deviceId = null;
        string? motionFilter = null;
        await using PushListener push = await PushListener.StartAsync();
        using var camera = new CameraSimControl(1);
        try
        {
            Step("the admin's matrix: person (Profile M) pushes by default, plain motion (Profile T) does not");
            JsonElement rules = await admin.SendAsync(HttpMethod.Get, "notifications/rules");
            Assert.True(Rule(rules, "onvif_profile_m.person").GetProperty("push").GetBoolean(), rules.GetRawText());
            Assert.False(Rule(rules, "onvif_profile_t.motion").GetProperty("push").GetBoolean(), rules.GetRawText());
            Marker("push-path", push.Path);
            deviceId = (await admin.SendAsync(HttpMethod.Post, "notifications/push/subscriptions", new { endpoint = push.Endpoint, keys = new { p256dh = push.P256dh, auth = push.Auth }, label = "e2e listener" }, HttpStatusCode.Created))
                .GetProperty("id").GetString()!;

            Step("event camera 1 (PullPoint, Profile T and M) is adopted and its events arrive by PullPoint");
            id = await AdoptAsync(admin, EventCamera(1), name);
            await UntilAsync(
                async () => (await admin.SendAsync(HttpMethod.Get, $"devices/{id}/events")) is var path && path.GetProperty("path").GetString() == "pullpoint" && path.GetProperty("state").GetString() == "receiving",
                "the camera's events to arrive by PullPoint",
                TimeSpan.FromSeconds(60));

            Step("CameraSim raises motion-start, motion-stop and then person");
            await camera.RaiseAsync("motion-start");
            await Task.Delay(1500);
            await camera.RaiseAsync("motion-stop");
            await Task.Delay(1500);
            await camera.RaiseAsync("person");

            Step("within 30 s the log has a motion of Profile T with an end, then a person of Profile M");
            JsonElement[] events = [];
            await UntilAsync(
                async () =>
                {
                    events = [.. (await EventsAsync(admin, id)).Where(e => e.GetProperty("source").GetString() != "system")];
                    return events.Any(e => e.GetProperty("kind").GetString() == "person")
                        && events.Any(e => e.GetProperty("kind").GetString() == "motion" && e.GetProperty("end").ValueKind == JsonValueKind.String);
                },
                "the motion with its end and the person in the log",
                TimeSpan.FromSeconds(30));
            string said = string.Join(" | ", events.Select(e => e.GetRawText()));
            Assert.True(events.Length == 2, said);
            Assert.True(events[0].GetProperty("source").GetString() == "onvif_profile_t" && events[0].GetProperty("kind").GetString() == "motion", said);
            Assert.True(events[1].GetProperty("source").GetString() == "onvif_profile_m" && events[1].GetProperty("kind").GetString() == "person", said);

            Step("one push, \": person\", and none for the motion");
            await push.WaitForAsync(title => title == $"{name}: person", "for the person", TimeSpan.FromSeconds(30));
            // The motion came first: a push for it would be here by now; a few seconds more for any second person.
            await Task.Delay(5000);
            Assert.True(push.Received.Count(received => received.Title == $"{name}: person") == 1, string.Join(" | ", push.Received.Select(received => received.Title)));
            Assert.DoesNotContain(push.Received, received => received.Title.EndsWith(": motion", StringComparison.Ordinal));

            Step("a filter of the camera's motion with Notify by push (alerts are filters): a second push, \": motion\"");
            // Plain motion is not in "Camera alarms" by default; a filter of the admin's own makes it notify.
            string[] none = [];
            string[] profileT = ["onvif_profile_t"];
            string[] motion = ["motion"];
            string[] byPush = ["push"];
            JsonElement made = await admin.SendAsync(HttpMethod.Post, "filters", new
            {
                name = "E2E motion",
                visibility = "private",
                conditions = new
                {
                    version = 1,
                    all = new object[]
                    {
                        new { kind = "source", include = profileT, leaveOut = none },
                        new { kind = "kind", include = motion, leaveOut = none },
                    },
                },
            }, HttpStatusCode.Created);
            motionFilter = made.GetProperty("id").GetString();
            // The person's push started the camera's break (notifications.break_time, 60 s by default), which holds every other push about
            // the camera, this filter's too, and counts it into the next. A break of the subscription's own, of 0, lets the motion through.
            await admin.SendAsync(HttpMethod.Put, $"filters/{motionFilter}/subscription", new { channels = byPush, level = "normal", breakSeconds = 0 });
            await camera.RaiseAsync("motion-start");
            await push.WaitForAsync(title => title == $"{name}: motion", "for the motion", TimeSpan.FromSeconds(30));
            await camera.RaiseAsync("motion-stop");
        }
        finally
        {
            if (motionFilter is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"filters/{motionFilter}");
            }

            if (deviceId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"notifications/push/subscriptions/{deviceId}");
            }

            await RemoveQuietlyAsync(admin, id);
        }
    }

    private async Task ClockAsync(Box admin)
    {
        string? id = null;
        using var camera = new CameraSimControl(4);
        try
        {
            Step("event camera 4 starts 12 s ahead, taking a set (as CameraSim starts it; another run may have left it otherwise)");
            await camera.ClockAsync(new { offsetSeconds = 12, refuseSet = false });

            Step("after adoption the box sets its clock: in-sync within 30 s, and CameraSim's clock agrees with real time");
            id = await AdoptAsync(admin, EventCamera(4), "Walk clock");
            await UntilAsync(async () => (await admin.SendAsync(HttpMethod.Get, $"devices/{id}/clock")).GetProperty("state").GetString() == "in-sync", "the camera's clock to be in sync", TimeSpan.FromSeconds(30));
            DateTimeOffset before = DateTimeOffset.UtcNow;
            DateTimeOffset cameraNow = await camera.ReadClockAsync();
            DateTimeOffset after = DateTimeOffset.UtcNow;
            // The camera says whole seconds: within a second of the moment asked, with the truncation and the round trip allowed for.
            Assert.InRange(cameraNow, before.AddSeconds(-2), after.AddSeconds(1));

            Step("its clock goes 12 s out and refuses a set; set to off, the box measures at once: drifting, and the camera-clock-drift alert");
            // The box measures every 10 minutes, and in mode box a refused set is "refused", not "drifting": a change of the camera's
            // clock.sync is measured at the next tick (2 s), and in mode off nothing is written, so the 12 s stay.
            await camera.ClockAsync(new { offsetSeconds = 12, refuseSet = true });
            await admin.SendAsync(HttpMethod.Patch, $"devices/{id}/settings", new { values = new Dictionary<string, object> { ["clock.sync"] = "off" } });
            await UntilAsync(async () => (await admin.SendAsync(HttpMethod.Get, $"devices/{id}/clock")).GetProperty("state").GetString() == "drifting", "the camera's clock to be drifting", TimeSpan.FromSeconds(30));
            await UntilAsync(async () => (await AlertsAsync(admin, id, "camera-clock-drift")).Length == 1, "the camera-clock-drift alert", TimeSpan.FromSeconds(30));

            Step("with the clock 12 s out and set to off, a raised event is dated by the box: within 1 s of real time");
            await UntilAsync(
                async () => (await admin.SendAsync(HttpMethod.Get, $"devices/{id}/events")) is var path && path.GetProperty("state").GetString() == "receiving",
                "the camera's events to arrive",
                TimeSpan.FromSeconds(60));
            DateTimeOffset raisedFrom = DateTimeOffset.UtcNow;
            await camera.RaiseAsync("motion-start");
            DateTimeOffset raisedTo = DateTimeOffset.UtcNow;
            JsonElement motion = default;
            await UntilAsync(
                async () => (await EventsAsync(admin, id)).FirstOrDefault(e => e.GetProperty("kind").GetString() == "motion") is { ValueKind: JsonValueKind.Object } found && (motion = found).ValueKind == JsonValueKind.Object,
                "the motion in the log",
                TimeSpan.FromSeconds(30));
            DateTimeOffset start = motion.GetProperty("start").GetDateTimeOffset();
            Assert.True(start >= raisedFrom.AddSeconds(-1) && start <= raisedTo.AddSeconds(1), $"the motion raised between {raisedFrom:O} and {raisedTo:O} is dated {start:O}");
            await camera.RaiseAsync("motion-stop");

            Step("the camera takes a set again; back to the server's clock and synced: in-sync, and the alert is gone");
            await camera.ClockAsync(new { refuseSet = false });
            await admin.SendAsync(HttpMethod.Patch, $"devices/{id}/settings", new { inherit = ClockSyncPath });
            JsonElement synced = await admin.SendAsync(HttpMethod.Post, $"devices/{id}/clock/sync");
            output.WriteLine($"synced: {synced.GetRawText()}");
            await UntilAsync(async () => (await admin.SendAsync(HttpMethod.Get, $"devices/{id}/clock")).GetProperty("state").GetString() == "in-sync", "the camera's clock to be in sync again", TimeSpan.FromSeconds(30));
            await UntilAsync(async () => (await AlertsAsync(admin, id, "camera-clock-drift")).Length == 0, "the camera-clock-drift alert to go", TimeSpan.FromSeconds(30));
        }
        finally
        {
            // As CameraSim starts it.
            try
            {
                await camera.ClockAsync(new { offsetSeconds = 12, refuseSet = false });
            }
            catch (Exception error) when (error is HttpRequestException or XunitException)
            {
                output.WriteLine($"CameraSim's camera 4 clock was not put back: {error.Message}");
            }

            await RemoveQuietlyAsync(admin, id);
        }
    }

    private async Task BasicAndNoneAsync(Box admin)
    {
        string? basicId = null;
        string? noneId = null;
        using var basicCamera = new CameraSimControl(2);
        try
        {
            Step("event camera 3 has no Events service: its path is none, with the reason, and no alert");
            noneId = await AdoptAsync(admin, EventCamera(3), "Walk no events");
            JsonElement none = default;
            await UntilAsync(async () => (none = await admin.SendAsync(HttpMethod.Get, $"devices/{noneId}/events")).GetProperty("state").GetString() == "none", "camera 3's path to be none", TimeSpan.FromSeconds(60));
            // The route answers path null, state checking, for a camera its event loop has not heard from yet: only state none is settled.
            // CameraEventPaths.NoEventsReason.
            Assert.True(none.GetProperty("path").GetString() == "none" && none.GetProperty("reason").GetString() == "This camera sends no events", none.GetRawText());
            Assert.Empty(await AlertsAsync(admin, noneId, "camera-events-failing"));

            Step("event camera 2 has Basic Notification only: in a bridged Docker network it is reported as needing the server reachable, or it delivers");
            basicId = await AdoptAsync(admin, EventCamera(2), "Walk basic events");
            JsonElement basic = default;
            // A subscription that was made but has no first notification is given CameraEventLoop's FirstNotificationWithin (2 min).
            await UntilAsync(
                async () =>
                {
                    basic = await admin.SendAsync(HttpMethod.Get, $"devices/{basicId}/events");
                    return basic.GetProperty("state").GetString() is "receiving" or "blocked";
                },
                "camera 2's path to settle",
                TimeSpan.FromSeconds(180));
            output.WriteLine($"camera 2's path: {basic.GetRawText()}");
            if (basic.GetProperty("state").GetString() == "blocked")
            {
                // CameraEventPaths.BasicNeedsReachReason (the camera cannot post to the server here). It has
                // events the server cannot take, so it is blocked with no path, never none (2026-11-01).
                Assert.True(
                    basic.GetProperty("path").ValueKind == JsonValueKind.Null && basic.GetProperty("reason").GetString() == "This camera has no PullPoint, and Basic Notification needs the server reachable from the camera",
                    basic.GetRawText());
            }
            else
            {
                // The camera can post to the server here after all: then its raise must reach the log.
                Assert.True(basic.GetProperty("path").GetString() == "basic", basic.GetRawText());
                await basicCamera.RaiseAsync("motion-start");
                await UntilAsync(async () => (await EventsAsync(admin, basicId)).Any(e => e.GetProperty("kind").GetString() == "motion"), "camera 2's motion in the log", TimeSpan.FromSeconds(30));
                await basicCamera.RaiseAsync("motion-stop");
            }

            Assert.Empty(await AlertsAsync(admin, noneId, "camera-events-failing"));
        }
        finally
        {
            await RemoveQuietlyAsync(admin, basicId);
            await RemoveQuietlyAsync(admin, noneId);
        }
    }

    private static JsonElement Rule(JsonElement rules, string trigger) =>
        rules.GetProperty("rules").EnumerateArray().Single(rule => rule.GetProperty("trigger").GetString() == trigger);

    private static string ProblemType(string body)
    {
        try
        {
            using JsonDocument problem = JsonDocument.Parse(body);
            return problem.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() ?? "(no type)" : "(no type)";
        }
        catch (JsonException)
        {
            return "(not a problem)";
        }
    }

    /// <summary>Opens a live socket and counts its binary messages after the init segment, up to <paramref name="wanted"/>, within 20 s.</summary>
    private static async Task<int> CountFramesAsync(Box box, string path, int wanted)
    {
        using ClientWebSocket socket = await box.SocketAsync(path);
        byte[] buffer = new byte[4 * 1024 * 1024];
        int binary = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            while (binary < wanted + 1)
            {
                WebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(buffer, timeout.Token);
                }
                while (!part.EndOfMessage);

                if (part.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (part.MessageType == WebSocketMessageType.Binary)
                {
                    binary++;
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // Counted as far as it got.
        }

        return Math.Max(0, binary - 1);
    }

    private void Step(string step)
    {
        _step = step;
        output.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {step}");
    }
}
