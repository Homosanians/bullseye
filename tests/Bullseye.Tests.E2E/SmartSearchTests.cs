using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit.Abstractions;
using Xunit.Sdk;
using static Bullseye.Tests.E2E.BoxRig;

namespace Bullseye.Tests.E2E;

/// <summary>
/// Smart search from the outside, through the real stack deploy/e2e.sh starts, with the e2e image's fakes: CameraSim's two
/// redwalk cameras (one clip: a red figure in a magenta outline walks past a parked blue car), the colorblob detector, which takes the
/// outline for a person and does not see the blue car, and the fake towers, which read a picture's mean colour and a sentence's colour
/// words. One walk of three steps:
/// <list type="number">
/// <item>The module off, as every box starts: the figure walks past both cameras and smart search queues no job, loads no model, holds
/// no index and reads no sentence (the supervisor's marker is the unit tests': detection runs the AI host here anyway).</item>
/// <item>The module on for the two cameras: the walk is found by colour (a filter of a red top) and by a sentence, each item with its
/// reason, and the parked car as a scene.</item>
/// <item>A privacy mask drawn over the car on one camera: its scenes go, and the new ones, made with the car blacked out, match the
/// sentence no more; the other camera still finds it.</item>
/// </list>
/// The cameras and the filter are the check's own and removed; the global setting it changes it puts back. The module is switched on
/// for its own cameras only, so the box's other checks (the Recorder tier's) see it off.
/// </summary>
public class SmartSearchTests(ITestOutputHelper output)
{
    private const string Module = "smart_search";
    private const string Search = "smart-search/search";
    private const string Person = "a person in red", Car = "a blue car";

    /// <summary>The clip loops every 30 s: the figure crosses once a loop; a job waits for its footage to be written first.</summary>
    private static readonly TimeSpan AFewWalks = TimeSpan.FromSeconds(180);

    private static readonly string[] GlobalPaths = ["detection.model"], Red = ["red"];

    private string _step = "starting";

    /// <summary>A redwalk camera's streams as the box reaches them on CameraSim's network.</summary>
    private static string Redwalk(string camera, string stream) =>
        $"rtsp://{Environment.GetEnvironmentVariable("BULLSEYE_E2E_WALKER_HOST") ?? Box.CameraHost}:8554/{camera}/{stream}";

