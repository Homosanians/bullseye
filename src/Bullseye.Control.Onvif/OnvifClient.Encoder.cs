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
            string reply = await PostAsync(
                service,
                $"<GetVideoEncoderConfigurations xmlns=\"{Media2Namespace}\"><ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></GetVideoEncoderConfigurations>",
                signed: true,
                cancellationToken).ConfigureAwait(false);
            return OnvifMessages.TryParse(reply)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Configurations")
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

    private static OnvifException NoEncoder() => new("The camera lists no video encoder for this profile.")
    {
        Failure = OnvifFailure.Other,
        Check = "the profile has no video encoder configuration",
    };
}
