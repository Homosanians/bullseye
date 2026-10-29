using System.Globalization;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>
/// <see cref="IAudioConfig"/> over ONVIF, for one camera. For each profile the second media service is used when it gives audio
/// encoder options, the first otherwise; the choice is made once per profile and kept, so options, reads and sets go to the same
/// service. Built for one request: it holds the client, which holds the login.
/// </summary>
public sealed class AudioConfig(OnvifClient client, Uri mediaService, Uri? media2Service, TimeProvider? time = null) : IAudioConfig
{
    /// <summary>The longest the read-back after a set may take; it runs whatever the caller's cancellation says.</summary>
    public static readonly TimeSpan ReadBackLimit = TimeSpan.FromSeconds(10);

    private readonly Dictionary<string, Chosen> _chosen = new(StringComparer.Ordinal);

    /// <summary>The media service a profile's audio is read and set on, what it offers, and the camera's own names for the encodings.</summary>
    private sealed record Chosen(Uri Service, bool Media2, AudioEncoderOptions Options, IReadOnlyDictionary<string, string> RawNames);

    public async Task<IReadOnlyList<AudioSourceInfo>> GetSourcesAsync(CancellationToken cancellationToken)
    {
        bool firstServed = media2Service is null || mediaService != media2Service;
        if (firstServed)
        {
            try
            {
                return AudioXml.ParseSources(await client.GetAudioSourcesReplyAsync(mediaService, cancellationToken).ConfigureAwait(false));
            }
            catch (OnvifException error) when (media2Service is not null && error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply && !error.IsLoginRefused)
            {
                // A camera that keeps its audio in the second media service only.
            }
        }

        if (media2Service is null)
        {
            return [];
        }

        return AudioXml.ParseSources(await client.GetAudioSourceConfigurationsReplyAsync(media2Service, cancellationToken).ConfigureAwait(false));
    }

    public async Task<AudioEncoderOptions> GetOptionsAsync(string profileToken, CancellationToken cancellationToken) =>
        (await ChooseAsync(profileToken, cancellationToken).ConfigureAwait(false)).Options;

    public async Task<AudioEncoderSettings?> GetCurrentAsync(string profileToken, CancellationToken cancellationToken)
    {
        Chosen chosen = await ChooseAsync(profileToken, cancellationToken).ConfigureAwait(false);
        XElement? configuration = await client.GetAudioEncoderConfigurationAsync(chosen.Service, chosen.Media2, profileToken, cancellationToken).ConfigureAwait(false);
        return configuration is null ? null : AudioXml.Read(configuration);
    }

    public async Task<AudioEncoderSettings?> ApplyAsync(string profileToken, AudioEncoderSettings wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        Chosen chosen = await ChooseAsync(profileToken, cancellationToken).ConfigureAwait(false);

        // The whole configuration is read, changed in the members asked for, and set: a set that names only some members would reset the rest.
        XElement configuration = await client.GetAudioEncoderConfigurationAsync(chosen.Service, chosen.Media2, profileToken, cancellationToken).ConfigureAwait(false)
            ?? throw OnvifClient.NoAudioEncoder();

        // Never write a configuration the profile does not itself hold: the camera is asked again, independently of the read.
        (_, string? own) = await client.GetOwnAudioTokensAsync(chosen.Service, chosen.Media2, profileToken, cancellationToken).ConfigureAwait(false);
        if (own is null || configuration.Attribute("token")?.Value != own)
        {
            throw OnvifClient.NoAudioEncoder();
        }

        string? raw = AudioXml.RawEncoding(configuration, wanted.Encoding, chosen.RawNames);
        bool cancelledInSet = false;
        try
        {
            await client.SetAudioEncoderConfigurationAsync(chosen.Service, chosen.Media2, AudioXml.Patch(configuration, wanted, raw), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled once the set was sent: the camera may have taken it, and the read-back below says whether it did.
            cancelledInSet = true;
        }

        // The set was sent: the read-back no longer follows the caller's cancellation, so that a change the camera took is always
        // known (and audited) by the caller. It has a bound of its own.
        AudioEncoderSettings before = AudioXml.Read(configuration);
        using var bound = new CancellationTokenSource(ReadBackLimit, time ?? TimeProvider.System);
        AudioEncoderSettings? held = null;
        try
        {
            XElement? after = await client.GetAudioEncoderConfigurationAsync(chosen.Service, chosen.Media2, profileToken, bound.Token).ConfigureAwait(false);
            held = after is null ? null : AudioXml.Read(after);
        }
        catch (Exception error) when (error is OnvifException or OperationCanceledException)
        {
            // What the camera holds now is not known, and the caller says so.
        }

        // A cancelled set the camera did not take (or that cannot be told) is a cancelled call, and nothing changed as far as is known.
        if (cancelledInSet && (held is null || held == before))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return held;
    }

    public async Task<bool> TurnOnAsync(string profileToken, CancellationToken cancellationToken)
    {
        Chosen chosen = await ChooseAsync(profileToken, cancellationToken).ConfigureAwait(false);
        (IReadOnlyList<string> sources, IReadOnlyList<string> encoders) = await client.GetCompatibleAudioTokensAsync(chosen.Service, chosen.Media2, profileToken, cancellationToken).ConfigureAwait(false);
        if (encoders.Count == 0)
        {
            return false;
        }

        (string? ownSource, string? ownEncoder) = await client.GetOwnAudioTokensAsync(chosen.Service, chosen.Media2, profileToken, cancellationToken).ConfigureAwait(false);
        if (ownEncoder is not null)
        {
            return true;
        }

        await client.AddAudioAsync(chosen.Service, chosen.Media2, profileToken, ownSource is null && sources.Count > 0 ? sources[0] : null, encoders[0], cancellationToken).ConfigureAwait(false);

        // The options of a profile without audio may have been empty; they are asked again now that it has some.
        _chosen.Remove(profileToken);
        return true;
    }

    public async Task<bool> CanTurnOnAsync(string profileToken, CancellationToken cancellationToken)
    {
        Chosen chosen = await ChooseAsync(profileToken, cancellationToken).ConfigureAwait(false);
        try
        {
            (_, IReadOnlyList<string> encoders) = await client.GetCompatibleAudioTokensAsync(chosen.Service, chosen.Media2, profileToken, cancellationToken).ConfigureAwait(false);
            return encoders.Count > 0;
        }
        catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply && !error.IsLoginRefused)
        {
            return false;
        }
    }

