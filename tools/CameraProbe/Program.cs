using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;
using Bullseye.Tools.CameraProbe;
using Microsoft.Extensions.Logging;

// cameraprobe: finds ONVIF cameras, logs in, reads their stream links and reports what
// each stream carries. The report, the tables on standard output, names cameras by vendor
// and model only and holds no addresses. The progress lines and the log on standard error
// name each camera's host. No user name or password is printed.
//
// usage: cameraprobe [--verbose] [--debug-camera <host>] [address ...]
//   address            a camera's IP or its ONVIF device service URL; skips discovery
//   --verbose          log at Information instead of Warning
//   --debug-camera h   log everything about the camera at host h at Debug
// Credentials: typed at the prompt, or taken from BULLSEYE_CAMERA_USER and
// BULLSEYE_CAMERA_PASSWORD.

var addresses = new List<string>();
LogLevel defaultLevel = LogLevel.Warning;
var rules = new List<LogRule>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--verbose":
            defaultLevel = LogLevel.Information;
            break;
        case "--debug-camera" when i + 1 < args.Length:
            rules.Add(new LogRule(LogLevel.Debug, AttributeName: "Camera", AttributeValue: args[++i]));
            break;
        case "--help" or "-h":
            Console.WriteLine("usage: cameraprobe [--verbose] [--debug-camera <host>] [address ...]");
            return 0;
        default:
            addresses.Add(args[i]);
            break;
    }
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

using var provider = new RuleConsoleLoggerProvider(
    new LogRuleSource(new LogRuleSet(defaultLevel, rules)),
    Console.Error,
    TimeProvider.System);
using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
ILogger log = loggers.CreateLogger("Bullseye.Tools.CameraProbe");

List<DiscoveredDevice> devices = [];
if (addresses.Count > 0)
{
    foreach (string address in addresses)
    {
        Uri service = address.Contains("://", StringComparison.Ordinal)
            ? new Uri(address)
            : new Uri($"http://{address}/onvif/device_service");
        devices.Add(new DiscoveredDevice(service, null, null));
    }
}
else
{
    Console.Error.WriteLine("Looking for ONVIF cameras on the local network (5 s)...");
    devices.AddRange(await new WsDiscoveryClient(loggers.CreateLogger<WsDiscoveryClient>())
        .DiscoverAsync(TimeSpan.FromSeconds(5), cancel.Token));
    if (devices.Count == 0)
    {
        Console.Error.WriteLine("No cameras answered. Discovery does not cross routers; pass the camera's IP instead.");
        return 1;
    }
}

Console.Error.WriteLine($"{devices.Count} camera(s):");
foreach (DiscoveredDevice device in devices)
{
    Console.Error.WriteLine($"  {device.DeviceService.Host}  {device.Name} {device.Hardware}".TrimEnd());
}

string user = Environment.GetEnvironmentVariable("BULLSEYE_CAMERA_USER") ?? Prompt("ONVIF user [admin]: ", secret: false);
if (user.Length == 0)
{
    user = "admin";
}

string password = Environment.GetEnvironmentVariable("BULLSEYE_CAMERA_PASSWORD") ?? Prompt("ONVIF password: ", secret: true);

