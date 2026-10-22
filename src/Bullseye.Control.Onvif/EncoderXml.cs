using System.Globalization;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>
/// Reads and rewrites the video encoder parts of ONVIF replies, and judges a request against what a
/// camera offers. Pure text and number handling, tested against replies shaped like real cameras'. Elements
/// are found by local name, because cameras differ in prefixes.
/// </summary>
public static class EncoderXml
{
    private const int MaxCodecs = 8;
    private const int MaxResolutions = 256;

    /// <summary>
    /// The encoder options of either media service: one Options element per codec with ranges in attributes
    /// (the second), or one with an element per codec name (the first). Only H.264 and H.265 are kept, since
    /// the box records nothing else. Empty when the reply holds none.
    /// </summary>
    public static EncoderCapabilities ParseCapabilities(string xml, bool media2)
    {
        XDocument? document = OnvifMessages.TryParse(xml);
        var codecs = new List<CodecCapability>();
        if (document is not null)
        {
            foreach (XElement options in document.Descendants().Where(element => element.Name.LocalName == "Options"))
            {
                if (codecs.Count >= MaxCodecs)
                {
                    break;
                }

                if (Text(options, "Encoding") is { } encoding)
                {
                    Add(codecs, FromAttributes(options, Normalize(encoding)));
                    continue;
                }

                DecimalRange? quality = DecimalOf(Kid(options, "QualityRange"));
                foreach (XElement codec in options.Elements().Where(child => child.Name.LocalName == "H264"))
                {
                    XElement? bitrate = Kid(Kid(Kid(options, "Extension"), "H264"), "BitrateRange");
                    Add(codecs, new CodecCapability(
                        "H264",
                        Resolutions(codec),
                        [],
                        DecimalOf(Kid(codec, "FrameRateRange")),
                        IntOf(Kid(codec, "GovLengthRange")),
                        IntOf(bitrate),
                        quality,
                        [.. codec.Elements().Where(child => child.Name.LocalName == "H264ProfilesSupported").Select(child => child.Value.Trim()).Where(value => value.Length > 0)],
                        []));
                }
            }
        }

        return new EncoderCapabilities(codecs, media2);
    }

    /// <summary>What an encoder configuration element holds: the first media service's, from a profile, or the second's.</summary>
    public static EncoderSettings Read(XElement configuration, bool media2)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        XElement? resolution = Kid(configuration, "Resolution");
        XElement? rate = Kid(configuration, "RateControl");
        string? profile;
        int? gov;
        RateControlMode? mode = null;
        if (media2)
        {
            profile = configuration.Attribute("Profile")?.Value;
            gov = Int(configuration.Attribute("GovLength")?.Value);
            if (rate?.Attribute("ConstantBitRate")?.Value is { } constant && bool.TryParse(constant, out bool isConstant))
            {
                mode = isConstant ? RateControlMode.Cbr : RateControlMode.Vbr;
            }
        }
        else
        {
            XElement? h264 = Kid(configuration, "H264");
            profile = Text(h264, "H264Profile");
            gov = Int(Text(h264, "GovLength"));
        }

