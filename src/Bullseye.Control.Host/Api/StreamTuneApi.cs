using System.Globalization;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;

namespace Bullseye.Control.Host.Api;

/// <summary>One range a camera offers, as the API shows it.</summary>
public sealed record RangeModel(double Min, double Max);

/// <summary>A picture size a camera offers.</summary>
public sealed record ResolutionModel(int Width, int Height);

/// <summary>
/// What one codec of a stream can be set to. A frame rate is one of <paramref name="FrameRates"/> when that list is
/// not empty, otherwise inside <paramref name="FrameRateRange"/> when there is one. <paramref name="RateControls"/>
/// holds <c>cbr</c> and <c>vbr</c> where the camera lets ONVIF choose.
/// </summary>
public sealed record CodecOptionsModel(
    string Encoding,
    IReadOnlyList<ResolutionModel> Resolutions,
    IReadOnlyList<double> FrameRates,
    RangeModel? FrameRateRange,
    RangeModel? GovLengthRange,
    RangeModel? BitrateRangeKbps,
    RangeModel? QualityRange,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<string> RateControls);

/// <summary>
/// What a stream's encoder is set to, and the body of <c>PUT .../encoder</c>: the members to change. A member
/// that is null or absent is left as it is. <paramref name="Encoding"/> is <c>H264</c> or <c>H265</c>;
/// <paramref name="RateControl"/> is <c>cbr</c> or <c>vbr</c>; <paramref name="GovLength"/> is in frames.
/// </summary>
public sealed record EncoderValuesModel(
    string? Encoding = null,
    int? Width = null,
    int? Height = null,
    double? FrameRate = null,
    int? GovLength = null,
    int? BitrateKbps = null,
    string? RateControl = null,
    double? Quality = null,
    string? Profile = null);

/// <summary>
/// A stream's encoder: <paramref name="Current"/> (null when it could not be read), what it can be set to, whether
/// it can be adjusted at all (<paramref name="Adjustable"/> false: nothing is offered, and <paramref name="Notes"/> says why),
/// and facts about what ONVIF carries and does not. <paramref name="VideoByHand"/> is the codec a user set on an adopted camera's
/// stream by hand, which the wanted codecs of the settings leave alone; null for none, and always for a camera being adopted.
/// </summary>
public sealed record StreamEncoderModel(string Role, EncoderValuesModel? Current, IReadOnlyList<CodecOptionsModel> Options, bool Adjustable, IReadOnlyList<string> Notes, bool Shared = false, string? VideoByHand = null);

/// <summary>One member the camera did not take as asked, and what it holds instead.</summary>
public sealed record EncoderDifferenceModel(string Field, string Wanted, string Actual);

/// <summary>
/// The answer to <c>PUT .../encoder</c>: what was asked (<paramref name="Applied"/>), what the camera holds after (<paramref name="ReadBack"/>;
/// null when the change went through and the camera could not be read back, with a <paramref name="Note"/> that says so),
/// the members it did not take as asked, and whether the stream restarts (the camera starts it over after a change of codec,
/// resolution, frame rate or keyframe interval; the media core connects to it again, and recording continues with a new segment at the next keyframe).
/// </summary>
public sealed record EncoderAppliedModel(EncoderValuesModel Applied, EncoderValuesModel? ReadBack, IReadOnlyList<EncoderDifferenceModel> Differences, bool RestartExpected, string? Note = null);

/// <summary>Lets one camera's encoder be set once in a while only, so a page that retries cannot hammer a camera.</summary>
public sealed class StreamTuneLimit(TimeProvider time)
{
    /// <summary>The shortest time between two sets of one camera's streams.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    private const int MaxKept = 1024;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);

