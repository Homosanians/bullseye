using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Adoption;

/// <summary>
/// Which camera and ONVIF profile a stream's encoder is read or set on, and the login to do it with (the
/// ONVIF login, never a stream login). Not a record: a record prints every member.
/// </summary>
public sealed class TuneTarget(Uri deviceService, string userName, string password, string profileToken)
{
    public Uri DeviceService { get; } = deviceService ?? throw new ArgumentNullException(nameof(deviceService));

    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public string ProfileToken { get; } = profileToken ?? throw new ArgumentNullException(nameof(profileToken));

    public override string ToString() => nameof(TuneTarget);
}

/// <summary>What a stream's encoder is set to, and what it can be set to.</summary>
public sealed record TuneRead(EncoderSettings Current, EncoderCapabilities Options, bool Shared = false);

/// <summary>What setting a stream's encoder came to.</summary>
/// <param name="Before">What the encoder was set to before.</param>
/// <param name="ReadBack">What the camera holds now, read after the set; null when the set went through and the read-back did not.</param>
/// <param name="Differences">The members asked for that the camera does not hold as asked (clamped, or ignored).</param>
/// <param name="RestartExpected">True when the change makes the camera start its stream over (codec, resolution, frame rate or keyframe interval).</param>
public sealed record TuneResult(EncoderSettings Before, EncoderSettings? ReadBack, IReadOnlyList<EncoderDifference> Differences, bool RestartExpected);

/// <summary>Why a stream could not be tuned.</summary>
public enum TuneFailure
{
    /// <summary>The request is not within what the camera offers; <see cref="StreamTuneException.Errors"/> says which members.</summary>
    Invalid,

    /// <summary>The camera answered the set with a fault.</summary>
    Refused,

    /// <summary>The camera refused the login.</summary>
    LoginRefused,

    /// <summary>The camera did not answer, or not in time, or its certificate was not accepted.</summary>
    Unreachable,

    /// <summary>The camera answered something this box cannot read as an encoder, or offers no H.264 or H.265 option.</summary>
    Unreadable,
}

/// <summary>A stream could not be tuned. The message names no address, login or word of the camera's.</summary>
public sealed class StreamTuneException : Exception
{
    public StreamTuneException()
    {
    }

    public StreamTuneException(string message)
        : base(message)
    {
    }

    public StreamTuneException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TuneFailure Failure { get; init; }

    public IReadOnlyList<EncoderFieldError> Errors { get; init; } = [];
}

/// <summary>
/// Reads and sets a camera stream's video encoder over ONVIF for the API: options, the current
/// configuration, and a set that is judged against the options first and read back after. One ONVIF
/// session per call, through the connector that judges the camera's certificate, so a pinned camera is
/// reached only with its pin. The ONVIF client logs no address; nothing here logs a login.
/// </summary>
public sealed class StreamTuning(OnvifConnector connect, TimeProvider time, ILoggerFactory loggers)
{
    /// <summary>The longest one read or one set may take, all its ONVIF calls together.</summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(30);

    /// <exception cref="StreamTuneException">The camera could not be read.</exception>
    public async Task<TuneRead> ReadAsync(TuneTarget target, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(target);
        try
        {
            using HttpClient http = CameraNetwork.Client(connect(target.DeviceService));
            using var limit = new CancellationTokenSource(CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
            IStreamConfig config = await OpenAsync(http, target, linked.Token).ConfigureAwait(false);
            EncoderCapabilities options = await config.GetOptionsAsync(target.ProfileToken, linked.Token).ConfigureAwait(false);
            if (options.Codecs.Count == 0)
            {
                throw new StreamTuneException("The camera offers no H.264 or H.265 setting for this stream.") { Failure = TuneFailure.Unreadable };
            }

            return new TuneRead(await config.GetCurrentAsync(target.ProfileToken, linked.Token).ConfigureAwait(false), options, await SharedAsync(config, target.ProfileToken, linked.Token).ConfigureAwait(false));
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
    /// Judges <paramref name="wanted"/> against what the camera offers, sets it and reads the configuration
    /// back. The camera is asked nothing if the request is not within what it offers.
    /// </summary>
    /// <exception cref="StreamTuneException">The request is not on offer, or the camera refused it or could not be reached.</exception>
    public async Task<TuneResult> ApplyAsync(TuneTarget target, EncoderSettings wanted, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(wanted);
        try
        {
            using HttpClient http = CameraNetwork.Client(connect(target.DeviceService));
            using var limit = new CancellationTokenSource(CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
            IStreamConfig config = await OpenAsync(http, target, linked.Token).ConfigureAwait(false);
            EncoderCapabilities options = await config.GetOptionsAsync(target.ProfileToken, linked.Token).ConfigureAwait(false);
            EncoderSettings before = await config.GetCurrentAsync(target.ProfileToken, linked.Token).ConfigureAwait(false);
            IReadOnlyList<EncoderFieldError> errors = EncoderXml.Validate(wanted, before, options);
            if (errors.Count > 0)
            {
                throw new StreamTuneException("The camera does not offer these settings.") { Failure = TuneFailure.Invalid, Errors = errors };
            }

            EncoderSettings? readBack = await config.ApplyAsync(target.ProfileToken, wanted, linked.Token).ConfigureAwait(false);
            return readBack is null
                ? new TuneResult(before, null, [], EncoderXml.NeedsRestart(before, EncoderXml.Merge(before, wanted)))
                : new TuneResult(before, readBack, EncoderXml.Differences(wanted, readBack), EncoderXml.NeedsRestart(before, readBack));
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

    /// <summary>Whether another profile uses the stream's encoder configuration. A hint only: a camera that cannot say is not shared.</summary>
    private static async Task<bool> SharedAsync(IStreamConfig config, string profileToken, CancellationToken cancellation)
    {
        try
        {
            return await config.IsSharedAsync(profileToken, cancellation).ConfigureAwait(false);
        }
        catch (OnvifException) when (!cancellation.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<IStreamConfig> OpenAsync(HttpClient http, TuneTarget target, CancellationToken cancellation)
    {
        var client = new OnvifClient(http, target.DeviceService, time, loggers.CreateLogger<OnvifClient>());
        await client.SyncClockAsync(cancellation).ConfigureAwait(false);
        client.SetCredentials(target.UserName, target.Password);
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
        return new StreamConfig(client, first ?? second ?? target.DeviceService, second);
    }

    /// <summary>The failure in words of this box. A camera's own words (fault text) are never repeated: they are untrusted.</summary>
    private static StreamTuneException Wrap(Exception error, EncoderSettings? wanted) => error switch
    {
        OnvifException { IsLoginRefused: true } => new StreamTuneException("The camera refused the login.", error) { Failure = TuneFailure.LoginRefused },
        OnvifException { Failure: OnvifFailure.Fault or OnvifFailure.HttpStatus } when wanted is not null =>
            new StreamTuneException($"The camera refused {EncoderWords.Describe(wanted)}.", error) { Failure = TuneFailure.Refused },
        OnvifException { Failure: OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply or OnvifFailure.Other } =>
            new StreamTuneException("The camera did not give its stream settings in a form this server can read.", error) { Failure = TuneFailure.Unreadable },
        _ => new StreamTuneException("The server could not reach the camera.", error) { Failure = TuneFailure.Unreachable },
    };
}
