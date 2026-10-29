using System.Globalization;
using System.Net.Sockets;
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

    /// <summary>True when the profiles came from the second media service, which has no stream address call here.</summary>
    bool ProfilesFromSecondService => false;

    /// <summary>What was met finding the profiles, in the probe's fixed words.</summary>
    IReadOnlyList<string> ProfileNotes => [];

    /// <summary>The encoder configuration of each profile as the camera answers for it (the <c>encoders</c> mode).</summary>
    Task<IReadOnlyList<ProfileEncoderReport>> ReadEncodersAsync(CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<ProfileEncoderReport>>([]);

    /// <summary>The camera's audio, as encodings and counts (<c>--audio</c>).</summary>
    Task<AudioReading> ReadAudioAsync(CancellationToken cancellation) =>
        Task.FromResult(new AudioReading(null, [], [], null, [], ["this camera session cannot read audio"]));

    /// <summary>A Dahua camera's talk collection, read only (<c>--talk-read</c>).</summary>
    Task<TalkReading> ReadTalkAsync(CancellationToken cancellation) =>
        Task.FromResult(new TalkReading(null, [], "this camera session cannot read the talk path"));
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

    /// <summary>Opens a camera for <c>cameraprobe events</c>. Not needed for the stream probe; without it, the events command says it cannot run.</summary>
    public Func<DiscoveredDevice, ProbeLogin, ILoggerFactory, IEventsSession>? OpenEvents { get; init; }

    /// <summary>How long <c>cameraprobe events</c> listens to each camera. About half a minute, so that a person can walk past it.</summary>
    public TimeSpan EventsListenFor { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// One run of the probe. It owns every line the tool prints: the tables go to
/// <c>output</c>, progress and log lines to <c>error</c>.
/// <para>
/// A line is made of the tool's own fixed words and of pieces that came from outside.
/// Every outside piece (anything a camera supplied, anything a library said) goes through
/// <see cref="HostScrubber.Untrusted"/> before it is put into a line; for the libraries'
/// log lines <see cref="GuardedLoggerProvider"/> does that. The finished line then goes
/// through <see cref="HostScrubber.Scrub"/> in a <see cref="ScrubbingWriter"/>. For a
/// failure the tool prints fixed words and at most a code or a number; a camera's or a
/// library's own words are logged at Debug only, so only under <c>--debug-camera</c>.
/// </para>
/// The one exception to all of it is the index-to-host mapping, written as it is when
/// <c>--show-hosts</c> asks for it.
/// </summary>
public sealed class ProbeRun
{
    private const string Category = "Bullseye.Tools.CameraProbe";
    private const string UnknownCamera = "(unknown camera)";
    private const string Unnamed = "(unnamed)";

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

    /// <summary>
    /// What is printed for an error nobody expected: the names of its type and of the types
    /// inside it, which come from code. Never its message, which can hold anything.
    /// </summary>
    public static string Unexpected(object? error) => error switch
    {
        AggregateException several =>
            $"cameraprobe stopped on an unexpected {nameof(AggregateException)} ({string.Join(", ", several.InnerExceptions.Select(inner => inner.GetType().Name).Distinct(StringComparer.Ordinal))}).",
        Exception one => $"cameraprobe stopped on an unexpected {one.GetType().Name}.",
        _ => "cameraprobe stopped on an unexpected error.",
    };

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
        using var console = new RuleConsoleLoggerProvider(rules, error, _time);
        using var guarded = new GuardedLoggerProvider(console, scrubber, Category);
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(guarded));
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
#pragma warning disable CA1031 // The runtime would print an unhandled exception as it is, host and all. This names its type.
        catch (Exception unexpected)
#pragma warning restore CA1031
        {
            error.WriteLine(Unexpected(unexpected));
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
                scrubber.AddHost(camera.Device.DeviceService.Host, camera.Device.DeviceService.Port, camera.Name);
            }

            error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{roster.Cameras.Count} camera(s)."));

            // Neither part of the login is ever handed to anything that prints. Should a camera or a
            // library quote one back, it is masked in that piece of text and nowhere else. The login
            // is asked for before anything a camera said is printed, the list of cameras included:
            // what a camera calls itself may be the user name.
            ProbeLogin login = seams.AskLogin();
            scrubber.SetLogin(login.UserName, login.Password);

            ListCameras(roster);
            SetDebugCameras(roster);

            if (options.Events)
            {
                return await ProbeEventsAsync(roster, login, cancellation).ConfigureAwait(false);
            }

            bool failed = false;
            if (options.Audio || options.TalkRead)
            {
                output.WriteLine(options.Audio ? AudioProbe.Header : AudioProbe.TalkHeader);
                output.WriteLine(options.Audio ? AudioProbe.Rule : AudioProbe.TalkRule);
                foreach (RosterCamera camera in roster.Cameras)
                {
                    failed |= !await ProbeAudioAsync(camera, login, options.Audio, cancellation).ConfigureAwait(false);
                }

                return failed ? 1 : 0;
            }

            IStreamWatcher watcher = seams.WatchStreams(loggers);
            if (options.Encoders)
            {
                output.WriteLine(EncoderProbe.Header);
                output.WriteLine(EncoderProbe.Rule);
                foreach (RosterCamera camera in roster.Cameras)
                {
                    failed |= !await ProbeEncodersAsync(camera, login, cancellation).ConfigureAwait(false);
                }

                return failed ? 1 : 0;
            }

            foreach (RosterCamera camera in roster.Cameras)
            {
                failed |= !await ProbeCameraAsync(camera, login, watcher, cancellation).ConfigureAwait(false);
            }

            PrintTables();
            return failed ? 1 : 0;
        }

        /// <summary>A field a camera supplied, cleaned; see <see cref="HostScrubber.Untrusted"/>.</summary>
        private string Field(string? text) => scrubber.Untrusted(text, HostScrubber.FieldCap);

        /// <summary>A sentence of a camera or a library, cleaned, for a Debug line.</summary>
        private string Words(string? text) => scrubber.Untrusted(text, HostScrubber.DetailCap);

        /// <summary>The cameras named on the command line, or found on the network. Null when an address cannot be used.</summary>
        private async Task<List<DiscoveredDevice>?> FindCamerasAsync(CancellationToken cancellation)
        {
            if (options.Addresses.Count == 0)
            {
                error.WriteLine("Looking for ONVIF cameras on the local network (5 s)...");
                return [.. await seams.Discover(loggers, cancellation).ConfigureAwait(false)];
            }

            // A problem is named by the position of the address, never by its text: what was typed
            // may hold a host or a login.
            var devices = new List<DiscoveredDevice>();
            for (int i = 0; i < options.Addresses.Count; i++)
            {
                string address = options.Addresses[i];
                string text = address.Contains("://", StringComparison.Ordinal) ? address : $"http://{address}/onvif/device_service";
                if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? service) || service.Host.Length == 0)
                {
                    error.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The text given as address {i + 1} is not a camera's IP address or the URL of its ONVIF device service."));
                    return null;
                }

                if (service.UserInfo.Length > 0)
                {
                    error.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The text given as address {i + 1} holds a login. Give the address alone: the login is asked for, or taken from the environment, and a command line can be read by every user of this computer."));
                    return null;
                }

                if (SecretRedactor.HoldsPasswordParameter(text))
                {
                    error.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The text given as address {i + 1} holds a parameter named like a password or a token. Give the address without it: a command line can be read by every user of this computer."));
                    return null;
                }

                devices.Add(new DiscoveredDevice(service, null, null));
            }

            return devices;
        }

        private void ListCameras(CameraRoster roster)
        {
            foreach (RosterCamera camera in roster.Cameras)
            {
                // What a camera calls itself when it answers discovery is the camera's text.
                error.WriteLine($"  {camera.Name}  {Field(camera.Device.Name)} {Field(camera.Device.Hardware)}".TrimEnd());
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

        /// <summary>
        /// <c>--audio</c> or <c>--talk-read</c> for one camera: its rows, named by make, model and index. Every value in a row is an
        /// encoding, a count or a status code, and still goes through the field cleaner. False when the camera could not be read.
        /// </summary>
        private async Task<bool> ProbeAudioAsync(RosterCamera camera, ProbeLogin login, bool audio, CancellationToken cancellation)
        {
            using IDisposable? scope = _log.BeginScope(new Dictionary<string, object?>(StringComparer.Ordinal) { ["Camera"] = camera.ScopeValue });
            string label = $"{Field(camera.Device.Name)} {Field(camera.Device.Hardware)}".Trim();
            try
            {
                using ICameraSession session = seams.OpenCamera(camera.Device, login, loggers);
                error.WriteLine($"[{camera.Name}] logging in...");
                DeviceInformation info = await session.LogInAsync(cancellation).ConfigureAwait(false);
                label = $"{Field(info.Manufacturer)} {Field(info.Model)}".Trim();
                string name = string.Create(CultureInfo.InvariantCulture, $"{(label.Length == 0 ? UnknownCamera : label)} ({camera.Name})");
                if (audio)
                {
                    AudioReading reading = await session.ReadAudioAsync(cancellation).ConfigureAwait(false);
                    var clean = new AudioReading(
                        reading.Sources,
                        [.. reading.EncoderConfigurations.Select(Field)],
                        [.. reading.EncoderOptions.Select(Field)],
                        reading.Outputs,
                        [.. reading.Streams.Select(s => s with { Profile = Field(s.Profile), Encoding = s.Encoding is null ? null : Field(s.Encoding), FmtpMode = s.FmtpMode is null ? null : Field(s.FmtpMode) })],
                        reading.Notes);
                    foreach (string row in AudioProbe.Rows(name, clean))
                    {
                        output.WriteLine(row);
                    }

                    foreach (string note in reading.Notes)
                    {
                        error.WriteLine($"[{camera.Name}] {Field(note)}.");
                    }
                }
                else
                {
                    TalkReading reading = await session.ReadTalkAsync(cancellation).ConfigureAwait(false);
                    output.WriteLine(AudioProbe.TalkRow(name, reading with { Fields = [.. reading.Fields.Select(Field)], Note = reading.Note is null ? null : Field(reading.Note) }));
                }

                return true;
            }
            catch (OnvifException refused)
            {
                ProbeLog.CameraFailed(_log, label.Length == 0 ? UnknownCamera : label, InWords(refused));
                return false;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                error.WriteLine($"[{camera.Name}] the camera did not answer in time");
                return false;
            }
        }

        /// <summary>The <c>encoders</c> mode for one camera: its rows, named by make, model and index. False when it could not be read.</summary>
        private async Task<bool> ProbeEncodersAsync(RosterCamera camera, ProbeLogin login, CancellationToken cancellation)
        {
            using IDisposable? scope = _log.BeginScope(new Dictionary<string, object?>(StringComparer.Ordinal) { ["Camera"] = camera.ScopeValue });
            string label = $"{Field(camera.Device.Name)} {Field(camera.Device.Hardware)}".Trim();
            try
            {
                using ICameraSession session = seams.OpenCamera(camera.Device, login, loggers);
                error.WriteLine($"[{camera.Name}] logging in...");
                DeviceInformation info = await session.LogInAsync(cancellation).ConfigureAwait(false);
                label = $"{Field(info.Manufacturer)} {Field(info.Model)}".Trim();
                IReadOnlyList<ProfileEncoderReport> reports = await session.ReadEncodersAsync(cancellation).ConfigureAwait(false);
                if (reports.Count == 0)
                {
                    foreach (string note in session.ProfileNotes)
                    {
                        error.WriteLine($"[{camera.Name}] {label}: {note}.");
                    }

                    error.WriteLine($"[{camera.Name}] no profiles found.");
                    return false;
                }

                foreach (string row in EncoderProbe.Rows(string.Create(CultureInfo.InvariantCulture, $"{(label.Length == 0 ? UnknownCamera : label)} ({camera.Name})"), reports, Field))
                {
                    output.WriteLine(row);
                }

                return true;
            }
            catch (OnvifException refused)
            {
                ProbeLog.CameraFailed(_log, label.Length == 0 ? UnknownCamera : label, InWords(refused));
                return false;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                error.WriteLine($"[{camera.Name}] the camera did not answer in time");
                return false;
            }
        }


        /// <summary>
        /// <c>cameraprobe events</c>: for each camera, the manufacturer string, the topics it says it can send and the topics that came in
        /// while the probe listened, as Markdown tables of topic paths and item names. No value of an item, no host, no login.
        /// </summary>
        private async Task<int> ProbeEventsAsync(CameraRoster roster, ProbeLogin login, CancellationToken cancellation)
        {
            if (seams.OpenEvents is not { } open)
            {
                error.WriteLine("This build of the probe cannot read events.");
                return 1;
            }

            var cameras = new List<string>();
            var advertised = new List<string>();
            var seen = new List<string>();
            bool failed = false;
            foreach (RosterCamera camera in roster.Cameras)
            {
                using IDisposable? scope = _log.BeginScope(new Dictionary<string, object?>(StringComparer.Ordinal) { ["Camera"] = camera.ScopeValue });
                try
                {
                    using IEventsSession session = open(camera.Device, login, loggers);
                    error.WriteLine($"[{camera.Name}] logging in...");
                    DeviceInformation info = await session.LogInAsync(cancellation).ConfigureAwait(false);
                    error.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"[{camera.Name}] listening for {seams.EventsListenFor.TotalSeconds:0} s: if you can, make the camera see motion now (walk past it, cover the lens)"));
                    EventsReading reading = await session.ReadEventsAsync(seams.EventsListenFor, cancellation).ConfigureAwait(false);
                    string pull = !reading.HasEventsService ? "no events service" : reading.PullPointAccepted ? "PullPoint accepted" : "PullPoint refused";
                    cameras.Add($"| {camera.Name} | {Words(info.Manufacturer)} | {Field(info.Model)} | {pull} |");
                    foreach (AdvertisedTopic topic in reading.Advertised)
                    {
                        advertised.Add($"| {camera.Name} | {Words(topic.Path)} | {(topic.IsProperty ? "property" : "pulse")} | {Names(topic.SourceNames)} | {Names(topic.DataNames)} |");
                    }

                    HashSet<string> distinct = new(StringComparer.Ordinal);
                    foreach (CameraNotification note in reading.Seen)
                    {
                        string row = $"| {camera.Name} | {Words(note.Topic)} | {note.Operation} | {Names(note.Source.Select(item => item.Key))} | {Names(note.Data.Select(item => item.Key))} |";
                        if (distinct.Add(row))
                        {
                            seen.Add(row);
                        }
                    }
                }
                catch (OnvifException refused)
                {
                    failed = true;
                    ProbeLog.CameraFailed(_log, camera.Name, InWords(refused));
                    cameras.Add($"| {camera.Name} | | | failed; the reason is in the log line above |");
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    failed = true;
                    cameras.Add($"| {camera.Name} | | | the camera did not answer in time |");
                }
            }

            output.WriteLine("| Camera | Manufacturer | Model | Events |");
            output.WriteLine("| --- | --- | --- | --- |");
            cameras.ForEach(output.WriteLine);
            output.WriteLine();
            output.WriteLine("Topics the camera says it can send (names only):");
            output.WriteLine();
            output.WriteLine("| Camera | Topic | Kind | Source items | Data items |");
            output.WriteLine("| --- | --- | --- | --- | --- |");
            advertised.ForEach(output.WriteLine);
            output.WriteLine();
            output.WriteLine("Topics that came in while listening (names only, no values):");
            output.WriteLine();
            output.WriteLine("| Camera | Topic | Operation | Source items | Data items |");
            output.WriteLine("| --- | --- | --- | --- | --- |");
            seen.ForEach(output.WriteLine);
            return failed ? 1 : 0;
        }

        private string Names(IEnumerable<string> names) => string.Join(", ", names.Select(Field));

        /// <summary>Reads one camera and adds its rows. False when anything about it failed.</summary>
        private async Task<bool> ProbeCameraAsync(RosterCamera camera, ProbeLogin login, IStreamWatcher watcher, CancellationToken cancellation)
        {
            using IDisposable? scope = _log.BeginScope(new Dictionary<string, object?>(StringComparer.Ordinal) { ["Camera"] = camera.ScopeValue });
            string label = $"{Field(camera.Device.Name)} {Field(camera.Device.Hardware)}".Trim();
            string Shown() => label.Length == 0 ? UnknownCamera : label;

            try
            {
                using ICameraSession session = seams.OpenCamera(camera.Device, login, loggers);
                error.WriteLine($"[{camera.Name}] logging in...");
                DeviceInformation info = await session.LogInAsync(cancellation).ConfigureAwait(false);
                label = $"{Field(info.Manufacturer)} {Field(info.Model)}".Trim();

                IReadOnlyList<MediaProfile> profiles = await session.GetProfilesAsync(cancellation).ConfigureAwait(false);
                string shown = Shown();
                ProbeLog.Profiles(_log, shown, profiles.Count);
                if (profiles.Count == 0 || session.ProfilesFromSecondService)
                {
                    foreach (string note in session.ProfileNotes)
                    {
                        error.WriteLine($"[{camera.Name}] {shown}: {note}.");
                    }

                    _rows.Add(profiles.Count == 0
                        ? $"| {shown} | | no profiles found; the lines above say why | | | | | |"
                        : $"| {shown} | | profiles found only in the second media service, whose streams this tool cannot open; try the encoders mode | | | | | |");
                    return false;
                }

                error.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{camera.Name}] {shown}: {profiles.Count} profile(s), about 25 s each and up to one keyframe interval more"));

                bool allRead = true;
                bool loginRejected = false;
                for (int i = 0; i < profiles.Count; i++)
                {
                    MediaProfile profile = profiles[i];
                    string name = Field(profile.Name) is { Length: > 0 } given ? given : Unnamed;
                    if (string.Equals(profile.Encoding, "JPEG", StringComparison.OrdinalIgnoreCase))
                    {
                        _rows.Add($"| {shown} | {name} | JPEG snapshot profile, not a video stream | | | | | |");
                        continue;
                    }

                    if (loginRejected)
                    {
                        // A second wrong login could lock the account.
                        _rows.Add($"| {shown} | {name} | not opened: the camera rejected the login for another stream | | | | | |");
                        continue;
                    }

                    StreamRole role = i == 0 ? StreamRole.Main : StreamRole.Sub;
                    RtspEndReason? failure = await ProbeStreamAsync(camera, session, profile, name, role, shown, login, watcher, cancellation).ConfigureAwait(false);
                    allRead &= failure is null;
                    loginRejected = failure == RtspEndReason.AuthenticationFailed;
                }

                return allRead;
            }
            catch (OnvifException refused)
            {
                string shown = Shown();
                ProbeLog.CameraFailed(_log, shown, InWords(refused));
                OwnWords(
                    shown,
                    "the failure",
                    refused.Failure == OnvifFailure.Fault ? $"code {refused.FaultCode}, text {refused.FaultText}" : refused.Message);
                _rows.Add($"| {shown} | | failed; the reason is in the log line above | | | | | |");
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                _rows.Add($"| {Shown()} | | the camera did not answer in time | | | | | |");
            }
