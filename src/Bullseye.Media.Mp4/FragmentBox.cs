using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>Builds one moof+mdat pair.</summary>
internal static class FragmentBox
{
    // sample_depends_on = 2 (depends on no other sample): a sync sample.
    private const uint SyncSampleFlags = 0x02000000;

    // sample_depends_on = 1 and sample_is_non_sync_sample set.
    private const uint NonSyncSampleFlags = 0x01010000;

    // default-base-is-moof: data offsets count from the first byte of the moof.
    private const int DefaultBaseIsMoof = 0x020000;

    // data-offset, sample-duration, sample-size and sample-flags present.
    private const int TrunFlags = 0x701;

    /// <param name="samples">The NAL units of each sample, without start codes.</param>
    public static byte[] Create(
        uint sequence,
        ulong baseDecodeTime,
        IReadOnlyList<AccessUnit> units,
        IReadOnlyList<List<ReadOnlyMemory<byte>>> samples,
        long[] durations,
        uint[] sizes)
    {
        var w = new BoxWriter();
        w.Begin("moof");
        w.BeginFull("mfhd", 0, 0);
        w.U32(sequence);
        w.End();
        w.Begin("traf");
        w.BeginFull("tfhd", 0, DefaultBaseIsMoof);
        w.U32(1);
        w.End();
        w.BeginFull("tfdt", 1, 0);
        w.U64(baseDecodeTime);
        w.End();
        w.BeginFull("trun", 0, TrunFlags);
        w.U32((uint)units.Count);
        int dataOffsetAt = w.Length;
        w.U32(0); // data offset, patched once the moof size is known
        for (int i = 0; i < units.Count; i++)
        {
            w.U32((uint)durations[i]);
            w.U32(sizes[i]);
            w.U32(units[i].IsKeyframe ? SyncSampleFlags : NonSyncSampleFlags);
        }

        w.End();
        w.End();
        w.End();
        int moofSize = w.Length;
        w.PatchU32(dataOffsetAt, (uint)(moofSize + 8));
        byte[] moof = w.ToArray();

        long payload = sizes.Sum(size => (long)size);
        if (payload > int.MaxValue - moofSize - 8)
        {
            throw new ArgumentException("The fragment is larger than 2 GB; end it sooner.", nameof(units));
        }

        byte[] result = new byte[moofSize + 8 + (int)payload];
        moof.CopyTo(result, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(moofSize), (uint)(8 + payload));
        "mdat"u8.CopyTo(result.AsSpan(moofSize + 4));
        int at = moofSize + 8;
        foreach (List<ReadOnlyMemory<byte>> nals in samples)
        {
            foreach (ReadOnlyMemory<byte> nal in nals)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at), (uint)nal.Length);
                nal.Span.CopyTo(result.AsSpan(at + 4));
                at += 4 + nal.Length;
            }
        }

        return result;
    }
}
