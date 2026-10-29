namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// One audio encoding a simulated camera offers: its first media service name (AAC, G711, G726), the name its second media service
/// uses (MP4A-LATM, PCMA, G726, …), and the sample rates (kHz) and bitrates (kbit/s) it lists.
/// </summary>
public sealed record SimulatedAudioOption(string Encoding, string Media2Name, IReadOnlyList<int> SampleRatesKhz, IReadOnlyList<int> BitratesKbps);

/// <summary>What a profile's audio encoder holds: an encoding of the camera's options (first media service name), a sample rate and a bitrate.</summary>
public sealed record SimulatedAudioSetting(string Encoding, int SampleRateKhz, int BitrateKbps);

/// <summary>
/// A simulated camera's audio input and audio encoders. A camera without one (<see cref="SimulatedCamera.Audio"/> null) has no audio
/// source. Each profile has an audio encoder configuration of its own (<c>aenc_{profile}</c>) that it holds at start when
/// <see cref="Initial"/> names the profile (audio on), and can be given (Add…) otherwise (audio off). Settings are kept per responder.
/// </summary>
public sealed record SimulatedAudio(IReadOnlyList<SimulatedAudioOption> Options)
{
    /// <summary>How many channels the input has.</summary>
    public int Channels { get; init; } = 1;

    /// <summary>What each profile's encoder holds at start; a profile not named here has no audio encoder (off).</summary>
    public IReadOnlyDictionary<string, SimulatedAudioSetting> Initial { get; init; } = new Dictionary<string, SimulatedAudioSetting>(StringComparer.Ordinal);

    /// <summary>
    /// The RTSP path a profile's stream address names while its encoder holds an encoding (<c>"main:AAC"</c>), for the encodings the
    /// simulator streams on another path than the profile's own: a camera's stream carries what its encoder is set to.
    /// </summary>
    public IReadOnlyDictionary<string, string> Paths { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The option of an encoding as either media service names it, or null.</summary>
    public SimulatedAudioOption? Option(string? name) =>
        Options.FirstOrDefault(option => string.Equals(option.Encoding, name, StringComparison.OrdinalIgnoreCase) || string.Equals(option.Media2Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A setting for an encoder that has none yet: the first choices of the first option.</summary>
    public SimulatedAudioSetting Default => new(Options[0].Encoding, Options[0].SampleRatesKhz[0], Options[0].BitratesKbps[0]);

    private static readonly SimulatedAudioOption G711 = new("G711", "PCMA", [8], [64]);

    /// <summary>cam1: G.711 A-law on the main stream (as its RTSP stream carries), AAC offered; the sub stream has no audio encoder.</summary>
    public static SimulatedAudio Cam1 { get; } = new([G711, new SimulatedAudioOption("AAC", "MP4A-LATM", [16, 32], [32, 64])])
    {
        Initial = new Dictionary<string, SimulatedAudioSetting>(StringComparer.Ordinal) { ["main"] = new("G711", 8, 64) },
        Paths = new Dictionary<string, string>(StringComparer.Ordinal) { ["main:AAC"] = "cam1/main-aac" },
    };

    /// <summary>cam2: AAC at 16 kHz on the main stream (as its clip carries), G.711 offered; the sub stream has no audio encoder.</summary>
    public static SimulatedAudio Cam2 { get; } = new([new SimulatedAudioOption("AAC", "MPEG4-GENERIC", [16], [32, 64]), G711])
    {
        Initial = new Dictionary<string, SimulatedAudioSetting>(StringComparer.Ordinal) { ["main"] = new("AAC", 16, 32) },
    };

    /// <summary>porch: G.726 at 32 kbit/s, and nothing else on offer (so no AAC to recommend).</summary>
    public static SimulatedAudio Porch { get; } = new([new SimulatedAudioOption("G726", "G726", [8], [16, 24, 32, 40])])
    {
        Initial = new Dictionary<string, SimulatedAudioSetting>(StringComparer.Ordinal) { ["main"] = new("G726", 8, 32) },
    };
}
