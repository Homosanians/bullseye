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
//   CAMERASIM_ONVIF_DISCOVERY  set to 1 to answer WS-Discovery probes on UDP 3702. Off by default.
//                              Even when on, nothing is sent except answers to the sender of a probe.

IPAddress bind = IPAddress.Parse(Setting("CAMERASIM_ONVIF_BIND", "127.0.0.1"));
int firstPort = int.Parse(Setting("CAMERASIM_ONVIF_PORT", "8581"), CultureInfo.InvariantCulture);
int rtspPort = int.Parse(Setting("CAMERASIM_ONVIF_RTSP_PORT", "8554"), CultureInfo.InvariantCulture);
bool discovery = Setting("CAMERASIM_ONVIF_DISCOVERY", "0") is "1" or "true";

Dictionary<int, OnvifResponder> responders = SimulatedCamera.ByPort.ToDictionary(
    pair => firstPort + pair.Key - SimulatedCamera.FirstPort,
    pair => new OnvifResponder(pair.Value, TimeProvider.System) { RtspPort = rtspPort });

if (args is ["--check"])
{
    return await CheckAsync(bind, responders) ? 0 : 1;
}

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    // A SOAP request of the wizard is under two kilobytes.
    kestrel.Limits.MaxRequestBodySize = 64 * 1024;
    foreach (int port in responders.Keys)
    {
        kestrel.Listen(bind, port);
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
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        string request = await reader.ReadToEndAsync(stopping.Token);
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

Console.WriteLine($"CameraSim ONVIF on {bind}, stream addresses name RTSP port {rtspPort}, discovery {(discovery ? "on" : "off")}:");
foreach ((int port, OnvifResponder responder) in responders.OrderBy(pair => pair.Key))
{
    Console.WriteLine($"  {port}  {responder.Camera.Name}");
}

using var stop = new CancellationTokenSource();
Task probes = discovery ? AnswerProbesAsync(responders, stop.Token) : Task.CompletedTask;
await app.RunAsync();
await stop.CancelAsync();
await probes;
return 0;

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
            if (responder.Camera.NeverAnswers)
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
