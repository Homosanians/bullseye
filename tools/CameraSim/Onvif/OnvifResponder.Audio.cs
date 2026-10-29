using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// The audio calls of both media services: the input, each profile's audio encoder configuration (<c>aenc_{profile}</c>), its options,
/// a set (checked against the options), and Add… / AddConfiguration that give a profile without audio its encoder. A camera without
/// <see cref="SimulatedCamera.Audio"/> has no input, and refuses the options. A profile's stream address follows its encoder where
/// <see cref="SimulatedAudio.Paths"/> says so.
/// </summary>
public sealed partial class OnvifResponder
{
    private const string AudioSourceToken = "audio_src";
    private const string AudioInputToken = "audio_in";

    private static readonly HashSet<string> AudioCalls = new(StringComparer.Ordinal)
    {
        "GetAudioSources",
        "GetAudioSourceConfigurations",
        "GetCompatibleAudioSourceConfigurations",
        "GetAudioEncoderConfigurations",
        "GetCompatibleAudioEncoderConfigurations",
        "GetAudioEncoderConfigurationOptions",
        "SetAudioEncoderConfiguration",
        "AddAudioSourceConfiguration",
        "AddAudioEncoderConfiguration",
        "AddConfiguration",
        "GetAudioOutputs",
        "GetAudioDecoderConfigurations",
    };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, HeldAudio> _audio = new(StringComparer.Ordinal);

    private static bool IsAudioCall(string name) => AudioCalls.Contains(name);

    /// <summary>What a profile's audio encoder holds now, and whether the profile has it; null for a camera without audio.</summary>
    public SimulatedAudioSetting? AudioOf(string profileToken, out bool attached)
    {
        attached = false;
        if (camera.Audio is null || Find(profileToken) is not { } profile)
        {
            return null;
        }

        HeldAudio held = AudioHeld(profile);
        lock (held)
        {
            attached = held.Attached;
            return held.Setting;
        }
    }

    /// <summary>The RTSP path of a profile's stream: another one when its audio encoder holds an encoding the simulator streams elsewhere.</summary>
    private string StreamPath(SimulatedProfile profile)
    {
        if (camera.Audio is { } audio && AudioOf(profile.Token, out bool attached) is { } setting && attached
            && audio.Paths.TryGetValue($"{profile.Token}:{setting.Encoding}", out string? path))
        {
            return path;
        }

        return profile.RtspPath;
    }

    private HeldAudio AudioHeld(SimulatedProfile profile) =>
        _audio.GetOrAdd(profile.Token, _ => camera.Audio!.Initial.TryGetValue(profile.Token, out SimulatedAudioSetting? initial)
            ? new HeldAudio { Setting = initial, Attached = true }
            : new HeldAudio { Setting = camera.Audio.Default, Attached = false });

