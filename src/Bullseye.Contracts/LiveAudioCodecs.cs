namespace Bullseye.Contracts.Media;

/// <summary>
/// The codecs a live audio listener may ask for (<c>/live/{camera}/{stream}/audio?codec=</c>): the camera's own
/// (<see cref="Pass"/>), or Opus. Only what is served is listed, so the control host and the media core refuse anything
/// else up front; FLAC and AAC are not (the FLAC branches of the transcoder are a parked fallback).
/// </summary>
public static class LiveAudioCodecs
{
    /// <summary>The camera's audio as it came.</summary>
    public const string Pass = "pass";

    /// <summary>Opus: the camera's own when it sends Opus, else the stream's one shared transcode.</summary>
    public const string Opus = "opus";

    /// <summary>Every codec served, in the order a message names them.</summary>
    public static IReadOnlyList<string> Served { get; } = [Pass, Opus];

    /// <summary>The codecs, as a message names them: "pass or opus".</summary>
    public static string Named { get; } = string.Join(" or ", Served);

    /// <summary>True when <paramref name="codec"/> is one served, spelled exactly.</summary>
    public static bool IsServed([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? codec) => codec is not null && Served.Contains(codec, StringComparer.Ordinal);
}
