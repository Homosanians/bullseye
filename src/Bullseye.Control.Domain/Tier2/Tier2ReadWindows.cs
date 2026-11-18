namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// The recorded extents a tier-2 job reads, per stream: what its <c>job</c> read grant covers, exactly (spec "Recorded reads by the AI
/// host"). Computed from the finished job, the same values the AI host is sent, so the grant and the reads cannot drift apart:
/// <list type="bullet">
/// <item>An offset measurement (Task 8) reads what <see cref="StreamOffsets.Reads"/> says: the sub stream over its window, the main
/// stream widened by <see cref="StreamOffsets.MaxLag"/> either way.</item>
/// <item>A module's job reads the main stream: without moments its window moved by the offset; with moments each one as
/// [moment + offset, moment + offset + 1 ms), or, on an unmeasured camera, scanned over [moment - widen, moment + widen] (the job
/// builder has already widened the window, <see cref="StreamOffsets.Window"/>). The media core's step back to the keyframe before a
/// read's start is its own and needs no room here.</item>
/// <item>A job sent to the sub stream, its main stream being gone for its moments (<see cref="Sub"/>), reads that stream over the same
/// moments, with no offset: they are on its timeline already.</item>
/// </list>
/// </summary>
public static class Tier2ReadWindows
{
    /// <summary>The name of the main stream, as a grant's window and a job's <c>read_stream</c> say it.</summary>
    public const string Main = "main";

    /// <summary>The name of the sub stream, as a grant's window and a job's <c>read_stream</c> say it.</summary>
    public const string Sub = "sub";

    /// <summary>The extents a job of <paramref name="klass"/> over [<paramref name="from"/>, <paramref name="to"/>) on the sub stream's timeline reads.</summary>
    /// <param name="stream">The stream the job reads: <see cref="Main"/> unless it was sent to <see cref="Sub"/>.</param>
    public static IReadOnlyList<RecordedExtent> Of(
        string klass, DateTimeOffset from, DateTimeOffset to, TimeSpan subToMain, TimeSpan widen, IReadOnlyList<DateTimeOffset> moments, string stream = Main)
    {
        ArgumentNullException.ThrowIfNull(moments);
        if (string.Equals(klass, Tier2Classes.Offset, StringComparison.Ordinal))
        {
            return StreamOffsets.Reads(from, to);
        }

        if (moments.Count == 0)
        {
            return [new RecordedExtent(stream, from + subToMain, to + subToMain)];
        }

        TimeSpan before = widen > TimeSpan.Zero ? widen : TimeSpan.Zero;
        TimeSpan after = widen > TimeSpan.Zero ? widen + TimeSpan.FromMilliseconds(1) : TimeSpan.FromMilliseconds(1);
        DateTimeOffset start = DateTimeOffset.MaxValue;
        DateTimeOffset end = DateTimeOffset.MinValue;
        foreach (DateTimeOffset moment in moments)
        {
            DateTimeOffset at = moment + subToMain;
            start = at - before < start ? at - before : start;
            end = at + after > end ? at + after : end;
        }

        return [new RecordedExtent(stream, start, end)];
    }
}
