using System.Globalization;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// One camera, logged in to. This is what the probe needs of the ONVIF client, so that the
/// whole run can be tested against a camera that is not there.
/// </summary>
public interface ICameraSession : IDisposable
{
    /// <summary>Reads the camera's clock, logs in and reads who the camera says it is.</summary>
    Task<DeviceInformation> LogInAsync(CancellationToken cancellation);

    Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation);

    Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation);

    Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation);

    /// <summary>Asks the camera for a keyframe now. False when the camera refuses.</summary>
    Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation);
}

/// <summary>Everything the probe does to the world outside its process, apart from printing.</summary>
public sealed class ProbeSeams
{
    /// <summary>Looks for cameras on the local network. Only called when no address was given.</summary>
    public required Func<ILoggerFactory, CancellationToken, Task<IReadOnlyList<DiscoveredDevice>>> Discover { get; init; }

    /// <summary>Gets the login: from the environment or by asking. Called once, after the cameras are listed.</summary>
    public required Func<ProbeLogin> AskLogin { get; init; }

    public required Func<DiscoveredDevice, ProbeLogin, ILoggerFactory, ICameraSession> OpenCamera { get; init; }

    public required Func<ILoggerFactory, IStreamWatcher> WatchStreams { get; init; }
}

/// <summary>
/// One run of the probe. It owns every line the tool prints: the tables go to
/// <c>output</c>, progress and log lines to <c>error</c>, and both pass through a
/// <see cref="HostScrubber"/> that knows the hosts of this run. The one exception is the
/// index-to-host mapping, written as it is when <c>--show-hosts</c> asks for it.
/// </summary>
public sealed class ProbeRun
{
    private const string Category = "Bullseye.Tools.CameraProbe";
    private const string UnknownCamera = "(unknown camera)";

    private readonly ProbeOptions _options;
    private readonly ProbeSeams _seams;
    private readonly TextWriter _rawOutput;
    private readonly TextWriter _rawError;
    private readonly TimeProvider _time;