#pragma warning disable CA1031 // One camera's surprise must not end the run, nor reach the runtime, which would print it with its host.
            catch (Exception unexpected) when (unexpected is not OperationCanceledException)
#pragma warning restore CA1031
            {
                string shown = Shown();
                ProbeLog.CameraFailed(_log, shown, $"the probe of this camera stopped on an unexpected {unexpected.GetType().Name}");
                OwnWords(shown, "the error", unexpected.Message);
                _rows.Add($"| {shown} | | failed; the reason is in the log line above | | | | | |");
            }

            return false;
        }

        /// <summary>Watches one stream and adds its rows. Returns why the stream failed, or null when it was read.</summary>
        private async Task<RtspEndReason?> ProbeStreamAsync(
            RosterCamera camera,
            ICameraSession session,
            MediaProfile profile,
            string name,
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

            // The path and the query are the camera's text, and a camera can put a host there too.
            string redacted = Words(SecretRedactor.RedactAddress(address));
            ProbeLog.Watching(_log, name, redacted);
            error.WriteLine($"[{camera.Name}] {label}: watching {name}, and asking it for a keyframe on the way...");

            bool accepted = false;
            StreamWatch watch = await watcher.WatchAsync(
                new StreamTarget(camera.ScopeValue, role, address, login),
                async stop => accepted = await session.RequestKeyframeAsync(profile.Token, stop).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);

            if (watch.Failure is { } failure)
            {
                ProbeLog.StreamFailed(_log, label, name, InWords(failure));
                OwnWords($"{label}, {name}", "the failure", watch.FailureDetail);
                _rows.Add($"| {label} | {name} | could not probe: {InWords(failure)} | | | | | |");
                return failure;
            }

            _rows.Add(Row(label, name, StreamFactsReader.Read(watch)));

            IReadOnlyList<EncoderOptions> encoder = await session.GetEncoderOptionsAsync(profile.Token, cancellation).ConfigureAwait(false);
            KeyframeRequestOutcome outcome = accepted
                ? KeyframeMath.RequestOutcome(
                    [.. watch.Before.Select(frame => frame.IsKeyframe)],
                    [.. watch.After.Select(frame => frame.IsKeyframe)])
                : KeyframeRequestOutcome.Refused;
            _optionRows.AddRange(OptionRows(label, name, encoder, outcome));
            return null;
        }

        /// <summary>Logs what a camera or a library said in its own words: at Debug, cleaned, and only when there is something.</summary>
        private void OwnWords(string label, string what, string? text)
        {
            if (_log.IsEnabled(LogLevel.Debug) && Words(text) is { Length: > 0 } words)
            {
                ProbeLog.OwnWords(_log, label, what, words);
            }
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

        /// <summary>
        /// A failed ONVIF request in fixed words. Of what the camera sent, only a status number
        /// is used, and a fault code when it is one of <see cref="FaultCodes"/>, printed by the
        /// probe's own name for it; of what the platform reported, only the name of the kind of error.
        /// </summary>
        private static string InWords(OnvifException failure) => failure.Failure switch
        {
            OnvifFailure.Unreachable => Unreachable(failure) is { } kind
                ? $"the camera could not be reached ({kind})"
                : "the camera could not be reached",
            OnvifFailure.Fault => FaultCodes.NameToPrint(failure.FaultCode) is { } name
                ? $"the camera refused the request (fault {name})"
                : "the camera refused the request (its fault code is not shown)",
            OnvifFailure.LoginRejected => "the camera rejected the login (HTTP 401); it may need a separate ONVIF user or digest authentication",
            OnvifFailure.HttpStatus => string.Create(CultureInfo.InvariantCulture, $"the camera answered HTTP {failure.HttpStatus}"),
            OnvifFailure.UnreadableReply => "the camera's reply could not be read",
            _ => "the camera's reply could not be used",
        };

        /// <summary>The platform's name for why a camera could not be reached, when it gave one.</summary>
        private static string? Unreachable(OnvifException failure)
        {
            for (Exception? inner = failure.InnerException; inner is not null; inner = inner.InnerException)
            {
                switch (inner)
                {
                    case HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } http:
                        return http.HttpRequestError.ToString();
                    case SocketException socket:
                        return socket.SocketErrorCode.ToString();
                }
            }

            return null;
        }

        /// <summary>A failed stream in fixed words for the table and the log; the driver's own words go to Debug.</summary>
        private static string InWords(RtspEndReason reason) => reason switch
        {
            RtspEndReason.AuthenticationFailed => "the camera rejected the login for the stream",
            RtspEndReason.Timeout => "the stream did not answer in time",
            RtspEndReason.Refused => "the camera could not be reached or refused the stream",
            RtspEndReason.ClosedByCamera => "the camera closed the stream",
            RtspEndReason.Unusable => "the built-in driver cannot read this stream",
            _ => "the stream failed",
        };

        private string Row(string label, string name, StreamFacts facts)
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
                : string.Create(inv, $"{Field(facts.AudioCodec)} {facts.AudioSampleRate} Hz");
            return $"| {label} | {name} | {codec} | {size} | {rate} | {gop} | {b} | {audio} |";
        }

        private IEnumerable<string> OptionRows(string label, string name, IReadOnlyList<EncoderOptions> encoder, KeyframeRequestOutcome outcome)
        {
            string keyframe = outcome switch
            {
                KeyframeRequestOutcome.Honored => "sent",
                KeyframeRequestOutcome.NotSeen => "accepted, none seen",
                KeyframeRequestOutcome.Refused => "refused",
                KeyframeRequestOutcome.GopUnknown => "cannot tell (fewer than two keyframes before the request)",
                _ => "cannot tell (GOP too short)",
            };

            if (encoder.Count == 0)
            {
                yield return $"| {label} | {name} | camera gave no options | | | | | {keyframe} |";
                yield break;
            }

            foreach (EncoderOptions option in encoder)
            {
                string sizes = string.Join(", ", option.Resolutions.Select(size => string.Create(CultureInfo.InvariantCulture, $"{size.Width}x{size.Height}")));
                yield return $"| {label} | {name} | {Field(option.Encoding)} | {sizes} | {Field(option.FrameRates)} | {Field(option.GovLength)} | {Field(option.BitrateKbps)} | {keyframe} |";
            }
        }
    }
}
