using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// What a regular (not fragmented) MP4 says about itself, read from its boxes: the top-level boxes in order, the durations in its
/// mvhd, tkhd and mdhd, and its one track's sample tables. For the clip tests.
/// </summary>
internal sealed record RegularMp4(
    IReadOnlyList<string> TopLevel,
    int MoovSize,
    uint MovieTimescale,
    ulong MovieDuration,
    ulong TrackDuration,
    uint Timescale,
    ulong MediaDuration,
    IReadOnlyList<uint> Durations,
    IReadOnlyList<uint> Sizes,
    IReadOnlyList<uint>? SyncSamples,
    IReadOnlyList<long> ChunkOffsets,
    IReadOnlyList<(uint FirstChunk, uint Samples)> Chunks,
    string SampleEntry)
{
    public static RegularMp4 Read(byte[] file)
    {
        var top = new List<string>();
        (int Start, int Length)? moov = null;
        foreach ((string type, int start, int length, int header) in Boxes(file, 0, file.Length))
        {
            top.Add(type);
            if (type == "moov")
            {
                moov = (start + header, length - header);
            }
        }

        if (moov is not { } inside)
        {
            throw new InvalidDataException("No moov.");
        }

        byte[] mvhd = Box(file, inside, "mvhd");
        byte[] tkhd = Box(file, inside, "trak", "tkhd");
        byte[] mdhd = Box(file, inside, "trak", "mdia", "mdhd");
        (uint movieTimescale, ulong movieDuration) = TimesOf(mvhd, idFields: 0);
        (_, ulong trackDuration) = TimesOf(tkhd, idFields: 4);
        (uint timescale, ulong mediaDuration) = TimesOf(mdhd, idFields: 0);

        string[] stbl = ["trak", "mdia", "minf", "stbl"];
        byte[] stts = Box(file, inside, [.. stbl, "stts"]);
        var durations = new List<uint>();
        for (int entry = 0; entry < U32(stts, 12); entry++)
        {
            durations.AddRange(Enumerable.Repeat(U32(stts, 20 + (entry * 8)), (int)U32(stts, 16 + (entry * 8))));
        }

        byte[] stsz = Box(file, inside, [.. stbl, "stsz"]);
        uint uniform = U32(stsz, 12);
        uint count = U32(stsz, 16);
        List<uint> sizes = [.. Enumerable.Range(0, (int)count).Select(index => uniform != 0 ? uniform : U32(stsz, 20 + (index * 4)))];

        List<uint>? sync = null;
        if (TryBox(file, inside, [.. stbl, "stss"]) is { } stss)
        {
            sync = [.. Enumerable.Range(0, (int)U32(stss, 12)).Select(index => U32(stss, 16 + (index * 4)))];
        }

        List<long> offsets;
        if (TryBox(file, inside, [.. stbl, "co64"]) is { } co64)
        {
            offsets = [.. Enumerable.Range(0, (int)U32(co64, 12)).Select(index => (long)BinaryPrimitives.ReadUInt64BigEndian(co64.AsSpan(16 + (index * 8))))];
        }
        else
        {
            byte[] stco = Box(file, inside, [.. stbl, "stco"]);
            offsets = [.. Enumerable.Range(0, (int)U32(stco, 12)).Select(index => (long)U32(stco, 16 + (index * 4)))];
        }

        byte[] stsc = Box(file, inside, [.. stbl, "stsc"]);
        List<(uint, uint)> chunks = [.. Enumerable.Range(0, (int)U32(stsc, 12)).Select(index => (U32(stsc, 16 + (index * 12)), U32(stsc, 20 + (index * 12))))];

        byte[] stsd = Box(file, inside, [.. stbl, "stsd"]);
        string entryType = Encoding.ASCII.GetString(stsd, 20, 4);
        return new RegularMp4(top, inside.Length + 8, movieTimescale, movieDuration, trackDuration, timescale, mediaDuration, durations, sizes, sync, offsets, chunks, entryType);
    }

    /// <summary>Each sample's offset in the file, from the chunks and the sizes.</summary>
    public IReadOnlyList<long> SampleOffsets()
    {
        var offsets = new List<long>();
        int sample = 0;
        for (int chunk = 0; chunk < ChunkOffsets.Count; chunk++)
        {
            uint perChunk = Chunks.Last(run => run.FirstChunk <= chunk + 1).Samples;
            long at = ChunkOffsets[chunk];
            for (int each = 0; each < perChunk; each++)
            {
                offsets.Add(at);
                at += Sizes[sample++];
            }
        }

        return offsets;
    }

    private static uint U32(byte[] box, int at) => BinaryPrimitives.ReadUInt32BigEndian(box.AsSpan(at));

    /// <summary>The timescale (or nothing, for a tkhd) and the duration of an mvhd, tkhd or mdhd of either version.</summary>
    private static (uint Timescale, ulong Duration) TimesOf(byte[] box, int idFields)
    {
        bool wide = box[8] == 1;
        int at = 12 + (wide ? 16 : 8);
        uint timescale = U32(box, at);
        at += 4 + idFields;
        ulong duration = wide ? BinaryPrimitives.ReadUInt64BigEndian(box.AsSpan(at)) : U32(box, at);
        return (timescale, duration);
    }

    private static byte[] Box(byte[] file, (int Start, int Length) inside, params string[] path) =>
        TryBox(file, inside, path) ?? throw new InvalidDataException($"No {string.Join('/', path)}.");

    private static byte[]? TryBox(byte[] file, (int Start, int Length) inside, params string[] path)
    {
        foreach ((string type, int start, int length, int header) in Boxes(file, inside.Start, inside.Start + inside.Length))
        {
            if (type == path[0])
            {
                return path.Length == 1 ? file.AsSpan(start, length).ToArray() : TryBox(file, (start + header, length - header), path[1..]);
            }
        }

        return null;
    }

    private static List<(string Type, int Start, int Length, int Header)> Boxes(byte[] file, int from, int to)
    {
        var boxes = new List<(string, int, int, int)>();
        int at = from;
        while (at + 8 <= to)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            int header = 8;
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(at + 8));
                header = 16;
            }

            if (size < header || at + size > to)
            {
                throw new InvalidDataException($"A box at {at} runs past its parent.");
            }

            boxes.Add((Encoding.ASCII.GetString(file, at + 4, 4), at, (int)size, header));
            at += (int)size;
        }

        return boxes;
    }
}
