using System.Buffers.Binary;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>
/// Reads the audio track back out of a segment (track 2) or an audio-only file (track 1): its format from the init,
/// and its frames from every whole audio fragment, as <see cref="AudioUnit"/>s on the unified timeline.
/// </summary>
public static class AudioFragmentReader
{
    // tfhd flags.
    private const uint BaseDataOffsetPresent = 0x000001;
    private const uint SampleDescriptionIndexPresent = 0x000002;
    private const uint DefaultDurationPresent = 0x000008;
    private const uint DefaultSizePresent = 0x000010;
    private const uint DefaultFlagsPresent = 0x000020;

    // trun flags.
    private const uint DataOffsetPresent = 0x000001;
    private const uint FirstSampleFlagsPresent = 0x000004;
    private const uint DurationPresent = 0x000100;
    private const uint SizePresent = 0x000200;
    private const uint FlagsPresent = 0x000400;
    private const uint CompositionOffsetPresent = 0x000800;

    // An init is a few kilobytes; more is not an init.
    private const long MaxMoovSize = 16 * 1024 * 1024;

    /// <summary>The init's audio format (track 2, or track 1 of an audio-only file), then every unit of every whole audio fragment, on the unified timeline. Free boxes are skipped.</summary>
    /// <param name="stream">A seekable stream over the file, which may still be growing.</param>
    /// <param name="origin">
    /// The time tfdt 0 stands for, the same value the <see cref="AudioFragmentWriter"/> was given: inside a segment,
    /// the time of its first video unit (the segment's start); for an audio-only file, the session's origin. The
    /// file does not record it, so a wrong origin shifts every unit by the same amount.
    /// </param>
    /// <returns>
    /// The format, read now; and the units, read as they are enumerated. A unit's time is the origin plus its
    /// place in the track, rounded to the nearest 90 kHz tick. G.726 comes back in RFC 3551 packing, as ingest
    /// made it.
    /// <para>
    /// <see cref="AudioUnit.TimelineBroke"/> is set on the first unit of a fragment that does not start where the
    /// one before it ended. It is not recovered when the writer's break landed exactly at a fragment boundary with
    /// no jump in time: nothing in the file tells that from a plain continuation.
    /// </para>
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The file has no whole moov, the moov has no audio track this reader knows, or an audio fragment has a layout
    /// this project never writes (an explicit base data offset, or a trun without a data offset).
    /// </exception>
    public static (AudioFormat Format, IEnumerable<AudioUnit> Units) Read(Stream stream, MediaTime origin)
    {
        (AudioFormat format, IEnumerable<(long Offset, IReadOnlyList<AudioUnit> Units)> fragments) = ReadByFragment(stream, origin);
        return (format, fragments.SelectMany(fragment => fragment.Units));
    }

    /// <summary>
    /// As <see cref="Read"/>, with the units of each whole audio fragment together, beside the offset of its moof in the
    /// file: what a view that replaces each audio fragment by another reads (Task 8's transcode of recorded audio).
    /// </summary>
    public static (AudioFormat Format, IEnumerable<(long Offset, IReadOnlyList<AudioUnit> Units)> Fragments) ReadByFragment(Stream stream, MediaTime origin)
    {
        ArgumentNullException.ThrowIfNull(stream);
        TopLevelBox moovBox = TopLevelBoxes.Walk(stream).FirstOrDefault(box => box.Type == TopLevelBoxes.Moov);
        if (moovBox.Size == 0)
        {
            throw new InvalidDataException("The file has no whole moov.");
        }

        if (moovBox.Size > MaxMoovSize)
        {
            throw new InvalidDataException($"The moov states {moovBox.Size} bytes.");
        }

        byte[] moov = new byte[moovBox.Size];
        stream.Seek(moovBox.Offset, SeekOrigin.Begin);
        stream.ReadExactly(moov);
        Track track = AudioTrackOf(moov);
        return (track.Format, Fragments(stream, track, origin.Ticks));
    }

