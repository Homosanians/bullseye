using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>A segment file with a fragment at each of some seconds, and where its parts are.</summary>
internal sealed record StillFile(byte[] Bytes, long Init, long[] Fragments, int[] Seconds)
{
    public long End => Fragments[^1];
}

/// <summary>Segments of a stand-in store and of the index, made the way the recorder reports them.</summary>
internal static class StillFixtures
{
    public static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    public const long Second = MediaTime.ClockRate;

    public static StillFile File(int[] seconds, int durationSeconds, int mdatBytes = 16)
    {
        (byte[] file, long init, long[] fragments) = Mp4Builder.Segment(fragmentsSeconds: seconds, durationSeconds: durationSeconds, mdatBytes: mdatBytes);
        return new StillFile(file, init, fragments, seconds);
    }

    public static IndexedSegment Segment(StillFile file, bool open = false, DateTimeOffset? start = null) =>
        new(new SegmentId("gate", StreamRole.Sub, start ?? T0), 0, file.End, open);

    /// <summary>The file in the store, and the index told what the recorder tells it: with keyframe offsets, closed unless <paramref name="open"/>.</summary>
    public static SegmentId Record(SegmentIndex index, ISegmentStore store, StillFile file, bool open = false, DateTimeOffset? start = null, string camera = "gate", StreamRole stream = StreamRole.Sub)
    {
        SegmentId id = new(camera, stream, start ?? T0);
        Store(store, id, file, complete: !open);
        index.Opened(id, file.Init);
        for (int i = 0; i < file.Seconds.Length; i++)
        {
            long end = i + 1 < file.Seconds.Length ? file.Seconds[i + 1] : file.Seconds[i] + 2;
            index.Grown(id, file.Fragments[i + 1], end * Second, new KeyframeEntry((uint)(file.Seconds[i] * Second), (uint)file.Fragments[i]));
        }

        if (!open)
        {
            index.Closed(id);
        }

        return id;
    }

    /// <summary>The file in the store only: the index finds it by <see cref="SegmentIndex.AddMissing"/>, without keyframe offsets.</summary>
    public static SegmentId Store(ISegmentStore store, SegmentId id, StillFile file, bool complete = true)
    {
        ISegmentWriter writer = store.Begin(id, file.Bytes.AsMemory(0, (int)file.Init));
        for (int i = 0; i < file.Seconds.Length; i++)
        {
            writer.Append(file.Bytes.AsMemory((int)file.Fragments[i], (int)(file.Fragments[i + 1] - file.Fragments[i])));
        }

        if (complete)
        {
            writer.Complete();
        }

        writer.Dispose();
        return id;
    }
}
