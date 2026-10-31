using System.Security;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

public sealed partial class OnvifClient
{
    /// <summary>The first media service's <c>GetAudioSources</c>, as the camera wrote it.</summary>
    public Task<string> GetAudioSourcesReplyAsync(Uri mediaService, CancellationToken cancellationToken) =>
        PostAsync(mediaService, $"<GetAudioSources xmlns=\"{MediaNamespace}\"/>", signed: true, cancellationToken);

    /// <summary>The second media service's <c>GetAudioSourceConfigurations</c> (every one the camera has), as the camera wrote it.</summary>
    public Task<string> GetAudioSourceConfigurationsReplyAsync(Uri media2Service, CancellationToken cancellationToken) =>
        PostAsync(media2Service, $"<GetAudioSourceConfigurations xmlns=\"{Media2Namespace}\"/>", signed: true, cancellationToken);

    /// <summary>
    /// The camera's audio outputs, from the first media service's <c>GetAudioOutputs</c>: empty when it has none. A camera that does not
    /// know the call answers a fault (<see cref="OnvifException"/>), which says nothing of whether it has one.
    /// </summary>
    public async Task<IReadOnlyList<AudioOutputInfo>> GetAudioOutputsAsync(Uri mediaService, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(mediaService, $"<GetAudioOutputs xmlns=\"{MediaNamespace}\"/>", signed: true, cancellationToken).ConfigureAwait(false);
        return [.. TokensOf(reply, "AudioOutputs").Select(element => new AudioOutputInfo(element.Attribute("token")!.Value))];
    }

    /// <summary>
    /// The camera's audio decoder configurations, from the first media service's <c>GetAudioDecoderConfigurations</c>: empty when it
    /// has none. A camera that does not know the call answers a fault (<see cref="OnvifException"/>).
    /// </summary>
    public async Task<IReadOnlyList<AudioDecoderInfo>> GetAudioDecoderConfigurationsAsync(Uri mediaService, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(mediaService, $"<GetAudioDecoderConfigurations xmlns=\"{MediaNamespace}\"/>", signed: true, cancellationToken).ConfigureAwait(false);
        return [.. TokensOf(reply, "Configurations").Select(element => new AudioDecoderInfo(
            element.Attribute("token")!.Value,
            element.Elements().FirstOrDefault(child => child.Name.LocalName == "Name")?.Value ?? string.Empty))];
    }

    /// <summary>The elements of a reply named <paramref name="localName"/> that carry a token.</summary>
    private static IEnumerable<XElement> TokensOf(string reply, string localName) =>
        (OnvifMessages.TryParse(reply)?.Descendants() ?? [])
            .Where(element => element.Name.LocalName == localName && element.Attribute("token")?.Value is { Length: > 0 });

