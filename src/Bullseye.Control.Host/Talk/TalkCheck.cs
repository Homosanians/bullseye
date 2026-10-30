using System.Net;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Talk;

/// <summary>How a camera takes the voice (web <c>TalkHow</c>).</summary>
public static class TalkHows
{
    /// <summary>The ONVIF Profile T audio backchannel, on an RTSP session of its own.</summary>
    public const string OnvifBackchannel = "onvif_backchannel";

    /// <summary>A maker's HTTP audio API, from a talk profile.</summary>
    public const string Vendor = "vendor";
}

/// <summary>
/// Whether and how a camera takes the voice (web <c>TalkFacts</c>), as the check at adoption found it. Supported: <paramref name="How"/>
/// (<see cref="TalkHows"/>), the API's name when it is a maker's (<paramref name="VendorApi"/>, else null), and the codec and sample rate
/// (Hz) the camera takes. Not supported: the other members are null.
/// </summary>
public sealed record TalkFacts(bool Supported, string? How = null, string? VendorApi = null, string? Codec = null, int? SampleRate = null)
{
    /// <summary>The camera has no backchannel and no talk profile says it has an audio output.</summary>
    public static TalkFacts NotSupported { get; } = new(false);

    /// <summary>
    /// For the backchannel, the stream whose address offered it (<c>main</c> or <c>sub</c>): the backchannel session dials that one (D14).
    /// Null otherwise, and in facts kept before Task 18, which read as <c>main</c>. Not shown to the web.
    /// </summary>
    public string? Stream { get; init; }

    /// <summary>
    /// The camera takes the voice on its ONVIF backchannel, in <paramref name="codec"/> at <paramref name="sampleRate"/> Hz, offered by the
    /// address of <paramref name="stream"/>.
    /// </summary>
    public static TalkFacts Backchannel(string codec, int sampleRate, string stream = "main") => new(true, TalkHows.OnvifBackchannel, null, codec, sampleRate) { Stream = stream };

    /// <summary>The camera takes the voice by its maker's API, as <paramref name="profile"/> says.</summary>
    public static TalkFacts Vendor(TalkProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new(true, TalkHows.Vendor, profile.Api, profile.Codec, profile.SampleRate);
    }

    /// <summary>The camera panel's words: "Talk: supported (ONVIF backchannel)", "Talk: supported (Dahua audio API)" or "Talk: not supported".</summary>
    public string Words(TalkProfiles profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        return !Supported ? "Talk: not supported"
            : How == TalkHows.OnvifBackchannel ? "Talk: supported (ONVIF backchannel)"
            : $"Talk: supported ({profiles.Named(VendorApi)?.Label ?? VendorApi})";
    }
}

/// <summary>Asks the media core whether a stream address offers an ONVIF backchannel (<see cref="IMediaCore.ProbeBackchannelAsync"/>).</summary>
public delegate Task<Wire.BackchannelProbeReply> BackchannelProber(Wire.BackchannelProbeRequest request, CancellationToken cancellation);

/// <summary>What the probe of one stream address said: <paramref name="Answered"/> false when nothing was learnt; <paramref name="Codec"/> null when the camera answered without a backchannel.</summary>
public sealed record BackchannelAnswer(bool Answered, string? Codec = null, int SampleRate = 0)
{
    /// <summary>Which stream's address was asked (<c>main</c> or <c>sub</c>).</summary>
    public string Stream { get; init; } = "main";

    public bool HasBackchannel => Answered && Codec is not null;
}

/// <summary>What a talk profile's output read said: <paramref name="Outputs"/> null when it could not be read, or the answer did not say.</summary>
public sealed record VendorRead(TalkProfile Profile, int? Outputs);

/// <summary>The camera to check: its ONVIF manufacturer, its device service (the web address a talk profile's read goes to), its login, and its stream addresses (main first).</summary>
public sealed record TalkTarget(string Manufacturer, Uri? DeviceService, string UserName, string Password, IReadOnlyList<Uri> StreamAddresses);

/// <summary>
/// The check at adoption (Phase 1e, talk): whether a camera can play the voice, and how. The order (spec): the ONVIF backchannel, where a
/// stream's description, asked for with the backchannel's <c>Require</c> header, has an audio track the camera takes (the media core's
/// probe: DESCRIBE only, its own session); else the first talk profile that matches the manufacturer and whose read says the camera has an
/// audio output; else not supported. The check is a read: nothing is played, nothing set up. What could not be checked (the media core
/// away, the camera not reached, a read that failed) is never taken for "not supported": the check then answers null and what was known stays.
/// </summary>
public sealed class TalkCheck(BackchannelProber probe, OnvifConnector connect, TalkProfiles profiles, TimeProvider time, ILoggerFactory loggers)
{
    /// <summary>The longest one talk profile's output read may take.</summary>
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The longest one stream's backchannel probe may take, the login's second DESCRIBE included. SettingCatalog has no talk or probe
    /// setting, and the stream handshake timeout (10 s) is a recording session's: a camera answers a DESCRIBE well within this, and a
    /// stream that hangs must not take the time the other stream and the talk profile's read need.
    /// </summary>
    public static readonly TimeSpan ProbeLimit = TimeSpan.FromSeconds(3);

    /// <summary>The longest the whole check may take: a probe of each of two streams, then one talk profile's read.</summary>
    public static TimeSpan Budget => (2 * ProbeLimit) + ReadLimit;