    [Fact]
    public async Task Off_costs_nothing_then_a_walk_is_found_by_colour_and_sentence_and_a_masked_car_is_gone()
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
        string suffix = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        string? first = null;
        string? second = null;
        string? filterId = null;
        try
        {
            Step("the two redwalk cameras are added by their stream addresses and record");
            first = await AdoptAsync(admin, "Smart walk A " + suffix, "redwalk");
            second = await AdoptAsync(admin, "Smart walk B " + suffix, "redwalk2");
            await WaitOnlineAsync(admin, first);
            await WaitOnlineAsync(admin, second);
            string[] cameras = [first, second];

            Step("the colorblob detector on both cameras, smart search left off");
            await admin.SendAsync(HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["detection.model"] = "colorblob" } });
            foreach (string camera in cameras)
            {
                await admin.SendAsync(HttpMethod.Patch, $"devices/{camera}/settings", new { values = new Dictionary<string, object> { ["detection.enabled"] = true } });
            }

            Step("off: the figure walks past both cameras twice");
            await UntilAsync(async () => (await PeopleAsync(admin, first)).Length >= 2 && (await PeopleAsync(admin, second)).Length >= 2, "two walks on each camera", AFewWalks);

            Step("off: no job queued, no model loaded, no index, no sentence read");
            Assert.DoesNotContain((await admin.SendAsync(HttpMethod.Get, "tier2/backlog")).GetProperty("rows").EnumerateArray(),
                row => row.GetProperty("module").GetString() == Module);
            JsonElement load = await ModuleLoadAsync(admin);
            output.WriteLine($"off: {load.GetRawText()}");
            Assert.True(load.GetProperty("state").ValueKind != JsonValueKind.String || load.GetProperty("state").GetString() is not ("loaded" or "active"),
                $"smart search's state is {load.GetProperty("state")} while off");
            Assert.True(load.GetProperty("memoryBytes").ValueKind == JsonValueKind.Null || load.GetProperty("memoryBytes").GetInt64() == 0, load.GetRawText());
            Assert.All(load.GetProperty("figures").EnumerateArray(), figure =>
                Assert.True(figure.GetProperty("value").ValueKind == JsonValueKind.Null || figure.GetProperty("value").GetDouble() == 0, figure.GetRawText()));
            Assert.True(load.GetProperty("queue").ValueKind == JsonValueKind.Null || load.GetProperty("queue").GetInt32() == 0, load.GetRawText());
            Assert.True(load.GetProperty("skippedPerMinute").ValueKind == JsonValueKind.Null || load.GetProperty("skippedPerMinute").GetDouble() == 0, load.GetRawText());

            // Directly: the re-index counts nothing of the module (it names the model chosen for it, used or not), and none of the
            // walks' objects holds an attribute or a vector of it. Scenes are not read here: that none is queued is a unit test's
            // (SceneSchedulerTests).
            JsonElement stale = (await admin.SendAsync(HttpMethod.Get, "reindex/stale")).GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("module").GetString() == Module);
            Assert.True(stale.GetProperty("hours").GetInt32() == 0 && stale.GetProperty("cameras").GetArrayLength() == 0, stale.GetRawText());
            string[] walked = [.. (await admin.SendAsync(HttpMethod.Get, $"feed?show=detections&limit=100&camera={first}&camera={second}")).GetProperty("items").EnumerateArray()
                .Select(row => row.GetProperty("objectId")).Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!).Distinct()];
            Assert.NotEmpty(walked);
            foreach (string objectId in walked)
            {
                JsonElement read = await admin.SendAsync(HttpMethod.Get, $"smart-search/objects/{objectId}");
                Assert.Empty(read.GetProperty("attributes").EnumerateArray());
                Assert.Equal(JsonValueKind.Null, read.GetProperty("vector").ValueKind);
            }

            JsonElement off = await admin.SendAsync(HttpMethod.Post, Search, new { text = Person, cameras });
            Assert.Empty(off.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, off.GetProperty("textNotRead").ValueKind);
            Assert.Equal(cameras.Order(StringComparer.Ordinal), off.GetProperty("notSearched").EnumerateArray().Select(span => span.GetProperty("cameraId").GetString()));
            Assert.All(off.GetProperty("notSearched").EnumerateArray(), span => Assert.Equal("module_off", span.GetProperty("why").GetString()));

            Step("on: smart search switched on for the two cameras");
            foreach (string camera in cameras)
            {
                await admin.SendAsync(HttpMethod.Patch, $"devices/{camera}/settings", new { values = new Dictionary<string, object> { ["analysis.smart_search"] = true } });
            }

            Step("on: the walk is found by colour, a filter of a red top, on both cameras");
            filterId = (await admin.SendAsync(HttpMethod.Post, "filters", new
            {
                name = "Smart filter " + suffix,
                visibility = "private",
                conditions = new { version = 1, all = new object[] { new { kind = "attribute", attribute = "upper_color", values = Red } } },
            }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
            JsonElement[] byColour = [];
            await UntilAsync(
                async () => OnBoth(byColour = Items(await admin.SendAsync(HttpMethod.Post, Search, new { filter = filterId, cameras }), "event"), cameras),
                "the walk on both cameras by its red top",
                AFewWalks);
            Assert.All(byColour, item => Assert.Contains(item.GetProperty("reasons").EnumerateArray(), reason =>
                reason.GetProperty("kind").GetString() == "attribute" && reason.GetProperty("label").GetString() == "upper_color:red"
                && reason.GetProperty("word").GetString() is "good" or "strong"));

            Step("on: the walk is found by a sentence, on both cameras");
            JsonElement[] bySentence = [];
            await UntilAsync(
                async () => OnBoth(bySentence = Items(await admin.SendAsync(HttpMethod.Post, Search, new { text = Person, cameras }), "event"), cameras),
                "the walk on both cameras by its sentence",
                AFewWalks);
            Assert.All(bySentence, item => Assert.Contains(item.GetProperty("reasons").EnumerateArray(), reason =>
                reason.GetProperty("kind").GetString() == "describes" && reason.GetProperty("label").GetString() == Person
                && reason.GetProperty("word").GetString() is "good" or "strong"));

            Step("on: the parked car is found as a scene, on both cameras");
            JsonElement[] scenes = [];
            await UntilAsync(
                async () => OnBoth(scenes = Items(await admin.SendAsync(HttpMethod.Post, Search, new { text = Car, cameras }), "scene"), cameras),
                "the parked car on both cameras as a scene",
                AFewWalks);
            Assert.All(scenes, item => Assert.Contains(item.GetProperty("reasons").EnumerateArray(), reason =>
                reason.GetProperty("kind").GetString() == "describes" && reason.GetProperty("word").GetString() is "good" or "strong"));
            output.WriteLine($"on: {bySentence.Length} walks by sentence, {byColour.Length} by colour, {scenes.Length} scenes of the car");

            Step("a privacy mask drawn over the car on the first camera");
            await admin.SendAsync(HttpMethod.Put, $"devices/{first}/zones", new object[]
            {
                new
                {
                    name = "Mask " + suffix,
                    kind = "privacy_mask",
                    points = new[] { new { x = 0.28, y = 0.515 }, new { x = 1.0, y = 0.515 }, new { x = 1.0, y = 1.0 }, new { x = 0.28, y = 1.0 } },
                    minBoxHeight = (double?)null,
                    color = "accent",
                },
            });
            long masked = (await admin.SendAsync(HttpMethod.Get, "system/ai-load")).GetProperty("nowUnixMs").GetInt64();

            Step("masked: the second camera's car is described again after the mask, the first camera's is gone from the answer");
            JsonElement[] after = [];
            await UntilAsync(
                async () =>
                {
                    after = Items(await admin.SendAsync(HttpMethod.Post, Search, new { text = Car, cameras }), "scene");
                    return after.Any(item => item.GetProperty("cameraId").GetString() == second
                        && item.GetProperty("to").GetDateTimeOffset().ToUnixTimeMilliseconds() >= masked + 75_000);
                },
                "a scene of the unmasked camera described well after the mask",
                AFewWalks);
            Assert.DoesNotContain(after, item => item.GetProperty("cameraId").GetString() == first);
        }
        finally
        {
            if (filterId is not null)
            {
                using HttpResponseMessage _ = await admin.Http.DeleteAsync($"filters/{filterId}");
            }

            using (HttpResponseMessage _ = await admin.Http.PatchAsJsonAsync("settings", new { inherit = GlobalPaths }))
            {
            }

            await RemoveQuietlyAsync(admin, first);
            await RemoveQuietlyAsync(admin, second);
        }
    }

    /// <summary>Adds a redwalk camera by its RTSP addresses (it asks for no login), under the check's own name; its id.</summary>
    private static async Task<string> AdoptAsync(Box box, string name, string camera)
    {
        JsonElement adoption = await box.SendAsync(HttpMethod.Post, "adoptions/manual", new { name, mainAddress = Redwalk(camera, "main"), subAddress = Redwalk(camera, "sub") }, HttpStatusCode.Created);
        string adoptionId = adoption.GetProperty("id").GetString()!;
        JsonElement test = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/test");
        Assert.True(test.GetProperty("passed").GetBoolean(), test.GetRawText());
        return (await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/confirm", new { name }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
    }

    /// <summary>The camera's people as the detector logged them.</summary>
    private static async Task<JsonElement[]> PeopleAsync(Box box, string camera) =>
        [.. (await EventsAsync(box, camera)).Where(e => e.GetProperty("source").GetString() == "server_analytics" && e.GetProperty("kind").GetString() == "person")];

    /// <summary>The module's row of the AI load.</summary>
    private static async Task<JsonElement> ModuleLoadAsync(Box box) =>
        (await box.SendAsync(HttpMethod.Get, "system/ai-load")).GetProperty("sources").EnumerateArray().Single(source => source.GetProperty("id").GetString() == Module);

    /// <summary>
    /// An answer's items of one kind (<c>event</c> or <c>scene</c>). No word of the sentences is a camera's, zone's or day's, so none
    /// is lifted: a chip would narrow the search, and a zone chip would leave the scenes out.
    /// </summary>
    private static JsonElement[] Items(JsonElement answer, string kind)
    {
        Assert.Empty(answer.GetProperty("chips").EnumerateArray());
        return [.. answer.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("kind").GetString() == kind)];
    }

    private static bool OnBoth(JsonElement[] items, string[] cameras) =>
        cameras.All(camera => items.Any(item => item.GetProperty("cameraId").GetString() == camera));

    private void Step(string step)
    {
        _step = step;
        output.WriteLine($"step: {step}");
    }
}
