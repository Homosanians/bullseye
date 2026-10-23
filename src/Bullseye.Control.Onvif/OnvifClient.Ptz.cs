namespace Bullseye.Control.Onvif;

public sealed partial class OnvifClient
{
    /// <summary>Sends a signed request to a service this client reached by its pinned address. For the PTZ driver.</summary>
    internal Task<string> CallAsync(Uri service, string body, CancellationToken cancellationToken) =>
        PostAsync(service, body, signed: true, cancellationToken);

    /// <summary>
    /// Opens the camera's PTZ: finds the PTZ service (<c>GetServices</c>, then <c>GetCapabilities</c> for an older camera), the
    /// profile to drive it through (<paramref name="preferredProfile"/> when it has a PTZ configuration, else the first that has
    /// one) and the node with its spaces. Null when the camera has no PTZ service, no profile with a PTZ configuration, or no
    /// node. A refused login and an unreachable camera are thrown, never taken for "no PTZ".
    /// </summary>
    public async Task<OnvifPtz?> OpenPtzAsync(string? preferredProfile, CancellationToken cancellationToken)
    {
        Uri? service = null;
        try
        {
            string services = await PostAsync(_deviceService, OnvifMessages.GetServices, signed: true, cancellationToken).ConfigureAwait(false);
            service = OnvifMessages.ParseServiceAddress(services, PtzMessages.PtzWsdl);
        }
        catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus && !error.IsLoginRefused)
        {
            // An older camera has no GetServices.
        }

        if (service is null)
        {
            try
            {
                string capabilities = await PostAsync(_deviceService, PtzMessages.GetPtzCapabilities, signed: true, cancellationToken).ConfigureAwait(false);
                service = PtzMessages.ParsePtzCapabilityAddress(capabilities);
            }
            catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus && !error.IsLoginRefused)
            {
                // A camera that refuses the question has no PTZ to ask about.
            }
        }

        if (service is null)
        {
            return null;
        }

        service = OnDeviceService(service);
        Uri media = await FindMediaServiceAsync(cancellationToken).ConfigureAwait(false) ?? _deviceService;
        IReadOnlyList<PtzProfile> profiles = PtzMessages.ParsePtzProfiles(
            await PostAsync(media, OnvifMessages.GetProfiles, signed: true, cancellationToken).ConfigureAwait(false));
        PtzProfile? profile = profiles.FirstOrDefault(item => item.ProfileToken == preferredProfile) ?? (profiles.Count > 0 ? profiles[0] : null);
        if (profile is null)
        {
            return null;
        }

        PtzNode? node = PtzMessages.ParseNode(
            await PostAsync(service, PtzMessages.GetNodes, signed: true, cancellationToken).ConfigureAwait(false),
            profile.NodeToken);
        return node is null ? null : new OnvifPtz(this, service, profile.ProfileToken, node);
    }
}