    private OnvifReply HandleAudio(string name, XElement call, bool media2, string? token)
    {
        string prefix = media2 ? "tr2" : "trt";

        // The talk side (Phase 1e): the outputs a camera can play on, and a G.711 decoder for each.
        if (name is "GetAudioOutputs" or "GetAudioDecoderConfigurations" && camera.RefusesAudioOutputs)
        {
            return Fault("ter:NotAuthorized", "Sender not authorized");
        }

        if (name == "GetAudioOutputs")
        {
            return Ok("<trt:GetAudioOutputsResponse>"
                + string.Concat(Enumerable.Range(0, camera.AudioOutputs).Select(index => $"<trt:AudioOutputs token=\"audio_out_{Number(index)}\"/>"))
                + "</trt:GetAudioOutputsResponse>");
        }

        if (name == "GetAudioDecoderConfigurations")
        {
            return Ok("<trt:GetAudioDecoderConfigurationsResponse>"
                + string.Concat(Enumerable.Range(0, camera.AudioOutputs).Select(index => $"<trt:Configurations token=\"adec_{Number(index)}\"><tt:Name>G711</tt:Name><tt:UseCount>1</tt:UseCount></trt:Configurations>"))
                + "</trt:GetAudioDecoderConfigurationsResponse>");
        }

        if (camera.Audio is not { } audio)
        {
            return name switch
            {
                "GetAudioSources" => Ok("<trt:GetAudioSourcesResponse/>"),
                "GetAudioSourceConfigurations" or "GetCompatibleAudioSourceConfigurations" or "GetAudioEncoderConfigurations" or "GetCompatibleAudioEncoderConfigurations"
                    => Ok($"<{prefix}:{name}Response/>"),
                _ => Fault("ter:AudioNotSupported", "The camera has no audio input"),
            };
        }

        switch (name)
        {
            case "GetAudioSources":
                return Ok($"<trt:GetAudioSourcesResponse><trt:AudioSources token=\"{AudioInputToken}\"><tt:Channels>{Number(audio.Channels)}</tt:Channels></trt:AudioSources></trt:GetAudioSourcesResponse>");
            case "GetAudioSourceConfigurations" or "GetCompatibleAudioSourceConfigurations":
                return Ok($"<{prefix}:{name}Response><{prefix}:Configurations token=\"{AudioSourceToken}\"><tt:Name>Audio</tt:Name><tt:UseCount>1</tt:UseCount><tt:SourceToken>{AudioInputToken}</tt:SourceToken></{prefix}:Configurations></{prefix}:{name}Response>");
            case "GetAudioEncoderConfigurations" or "GetCompatibleAudioEncoderConfigurations":
                {
                    // With a profile: the one configuration it may take (its own). Without one: every configuration.
                    IEnumerable<SimulatedProfile> profiles = string.IsNullOrEmpty(token) ? camera.Profiles : camera.Profiles.Where(profile => profile.Token == token);
                    return Ok($"<{prefix}:{name}Response>" + string.Concat(profiles.Select(profile => AudioEncoderXml(profile, $"{prefix}:Configurations", media2))) + $"</{prefix}:{name}Response>");
                }

            case "GetAudioEncoderConfigurationOptions":
                return Find(token) is null ? NoProfile() : Ok(AudioOptionsXml(audio, media2));
            case "SetAudioEncoderConfiguration":
                return SetAudioEncoder(audio, call, media2);
            case "AddAudioSourceConfiguration":
                return Find(token) is null ? NoProfile() : Ok("<trt:AddAudioSourceConfigurationResponse/>");
            case "AddAudioEncoderConfiguration":
                return Attach(token) ? Ok("<trt:AddAudioEncoderConfigurationResponse/>") : NoProfile();
            case "AddConfiguration":
                {
                    bool encoder = call.Descendants().Any(element => element.Name.LocalName == "Type" && element.Value.Trim() == "AudioEncoder");
                    return Find(token) is null ? NoProfile() : encoder && !Attach(token) ? NoProfile() : Ok("<tr2:AddConfigurationResponse/>");
                }

            default:
                return NotSupported(name);
        }
    }

    private bool Attach(string? token)
    {
        if (string.IsNullOrEmpty(token) || camera.Profiles.FirstOrDefault(profile => profile.Token == token) is not { } profile)
        {
            return false;
        }

        HeldAudio held = AudioHeld(profile);
        lock (held)
        {
            held.Attached = true;
        }

        return true;
    }

