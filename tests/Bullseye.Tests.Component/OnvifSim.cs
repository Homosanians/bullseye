using System.Globalization;
using System.Text;

namespace Bullseye.Tests.Component;

/// <summary>
/// The ONVIF half of the simulator in tools/CameraSim, as these tests reach it: one simulated
/// camera per port. <c>BULLSEYE_CAMERASIM_ONVIF</c> is the address of the first one (default
/// <c>http://127.0.0.1:8581</c>); the others are on the ports after it, in the order of
/// tools/CameraSim/compose.yaml. <c>CAMERASIM_ONVIF_RTSP_PORT</c> (default 8554) is the RTSP
/// port the simulator was told to name in stream addresses, the same variable Compose reads.
/// </summary>
internal static class OnvifSim
{
    public const string HowToStart = "Start it with: docker compose -f tools/CameraSim/compose.yaml up --detach --wait";

    public static Uri First { get; } = new(Setting("BULLSEYE_CAMERASIM_ONVIF", "http://127.0.0.1:8581"));

    public static int RtspPort { get; } = int.Parse(Setting("CAMERASIM_ONVIF_RTSP_PORT", "8554"), CultureInfo.InvariantCulture);

    private static Lazy<string?> Unreachable { get; } = new(WhyUnreachable);

    /// <summary>Null when the simulator answers ONVIF; otherwise why the tests that need it are skipped.</summary>
    public static string? SkipReason => CameraSim.Required ? null : Unreachable.Value;