    private async Task<Chosen> ChooseAsync(string profileToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(profileToken);
        if (_chosen.TryGetValue(profileToken, out Chosen? known))
        {
            return known;
        }

        if (media2Service is not null)
        {
            (AudioEncoderOptions Options, IReadOnlyDictionary<string, string> Raw)? second = await OptionsAsync(media2Service, media2: true, profileToken, cancellationToken).ConfigureAwait(false);
            if (second is { } offered && (offered.Options.Encodings.Count > 0 || mediaService == media2Service))
            {
                return _chosen[profileToken] = new Chosen(media2Service, true, offered.Options, offered.Raw);
            }
        }

        if (media2Service is not null && mediaService == media2Service)
        {
            // Only the second media service, and it gave no options: the profile has no audio, or the camera does not say.
            return _chosen[profileToken] = new Chosen(media2Service, true, new AudioEncoderOptions([]), new Dictionary<string, string>());
        }

        (AudioEncoderOptions Options, IReadOnlyDictionary<string, string> Raw)? first = await OptionsAsync(mediaService, media2: false, profileToken, cancellationToken).ConfigureAwait(false);
        return _chosen[profileToken] = new Chosen(mediaService, false, first?.Options ?? new AudioEncoderOptions([]), first?.Raw ?? new Dictionary<string, string>());
    }

    /// <summary>A service's options for the profile; null when it refuses the question (a profile without audio, or a service that has none).</summary>
    private async Task<(AudioEncoderOptions Options, IReadOnlyDictionary<string, string> Raw)?> OptionsAsync(Uri service, bool media2, string profileToken, CancellationToken cancellationToken)
    {
        try
        {
            return AudioXml.ParseOptions(await client.GetAudioEncoderOptionsReplyAsync(service, media2, profileToken, cancellationToken).ConfigureAwait(false));
        }
        catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply && !error.IsLoginRefused)
        {
            return null;
        }
    }
}

/// <summary>Reads, changes and compares audio encoder configurations and options as cameras write them, on both media services.</summary>
public static class AudioXml
{
    private const int MaxEncodings = 8;
    private const int MaxItems = 64;

    /// <summary>The box's name of an encoding a camera wrote (AAC, G711, G726 or OPUS); null for one it does not know.</summary>
    public static string? Name(string? raw)
    {
        string? text = raw?.Trim().ToUpperInvariant().Replace(".", string.Empty, StringComparison.Ordinal);
        return text switch
        {
            null or "" => null,
            "AAC" or "MP4A-LATM" or "MPEG4-GENERIC" or "MP4A" => "AAC",
            "G711" or "PCMU" or "PCMA" => "G711",
            "OPUS" => "OPUS",
            _ when text.StartsWith("G726", StringComparison.Ordinal) => "G726",
            _ => null,
        };
    }