    public ProbeRun(ProbeOptions options, ProbeSeams seams, TextWriter output, TextWriter error, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(seams);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        _options = options;
        _seams = seams;
        _rawOutput = output;
        _rawError = error;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Returns the exit code: 0 when every camera was read, 1 when something failed, 2 for a command line that cannot be used.</summary>
    public async Task<int> RunAsync(CancellationToken cancellation)
    {
        if (_options.Problem is not null)
        {
            _rawError.WriteLine(_options.Problem);
            _rawError.WriteLine(ProbeOptions.Usage);
            return 2;
        }

        if (_options.Help)
        {
            _rawOutput.WriteLine(ProbeOptions.Usage);
            return 0;
        }

        var scrubber = new HostScrubber();
        using var output = new ScrubbingWriter(_rawOutput, scrubber);
        using var error = new ScrubbingWriter(_rawError, scrubber);
        LogLevel level = _options.Verbose ? LogLevel.Information : LogLevel.Warning;
        var rules = new LogRuleSource(new LogRuleSet(level));
        using var provider = new RuleConsoleLoggerProvider(rules, error, _time);
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
        var pass = new Pass(_options, _seams, scrubber, output, error, _rawError, rules, level, loggers);

        try
        {
            return await pass.RunAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            error.WriteLine("Stopped.");
            return 1;
        }
#pragma warning disable CA1031 // The runtime would print an unhandled exception as it is, host and all. This prints it scrubbed.
        catch (Exception unexpected)
#pragma warning restore CA1031
        {
            error.WriteLine($"cameraprobe stopped on an unexpected {unexpected.GetType().Name}: {unexpected.Message}");
            return 1;
        }
    }

    /// <summary>The state of one run, so that its steps do not pass a dozen arguments around.</summary>
    private sealed class Pass(
        ProbeOptions options,
        ProbeSeams seams,
        HostScrubber scrubber,
        TextWriter output,
        TextWriter error,
        TextWriter rawError,
        LogRuleSource rules,
        LogLevel level,
        ILoggerFactory loggers)
    {
        private readonly ILogger _log = loggers.CreateLogger(Category);
        private readonly List<string> _rows = [];
        private readonly List<string> _optionRows = [];

        public async Task<int> RunAsync(CancellationToken cancellation)
        {
            List<DiscoveredDevice>? devices = await FindCamerasAsync(cancellation).ConfigureAwait(false);
            if (devices is null)
            {
                return 2;
            }

            if (devices.Count == 0)
            {
                error.WriteLine("No cameras answered. Discovery does not cross routers; pass the camera's IP instead.");
                return 1;
            }

            var roster = new CameraRoster(devices);
            foreach (RosterCamera camera in roster.Cameras)
            {
                scrubber.AddHost(camera.Device.DeviceService.Host, camera.Name);
            }

            ListCameras(roster);
            SetDebugCameras(roster);

            ProbeLogin login = seams.AskLogin();

            // Neither is ever handed to anything that prints. Should a camera or a library quote
            // one back in an error, it is masked like a host is.
            scrubber.AddSecret(login.Password);
            scrubber.AddSecret(login.UserName);

            IStreamWatcher watcher = seams.WatchStreams(loggers);
            bool failed = false;
            foreach (RosterCamera camera in roster.Cameras)
            {
                failed |= !await ProbeCameraAsync(camera, login, watcher, cancellation).ConfigureAwait(false);
            }

            PrintTables();
            return failed ? 1 : 0;
        }

        /// <summary>The cameras named on the command line, or found on the network. Null when an address cannot be read.</summary>
        private async Task<List<DiscoveredDevice>?> FindCamerasAsync(CancellationToken cancellation)
        {
            if (options.Addresses.Count == 0)
            {
                error.WriteLine("Looking for ONVIF cameras on the local network (5 s)...");
                return [.. await seams.Discover(loggers, cancellation).ConfigureAwait(false)];
            }

            var devices = new List<DiscoveredDevice>();
            for (int i = 0; i < options.Addresses.Count; i++)
            {
                string address = options.Addresses[i];
                string text = address.Contains("://", StringComparison.Ordinal) ? address : $"http://{address}/onvif/device_service";
                if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? service) || service.Host.Length == 0)
                {
                    // By position, not by value: what was typed may be an address after all.
                    error.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The text given as address {i + 1} is not a camera's IP address or the URL of its ONVIF device service."));
                    return null;
                }

                devices.Add(new DiscoveredDevice(service, null, null));
            }

            return devices;
        }

        private void ListCameras(CameraRoster roster)
        {
            error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{roster.Cameras.Count} camera(s):"));
            foreach (RosterCamera camera in roster.Cameras)
            {
                error.WriteLine($"  {camera.Name}  {camera.Device.Name} {camera.Device.Hardware}".TrimEnd());
            }

            if (!options.ShowHosts)
            {
                return;
            }

            // The only lines that hold a host, and the only ones that go around the scrubber.
            error.WriteLine("Hosts, shown because --show-hosts was given; keep these lines to yourself:");
            foreach (string line in roster.MappingLines())
            {
                rawError.WriteLine($"  {line}");
            }
        }

