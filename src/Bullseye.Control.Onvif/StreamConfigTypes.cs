using System.Globalization;

namespace Bullseye.Control.Onvif;

/// <summary>Whether an encoder holds its bitrate fixed or lets it follow the picture.</summary>
public enum RateControlMode
{
    /// <summary>Variable bitrate: the limit is a ceiling.</summary>
    Vbr,

    /// <summary>Constant bitrate.</summary>
    Cbr,
}

/// <summary>A closed range of whole numbers a camera offers.</summary>
public readonly record struct IntRange(int Min, int Max)
{
    public bool Contains(int value) => value >= Min && value <= Max;
}

/// <summary>A closed range of numbers with a fraction a camera offers.</summary>
public readonly record struct DecimalRange(double Min, double Max)
{
    public bool Contains(double value) => value >= Min - 0.0001 && value <= Max + 0.0001;
}

/// <summary>
/// What one codec of a profile's encoder can be set to, from <c>GetVideoEncoderConfigurationOptions</c>.
/// A frame rate is either one of <see cref="FrameRates"/> (the second media service lists the rates a
/// camera takes) or inside <see cref="FrameRateRange"/> (the first gives a range). Everything the camera
/// did not say is null or empty.
/// </summary>
public sealed record CodecCapability(
    string Encoding,
    IReadOnlyList<Resolution> Resolutions,
    IReadOnlyList<double> FrameRates,
    DecimalRange? FrameRateRange,
    IntRange? GovLengthRange,
    IntRange? BitrateRangeKbps,
    DecimalRange? QualityRange,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<RateControlMode> RateControls)
{
    /// <summary>True when <paramref name="frameRate"/> is a rate this codec takes.</summary>
    public bool TakesFrameRate(double frameRate) =>
        FrameRates.Count > 0
            ? FrameRates.Any(rate => Math.Abs(rate - frameRate) < 0.001)
            : FrameRateRange is not { } range || range.Contains(frameRate);
}

/// <summary>What a profile's encoder can be set to, per codec the box can record (H.264 and H.265).</summary>
/// <param name="Codecs">The codecs on offer, in the camera's order.</param>
/// <param name="Media2">True when the second media service gave them (and sets are made there too).</param>
public sealed record EncoderCapabilities(IReadOnlyList<CodecCapability> Codecs, bool Media2)
{
    public CodecCapability? For(string? encoding) =>
        Codecs.FirstOrDefault(codec => string.Equals(codec.Encoding, encoding, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// What a video encoder is set to, or what is asked of it: every member the camera does not carry is
/// null. As a request, a null member means "leave it as it is".
/// </summary>
public sealed record EncoderSettings(
    string? Encoding = null,
    int? Width = null,
    int? Height = null,
    double? FrameRate = null,
    int? GovLength = null,
    int? BitrateKbps = null,
    RateControlMode? RateControl = null,
    double? Quality = null,
    string? Profile = null);

/// <summary>One field the camera did not take as asked, and what it holds instead.</summary>
public sealed record EncoderDifference(string Field, string Wanted, string Actual);

/// <summary>A field of a request that is not within what the camera offers.</summary>
public sealed record EncoderFieldError(string Field, string Message);

/// <summary>Reads and sets a profile's video encoder over ONVIF. The members never log or show a login.</summary>
public interface IStreamConfig
{
    /// <summary>What the profile's encoder can be set to.</summary>
    Task<EncoderCapabilities> GetOptionsAsync(string profileToken, CancellationToken cancellationToken);

    /// <summary>What the profile's encoder is set to now.</summary>
    Task<EncoderSettings> GetCurrentAsync(string profileToken, CancellationToken cancellationToken);

    /// <summary>True when the encoder configuration of the profile is used by more than one profile of the camera (UseCount above 1): a change to it changes them all.</summary>
    Task<bool> IsSharedAsync(string profileToken, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the members of <paramref name="wanted"/> that are not null (and persists them), then reads the
    /// encoder back and returns what the camera holds now; a camera may have clamped a value. Null when the
    /// set went through and the read-back did not (the camera refused or did not answer it).
    /// </summary>
    Task<EncoderSettings?> ApplyAsync(string profileToken, EncoderSettings wanted, CancellationToken cancellationToken);
}

/// <summary>A seam for the settings ONVIF does not carry (H.265+, smart codecs): a later task adds vendor implementations. None exists yet.</summary>
public interface IVendorStreamTuning
{
    /// <summary>The names of the vendor switches this camera has.</summary>
    Task<IReadOnlyList<string>> SwitchesAsync(string profileToken, CancellationToken cancellationToken);
}

/// <summary>Words for codecs, resolutions and rates, used by the messages the API and the logs show.</summary>
public static class EncoderWords
{
    /// <summary>"H264" as "H.264", "H265" as "H.265"; anything else as the camera wrote it, cut to harmless characters.</summary>
    public static string Codec(string? encoding) => encoding?.ToUpperInvariant() switch
    {
        "H264" => "H.264",
        "H265" => "H.265",
        null => "unknown",
        _ => "another codec",
    };

    public static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>What a request asks for, in words that hold no address: "2560×1440 at 25 fps for H.265".</summary>
    public static string Describe(EncoderSettings wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var parts = new List<string>();
        if (wanted.Width is { } width && wanted.Height is { } height)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{width}×{height}"));
        }

        if (wanted.FrameRate is { } rate)
        {
            parts.Add($"{Number(rate)} fps");
        }

        string text = parts.Count == 0 ? "these settings" : string.Join(" at ", parts);
        return wanted.Encoding is { } codec ? $"{text} for {Codec(codec)}" : text;
    }
}
