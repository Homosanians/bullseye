using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit.Abstractions;
using Xunit.Sdk;
using static Bullseye.Tests.E2E.Phase1bRig;

namespace Bullseye.Tests.E2E;

/// <summary>
/// The licence plates from the outside (1f Task 21), through the real stack deploy/e2e.sh starts, with the e2e image's fakes: CameraSim's
/// walker camera, whose cyan block the colorblob detector takes for a car, and the fake plate family, which reads one invented text
/// (<see cref="Invented"/>) in the middle of each car. Two checks in one camera's life:
/// <list type="number">
/// <item>The budget: the camera's hourly cap at 0 holds its plate work in the backlog; the night window moved over the box's present time
/// (the box has no clock to wind, so the window comes to the clock: the same scheduler path as a night falling) works it off.</item>
/// <item>The alert path: the read on a list, the list's filter followed by push, the push at the test's listener.</item>
/// </list>
/// The camera and the list are the check's own and removed; every global setting it changes it puts back (other checks share the box).
/// It prints the dev stack's capture-to-read and capture-to-push delays: not gate figures (those come from the box, Task 22).
/// </summary>
public class PlatesTests(ITestOutputHelper output)
{
    /// <summary>What the e2e image's fake plate family reads: invented, fitting the shipped ru-car format (no real plate has 000).</summary>
    private const string Invented = "X000XX00";

    /// <summary>The walker loops every 30 s: its car crosses once a loop; the first plate job waits for its footage to be written.</summary>
    private static readonly TimeSpan AFewCars = TimeSpan.FromSeconds(150);

    private static readonly string[] GlobalPaths = ["detection.model", "analysis.overnight_from", "analysis.overnight_to"];

    private string _step = "starting";

    /// <summary>The walker camera's streams as the box reaches them on CameraSim's network.</summary>
    private static string Walker(string stream) =>
        $"rtsp://{Environment.GetEnvironmentVariable("BULLSEYE_E2E_WALKER_HOST") ?? Box.CameraHost}:8554/walker/{stream}";

