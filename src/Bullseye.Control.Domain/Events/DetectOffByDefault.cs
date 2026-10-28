namespace Bullseye.Control.Domain.Events;

/// <summary>
/// The camera event types whose Detect (<c>events.record.&lt;source&gt;.&lt;kind&gt;</c>) is off until a layer switches it on (owner,
/// 2026-10-27: "Input signal, image too dark, object count, scene change should be off for detect by default"). Every other type
/// is on when no layer names it. A value stored globally or on a camera wins both ways.
/// <para>
/// The rule is by kind, for both camera sources: the input kind, and a vendor kind (<c>vendor.</c> and its topic) whose topic is
/// one of <see cref="VendorTopics"/> or under it, without case, whatever its suffix. A scene change the topic map names as
/// <c>tamper</c> is tamper, and tamper stays on.
/// </para>
/// </summary>
public static class DetectOffByDefault
{
    /// <summary>The named kinds that start off: a wired input (input signal).</summary>
    public static IReadOnlyList<string> Kinds { get; } = [CameraEventKinds.IoInput];

    /// <summary>The topic branches whose vendor kinds start off: image too dark, scene change and object count.</summary>
    public static IReadOnlyList<string> VendorTopics { get; } =
    [
        "VideoSource/ImageTooDark",
        "VideoSource/GlobalSceneChange",
        "RuleEngine/CountAggregation",
    ];

    /// <summary>True for a camera source and kind whose Detect is off when no layer sets it.</summary>
    public static bool Applies(string source, string kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        if (!CameraEventSources.IsKnown(source))
        {
            return false;
        }

        if (Kinds.Contains(kind, StringComparer.Ordinal))
        {
            return true;
        }

        if (!kind.StartsWith(CameraEventKinds.VendorPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string topic = kind[CameraEventKinds.VendorPrefix.Length..];
        return VendorTopics.Any(branch => EventClasses.IsUnder(topic, branch));
    }
}
