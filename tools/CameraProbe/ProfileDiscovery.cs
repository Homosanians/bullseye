using System.Globalization;
using Bullseye.Control.Onvif;

namespace Bullseye.Tools.CameraProbe;

/// <summary>The profiles a camera lists, where they were found, and what was met on the way, in the probe's own fixed words.</summary>
public sealed record ProfilesFound(IReadOnlyList<MediaProfile> Profiles, bool FromSecondService, IReadOnlyList<string> Notes);

/// <summary>
/// Finds a camera's profiles the way the product reaches a camera: the first media service, and the second when the
/// first lists none (a camera that keeps its profiles there). Nothing the camera said is repeated: a failure is
/// named by its kind, and a number.
/// </summary>
public static class ProfileDiscovery
{
    public static async Task<ProfilesFound> FindAsync(OnvifClient client, Uri media, Uri? media2, bool mediaNamedByCamera, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(media);
        var notes = new List<string>();
        if (!mediaNamedByCamera)
        {
            notes.Add("the camera names no media service in GetCapabilities, so its device service was asked");
        }

        try
        {
            IReadOnlyList<MediaProfile> first = await client.GetProfilesAsync(media, cancellation).ConfigureAwait(false);
            if (first.Count > 0)
            {
                return new ProfilesFound(first, false, notes);
            }

            notes.Add("the first media service answered GetProfiles with an empty list");
        }
        catch (OnvifException error) when (!cancellation.IsCancellationRequested)
        {
            notes.Add($"the first media service: {Why(error)}");
        }

        if (media2 is null)
        {
            notes.Add("GetServices lists no second media service");
            return new ProfilesFound([], false, notes);
        }

        try
        {
            IReadOnlyList<MediaProfile> second = await client.GetMedia2ProfilesAsync(media2, cancellation).ConfigureAwait(false);
            if (second.Count > 0)
            {
                return new ProfilesFound(second, true, notes);
            }

            notes.Add("the second media service answered GetProfiles with an empty list");
        }
        catch (OnvifException error) when (!cancellation.IsCancellationRequested)
        {
            notes.Add($"the second media service: {Why(error)}");
        }

        return new ProfilesFound([], false, notes);
    }

    private static string Why(OnvifException error) => error.IsLoginRefused
        ? "the login was refused"
        : error.Failure switch
        {
            OnvifFailure.Fault => "refused GetProfiles (a SOAP fault)",
            OnvifFailure.HttpStatus => string.Create(CultureInfo.InvariantCulture, $"answered HTTP {error.HttpStatus}"),
            OnvifFailure.UnreadableReply => "its reply could not be read",
            OnvifFailure.Unreachable => "could not be reached",
            _ => "its reply could not be used",
        };
}
