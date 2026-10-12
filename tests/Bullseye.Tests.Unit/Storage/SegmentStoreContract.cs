using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// What every segment store promises, real or fake. One subclass per implementation runs the
/// same tests, so a fake cannot drift from the store it stands in for.
/// </summary>
public abstract class SegmentStoreContract
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 59, 30, 250, TimeSpan.Zero);
    private static readonly byte[] Header = [1, 2, 3, 4];
    private static readonly byte[] First = [10, 11, 12];
    private static readonly byte[] Second = [20, 21];

    private protected abstract ISegmentStore Store { get; }

    /// <summary>The bytes the store holds for a segment right now, or null when it has no such segment.</summary>
    private protected abstract byte[]? Read(SegmentId id);

    private byte[] Stored(SegmentId id)
    {
        byte[]? bytes = Read(id);
        Assert.NotNull(bytes);
        return bytes;
    }

    private static SegmentId Id(string camera = "gate", StreamRole stream = StreamRole.Main, double afterSeconds = 0) =>
        new(camera, stream, Start.AddSeconds(afterSeconds));

    [Fact]
    public void A_completed_segment_holds_its_header_and_then_its_fragments_in_order()
    {
        using (ISegmentWriter writer = Store.Begin(Id(), Header))
        {
            writer.Append(First);
            writer.Append(Second);
            writer.Complete();
        }

        Assert.Equal([.. Header, .. First, .. Second], Stored(Id()));
    }

    [Fact]
    public void A_segment_exists_with_its_whole_header_as_soon_as_it_is_begun()
    {
        using ISegmentWriter writer = Store.Begin(Id(), Header);

        Assert.Equal(Header, Stored(Id()));
    }

    [Fact]
    public void Every_appended_fragment_can_be_read_while_the_segment_is_still_open()
    {
        using ISegmentWriter writer = Store.Begin(Id(), Header);
        writer.Append(First);

        Assert.Equal([.. Header, .. First], Stored(Id()));

        writer.Append(Second);

        Assert.Equal([.. Header, .. First, .. Second], Stored(Id()));
    }

    [Fact]
    public void An_abandoned_segment_keeps_what_was_appended()
    {
        ISegmentWriter writer = Store.Begin(Id(), Header);
        writer.Append(First);
        writer.Dispose();

        Assert.Equal([.. Header, .. First], Stored(Id()));
    }

    [Fact]
    public void Disposing_twice_and_after_completing_does_nothing()
    {
        ISegmentWriter writer = Store.Begin(Id(), Header);
        writer.Complete();
        writer.Dispose();
        writer.Dispose();

        Assert.Equal(Header, Stored(Id()));
    }

    [Fact]
    public void Using_a_segment_after_it_was_closed_is_a_storage_failure()
    {
        ISegmentWriter writer = Store.Begin(Id(), Header);
        writer.Dispose();

        Assert.Throws<SegmentStoreException>(() => writer.Append(First));
        Assert.Throws<SegmentStoreException>(writer.Complete);
        Assert.Equal(Header, Stored(Id()));
    }

    [Fact]
    public void Beginning_a_segment_that_exists_fails_and_leaves_the_first_one_as_it_was()
    {
        using (ISegmentWriter writer = Store.Begin(Id(), Header))
        {
            writer.Append(First);
            writer.Complete();
        }

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() => Store.Begin(Id(), new byte[] { 9, 9, 9, 9, 9 }));

        Assert.Equal(SegmentStoreFailure.Io, error.Failure);
        Assert.Equal([.. Header, .. First], Stored(Id()));
    }

    [Fact]
    public void Two_starts_within_one_millisecond_are_the_same_segment()
    {
        using ISegmentWriter writer = Store.Begin(Id(), Header);
        SegmentId almost = Id() with { StartUtc = Start.AddTicks(4_000) }; // 0.4 ms later

        Assert.Throws<SegmentStoreException>(() => Store.Begin(almost, Header));
        Assert.Equal(Header, Stored(almost));
    }

    [Fact]
    public void Segments_of_other_cameras_streams_and_times_are_kept_apart_and_may_be_open_together()
    {
        SegmentId[] ids = [Id(), Id(stream: StreamRole.Sub), Id(camera: "yard"), Id(afterSeconds: 60)];
        ISegmentWriter[] writers = [.. ids.Select((id, i) => Store.Begin(id, new byte[] { (byte)i }))];
        for (int i = 0; i < writers.Length; i++)
        {
            writers[i].Append(new byte[] { (byte)(100 + i) });
        }

        foreach (ISegmentWriter writer in writers.Reverse())
        {
            writer.Complete();
            writer.Dispose();
        }

        for (int i = 0; i < ids.Length; i++)
        {
            Assert.Equal([(byte)i, (byte)(100 + i)], Stored(ids[i]));
        }
    }

    [Fact]
    public void A_segment_that_was_never_begun_is_not_there()
    {
        Assert.Null(Read(Id()));
    }

    [Fact]
    public void A_camera_id_that_cannot_be_a_directory_name_is_a_bug_of_the_caller_not_a_storage_failure()
    {
        Assert.Throws<ArgumentException>(() => Store.Begin(Id(camera: "../escape"), Header));
    }
}

public sealed class InMemorySegmentStoreContractTests : SegmentStoreContract
{
    private readonly InMemorySegmentStore _store = new();

    private protected override ISegmentStore Store => _store;

    private protected override byte[]? Read(SegmentId id) => _store.Read(id);
}

public sealed class FaultInjectingSegmentStoreContractTests : SegmentStoreContract
{
    private readonly FaultInjectingSegmentStore _store = new();

    private protected override ISegmentStore Store => _store;

    private protected override byte[]? Read(SegmentId id) => _store.Inner.Read(id);
}

public sealed class FileSegmentStoreContractTests : SegmentStoreContract, IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly FileSegmentStore _store;

    public FileSegmentStoreContractTests()
    {
        _store = new FileSegmentStore(_directory.Path);
    }

    private protected override ISegmentStore Store => _store;

    public void Dispose() => _directory.Dispose();

    private protected override byte[]? Read(SegmentId id) =>
        TempDirectory.ReadShared(Path.Combine(_directory.Path, SegmentPath.For(id)));
}