    /// <summary>
    /// The audio inputs of a <c>GetAudioSources</c> reply (token and channels), or, from a reply of the second media service's
    /// <c>GetAudioSourceConfigurations</c>, the sources its configurations name.
    /// </summary>
    public static IReadOnlyList<AudioSourceInfo> ParseSources(string xml)
    {
        XDocument? document = OnvifMessages.TryParse(xml);
        if (document is null)
        {
            return [];
        }

        var found = new List<AudioSourceInfo>();
        foreach (XElement source in document.Descendants().Where(element => element.Name.LocalName == "AudioSources"))
        {
            if (source.Attribute("token")?.Value is { Length: > 0 } token)
            {
                found.Add(new AudioSourceInfo(token, Whole(Text(source, "Channels")) is { } channels and > 0 ? channels : 1));
            }
        }

        if (found.Count == 0)
        {
            found.AddRange(document.Descendants()
                .Where(element => element.Name.LocalName == "Configurations")
                .Select(element => Text(element, "SourceToken"))
                .OfType<string>()
                .Where(token => token.Length > 0)
                .Select(token => new AudioSourceInfo(token, 1)));
        }

        return [.. found.DistinctBy(source => source.Token, StringComparer.Ordinal).Take(MaxEncodings)];
    }

    /// <summary>
    /// The encodings a <c>GetAudioEncoderConfigurationOptions</c> reply of either media service offers, in the camera's order, with
    /// the camera's own name of each (which a set on the second media service must use). An encoding this box does not know is left out.
    /// </summary>
    public static (AudioEncoderOptions Options, IReadOnlyDictionary<string, string> Raw) ParseOptions(string xml)
    {
        var encodings = new List<AudioEncodingOption>();
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        IEnumerable<XElement> options = OnvifMessages.TryParse(xml)?.Descendants()
            .Where(element => element.Name.LocalName == "Options" && element.Elements().Any(child => child.Name.LocalName == "Encoding")) ?? [];
        foreach (XElement option in options)
        {
            string? written = Text(option, "Encoding");
            if (Name(written) is not { } name || raw.ContainsKey(name) || encodings.Count >= MaxEncodings)
            {
                continue;
            }

            raw[name] = written!;
            encodings.Add(new AudioEncodingOption(name, Items(Kid(option, "SampleRateList"), Rate), Items(Kid(option, "BitrateList"), Rate)));
        }

        return (new AudioEncoderOptions(encodings), raw);
    }

    /// <summary>What an audio encoder configuration (either media service) is set to. Rates and bitrates written in Hz and bit/s are read as kHz and kbit/s.</summary>
    public static AudioEncoderSettings Read(XElement configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new AudioEncoderSettings(
            Name(Text(configuration, "Encoding")),
            Whole(Text(configuration, "SampleRate")) is { } rate ? Rate(rate) : null,
            Whole(Text(configuration, "Bitrate")) is { } bitrate ? Rate(bitrate) : null);
    }

    /// <summary>
    /// <paramref name="configuration"/> with the members of <paramref name="wanted"/> that are not null set: the encoding by the
    /// camera's own name of it (<paramref name="rawEncoding"/>), the numbers in the unit the camera wrote them in.
    /// </summary>
    public static XElement Patch(XElement configuration, AudioEncoderSettings wanted, string? rawEncoding)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(wanted);
        var patched = new XElement(configuration);
        XNamespace ns = patched.Elements().FirstOrDefault()?.Name.Namespace ?? "http://www.onvif.org/ver10/schema";
        if (rawEncoding is not null)
        {
            Set(patched, ns, "Encoding", rawEncoding, after: ["UseCount", "Name"]);
        }

        if (wanted.BitrateKbps is { } bitrate)
        {
            Set(patched, ns, "Bitrate", Number(Unit(Text(patched, "Bitrate"), bitrate)), after: ["Encoding", "UseCount", "Name"]);
        }

        if (wanted.SampleRateKhz is { } rate)
        {
            Set(patched, ns, "SampleRate", Number(Unit(Text(patched, "SampleRate"), rate)), after: ["Bitrate", "Encoding", "UseCount", "Name"]);
        }