    /// <summary>The device service of the camera that many ports after the first.</summary>
    public static Uri DeviceService(int offset) =>
        new UriBuilder(First) { Port = First.Port + offset, Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The device service of the Dahua-shaped camera: HTTPS with a self-signed certificate, on the host of
    /// <see cref="First"/>, at <c>BULLSEYE_CAMERASIM_DAHUA_PORT</c> (default 8592, where compose.yaml publishes it).
    /// </summary>
    public static Uri DahuaDeviceService { get; } =
        new UriBuilder(First) { Scheme = Uri.UriSchemeHttps, Port = int.Parse(Setting("BULLSEYE_CAMERASIM_DAHUA_PORT", "8592"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The camera whose encoder holds the frame rate down to 15 fps, on the host of <see cref="First"/>, at
    /// <c>BULLSEYE_CAMERASIM_CLAMP_PORT</c> (default 8593, where compose.yaml publishes it).
    /// </summary>
    public static Uri ClampDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_CLAMP_PORT", "8593"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The camera that lists 2560x1440 and refuses to be set to it, at <c>BULLSEYE_CAMERASIM_PICKY_PORT</c>
    /// (default 8594, where compose.yaml publishes it).
    /// </summary>
    public static Uri PickyDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_PICKY_PORT", "8594"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The device service of one of the seven PTZ cameras (0 full, 1 fixed slots, 2 blind, 3 home lies, 4 read only, 5 fixed home, 6 no home), on the host of
    /// <see cref="First"/>, at <c>BULLSEYE_CAMERASIM_PTZ_PORT</c> (default 8596, where compose.yaml publishes the first) and the ports after it.
    /// </summary>
    public static Uri PtzDeviceService(int camera) =>
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_PTZ_PORT", "8596"), CultureInfo.InvariantCulture) + camera, Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The device service of one of the four event cameras (0 PullPoint and Basic Notification, 1 Basic Notification only, 2 no Events service,
    /// 3 PullPoint only with a clock 12 s ahead and a time zone that takes a fixed offset only), on the host of <see cref="First"/>, at
    /// <c>BULLSEYE_CAMERASIM_EVENTS_PORT</c> (default 8607, where compose.yaml publishes the first) and the ports after it.
    /// </summary>
    public static Uri EventsDeviceService(int camera) =>
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_EVENTS_PORT", "8607"), CultureInfo.InvariantCulture) + camera, Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The device service of the Hikvision-shaped event camera (holds an empty pull 25 s, says motion on two topics, sends status properties
    /// in its Initialized burst), on the host of <see cref="First"/>, at <c>BULLSEYE_CAMERASIM_EVENTS_HOLD_PORT</c> (default 8613, where
    /// compose.yaml publishes it).
    /// </summary>
    public static Uri EventsHeldPullsDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_EVENTS_HOLD_PORT", "8613"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>Raises one event ("motion-start", "motion-stop", "tamper", "tamper-stop", "person", "vehicle" or "pulse") to every live subscription of an event camera.</summary>
    public static Task RaiseEventAsync(int camera, string name) => RaiseEventAsync(EventsDeviceService(camera), name);

    /// <summary>Raises one event to every live subscription of the event camera at <paramref name="deviceService"/>.</summary>
    public static async Task RaiseEventAsync(Uri deviceService, string name)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var content = new StringContent($"{{\"event\":\"{name}\"}}", Encoding.UTF8, "application/json");
        using HttpResponseMessage reply = await http.PostAsync(new Uri(deviceService, "/camerasim/events/raise"), content);
        reply.EnsureSuccessStatusCode();
    }

    /// <summary>Drops every subscription of an event camera, as a camera does that forgot them.</summary>
    public static async Task ForgetSubscriptionsAsync(int camera)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using HttpResponseMessage reply = await http.PostAsync(new Uri(EventsDeviceService(camera), "/camerasim/events/reset"), content: null);
        reply.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Changes a simulated camera's clock while it runs (<c>POST /camerasim/clock</c> on the camera's own port): how far it is from real time,
    /// and whether it refuses to be set.
    /// </summary>
    public static async Task SetClockAsync(Uri deviceService, int offsetSeconds, bool refuseSet)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var content = new StringContent(
            string.Create(CultureInfo.InvariantCulture, $"{{\"offsetSeconds\":{offsetSeconds},\"refuseSet\":{(refuseSet ? "true" : "false")}}}"),
            Encoding.UTF8,
            "application/json");
        using HttpResponseMessage reply = await http.PostAsync(new Uri(deviceService, "/camerasim/clock"), content);
        reply.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// The talk camera (cam1 with a speaker and an ONVIF backchannel), at <c>BULLSEYE_CAMERASIM_TALK_PORT</c> (default 8614, where
    /// compose.yaml publishes it). Its stream addresses name the backchannel responder.
    /// </summary>
    public static Uri TalkDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_TALK_PORT", "8614"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>
    /// The Dahua-shaped talk camera (an audio output, the maker's HTTP audio API, no backchannel), at
    /// <c>BULLSEYE_CAMERASIM_DAHUA_TALK_PORT</c> (default 8615, where compose.yaml publishes it).
    /// </summary>
    public static Uri DahuaTalkDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_DAHUA_TALK_PORT", "8615"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>The PTZ camera that only takes steps (no continuous move), at <c>BULLSEYE_CAMERASIM_PTZ_RELATIVE_PORT</c> (default 8611).</summary>
    public static Uri PtzRelativeOnlyDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_PTZ_RELATIVE_PORT", "8611"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>The PTZ camera whose pan and tilt are crossed and whose tilt is inverted, at <c>BULLSEYE_CAMERASIM_PTZ_SWAPPED_PORT</c> (default 8612).</summary>
    public static Uri PtzSwappedDeviceService { get; } =
        new UriBuilder(First) { Port = int.Parse(Setting("BULLSEYE_CAMERASIM_PTZ_SWAPPED_PORT", "8612"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>The PTZ camera over HTTPS that takes 1.5 s over every request, at <c>BULLSEYE_CAMERASIM_PTZ_SLOW_PORT</c> (default 8605).</summary>
    public static Uri PtzSlowHttpsDeviceService { get; } =
        new UriBuilder(First) { Scheme = Uri.UriSchemeHttps, Port = int.Parse(Setting("BULLSEYE_CAMERASIM_PTZ_SLOW_PORT", "8605"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>The PTZ camera over HTTPS that names its PTZ service on plain HTTP, port 80, at <c>BULLSEYE_CAMERASIM_PTZ_ADDRESS_PORT</c> (default 8606).</summary>
    public static Uri PtzWrongAddressDeviceService { get; } =
        new UriBuilder(First) { Scheme = Uri.UriSchemeHttps, Port = int.Parse(Setting("BULLSEYE_CAMERASIM_PTZ_ADDRESS_PORT", "8606"), CultureInfo.InvariantCulture), Path = "/onvif/device_service" }.Uri;

    /// <summary>A client that takes the simulator's own self-signed certificate (tools/CameraSim/Onvif/SimulatedCertificates.cs) and no other.</summary>
    public static HttpClient SimulatorClient(TimeSpan timeout) =>
        new(new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.Subject == "CN=CameraSim HTTPS camera, O=CameraSim" },
        })
        {
            Timeout = timeout,
        };

    /// <summary>Puts the HTTPS PTZ camera at <paramref name="deviceService"/> back as it was at the simulator's start.</summary>
    public static async Task ResetPtzAsync(Uri deviceService)
    {
        using HttpClient http = SimulatorClient(TimeSpan.FromSeconds(10));
        using HttpResponseMessage reply = await http.PostAsync(new Uri(deviceService, "/camerasim/ptz-reset"), content: null);
        reply.EnsureSuccessStatusCode();
    }

    /// <summary>Puts a PTZ camera's head, presets and home back as they were at the simulator's start.</summary>
    public static async Task ResetPtzAsync(int camera)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        Uri address = new(PtzDeviceService(camera), "/camerasim/ptz-reset");
        using HttpResponseMessage reply = await http.PostAsync(address, content: null);
        reply.EnsureSuccessStatusCode();
    }

    private static string Setting(string name, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static Lazy<string?> EventsUnreachable { get; } = new(() => WhyUnreachable(EventsDeviceService(3), "the event cameras"));

    /// <summary>Null when the event camera with the wrong clock answers ONVIF (an older simulator has none); otherwise why the tests that need it are skipped.</summary>
    public static string? EventsSkipReason => CameraSim.Required ? null : SkipReason ?? EventsUnreachable.Value;

    private static Lazy<string?> HeldPullsUnreachable { get; } = new(() => WhyUnreachable(EventsHeldPullsDeviceService, "the event camera that holds its pulls"));

    /// <summary>Null when the Hikvision-shaped event camera answers ONVIF (an older simulator has none); otherwise why the tests that need it are skipped.</summary>
    public static string? HeldPullsSkipReason => CameraSim.Required ? null : SkipReason ?? HeldPullsUnreachable.Value;

    /// <summary>Asks the first camera for its clock: anything else listening on the port is not the simulator.</summary>
    private static string? WhyUnreachable() => WhyUnreachable(DeviceService(0), "the first camera");

    private static string? WhyUnreachable(Uri camera, string what)
    {
        string unreachable = $"CameraSim does not answer ONVIF for {what} at {camera}. {HowToStart}";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var content = new StringContent(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><GetSystemDateAndTime xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/></s:Body></s:Envelope>",
                Encoding.UTF8,
                "application/soap+xml");
            using HttpResponseMessage reply = http.PostAsync(camera, content).GetAwaiter().GetResult();
            string body = reply.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return reply.IsSuccessStatusCode && body.Contains("UTCDateTime", StringComparison.Ordinal) ? null : unreachable;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            return unreachable;
        }
    }
}

/// <summary>A test that needs the simulator's ONVIF cameras. It is skipped, with the reason, when they do not answer.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class OnvifSimulatorFactAttribute : FactAttribute
{
    public OnvifSimulatorFactAttribute()
    {
        Skip = OnvifSim.SkipReason;
    }
}

/// <summary>A test with cases that needs the simulator's ONVIF cameras.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class OnvifSimulatorTheoryAttribute : TheoryAttribute
{
    public OnvifSimulatorTheoryAttribute()
    {
        Skip = OnvifSim.SkipReason;
    }
}

/// <summary>A test that needs the simulator's event camera that holds its pulls. It is skipped locally when it does not answer, and fails when the simulator is required.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class OnvifHeldPullsSimulatorFactAttribute : FactAttribute
{
    public OnvifHeldPullsSimulatorFactAttribute()
    {
        Skip = OnvifSim.HeldPullsSkipReason;
    }
}

/// <summary>A test that needs the simulator's event cameras. It is skipped locally when they do not answer, and fails when the simulator is required.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class OnvifEventsSimulatorFactAttribute : FactAttribute
{
    public OnvifEventsSimulatorFactAttribute()
    {
        Skip = OnvifSim.EventsSkipReason;
    }
}
