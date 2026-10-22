using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// One built frame. <paramref name="Sample"/> is what the timeline said about its
/// timestamp.
/// </summary>
public readonly record struct BuiltAccessUnit(AccessUnit Unit, TimelineSample Sample);

/// <summary>
/// How far the chain of parameter sets of a keyframe was followed before it broke: the number
/// of each set that was looked for, and null for the ones that were never reached. The last
/// number that is not null is where it broke: that set is not known, or, with
/// <paramref name="CutOff"/>, it is known but ends before it names the next one. With no number
/// at all, the first slice ended before it named its picture parameter set, or named one that
/// does not exist.
/// </summary>
public readonly record struct UnresolvedChain(int? PictureSet, int? SequenceSet, int? VideoSet, bool CutOff)
{
    /// <summary>Says in words which set was looked for and what was wrong with it.</summary>
    public override string ToString()
    {
        if (PictureSet is not { } picture)
        {
            return "its first slice names no picture parameter set that can be read";
        }

        string broken = $"picture parameter set {picture}";
        if (SequenceSet is { } sequence)
        {
            broken = $"sequence parameter set {sequence}, named by {broken},";
            if (VideoSet is { } video)
            {
                broken = $"video parameter set {video}, named by sequence parameter set {sequence} of picture parameter set {picture},";
            }
        }

        return CutOff ? $"{broken} ends before it names the set it is built on" : $"{broken} is not known";
    }
}

/// <summary>
/// A slice that named a picture parameter set that is not among the ones its group of pictures
/// left with. <paramref name="Named"/> is the number the slice named, or null when it named a
/// number no picture parameter set can have. <paramref name="SequenceSet"/> is the number of the
/// group's sequence parameter set and <paramref name="Configured"/> the numbers of the picture
/// parameter sets on it that the group's keyframe left with, in rising order.
/// </summary>
public readonly record struct PictureSetMismatch(int? Named, int SequenceSet, IReadOnlyList<int> Configured)
{
    public bool Equals(PictureSetMismatch other) =>
        Named == other.Named && SequenceSet == other.SequenceSet && (Configured ?? []).SequenceEqual(other.Configured ?? []);

    public override int GetHashCode() => HashCode.Combine(Named, SequenceSet, (Configured ?? []).Count);
}

/// <summary>
/// Turns the NAL units of one received frame into an <see cref="AccessUnit"/>: Annex B
/// bytes, the keyframe flag from the NAL types, and the time from the stream's timeline.
/// Every keyframe leaves with the parameter sets its group of pictures may use, and with no
/// others: the sequence parameter set named by the picture parameter set its first slice names,
/// for H.265 the video parameter set that one names, and every picture parameter set known at
/// that moment that names this sequence parameter set, in the order of their numbers. A stream
/// may use several on one sequence set, one for I slices and another for the rest. The sets are
/// taken from the frame itself, from an earlier frame, or from the camera's description. So a
/// recording or a viewer can start at any keyframe, and "the" sequence set of a keyframe is the
/// right one however many the stream has. A keyframe whose chain of sets is not all known is
/// not delivered.
/// <para>
/// Those sets are the configuration of the group of pictures, as they were at the keyframe.
/// Every slice of every frame is asked which picture parameter set it names. One of the
/// configuration is fine. Any other is not: a number that was not known at the keyframe, one
/// that came in the stream after it, one on another sequence set, or one that was sent again
/// with other content since the keyframe. A consumer that holds the configuration of the
/// keyframe (an MP4 segment) could not decode such a frame, so it and every frame up to the
/// next keyframe are thrown away and counted in <see cref="OutOfChainFrames"/>. The frames of
/// the group that left before it stay delivered. The next keyframe sets the configuration up
/// anew, with whatever sets are known by then; when it is another one, the keyframe carries
/// other sets, which is an ordinary change of configuration to whoever reads them. A parameter
/// set that a frame other than a keyframe brings is remembered; it stays in the frame only
/// when it is a set of the configuration again, unchanged. Frames before the session's first
/// keyframe have no group and pass as they are.
/// </para>
/// One builder per session; the timeline is the stream's and outlives it.
/// </summary>
public sealed class VideoAccessUnitBuilder
{
    /// <summary>
    /// The most bytes one parameter set may have. Real ones are tens of bytes, a few hundred
    /// with scaling lists.
    /// </summary>
    public const int MaxParameterSetBytes = 4096;