        return patched;
    }

    /// <summary>
    /// The camera's own name to write for <paramref name="wanted"/>: the name the configuration holds when it is that encoding already (so a
    /// G.711 stream keeps its law, PCMA or PCMU, whatever the options list first), otherwise the name the options gave it. Null when the
    /// encoding is not to change.
    /// </summary>
    public static string? RawEncoding(XElement configuration, string? wanted, IReadOnlyDictionary<string, string> offered)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(offered);
        if (wanted is null)
        {
            return null;
        }

        string? held = Text(configuration, "Encoding");
        if (held is not null && string.Equals(Name(held), wanted, StringComparison.OrdinalIgnoreCase))
        {
            return held;
        }

        return offered.TryGetValue(wanted, out string? named) ? named : wanted;
    }

    /// <summary>The members asked for that the camera does not hold as asked.</summary>
    public static IReadOnlyList<EncoderDifference> Differences(AudioEncoderSettings wanted, AudioEncoderSettings actual)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(actual);
        var found = new List<EncoderDifference>();
        if (wanted.Encoding is { } encoding && !string.Equals(encoding, actual.Encoding, StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new EncoderDifference("encoding", encoding, actual.Encoding ?? "unknown"));
        }

        if (wanted.SampleRateKhz is { } rate && rate != actual.SampleRateKhz)
        {
            found.Add(new EncoderDifference("sampleRateKhz", Number(rate), actual.SampleRateKhz is { } held ? Number(held) : "unknown"));
        }

        if (wanted.BitrateKbps is { } bitrate && bitrate != actual.BitrateKbps)
        {
            found.Add(new EncoderDifference("bitrateKbps", Number(bitrate), actual.BitrateKbps is { } held ? Number(held) : "unknown"));
        }

        return found;
    }

    /// <summary>
    /// A request made whole against what the camera offers: an encoding that is not named stays as it is; a rate or bitrate that is not
    /// named stays as it is when the encoding takes it, and otherwise becomes the encoding's first choice. A member that is named and not
    /// on offer is an error, and nothing is written.
    /// </summary>
    public static (AudioEncoderSettings? Whole, IReadOnlyList<EncoderFieldError> Errors) Complete(AudioEncoderSettings wanted, AudioEncoderSettings? current, AudioEncoderOptions offered)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(offered);
        string? encoding = wanted.Encoding ?? current?.Encoding;
        if (offered.For(encoding) is not { } option)
        {
            return (null, [new EncoderFieldError("encoding", encoding is null ? "The camera offers no audio encoding this server knows." : $"The camera does not offer {encoding} for this stream.")]);
        }

        var errors = new List<EncoderFieldError>();
        bool sameEncoding = string.Equals(option.Encoding, current?.Encoding, StringComparison.OrdinalIgnoreCase);
        int? rate = Pick(wanted.SampleRateKhz, sameEncoding ? current?.SampleRateKhz : null, option.SampleRatesKhz, "sampleRateKhz", "sample rate", "kHz", errors);
        int? bitrate = Pick(wanted.BitrateKbps, sameEncoding ? current?.BitrateKbps : null, option.BitratesKbps, "bitrateKbps", "bitrate", "kbit/s", errors);
        return errors.Count > 0 ? (null, errors) : (new AudioEncoderSettings(option.Encoding, rate, bitrate), []);
    }

    /// <summary>True when the change makes the camera start its audio over: a stream that had none, or another encoding or sample rate.</summary>
    public static bool NeedsRestart(AudioEncoderSettings? before, AudioEncoderSettings after)
    {
        ArgumentNullException.ThrowIfNull(after);
        return before is null
            || !string.Equals(before.Encoding, after.Encoding, StringComparison.OrdinalIgnoreCase)
            || before.SampleRateKhz != after.SampleRateKhz;
    }

    private static int? Pick(int? asked, int? held, IReadOnlyList<int> offered, string field, string what, string unit, List<EncoderFieldError> errors)
    {
        if (asked is { } value)
        {
            if (offered.Count > 0 && !offered.Contains(value))
            {
                errors.Add(new EncoderFieldError(field, $"The camera does not offer a {what} of {Number(value)} {unit} for this encoding."));
            }

            return value;
        }

        if (held is { } kept && (offered.Count == 0 || offered.Contains(kept)))
        {
            return kept;
        }

        return offered.Count > 0 ? offered[0] : held;
    }

    /// <summary>A number written in Hz or bit/s (a thousand or more) as kHz or kbit/s.</summary>
    private static int Rate(int value) => value >= 1000 ? value / 1000 : value;

    /// <summary><paramref name="value"/> (kHz or kbit/s) in the unit of what the camera wrote (Hz or bit/s when that was a thousand or more).</summary>
    private static int Unit(string? written, int value) => Whole(written) is >= 1000 ? value * 1000 : value;

    private static List<int> Items(XElement? list, Func<int, int> unit) =>
        list is null
            ? []
            : [.. list.Descendants().Where(element => element.Name.LocalName == "Items").Prepend(list)
                .Where(element => !element.HasElements)
                .SelectMany(element => element.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Select(Whole).OfType<int>().Where(value => value > 0).Select(unit).Distinct().Take(MaxItems)];

    private static void Set(XElement configuration, XNamespace ns, string name, string value, string[] after)
    {
        if (Kid(configuration, name) is { } existing)
        {
            existing.Value = value;
            return;
        }

        XElement added = new(ns + name, value);
        XElement? anchor = after.Select(other => Kid(configuration, other)).FirstOrDefault(element => element is not null);
        if (anchor is null)
        {
            configuration.AddFirst(added);
        }
        else
        {
            anchor.AddAfterSelf(added);
        }
    }

    private static XElement? Kid(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(element => element.Name.LocalName == name);

    private static string? Text(XElement? parent, string name) => Kid(parent, name)?.Value.Trim();

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int? Whole(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
}