    private OnvifReply SetAudioEncoder(SimulatedAudio audio, XElement call, bool media2)
    {
        XElement? configuration = call.Elements().FirstOrDefault(element => element.Name.LocalName == "Configuration");
        string? token = configuration?.Attribute("token")?.Value;
        if (configuration is null || camera.Profiles.FirstOrDefault(profile => $"aenc_{profile.Token}" == token) is not { } profile)
        {
            return Fault("ter:NoConfig", "The audio encoder configuration does not exist");
        }

        static string? Text(XElement parent, string name) => parent.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim();
        static int? Whole(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
        SimulatedAudioOption? option = audio.Option(Text(configuration, "Encoding"));
        int? rate = Whole(Text(configuration, "SampleRate"));
        int? bitrate = Whole(Text(configuration, "Bitrate"));
        if (option is null || rate is not { } sampleRate || !option.SampleRatesKhz.Contains(sampleRate) || bitrate is not { } kbps || !option.BitratesKbps.Contains(kbps))
        {
            return Fault("ter:ConfigModify", "The audio encoder does not take these settings");
        }

        HeldAudio held = AudioHeld(profile);
        lock (held)
        {
            held.Setting = new SimulatedAudioSetting(option.Encoding, sampleRate, kbps);
        }

        return Ok(media2 ? "<tr2:SetAudioEncoderConfigurationResponse/>" : "<trt:SetAudioEncoderConfigurationResponse/>");
    }

    /// <summary>A profile's audio encoder configuration under <paramref name="element"/>, with the encoding named as that media service names it.</summary>
    private string AudioEncoderXml(SimulatedProfile profile, string element, bool media2)
    {
        HeldAudio held = AudioHeld(profile);
        SimulatedAudioSetting setting;
        lock (held)
        {
            setting = held.Setting;
        }

        string encoding = media2 ? camera.Audio!.Option(setting.Encoding)?.Media2Name ?? setting.Encoding : setting.Encoding;
        return $"<{element} token=\"aenc_{Escape(profile.Token)}\"><tt:Name>Audio {Escape(profile.Name)}</tt:Name><tt:UseCount>1</tt:UseCount>"
            + $"<tt:Encoding>{Escape(encoding)}</tt:Encoding><tt:Bitrate>{Number(setting.BitrateKbps)}</tt:Bitrate><tt:SampleRate>{Number(setting.SampleRateKhz)}</tt:SampleRate>"
            + "<tt:Multicast><tt:Address><tt:Type>IPv4</tt:Type><tt:IPv4Address>0.0.0.0</tt:IPv4Address></tt:Address><tt:Port>0</tt:Port><tt:TTL>0</tt:TTL><tt:AutoStart>false</tt:AutoStart></tt:Multicast>"
            + $"<tt:SessionTimeout>PT60S</tt:SessionTimeout></{element}>";
    }

    /// <summary>The first media service's profile listing of its audio, when it has some: source and encoder configurations.</summary>
    private string ProfileAudioXml(SimulatedProfile profile)
    {
        if (camera.Audio is null || AudioOf(profile.Token, out bool attached) is null || !attached)
        {
            return string.Empty;
        }

        return $"<tt:AudioSourceConfiguration token=\"{AudioSourceToken}\"><tt:Name>Audio</tt:Name><tt:UseCount>1</tt:UseCount><tt:SourceToken>{AudioInputToken}</tt:SourceToken></tt:AudioSourceConfiguration>"
            + AudioEncoderXml(profile, "tt:AudioEncoderConfiguration", media2: false);
    }

    /// <summary>The second media service's profile references to its audio, when it has some.</summary>
    private string Media2ProfileAudioXml(SimulatedProfile profile) =>
        camera.Audio is null || AudioOf(profile.Token, out bool attached) is null || !attached
            ? string.Empty
            : $"<tr2:AudioSource token=\"{AudioSourceToken}\"/><tr2:AudioEncoder token=\"aenc_{Escape(profile.Token)}\"/>";

    private static string AudioOptionsXml(SimulatedAudio audio, bool media2)
    {
        static string List(IEnumerable<int> values) => string.Concat(values.Select(value => $"<tt:Items>{Number(value)}</tt:Items>"));
        var reply = new StringBuilder(media2 ? "<tr2:GetAudioEncoderConfigurationOptionsResponse>" : "<trt:GetAudioEncoderConfigurationOptionsResponse><trt:Options>");
        foreach (SimulatedAudioOption option in audio.Options)
        {
            string element = media2 ? "tr2:Options" : "tt:Options";
            reply.Append(CultureInfo.InvariantCulture, $"<{element}><tt:Encoding>{Escape(media2 ? option.Media2Name : option.Encoding)}</tt:Encoding>")
                .Append(CultureInfo.InvariantCulture, $"<tt:BitrateList>{List(option.BitratesKbps)}</tt:BitrateList><tt:SampleRateList>{List(option.SampleRatesKhz)}</tt:SampleRateList></{element}>");
        }

        return reply.Append(media2 ? "</tr2:GetAudioEncoderConfigurationOptionsResponse>" : "</trt:Options></trt:GetAudioEncoderConfigurationOptionsResponse>").ToString();
    }

    /// <summary>One profile's audio encoder: what it holds, and whether the profile has it.</summary>
    private sealed class HeldAudio
    {
        public required SimulatedAudioSetting Setting { get; set; }

        public bool Attached { get; set; }
    }
}
