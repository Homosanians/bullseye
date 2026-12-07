namespace Bullseye.Ai.Domain.Tracking;

/// <summary>
/// The labels the detector mixes up on one object: at night a walking person is read as an animal on some pictures and a person on
/// others. Within a group one object keeps one track whatever each picture's label; a label outside every group is a group of its own.
/// </summary>
public static class LabelGroups
{
    /// <summary>The label that wins its group once a box of it is sure enough to start a track (<see cref="ByteTracker"/>).</summary>
    public const string Person = "person";

    private const string Animal = "animal";

    private const string Living = "person|animal";

    /// <summary>The group of <paramref name="label"/>: the label itself when it is in none.</summary>
    public static string Of(string label) => label is Person or Animal ? Living : label;

    /// <summary>Whether <paramref name="label"/> belongs to <paramref name="group"/>.</summary>
    public static bool Same(string group, string label) => string.Equals(group, Of(label), StringComparison.Ordinal);

    /// <summary>Every label in a group with one of <paramref name="labels"/>.</summary>
    public static IEnumerable<string> Mates(IEnumerable<string> labels) =>
        labels.Any(label => IsGrouped(Of(label))) ? [Person, Animal] : [];

    /// <summary>Whether the group holds more than one label.</summary>
    public static bool IsGrouped(string group) => string.Equals(group, Living, StringComparison.Ordinal);
}
