using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Tools.CameraSim.Onvif;

// The ONVIF half of CameraSim. Test-only; never part of a release.
// One simulated camera per port (see SimulatedCamera.ByPort), each at /onvif/device_service.
//   camerasim-onvif            run until stopped
//   camerasim-onvif --check    exit 0 when the cameras answer on this machine (the container's health check)
//
// Environment:
//   CAMERASIM_ONVIF_BIND       the address to listen on. Default 127.0.0.1: this machine only.
//                              The container image sets 0.0.0.0, and Compose decides what is published.
//   CAMERASIM_ONVIF_PORT       the port of the first camera, default 8581; the others follow it.
//   CAMERASIM_ONVIF_RTSP_PORT  the RTSP port named in stream addresses, default 8554.
//   CAMERASIM_ONVIF_MOVED_PORT the port of the moved camera (cam1 again, on a port cameras use other
//                              than 80), default 8899. It does not follow the first port.
//   CAMERASIM_SWITCHED_CLIPS   where encode.sh put the GOP-15 clips, default /media/gop15. Without them
//                              the gop15 and deaf15 cameras answer ONVIF and have no streams.
//   CAMERASIM_SWITCHED_PORT    the first of the four local ports their streams are served on, default
//                              8600: gop15/main, gop15/sub, deaf15/main, deaf15/sub (see mediamtx.yml).
//   CAMERASIM_ONVIF_HTTPS_PORT the port of the HTTPS camera (cam1 again, over HTTPS with a self-signed
//                              certificate made at start), default 8443. It does not follow the first port.
//   CAMERASIM_ONVIF_HTTPS_CERTIFICATE  "first" (the default) or "second": which of the two certificates
//                              made at start the HTTPS camera presents. A POST to
//                              /camerasim/https-certificate/first or /second switches while it runs: a
//                              camera whose certificate changed, for the case where a pin no longer matches.
//   CAMERASIM_ONVIF_DAHUA_PORT the port of the Dahua-shaped camera (HTTPS with the same certificates as the
//                              HTTPS camera, one H.265 main profile, a cam/realmonitor stream address), default 8444.
//   CAMERASIM_ONVIF_PTZ_PORT   the port of the first of seven PTZ cameras (full, fixed slots, blind, home lies, read only, fixed home, no home),
//                              default 8452; the others follow it. POST /camerasim/ptz-reset on a camera's own port resets its head and presets.
//   CAMERASIM_ONVIF_DISCOVERY  set to 1 to answer WS-Discovery probes on UDP 3702. Off by default.
//                              When on, a probe is answered with one datagram per camera, sent to the
//                              probe's source address and nowhere else. A source address can be
//                              forged, which makes this a reflector on a network that is not
//                              trusted: that is why it is off by default.

