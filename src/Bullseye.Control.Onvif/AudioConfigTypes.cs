namespace Bullseye.Control.Onvif;

/// <summary>One audio input of a camera (a microphone or a line in): its ONVIF token and how many channels it has.</summary>
public sealed record AudioSourceInfo(string Token, int Channels);

/// <summary>One audio output of a camera (a speaker or a line out), by its ONVIF token: what talk plays on.</summary>
public sealed record AudioOutputInfo(string Token);

/// <summary>One audio decoder configuration of a camera (what talk's sound is decoded with), by its ONVIF token and name.</summary>
public sealed record AudioDecoderInfo(string Token, string Name);

/// <summary>
/// What an audio encoder is set to, or what is asked of it. <paramref name="Encoding"/> is <c>AAC</c>, <c>G711</c>,
/// <c>G726</c> or <c>OPUS</c> (the second media service's names are mapped: MP4A-LATM and MPEG4-GENERIC to AAC, PCMU
/// and PCMA to G711), or null when the camera names another. As a request, a null member means "leave it as it is".
/// </summary>
public sealed record AudioEncoderSettings(string? Encoding, int? SampleRateKhz, int? BitrateKbps);

/// <summary>What a profile's audio encoder can be set to: the encodings this box knows, in the camera's order.</summary>
public sealed record AudioEncoderOptions(IReadOnlyList<AudioEncodingOption> Encodings)
{
    public AudioEncodingOption? For(string? encoding) =>
        Encodings.FirstOrDefault(option => string.Equals(option.Encoding, encoding, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One encoding a camera offers, with the sample rates (kHz) and bitrates (kbit/s) it lists for it; an empty list is one the camera did not give.</summary>
public sealed record AudioEncodingOption(string Encoding, IReadOnlyList<int> SampleRatesKhz, IReadOnlyList<int> BitratesKbps);

/// <summary>Reads and sets a profile's audio encoder over ONVIF. The members never log or show a login.</summary>
public interface IAudioConfig
{
    /// <summary>The camera's audio inputs; empty when it has none.</summary>
    Task<IReadOnlyList<AudioSourceInfo>> GetSourcesAsync(CancellationToken cancellationToken);

    /// <summary>The profile's audio encoder, or null when the profile has none (state Off).</summary>
    Task<AudioEncoderSettings?> GetCurrentAsync(string profileToken, CancellationToken cancellationToken);

    /// <summary>What the profile's audio encoder can be set to; empty when the camera gives no option this box knows.</summary>
    Task<AudioEncoderOptions> GetOptionsAsync(string profileToken, CancellationToken cancellationToken);

    /// <summary>Sets, persists, reads back. Null when the read-back failed.</summary>
    Task<AudioEncoderSettings?> ApplyAsync(string profileToken, AudioEncoderSettings wanted, CancellationToken cancellationToken);

    /// <summary>Adds a compatible audio source and encoder configuration to the profile (Media1 AddAudio…; Media2 AddConfiguration).</summary>
    Task<bool> TurnOnAsync(string profileToken, CancellationToken cancellationToken);

    /// <summary>True when the camera has an audio encoder configuration it would let the profile take (what <see cref="TurnOnAsync"/> adds).</summary>
    Task<bool> CanTurnOnAsync(string profileToken, CancellationToken cancellationToken);
}
