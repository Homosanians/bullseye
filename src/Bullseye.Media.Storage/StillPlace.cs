namespace Bullseye.Media.Storage;

/// <summary>
/// Where the picture of a moment is in a segment's file: the init segment is the bytes <c>[0, InitLength)</c>, and the fragment
/// that starts with the keyframe is <c>[FragmentStart, FragmentEnd)</c>. Nothing else of the file is needed to show one frame.
/// </summary>
/// <param name="Segment">The segment, as the index has it.</param>
/// <param name="InitLength">How many bytes of the file's start are the init segment (ftyp and moov).</param>
/// <param name="FragmentStart">The byte where the fragment of the keyframe starts.</param>
/// <param name="FragmentEnd">The byte after its last: where the next fragment starts, or the end of the segment's whole fragments.</param>
/// <param name="KeyframeUtc">The time of the keyframe.</param>
/// <param name="FromFile">
/// True when the index has no keyframe offsets for this segment (its row was made from the file): only <see cref="Segment"/> is
/// known, and the offsets and the time are found by walking the file's box headers.
/// </param>
/// <param name="SegmentOpen">True while the segment is being written: no picture is made from it.</param>
public sealed record StillPlace(
    IndexedSegment Segment,
    long InitLength,
    long FragmentStart,
    long FragmentEnd,
    DateTimeOffset KeyframeUtc,
    bool FromFile,
    bool SegmentOpen);