    /// <summary>
    /// Marks <paramref name="key"/> as being set until the result is disposed, so that two sets of one stream never interleave their
    /// read, change and read-back. Null when one is in flight already.
    /// </summary>
    public IDisposable? Begin(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return _inFlight.Add(key) ? new Release(this, key) : null;
        }
    }

    private sealed class Release(StreamTuneLimit owner, string key) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._inFlight.Remove(key);
            }
        }
    }

    /// <summary>True when <paramref name="key"/> may be set now (and counts as set); otherwise how long to wait.</summary>
    public bool TryEnter(string key, out TimeSpan wait)
    {
        ArgumentNullException.ThrowIfNull(key);
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            if (_last.TryGetValue(key, out DateTimeOffset last) && now - last < MinInterval)
            {
                wait = MinInterval - (now - last);
                return false;
            }

            if (_last.Count >= MaxKept)
            {
                foreach (string stale in _last.Where(pair => now - pair.Value >= MinInterval).Select(pair => pair.Key).ToList())
                {
                    _last.Remove(stale);
                }
            }

            _last[key] = now;
            wait = TimeSpan.Zero;
            return true;
        }
    }
}

/// <summary>
/// A stream's video encoder over ONVIF (wizard step 6): what the camera offers, what it holds, and a
/// change that is applied and read back. For an adopted camera (<c>devices/{id}</c>) and for one still being
/// adopted (<c>adoptions/{id}</c>), whose login the adoption holds. The camera's own words never reach an answer or a log.
/// </summary>
public static class StreamTuneApi
{
    /// <summary>The largest body of a change.</summary>
    public const int MaxBodyBytes = 2 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/streams/{role}/encoder", ReadDeviceAsync)
        .WithName("GetDeviceStreamEncoder").WithTags("Devices")
        .RequireAccess(AccessAction.TuneStream)
        .Produces<StreamEncoderModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("devices/{id}/streams/{role}/encoder", ApplyDeviceAsync)
        .WithName("SetDeviceStreamEncoder").WithTags("Devices")
        .RequireAccess(AccessAction.TuneStream)
        .TakesJson<EncoderValuesModel>()
        .Produces<EncoderAppliedModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        api.MapDelete("devices/{id}/streams/{role}/encoder/by-hand", FollowWanted)
        .WithName("FollowWantedVideoCodecs").WithTags("Devices")
        .RequireAccess(AccessAction.TuneStream)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("adoptions/{id}/streams/{role}/encoder", ReadAdoptionAsync)
        .WithName("GetAdoptionStreamEncoder").WithTags("Adoption")
        .RequireAccess(AccessAction.TuneStream)
        .Produces<StreamEncoderModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("adoptions/{id}/streams/{role}/encoder", ApplyAdoptionAsync)
        .WithName("SetAdoptionStreamEncoder").WithTags("Adoption")
        .RequireAccess(AccessAction.TuneStream)
        .TakesJson<EncoderValuesModel>()
        .Produces<EncoderAppliedModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    /// <summary>Who a route acts on: the target to ask, or why there is none (a problem, or a camera that cannot be tuned).</summary>
    private readonly record struct Resolved(string Kind, string Id, string Role, TuneTarget? Target, string? NotAdjustable, IResult? Problem);

    private static Resolved ForDevice(string id, string role, CameraStore cameras)
    {
        if (role is not ("main" or "sub"))
        {
            return Gone("device", id, role, "The stream");
        }

        if (cameras.Find(id) is not { } camera)
        {
            return Gone("device", id, role, "The device");
        }

        string? token = role == "main" ? camera.MainProfile : camera.SubProfile;
        if (camera.DeviceService is not { } deviceService)
        {
            return new Resolved("device", id, role, null, "This camera was added by its stream addresses, so there is no ONVIF to adjust it with.", null);
        }

        if (string.IsNullOrEmpty(token))
        {
            // A camera with one stream has no sub stream.
            return Gone("device", id, role, "The stream");
        }

        try
        {
            CameraSecret secret = cameras.Secret(id);
            return new Resolved("device", id, role, new TuneTarget(deviceService, secret.UserName, secret.Password, token), null, null);
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            return new Resolved("device", id, role, null, null, LoginClosed());
        }
    }

