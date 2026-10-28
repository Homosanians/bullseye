using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.Adoption;

/// <summary>What a camera says about itself over ONVIF once logged in: who it is, and the profiles it can stream with the stream address of each.</summary>
/// <remarks>Not a record: a record prints every member, and the stream addresses are kept sealed.</remarks>
public sealed class ReadCamera(DeviceInformation information, IReadOnlyList<MediaProfile> profiles, IReadOnlyDictionary<string, Uri> streamAddresses)
{
    public DeviceInformation Information { get; } = information;

    /// <summary>The H.264 and H.265 profiles with a stream address, in the camera's order.</summary>
    public IReadOnlyList<MediaProfile> Profiles { get; } = profiles;

    /// <summary>Cleaned (<see cref="StreamAddress.Clean"/>): no login, on the host the camera was reached on.</summary>
    public IReadOnlyDictionary<string, Uri> StreamAddresses { get; } = streamAddresses;

    /// <summary>The streams' own login: the one the stream addresses carried, when it differs from the ONVIF login; null otherwise.</summary>
    public StreamCredential? StreamLogin { get; init; }

    /// <summary>The profiles that were left out, each with the check it failed.</summary>
    public IReadOnlyList<SkippedProfile> Skipped { get; init; } = [];

    public override string ToString() => nameof(ReadCamera);
}

/// <summary>
/// The wizard's ONVIF steps in order: read the camera's clock (which needs no login, and without
/// which a login fails on a camera whose clock is off), then log in and read. Throws
/// <see cref="OnvifException"/>, whose members say which problem the API answers with; its message
/// is never shown. Every request is bounded by <see cref="CallLimit"/>, and a whole read by
/// <see cref="ReadLimit"/>, both on the injected clock; running out is <see cref="OnvifFailure.Unreachable"/>.
/// </summary>
/// <param name="certificates">The certificate decisions of the connector, asked which certificate a refused HTTPS port presented; none when null (a test's connector).</param>
public sealed class OnvifCameraReader(OnvifConnector connect, TimeProvider time, ILoggerFactory loggers, CameraCertificates? certificates = null)
{
    /// <summary>The longest one ONVIF request may take.</summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(8);

    /// <summary>The longest a probe or a whole read may take.</summary>
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(20);

    /// <summary>The most profiles asked for a stream address; a camera lists two to four.</summary>
    public const int MaxProfiles = 8;

    /// <summary>Asks the address for its clock: whatever answers that is an ONVIF device. Some cameras also say who they are before a login.</summary>
    public async Task<DeviceInformation?> IdentifyAsync(Uri deviceService, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        using HttpClient http = CameraNetwork.Client(connect(deviceService));
        var client = new OnvifClient(http, deviceService, time, loggers.CreateLogger<OnvifClient>());
        using var whole = new CancellationTokenSource(ReadLimit, time);
        await StepAsync(client.SyncClockAsync, whole.Token, cancellation).ConfigureAwait(false);
        try
        {
            return await StepAsync(client.GetDeviceInformationAsync, whole.Token, cancellation).ConfigureAwait(false);
        }
        catch (OnvifException error) when (error.Failure != OnvifFailure.Unreachable)
        {
            // Most cameras say who they are only after a login, and that is fine.
            return null;
        }
    }

    /// <summary>The longest one port is given to say whether it is ONVIF, on the injected clock.</summary>
    public static readonly TimeSpan PortLimit = TimeSpan.FromSeconds(4);

    /// <summary>The most read of an answer to the port check; a clock answer is under two kilobytes.</summary>
    public const int MaxPortReplyBytes = 64 * 1024;

