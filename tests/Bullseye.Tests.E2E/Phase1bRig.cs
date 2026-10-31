using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

// The checks share one box: SmallRecorderTests counts the devices and the health alerts, and leaves a camera recording for
// deploy/e2e.sh to stop. One test at a time; each removes what it made.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Bullseye.Tests.E2E;

/// <summary>
/// What the Phase 1b checks need around the box: the admin's sign-in, adoption, waiting, the run's marker secrets,
/// mailpit's API and CameraSim's own controls. Where each is comes from the environment that deploy/e2e.sh sets.
/// </summary>
internal static class Phase1bRig
{
    public const string AdminPassword = "sim-admin-password";

    /// <summary>The event cameras of CameraSim as the box reaches them (8460 to 8463, Task 33).</summary>
    public static string EventCamera(int number) =>
        Environment.GetEnvironmentVariable($"BULLSEYE_E2E_EVENT_CAMERA_{number}") ?? $"camera:{8459 + number}";

    public static async Task SignInAsync(Box box, string user = "admin", string password = AdminPassword)
    {
        await box.SendAsync(HttpMethod.Post, "session", new { username = user, password });
        JsonElement session = await box.SendAsync(HttpMethod.Get, "session");
        Assert.True(session.GetProperty("state").GetString() == "signedIn", session.GetRawText());
    }

    /// <summary>Adopts a camera by its address with the simulator's login, under a name of the check's own; its id.</summary>
    public static async Task<string> AdoptAsync(Box box, string address, string name)
    {
        JsonElement found = await box.SendAsync(HttpMethod.Post, "discovery/probe", new { address });
        JsonElement adoption = await box.SendAsync(HttpMethod.Post, "adoptions", new { cameraId = found.GetProperty("id").GetString(), username = "viewer", password = "sim-password" }, HttpStatusCode.Created);
        string adoptionId = adoption.GetProperty("id").GetString()!;
        JsonElement test = await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/test");
        Assert.True(test.GetProperty("passed").GetBoolean(), test.GetRawText());
        return (await box.SendAsync(HttpMethod.Post, $"adoptions/{adoptionId}/confirm", new { name }, HttpStatusCode.Created)).GetProperty("id").GetString()!;
    }

    /// <summary>Removes a camera the check adopted; a failure here does not hide the check's own.</summary>
    public static async Task RemoveQuietlyAsync(Box box, string? id)
    {
        if (id is not null)
        {
            using HttpResponseMessage _ = await box.Http.DeleteAsync($"devices/{id}");
        }
    }

    public static async Task WaitOnlineAsync(Box box, string id) =>
        await UntilAsync(async () => StatusOf(await box.SendAsync(HttpMethod.Get, "devices"), id) == "online", "the camera to be online", TimeSpan.FromSeconds(60));

    public static string? StatusOf(JsonElement devices, string id) =>
        devices.GetProperty("items").EnumerateArray().Where(device => device.GetProperty("id").GetString() == id).Select(device => device.GetProperty("status").GetString()).FirstOrDefault();

    public static async Task UntilAsync(Func<Task<bool>> condition, string what, TimeSpan longest)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + longest;
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, $"Waited {longest.TotalSeconds:0} s for {what}.");
            await Task.Delay(500);
        }
    }

    public static string Range(DateTimeOffset from, DateTimeOffset to) =>
        $"from={Uri.EscapeDataString(from.ToString("o", CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString(to.ToString("o", CultureInfo.InvariantCulture))}";

    /// <summary>A new secret of the check's own: letters and digits only, so that a log line holding it is found by plain text.</summary>
    public static string NewSecret(string prefix) => prefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12));

    /// <summary>
    /// Writes a secret of the run to the file deploy/e2e.sh reads after the tests (BULLSEYE_E2E_MARKERS): no line of the
    /// box's log may hold it. Never to the test's output, which CI keeps.
    /// </summary>
    public static void Marker(string name, string value)
    {
        string path = Environment.GetEnvironmentVariable("BULLSEYE_E2E_MARKERS")
            ?? throw new InvalidOperationException("BULLSEYE_E2E_MARKERS must name the run's marker file, as deploy/e2e.sh sets it.");
        File.AppendAllText(path, $"{name}={value}\n");
    }

    /// <summary>The value of a global setting, as <c>GET settings</c> gives it.</summary>
    public static async Task<JsonElement> GlobalSettingAsync(Box box, string path) =>
        (await box.SendAsync(HttpMethod.Get, "settings")).GetProperty("values").EnumerateArray()
            .Single(value => value.GetProperty("path").GetString() == path).GetProperty("value");

    /// <summary>The camera's health alerts of one kind.</summary>
    public static async Task<JsonElement[]> AlertsAsync(Box box, string cameraId, string kind) =>
        [.. (await box.SendAsync(HttpMethod.Get, "health")).GetProperty("alerts").EnumerateArray()
            .Where(alert => alert.GetProperty("cameraId").GetString() == cameraId && alert.GetProperty("kind").GetString() == kind)];

    /// <summary>The camera's events in the log, oldest first.</summary>
    public static async Task<JsonElement[]> EventsAsync(Box box, string cameraId) =>
        [.. (await box.SendAsync(HttpMethod.Get, $"events?camera={Uri.EscapeDataString(cameraId)}&limit=100")).GetProperty("items").EnumerateArray()
            .OrderBy(e => e.GetProperty("start").GetDateTimeOffset())];
}

