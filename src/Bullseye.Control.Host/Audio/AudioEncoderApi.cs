using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Audio;

/// <summary>
/// One stream's audio as the API shows it (web <c>StreamAudio</c>). <paramref name="Codec"/>, <paramref name="SampleRate"/> (Hz) and
/// <paramref name="Channels"/> are what the stream carries as the media core receives it (<c>PCMA</c>, <c>AAC</c>, … or
/// <c>unsupported:&lt;x&gt;</c>); null while the stream is not received. <paramref name="Recordable"/> is false for an encoding the box cannot read.
/// </summary>
public sealed record StreamAudioModel(string Role, string State, string? Codec, int? SampleRate, int? Channels, bool Recordable);

/// <summary>
/// What a camera's streams carry as audio (web <c>CameraAudio</c>). <paramref name="HasInput"/> false: the camera has no audio input, and no
/// speaker button is shown. <paramref name="ReadAt"/> is when the camera was last asked over ONVIF; null when it never was.
/// <paramref name="TranscodeTarget"/> is the MSE codec string of what the box transcodes a camera's G.711 or G.726 to for a browser that cannot
/// play it: <c>opus</c> (Phase 1e, Task 8). <paramref name="Talk"/> is null until the camera's talk has been checked.
/// </summary>
public sealed record CameraAudioModel(string DeviceId, bool HasInput, IReadOnlyList<StreamAudioModel> Streams, DateTimeOffset? ReadAt, string? TranscodeTarget, TalkFactsModel? Talk);

/// <summary>
/// Whether and how a camera takes the voice (web <c>TalkFacts</c>): <c>{"supported":false}</c>, or <c>supported</c> true with <c>how</c>
/// (<c>onvif_backchannel</c> or <c>vendor</c>), <c>vendorApi</c> (the maker's API, or null), <c>codec</c> and <c>sampleRate</c> (Hz).
/// </summary>
[JsonConverter(typeof(TalkFactsModelJson))]
public sealed record TalkFactsModel(bool Supported, string? How, string? VendorApi, string? Codec, int? SampleRate)
{
    /// <summary>The model of stored facts; null for none.</summary>
    public static TalkFactsModel? Of(Talk.TalkFacts? facts) =>
        facts is null ? null
        : facts.Supported ? new TalkFactsModel(true, facts.How, facts.VendorApi, facts.Codec ?? string.Empty, facts.SampleRate ?? 0)
        : new TalkFactsModel(false, null, null, null, null);
}

/// <summary>Writes <see cref="TalkFactsModel"/> as the web's union: the not-supported case is <c>supported</c> alone, the other has every member, <c>vendorApi</c> null included.</summary>
public sealed class TalkFactsModelJson : JsonConverter<TalkFactsModel>
{
    public override TalkFactsModel Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        using var document = System.Text.Json.JsonDocument.ParseValue(ref reader);
        System.Text.Json.JsonElement root = document.RootElement;
        bool supported = root.TryGetProperty("supported", out System.Text.Json.JsonElement flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
        return !supported
            ? new TalkFactsModel(false, null, null, null, null)
            : new TalkFactsModel(
                true,
                Text(root, "how"),
                Text(root, "vendorApi"),
                Text(root, "codec"),
                root.TryGetProperty("sampleRate", out System.Text.Json.JsonElement rate) && rate.TryGetInt32(out int hz) ? hz : null);
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, TalkFactsModel value, System.Text.Json.JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartObject();
        writer.WriteBoolean("supported", value.Supported);
        if (value.Supported)
        {
            writer.WriteString("how", value.How);
            writer.WriteString("vendorApi", value.VendorApi);
            writer.WriteString("codec", value.Codec);
            writer.WriteNumber("sampleRate", value.SampleRate ?? 0);
        }

        writer.WriteEndObject();
    }

