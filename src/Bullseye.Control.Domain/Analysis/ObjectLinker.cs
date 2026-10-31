namespace Bullseye.Control.Domain.Analysis;

/// <summary>An object as the linker sees it: its id, label and span. An open object has no end yet.</summary>
public sealed record LinkCandidate(string Id, string Label, DateTimeOffset Start, DateTimeOffset? End);

/// <summary>
/// D16: when one of our objects ends, it is linked to each Profile M object of the same camera with a matching label that overlaps it by
/// at least <see cref="MinOverlap"/> or starts within <see cref="StartWithin"/> of it, scored by the temporal IoU. The reverse runs when a
/// Profile M object ends. A link is a row of its own: neither object changes.
/// </summary>
public static class ObjectLinker
{
    /// <summary>The reason a link of this rule is stored with.</summary>
    public const string SameMoment = "same_moment";

    public static readonly TimeSpan MinOverlap = TimeSpan.FromSeconds(1), StartWithin = TimeSpan.FromSeconds(2);

    /// <summary>D16: the Profile M objects of the camera that ours links to, with the temporal IoU as score.</summary>
    /// <remarks>
    /// The linker runs when one side ends. A side still open is taken to last at least until the ended one's end: it was still seen then.
    /// The rule is symmetric in time, so the reverse direction asks with the camera's object as <paramref name="ours"/>.
    /// </remarks>
    public static IReadOnlyList<(string ObjectId, double Score)> Links(LinkCandidate ours, IReadOnlyList<LinkCandidate> theirs)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        var links = new List<(string ObjectId, double Score)>();
        foreach (LinkCandidate other in theirs)
        {
            if (other.Id == ours.Id || !LabelsMatch(ours.Label, other.Label))
            {
                continue;
            }

            DateTimeOffset ourEnd = EndOf(ours, other);
            DateTimeOffset theirEnd = EndOf(other, ours);
            TimeSpan overlap = Min(ourEnd, theirEnd) - Max(ours.Start, other.Start);
            TimeSpan apart = (ours.Start - other.Start).Duration();
            if (overlap < MinOverlap && apart > StartWithin)
            {
                continue;
            }

            TimeSpan union = Max(ourEnd, theirEnd) - Min(ours.Start, other.Start);
            double shared = Math.Max(0, overlap.TotalMilliseconds);
            double score = union <= TimeSpan.Zero ? 1 : shared / union.TotalMilliseconds;
            links.Add((other.Id, score));
        }

        return links;
    }

    /// <summary>
    /// Whether our label and the camera's name the same kind of thing: the same word (in any case), or our <c>vehicle</c> and the
    /// camera's <c>car</c>.
    /// </summary>
    public static bool LabelsMatch(string ours, string theirs)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);
        if (string.Equals(ours, theirs, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsVehicle(ours) && IsVehicle(theirs);
    }

    private static bool IsVehicle(string label) =>
        string.Equals(label, DetectorLabels.Vehicle, StringComparison.OrdinalIgnoreCase) || string.Equals(label, "car", StringComparison.OrdinalIgnoreCase);

    // An open side lasts at least to the other's end (or its own start, when both are open).
    private static DateTimeOffset EndOf(LinkCandidate side, LinkCandidate other) =>
        side.End ?? Max(side.Start, other.End ?? other.Start);

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
