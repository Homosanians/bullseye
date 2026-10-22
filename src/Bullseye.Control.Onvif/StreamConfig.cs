namespace Bullseye.Control.Onvif;

/// <summary>
/// <see cref="IStreamConfig"/> over ONVIF, for one camera. The second media service is used for
/// everything when it gives encoder options (it alone knows H.265), the first otherwise; the choice is
/// made once and kept, so options, reads and sets always go to the same service. Built for one request:
/// it holds the client, which holds the login.
/// </summary>
public sealed class StreamConfig(OnvifClient client, Uri mediaService, Uri? media2Service) : IStreamConfig
{
    private EncoderCapabilities? _options;

    public async Task<EncoderCapabilities> GetOptionsAsync(string profileToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(profileToken);
        if (_options is not null)
        {
            return _options;
        }

        if (media2Service is not null)
        {
            try
            {
                EncoderCapabilities second = await client.GetEncoderCapabilitiesAsync(media2Service, media2: true, profileToken, cancellationToken).ConfigureAwait(false);
                if (second.Codecs.Count > 0)
                {
                    return _options = second;
                }
            }
            catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply && !error.IsLoginRefused)
            {
                // A camera that lists a second media service and does not serve it: the first one it is.
            }
        }

        return _options = await client.GetEncoderCapabilitiesAsync(mediaService, media2: false, profileToken, cancellationToken).ConfigureAwait(false);
    }

    public async Task<EncoderSettings> GetCurrentAsync(string profileToken, CancellationToken cancellationToken)
    {
        (Uri service, bool media2) = await ServiceAsync(profileToken, cancellationToken).ConfigureAwait(false);
        return EncoderXml.Read(await client.GetEncoderConfigurationAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false), media2);
    }

    public async Task<EncoderSettings?> ApplyAsync(string profileToken, EncoderSettings wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        (Uri service, bool media2) = await ServiceAsync(profileToken, cancellationToken).ConfigureAwait(false);

        // The whole configuration is read, changed in the members asked for, and set: a set that
        // names only some members would reset the rest on many cameras.
        var configuration = await client.GetEncoderConfigurationAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false);
        await client.SetEncoderConfigurationAsync(service, media2, EncoderXml.Patch(configuration, wanted, media2), cancellationToken).ConfigureAwait(false);
        try
        {
            return EncoderXml.Read(await client.GetEncoderConfigurationAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false), media2);
        }
        catch (OnvifException) when (!cancellationToken.IsCancellationRequested)
        {
            // The set went through. What the camera holds now is not known, and the caller says so.
            return null;
        }
    }

    private async Task<(Uri Service, bool Media2)> ServiceAsync(string profileToken, CancellationToken cancellationToken)
    {
        EncoderCapabilities options = await GetOptionsAsync(profileToken, cancellationToken).ConfigureAwait(false);
        return options.Media2 && media2Service is not null ? (media2Service, true) : (mediaService, false);
    }
}