    private readonly ILogger _log = loggers.CreateLogger(ControlLog.AdoptionCategory);

    public TalkProfiles Profiles => profiles;

    /// <summary>
    /// The facts from what was found, in the order of the spec; null when what was found does not settle it (a probe that was not answered,
    /// or a read that failed, before anything was found).
    /// </summary>
    public static TalkFacts? Decide(IReadOnlyList<BackchannelAnswer> probes, IReadOnlyList<VendorRead> reads)
    {
        ArgumentNullException.ThrowIfNull(probes);
        ArgumentNullException.ThrowIfNull(reads);
        if (probes.FirstOrDefault(probe => probe.HasBackchannel) is { } backchannel)
        {
            return TalkFacts.Backchannel(backchannel.Codec!, backchannel.SampleRate, backchannel.Stream);
        }

        if (reads.FirstOrDefault(read => read.Outputs > 0) is { } vendor)
        {
            return TalkFacts.Vendor(vendor.Profile);
        }

        bool everythingAnswered = probes.Count > 0 && probes.All(probe => probe.Answered) && reads.All(read => read.Outputs is not null);
        return everythingAnswered ? TalkFacts.NotSupported : null;
    }

    /// <summary>
    /// Checks a camera, within <see cref="Budget"/>. Null when it could not be settled (see <see cref="Decide"/>), its own budget running
    /// out included. Never throws but for the caller's cancellation.
    /// </summary>
    public async Task<TalkFacts?> CheckAsync(string cameraId, TalkTarget target, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(target);
        using var budget = new CancellationTokenSource(Budget, time);
        using var within = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, cancellation);
        var probes = new List<BackchannelAnswer>();
        foreach ((Uri address, int index) in target.StreamAddresses.Select((address, index) => (address, index)).DistinctBy(pair => pair.address))
        {
            BackchannelAnswer answer = await ProbeAsync(address, target, within.Token, cancellation).ConfigureAwait(false) with { Stream = index == 0 ? "main" : "sub" };
            probes.Add(answer);
            if (answer.HasBackchannel)
            {
                break;
            }
        }

        var reads = new List<VendorRead>();
        if (!probes.Any(probe => probe.HasBackchannel) && target.DeviceService is { } deviceService)
        {
            foreach (TalkProfile profile in profiles.For(target.Manufacturer))
            {
                var read = new VendorRead(profile, await ReadOutputsAsync(profile, deviceService, target, within.Token, cancellation).ConfigureAwait(false));
                reads.Add(read);
                if (read.Outputs > 0)
                {
                    break;
                }
            }
        }

        TalkFacts? facts = Decide(probes, reads);
        if (_log.IsEnabled(LogLevel.Information))
        {
            int answered = probes.Count(probe => probe.Answered);
            string result = facts?.Words(profiles) ?? "not settled";
            ControlLog.TalkChecked(_log, cameraId, answered, probes.Count, reads.Count, result);
        }
        return facts;
    }

    /// <summary>One stream's probe, bounded by <see cref="ProbeLimit"/> and the check's budget (<paramref name="within"/>).</summary>
    private async Task<BackchannelAnswer> ProbeAsync(Uri address, TalkTarget target, CancellationToken within, CancellationToken cancellation)
    {
        using var limit = new CancellationTokenSource(ProbeLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, within);
        try
        {
            Wire.BackchannelProbeReply reply = await probe(
                new Wire.BackchannelProbeRequest { Address = address.ToString(), UserName = target.UserName, Password = target.Password },
                linked.Token).ConfigureAwait(false);
            return !reply.Answered ? new BackchannelAnswer(false)
                : reply.HasBackchannel && reply.Codec.Length > 0 ? new BackchannelAnswer(true, reply.Codec, reply.AudioSampleRate)
                : new BackchannelAnswer(true);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            // The media core is away, older (it has no probe), or refused the address: nothing is known of a backchannel.
            return new BackchannelAnswer(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // The stream did not answer within its limit, or the check's budget ran out: nothing is known of its backchannel.
            return new BackchannelAnswer(false);
        }
    }

    /// <summary>
    /// The number of audio outputs a talk profile's read says the camera has: a GET on the camera's own web address (the scheme, host and
    /// port of its device service), through the connector that judges its certificate and its address, with the login as HTTP digest only
    /// (never basic). Null when it could not be read. The answer is never logged.
    /// </summary>
    private async Task<int?> ReadOutputsAsync(TalkProfile profile, Uri deviceService, TalkTarget target, CancellationToken within, CancellationToken cancellation)
    {
        Uri address = new(new Uri(deviceService.GetLeftPart(UriPartial.Authority)), profile.OutputRead.Path);
        HttpMessageHandler handler = connect(deviceService);
        if (handler is SocketsHttpHandler sockets && target.UserName.Length > 0)
        {
            sockets.Credentials = new CredentialCache { { address, "Digest", new NetworkCredential(target.UserName, target.Password) } };
        }

        using HttpClient http = CameraNetwork.Client(handler);
        using var limit = new CancellationTokenSource(ReadLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, within);
        try
        {
            using HttpResponseMessage answer = await http.GetAsync(address, linked.Token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode)
            {
                // A camera of another maker, or a firmware without the call: this profile says nothing of it.
                return answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented or HttpStatusCode.BadRequest ? 0 : null;
            }

            string text = await answer.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            return profile.OutputCount(text) ?? 0;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            || (error is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            return null;
        }
    }
}