    /// <summary>What a profile's audio encoder can be set to, as the camera wrote it.</summary>
    public Task<string> GetAudioEncoderOptionsReplyAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken) =>
        PostAsync(
            service,
            $"<GetAudioEncoderConfigurationOptions xmlns=\"{(media2 ? Media2Namespace : MediaNamespace)}\"><ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></GetAudioEncoderConfigurationOptions>",
            signed: true,
            cancellationToken);

    /// <summary>
    /// The tokens of the audio source and the audio encoder configurations a profile itself holds, from the profile list of the same
    /// media service; each null when the profile names none. Asked afresh each time, so a write can check its target.
    /// </summary>
    public async Task<(string? Source, string? Encoder)> GetOwnAudioTokensAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        XElement? profile = await ProfileElementAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false);
        return (
            profile?.Descendants().FirstOrDefault(element => element.Name.LocalName is "AudioSource" or "AudioSourceConfiguration")?.Attribute("token")?.Value,
            profile?.Descendants().FirstOrDefault(element => element.Name.LocalName is "AudioEncoder" or "AudioEncoderConfiguration")?.Attribute("token")?.Value);
    }

    /// <summary>
    /// A profile's audio encoder configuration exactly as the camera wrote it, or null when the profile has none: from the profile's own
    /// listing on the first media service; on the second, the configuration of <c>GetAudioEncoderConfigurations</c> whose token is the one
    /// the profile names (a camera may list every configuration, or those compatible with the profile, and only the profile's own is its).
    /// </summary>
    public async Task<XElement?> GetAudioEncoderConfigurationAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        if (!media2)
        {
            XElement? profile = await ProfileElementAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false);
            return profile?.Elements().FirstOrDefault(element => element.Name.LocalName == "AudioEncoderConfiguration");
        }

        (_, string? own) = await GetOwnAudioTokensAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false);
        if (own is null)
        {
            return null;
        }

        return (await ListAudioEncoderConfigurationsAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(element => element.Attribute("token")?.Value == own)
            ?? throw NoAudioEncoder();
    }

    /// <summary>
    /// Sets an audio encoder configuration to <paramref name="configuration"/>, a whole configuration as
    /// <see cref="GetAudioEncoderConfigurationAsync"/> gave it, changed. The first media service is told to keep it (ForcePersistence).
    /// </summary>
    public async Task SetAudioEncoderConfigurationAsync(Uri service, bool media2, XElement configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        XNamespace ns = media2 ? Media2Namespace : MediaNamespace;
        var wrapped = new XElement(ns + "Configuration", configuration.Attributes(), configuration.Elements());
        var request = new XElement(ns + "SetAudioEncoderConfiguration", wrapped);
        if (!media2)
        {
            request.Add(new XElement(ns + "ForcePersistence", "true"));
        }

        await PostAsync(service, request.ToString(SaveOptions.DisableFormatting), signed: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The tokens of the audio source and audio encoder configurations the camera would let the profile take: the first media service's
    /// <c>GetCompatible…</c>, the second's <c>Get…Configurations</c> for the profile.
    /// </summary>
    public async Task<(IReadOnlyList<string> Sources, IReadOnlyList<string> Encoders)> GetCompatibleAudioTokensAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        string ns = media2 ? Media2Namespace : MediaNamespace;
        string token = SecurityElement.Escape(profileToken);
        string sources = await PostAsync(
            service,
            media2 ? $"<GetAudioSourceConfigurations xmlns=\"{ns}\"><ProfileToken>{token}</ProfileToken></GetAudioSourceConfigurations>" : $"<GetCompatibleAudioSourceConfigurations xmlns=\"{ns}\"><ProfileToken>{token}</ProfileToken></GetCompatibleAudioSourceConfigurations>",
            signed: true,
            cancellationToken).ConfigureAwait(false);
        string encoders = await PostAsync(
            service,
            media2 ? $"<GetAudioEncoderConfigurations xmlns=\"{ns}\"><ProfileToken>{token}</ProfileToken></GetAudioEncoderConfigurations>" : $"<GetCompatibleAudioEncoderConfigurations xmlns=\"{ns}\"><ProfileToken>{token}</ProfileToken></GetCompatibleAudioEncoderConfigurations>",
            signed: true,
            cancellationToken).ConfigureAwait(false);
        return (Tokens(sources), Tokens(encoders));
    }

    /// <summary>Adds an audio source configuration (when one is given) and an audio encoder configuration to a profile.</summary>
    public async Task AddAudioAsync(Uri service, bool media2, string profileToken, string? sourceToken, string encoderToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encoderToken);
        string token = SecurityElement.Escape(profileToken);
        if (media2)
        {
            string source = sourceToken is null ? string.Empty : $"<Configuration><Type>AudioSource</Type><Token>{SecurityElement.Escape(sourceToken)}</Token></Configuration>";
            await PostAsync(
                service,
                $"<AddConfiguration xmlns=\"{Media2Namespace}\"><ProfileToken>{token}</ProfileToken>{source}<Configuration><Type>AudioEncoder</Type><Token>{SecurityElement.Escape(encoderToken)}</Token></Configuration></AddConfiguration>",
                signed: true,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (sourceToken is not null)
        {
            await PostAsync(
                service,
                $"<AddAudioSourceConfiguration xmlns=\"{MediaNamespace}\"><ProfileToken>{token}</ProfileToken><ConfigurationToken>{SecurityElement.Escape(sourceToken)}</ConfigurationToken></AddAudioSourceConfiguration>",
                signed: true,
                cancellationToken).ConfigureAwait(false);
        }

        await PostAsync(
            service,
            $"<AddAudioEncoderConfiguration xmlns=\"{MediaNamespace}\"><ProfileToken>{token}</ProfileToken><ConfigurationToken>{SecurityElement.Escape(encoderToken)}</ConfigurationToken></AddAudioEncoderConfiguration>",
            signed: true,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<XElement>> ListAudioEncoderConfigurationsAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(
            service,
            $"<GetAudioEncoderConfigurations xmlns=\"{(media2 ? Media2Namespace : MediaNamespace)}\"><ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></GetAudioEncoderConfigurations>",
            signed: true,
            cancellationToken).ConfigureAwait(false);
        return [.. OnvifMessages.TryParse(reply)?.Descendants().Where(element => element.Name.LocalName == "Configurations") ?? []];
    }

    /// <summary>A profile as its media service lists it (with its audio configurations), or null when it is not listed.</summary>
    private async Task<XElement?> ProfileElementAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        string reply = await PostAsync(
            service,
            media2 ? $"<GetProfiles xmlns=\"{Media2Namespace}\"><Type>AudioSource</Type><Type>AudioEncoder</Type></GetProfiles>" : OnvifMessages.GetProfiles,
            signed: true,
            cancellationToken).ConfigureAwait(false);
        return OnvifMessages.TryParse(reply)?.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "Profiles" && element.Attribute("token")?.Value == profileToken);
    }

    private static string[] Tokens(string reply) =>
        [.. (OnvifMessages.TryParse(reply)?.Descendants() ?? [])
            .Where(element => element.Name.LocalName == "Configurations")
            .Select(element => element.Attribute("token")?.Value)
            .OfType<string>()
            .Where(token => token.Length > 0)
            .Distinct(StringComparer.Ordinal)];

    internal static OnvifException NoAudioEncoder() => new("The camera does not list the audio encoder this profile names.")
    {
        Failure = OnvifFailure.Other,
        Check = "the profile's audio encoder configuration is not listed",
    };
}
