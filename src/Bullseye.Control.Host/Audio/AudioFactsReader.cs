using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Audio;

/// <summary>A stream's audio state (D11): <c>none</c> (the camera has no audio input), <c>off</c> (its profile has no audio encoder) or <c>on</c>.</summary>
public static class AudioStates
{
    public const string None = "none";
    public const string Off = "off";
    public const string On = "on";
}

/// <summary>
/// What a camera said of one stream's audio over ONVIF: its state, what the encoder holds (null unless on), what it can be set to, and
/// whether ONVIF lets the profile be given an audio encoder (true for a stream that has one).
/// </summary>
public sealed record StreamAudioFacts(string Role, string State, AudioEncoderSettings? Current, IReadOnlyList<AudioEncodingOption> Options, bool CanTurnOn)
{
    /// <summary>True when the camera offers AAC for this stream.</summary>
    public bool OffersAac => Options.Any(option => option.Encoding == "AAC");

    /// <summary>"AAC recommended": the stream is on, its codec is not AAC, and AAC is offered.</summary>
    public bool RecommendAac => State == AudioStates.On && Current?.Encoding != "AAC" && OffersAac;
}

/// <summary>What a camera said of its audio over ONVIF when it was last read: whether it has an input, and each stream's facts.</summary>
public sealed record CameraAudioFacts(bool HasInput, IReadOnlyList<StreamAudioFacts> Streams, DateTimeOffset ReadAt)
{
    /// <summary>How many audio outputs the camera lists over ONVIF (<c>GetAudioOutputs</c>); null when it did not say (a fault, or never read).</summary>
    public int? AudioOutputs { get; init; }

    /// <summary>How many audio decoder configurations the camera lists over ONVIF; null when it did not say.</summary>
    public int? AudioDecoders { get; init; }

    /// <summary>Whether and how the camera takes the voice (Phase 1e, talk), as the check at adoption found it; null until it has been checked.</summary>
    public Talk.TalkFacts? Talk { get; init; }

    public StreamAudioFacts? For(string role) => Streams.FirstOrDefault(stream => stream.Role == role);

    /// <summary>These facts with one stream's replaced.</summary>
    public CameraAudioFacts With(StreamAudioFacts stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return this with { Streams = [.. Streams.Select(each => each.Role == stream.Role ? stream : each)] };
    }
}

/// <summary>Which ONVIF profile each of a camera's streams is (<c>main</c>, and <c>sub</c> when it has one).</summary>
public sealed record AudioRoles(string Main, string? Sub)
{
    public IEnumerable<(string Role, string Profile)> Each()
    {
        yield return ("main", Main);
        if (!string.IsNullOrEmpty(Sub))
        {
            yield return ("sub", Sub);
        }
    }
}

/// <summary>What setting a stream's audio encoder came to.</summary>
/// <param name="Before">What the encoder held before; null when the stream had no audio encoder.</param>
/// <param name="Asked">The request made whole against the camera's options: what was written.</param>
/// <param name="ReadBack">What the camera holds now; null when the set went through and the read-back did not.</param>
/// <param name="Differences">The members written that the camera does not hold as written.</param>
/// <param name="RestartExpected">True when the stream's audio starts over: it was turned on, or its encoding or sample rate changed.</param>
/// <param name="TurnedOn">True when the profile was given an audio encoder first.</param>
public sealed record AudioApplied(AudioEncoderSettings? Before, AudioEncoderSettings Asked, AudioEncoderSettings? ReadBack, IReadOnlyList<EncoderDifference> Differences, bool RestartExpected, bool TurnedOn);

/// <summary>
/// Reads a camera's audio over ONVIF (its input, and each stream's encoder and options) and sets a stream's audio encoder: a request is
/// made whole and judged against the options first, written, and read back. One ONVIF session per call, through the connector that judges
/// the camera's certificate. Nothing here logs a login or a camera's words; a failure is a <see cref="StreamTuneException"/> in this box's words.
/// </summary>
public sealed class AudioFactsReader(OnvifConnector connect, TimeProvider time, ILoggerFactory loggers)
{
    /// <summary>The longest one read or one set may take, all its ONVIF calls together.</summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(30);