    /// <summary>
    /// The most picture parameter sets an H.264 keyframe leaves with. H.264 has 256 numbers, but
    /// the avcC record of an MP4 file counts its picture sets in one byte, so a keyframe with all
    /// 256 could never be written. H.265 has 64 numbers and needs no such limit.
    /// </summary>
    public const int MaxH264GroupPictureSets = 255;

    private static readonly int[] H264ParameterSetTypes = [7, 8];
    private static readonly int[] H265ParameterSetTypes = [32, 33, 34];

    private readonly VideoCodec _codec;
    private readonly StreamTimeline _timeline;
    private readonly int[] _parameterSetTypes;

    // The newest parameter set under each number, for each type in the order of _parameterSetTypes.
    // A set that comes again under its number takes the place of the one before, so a type never
    // has more sets here than it has numbers (ParameterSetIds.Count). A camera normally has one.
    private readonly SortedList<int, byte[]>[] _parameterSets;

    // The sets the last delivered keyframe left with. None before the first, and none while its
    // group is given up.
    private Group? _group;

    // Whether any keyframe was delivered yet. Before that there is no group to give up.
    private bool _keyframeDelivered;

    // Set from an access unit that was thrown away for its picture set, or a keyframe whose sets
    // are not known, until the next keyframe is delivered: what comes between leans on what is gone.
    private bool _groupGivenUp;

    /// <param name="codec">The codec of the track.</param>
    /// <param name="timeline">The stream's video timeline, shared by every session of the stream.</param>
    /// <param name="describedParameterSets">
    /// Parameter sets from the camera's description (SDP), with or without start codes.
    /// Anything that is not a parameter set is ignored.
    /// </param>
    public VideoAccessUnitBuilder(
        VideoCodec codec,
        StreamTimeline timeline,
        IEnumerable<ReadOnlyMemory<byte>>? describedParameterSets = null)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        _codec = codec;
        _timeline = timeline;
        _parameterSetTypes = codec == VideoCodec.H264 ? H264ParameterSetTypes : H265ParameterSetTypes;
        _parameterSets = [.. _parameterSetTypes.Select(_ => new SortedList<int, byte[]>())];

