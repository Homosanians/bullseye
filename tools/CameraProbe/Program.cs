using System.Text;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraProbe;
using Microsoft.Extensions.Logging;

// cameraprobe: finds ONVIF cameras, logs in, reads their stream links and encoder options,
// and watches each stream for about 25 s, and up to one keyframe interval more, with the
// project's own RTSP driver to report what it carries. It starts no other program.
//
// What is printed where:
//   standard output  Two Markdown tables. They name each camera by the vendor and model it
//                    reports. No host, no address, no user name, no password.
//   standard error   Progress lines and log lines. They name each camera by its index in
//                    this run, "camera 3", and by vendor and model once the camera has said
//                    them. No host, no address, no user name, no password: every line goes
//                    through HostScrubber, which also takes hosts out of the error messages
//                    of the libraries and of the cameras themselves. A stream address is
//                    logged at Debug only (--debug-camera), without its login and with the
//                    camera's name in place of the host.
//                    The index is a position in this run, not a name that lasts.
//   --show-hosts     Adds, once, before any camera is spoken to, one line per camera on
//                    standard error that ties the index to the host: "camera 3 = <host>".
//                    These are the only lines that ever hold a host.
//   the prompts      "ONVIF user" and "ONVIF password" on standard error. What is typed for
//                    the password is not shown. Neither is printed or logged afterwards, put
//                    into an address or a command line, or written to a file.
//
//   --help           The usage line on standard output, and nothing else.
//   a bad command    What is wrong with it and the usage line on standard error, exit code
//   line             2. A mistyped argument is named by its position and never repeated.
//
// usage: cameraprobe [--verbose] [--show-hosts] [--debug-camera <index|host>] [address ...]
//   address            a camera's IP or its ONVIF device service URL; skips discovery
//   --verbose          log at Information instead of Warning
//   --show-hosts       print which host each camera index stands for
//   --debug-camera c   log everything about one camera at Debug; c is its index or its host
// Credentials: typed at the prompt, or taken from BULLSEYE_CAMERA_USER and
// BULLSEYE_CAMERA_PASSWORD.

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

var seams = new ProbeSeams
{
    Discover = (loggers, cancellation) =>
        new WsDiscoveryClient(loggers.CreateLogger<WsDiscoveryClient>()).DiscoverAsync(TimeSpan.FromSeconds(5), cancellation),
    AskLogin = AskLogin,
    OpenCamera = (device, login, loggers) => new OnvifCameraSession(device, login, TimeProvider.System, loggers),
    WatchStreams = loggers => new RtspStreamWatcher(
        StreamWatchPlan.Default,
        TimeProvider.System,
        loggers.CreateLogger("Bullseye.Media.Ingest.Rtsp")),
};

return await new ProbeRun(ProbeOptions.Parse(args), seams, Console.Out, Console.Error).RunAsync(cancel.Token);

static ProbeLogin AskLogin()
{
    string user = Environment.GetEnvironmentVariable("BULLSEYE_CAMERA_USER") ?? Prompt("ONVIF user [admin]: ", secret: false);
    if (user.Length == 0)
    {
        user = "admin";
    }

    string password = Environment.GetEnvironmentVariable("BULLSEYE_CAMERA_PASSWORD") ?? Prompt("ONVIF password: ", secret: true);
    return new ProbeLogin(user, password);
}

// Writes only the fixed prompt. The password's keys are read without the console showing them.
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