var rows = new List<string>();
var optionRows = new List<string>();
bool failed = false;
foreach (DiscoveredDevice device in devices)
{
    string host = device.DeviceService.Host;
    using IDisposable? scope = log.BeginScope(new Dictionary<string, object?> { ["Camera"] = host });
    // Cameras that offer HTTPS use self-signed certificates, so there is no chain to check. This
    // tool only reads from cameras on the local network; pinning a camera's certificate at
    // adoption belongs to the wizard.
#pragma warning disable CA5359 // see the comment above
    using var handler = new HttpClientHandler
    {
        Credentials = new NetworkCredential(user, password),
        ServerCertificateCustomValidationCallback = static (_, _, _, _) => true,
    };
#pragma warning restore CA5359
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    var client = new OnvifClient(http, device.DeviceService, TimeProvider.System, loggers.CreateLogger<OnvifClient>());
    string label = $"{device.Name} {device.Hardware}".Trim();

    try
    {
        Console.Error.WriteLine($"[{host}] logging in...");
        await client.SyncClockAsync(cancel.Token);
        client.SetCredentials(user, password);
        DeviceInformation info = await client.GetDeviceInformationAsync(cancel.Token);
        label = $"{info.Manufacturer} {info.Model}".Trim();
        Uri media = await client.GetMediaServiceAsync(cancel.Token);
        Uri? media2 = await client.GetMedia2ServiceAsync(cancel.Token);
        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, cancel.Token);
        ProbeLog.Profiles(log, label, profiles.Count);
        Console.Error.WriteLine($"[{host}] {label}: {profiles.Count} profile(s), about 20 s each");

        foreach (MediaProfile profile in profiles)
        {
            if (string.Equals(profile.Encoding, "JPEG", StringComparison.OrdinalIgnoreCase))
            {
                rows.Add($"| {label} | {profile.Name} | JPEG snapshot profile, not a video stream | | | | | |");
                continue;
            }

            Uri stream = await client.GetStreamUriAsync(media, profile.Token, cancel.Token);
            string shown = SecretRedactor.RedactAddress(stream);
            ProbeLog.Probing(log, profile.Name, shown);
            Console.Error.WriteLine($"[{host}]   probing {profile.Name}...");

            var withLogin = new UriBuilder(stream)
            {
                Host = host,
                UserName = Uri.EscapeDataString(user),
                Password = Uri.EscapeDataString(password),
            };
            try
            {
                StreamFacts facts = await StreamProbe.ProbeAsync(withLogin.Uri, cancel.Token);
                rows.Add(Row(label, profile, facts));

                IReadOnlyList<EncoderOptions> options = await client.GetEncoderOptionsAsync(media, media2, profile.Token, cancel.Token);
                Console.Error.WriteLine($"[{host}]   asking {profile.Name} for a keyframe (12 s)...");
                Task<string> capture = StreamProbe.CapturePacketFlagsAsync(withLogin.Uri, 12, cancel.Token);
                await Task.Delay(TimeSpan.FromSeconds(5), cancel.Token);
                bool accepted = await client.RequestKeyframeAsync(media, profile.Token, cancel.Token);
                string flags = await capture;
                KeyframeRequestOutcome outcome = accepted
                    ? FfprobeOutput.KeyframeRequestOutcome(flags, facts.GopFrames)
                    : KeyframeRequestOutcome.Refused;
                optionRows.AddRange(OptionRows(label, profile, options, outcome));
            }
            catch (Exception exception) when (exception is Win32Exception or OperationCanceledException && !cancel.IsCancellationRequested)
            {
                failed = true;
                string reason = exception is Win32Exception ? "ffprobe is not on the PATH" : "the stream did not answer in time";
                rows.Add($"| {label} | {profile.Name} | could not probe: {reason} | | | | | |");
            }
        }
    }
    catch (OnvifException exception)
    {
        failed = true;
        ProbeLog.CameraFailed(log, label.Length == 0 ? "(unknown camera)" : label, exception.Message);
        rows.Add($"| {(label.Length == 0 ? "(unknown camera)" : label)} | | failed; the reason is in the log line above | | | | | |");
    }
    catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
    {
        failed = true;
        rows.Add($"| {(label.Length == 0 ? "(unknown camera)" : label)} | | the camera did not answer in time | | | | | |");
    }
}

Console.WriteLine("| Camera | Stream | Video codec and profile | Resolution | Frame rate | GOP length | B-frames | Audio codec |");
Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
foreach (string row in rows)
{
    Console.WriteLine(row);
}

Console.WriteLine();
Console.WriteLine("| Camera | Stream | Codec offered | Resolutions | Frame rates | GOP range (frames) | Bitrate (kbit/s) | Keyframe on request |");
Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
foreach (string row in optionRows)
{
    Console.WriteLine(row);
}

return failed ? 1 : 0;

static string Row(string label, MediaProfile profile, StreamFacts facts)
{
    CultureInfo inv = CultureInfo.InvariantCulture;
    string codec = facts.VideoCodec is null ? "no video found" : $"{facts.VideoCodec} {facts.VideoProfile}".Trim();
    string size = facts.Width is { } w && facts.Height is { } h ? $"{w}x{h}" : string.Empty;
    string rate = facts.FrameRate is { } fps ? string.Create(inv, $"{fps:0.##} fps") : string.Empty;
    string gop = facts.GopFrames is { } frames
        ? string.Create(inv, $"{frames} frames") + (facts.GopSeconds is { } s ? string.Create(inv, $" ({s:0.##} s)") : string.Empty)
        : "fewer than two keyframes in 15 s";
    string b = facts.HasBFrames switch { true => "yes", false => "none", null => string.Empty };
    string audio = facts.AudioCodec is null ? "none" : string.Create(inv, $"{facts.AudioCodec} {facts.AudioSampleRate} Hz");
    return $"| {label} | {profile.Name} | {codec} | {size} | {rate} | {gop} | {b} | {audio} |";
}

static IEnumerable<string> OptionRows(string label, MediaProfile profile, IReadOnlyList<EncoderOptions> options, KeyframeRequestOutcome outcome)
{
    string keyframe = outcome switch
    {
        KeyframeRequestOutcome.Honored => "sent",
        KeyframeRequestOutcome.NotSeen => "accepted, none seen",
        KeyframeRequestOutcome.Refused => "refused",
        _ => "cannot tell (GOP too short)",
    };

    if (options.Count == 0)
    {
        yield return $"| {label} | {profile.Name} | camera gave no options | | | | | {keyframe} |";
        yield break;
    }

    foreach (EncoderOptions option in options)
    {
        string sizes = string.Join(", ", option.Resolutions.Select(size => $"{size.Width}x{size.Height}"));
        yield return $"| {label} | {profile.Name} | {option.Encoding} | {sizes} | {option.FrameRates} | {option.GovLength} | {option.BitrateKbps} | {keyframe} |";
    }
}

static string Prompt(string text, bool secret)
{
    Console.Error.Write(text);
    if (!secret || Console.IsInputRedirected)
    {
        return Console.ReadLine() ?? string.Empty;
    }

    var typed = new StringBuilder();
    while (true)
    {
        ConsoleKeyInfo key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.Error.WriteLine();
            return typed.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (typed.Length > 0)
            {
                typed.Length--;
            }
        }
        else if (!char.IsControl(key.KeyChar))
        {
            typed.Append(key.KeyChar);
        }
    }
}