IPAddress bind = IPAddress.Parse(Setting("CAMERASIM_ONVIF_BIND", "127.0.0.1"));
int firstPort = int.Parse(Setting("CAMERASIM_ONVIF_PORT", "8581"), CultureInfo.InvariantCulture);
int rtspPort = int.Parse(Setting("CAMERASIM_ONVIF_RTSP_PORT", "8554"), CultureInfo.InvariantCulture);
int movedPort = int.Parse(Setting("CAMERASIM_ONVIF_MOVED_PORT", SimulatedCamera.MovedPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
bool discovery = Setting("CAMERASIM_ONVIF_DISCOVERY", "0") is "1" or "true";

// The streams of the GOP-15 cameras (gop15, deaf15), cut from the clips encode.sh made, each
// served on its own local port for the camera container's ffmpeg to publish. Only where the clips are.
string switchedClips = Setting("CAMERASIM_SWITCHED_CLIPS", "/media/gop15");
int switchedPort = int.Parse(Setting("CAMERASIM_SWITCHED_PORT", "8600"), CultureInfo.InvariantCulture);
var switched = new Dictionary<string, SwitchedFeed>(StringComparer.Ordinal);
if (args is not ["--check"] && Directory.Exists(switchedClips))
{
    foreach (string path in (string[])["gop15/main", "gop15/sub", "deaf15/main", "deaf15/sub"])
    {
        switched[path] = new SwitchedFeed(path, SwitchedFeed.Load(switchedClips, path.Split('/')[1]));
    }
}

Dictionary<int, OnvifResponder> responders = SimulatedCamera.ByPort.ToDictionary(
    pair => firstPort + pair.Key - SimulatedCamera.FirstPort,
    pair => new OnvifResponder(pair.Value, TimeProvider.System)
    {
        RtspPort = rtspPort,
        KeyframeAsked = profile => switched.GetValueOrDefault(profile.RtspPath)?.RequestKeyframe(),
    });
if (!responders.TryAdd(movedPort, new OnvifResponder(SimulatedCamera.Moved, TimeProvider.System) { RtspPort = rtspPort }))
{
    Console.Error.WriteLine($"CAMERASIM_ONVIF_MOVED_PORT {movedPort} is one of the other cameras' ports.");
    return 2;
}

int httpsPort = int.Parse(Setting("CAMERASIM_ONVIF_HTTPS_PORT", SimulatedCamera.HttpsPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
if (!responders.TryAdd(httpsPort, new OnvifResponder(SimulatedCamera.Https, TimeProvider.System) { RtspPort = rtspPort, Secure = true }))
{
    Console.Error.WriteLine($"CAMERASIM_ONVIF_HTTPS_PORT {httpsPort} is one of the other cameras' ports.");
    return 2;
}

int dahuaPort = int.Parse(Setting("CAMERASIM_ONVIF_DAHUA_PORT", SimulatedCamera.DahuaPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
if (!responders.TryAdd(dahuaPort, new OnvifResponder(SimulatedCamera.Dahua, TimeProvider.System) { RtspPort = rtspPort, Secure = true }))
{
    Console.Error.WriteLine($"CAMERASIM_ONVIF_DAHUA_PORT {dahuaPort} is one of the other cameras' ports.");
    return 2;
}

// The cameras of the stream tuning tests: one that clamps the frame rate, one that refuses a resolution it lists.
int clampPort = int.Parse(Setting("CAMERASIM_ONVIF_CLAMP_PORT", SimulatedCamera.ClampPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
int pickyPort = int.Parse(Setting("CAMERASIM_ONVIF_PICKY_PORT", SimulatedCamera.PickyPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
if (!responders.TryAdd(clampPort, new OnvifResponder(SimulatedCamera.Clamp, TimeProvider.System) { RtspPort = rtspPort })
    || !responders.TryAdd(pickyPort, new OnvifResponder(SimulatedCamera.Picky, TimeProvider.System) { RtspPort = rtspPort }))
{
    Console.Error.WriteLine($"CAMERASIM_ONVIF_CLAMP_PORT {clampPort} or CAMERASIM_ONVIF_PICKY_PORT {pickyPort} is one of the other cameras' ports.");
    return 2;
}

// The PTZ cameras (Task 65): seven in a row from the first port, which does not follow the first camera's port.
int ptzFirstPort = int.Parse(Setting("CAMERASIM_ONVIF_PTZ_PORT", SimulatedCamera.PtzFirstPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
foreach ((int offset, SimulatedCamera ptzCamera) in SimulatedCamera.PtzByPort.Select(pair => (pair.Key - SimulatedCamera.PtzFirstPort, pair.Value)))
{
    if (!responders.TryAdd(ptzFirstPort + offset, new OnvifResponder(ptzCamera, TimeProvider.System) { RtspPort = rtspPort }))
    {
        Console.Error.WriteLine($"CAMERASIM_ONVIF_PTZ_PORT {ptzFirstPort} makes a port that is one of the other cameras' ports.");
        return 2;
    }
}

// The two HTTPS PTZ cameras of Task 72: one slow to answer, one that names its PTZ service on plain HTTP, port 80.
int ptzSlowPort = int.Parse(Setting("CAMERASIM_ONVIF_PTZ_SLOW_PORT", SimulatedCamera.PtzSlowHttpsPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
int ptzAddressPort = int.Parse(Setting("CAMERASIM_ONVIF_PTZ_ADDRESS_PORT", SimulatedCamera.PtzWrongAddressPort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
if (!responders.TryAdd(ptzSlowPort, new OnvifResponder(SimulatedCamera.PtzSlowHttps, TimeProvider.System) { RtspPort = rtspPort, Secure = true })
    || !responders.TryAdd(ptzAddressPort, new OnvifResponder(SimulatedCamera.PtzWrongAddress, TimeProvider.System) { RtspPort = rtspPort, Secure = true }))
{
    Console.Error.WriteLine($"CAMERASIM_ONVIF_PTZ_SLOW_PORT {ptzSlowPort} or CAMERASIM_ONVIF_PTZ_ADDRESS_PORT {ptzAddressPort} is one of the other cameras' ports.");
    return 2;
}

// The camera whose main and sub differ in shape (16:9 and 4:3), for the one-camera view's layout tests.
int widePort = int.Parse(Setting("CAMERASIM_ONVIF_WIDE_PORT", SimulatedCamera.WidePort.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
if (!responders.TryAdd(widePort, new OnvifResponder(SimulatedCamera.Wide, TimeProvider.System) { RtspPort = rtspPort }))
{
    Console.Error.WriteLine($"CAMERASIM_ONVIF_WIDE_PORT {widePort} is one of the other cameras' ports.");
    return 2;
}

using var certificates = new SimulatedCertificates(Setting("CAMERASIM_ONVIF_HTTPS_CERTIFICATE", "first") == "second" ? 1 : 0);

if (args is ["--check"])
{
    return await CheckAsync(bind, responders) ? 0 : 1;
}

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    // The request handler refuses a body over 64 KB itself, with HTTP 413, the same for a body
    // with a Content-Length and for a chunked one. This is the hard stop behind it: what is left
    // of a refused body is read and thrown away up to here, so the client gets to read the
    // refusal, and past it Kestrel ends the request.
    kestrel.Limits.MaxRequestBodySize = 1024 * 1024;

    // The silent camera holds a connection for as long as the client leaves it open, and the
    // slow one for two seconds. A stray client that keeps opening them must not be able to use
    // up the machine's sockets: past this many connections the next ones are closed at once.
    kestrel.Limits.MaxConcurrentConnections = 256;
    kestrel.Limits.MaxRequestHeaderCount = 32;
    kestrel.Limits.MaxRequestHeadersTotalSize = 8 * 1024;
    foreach (int port in responders.Keys)
    {
        if (port == httpsPort || port == dahuaPort || port == ptzSlowPort || port == ptzAddressPort)
        {
            kestrel.Listen(bind, port, listen => listen.UseHttps(https => https.ServerCertificateSelector = (_, _) => certificates.Presented));
        }
        else
        {
            kestrel.Listen(bind, port);
        }
    }
});
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2));
WebApplication app = builder.Build();

app.MapPost("/onvif/{service}", async (HttpContext context, IHostApplicationLifetime lifetime) =>
{
    if (!responders.TryGetValue(context.Connection.LocalPort, out OnvifResponder? responder))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    using var stopping = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
    try
    {
        string? request = await ReadRequestAsync(context.Request, stopping.Token);
        if (request is null)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        if (responder.Camera.NeverAnswers)
        {
            // Held until the client gives up or the simulator stops.
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping.Token);
        }

        if (responder.Camera.AnswerDelay > TimeSpan.Zero)
        {
            await Task.Delay(responder.Camera.AnswerDelay, stopping.Token);
        }

        OnvifReply reply = responder.Handle(request, context.Request.Host.Value ?? "localhost");
        context.Response.StatusCode = reply.Status;
        context.Response.ContentType = "application/soap+xml; charset=utf-8";
        await context.Response.WriteAsync(reply.Body, stopping.Token);
    }
    catch (OperationCanceledException)
    {
        // The client went away, or the simulator is stopping: there is nobody to answer.
        context.Abort();
    }
});

// Puts the PTZ camera this request was made to back as it was at start: its head, presets and home.
app.MapPost("/camerasim/ptz-reset", (HttpContext context) =>
{
    if (!responders.TryGetValue(context.Connection.LocalPort, out OnvifResponder? responder) || responder.Camera.Ptz is null)
    {
        return Results.NotFound();
    }

    responder.ResetPtz();
    return Results.NoContent();
});

// Switches the certificate the HTTPS camera presents; answers with the SHA-256 fingerprint it presents now.
app.MapPost("/camerasim/https-certificate/{which}", (string which) =>
{
    if (which is not ("first" or "second"))
    {
        return Results.NotFound();
    }

    certificates.Choose(which == "second" ? 1 : 0);
    return Results.Text(certificates.PresentedSha256);
});

Console.WriteLine($"CameraSim ONVIF on {bind}, stream addresses name RTSP port {rtspPort}, discovery {(discovery ? "on" : "off")}:");
Console.WriteLine($"  the HTTPS camera on {httpsPort} presents certificate {certificates.PresentedSha256}");
foreach ((int port, OnvifResponder responder) in responders.OrderBy(pair => pair.Key))
{
    Console.WriteLine($"  {port}  {responder.Camera.Name}");
}

using var stop = new CancellationTokenSource();
Task probes = discovery ? AnswerProbesAsync(responders, stop.Token) : Task.CompletedTask;
Task[] streams = [.. switched.Values.Select((stream, i) => stream.ServeAsync(new IPEndPoint(IPAddress.Loopback, switchedPort + i), stop.Token))];
foreach ((SwitchedFeed stream, int i) in switched.Values.Select((stream, i) => (stream, i)))
{
    Console.WriteLine($"  {stream.Name} on 127.0.0.1:{switchedPort + i}");
}

await app.RunAsync();
await stop.CancelAsync();
await probes;
await Task.WhenAll(streams);
return 0;

// The request as text, or null when it is larger than a camera would take. A SOAP request of the
// wizard is under two kilobytes. Counted while reading, so a chunked body is held to the same
// limit as one that states its length.
static async Task<string?> ReadRequestAsync(HttpRequest request, CancellationToken cancellation)
{
    const int MaxRequestBytes = 64 * 1024;
    if (request.ContentLength > MaxRequestBytes)
    {
        return null;
    }

    using var body = new MemoryStream();
    byte[] buffer = new byte[8 * 1024];
    int read;
    while ((read = await request.Body.ReadAsync(buffer, cancellation)) > 0)
    {
        if (body.Length + read > MaxRequestBytes)
        {
            return null;
        }

        body.Write(buffer, 0, read);
    }

    return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
}

static string Setting(string name, string fallback)
{
    string? value = Environment.GetEnvironmentVariable(name);
    return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

// Asks every camera for its clock, which needs no login. The one that never answers is only connected to.
static async Task<bool> CheckAsync(IPAddress bind, Dictionary<int, OnvifResponder> responders)
{
    IPAddress target = bind.Equals(IPAddress.Any) ? IPAddress.Loopback : bind;
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    try
    {
        foreach ((int port, OnvifResponder responder) in responders)
        {
            // The HTTPS camera is only connected to: this check trusts no certificate it was not given.
            if (responder.Camera.NeverAnswers || responder.Secure)
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(target, port);
                continue;
            }

            using var content = new StringContent(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><GetSystemDateAndTime xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/></s:Body></s:Envelope>",
                Encoding.UTF8,
                "application/soap+xml");
            using HttpResponseMessage reply = await http.PostAsync(new Uri($"http://{target}:{port}/onvif/device_service"), content);
            if (!reply.IsSuccessStatusCode)
            {
                Console.Error.WriteLine($"The camera on port {port} answered HTTP {(int)reply.StatusCode}.");
                return false;
            }
        }

        return true;
    }
    catch (Exception error) when (error is HttpRequestException or SocketException or OperationCanceledException)
    {
        Console.Error.WriteLine($"A camera does not answer: {error.Message}");
        return false;
    }
}

// Multicast does not cross a Docker bridge, so this is of use only on a host network or outside
// a container. Tests that run in containers add cameras by address instead.
static async Task AnswerProbesAsync(Dictionary<int, OnvifResponder> responders, CancellationToken cancellation)
{
    try
    {
        using var responder = new DiscoveryResponder(
            new IPEndPoint(IPAddress.Any, DiscoveryResponder.Multicast.Port),
            DiscoveryResponder.Multicast.Address,
            responders);
        await responder.RunAsync(cancellation);
    }
    catch (SocketException error)
    {
        Console.Error.WriteLine($"WS-Discovery is not answered: {error.Message}");
    }
}