        private void SetDebugCameras(CameraRoster roster)
        {
            var debug = new List<LogRule>();
            for (int i = 0; i < options.DebugCameras.Count; i++)
            {
                if (roster.Resolve(options.DebugCameras[i]) is { } camera)
                {
                    debug.Add(new LogRule(LogLevel.Debug, AttributeName: "Camera", AttributeValue: camera.ScopeValue));
                }
                else
                {
                    error.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"--debug-camera value {i + 1} names no camera of this run; give an index from the list above, or a host."));
                }
            }

            rules.Current = new LogRuleSet(level, debug);
        }

        /// <summary>Reads one camera and adds its rows. False when anything about it failed.</summary>
        private async Task<bool> ProbeCameraAsync(RosterCamera camera, ProbeLogin login, IStreamWatcher watcher, CancellationToken cancellation)
        {
            using IDisposable? scope = _log.BeginScope(new Dictionary<string, object?>(StringComparer.Ordinal) { ["Camera"] = camera.ScopeValue });
            string label = $"{camera.Device.Name} {camera.Device.Hardware}".Trim();
            string Shown() => label.Length == 0 ? UnknownCamera : label;

            try
            {
                using ICameraSession session = seams.OpenCamera(camera.Device, login, loggers);
                error.WriteLine($"[{camera.Name}] logging in...");
                DeviceInformation info = await session.LogInAsync(cancellation).ConfigureAwait(false);
                label = $"{info.Manufacturer} {info.Model}".Trim();

                IReadOnlyList<MediaProfile> profiles = await session.GetProfilesAsync(cancellation).ConfigureAwait(false);
                string shown = Shown();
                ProbeLog.Profiles(_log, shown, profiles.Count);
                error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{camera.Name}] {shown}: {profiles.Count} profile(s), about 25 s each and up to one keyframe interval more"));

                bool allRead = true;
                bool loginRejected = false;
                for (int i = 0; i < profiles.Count; i++)
                {
                    MediaProfile profile = profiles[i];
                    if (string.Equals(profile.Encoding, "JPEG", StringComparison.OrdinalIgnoreCase))
                    {
                        _rows.Add($"| {Shown()} | {profile.Name} | JPEG snapshot profile, not a video stream | | | | | |");
                        continue;
                    }

                    if (loginRejected)
                    {
                        // A second wrong login could lock the account.
                        _rows.Add($"| {Shown()} | {profile.Name} | not opened: the camera rejected the login for another stream | | | | | |");
                        continue;
                    }

                    StreamRole role = i == 0 ? StreamRole.Main : StreamRole.Sub;
                    RtspEndReason? failure = await ProbeStreamAsync(camera, session, profile, role, Shown(), login, watcher, cancellation).ConfigureAwait(false);
                    allRead &= failure is null;
                    loginRejected = failure == RtspEndReason.AuthenticationFailed;
                }

                return allRead;
            }
            catch (OnvifException refused)
            {
                ProbeLog.CameraFailed(_log, Shown(), refused.Message);
                _rows.Add($"| {Shown()} | | failed; the reason is in the log line above | | | | | |");
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                _rows.Add($"| {Shown()} | | the camera did not answer in time | | | | | |");
            }
#pragma warning disable CA1031 // One camera's surprise must not end the run, nor reach the runtime, which would print it with its host.
            catch (Exception unexpected) when (unexpected is not OperationCanceledException)