    private static Resolved ForAdoption(string id, string role, AdoptionService adoptions)
    {
        if (role is not ("main" or "sub"))
        {
            return Gone("adoption", id, role, "The stream");
        }

        if (adoptions.Find(id) is not { } adoption)
        {
            return Gone("adoption", id, role, "The adoption");
        }

        if (adoption.Found?.DeviceService is not { } deviceService)
        {
            return new Resolved("adoption", id, role, null, "This camera was added by its stream addresses, so there is no ONVIF to adjust it with.", null);
        }

        try
        {
            string token = role == "main" ? adoption.Roles.Main : adoption.Roles.Sub;
            return new Resolved("adoption", id, role, new TuneTarget(deviceService, adoption.UserName, adoption.Password, token), null, null);
        }
        catch (InvalidOperationException)
        {
            // Forgotten meanwhile: confirmed, cancelled or expired.
            return Gone("adoption", id, role, "The adoption");
        }
    }

    private static Resolved Gone(string kind, string id, string role, string what) => new(kind, id, role, null, null, Problems.Missing(what));

    private static Task<IResult> ReadDeviceAsync(string id, string role, HttpContext context, CameraStore cameras, StreamTuning tuning) =>
        ReadAsync(ForDevice(id, role, cameras), tuning, role is "main" or "sub" ? cameras.VideoCodecByHand(id, role) : null, context.RequestAborted);

    private static Task<IResult> ReadAdoptionAsync(string id, string role, HttpContext context, AdoptionService adoptions, StreamTuning tuning) =>
        ReadAsync(ForAdoption(id, role, adoptions), tuning, byHand: null, context.RequestAborted);

    /// <summary>Lets go of the codec set by hand on a stream: the next refresh applies the wanted codecs to it again. The camera is not asked.</summary>
    private static IResult FollowWanted(string id, string role, HttpContext context, CameraStore cameras)
    {
        if (role is not ("main" or "sub"))
        {
            return Problems.Missing("The stream");
        }

        if (cameras.Find(id) is not { } camera || !cameras.ClearVideoCodecByHand(id, role))
        {
            return Problems.Missing("The device");
        }

        string user = context.SignedInUser()?.Name ?? "-";
        context.Record(AuditActions.DeviceChanged, $"{user} had the {role} stream of {camera.Name} follow the wanted video codecs again.", id);
        return Results.NoContent();
    }

    private static async Task<IResult> ReadAsync(Resolved resolved, StreamTuning tuning, string? byHand, CancellationToken cancellation)
    {
        if (resolved.Problem is not null)
        {
            return resolved.Problem;
        }

        if (resolved.Target is not { } target)
        {
            return Results.Ok(new StreamEncoderModel(resolved.Role, null, [], false, [resolved.NotAdjustable ?? string.Empty]));
        }

        try
        {
            TuneRead read = await tuning.ReadAsync(target, cancellation).ConfigureAwait(false);
            return Results.Ok(new StreamEncoderModel(resolved.Role, Values(read.Current), [.. read.Options.Codecs.Select(Codec)], true, Notes(read.Options), read.Shared, byHand));
        }
        catch (StreamTuneException error)
        {
            return Failed(error);
        }
    }

    private static async Task<IResult> ApplyDeviceAsync(string id, string role, HttpContext context, CameraStore cameras, StreamTuning tuning, StreamTuneLimit limit, MediaLink link, ILoggerFactory loggers)
    {
        Resolved resolved = ForDevice(id, role, cameras);
        // A change that makes the camera start its stream over raises the stream's restart counter, which the next push of the
        // configuration carries to the media core: it connects to that stream again, completing its segment, and records from the next keyframe.
        IResult result = await ApplyAsync(resolved, context, tuning, limit, loggers, tuned => tuned.RestartExpected ? cameras.BumpRestartGeneration(id, role) : null).ConfigureAwait(false);
        if (resolved.Target is not null)
        {
            link.Changed();
        }

        return result;
    }

    private static Task<IResult> ApplyAdoptionAsync(string id, string role, HttpContext context, AdoptionService adoptions, StreamTuning tuning, StreamTuneLimit limit, ILoggerFactory loggers) =>
        ApplyAsync(ForAdoption(id, role, adoptions), context, tuning, limit, loggers, afterApplied: null);

