using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

public sealed class TimedSegmentStoreTests
{
    private static readonly DateTimeOffset StartUtc = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A store whose every write and flush takes the time set for it on the test clock.</summary>
    private sealed class SlowStore(ManualTimeProvider time) : ISegmentStore
    {
        private readonly InMemorySegmentStore _inner = new();

        public TimeSpan WriteTakes { get; set; }

        public TimeSpan FlushTakes { get; set; }

        public bool FailAppend { get; set; }

        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
        {
            time.Advance(WriteTakes);
            return new Writer(this, _inner.Begin(id, header));
        }

        public IEnumerable<SegmentEntry> List() => _inner.List();

        public Stream? OpenRead(SegmentId id) => _inner.OpenRead(id);

        public bool IsWriting(SegmentId id) => _inner.IsWriting(id);

        public void Delete(SegmentId id) => _inner.Delete(id);

        private sealed class Writer(SlowStore owner, ISegmentWriter inner) : ISegmentWriter
        {
            public void Append(ReadOnlyMemory<byte> fragment)
            {
                owner.Time.Advance(owner.WriteTakes);
                if (owner.FailAppend)
                {
                    throw new SegmentStoreException(SegmentStoreFailure.DiskFull, "Injected.");
                }

                inner.Append(fragment);
            }

            public void Complete()
            {
                owner.Time.Advance(owner.FlushTakes);
                inner.Complete();
            }

            public void Dispose() => inner.Dispose();
        }

        private ManualTimeProvider Time => time;
    }

    [Fact]
    public void Every_header_and_fragment_counts_as_a_write_and_the_flush_adds_its_time_to_theirs()
    {
        var time = new ManualTimeProvider(StartUtc);
        var timing = new DiskWriteTiming(time);
        var slow = new SlowStore(time) { WriteTakes = TimeSpan.FromMilliseconds(4), FlushTakes = TimeSpan.FromMilliseconds(30) };
        var store = new TimedSegmentStore(slow, timing);

        using (ISegmentWriter writer = store.Begin(new SegmentId("gate", StreamRole.Main, StartUtc), new byte[] { 1 }))
        {
            writer.Append(new byte[] { 2 });
            writer.Append(new byte[] { 3 });
            writer.Complete();
        }

        // Three writes of 4 ms and one flush of 30 ms: 42 ms over 3 writes.
        DiskWriteTotals totals = timing.Snapshot();
        Assert.Equal(3, totals.Writes);
        Assert.Equal(0.042, totals.Seconds, precision: 9);
        Assert.Equal(new byte[] { 1, 2, 3 }, slow.OpenRead(new SegmentId("gate", StreamRole.Main, StartUtc))!.ReadAllBytes());
    }

    [Fact]
    public void A_write_that_fails_is_timed_too_and_its_failure_goes_through_as_it_was()
    {
        var time = new ManualTimeProvider(StartUtc);
        var timing = new DiskWriteTiming(time);
        var slow = new SlowStore(time);
        var store = new TimedSegmentStore(slow, timing);
        using ISegmentWriter writer = store.Begin(new SegmentId("gate", StreamRole.Sub, StartUtc), new byte[] { 1 });
        slow.WriteTakes = TimeSpan.FromSeconds(2);
        slow.FailAppend = true;

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() => writer.Append(new byte[] { 2 }));

        Assert.Equal(SegmentStoreFailure.DiskFull, error.Failure);
        Assert.Equal((2L, 2.0), (timing.Snapshot().Writes, timing.Snapshot().Seconds));
    }
}

file static class StreamBytes
{
    public static byte[] ReadAllBytes(this Stream stream)
    {
        using (stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }
}