    /// <summary>
    /// Asks one address for its clock, with no login, and says what answered (<see cref="OnvifPorts.Classify"/>).
    /// Bounded by <see cref="PortLimit"/>. Nothing in time, a refused connection and a reset are
    /// <see cref="PortAnswerKind.Nothing"/>; an address off the local network throws
    /// <see cref="CameraAddressRefusedException"/>.
    /// </summary>
    public async Task<PortAnswer> CheckPortAsync(Uri deviceService, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        using HttpClient http = CameraNetwork.Client(connect(deviceService));
        using var limit = new CancellationTokenSource(PortLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        using var content = new StringContent(OnvifMessages.Envelope(OnvifMessages.GetSystemDateAndTime), System.Text.Encoding.UTF8);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        DateTimeOffset asked = time.GetUtcNow();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, deviceService) { Content = content };
            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            string? body = await ReadBoundedAsync(response.Content, linked.Token).ConfigureAwait(false);
            if (body is null)
            {
                return new PortAnswer(deviceService, PortAnswerKind.NotOnvif);
            }

            (PortAnswerKind kind, int? status) = OnvifPorts.Classify((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
            return new PortAnswer(deviceService, kind, status);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new PortAnswer(deviceService, PortAnswerKind.Nothing);
        }
        catch (HttpRequestException error) when (CameraNetwork.IsRefusal(error))
        {
            throw new CameraAddressRefusedException();
        }
        catch (HttpRequestException error)
        {
            // The connect callback resolves the name itself: a name that does not resolve fails in there.
            bool noSuchName = error.HttpRequestError == HttpRequestError.NameResolutionError
                || (error.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData });
            if (!noSuchName && error.HttpRequestError == HttpRequestError.SecureConnectionError)
            {
                return new PortAnswer(deviceService, PortAnswerKind.UntrustedCertificate) { Certificate = RefusedCertificate(deviceService, asked) };
            }

            return new PortAnswer(deviceService, noSuchName ? PortAnswerKind.NoSuchName : error.HttpRequestError switch
            {
                HttpRequestError.SecureConnectionError => PortAnswerKind.UntrustedCertificate,
                HttpRequestError.InvalidResponse or HttpRequestError.ResponseEnded or HttpRequestError.ConfigurationLimitExceeded => PortAnswerKind.NotOnvif,
                _ => PortAnswerKind.Nothing,
            });
        }
        catch (IOException)
        {
            // The connection broke while the answer was read.
            return new PortAnswer(deviceService, PortAnswerKind.NotOnvif);
        }
    }

    /// <summary>The certificate <paramref name="deviceService"/> presented and the box refused, in a handshake since <paramref name="since"/>; null when none was.</summary>
    public SeenCertificate? RefusedCertificate(Uri deviceService, DateTimeOffset since) =>
        deviceService.Scheme == Uri.UriSchemeHttps ? certificates?.Seen(deviceService, since) : null;

    /// <summary>
    /// True when <paramref name="error"/> came of an HTTPS handshake that refused the camera's
    /// certificate, or failed: <see cref="RefusedCertificate"/> says which certificate, if one came.
    /// </summary>
    public static bool IsCertificateRefusal(Exception? error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The body as text, or null when it is longer than <see cref="MaxPortReplyBytes"/>.</summary>
    private static async Task<string?> ReadBoundedAsync(HttpContent content, CancellationToken cancellation)
    {
        Stream stream = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var copy = new MemoryStream();
            byte[] buffer = new byte[8 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            {
                if (copy.Length + read > MaxPortReplyBytes)
                {
                    return null;
                }

                copy.Write(buffer, 0, read);
            }

            return System.Text.Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length);
        }
    }

