namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// The labels the detector reports (1d D2: every model's classes are mapped to these three). A camera's
/// <c>detection.labels</c> and an alert zone's labels are each a list of them.
/// </summary>
public static class DetectorLabels
{
    public const string Person = "person";
    public const string Vehicle = "vehicle";
    public const string Animal = "animal";

    /// <summary>Every label, in the order the settings and the zone editor list them.</summary>
    public static IReadOnlyList<string> All { get; } = [Person, Vehicle, Animal];

    /// <summary>The labels in plain words, for a message: "person, vehicle or animal".</summary>
    public const string Words = "person, vehicle or animal";

    /// <summary>True for one of <see cref="All"/>, spelled exactly.</summary>
    public static bool IsKnown(string? label) => label is Person or Vehicle or Animal;
}