/// <summary>Mailpit's API on this machine (deploy/docker-compose.e2e.yml publishes it on 127.0.0.1).</summary>
internal sealed class Mailpit : IDisposable
{
    private readonly HttpClient _http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("BULLSEYE_E2E_MAILPIT") ?? "http://127.0.0.1:28025").TrimEnd('/') + "/"),
        Timeout = TimeSpan.FromSeconds(20),
    };

    /// <summary>The subjects of the messages to <paramref name="to"/>, newest first.</summary>
    public async Task<string[]> SubjectsToAsync(string to)
    {
        using JsonDocument messages = JsonDocument.Parse(await _http.GetStringAsync("api/v1/messages?limit=200"));
        return
        [
            .. messages.RootElement.GetProperty("messages").EnumerateArray()
                .Where(message => message.GetProperty("To").EnumerateArray().Any(address => string.Equals(address.GetProperty("Address").GetString(), to, StringComparison.OrdinalIgnoreCase)))
                .Select(message => message.GetProperty("Subject").GetString() ?? string.Empty),
        ];
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// CameraSim's own controls on an event camera, by its published port on this machine (8607 to 8610 for event cameras 1 to 4,
/// tools/CameraSim/compose.yaml): raise an event, change its clock, read its clock as the box does (ONVIF, no login).
/// </summary>
internal sealed class CameraSimControl : IDisposable
{
    private readonly HttpClient _http;

    public CameraSimControl(int eventCamera)
    {
        string host = Environment.GetEnvironmentVariable("BULLSEYE_E2E_CAMERASIM_HOST") ?? "127.0.0.1";
        int first = int.TryParse(Environment.GetEnvironmentVariable("BULLSEYE_E2E_EVENTS_PUBLISH"), out int port) ? port : 8607;
        _http = new HttpClient { BaseAddress = new Uri($"http://{host}:{first + eventCamera - 1}/"), Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task RaiseAsync(string name)
    {
        using HttpResponseMessage response = await _http.PostAsJsonAsync("camerasim/events/raise", new { @event = name });
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"CameraSim did not raise {name}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    public async Task ClockAsync(object change)
    {
        using HttpResponseMessage response = await _http.PostAsJsonAsync("camerasim/clock", change);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"CameraSim did not take the clock change: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>The camera's UTC clock as its ONVIF device service says it (whole seconds).</summary>
    public async Task<DateTimeOffset> ReadClockAsync()
    {
        const string Request = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><GetSystemDateAndTime xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/></s:Body></s:Envelope>";
        using var content = new StringContent(Request, Encoding.UTF8, "application/soap+xml");
        using HttpResponseMessage response = await _http.PostAsync("onvif/device_service", content);
        response.EnsureSuccessStatusCode();
        XDocument answer = XDocument.Parse(await response.Content.ReadAsStringAsync());
        XElement utc = answer.Descendants().First(element => element.Name.LocalName == "UTCDateTime");
        int Part(string name) => int.Parse(utc.Descendants().First(element => element.Name.LocalName == name).Value, CultureInfo.InvariantCulture);
        return new DateTimeOffset(Part("Year"), Part("Month"), Part("Day"), Part("Hour"), Part("Minute"), Part("Second"), TimeSpan.Zero);
    }

    public void Dispose() => _http.Dispose();
}