    private static string? Text(System.Text.Json.JsonElement root, string name) =>
        root.TryGetProperty(name, out System.Text.Json.JsonElement value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// What an audio encoder holds, and the body of <c>PUT .../audio-encoder</c>: the members to change (web <c>AudioEncoderValues</c>).
/// <paramref name="Encoding"/> is <c>AAC</c>, <c>G711</c>, <c>G726</c> or <c>OPUS</c>; a member that is absent is left as it is, except
/// that a rate a new encoding does not take becomes its first choice.
/// </summary>
public sealed record AudioEncoderValuesModel(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Encoding = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SampleRateKhz = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BitrateKbps = null);

/// <summary>One encoding a camera offers for a stream, with its sample rates (kHz) and bitrates (kbit/s); an empty list is one the camera did not give.</summary>
public sealed record AudioEncoderOptionModel(string Encoding, IReadOnlyList<int> SampleRatesKhz, IReadOnlyList<int> BitratesKbps);

/// <summary>
/// A stream's audio encoder (web <c>AudioEncoder</c>): its state, what it holds (null unless on), what it can be set to, whether ONVIF lets
/// audio be turned on, and whether AAC is recommended (the codec is not AAC and AAC is offered).
/// </summary>
public sealed record AudioEncoderModel(string Role, string State, AudioEncoderValuesModel? Current, IReadOnlyList<AudioEncoderOptionModel> Options, bool CanTurnOn, bool RecommendAac, IReadOnlyList<string> Notes);

/// <summary>The answer to <c>PUT .../audio-encoder</c> (web <c>AudioEncoderApplied</c>): what the camera holds after (null when it could not be read back) and the members it did not take as written.</summary>
public sealed record AudioEncoderAppliedModel(AudioEncoderValuesModel? Applied, IReadOnlyList<EncoderDifferenceModel> Differences);

/// <summary>
/// A camera's audio (D11): the facts each stream carries (<c>ViewLive</c>), a refresh over ONVIF (<c>EditCamera</c>), and each stream's
/// audio encoder, read and set with a read-back (<c>TuneStream</c>, as the video encoder). A set on a stream that is off gives its profile
/// an audio encoder first ("Turn on audio"). The camera's own words and its login never reach an answer or a log.
/// </summary>
public static class AudioEncoderApi
{
    /// <summary>The largest body of a change.</summary>
    public const int MaxBodyBytes = 1024;

    /// <summary>
    /// What the media core transcodes G.711 and G.726 to, in MSE's spelling: Opus (Task 1's pick). A browser that plays the
    /// camera's own codec (G.711 on an iPhone) is sent that instead.
    /// </summary>
    public const string TranscodeTarget = "opus";

    private const string NoOnvif = "This camera was added by its stream addresses, so there is no ONVIF to set its audio with.";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/audio", ReadAudioAsync)
        .WithName("GetDeviceAudio").WithTags("Devices")
        .RequireAccess(AccessAction.ViewLive)
        .Produces<CameraAudioModel>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("devices/{id}/audio/refresh", RefreshAsync)
        .WithName("RefreshDeviceAudio").WithTags("Devices")
        .RequireAccess(AccessAction.EditCamera)
        .Produces<CameraAudioModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("devices/{id}/streams/{role}/audio-encoder", ReadEncoderAsync)
        .WithName("GetDeviceStreamAudioEncoder").WithTags("Devices")
        .RequireAccess(AccessAction.TuneStream)
        .Produces<AudioEncoderModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("devices/{id}/streams/{role}/audio-encoder", ApplyEncoderAsync)
        .WithName("SetDeviceStreamAudioEncoder").WithTags("Devices")
        .RequireAccess(AccessAction.TuneStream)
        .TakesJson<AudioEncoderValuesModel>()
        .Produces<AudioEncoderAppliedModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    /// <summary>
    /// The facts of a camera's streams: the state from what ONVIF said, the codec from what the media core receives. A stream that carries
    /// audio is on, whatever ONVIF said (the recording is the truth). A camera never read over ONVIF is judged by its streams alone.
    /// </summary>
    public static CameraAudioModel Build(CameraRecord camera, CameraAudioFacts? facts, Wire.StatusReply? status)
    {
        ArgumentNullException.ThrowIfNull(camera);
        Wire.StreamStatus[] own = status is null ? [] : [.. status.Streams.Where(stream => stream.CameraId == camera.Id)];
        var roles = new List<string> { "main" };
        if (!string.IsNullOrEmpty(camera.SubProfile) || facts?.For("sub") is not null || own.Any(stream => stream.Role == Wire.StreamRole.Sub))
        {
            roles.Add("sub");
        }

        var streams = new List<StreamAudioModel>();
        foreach (string role in roles)
        {
            Wire.StreamRole wireRole = role == "sub" ? Wire.StreamRole.Sub : Wire.StreamRole.Main;
            Wire.StreamStatus? received = own.FirstOrDefault(stream => stream.Role == wireRole);
            string? codec = string.IsNullOrEmpty(received?.AudioCodec) ? null : received.AudioCodec;
            string state = codec is not null ? AudioStates.On : facts?.For(role)?.State ?? AudioStates.None;
            streams.Add(new StreamAudioModel(
                role,
                state,
                codec,
                codec is not null && received!.AudioSampleRate > 0 ? received.AudioSampleRate : null,
                codec is not null && received!.AudioChannels > 0 ? received.AudioChannels : null,
                codec is null || !codec.StartsWith("unsupported:", StringComparison.Ordinal)));
        }

        bool hasInput = (facts?.HasInput ?? false) || streams.Any(stream => stream.State != AudioStates.None);
        return new CameraAudioModel(camera.Id, hasInput, streams, facts?.ReadAt, TranscodeTarget, TalkFactsModel.Of(facts?.Talk));
    }

    private static async Task<IResult> ReadAudioAsync(string id, CameraStore cameras, IMediaCore media, CancellationToken cancellation)
    {
        if (cameras.Find(id) is not { } camera)
        {
            return Problems.Missing("The device");
        }

        return Results.Ok(Build(camera, cameras.AudioFacts(id), await StatusAsync(media, cancellation).ConfigureAwait(false)));
    }

    private static async Task<IResult> RefreshAsync(string id, CameraStore cameras, CameraRefresh audio, IMediaCore media, CancellationToken cancellation)
    {
        if (cameras.Find(id) is not { } camera)
        {
            return Problems.Missing("The device");
        }

        try
        {
            await audio.RefreshAsync(id, cancellation).ConfigureAwait(false);
        }
        catch (StreamTuneException error)
        {
            return Failed(error);
        }

        return Results.Ok(Build(camera, cameras.AudioFacts(id), await StatusAsync(media, cancellation).ConfigureAwait(false)));
    }

    /// <summary>What the media core says of the streams; null while it does not answer (the codecs are then not known).</summary>
    private static async Task<Wire.StatusReply?> StatusAsync(IMediaCore media, CancellationToken cancellation)
    {
        try
        {
            return await media.GetStatusAsync(cancellation).ConfigureAwait(false);
        }
        catch (MediaUnavailableException)
        {
            return null;
        }
    }

    /// <summary>Who a route acts on: the target to ask, or why there is none (a problem, or a camera without ONVIF).</summary>
    private readonly record struct Resolved(CameraRecord? Camera, TuneTarget? Target, IResult? Problem);

    private static Resolved Resolve(string id, string role, CameraStore cameras)
    {
        if (role is not ("main" or "sub"))
        {
            return new Resolved(null, null, Problems.Missing("The stream"));
        }

        if (cameras.Find(id) is not { } camera)
        {
            return new Resolved(null, null, Problems.Missing("The device"));
        }

        if (camera.DeviceService is not { } deviceService)
        {
            return new Resolved(camera, null, null);
        }

        string? token = role == "main" ? camera.MainProfile : camera.SubProfile;
        if (string.IsNullOrEmpty(token))
        {
            return new Resolved(null, null, Problems.Missing("The stream"));
        }

        try
        {
            CameraSecret secret = cameras.Secret(id);
            return new Resolved(camera, new TuneTarget(deviceService, secret.UserName, secret.Password, token), null);
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            return new Resolved(camera, null, Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.CameraLoginRefused,
                "The camera's login cannot be opened",
                "Give the camera's login again in its settings."));
        }
    }

    private static async Task<IResult> ReadEncoderAsync(string id, string role, CameraStore cameras, AudioFactsReader reader, CameraRefresh audio, CancellationToken cancellation)
    {
        Resolved resolved = Resolve(id, role, cameras);
        if (resolved.Problem is not null)
        {
            return resolved.Problem;
        }

        if (resolved.Target is not { } target)
        {
            return Results.Ok(new AudioEncoderModel(role, AudioStates.None, null, [], false, false, [NoOnvif]));
        }

        try
        {
            StreamAudioFacts stream = await reader.ReadStreamAsync(target, role, cancellation).ConfigureAwait(false);
            audio.Remember(id, stream);
            return Results.Ok(Encoder(stream));
        }
        catch (StreamTuneException error)
        {
            return Failed(error);
        }
    }

    private static async Task<IResult> ApplyEncoderAsync(string id, string role, HttpContext context, CameraStore cameras, AudioFactsReader reader, CameraRefresh audio, StreamTuneLimit limit, MediaLink link, ILoggerFactory loggers)
    {
        JsonBody.Read<AudioEncoderValuesModel> body = await JsonBody.ReadAsync<AudioEncoderValuesModel>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        Resolved resolved = Resolve(id, role, cameras);
        if (resolved.Problem is not null)
        {
            return resolved.Problem;
        }

        if (resolved.Target is not { } target)
        {
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraSettingsRefused, "This camera's audio cannot be set", NoOnvif);
        }

        AudioEncoderValuesModel values = body.Value!;
        var errors = new List<FieldError>();
        if (values.Encoding is { } encoding && encoding is not ("AAC" or "G711" or "G726" or "OPUS"))
        {
            errors.Add(new FieldError("encoding", "The encoding is AAC, G711, G726 or OPUS."));
        }

        if (values.SampleRateKhz is <= 0 or > 192)
        {
            errors.Add(new FieldError("sampleRateKhz", "The sample rate is in kHz, from 1 to 192."));
        }

        if (values.BitrateKbps is <= 0 or > 1024)
        {
            errors.Add(new FieldError("bitrateKbps", "The bitrate is in kbit/s, from 1 to 1024."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        string key = $"audio:{id}:{role}";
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
        var wanted = new AudioEncoderSettings(values.Encoding, values.SampleRateKhz, values.BitrateKbps);
        try
        {
            AudioApplied applied = await reader.ApplyAsync(target, wanted, context.RequestAborted).ConfigureAwait(false);
            string changes = Changes(applied);
            ControlLog.AudioEncoderSet(logger, id, role, user, changes, applied.Differences.Count, applied.RestartExpected);
            context.Record(AuditActions.DeviceChanged, $"{user} {(applied.TurnedOn ? "turned on" : "changed")} the {role} stream audio of {resolved.Camera!.Name}.", id);

            // A new codec or rate makes the camera start its stream over; the restart counter has the media core connect again, so the
            // session sees the new codec.
            if (applied.RestartExpected && cameras.BumpRestartGeneration(id, role) is not null)
            {
                link.Changed();
            }

            audio.RememberSet(id, role, applied.ReadBack ?? applied.Asked);
            return Results.Ok(new AudioEncoderAppliedModel(
                applied.ReadBack is null ? null : Values(applied.ReadBack),
                [.. applied.Differences.Select(difference => new EncoderDifferenceModel(difference.Field, difference.Wanted, difference.Actual))]));
        }
        catch (StreamTuneException error)
        {
            ControlLog.AudioEncoderRefused(logger, id, role, user, error.Failure);
            return Failed(error);
        }
    }

    private static AudioEncoderModel Encoder(StreamAudioFacts stream)
    {
        var notes = new List<string>();
        if (stream.State == AudioStates.None)
        {
            notes.Add(AudioFactsReader.NoInput);
        }
        else if (stream.State == AudioStates.Off)
        {
            notes.Add(stream.CanTurnOn ? "This stream carries no audio. Turn it on to add the camera's audio to it." : "This stream carries no audio, and the camera does not let ONVIF add it.");
        }

        return new AudioEncoderModel(
            stream.Role,
            stream.State,
            stream.Current is null ? null : Values(stream.Current),
            [.. stream.Options.Select(option => new AudioEncoderOptionModel(option.Encoding, option.SampleRatesKhz, option.BitratesKbps))],
            stream.CanTurnOn,
            stream.RecommendAac,
            notes);
    }

    private static AudioEncoderValuesModel Values(AudioEncoderSettings settings) => new(settings.Encoding, settings.SampleRateKhz, settings.BitrateKbps);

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
        _ => Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraSettingsRefused, "The camera did not take these audio settings", error.Message),
    };

    /// <summary>What was written, for the log: the encoding name and numbers only.</summary>
    private static string Changes(AudioApplied applied)
    {
        var text = new StringBuilder(applied.TurnedOn ? "turned on, " : string.Empty);
        text.Append("encoding=").Append(applied.Asked.Encoding ?? "unknown");
        if (applied.Asked.SampleRateKhz is { } rate)
        {
            text.Append(", sampleRateKhz=").Append(rate.ToString(CultureInfo.InvariantCulture));
        }

        if (applied.Asked.BitrateKbps is { } bitrate)
        {
            text.Append(", bitrateKbps=").Append(bitrate.ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }
}