        if (describedParameterSets is not null)
        {
            // A description is untrusted too. There is no frame to refuse here, so what passes
            // a bound is left out: a set that is too large, one whose number does not exist, and
            // one that ends before its number, and one that holds a sequence no unit may hold, which
            // would be cut apart in the frame it is put in front of. Zero bytes at its end are
            // padding and are cut off, as the depacketizer cuts them off a unit of the stream.
            foreach (ReadOnlyMemory<byte> nal in describedParameterSets)
            {
                ReadOnlyMemory<byte> bare = WithoutStartCode(nal);
                bare = bare[..(bare.Span.LastIndexOfAnyExcept((byte)0) + 1)];
                if (bare.Length <= MaxParameterSetBytes
                    && !NalUnits.HasStartCodeEmulation(bare.Span)
                    && ParameterSetIds.TryRead(_codec, bare.Span, out int id))
                {
                    Remember(bare, id);
                }
            }
        }
    }

    /// <summary>
    /// Access units refused for their parameter sets: one larger than
    /// <see cref="MaxParameterSetBytes"/>, one whose number does not exist, or more sets of a
    /// type than the type has numbers.
    /// </summary>
    public long RefusedAccessUnits { get; private set; }

    /// <summary>
    /// Keyframes thrown away because the parameter sets they use could not be found: the first
    /// slice ends before it names its picture parameter set, or a set in the chain from there
    /// was never sent, or ends before it names the next. They cannot be decoded, and another
    /// set is not put in their place on a guess.
    /// </summary>
    public long UnresolvedKeyframes { get; private set; }

    /// <summary>What was looked for and not found for the keyframe counted last in <see cref="UnresolvedKeyframes"/>.</summary>
    public UnresolvedChain LastUnresolved { get; private set; }

    /// <summary>
    /// Access units thrown away because they do not belong to a group of pictures that can be
    /// decoded with the parameter sets its keyframe left with: one with a slice that names a
    /// picture parameter set that is not among them (the keyframe itself, when one of its own
    /// slices does), and every access unit after such a one, or after a keyframe counted in
    /// <see cref="UnresolvedKeyframes"/>, up to the next keyframe.
    /// </summary>
    public long OutOfChainFrames { get; private set; }

    /// <summary>
    /// Times a slice named a picture parameter set that is not among its group's. Once per group:
    /// the access units thrown away after it are counted in <see cref="OutOfChainFrames"/> only.
    /// </summary>
    public long PictureSetMismatches { get; private set; }

    /// <summary>What the slice named and what its group had, for the mismatch counted last in <see cref="PictureSetMismatches"/>.</summary>
    public PictureSetMismatch LastMismatch { get; private set; }

    /// <summary>The parameter sets remembered for the next keyframe, of every type together.</summary>
    public int RememberedParameterSets => _parameterSets.Sum(sets => sets.Count);

    /// <summary>
    /// The bytes of the parameter sets remembered for the next keyframe. Never more than
    /// <see cref="MaxRememberedParameterSetBytes"/>.
    /// </summary>
    public int RememberedParameterSetBytes => _parameterSets.Sum(sets => sets.Values.Sum(set => set.Length));

    /// <summary>
    /// The most bytes of parameter sets that are ever remembered for a codec: one set of
    /// <see cref="MaxParameterSetBytes"/> under every number its types have. H.264: 32 + 256
    /// numbers, 1,179,648 bytes. H.265: 16 + 16 + 64 numbers, 393,216 bytes. A keyframe is
    /// given one sequence set, for H.265 one video set, and at most every picture set (H.264:
    /// <see cref="MaxH264GroupPictureSets"/> of them), so no more than this is ever put in front
    /// of one.
    /// <para>
    /// So the bytes of a delivered frame are at most C + 4 N + (T - 1 + P)(S + 4): C the byte cap
    /// of the depacketizer and N its unit limit (<see cref="VideoDepacketizer.UnitLimitFor"/>),
    /// each unit behind a start code of four bytes; T the parameter set types of the codec (2 or
    /// 3), of which all but the picture sets are put in front of a keyframe once; P the picture
    /// sets on the keyframe's sequence set, at most 255 for H.264 and 64 for H.265; and S
    /// <see cref="MaxParameterSetBytes"/>. For the default cap of 8 MiB that is 8 MiB + 32 KiB
    /// + 256 x 4100 bytes for H.264, a little over 9 MiB.
    /// </para>
    /// </summary>
    public static int MaxRememberedParameterSetBytes(VideoCodec codec) =>
        (codec == VideoCodec.H264 ? H264ParameterSetTypes : H265ParameterSetTypes).Sum(type => ParameterSetIds.Count(codec, type)) * MaxParameterSetBytes;

    /// <summary>
    /// Builds the access unit for one frame. <paramref name="nalUnits"/> may carry Annex B
    /// start codes or not, and are copied, so the caller may reuse its buffers afterwards.
    /// <paramref name="rtpTimestamp"/> is the raw 32-bit value from the RTP header.
    /// Returns null when the units hold no picture: parameter sets sent on their own are
    /// remembered for the next keyframe and do not move the timeline. Returns null as well,
    /// and counts it in <see cref="RefusedAccessUnits"/>, for units whose parameter sets pass
    /// a bound; nothing of those is remembered or copied. And returns null, counting it in
    /// <see cref="UnresolvedKeyframes"/>, for a keyframe whose parameter sets are not known.
    /// And returns null, counting it in <see cref="OutOfChainFrames"/>, for a frame with a slice
    /// that names a picture parameter set its group's keyframe did not leave with, and for every frame
    /// after one that was thrown away for its sets, until the next keyframe. What is thrown
    /// away does not move the timeline.
    /// </summary>
    public BuiltAccessUnit? Build(IReadOnlyList<ReadOnlyMemory<byte>> nalUnits, uint rtpTimestamp)
    {
        ArgumentNullException.ThrowIfNull(nalUnits);
        if (!ParameterSetsWithinBounds(nalUnits))
        {
            RefusedAccessUnits++;
            return null;
        }

        var nals = new List<ReadOnlyMemory<byte>>(nalUnits.Count);
        bool hasPicture = false;
        bool isKeyframe = false;
        foreach (ReadOnlyMemory<byte> unit in nalUnits)
        {
            ReadOnlyMemory<byte> nal = WithoutStartCode(unit);
            if (!HasHeader(nal))
            {
                continue;
            }

            nals.Add(nal);
            int type = NalUnits.TypeOf(_codec, nal.Span);
            hasPicture |= IsPicture(type);
            isKeyframe |= NalUnits.IsKeyframeNal(_codec, type);
        }

        foreach (ReadOnlyMemory<byte> nal in nals)
        {
            // A set that ends before its number is not remembered: under a guessed number it could
            // take the place of a good set. The frame it came in is delivered all the same.
            if (ParameterSetIds.TryRead(_codec, nal.Span, out int id))
            {
                Remember(nal, id);
            }
        }

        if (!hasPicture)
        {
            return null;
        }

        if (isKeyframe)
        {
            if (GroupOf(nals) is not { } group)
            {
                // The frames behind it lean on it; the group before it says nothing about them.
                // Before the first keyframe that was delivered there is no group to give up: those
                // frames stay what they were, frames before a keyframe, for whoever counts them.
                UnresolvedKeyframes++;
                _groupGivenUp |= _keyframeDelivered;
                _group = null;
                return null;
            }

            if (NamesASetOutside(nals, group))
            {
                _group = null;
                return null;
            }

            nals = WithItsSets(nals, group);
            _group = group;
            _keyframeDelivered = true;
            _groupGivenUp = false;
        }
        else if (_groupGivenUp)
        {
            OutOfChainFrames++;
            return null;
        }
        else if (_group is { } current)
        {
            if (NamesASetOutside(nals, current))
            {
                return null;
            }

            nals = WithoutOtherSets(nals, current);
        }

        TimelineSample sample = _timeline.Map(rtpTimestamp, isKeyframe);
        return new BuiltAccessUnit(new AccessUnit(sample.Time, isKeyframe, ToAnnexB(nals)), sample);
    }

    private static ReadOnlyMemory<byte> WithoutStartCode(ReadOnlyMemory<byte> nal)
    {
        ReadOnlySpan<byte> data = nal.Span;
        if (data.Length >= 4 && data[0] == 0 && data[1] == 0 && data[2] == 0 && data[3] == 1)
        {
            return nal[4..];
        }

        if (data.Length >= 3 && data[0] == 0 && data[1] == 0 && data[2] == 1)
        {
            return nal[3..];
        }

        return nal;
    }

    private static byte[] ToAnnexB(List<ReadOnlyMemory<byte>> nals)
    {
        int length = 0;
        foreach (ReadOnlyMemory<byte> nal in nals)
        {
            length += 4 + nal.Length;
        }

        byte[] data = new byte[length];
        int position = 0;
        foreach (ReadOnlyMemory<byte> nal in nals)
        {
            data[position + 3] = 1;
            nal.Span.CopyTo(data.AsSpan(position + 4));
            position += 4 + nal.Length;
        }

        return data;
    }

    /// <summary>The H.265 header is two bytes; a shorter unit cannot be classified.</summary>
    private bool HasHeader(ReadOnlyMemory<byte> nal) => nal.Length >= (_codec == VideoCodec.H264 ? 1 : 2);

    /// <summary>Coded slices. H.264: types 1 to 5. H.265: types 0 to 31.</summary>
    private bool IsPicture(int type) => _codec == VideoCodec.H264 ? type is >= 1 and <= 5 : type <= 31;

    /// <summary>H.264: 9. H.265: 35. When present it must stay the first unit of the frame.</summary>
    private bool IsAccessUnitDelimiter(int type) => type == (_codec == VideoCodec.H264 ? 9 : 35);

    /// <summary>
    /// Whether every parameter set among the units may be remembered: none larger than one may
    /// be, each with a number its type has, and no more of a type than the type has numbers (a
    /// frame has no use for the same number twice, and a flood of them is not a frame). Looked
    /// at before anything is copied or remembered, so that units past a bound leave the sets of
    /// earlier frames as they were.
    /// </summary>
    private bool ParameterSetsWithinBounds(IReadOnlyList<ReadOnlyMemory<byte>> nalUnits)
    {
        Span<int> counts = stackalloc int[_parameterSetTypes.Length];
        for (int i = 0; i < nalUnits.Count; i++)
        {
            ReadOnlyMemory<byte> nal = WithoutStartCode(nalUnits[i]);
            if (!HasHeader(nal))
            {
                continue;
            }

            int type = NalUnits.TypeOf(_codec, nal.Span);
            int index = Array.IndexOf(_parameterSetTypes, type);
            if (index < 0)
            {
                continue;
            }

            if (++counts[index] > ParameterSetIds.Count(_codec, type)
                || nal.Length > MaxParameterSetBytes
                || ParameterSetIds.Read(_codec, nal.Span, out _) == ParameterSetRead.NoSuchNumber)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Keeps a parameter set under its number, in the place of the one that had it. A set
    /// that comes again unchanged, as with every keyframe of most cameras, is not copied again.
    /// </summary>
    private void Remember(ReadOnlyMemory<byte> nal, int id)
    {
        SortedList<int, byte[]> sets = _parameterSets[Array.IndexOf(_parameterSetTypes, NalUnits.TypeOf(_codec, nal.Span))];
        if (!sets.TryGetValue(id, out byte[]? known) || !nal.Span.SequenceEqual(known))
        {
            sets[id] = nal.ToArray();
        }
    }

    /// <summary>
    /// Whether a slice among the units names a picture parameter set that is not one of the
    /// group's. Every slice that has a slice header is asked, not only the first of the picture.
    /// When one does, the access unit is counted as thrown away, with what it named, and the
    /// group is given up until the next keyframe. A slice that ends before its number names
    /// nothing and is passed over: it is a damaged frame for the decoder, as after any loss, not
    /// a frame that needs another set. Each slice costs one read of its first bytes, at most 128
    /// of them.
    /// </summary>
    private bool NamesASetOutside(List<ReadOnlyMemory<byte>> nals, Group group)
    {
        foreach (ReadOnlyMemory<byte> nal in nals)
        {
            ParameterSetRead read = ParameterSetIds.ReadPictureSetOfSlice(_codec, nal.Span, out int named);
            if (read == ParameterSetRead.NoSuchNumber || (read == ParameterSetRead.Found && !StillHolds(group, named)))
            {
                PictureSetMismatches++;
                LastMismatch = new PictureSetMismatch(read == ParameterSetRead.Found ? named : null, group.Ids[^1], [.. group.PictureSets.Keys]);
                // Before the first keyframe that was delivered there is no group to give up: when the
                // session's first keyframe is the one thrown away here, the frames behind it stay
                // frames before a keyframe, as after a first keyframe whose sets are not known.
                OutOfChainFrames++;
                _groupGivenUp = _keyframeDelivered;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the picture set of this number is one the group left with and is still what it
    /// was then, together with the sets above it. A set that was sent again with other content
    /// since the keyframe is what a decoder uses from then on, and no longer what the group's
    /// consumer holds.
    /// </summary>
    private bool StillHolds(Group group, int pictureSet)
    {
        if (!group.PictureSets.TryGetValue(pictureSet, out byte[]? left) || !IsStill(_parameterSets.Length - 1, pictureSet, left))
        {
            return false;
        }

        for (int index = 0; index < group.Sets.Length; index++)
        {
            if (!IsStill(index, group.Ids[index], group.Sets[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the set remembered now under a number is the one given. A set that came again unchanged is the same array.</summary>
    private bool IsStill(int typeIndex, int id, byte[] set) =>
        _parameterSets[typeIndex].TryGetValue(id, out byte[]? now) && (ReferenceEquals(now, set) || now.AsSpan().SequenceEqual(set));

    /// <summary>
    /// The frame without the parameter sets it brought that are not sets of its group, unchanged.
    /// They are remembered for the next keyframe. In the frame they would reach a consumer that
    /// holds the group's configuration as a set it does not know, in the middle of a group.
    /// </summary>
    private List<ReadOnlyMemory<byte>> WithoutOtherSets(List<ReadOnlyMemory<byte>> nals, Group group)
    {
        List<ReadOnlyMemory<byte>>? kept = null;
        for (int i = 0; i < nals.Count; i++)
        {
            ReadOnlyMemory<byte> nal = nals[i];
            int index = Array.IndexOf(_parameterSetTypes, NalUnits.TypeOf(_codec, nal.Span));
            bool other = index >= 0 && !(index < group.Sets.Length
                ? nal.Span.SequenceEqual(group.Sets[index])
                : ParameterSetIds.TryRead(_codec, nal.Span, out int id) && group.PictureSets.TryGetValue(id, out byte[]? left) && nal.Span.SequenceEqual(left));
            if (other)
            {
                kept ??= nals[..i];
            }
            else
            {
                kept?.Add(nal);
            }
        }

        return kept ?? nals;
    }

    /// <summary>
    /// Finds the sets a keyframe's group may use, from its first slice: the picture set that
    /// slice names, the sequence set that one names, for H.265 the video set that one names, and
    /// then every remembered picture set that names the same sequence set. The remembered sets
    /// include the ones this frame brought. Returns null when a set in the chain from the first
    /// slice is not known or cannot be read, and says in <see cref="LastUnresolved"/> which one.
    /// </summary>
    private Group? GroupOf(List<ReadOnlyMemory<byte>> nals)
    {
        ReadOnlyMemory<byte> firstSlice = nals.Find(nal => IsPicture(NalUnits.TypeOf(_codec, nal.Span)));
        if (!ParameterSetIds.TryReadPictureSetOfSlice(_codec, firstSlice.Span, out int number))
        {
            LastUnresolved = default;
            return null;
        }

        // From the picture set upwards: the last type of _parameterSetTypes first. What was looked
        // for is kept in that order, so that a chain that breaks can be named.
        int last = _parameterSetTypes.Length - 1;
        int[] ids = new int[last];
        byte[][] sets = new byte[last][];
        Span<int?> lookedFor = [null, null, null];
        for (int index = last; index >= 0; index--)
        {
            lookedFor[last - index] = number;
            bool known = _parameterSets[index].TryGetValue(number, out byte[]? set);
            if (index < last && known)
            {
                ids[index] = number;
                sets[index] = set!;
            }

            if (!known || (index > 0 && !ParameterSetIds.TryReadNamedSet(_codec, set, out number)))
            {
                LastUnresolved = new UnresolvedChain(lookedFor[0], lookedFor[1], lookedFor[2], CutOff: known);
                return null;
            }
        }

        // Every picture set on that sequence set, the one the first slice names among them. One
        // that ends before it names its sequence set is on none.
        var pictureSets = new SortedList<int, byte[]>();
        foreach (KeyValuePair<int, byte[]> known in _parameterSets[last])
        {
            if (ParameterSetIds.TryReadNamedSet(_codec, known.Value, out int named) && named == ids[^1])
            {
                pictureSets.Add(known.Key, known.Value);
            }
        }

        // An H.264 stream with a picture set under every number: the one the first slice names
        // stays, with the lowest numbers. A slice that names the one left out costs its group.
        if (_codec == VideoCodec.H264)
        {
            for (int at = pictureSets.Count - 1; pictureSets.Count > MaxH264GroupPictureSets; at--)
            {
                if (pictureSets.Keys[at] != lookedFor[0])
                {
                    pictureSets.RemoveAt(at);
                }
            }
        }

        return new Group(ids, sets, pictureSets);
    }

    /// <summary>
    /// Returns the keyframe with exactly the sets of its group, each once: after an access unit
    /// delimiter and before everything else, video set (H.265), sequence set, and the picture
    /// sets in the order of their numbers. Other parameter sets the frame brought are remembered
    /// but left out of it: a consumer that reads "the" sequence set of a keyframe must not find
    /// one of another number first.
    /// </summary>
    private List<ReadOnlyMemory<byte>> WithItsSets(List<ReadOnlyMemory<byte>> nals, Group group)
    {
        var result = new List<ReadOnlyMemory<byte>>(nals.Count + group.Sets.Length + group.PictureSets.Count);
        result.AddRange(nals.Where(nal => IsAccessUnitDelimiter(NalUnits.TypeOf(_codec, nal.Span))));
        result.AddRange(group.Sets.Select(set => (ReadOnlyMemory<byte>)set));
        result.AddRange(group.PictureSets.Values.Select(set => (ReadOnlyMemory<byte>)set));
        foreach (ReadOnlyMemory<byte> nal in nals)
        {
            int type = NalUnits.TypeOf(_codec, nal.Span);
            if (!IsAccessUnitDelimiter(type) && !NalUnits.IsParameterSet(_codec, type))
            {
                result.Add(nal);
            }
        }

        return result;
    }

    /// <summary>
    /// The sets a group of pictures left with, as they were at its keyframe: the sets above the
    /// picture sets (H.265: video and sequence set; H.264: the sequence set) with their numbers,
    /// in the order of the types, and the picture sets under their numbers.
    /// </summary>
    private sealed record Group(int[] Ids, byte[][] Sets, SortedList<int, byte[]> PictureSets);
}