    public async Task<ReadCamera> ReadAsync(Uri deviceService, string userName, string password, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        using HttpClient http = CameraNetwork.Client(connect(deviceService));
        var client = new OnvifClient(http, deviceService, time, loggers.CreateLogger<OnvifClient>());
        using var whole = new CancellationTokenSource(ReadLimit, time);
        try
        {
            await StepAsync(client.SyncClockAsync, whole.Token, cancellation).ConfigureAwait(false);
        }
        catch (OnvifException error) when (error.IsLoginRefused)
        {
            // A camera that wants a login even for its clock: the login is signed with this box's
            // clock, and the next step says whether the camera takes it.
        }

        client.SetCredentials(userName, password);
        DeviceInformation information = await StepAsync(client.GetDeviceInformationAsync, whole.Token, cancellation).ConfigureAwait(false);
        Uri media = await StepAsync(client.GetMediaServiceAsync, whole.Token, cancellation).ConfigureAwait(false);
        IReadOnlyList<MediaProfile> profiles;
        string? profilesCheck = null;
        try
        {
            profiles = await StepAsync(token => client.GetProfilesAsync(media, token), whole.Token, cancellation).ConfigureAwait(false);
        }
        catch (OnvifException error) when (!error.IsLoginRefused && error.Failure != OnvifFailure.Unreachable)
        {
            // A camera that keeps its profiles in the second media service may refuse the first; the log names what it answered.
            profiles = [];
            profilesCheck = error.Failure switch
            {
                OnvifFailure.Fault => $"GetProfiles answered Fault {StreamAddressShape.Code(error.FaultCode)}",
                OnvifFailure.HttpStatus => $"GetProfiles answered HTTP {error.HttpStatus}",
                OnvifFailure.UnreadableReply => "the reply to GetProfiles is not XML",
                _ => $"GetProfiles failed ({error.GetType().Name})",
            };
        }

        ILogger log = loggers.CreateLogger(ControlLog.AdoptionCategory);
        var skipped = new List<SkippedProfile>();
        var found = new List<(MediaProfile Profile, Uri Address, (string User, string Password)? Login)>();

        // A JPEG snapshot profile gets a stream address that looks valid and ties with the sub stream
        // by pixels, so profiles that cannot be recorded are dropped before they are asked about. A
        // profile that does not say its codec at all is asked about: the stream test shows what it is.
        foreach (MediaProfile profile in profiles.DistinctBy(profile => profile.Token, StringComparer.Ordinal).Take(MaxProfiles))
        {
            string token = StreamAddressShape.Name(profile.Token);
            if (!string.IsNullOrWhiteSpace(profile.Encoding) && !IsRecordable(profile.Encoding))
            {
                skipped.Add(new SkippedProfile(token, ProfileSkip.NotRecordableCodec, $"profile {token} reports the video codec {StreamAddressShape.Name(profile.Encoding, 16)}, which is not H.264 or H.265"));
                continue;
            }

            Uri? raw = null;
            try
            {
                raw = await StepAsync(call => client.GetStreamUriAsCameraWroteItAsync(media, profile.Token, call), whole.Token, cancellation).ConfigureAwait(false);
                if (raw.Scheme is not ("rtsp" or "rtsps"))
                {
                    skipped.Add(new SkippedProfile(token, ProfileSkip.NotRtsp, $"the stream address of profile {token} is not an rtsp:// or rtsps:// address: {StreamAddressShape.Of(raw)}"));
                    continue;
                }

                if (raw.Scheme == "rtsps")
                {
                    skipped.Add(new SkippedProfile(token, ProfileSkip.RtspsNotSupported, $"the stream address of profile {token} is an rtsps:// address, which is not supported yet"));
                    continue;
                }

                (Uri address, (string User, string Password)? linkLogin) = TakeLogin(raw, deviceService);
                if (linkLogin is { } taken)
                {
                    // A link with a user name alone is dialled with the ONVIF password.
                    linkLogin = (taken.User, taken.Password.Length == 0 && taken.User.Length > 0 ? password : taken.Password);
                }

                found.Add((profile, address, linkLogin));
            }
            catch (OnvifException error) when (!error.IsLoginRefused && error.Failure != OnvifFailure.Unreachable)
            {
                // A profile without a usable stream is not offered, and the log says which check it failed.
                skipped.Add(Skip(token, error, raw));
            }
        }

        // The login the links carried: the ONVIF login needs no second slot; another one
        // becomes the streams' own login. A camera keeps one stream login, so when profiles carry
        // different ones the most common is kept, and the profiles with another are not offered.
        (string User, string Password) onvifLogin = (userName, password);
        // A profile whose address carries no login is dialled with the ONVIF login, so it counts as having it.
        IGrouping<(string User, string Password), (MediaProfile Profile, Uri Address, (string User, string Password)? Login)>? chosen = found
            .GroupBy(entry => entry.Login ?? onvifLogin)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => group.Key == onvifLogin)
            .FirstOrDefault();
        if (chosen is not null)
        {
            int kept = chosen.Count();
            foreach (var entry in found.ToList())
            {
                if ((entry.Login ?? onvifLogin) != chosen.Key)
                {
                    found.Remove(entry);
                    string token = StreamAddressShape.Name(entry.Profile.Token);
                    skipped.Add(new SkippedProfile(token, ProfileSkip.OtherLogin, $"profile {token} would be dialled with a login unlike that of {kept} other profile(s), and a camera keeps one stream login"));
                }
            }
        }

