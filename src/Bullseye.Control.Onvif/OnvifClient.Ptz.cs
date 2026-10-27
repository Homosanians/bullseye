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
        // What does not depend on another answer is asked at once (PTZ round 2: on a camera that takes a second and a half a request, the
        // opening was five in a row): the PTZ service and the media service together, then the profiles and the nodes together.
        Task<Uri?> findingService = FindPtzServiceAsync(cancellationToken);
        Task<Uri?> findingMedia = FindMediaServiceAsync(cancellationToken);
        Uri? service;
        try
        {
            service = await findingService.ConfigureAwait(false);
        }
        finally
        {
            // Never left unobserved, whatever the PTZ service's question came to.
            _ = findingMedia.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        if (service is null)
        {
            // No PTZ service: what the media service said does not matter.
            return null;
        }

        Uri media = await findingMedia.ConfigureAwait(false) ?? _deviceService;
        service = OnDeviceService(service);
        Task<string> profilesReply = PostAsync(media, OnvifMessages.GetProfiles, signed: true, cancellationToken);
        Task<string> nodesReply = PostAsync(service, PtzMessages.GetNodes, signed: true, cancellationToken);
        IReadOnlyList<PtzProfile> profiles;
        try
        {
            profiles = PtzMessages.ParsePtzProfiles(await profilesReply.ConfigureAwait(false));
        }
        finally
        {
            _ = nodesReply.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        if (profiles.Count == 0)
        {
            // No profile with PTZ: whatever the nodes said, there is none to drive.
            return null;
        }

        string nodes = await nodesReply.ConfigureAwait(false);

        PtzProfile? profile = profiles.FirstOrDefault(item => item.ProfileToken == preferredProfile) ?? (profiles.Count > 0 ? profiles[0] : null);
        if (profile is null)
        {
            return null;
        }

        PtzNode? node = PtzMessages.ParseNode(nodes, profile.NodeToken);
        return node is null ? null : new OnvifPtz(this, service, profile.ProfileToken, node);
    }

    /// <summary>
    /// Drives a PTZ already opened once through this camera's service, profile and node (PTZ round 2: a session opened again after a pause costs no
    /// request). The first call shows whether the camera is still as it was; a caller that sees it fail opens it from the start.
    /// </summary>
    public OnvifPtz UsePtz(Uri service, string profileToken, PtzNode node) => new(this, OnDeviceService(service), profileToken, node);

    /// <summary>The address of the PTZ service (<c>GetServices</c>, then <c>GetCapabilities</c> for an older camera); null when it has none.</summary>
    private async Task<Uri?> FindPtzServiceAsync(CancellationToken cancellationToken)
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

        return service;
    }
}