#pragma warning restore CA1031
            {
                ProbeLog.CameraCrashed(_log, Shown(), unexpected.GetType().Name, unexpected.Message);
                _rows.Add($"| {Shown()} | | failed; the reason is in the log line above | | | | | |");
            }

            return false;
        }

        /// <summary>Watches one stream and adds its rows. Returns why the stream failed, or null when it was read.</summary>
        private async Task<RtspEndReason?> ProbeStreamAsync(
            RosterCamera camera,
            ICameraSession session,
            MediaProfile profile,
            StreamRole role,
            string label,
            ProbeLogin login,
            IStreamWatcher watcher,
            CancellationToken cancellation)
        {
            Uri reported = await session.GetStreamUriAsync(profile.Token, cancellation).ConfigureAwait(false);

            // Cameras behind NAT, or badly configured ones, name a host that cannot be reached: the
            // camera's own host is used, and the one it named is never printed. A login inside the
            // address is dropped; the login goes to the driver beside the address.
            scrubber.AddHost(reported.Host, camera.Name);
            Uri address = new UriBuilder(reported)
            {
                Host = camera.Device.DeviceService.Host,
                UserName = string.Empty,
                Password = string.Empty,
            }.Uri;

            string redacted = SecretRedactor.RedactAddress(address);
            ProbeLog.Watching(_log, profile.Name, redacted);
            error.WriteLine($"[{camera.Name}] {label}: watching {profile.Name}, and asking it for a keyframe on the way...");

            bool accepted = false;
            StreamWatch watch = await watcher.WatchAsync(
                new StreamTarget(camera.ScopeValue, role, address, login),
                async stop => accepted = await session.RequestKeyframeAsync(profile.Token, stop).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);

            if (watch.Failure is { } failure)
            {
                ProbeLog.StreamFailed(_log, label, profile.Name, failure.ToString(), watch.FailureDetail);
                _rows.Add($"| {label} | {profile.Name} | could not probe: {WhyInWords(failure)} | | | | | |");
                return failure;
            }

            _rows.Add(Row(label, profile, StreamFactsReader.Read(watch)));

            IReadOnlyList<EncoderOptions> encoder = await session.GetEncoderOptionsAsync(profile.Token, cancellation).ConfigureAwait(false);
            KeyframeRequestOutcome outcome = accepted
                ? KeyframeMath.RequestOutcome(
                    [.. watch.Before.Select(frame => frame.IsKeyframe)],
                    [.. watch.After.Select(frame => frame.IsKeyframe)])
                : KeyframeRequestOutcome.Refused;
            _optionRows.AddRange(OptionRows(label, profile, encoder, outcome));
            return null;
        }

        private void PrintTables()
        {
            output.WriteLine("| Camera | Stream | Video codec and profile | Resolution | Frame rate | GOP length | B-frames | Audio codec |");
            output.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (string row in _rows)
            {
                output.WriteLine(row);
            }

            output.WriteLine();
            output.WriteLine("| Camera | Stream | Codec offered | Resolutions | Frame rates | GOP range (frames) | Bitrate (kbit/s) | Keyframe on request |");
            output.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (string row in _optionRows)
            {
                output.WriteLine(row);
            }
        }

        /// <summary>A failure in fixed words for the table; the driver's own words go to the log.</summary>
        private static string WhyInWords(RtspEndReason reason) => reason switch
        {
            RtspEndReason.AuthenticationFailed => "the camera rejected the login for the stream",
            RtspEndReason.Timeout => "the stream did not answer in time",
            RtspEndReason.Refused => "the camera could not be reached or refused the stream",
            RtspEndReason.ClosedByCamera => "the camera closed the stream",
            RtspEndReason.Unusable => "the built-in driver cannot read this stream",
            _ => "the stream failed",
        };

        private static string Row(string label, MediaProfile profile, StreamFacts facts)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            string codec = facts.VideoCodec is null ? "no video found" : $"{facts.VideoCodec} {facts.VideoProfile}".Trim();
            string size = facts.Width is { } w && facts.Height is { } h ? string.Create(inv, $"{w}x{h}") : "not read";
            string rate = facts.FrameRate is { } fps ? string.Create(inv, $"{fps:0.##} fps") : "not measured";
            string gop = facts.GopFrames is { } frames
                ? string.Create(inv, $"{frames} frames") + (facts.GopSeconds is { } s ? string.Create(inv, $" ({s:0.##} s)") : string.Empty)
                : "fewer than two keyframes seen";
            string b = facts.HasBFrames switch { true => "yes", false => "none", null => "not measured" };
            string audio = facts.AudioCodec is null
                ? "none the driver reads"
                : string.Create(inv, $"{facts.AudioCodec} {facts.AudioSampleRate} Hz");
            return $"| {label} | {profile.Name} | {codec} | {size} | {rate} | {gop} | {b} | {audio} |";
        }

        private static IEnumerable<string> OptionRows(string label, MediaProfile profile, IReadOnlyList<EncoderOptions> encoder, KeyframeRequestOutcome outcome)
        {
            string keyframe = outcome switch
            {
                KeyframeRequestOutcome.Honored => "sent",
                KeyframeRequestOutcome.NotSeen => "accepted, none seen",
                KeyframeRequestOutcome.Refused => "refused",
                _ => "cannot tell (GOP too short)",
            };

            if (encoder.Count == 0)
            {
                yield return $"| {label} | {profile.Name} | camera gave no options | | | | | {keyframe} |";
                yield break;
            }

            foreach (EncoderOptions option in encoder)
            {
                string sizes = string.Join(", ", option.Resolutions.Select(size => string.Create(CultureInfo.InvariantCulture, $"{size.Width}x{size.Height}")));
                yield return $"| {label} | {profile.Name} | {option.Encoding} | {sizes} | {option.FrameRates} | {option.GovLength} | {option.BitrateKbps} | {keyframe} |";
            }
        }
    }
}
