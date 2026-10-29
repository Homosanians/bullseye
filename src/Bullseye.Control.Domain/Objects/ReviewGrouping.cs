namespace Bullseye.Control.Domain.Objects;

/// <summary>
/// Which review item an object belongs to (D19): chosen by the object's own times, never by "the camera's latest item", so that
/// the items of one camera never overlap, whatever order the objects arrive in. An item's end is null while it is open.
/// <para>
/// Two items of a camera never overlap: an item ends before the next one starts. Only the camera's latest item can be open; an
/// open item reaches at most <see cref="MaxLength"/> past its start, and an item with a next one ends at
/// <see cref="EndBefore"/> at the latest.
/// </para>
/// </summary>
public static class ReviewGrouping
{
    /// <summary>An object joins an item when it starts no later than the item's end plus this.</summary>
    public static readonly TimeSpan Join = TimeSpan.FromSeconds(30);

    /// <summary>No review item spans more than this; past it, a new item starts.</summary>
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(30);

    /// <summary>An object with no update for this long counts as ended at its last update (end_reason 'idle').</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>How long before the next item's start an item ends at the latest, so that the two never touch.</summary>
    public static readonly TimeSpan EndBefore = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// The item an object belongs to, chosen by the object's own times: the item whose span, widened by Join at its
    /// end, holds the object's start within MaxLength; else the next item when it starts within Join after the
    /// object's end (its start moves back, within MaxLength), when that item is closed; else none (a new item).
    /// </summary>
    /// <param name="objectStart">When the object started.</param>
    /// <param name="objectEnd">When it ended; null while it is open, which reaches any item after it.</param>
    /// <param name="itemAtOrBefore">The camera's item that starts at or before <paramref name="objectStart"/>.</param>
    /// <param name="itemAfter">The camera's first item that starts after <paramref name="objectStart"/>.</param>
    public static ReviewChoice Choose(DateTimeOffset objectStart, DateTimeOffset? objectEnd,
        ReviewSpan? itemAtOrBefore, ReviewSpan? itemAfter)
    {
        if (itemAtOrBefore is { } before && objectStart - before.Start <= MaxLength)
        {
            // An open item reaches its maximum length; a closed one, its end and Join.
            DateTimeOffset reach = before.End is { } end ? end + Join : before.Start + MaxLength;
            if (objectStart <= reach)
            {
                DateTimeOffset? grown = before.End is { } was && objectEnd is { } ended ? Latest(was, ended) : null;
                return new ReviewChoice.Into(before.Id, before.Start, Bound(before.Start, grown, itemAfter));
            }
        }

        // Only a closed next item is joined from before: an open one's members may run to any time, so moving its start back could
        // leave them outside the span its bounds then allow. The object opens an item of its own that ends before the open one starts.
        if (itemAfter is { End: { } afterEnd } after)
        {
            // An open object runs into the next item; an ended one reaches it when the item starts within Join of its end.
            bool reaches = objectEnd is not { } ended || after.Start - ended <= Join;
            DateTimeOffset far = Latest(afterEnd, objectEnd ?? afterEnd);
            if (reaches && far - objectStart <= MaxLength)
            {
                return new ReviewChoice.Into(after.Id, objectStart, far);
            }
        }

        return new ReviewChoice.New(objectStart, Bound(objectStart, objectEnd, itemAfter));
    }

    /// <summary>
    /// The end of an item that starts at <paramref name="start"/> and would end at <paramref name="end"/> (null while open), within the
    /// rules: no later than <see cref="MaxLength"/> past its start, and before the start of <paramref name="next"/>, the camera's next
    /// item, by <see cref="EndBefore"/>. An item with a next one is never open. Never before its start.
    /// </summary>
    public static DateTimeOffset? Bound(DateTimeOffset start, DateTimeOffset? end, ReviewSpan? next)
    {
        DateTimeOffset limit = start + MaxLength;
        if (next is not null && next.Start - EndBefore < limit)
        {
            limit = next.Start - EndBefore;
        }

        if (end is null && next is null)
        {
            return null;
        }

        DateTimeOffset bounded = end is { } at && at < limit ? at : limit;
        return bounded < start ? start : bounded;
    }

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}

/// <summary>A review item's span: its end is null while it is open.</summary>
public sealed record ReviewSpan(string Id, DateTimeOffset Start, DateTimeOffset? End);

/// <summary>What <see cref="ReviewGrouping.Choose"/> decided.</summary>
public abstract record ReviewChoice
{
    /// <summary>The object joins the item, which then spans these times.</summary>
    public sealed record Into(string ItemId, DateTimeOffset NewStart, DateTimeOffset? NewEnd) : ReviewChoice;

    /// <summary>The object opens a new item with these times.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "The name is the one the task's interface gives: ReviewChoice.Into and New.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name is the one the task's interface gives: ReviewChoice.Into and New.")]
    public sealed record New(DateTimeOffset Start, DateTimeOffset? End) : ReviewChoice;
}