    private static async Task<IResult> ApplyAsync(Resolved resolved, HttpContext context, StreamTuning tuning, StreamTuneLimit limit, ILoggerFactory loggers, Func<TuneResult, ulong?>? afterApplied)
    {
        JsonBody.Read<EncoderValuesModel> body = await JsonBody.ReadAsync<EncoderValuesModel>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (resolved.Problem is not null)
        {
            return resolved.Problem;
        }

        if (resolved.Target is not { } target)
        {
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraSettingsRefused, "This camera cannot be adjusted", resolved.NotAdjustable);
        }

        (EncoderSettings? wanted, IResult? invalid) = Wanted(body.Value!);
        if (wanted is null)
        {
            return invalid!;
        }

        string key = $"{resolved.Kind}:{resolved.Id}:{resolved.Role}";
        using IDisposable? inFlight = limit.Begin(key);
        if (inFlight is null)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.StreamBusy, "This stream is being set", "Wait for the change in progress, then read the stream's settings again.");
        }

        if (!limit.TryEnter(key, out TimeSpan wait))
        {
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyChanges, "Wait a moment", "A camera's stream is set once every two seconds at most.");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string user = context.SignedInUser()?.Name ?? "-";
        string changes = Changes(wanted);
        try
        {
            TuneResult result = await tuning.ApplyAsync(target, wanted, context.RequestAborted).ConfigureAwait(false);
            ControlLog.StreamTuned(logger, resolved.Role, resolved.Kind, resolved.Id, user, changes, result.Differences.Count, result.RestartExpected);
            afterApplied?.Invoke(result);
            if (resolved.Kind == "device")
            {
                CameraStore? store = context.RequestServices.GetService<CameraStore>();
                // A codec chosen for this stream by hand wins over the wanted codecs of the settings from now on, once the camera took it.
                if (wanted.Encoding is { } codec
                    && !result.Differences.Any(difference => difference.Field == "encoding")
                    && (result.ReadBack?.Encoding is null || string.Equals(result.ReadBack.Encoding, codec, StringComparison.OrdinalIgnoreCase)))
                {
                    store?.KeepVideoCodecByHand(resolved.Id, resolved.Role, codec);
                }

                string cameraName = store?.Find(resolved.Id)?.Name ?? resolved.Id;
                context.Record(AuditActions.DeviceChanged, $"{user} changed the {resolved.Role} stream settings of {cameraName}.", resolved.Id);
            }

            return Results.Ok(new EncoderAppliedModel(
                Values(wanted),
                result.ReadBack is null ? null : Values(result.ReadBack),
                [.. result.Differences.Select(difference => new EncoderDifferenceModel(difference.Field, difference.Wanted, difference.Actual))],
                result.RestartExpected,
                result.ReadBack is null ? "The camera took the change, but its settings could not be read back to check them. Read them again." : null));
        }
        catch (StreamTuneException error)
        {
            ControlLog.StreamTuneRefused(logger, resolved.Role, resolved.Kind, resolved.Id, user, error.Failure);
            return Failed(error);
        }
    }

    private static IResult Failed(StreamTuneException error) => error.Failure switch
    {
        TuneFailure.Invalid => Problems.Invalid([.. error.Errors.Select(item => new FieldError(item.Field, item.Message))]),
        TuneFailure.LoginRefused => Problems.Of(
            StatusCodes.Status422UnprocessableEntity,
            Problems.CameraLoginRefused,
            "The camera refused the login",
            "Check the camera's user name and password; a camera may need a separate ONVIF user."),
        TuneFailure.Unreachable => Problems.Of(
            StatusCodes.Status422UnprocessableEntity,
            Problems.CameraUnreachable,
            "The camera does not answer",
            "Check that it is on and on the network, then try again."),
        _ => Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraSettingsRefused, "The camera did not take these settings", error.Message),
    };

    private static IResult LoginClosed() => Problems.Of(
        StatusCodes.Status422UnprocessableEntity,
        Problems.CameraLoginRefused,
        "The camera's login cannot be opened",
        "Give the camera's login again in its settings.");

    /// <summary>The body as a request, or the problem to answer with.</summary>
    private static (EncoderSettings? Wanted, IResult? Problem) Wanted(EncoderValuesModel body)
    {
        var errors = new List<FieldError>();
        RateControlMode? mode = null;
        if (body.RateControl is { } text)
        {
            if (string.Equals(text, "cbr", StringComparison.OrdinalIgnoreCase))
            {
                mode = RateControlMode.Cbr;
            }
            else if (string.Equals(text, "vbr", StringComparison.OrdinalIgnoreCase))
            {
                mode = RateControlMode.Vbr;
            }
            else
            {
                errors.Add(new FieldError("rateControl", "The rate control is cbr or vbr."));
            }
        }

        if (body.Encoding is { } encoding && encoding is not ("H264" or "H265"))
        {
            errors.Add(new FieldError("encoding", "The codec is H264 or H265."));
        }

        if (body.Profile is { Length: > 32 })
        {
            errors.Add(new FieldError("profile", "The profile is too long."));
        }

        var wanted = new EncoderSettings(body.Encoding, body.Width, body.Height, body.FrameRate, body.GovLength, body.BitrateKbps, mode, body.Quality, body.Profile);
        if (errors.Count == 0 && wanted == new EncoderSettings())
        {
            errors.Add(new FieldError("encoding", "A change names at least one setting."));
        }

        return errors.Count > 0 ? (null, Problems.Invalid([.. errors])) : (wanted, null);
    }

    private static EncoderValuesModel Values(EncoderSettings settings) => new(
        settings.Encoding,
        settings.Width,
        settings.Height,
        settings.FrameRate,
        settings.GovLength,
        settings.BitrateKbps,
        settings.RateControl is { } mode ? EncoderXml.Mode(mode) : null,
        settings.Quality,
        settings.Profile);

    private static CodecOptionsModel Codec(CodecCapability codec) => new(
        codec.Encoding,
        [.. codec.Resolutions.Select(size => new ResolutionModel(size.Width, size.Height))],
        codec.FrameRates,
        Range(codec.FrameRateRange),
        codec.GovLengthRange is { } gov ? new RangeModel(gov.Min, gov.Max) : null,
        codec.BitrateRangeKbps is { } bitrate ? new RangeModel(bitrate.Min, bitrate.Max) : null,
        Range(codec.QualityRange),
        codec.Profiles,
        [.. codec.RateControls.Select(EncoderXml.Mode)]);

    private static RangeModel? Range(DecimalRange? range) => range is { } value ? new RangeModel(value.Min, value.Max) : null;

    /// <summary>Facts about what ONVIF does and does not carry for this camera, in words of this box.</summary>
    private static string[] Notes(EncoderCapabilities options)
    {
        var notes = new List<string> { "B-frames are not offered by ONVIF." };
        if (options.Codecs.All(codec => codec.RateControls.Count == 0))
        {
            notes.Add("This camera does not let ONVIF choose between constant and variable bitrate.");
        }

        if (!options.Media2)
        {
            notes.Add("This camera lists its settings through the first ONVIF media service, which has no H.265.");
        }

        return [.. notes];
    }

    /// <summary>The members a change names, with their values, for the log: numbers and the two codec names only.</summary>
    private static string Changes(EncoderSettings wanted)
    {
        var text = new StringBuilder();
        void Add(string name, string? value)
        {
            if (value is not null)
            {
                text.Append(text.Length == 0 ? string.Empty : ", ").Append(name).Append('=').Append(value);
            }
        }

        Add("encoding", wanted.Encoding);
        Add("width", wanted.Width?.ToString(CultureInfo.InvariantCulture));
        Add("height", wanted.Height?.ToString(CultureInfo.InvariantCulture));
        Add("frameRate", wanted.FrameRate is { } rate ? EncoderWords.Number(rate) : null);
        Add("govLength", wanted.GovLength?.ToString(CultureInfo.InvariantCulture));
        Add("bitrateKbps", wanted.BitrateKbps?.ToString(CultureInfo.InvariantCulture));
        Add("rateControl", wanted.RateControl is { } mode ? EncoderXml.Mode(mode) : null);
        Add("quality", wanted.Quality is { } quality ? EncoderWords.Number(quality) : null);
        Add("profile", wanted.Profile is null ? null : "set");
        return text.ToString();
    }
}