    /// <exception cref="StreamTuneException">The camera could not be read.</exception>
    public async Task<CameraAudioFacts> ReadCameraAsync(Uri deviceService, string userName, string password, AudioRoles roles, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        ArgumentNullException.ThrowIfNull(roles);
        try
        {
            using HttpClient http = CameraNetwork.Client(connect(deviceService));
            using var limit = new CancellationTokenSource(CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
            (OnvifClient client, Uri media, IAudioConfig config) = await OpenSessionAsync(http, deviceService, userName, password, linked.Token).ConfigureAwait(false);
            bool hasInput = (await config.GetSourcesAsync(linked.Token).ConfigureAwait(false)).Count > 0;
            var streams = new List<StreamAudioFacts>();
            foreach ((string role, string profile) in roles.Each())
            {
                streams.Add(await ReadStreamAsync(config, role, profile, hasInput, linked.Token).ConfigureAwait(false));
            }

            // What the camera has to play talk on (Phase 1e): a camera that does not know the calls says nothing, which is not "none".
            int? outputs = await CountOrNullAsync(() => client.GetAudioOutputsAsync(media, linked.Token), cancellation).ConfigureAwait(false);
            int? decoders = await CountOrNullAsync(() => client.GetAudioDecoderConfigurationsAsync(media, linked.Token), cancellation).ConfigureAwait(false);
            return new CameraAudioFacts(hasInput, streams, time.GetUtcNow()) { AudioOutputs = outputs, AudioDecoders = decoders };
        }
        catch (OnvifException error)
        {
            throw Wrap(error, null);
        }
        catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
        {
            throw Wrap(error, null);
        }
    }

    /// <summary>One stream's audio facts, read afresh.</summary>
    /// <exception cref="StreamTuneException">The camera could not be read.</exception>
    public async Task<StreamAudioFacts> ReadStreamAsync(TuneTarget target, string role, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(target);
        try
        {
            using HttpClient http = CameraNetwork.Client(connect(target.DeviceService));
            using var limit = new CancellationTokenSource(CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
            IAudioConfig config = await OpenAsync(http, target.DeviceService, target.UserName, target.Password, linked.Token).ConfigureAwait(false);
            bool hasInput = (await config.GetSourcesAsync(linked.Token).ConfigureAwait(false)).Count > 0;
            return await ReadStreamAsync(config, role, target.ProfileToken, hasInput, linked.Token).ConfigureAwait(false);
        }
        catch (OnvifException error)
        {
            throw Wrap(error, null);
        }
        catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
        {
            throw Wrap(error, null);
        }
    }

    /// <summary>
    /// Makes <paramref name="wanted"/> whole against what the camera offers (D11: an encoding not named stays, a rate the new encoding does
    /// not take becomes its first choice), gives the profile an audio encoder first when it has none, sets it and reads it back. The camera
    /// is written nothing if the request is not on offer.
    /// </summary>
    /// <exception cref="StreamTuneException">The camera has no audio input, the request is not on offer, or the camera refused it or could not be reached.</exception>
    public async Task<AudioApplied> ApplyAsync(TuneTarget target, AudioEncoderSettings wanted, CancellationToken cancellation, bool allowTurnOn = true)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(wanted);
        try
        {
            using HttpClient http = CameraNetwork.Client(connect(target.DeviceService));
            using var limit = new CancellationTokenSource(CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
            IAudioConfig config = await OpenAsync(http, target.DeviceService, target.UserName, target.Password, linked.Token).ConfigureAwait(false);
            if ((await config.GetSourcesAsync(linked.Token).ConfigureAwait(false)).Count == 0)
            {
                throw Invalid([new EncoderFieldError("encoding", NoInput)]);
            }

            string profile = target.ProfileToken;
            AudioEncoderSettings? before = await config.GetCurrentAsync(profile, linked.Token).ConfigureAwait(false);
            AudioEncoderOptions offered = await config.GetOptionsAsync(profile, linked.Token).ConfigureAwait(false);
            bool turnedOn = false;
            if (before is null && !allowTurnOn)
            {
                // The automatic switch never turns audio on: a stream that lost its encoder since it was read is left as it is.
                throw new StreamTuneException("The stream has no audio encoder, and audio is not turned on here.") { Failure = TuneFailure.Refused };
            }

            if (before is null)
            {
                // Judged first where the options are known, so that a request that is not on offer turns nothing on.
                if (offered.Encodings.Count > 0 && AudioXml.Complete(wanted, null, offered).Errors is { Count: > 0 } early)
                {
                    throw Invalid(early);
                }

                if (!await config.TurnOnAsync(profile, linked.Token).ConfigureAwait(false))
                {
                    throw new StreamTuneException("The camera does not let ONVIF add audio to this stream.") { Failure = TuneFailure.Refused };
                }

                turnedOn = true;
                before = await config.GetCurrentAsync(profile, linked.Token).ConfigureAwait(false)
                    ?? throw new StreamTuneException("The camera took the audio encoder and does not list it.") { Failure = TuneFailure.Unreadable };
                offered = await config.GetOptionsAsync(profile, linked.Token).ConfigureAwait(false);
            }

            (AudioEncoderSettings? whole, IReadOnlyList<EncoderFieldError> errors) = AudioXml.Complete(wanted, before, offered);
            if (whole is null)
            {
                throw Invalid(errors);
            }

            AudioEncoderSettings? readBack = whole == before
                ? before
                : await config.ApplyAsync(profile, whole, linked.Token).ConfigureAwait(false);
            return new AudioApplied(
                turnedOn ? null : before,
                whole,
                readBack,
                readBack is null ? [] : AudioXml.Differences(whole, readBack),
                turnedOn || AudioXml.NeedsRestart(before, readBack ?? whole),
                turnedOn);
        }
        catch (OnvifException error)
        {
            throw Wrap(error, wanted);
        }
        catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
        {
            throw Wrap(error, wanted);
        }
    }

    /// <summary>The words for a camera with no audio input.</summary>
    public const string NoInput = "The camera has no audio input.";

    private static async Task<StreamAudioFacts> ReadStreamAsync(IAudioConfig config, string role, string profile, bool hasInput, CancellationToken cancellation)
    {
        if (!hasInput)
        {
            return new StreamAudioFacts(role, AudioStates.None, null, [], false);
        }

        AudioEncoderSettings? current = await config.GetCurrentAsync(profile, cancellation).ConfigureAwait(false);
        AudioEncoderOptions offered = await config.GetOptionsAsync(profile, cancellation).ConfigureAwait(false);
        return current is null
            ? new StreamAudioFacts(role, AudioStates.Off, null, offered.Encodings, await config.CanTurnOnAsync(profile, cancellation).ConfigureAwait(false))
            : new StreamAudioFacts(role, AudioStates.On, current, offered.Encodings, true);
    }

    /// <summary>
    /// How many items an optional read gave; null when it failed in any way short of the caller's own cancellation. The login and the
    /// camera were proven by the calls before it, so a refusal or a time-out here says something of this call alone (a viewer account
    /// may be refused it), and must not cost the audio facts read already.
    /// </summary>
    private static async Task<int?> CountOrNullAsync<T>(Func<Task<IReadOnlyList<T>>> read, CancellationToken cancellation)
    {
        try
        {
            return (await read().ConfigureAwait(false)).Count;
        }
        catch (OnvifException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<IAudioConfig> OpenAsync(HttpClient http, Uri deviceService, string userName, string password, CancellationToken cancellation) =>
        (await OpenSessionAsync(http, deviceService, userName, password, cancellation).ConfigureAwait(false)).Config;

    /// <summary>One ONVIF session: the client, the first media service (or what stands in for it) and the audio configuration over it.</summary>
    private async Task<(OnvifClient Client, Uri Media, IAudioConfig Config)> OpenSessionAsync(HttpClient http, Uri deviceService, string userName, string password, CancellationToken cancellation)
    {
        var client = new OnvifClient(http, deviceService, time, loggers.CreateLogger<OnvifClient>());
        await client.SyncClockAsync(cancellation).ConfigureAwait(false);
        client.SetCredentials(userName, password);
        Uri? first = null;
        try
        {
            first = await client.FindMediaServiceAsync(cancellation).ConfigureAwait(false);
        }
        catch (OnvifException error) when (!error.IsLoginRefused && error.Failure != OnvifFailure.Unreachable)
        {
            // No capabilities to read: the second media service, or the device service, it is.
        }

        Uri? second = await client.GetMedia2ServiceAsync(cancellation).ConfigureAwait(false);
        return (client, first ?? deviceService, new AudioConfig(client, first ?? second ?? deviceService, second, time));
    }

    private static StreamTuneException Invalid(IReadOnlyList<EncoderFieldError> errors) =>
        new("The camera does not offer these audio settings.") { Failure = TuneFailure.Invalid, Errors = errors };

    /// <summary>The failure in words of this box. A camera's own words (fault text) are never repeated: they are untrusted.</summary>
    private static StreamTuneException Wrap(Exception error, AudioEncoderSettings? wanted) => error switch
    {
        OnvifException { IsLoginRefused: true } => new StreamTuneException("The camera refused the login.", error) { Failure = TuneFailure.LoginRefused },
        OnvifException { Failure: OnvifFailure.Fault or OnvifFailure.HttpStatus } when wanted is not null =>
            new StreamTuneException($"The camera refused the audio setting{(wanted.Encoding is { } encoding ? " " + encoding : string.Empty)}.", error) { Failure = TuneFailure.Refused },
        OnvifException { Failure: OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply or OnvifFailure.Other } =>
            new StreamTuneException("The camera did not give its audio settings in a form this server can read.", error) { Failure = TuneFailure.Unreadable },
        _ => new StreamTuneException("The server could not reach the camera.", error) { Failure = TuneFailure.Unreachable },
    };
}