        return new EncoderSettings(
            Text(configuration, "Encoding") is { } encoding ? Normalize(encoding) : null,
            Int(Text(resolution, "Width")),
            Int(Text(resolution, "Height")),
            Double(Text(rate, "FrameRateLimit")),
            gov,
            Int(Text(rate, "BitrateLimit")),
            mode,
            Double(Text(configuration, "Quality")),
            profile?.Trim());
    }

    /// <summary>
    /// A copy of the camera's own configuration element with the members of <paramref name="wanted"/> put in,
    /// where the element already has a place for them; the rest of it (names, multicast, anything vendor) is
    /// left as the camera wrote it, because a set takes the whole configuration.
    /// </summary>
    public static XElement Patch(XElement configuration, EncoderSettings wanted, bool media2)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(wanted);
        var copy = new XElement(configuration);
        XElement? resolution = Kid(copy, "Resolution");
        XElement? rate = Kid(copy, "RateControl");
        if (wanted.Encoding is { } encoding)
        {
            SetText(Kid(copy, "Encoding"), encoding);
        }

        if (wanted.Width is { } width)
        {
            SetText(Kid(resolution, "Width"), Int32Text(width));
        }

        if (wanted.Height is { } height)
        {
            SetText(Kid(resolution, "Height"), Int32Text(height));
        }

        if (wanted.FrameRate is { } frameRate)
        {
            SetText(Kid(rate, "FrameRateLimit"), EncoderWords.Number(frameRate));
        }

        if (wanted.BitrateKbps is { } bitrate)
        {
            SetText(Kid(rate, "BitrateLimit"), Int32Text(bitrate));
        }

        if (wanted.Quality is { } quality)
        {
            SetText(Kid(copy, "Quality"), EncoderWords.Number(quality));
        }

        if (media2)
        {
            if (wanted.GovLength is { } gov && copy.Attribute("GovLength") is { } govAttribute)
            {
                govAttribute.Value = Int32Text(gov);
            }

            if (wanted.Profile is { } profile && copy.Attribute("Profile") is { } profileAttribute)
            {
                profileAttribute.Value = profile;
            }

            if (wanted.RateControl is { } mode && rate is not null)
            {
                rate.SetAttributeValue("ConstantBitRate", mode == RateControlMode.Cbr ? "true" : "false");
            }
        }
        else
        {
            XElement? h264 = Kid(copy, "H264");
            if (wanted.GovLength is { } gov)
            {
                SetText(Kid(h264, "GovLength"), Int32Text(gov));
            }

            if (wanted.Profile is { } profile)
            {
                SetText(Kid(h264, "H264Profile"), profile);
            }
        }

        return copy;
    }

    /// <summary>The members of <paramref name="wanted"/> that <paramref name="actual"/> does not hold.</summary>
    public static IReadOnlyList<EncoderDifference> Differences(EncoderSettings wanted, EncoderSettings actual)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(actual);
        var found = new List<EncoderDifference>();
        if (wanted.Encoding is { } encoding && !string.Equals(encoding, actual.Encoding, StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new EncoderDifference("encoding", encoding, actual.Encoding ?? string.Empty));
        }

        Whole(found, "width", wanted.Width, actual.Width);
        Whole(found, "height", wanted.Height, actual.Height);
        if (wanted.FrameRate is { } rate && (actual.FrameRate is not { } held || Math.Abs(held - rate) > 0.01))
        {
            found.Add(new EncoderDifference("frameRate", EncoderWords.Number(rate), actual.FrameRate is { } was ? EncoderWords.Number(was) : string.Empty));
        }

        Whole(found, "govLength", wanted.GovLength, actual.GovLength);
        Whole(found, "bitrateKbps", wanted.BitrateKbps, actual.BitrateKbps);
        if (wanted.RateControl is { } control && actual.RateControl != control)
        {
            found.Add(new EncoderDifference("rateControl", Mode(control), actual.RateControl is { } heldMode ? Mode(heldMode) : string.Empty));
        }

        if (wanted.Quality is { } quality && (actual.Quality is not { } q || Math.Abs(q - quality) > 0.01))
        {
            found.Add(new EncoderDifference("quality", EncoderWords.Number(quality), actual.Quality is { } was ? EncoderWords.Number(was) : string.Empty));
        }

        if (wanted.Profile is { } profile && !string.Equals(profile, actual.Profile, StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new EncoderDifference("profile", profile, actual.Profile ?? string.Empty));
        }

        return found;
    }

    /// <summary>
    /// What is wrong with a request, judged against what the camera offers for the codec it would have. Empty
    /// when every member asked for is on offer. A member the camera does not give a choice for is not judged.
    /// When the codec changes, the members kept from <c>current</c> (profile, resolution, frame rate, keyframe interval,
    /// bitrate, rate control, quality) are judged against the new codec's offer too.
    /// </summary>
    public static IReadOnlyList<EncoderFieldError> Validate(EncoderSettings wanted, EncoderSettings current, EncoderCapabilities offered)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(offered);
        var errors = new List<EncoderFieldError>();
        string? encoding = wanted.Encoding ?? current.Encoding;
        CodecCapability? codec = offered.For(encoding);
        if (codec is null)
        {
            errors.Add(new EncoderFieldError("encoding", "The camera does not offer this codec for this stream."));
            return errors;
        }

        // A change of codec carries the members that are kept over to the new codec, whose offer may be another one: they are judged too.
        bool codecChanges = wanted.Encoding is { } asked && !string.Equals(asked, current.Encoding, StringComparison.OrdinalIgnoreCase);
        EncoderSettings judged = codecChanges ? Merge(current, wanted) : wanted;

        if ((wanted.Width is not null) != (wanted.Height is not null))
        {
            errors.Add(new EncoderFieldError("width", "A resolution needs both width and height."));
        }
        else if (judged.Width is { } width && judged.Height is { } height && codec.Resolutions.Count > 0 && !codec.Resolutions.Contains(new Resolution(width, height)))
        {
            errors.Add(new EncoderFieldError("width", "The camera does not offer this resolution for this codec."));
        }

        if (judged.FrameRate is { } rate && !codec.TakesFrameRate(rate))
        {
            errors.Add(new EncoderFieldError("frameRate", "The camera does not offer this frame rate for this codec."));
        }

        if (judged.GovLength is { } gov && codec.GovLengthRange is { } govRange && !govRange.Contains(gov))
        {
            errors.Add(new EncoderFieldError("govLength", string.Create(CultureInfo.InvariantCulture, $"The keyframe interval must be {govRange.Min} to {govRange.Max} frames.")));
        }

        if (judged.BitrateKbps is { } bitrate && codec.BitrateRangeKbps is { } bitrateRange && !bitrateRange.Contains(bitrate))
        {
            errors.Add(new EncoderFieldError("bitrateKbps", string.Create(CultureInfo.InvariantCulture, $"The bitrate must be {bitrateRange.Min} to {bitrateRange.Max} kbit/s.")));
        }

        if (judged.RateControl is { } mode && !codec.RateControls.Contains(mode))
        {
            errors.Add(new EncoderFieldError("rateControl", "The camera does not offer this rate control for this codec."));
        }

        if (judged.Quality is { } quality && codec.QualityRange is { } qualityRange && !qualityRange.Contains(quality))
        {
            errors.Add(new EncoderFieldError("quality", "The quality is outside what the camera offers."));
        }

        if (judged.Profile is { } profile && codec.Profiles.Count > 0 && !codec.Profiles.Contains(profile, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(new EncoderFieldError("profile", "The camera does not offer this profile for this codec."));
        }

        return errors;
    }

    /// <summary>
    /// True when applying <paramref name="after"/> over <paramref name="before"/> makes the camera start its
    /// stream over: a change of codec, resolution, frame rate or keyframe interval. A change of bitrate,
    /// rate control, quality or profile does not.
    /// </summary>
    public static bool NeedsRestart(EncoderSettings before, EncoderSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return !string.Equals(before.Encoding, after.Encoding, StringComparison.OrdinalIgnoreCase)
            || before.Width != after.Width
            || before.Height != after.Height
            || before.GovLength != after.GovLength
            || !SameRate(before.FrameRate, after.FrameRate);
    }

    /// <summary>What an encoder holds once <paramref name="change"/> is set over <paramref name="before"/>: each member the change names, the rest as it was.</summary>
    public static EncoderSettings Merge(EncoderSettings before, EncoderSettings change)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(change);
        return new EncoderSettings(
            change.Encoding ?? before.Encoding,
            change.Width ?? before.Width,
            change.Height ?? before.Height,
            change.FrameRate ?? before.FrameRate,
            change.GovLength ?? before.GovLength,
            change.BitrateKbps ?? before.BitrateKbps,
            change.RateControl ?? before.RateControl,
            change.Quality ?? before.Quality,
            change.Profile ?? before.Profile);
    }

    /// <summary>"cbr" or "vbr".</summary>
    public static string Mode(RateControlMode mode) => mode == RateControlMode.Cbr ? "cbr" : "vbr";

    private static bool SameRate(double? first, double? second) =>
        first is null || second is null ? first == second : Math.Abs(first.Value - second.Value) < 0.01;

    private static void Whole(List<EncoderDifference> found, string field, int? wanted, int? actual)
    {
        if (wanted is { } value && actual != value)
        {
            found.Add(new EncoderDifference(field, Int32Text(value), actual is { } held ? Int32Text(held) : string.Empty));
        }
    }

    private static void Add(List<CodecCapability> codecs, CodecCapability capability)
    {
        if (capability.Encoding is "H264" or "H265" && codecs.All(known => known.Encoding != capability.Encoding))
        {
            codecs.Add(capability);
        }
    }

    private static CodecCapability FromAttributes(XElement options, string encoding)
    {
        List<double> rates = [.. Doubles(options.Attribute("FrameRatesSupported")?.Value)];
        rates.Sort();
        List<int> gov = [.. Doubles(options.Attribute("GovLengthRange")?.Value).Select(value => (int)Math.Round(value))];
        var modes = new List<RateControlMode> { RateControlMode.Vbr };
        if (bool.TryParse(options.Attribute("ConstantBitRateSupported")?.Value, out bool constant) && constant)
        {
            modes.Add(RateControlMode.Cbr);
        }

        return new CodecCapability(
            encoding,
            Resolutions(options),
            rates,
            null,
            gov.Count == 0 ? null : new IntRange(gov.Min(), gov.Max()),
            IntOf(Kid(options, "BitrateRange")),
            DecimalOf(Kid(options, "QualityRange")),
            [.. (options.Attribute("ProfilesSupported")?.Value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)],
            modes);
    }

    private static List<Resolution> Resolutions(XElement parent)
    {
        var resolutions = new List<Resolution>();
        foreach (XElement item in parent.Elements().Where(child => child.Name.LocalName == "ResolutionsAvailable"))
        {
            if (resolutions.Count >= MaxResolutions)
            {
                break;
            }

            if (Int(Text(item, "Width")) is { } width && Int(Text(item, "Height")) is { } height && !resolutions.Contains(new Resolution(width, height)))
            {
                resolutions.Add(new Resolution(width, height));
            }
        }

        return resolutions;
    }

    private static IEnumerable<double> Doubles(string? list) =>
        (list ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(Double)
            .Where(value => value is not null)
            .Select(value => value!.Value);

    private static IntRange? IntOf(XElement? range) =>
        Int(Text(range, "Min")) is { } min && Int(Text(range, "Max")) is { } max && min <= max ? new IntRange(min, max) : null;

    private static DecimalRange? DecimalOf(XElement? range) =>
        Double(Text(range, "Min")) is { } min && Double(Text(range, "Max")) is { } max && min <= max ? new DecimalRange(min, max) : null;

    private static string Normalize(string encoding) => encoding.Trim().Replace(".", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();

    private static XElement? Kid(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(child => child.Name.LocalName == name);

    private static string? Text(XElement? parent, string name) => Kid(parent, name)?.Value.Trim();

    private static void SetText(XElement? element, string value)
    {
        if (element is not null)
        {
            element.Value = value;
        }
    }

    private static string Int32Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int? Int(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static double? Double(string? text) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
}
