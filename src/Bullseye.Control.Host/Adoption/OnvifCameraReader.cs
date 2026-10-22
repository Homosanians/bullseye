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
        IReadOnlyList<MediaProfile> profiles = await StepAsync(token => client.GetProfilesAsync(media, token), whole.Token, cancellation).ConfigureAwait(false);

        var addresses = new Dictionary<string, Uri>(StringComparer.Ordinal);
        var usable = new List<MediaProfile>();
        var linkLogins = new HashSet<(string User, string Password)>();

        // A JPEG snapshot profile gets a stream address that looks valid and ties with the sub stream
        // by pixels, so profiles that cannot be recorded are dropped before they are asked about.
        foreach (MediaProfile profile in profiles.Where(profile => IsRecordable(profile.Encoding)).DistinctBy(profile => profile.Token, StringComparer.Ordinal).Take(MaxProfiles))
        {
            try
            {
                Uri raw = await StepAsync(token => client.GetStreamUriAsCameraWroteItAsync(media, profile.Token, token), whole.Token, cancellation).ConfigureAwait(false);
                (Uri address, (string User, string Password)? linkLogin) = TakeLogin(raw, deviceService);
                if (linkLogin is { } found)
                {
                    // A link with a user name alone is dialled with the ONVIF password.
                    linkLogins.Add((found.User, found.Password.Length == 0 && found.User.Length > 0 ? password : found.Password));
                }

                addresses[profile.Token] = address;
                usable.Add(profile);
            }
            catch (OnvifException error) when (!error.IsLoginRefused && error.Failure is not (OnvifFailure.Unreachable or OnvifFailure.StreamAddressHoldsLogin))
            {
                // A profile without a usable stream is not offered.
            }
        }

        if (usable.Count == 0)
        {
            throw new OnvifException("The camera offers no H.264 or H.265 profile with an RTSP stream.");
        }

        // The login the links carried: the ONVIF login needs no second slot; another
        // one becomes the streams' own login; two different ones cannot be held.
        linkLogins.Remove((userName, password));
        if (linkLogins.Count > 1)
        {
            throw new OnvifException("The camera's stream addresses carry different logins.") { Failure = OnvifFailure.StreamAddressHoldsLogin };
        }

        StreamCredential? streamLogin = linkLogins.Count == 1 ? new StreamCredential(linkLogins.First().User, linkLogins.First().Password) : null;
        return new ReadCamera(information, usable, addresses) { StreamLogin = streamLogin };
    }

    /// <summary>
    /// The camera's stream address with its login taken out: the address to keep,
    /// and the login it carried, or null. A login that cannot be taken out (in the path, cut by
    /// a raw '/', '?' or '#', or a placeholder in the camera's own text) is refused.
    /// </summary>
    private static (Uri Address, (string User, string Password)? Login) TakeLogin(Uri raw, Uri deviceService)
    {
        string written = raw.OriginalString;
        if (StreamLogin.MentionsPlaceholder(written))
        {
            throw new OnvifException("The camera's stream address names a login placeholder.") { Failure = OnvifFailure.StreamAddressHoldsLogin };
        }

        StreamLogin.Taken taken = StreamLogin.Take(written);
        if (taken.Problem != StreamLogin.TakeProblem.None || !Uri.TryCreate(taken.Address, UriKind.Absolute, out Uri? withoutLogin))
        {
            throw new OnvifException("The camera puts its login in the stream address where it cannot be taken out.") { Failure = OnvifFailure.StreamAddressHoldsLogin };
        }

        Uri address = Bullseye.Control.Onvif.StreamAddress.Clean(withoutLogin, deviceService, placeholdersFromTake: true);

        // Cleaned, it holds no login; if it still did, the media core would refuse to record it.
        if (SecretRedactor.HoldsLogin(address))
        {
            throw new OnvifException("The camera puts its login in the stream address.") { Failure = OnvifFailure.StreamAddressHoldsLogin };
        }

        return (address, taken.HasLogin ? (taken.UserName ?? string.Empty, taken.Password ?? string.Empty) : null);
    }

    /// <summary>H.264 or H.265, however the camera spells it.</summary>
    public static bool IsRecordable(string? encoding) =>
        encoding?.Replace(".", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant() is "H264" or "H265" or "HEVC" or "AVC";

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