    private static IEnumerable<(long Offset, IReadOnlyList<AudioUnit> Units)> Fragments(Stream stream, Track track, long origin)
    {
        int bits = AudioTrackConfiguration.G726BitsOf(track.Format.Codec);
        long? previousEnd = null;
        foreach (TopLevelBox box in TopLevelBoxes.Walk(stream))
        {
            if (box.Type != TopLevelBoxes.Moof || box.TrackId != track.Id)
            {
                continue;
            }

            byte[] fragment = new byte[box.Size];
            stream.Seek(box.Offset, SeekOrigin.Begin);
            stream.ReadExactly(fragment);
            (long baseTime, List<(long Duration, ReadOnlyMemory<byte> Data)> samples) = ReadFragment(fragment, track);
            long position = baseTime;
            var units = new List<AudioUnit>(samples.Count);
            for (int i = 0; i < samples.Count; i++)
            {
                (long duration, ReadOnlyMemory<byte> data) = samples[i];
                long ticks = origin + AudioFragmentWriter.RoundedScale(position, MediaTime.ClockRate, track.Format.SampleRate);
                units.Add(new AudioUnit(new MediaTime(ticks), (int)duration, bits > 0 ? G726Packing.ToLittleEndian(data.Span, bits) : data)
                {
                    TimelineBroke = i == 0 && previousEnd is { } end && end != baseTime,
                });
                position += duration;
            }

            previousEnd = position;
            yield return (box.Offset, units);
        }
    }

    /// <summary>The tfdt and the samples of one moof+mdat whose single traf is the audio track's.</summary>
    private static (long BaseTime, List<(long Duration, ReadOnlyMemory<byte> Data)> Samples) ReadFragment(byte[] fragment, Track track)
    {
        ReadOnlySpan<byte> moof = fragment.AsSpan(0, (int)BinaryPrimitives.ReadUInt32BigEndian(fragment));
        var samples = new List<(long, ReadOnlyMemory<byte>)>();
        long baseTime = 0;
        foreach ((int trafStart, int trafSize, string trafType) in MuxedInitSegment.Boxes(moof[8..]))
        {
            if (trafType != "traf")
            {
                continue;
            }

            ReadOnlySpan<byte> traf = moof.Slice(8 + trafStart, trafSize);
            uint defaultDuration = track.DefaultDuration;
            uint defaultSize = track.DefaultSize;
            foreach ((int start, int size, string type) in MuxedInitSegment.Boxes(traf[8..]))
            {
                ReadOnlySpan<byte> child = traf.Slice(8 + start, size);
                var reader = new FieldReader(child[8..]);
                uint flags = reader.U32() & 0xFFFFFF;
                switch (type)
                {
                    case "tfhd":
                        reader.U32(); // track id
                        if ((flags & BaseDataOffsetPresent) != 0)
                        {
                            throw new InvalidDataException("An audio fragment with an explicit base data offset is not one this project writes.");
                        }

                        reader.SkipIf(flags & SampleDescriptionIndexPresent, 4);
                        defaultDuration = (flags & DefaultDurationPresent) != 0 ? reader.U32() : defaultDuration;
                        defaultSize = (flags & DefaultSizePresent) != 0 ? reader.U32() : defaultSize;
                        reader.SkipIf(flags & DefaultFlagsPresent, 4);
                        break;
                    case "tfdt":
                        baseTime = child[8] == 1 ? (long)reader.U64() : reader.U32();
                        break;
                    case "trun":
                        uint count = reader.U32();
                        // Offsets count from the moof's first byte (default-base-is-moof). Without one, where the
                        // data starts depends on trafs and runs before it; this project always writes one.
                        if ((flags & DataOffsetPresent) == 0)
                        {
                            throw new InvalidDataException("An audio trun without a data offset is not one this project writes.");
                        }

                        long at = (int)reader.U32();
                        reader.SkipIf(flags & FirstSampleFlagsPresent, 4);
                        for (uint i = 0; i < count; i++)
                        {
                            uint duration = (flags & DurationPresent) != 0 ? reader.U32() : defaultDuration;
                            uint length = (flags & SizePresent) != 0 ? reader.U32() : defaultSize;
                            reader.SkipIf(flags & FlagsPresent, 4);
                            reader.SkipIf(flags & CompositionOffsetPresent, 4);
                            if (at < 0 || length > fragment.Length - at || duration == 0)
                            {
                                throw new InvalidDataException("An audio sample lies outside its fragment or lasts nothing.");
                            }

                            samples.Add((duration, fragment.AsMemory((int)at, (int)length)));
                            at += length;
                        }

                        break;
                    default:
                        break;
                }
            }
        }

        return (baseTime, samples);
    }

