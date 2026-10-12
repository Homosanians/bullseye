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
    /// The most parameter sets of one type that an access unit may carry and that are
    /// remembered. A camera has one of each type, a few when it encodes layers; the codecs
    /// number them, and 16 is as far as the numbers of H.265 video and sequence parameter
    /// sets go. Every remembered set is put in front of each keyframe that lacks its type,
    /// so without a bound a flood of sets would be paid for again with every keyframe.
    /// </summary>
    public const int MaxParameterSetsPerType = 16;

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

    // The newest parameter sets of each type. A camera normally has one of each.
    private readonly Dictionary<int, List<byte[]>> _parameterSets = [];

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

        if (describedParameterSets is not null)
        {
            // A description is untrusted too. There is no frame to refuse here, so what passes
            // the bound is left out: sets that are too large, and those after the first few of a type.
            var described = new List<ReadOnlyMemory<byte>>();
            Span<int> counts = stackalloc int[_parameterSetTypes.Length];
            foreach (ReadOnlyMemory<byte> nal in describedParameterSets)
            {
                ReadOnlyMemory<byte> bare = WithoutStartCode(nal);
                if (!HasHeader(bare) || bare.Length > MaxParameterSetBytes)
                {
                    continue;
                }

                int index = Array.IndexOf(_parameterSetTypes, NalUnits.TypeOf(_codec, bare.Span));
                if (index >= 0 && ++counts[index] <= MaxParameterSetsPerType)
                {
                    described.Add(bare);
                }
            }

            Remember(described);
        }
    }

    /// <summary>
    /// Access units refused because they carried more parameter sets of one type than
    /// <see cref="MaxParameterSetsPerType"/>, or one larger than <see cref="MaxParameterSetBytes"/>.
    /// </summary>
    public long RefusedAccessUnits { get; private set; }

    /// <summary>The parameter sets remembered for the next keyframe, of every type together.</summary>
    public int RememberedParameterSets => _parameterSets.Values.Sum(sets => sets.Count);

    /// <summary>The bytes of the parameter sets remembered for the next keyframe.</summary>
    public int RememberedParameterSetBytes => _parameterSets.Values.Sum(sets => sets.Sum(set => set.Length));

    /// <summary>
    /// Builds the access unit for one frame. <paramref name="nalUnits"/> may carry Annex B
    /// start codes or not, and are copied, so the caller may reuse its buffers afterwards.
    /// <paramref name="rtpTimestamp"/> is the raw 32-bit value from the RTP header.
    /// Returns null when the units hold no picture: parameter sets sent on their own are
    /// remembered for the next keyframe and do not move the timeline. Returns null as well,
    /// and counts it in <see cref="RefusedAccessUnits"/>, for units with more parameter sets
    /// than the bound allows; nothing of those is remembered or copied.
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

        Remember(nals);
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
    /// Whether the units carry no more parameter sets of any type than may be remembered, and
    /// none larger than one may be. Looked at before anything is copied or remembered, so that
    /// units past the bound leave the sets of earlier frames as they were.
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

            int index = Array.IndexOf(_parameterSetTypes, NalUnits.TypeOf(_codec, nal.Span));
            if (index >= 0 && (nal.Length > MaxParameterSetBytes || ++counts[index] > MaxParameterSetsPerType))
            {
                return false;
            }
        }

        return true;
    }

    private void Remember(List<ReadOnlyMemory<byte>> nals)
    {
        foreach (int type in _parameterSetTypes)
        {
            List<byte[]>? found = null;
            foreach (ReadOnlyMemory<byte> nal in nals)
            {
                if (NalUnits.TypeOf(_codec, nal.Span) == type)
                {
                    (found ??= []).Add(nal.ToArray());
                }
            }

            if (found is not null)
            {
                _parameterSets[type] = found;
            }
        }
    }

    /// <summary>
    /// Returns the frame with every parameter-set type present. A frame that already has
    /// them all is returned untouched. Otherwise the sets are put in decoding order (after
    /// an access unit delimiter, before everything else), the frame's own where it has them
    /// and the remembered ones where it does not.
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

        // Remember() ran first, so the remembered sets already include this frame's own.
        var result = new List<ReadOnlyMemory<byte>>(nals.Count + _parameterSetTypes.Length);
        result.AddRange(nals.Where(nal => IsAccessUnitDelimiter(NalUnits.TypeOf(_codec, nal.Span))));
        foreach (int type in _parameterSetTypes)
        {
            if (_parameterSets.TryGetValue(type, out List<byte[]>? sets))
            {
                result.AddRange(sets.Select(set => (ReadOnlyMemory<byte>)set));
            }
            else
            {
                missing = true;
            }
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