    [Fact]
    public async Task A_car_is_held_by_a_spent_cap_worked_off_at_night_then_read_onto_a_list_and_pushed()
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
            await RunAsync(box);
        }
        catch (Exception error)
        {
            throw new XunitException($"Failed at the step \"{_step}\":{Environment.NewLine}{error}");
        }
    }

    private async Task RunAsync(Box admin)
    {
        string name = "Plates " + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        string listName = "E2E list " + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        string? id = null;
        string? listId = null;
        string? filterId = null;
        string? deviceId = null;
        await using PushListener push = await PushListener.StartAsync();
        try
        {
            Step("the walker camera is added by its stream addresses and records");
            id = await AdoptWalkerAsync(admin, name);
            await WaitOnlineAsync(admin, id);

            Step("the night window away from now, the colorblob detector, plates on the camera, its hourly cap 0");
            TimeZoneInfo zone = ZoneOf((await GlobalSettingAsync(admin, "time.zone")).GetString());
            DateTime local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
            await admin.SendAsync(HttpMethod.Patch, "settings", new
            {
                values = new Dictionary<string, object>
                {
                    ["detection.model"] = "colorblob",
                    ["analysis.overnight_from"] = Clock(local.AddHours(2)),
                    ["analysis.overnight_to"] = Clock(local.AddHours(3)),
                },
            });
            await admin.SendAsync(HttpMethod.Patch, $"devices/{id}/settings", new
            {
                values = new Dictionary<string, object>
                {
                    ["detection.enabled"] = true,
                    ["analysis.plates"] = true,
                    ["analysis.tier2_hourly_seconds"] = 0,
                },
            });

            Step("a car crosses: its plate work waits in the backlog, held by the camera's cap");
            JsonElement held = default;
            await UntilAsync(
                async () => (held = await BacklogRowAsync(admin, id)).ValueKind == JsonValueKind.Object && Total(held, "held") > 0,
                "the camera's plate jobs held in the backlog",
                AFewCars);
            output.WriteLine($"held: {held.GetRawText()}");
            Assert.Empty(await ReadsAsync(admin, id));

            Step("the night window moved over the box's present time: the held work is worked off and the reads come");
            local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
            await admin.SendAsync(HttpMethod.Patch, "settings", new
            {
                values = new Dictionary<string, object>
                {
                    ["analysis.overnight_from"] = Clock(local.AddMinutes(-2)),
                    ["analysis.overnight_to"] = Clock(local.AddMinutes(30)),
                },
            });
            JsonElement[] reads = [];
            await UntilAsync(
                async () => (reads = await ReadsAsync(admin, id)).Length > 0 && Total(await BacklogRowAsync(admin, id), "held") == 0,
                "the backlog worked off and the camera's reads stored",
                AFewCars);
            Assert.All(reads, read => Assert.Equal(Invented, read.GetProperty("text").GetString()));
            Assert.All(reads, read => Assert.Equal("ru-car", read.GetProperty("format").GetString()));

            Step("a list with the invented plate, its filter followed by push");
            Marker("push-path", push.Path);
            deviceId = (await admin.SendAsync(HttpMethod.Post, "notifications/push/subscriptions", new { endpoint = push.Endpoint, keys = new { p256dh = push.P256dh, auth = push.Auth }, label = "e2e listener" }, HttpStatusCode.Created))
                .GetProperty("id").GetString()!;
            listId = (await admin.SendAsync(HttpMethod.Post, "plates/lists", new { name = listName }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
            await admin.SendAsync(HttpMethod.Post, $"plates/lists/{listId}/members", new { text = Invented }, HttpStatusCode.Created);
            string[] lists = [listId];
            filterId = (await admin.SendAsync(HttpMethod.Post, "filters", new
            {
                name = listName,
                visibility = "private",
                conditions = new { version = 1, all = new object[] { new { kind = "list_match", lists } } },
            }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
            string[] byPush = ["push"];
            await admin.SendAsync(HttpMethod.Put, $"filters/{filterId}/subscription", new { channels = byPush, level = "normal" });

            Step("the next car: a read on the list, and its push at the listener");
            DateTimeOffset listed = DateTimeOffset.UtcNow;
            JsonElement? onList = null;
            DateTimeOffset seen = default;
            await UntilAsync(
                async () =>
                {
                    onList = (await ReadsAsync(admin, id, listId)).Cast<JsonElement?>().FirstOrDefault(read => read!.Value.GetProperty("at").GetDateTimeOffset() > listed.AddSeconds(-5));
                    seen = DateTimeOffset.UtcNow;
                    return onList is not null;
                },
                "a read on the list",
                AFewCars);
            PushReceived pushed = await push.WaitForAsync(title => title.StartsWith(Invented + " on " + listName, StringComparison.Ordinal), "the list match's push", AFewCars);
            DateTimeOffset capture = onList!.Value.GetProperty("at").GetDateTimeOffset();

            // The pushed read is the newest on the list before the push: a car that crossed before the filter was followed is read
            // onto the list without a push, so the first read seen may be an earlier car's.
            // The clocks of the test's machine and of Docker's may differ: with no read before the push, the figure is said not measured.
            DateTimeOffset[] before = [.. (await ReadsAsync(admin, id, listId)).Select(read => read.GetProperty("at").GetDateTimeOffset()).Where(at => at <= pushed.At)];
            string toPush = before.Length > 0 ? string.Create(CultureInfo.InvariantCulture, $"{(pushed.At - before.Max()).TotalSeconds:0.0} s") : "not measured";
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"dev stack, not a gate figure: capture to read seen {(seen - capture).TotalSeconds:0.0} s (polled every 0.5 s), capture to push {toPush}"));
        }
        finally
        {
            if (filterId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"filters/{filterId}");
            }

            if (listId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"plates/lists/{listId}");
            }

            if (deviceId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"notifications/push/subscriptions/{deviceId}");
            }

            using (HttpResponseMessage _ = await admin.Http.PatchAsJsonAsync("settings", new { inherit = GlobalPaths }))
            {
            }

            await RemoveQuietlyAsync(admin, id);
        }
    }

    /// <summary>Adds the walker camera by its RTSP addresses (it asks for no login), under the check's own name; its id.</summary>
    private static async Task<string> AdoptWalkerAsync(Box box, string name)
    {
        JsonElement adoption = await box.SendAsync(HttpMethod.Post, "adoptions/manual", new { name, mainAddress = Walker("main"), subAddress = Walker("sub") }, HttpStatusCode.Created);
        string adoptionId = adoption.GetProperty("id").GetString()!;
        JsonElement test = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/test");
        Assert.True(test.GetProperty("passed").GetBoolean(), test.GetRawText());
        return (await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/confirm", new { name }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
    }

    /// <summary>The camera's plate row of the tier-2 backlog; undefined while it has none.</summary>
    private static async Task<JsonElement> BacklogRowAsync(Box box, string camera) =>
        (await box.SendAsync(HttpMethod.Get, "tier2/backlog")).GetProperty("rows").EnumerateArray()
            .FirstOrDefault(row => row.GetProperty("camera").GetString() == camera && row.GetProperty("module").GetString() == "plates");

    /// <summary>The camera's plate reads, newest first; those on a list only when one is named.</summary>
    private static async Task<JsonElement[]> ReadsAsync(Box box, string camera, string? list = null) =>
        [.. (await box.SendAsync(HttpMethod.Get, $"plates/reads?camera={Uri.EscapeDataString(camera)}{(list is null ? string.Empty : "&list=" + Uri.EscapeDataString(list))}"))
            .GetProperty("items").EnumerateArray()];

    /// <summary>The jobs of a backlog row's <c>queued</c> or <c>held</c>, over every class; 0 for no row.</summary>
    private static int Total(JsonElement row, string what) =>
        row.ValueKind == JsonValueKind.Object ? row.GetProperty(what).EnumerateObject().Sum(klass => klass.Value.GetInt32()) : 0;

    private static TimeZoneInfo ZoneOf(string? name)
    {
        try
        {
            return name is { Length: > 0 } ? TimeZoneInfo.FindSystemTimeZoneById(name) : TimeZoneInfo.Utc;
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    private static string Clock(DateTime local) => local.ToString("HH':'mm", CultureInfo.InvariantCulture);

    private void Step(string step)
    {
        _step = step;
        output.WriteLine($"step: {step}");
    }
}
