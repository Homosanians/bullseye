using System.Security;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

public sealed partial class OnvifClient
{
    private const string MediaNamespace = "http://www.onvif.org/ver10/media/wsdl";
    private const string Media2Namespace = "http://www.onvif.org/ver20/media/wsdl";

    /// <summary>
    /// What a profile's encoder can be set to, from one media service. Empty when the camera gives no H.264
    /// or H.265 option. Throws <see cref="OnvifException"/> when the camera refuses or does not answer.
    /// </summary>
    public async Task<EncoderCapabilities> GetEncoderCapabilitiesAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken) =>
        EncoderXml.ParseCapabilities(
            await PostAsync(service, OnvifMessages.GetVideoEncoderConfigurationOptions(profileToken, media2), signed: true, cancellationToken).ConfigureAwait(false),
            media2);

    /// <summary>
    /// A profile's video encoder configuration exactly as the camera wrote it: from the profile's own listing on
    /// the first media service, from <c>GetVideoEncoderConfigurations</c> on the second.
    /// </summary>
    public async Task<XElement> GetEncoderConfigurationAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        if (media2)
        {
            // Some cameras ignore the profile and list every encoder configuration they have, or only the first or
            // active one. Whatever comes back is another stream's (the main stream's, usually) unless its token is the
            // one the profile itself names, and reading it would show, and later set, its values on this stream.
            // So the profile is asked first, and only the configuration with its token is taken; none otherwise.
            string wanted = await GetOwnEncoderTokenAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false) ?? throw NoEncoder();
            return (await ListEncoderConfigurationsAsync(service, profileToken, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(element => element.Attribute("token")?.Value == wanted)
                ?? throw NoEncoder();
        }

        string profiles = await PostAsync(service, OnvifMessages.GetProfiles, signed: true, cancellationToken).ConfigureAwait(false);
        return OnvifMessages.TryParse(profiles)?.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "Profiles" && element.Attribute("token")?.Value == profileToken)?
                .Elements().FirstOrDefault(element => element.Name.LocalName == "VideoEncoderConfiguration")
            ?? throw NoEncoder();
    }

    /// <summary>
    /// Sets a profile's video encoder to <paramref name="configuration"/>, which is a whole configuration as
    /// <see cref="GetEncoderConfigurationAsync"/> gave it, changed. The first media service is told to keep it
    /// across a restart (ForcePersistence); the second always does.
    /// </summary>
    public async Task SetEncoderConfigurationAsync(Uri service, bool media2, XElement configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        XNamespace ns = media2 ? Media2Namespace : MediaNamespace;
        var wrapped = new XElement(ns + "Configuration", configuration.Attributes(), configuration.Elements());
        var request = new XElement(ns + "SetVideoEncoderConfiguration", wrapped);
        if (!media2)
        {
            request.Add(new XElement(ns + "ForcePersistence", "true"));
        }

        await PostAsync(service, request.ToString(SaveOptions.DisableFormatting), signed: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Every configuration the second media service lists when asked for those of one profile: one on a camera that
    /// honours the filter, more (or another stream's) on one that does not. As the camera wrote them.
    /// </summary>
    public async Task<IReadOnlyList<XElement>> ListEncoderConfigurationsAsync(Uri media2Service, string profileToken, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(
            media2Service,
            $"<GetVideoEncoderConfigurations xmlns=\"{Media2Namespace}\"><ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></GetVideoEncoderConfigurations>",
            signed: true,
            cancellationToken).ConfigureAwait(false);
        return [.. OnvifMessages.TryParse(reply)?.Descendants().Where(element => element.Name.LocalName == "Configurations") ?? []];
    }

    /// <summary>The profiles the second media service lists (token and name only), for a camera whose first media service lists none.</summary>
    public async Task<IReadOnlyList<MediaProfile>> GetMedia2ProfilesAsync(Uri media2Service, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(
            media2Service,
            $"<GetProfiles xmlns=\"{Media2Namespace}\"><Type>VideoEncoder</Type></GetProfiles>",
            signed: true,
            cancellationToken).ConfigureAwait(false);
        return [.. OnvifMessages.TryParse(reply)?.Descendants()
            .Where(element => element.Name.LocalName == "Profiles" && !string.IsNullOrEmpty(element.Attribute("token")?.Value))
            .Select(element => new MediaProfile(
                element.Attribute("token")!.Value,
                element.Elements().FirstOrDefault(child => child.Name.LocalName == "Name")?.Value ?? string.Empty,
                null,
                null,
                null)) ?? []];
    }

    /// <summary>
    /// The token of the video encoder configuration a profile itself holds, from the profile list of the same media
    /// service; null when the profile names none. Asked afresh each time, so that a write can check its target
    /// independently of the read that chose it.
    /// </summary>
    public async Task<string?> GetOwnEncoderTokenAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(
            service,
            media2 ? $"<GetProfiles xmlns=\"{Media2Namespace}\"><Type>VideoEncoder</Type></GetProfiles>" : OnvifMessages.GetProfiles,
            signed: true,
            cancellationToken).ConfigureAwait(false);
        return OnvifMessages.TryParse(reply)?.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "Profiles" && element.Attribute("token")?.Value == profileToken)?
            .Descendants().FirstOrDefault(element => element.Name.LocalName is "VideoEncoder" or "VideoEncoderConfiguration")?
            .Attribute("token")?.Value;
    }

    internal static OnvifException NoEncoder() => new("The camera lists no video encoder for this profile.")
    {
        Failure = OnvifFailure.Other,
        Check = "the profile has no video encoder configuration",
    };
}
