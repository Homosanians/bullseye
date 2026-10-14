using Bullseye.Control.Onvif;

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

    public override string ToString() => nameof(ReadCamera);
}

/// <summary>
/// The wizard's ONVIF steps in order: read the camera's clock (which needs no login, and without
/// which a login fails on a camera whose clock is off), then log in and read. Throws
/// <see cref="OnvifException"/>, whose members say which problem the API answers with; its message
/// is never shown. Every request is bounded by <see cref="CallLimit"/>, and a whole read by
/// <see cref="ReadLimit"/>, both on the injected clock; running out is <see cref="OnvifFailure.Unreachable"/>.
/// </summary>
public sealed class OnvifCameraReader(OnvifConnector connect, TimeProvider time, ILoggerFactory loggers)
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

    public async Task<ReadCamera> ReadAsync(Uri deviceService, string userName, string password, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        using HttpClient http = CameraNetwork.Client(connect(deviceService));
        var client = new OnvifClient(http, deviceService, time, loggers.CreateLogger<OnvifClient>());
        using var whole = new CancellationTokenSource(ReadLimit, time);
        await StepAsync(client.SyncClockAsync, whole.Token, cancellation).ConfigureAwait(false);
        client.SetCredentials(userName, password);
        DeviceInformation information = await StepAsync(client.GetDeviceInformationAsync, whole.Token, cancellation).ConfigureAwait(false);
        Uri media = await StepAsync(client.GetMediaServiceAsync, whole.Token, cancellation).ConfigureAwait(false);
        IReadOnlyList<MediaProfile> profiles = await StepAsync(token => client.GetProfilesAsync(media, token), whole.Token, cancellation).ConfigureAwait(false);

        var addresses = new Dictionary<string, Uri>(StringComparer.Ordinal);
        var usable = new List<MediaProfile>();

        // A JPEG snapshot profile gets a stream address that looks valid and ties with the sub stream
        // by pixels, so profiles that cannot be recorded are dropped before they are asked about.
        foreach (MediaProfile profile in profiles.Where(profile => IsRecordable(profile.Encoding)).DistinctBy(profile => profile.Token, StringComparer.Ordinal).Take(MaxProfiles))
        {
            try
            {
                Uri address = await StepAsync(token => client.GetStreamUriAsync(media, profile.Token, token), whole.Token, cancellation).ConfigureAwait(false);

                // Cleaned, it holds no login; if it still did, the media core would refuse to record it.
                if (Bullseye.Diagnostics.SecretRedactor.HoldsLogin(address))
                {
                    throw new OnvifException("The camera puts its login in the stream address.") { Failure = OnvifFailure.StreamAddressHoldsLogin };
                }

                addresses[profile.Token] = address;
                usable.Add(profile);
            }
            catch (OnvifException error) when (!error.IsLoginRefused && error.Failure is not (OnvifFailure.Unreachable or OnvifFailure.StreamAddressHoldsLogin))
            {
                // A profile without a usable stream is not offered.
            }
        }

        return usable.Count > 0
            ? new ReadCamera(information, usable, addresses)
            : throw new OnvifException("The camera offers no H.264 or H.265 profile with an RTSP stream.");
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