    private static Track AudioTrackOf(ReadOnlySpan<byte> moov)
    {
        Track? found = null;
        var defaults = new Dictionary<uint, (uint Duration, uint Size)>();
        foreach ((int start, int size, string type) in MuxedInitSegment.Boxes(moov[8..]))
        {
            ReadOnlySpan<byte> box = moov.Slice(8 + start, size);
            if (type == "trak")
            {
                found ??= TrackOf(box);
            }
            else if (type == "mvex")
            {
                foreach ((int trexStart, int trexSize, string trexType) in MuxedInitSegment.Boxes(box[8..]))
                {
                    if (trexType == "trex" && trexSize >= 32)
                    {
                        var reader = new FieldReader(box.Slice(8 + trexStart + 12, trexSize - 12));
                        uint id = reader.U32();
                        reader.U32(); // default sample description index
                        defaults[id] = (reader.U32(), reader.U32());
                    }
                }
            }
        }

        if (found is not { } track)
        {
            throw new InvalidDataException("The init has no audio track.");
        }

        return defaults.TryGetValue(track.Id, out (uint Duration, uint Size) d) ? track with { DefaultDuration = d.Duration, DefaultSize = d.Size } : track;
    }

    /// <summary>The audio track a trak describes, or null for a track that is not sound.</summary>
    private static Track? TrackOf(ReadOnlySpan<byte> trak)
    {
        uint id = MuxedInitSegment.TrackIdOfTrak(trak);
        ReadOnlySpan<byte> mdia = Child(trak, "mdia");
        ReadOnlySpan<byte> hdlr = Child(mdia, "hdlr");
        if (hdlr.Length < 20 || !hdlr.Slice(16, 4).SequenceEqual("soun"u8))
        {
            return null;
        }

        ReadOnlySpan<byte> mdhd = Child(mdia, "mdhd");
        int timescaleAt = mdhd[8] == 1 ? 12 + 16 : 12 + 8;
        int rate = (int)BinaryPrimitives.ReadUInt32BigEndian(mdhd[timescaleAt..]);
        ReadOnlySpan<byte> stsd = Child(Child(Child(mdia, "minf"), "stbl"), "stsd");
        ReadOnlySpan<byte> entry = stsd[16..];
        entry = entry[..(int)BinaryPrimitives.ReadUInt32BigEndian(entry)];
        string type = System.Text.Encoding.ASCII.GetString(entry.Slice(4, 4));
        int channels = BinaryPrimitives.ReadUInt16BigEndian(entry[24..]);
        int sampleSize = BinaryPrimitives.ReadUInt16BigEndian(entry[26..]);
        ReadOnlySpan<byte> boxes = entry[36..];
        AudioFormat format = type switch
        {
            "mp4a" => new AudioFormat("AAC", rate, channels, AudioSpecificConfig(Child(boxes, "esds", whole: true))),
            "Opus" => new AudioFormat("OPUS", rate, channels, OpusHeadOf(Child(boxes, "dOps", whole: true))),
            "fLaC" => new AudioFormat("FLAC", rate, channels, Child(boxes, "dfLa", whole: true)[12..].ToArray()), // The parked FLAC fallback of live audio.
            "alaw" => new AudioFormat("PCMA", rate, channels, ReadOnlyMemory<byte>.Empty),
            "ulaw" => new AudioFormat("PCMU", rate, channels, ReadOnlyMemory<byte>.Empty),
            AudioTrackConfiguration.G726SampleEntry => new AudioFormat(AudioTrackConfiguration.G726Codec(sampleSize), rate, channels, ReadOnlyMemory<byte>.Empty),
            _ => throw new InvalidDataException($"The audio sample entry '{type}' is not one this reader knows."),
        };
        return new Track(id, format, 0, 0);
    }

