using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// One built frame. <paramref name="Sample"/> is what the timeline said about its
/// timestamp. <paramref name="MissingParameterSets"/> is true for a keyframe that could
/// not be given its parameter sets, because the camera sent none in the stream or in
/// its description.
/// </summary>
public readonly record struct BuiltAccessUnit(AccessUnit Unit, TimelineSample Sample, bool MissingParameterSets);

/// <summary>
/// Turns the NAL units of one received frame into an <see cref="AccessUnit"/>: Annex B
/// bytes, the keyframe flag from the NAL types, and the time from the stream's timeline.
/// Every keyframe leaves with its parameter sets, taken from the frame itself, from an
/// earlier frame, or from the camera's description, so a recording or a viewer can start
/// at any keyframe. One builder per session; the timeline is the stream's and outlives it.
/// </summary>
public sealed class VideoAccessUnitBuilder
{
    /// <summary>
    /// The most bytes one parameter set may have. Real ones are tens of bytes, a few hundred
    /// with scaling lists.
    /// </summary>
    public const int MaxParameterSetBytes = 4096;

    private static readonly int[] H264ParameterSetTypes = [7, 8];
    private static readonly int[] H265ParameterSetTypes = [32, 33, 34];

    private readonly VideoCodec _codec;
    private readonly StreamTimeline _timeline;
    private readonly int[] _parameterSetTypes;

    // The newest parameter set under each number, for each type in the order of _parameterSetTypes.
    // A set that comes again under its number takes the place of the one before, so a type never
    // has more sets here than it has numbers (ParameterSetIds.Count). A camera normally has one.
    private readonly SortedList<int, byte[]>[] _parameterSets;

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
            // one that ends before its number.
            foreach (ReadOnlyMemory<byte> nal in describedParameterSets)
            {
                ReadOnlyMemory<byte> bare = WithoutStartCode(nal);
                if (bare.Length <= MaxParameterSetBytes && ParameterSetIds.TryRead(_codec, bare.Span, out int id))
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
    /// numbers, 1,179,648 bytes. H.265: 16 + 16 + 64 numbers, 393,216 bytes. A keyframe that
    /// lacks a type is given every remembered set of that type, so this is also the most
    /// that can be put in front of one keyframe.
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
    /// a bound; nothing of those is remembered or copied.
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

        bool missing = false;
        if (isKeyframe)
        {
            nals = WithEveryParameterSet(nals, out missing);
        }

        TimelineSample sample = _timeline.Map(rtpTimestamp);
        return new BuiltAccessUnit(new AccessUnit(sample.Time, isKeyframe, ToAnnexB(nals)), sample, missing);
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
    /// Returns the frame with every parameter-set type present. A frame that already has
    /// them all is returned untouched. Otherwise the remembered sets, which include the
    /// frame's own, are put in decoding order: after an access unit delimiter and before
    /// everything else, by type and then by number.
    /// </summary>
    private List<ReadOnlyMemory<byte>> WithEveryParameterSet(List<ReadOnlyMemory<byte>> nals, out bool missing)
    {
        missing = false;
        bool complete = true;
        foreach (int type in _parameterSetTypes)
        {
            complete &= nals.Exists(nal => NalUnits.TypeOf(_codec, nal.Span) == type);
        }

        if (complete)
        {
            return nals;
        }

        // The frame's own sets were remembered first, so the remembered sets include them.
        var result = new List<ReadOnlyMemory<byte>>(nals.Count + RememberedParameterSets);
        result.AddRange(nals.Where(nal => IsAccessUnitDelimiter(NalUnits.TypeOf(_codec, nal.Span))));
        foreach (SortedList<int, byte[]> sets in _parameterSets)
        {
            result.AddRange(sets.Values.Select(set => (ReadOnlyMemory<byte>)set));
            missing |= sets.Count == 0;
        }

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
}