        foreach (SkippedProfile left in skipped)
        {
            ControlLog.ProfileNotOffered(log, left.Reason, left.Detail);
        }

        if (found.Count == 0)
        {
            bool media2 = false;
            if (skipped.All(left => left.Reason == ProfileSkip.NotRecordableCodec))
            {
                // Only the codec failed: a camera that keeps its H.265 profiles in the second media service says so.
                media2 = await StepAsync(client.GetMedia2ServiceAsync, whole.Token, cancellation).ConfigureAwait(false) is not null;
            }

            throw new OnvifException("The camera offers no H.264 or H.265 profile with an RTSP stream.")
            {
                Failure = OnvifFailure.NoUsableStream,
                Skipped = skipped,
                Media2Offered = media2,
                ProfilesRefused = profilesCheck is not null,
                Check = profilesCheck ?? (profiles.Count == 0 ? "the camera lists no media profiles" : $"none of the camera's {profiles.Count} profile(s) could be used"),
            };
        }

        StreamCredential? streamLogin = chosen is not null && chosen.Key != onvifLogin ? new StreamCredential(chosen.Key.User, chosen.Key.Password) : null;
        return new ReadCamera(
            information,
            [.. found.Select(entry => entry.Profile)],
            found.ToDictionary(entry => entry.Profile.Token, entry => entry.Address, StringComparer.Ordinal))
        {
            StreamLogin = streamLogin,
            Skipped = skipped,
        };
    }

    /// <summary>Why a profile's stream address could not be had, in words that quote no address and no value.</summary>
    private static SkippedProfile Skip(string token, OnvifException error, Uri? raw)
    {
        string shape = raw is null ? string.Empty : $" (address {StreamAddressShape.Of(raw)})";
        return error.Failure switch
        {
            OnvifFailure.StreamAddressHoldsLogin => new SkippedProfile(token, ProfileSkip.LoginInAddress, $"profile {token}: {error.Check ?? "the stream address holds a login that cannot be taken out"}{shape}"),
            OnvifFailure.Fault => new SkippedProfile(token, ProfileSkip.StreamUriRefused, $"GetStreamUri of profile {token} answered Fault {StreamAddressShape.Code(error.FaultCode)}"),
            OnvifFailure.HttpStatus => new SkippedProfile(token, ProfileSkip.StreamUriRefused, $"GetStreamUri of profile {token} answered HTTP {error.HttpStatus}"),
            OnvifFailure.LoginRejected => new SkippedProfile(token, ProfileSkip.StreamUriRefused, $"GetStreamUri of profile {token} answered HTTP 401"),
            OnvifFailure.UnreadableReply => new SkippedProfile(token, ProfileSkip.StreamUriUnreadable, $"the reply to GetStreamUri of profile {token} is not XML"),
            _ => new SkippedProfile(token, ProfileSkip.StreamUriUnreadable, $"profile {token}: {error.Check ?? "GetStreamUri failed (" + error.GetType().Name + ")"}{shape}"),
        };
    }

    /// <summary>
    /// The camera's stream address with its login taken out: the address to keep,
    /// and the login it carried, or null. A login that cannot be taken out (in the path, cut by
    /// a raw '/', '?' or '#', or a placeholder in the camera's own text) is refused. A login in the
    /// path, as Xiongmai-style cameras write it, is taken out like one in the query.
    /// </summary>
    internal static (Uri Address, (string User, string Password)? Login) TakeLogin(Uri raw, Uri deviceService)
    {
        string written = raw.OriginalString;
        if (StreamLogin.MentionsPlaceholder(written))
        {
            throw new OnvifException("The camera's stream address names a login placeholder.")
            {
                Failure = OnvifFailure.StreamAddressHoldsLogin,
                Check = "the stream address contains the text {username} or {password}, which this server keeps for its own placeholders",
            };
        }

        StreamLogin.Taken taken = StreamLogin.Take(written);
        if (taken.Problem != StreamLogin.TakeProblem.None)
        {
            throw new OnvifException("The camera puts its login in the stream address where it cannot be taken out.")
            {
                Failure = OnvifFailure.StreamAddressHoldsLogin,
                Check = taken.Problem == StreamLogin.TakeProblem.Conflict
                    ? "the stream address names two different logins (in its user info, path or query)"
                    : "an @ stands after the host of the stream address, so a / ? or # in a login was not encoded",
            };
        }

        if (!Uri.TryCreate(taken.Address, UriKind.Absolute, out Uri? withoutLogin))
        {
            throw new OnvifException("The stream address is not a valid address once its login is taken out.")
            {
                Failure = OnvifFailure.StreamAddressHoldsLogin,
                Check = "the stream address is not a valid address once its login is taken out",
            };
        }

        Uri address = Bullseye.Control.Onvif.StreamAddress.Clean(withoutLogin, deviceService, placeholdersFromTake: true);

        // Cleaned, it holds no login; if it still did, the media core would refuse to record it.
        if (SecretRedactor.HoldsLogin(address))
        {
            string? name = StreamAddressShape.FirstSecretName(StreamLogin.WithoutPlaceholders(address.OriginalString));
            throw new OnvifException("The camera puts its login in the stream address.")
            {
                Failure = OnvifFailure.StreamAddressHoldsLogin,
                Check = name is null
                    ? "the cleaned stream address still holds a login (user info, or an @ after the host)"
                    : $"the cleaned stream address still has a password parameter `{name}`",
            };
        }

        return (address, taken.HasLogin ? (taken.UserName ?? string.Empty, taken.Password ?? string.Empty) : null);
    }

    /// <summary>H.264 or H.265, however the camera spells it: <c>H.264</c>, <c>h265</c>, <c>HEVC</c>, <c>H.264+</c>, <c>H264 High</c>.</summary>
    public static bool IsRecordable(string? encoding)
    {
        string? spelled = encoding is null ? null : string.Concat(encoding.Where(character => character is not ('.' or '-' or '_' or ' ' or '+' or '/'))).ToUpperInvariant();
        return spelled is not null && (spelled.StartsWith("H264", StringComparison.Ordinal) || spelled.StartsWith("H265", StringComparison.Ordinal) || spelled.StartsWith("HEVC", StringComparison.Ordinal) || spelled == "AVC" || spelled.StartsWith("AVC1", StringComparison.Ordinal));
    }

    /// <summary>One request, bounded by its own limit and by what is left of the whole read.</summary>
    private async Task<T> StepAsync<T>(Func<CancellationToken, Task<T>> step, CancellationToken whole, CancellationToken caller)
    {
        using var call = new CancellationTokenSource(CallLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, whole, call.Token);
        try
        {
            return await step(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!caller.IsCancellationRequested)
        {
            throw new OnvifException("The camera did not answer in time.", error) { Failure = OnvifFailure.Unreachable };
        }
    }
}