    /// <summary>The DecoderSpecificInfo of an esds: the AudioSpecificConfig.</summary>
    private static byte[] AudioSpecificConfig(ReadOnlySpan<byte> esds)
    {
        ReadOnlySpan<byte> rest = esds[12..];
        while (rest.Length >= 2)
        {
            byte tag = rest[0];
            int at = 1;
            int length = 0;
            byte next;
            do
            {
                next = rest[at++];
                length = (length << 7) | (next & 0x7F);
            }
            while ((next & 0x80) != 0 && at < rest.Length);

            switch (tag)
            {
                case 0x03: // ES_Descriptor: id, flags and the optional fields they announce, then its children
                    byte flags = rest[at + 2];
                    int skip = at + 3;
                    skip += (flags & 0x80) != 0 ? 2 : 0; // depends-on ES_ID
                    skip += (flags & 0x40) != 0 ? 1 + rest[skip] : 0; // URL
                    skip += (flags & 0x20) != 0 ? 2 : 0; // OCR ES_ID
                    rest = rest[skip..];
                    break;
                case 0x04: // DecoderConfigDescriptor: 13 bytes, then its children
                    rest = rest[(at + 13)..];
                    break;
                case 0x05:
                    return rest.Slice(at, length).ToArray();
                default:
                    rest = rest[(at + length)..];
                    break;
            }
        }

        throw new InvalidDataException("The esds holds no AudioSpecificConfig.");
    }

    /// <summary>An OpusHead from a dOps: little-endian again, with the input rate the dOps states.</summary>
    private static byte[] OpusHeadOf(ReadOnlySpan<byte> dops)
    {
        byte[] head = AudioTrackConfiguration.OpusHead(dops[9], BinaryPrimitives.ReadUInt16BigEndian(dops[10..]), BinaryPrimitives.ReadInt16BigEndian(dops[16..]));
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), BinaryPrimitives.ReadUInt32BigEndian(dops[12..]));
        return head;
    }

    /// <summary>The first child box of the given type: its body after the header, or the whole box.</summary>
    private static ReadOnlySpan<byte> Child(ReadOnlySpan<byte> parent, string type, bool whole = false)
    {
        // Containers handed in here are whole boxes, except the run of boxes after a sample entry's fields.
        int skip = whole ? 0 : 8;
        ReadOnlySpan<byte> body = parent[skip..];
        foreach ((int start, int size, string childType) in MuxedInitSegment.Boxes(body))
        {
            if (childType == type)
            {
                return body.Slice(start, size);
            }
        }

        throw new InvalidDataException($"No {type} box where one belongs.");
    }

    private sealed record Track(uint Id, AudioFormat Format, uint DefaultDuration, uint DefaultSize);

    private ref struct FieldReader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _rest = data;

        public uint U32()
        {
            uint value = BinaryPrimitives.ReadUInt32BigEndian(_rest);
            _rest = _rest[4..];
            return value;
        }

        public ulong U64()
        {
            ulong value = BinaryPrimitives.ReadUInt64BigEndian(_rest);
            _rest = _rest[8..];
            return value;
        }

        public void SkipIf(uint present, int count)
        {
            if (present != 0)
            {
                _rest = _rest[count..];
            }
        }
    }
}
