using System.Buffers.Binary;

namespace Bullseye.Media.Mp4;

/// <summary>
/// The init segments with audio (D3, D6): video as track 1 exactly as <see cref="FragmentedMp4Writer"/>'s init
/// writes it plus audio as track 2; audio alone as track 1; and the video-only view of a muxed init.
/// </summary>
public static class MuxedInitSegment
{
    /// <summary>The audio track's id inside a segment.</summary>
    public const uint AudioTrackId = 2;

    /// <summary>ftyp + moov: the video trak (track 1) exactly as InitSegment writes it, plus a soun trak (track 2) and its trex.</summary>
    public static byte[] Create(CodecConfiguration video, AudioTrackConfiguration audio)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(audio);
        var w = new BoxWriter();
        InitSegment.WriteFtyp(w, video.Codec);
        w.Begin("moov");
        InitSegment.WriteMvhd(w, AudioTrackId + 1);
        InitSegment.WriteVideoTrak(w, video);
        WriteAudioTrak(w, audio, AudioTrackId);
        w.Begin("mvex");
        InitSegment.WriteTrex(w, InitSegment.VideoTrackId);
        InitSegment.WriteTrex(w, AudioTrackId);
        w.End();
        w.End(); // moov
        return w.ToArray();
    }

    /// <summary>The audio-only init of the live audio socket: one soun trak as track 1.</summary>
    public static byte[] AudioOnly(AudioTrackConfiguration audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        var w = new BoxWriter();
        InitSegment.WriteFtyp(w, null);
        w.Begin("moov");
        InitSegment.WriteMvhd(w, 2);
        WriteAudioTrak(w, audio, 1);
        w.Begin("mvex");
        InitSegment.WriteTrex(w, 1);
        w.End();
        w.End(); // moov
        return w.ToArray();
    }

    /// <summary>
    /// The same init with track 2 removed: the video-only view of a muxed segment (D19). For an init made by
    /// <see cref="Create"/> it is byte for byte the init <see cref="FragmentedMp4Writer"/> writes for the same video.
    /// An init without a track 2 comes back unchanged.
    /// <para>
    /// Only valid with the audio fragments removed too: Chromium and ffmpeg refuse a fragment whose track the init
    /// does not have (Task 1, V12). <see cref="TopLevelBoxes.Walk"/> gives each fragment's track for that.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidDataException">The bytes are not a sequence of whole boxes with one moov.</exception>
    public static byte[] WithoutAudio(ReadOnlySpan<byte> muxedInit)
    {
        var w = new BoxWriter();
        bool sawMoov = false;
        foreach ((int start, int size, string type) in Boxes(muxedInit))
        {
            ReadOnlySpan<byte> box = muxedInit.Slice(start, size);
            if (type != "moov")
            {
                w.Bytes(box);
                continue;
            }

            sawMoov = true;
            if (!HasTrack(box, AudioTrackId))
            {
                return muxedInit.ToArray();
            }

            w.Begin("moov");
            foreach ((int childStart, int childSize, string childType) in Boxes(box[8..]))
            {
                ReadOnlySpan<byte> child = box.Slice(8 + childStart, childSize);
                switch (childType)
                {
                    case "trak" when TrackIdOfTrak(child) == AudioTrackId:
                        break;
                    case "mvhd" when child.Length >= 12 && child[8] == 0:
                        w.Bytes(child[..^4]);
                        w.U32(AudioTrackId); // next track id: the one just removed
                        break;
                    case "mvex":
                        w.Begin("mvex");
                        foreach ((int entryStart, int entrySize, string entryType) in Boxes(child[8..]))
                        {
                            ReadOnlySpan<byte> entry = child.Slice(8 + entryStart, entrySize);
                            if (entryType != "trex" || entry.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(entry[12..]) != AudioTrackId)
                            {
                                w.Bytes(entry);
                            }
                        }

                        w.End();
                        break;
                    default:
                        w.Bytes(child);
                        break;
                }
            }

            w.End();
        }

        return sawMoov ? w.ToArray() : throw new InvalidDataException("The init segment has no moov.");
    }

    /// <summary>
    /// The init with its track 2 replaced by (or, for a video-only init, given) <paramref name="audio"/>: the both-tracks
    /// view of a segment whose audio is delivered in another format, or filled with silence (D19). For an init made by
    /// <see cref="Create"/> from the same video it is byte for byte what <see cref="Create"/> writes for this audio.
    /// </summary>
    /// <exception cref="InvalidDataException">The bytes are not a sequence of whole boxes with one moov.</exception>
    public static byte[] WithAudio(ReadOnlySpan<byte> init, AudioTrackConfiguration audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        byte[] videoOnly = WithoutAudio(init);
        ReadOnlySpan<byte> plain = videoOnly;
        var w = new BoxWriter();
        foreach ((int start, int size, string type) in Boxes(plain))
        {
            ReadOnlySpan<byte> box = plain.Slice(start, size);
            if (type != "moov")
            {
                w.Bytes(box);
                continue;
            }

            w.Begin("moov");
            List<(int Start, int Size, string Type)> children = Boxes(box[8..]);
            int lastTrak = children.FindLastIndex(child => child.Type == "trak");
            for (int i = 0; i < children.Count; i++)
            {
                (int childStart, int childSize, string childType) = children[i];
                ReadOnlySpan<byte> child = box.Slice(8 + childStart, childSize);
                switch (childType)
                {
                    case "mvhd" when child.Length >= 12 && child[8] == 0:
                        w.Bytes(child[..^4]);
                        w.U32(AudioTrackId + 1); // next track id: the one after the audio
                        break;
                    case "mvex":
                        w.Begin("mvex");
                        foreach ((int entryStart, int entrySize, string _) in Boxes(child[8..]))
                        {
                            w.Bytes(child.Slice(8 + entryStart, entrySize));
                        }

                        InitSegment.WriteTrex(w, AudioTrackId);
                        w.End();
                        break;
                    default:
                        w.Bytes(child);
                        break;
                }

                if (i == lastTrak)
                {
                    WriteAudioTrak(w, audio, AudioTrackId);
                }
            }

            w.End();
        }

        return w.ToArray();
    }

    /// <summary>Whether an init (the boxes before a segment's first moof) has a track 2: the segment carries audio.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a sequence of whole boxes.</exception>
    public static bool HasAudio(ReadOnlySpan<byte> init)
    {
        foreach ((int start, int size, string type) in Boxes(init))
        {
            if (type == "moov" && HasTrack(init.Slice(start, size), AudioTrackId))
            {
                return true;
            }
        }

        return false;
    }

    internal static void WriteAudioTrak(BoxWriter w, AudioTrackConfiguration audio, uint trackId)
    {
        w.Begin("trak");
        w.BeginFull("tkhd", 0, 3); // enabled, in movie
        w.U32(0);
        w.U32(0);
        w.U32(trackId);
        w.U32(0);
        w.U32(0); // duration
        w.Zeros(8);
        w.U16(0); // layer
        w.U16(0); // alternate group
        w.U16(0x100); // volume 1.0
        w.U16(0);
        w.UnityMatrix();
        w.U32(0); // width
        w.U32(0); // height
        w.End();

        w.Begin("mdia");
        w.BeginFull("mdhd", 0, 0);
        w.U32(0);
        w.U32(0);
        w.U32(audio.Timescale);
        w.U32(0);
        w.U16(0x55C4); // language: und
        w.U16(0);
        w.End();
        w.BeginFull("hdlr", 0, 0);
        w.U32(0);
        w.Ascii("soun");
        w.Zeros(12);
        w.Ascii("Sound");
        w.Zeros(1);
        w.End();

        w.Begin("minf");
        w.BeginFull("smhd", 0, 0);
        w.Zeros(4); // balance, reserved
        w.End();
        InitSegment.WriteDinf(w);
        w.Begin("stbl");
        w.BeginFull("stsd", 0, 0);
        w.U32(1);
        audio.WriteSampleEntry(w);
        w.End();
        InitSegment.WriteEmptySampleTables(w);
        w.End(); // stbl
        w.End(); // minf
        w.End(); // mdia
        w.End(); // trak
    }

    /// <summary>The whole boxes that fill <paramref name="data"/>: start, size and type of each.</summary>
    internal static List<(int Start, int Size, string Type)> Boxes(ReadOnlySpan<byte> data)
    {
        var boxes = new List<(int, int, string)>();
        int at = 0;
        while (at < data.Length)
        {
            if (data.Length - at < 8)
            {
                throw new InvalidDataException($"A box header at {at} runs past the end.");
            }

            uint size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            if (size < 8 || size > data.Length - at)
            {
                throw new InvalidDataException($"The box at {at} states {size} bytes of {data.Length - at} left.");
            }

            boxes.Add((at, (int)size, System.Text.Encoding.ASCII.GetString(data.Slice(at + 4, 4))));
            at += (int)size;
        }

        return boxes;
    }

    private static bool HasTrack(ReadOnlySpan<byte> moov, uint trackId)
    {
        foreach ((int start, int size, string type) in Boxes(moov[8..]))
        {
            if (type == "trak" && TrackIdOfTrak(moov.Slice(8 + start, size)) == trackId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The track id in a trak's tkhd, or 0 when it has none.</summary>
    internal static uint TrackIdOfTrak(ReadOnlySpan<byte> trak)
    {
        foreach ((int start, int size, string type) in Boxes(trak[8..]))
        {
            if (type == "tkhd")
            {
                ReadOnlySpan<byte> tkhd = trak.Slice(8 + start, size);
                int at = tkhd[8] == 1 ? 8 + 4 + 16 : 8 + 4 + 8;
                return tkhd.Length >= at + 4 ? BinaryPrimitives.ReadUInt32BigEndian(tkhd[at..]) : 0;
            }
        }

        return 0;
    }
}
