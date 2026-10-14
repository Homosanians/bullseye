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
    public void A_segment_is_being_written_from_its_begin_until_it_is_completed_or_given_up()
    {
        Assert.False(Store.IsWriting(Id()));
        ISegmentWriter completed = Store.Begin(Id(), Header);
        ISegmentWriter abandoned = Store.Begin(Id(camera: "yard"), Header);
        Assert.True(Store.IsWriting(Id()));
        Assert.True(Store.IsWriting(Id(camera: "yard")));

        completed.Append(First);
        completed.Complete();
        abandoned.Dispose();

        Assert.False(Store.IsWriting(Id()));
        Assert.False(Store.IsWriting(Id(camera: "yard")));
        completed.Dispose();
        Assert.False(Store.IsWriting(Id(camera: "barn")));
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
    public void Listing_gives_every_segment_with_its_size_whether_open_or_completed()
    {
        using ISegmentWriter open = Store.Begin(Id(), Header);
        open.Append(First);
        using (ISegmentWriter done = Store.Begin(Id(camera: "yard", stream: StreamRole.Sub), Header))
        {
            done.Complete();
        }

        SegmentEntry[] listed = [.. Store.List().OrderBy(entry => entry.Id.CameraId, StringComparer.Ordinal)];

        Assert.Equal(
            [
                new SegmentEntry(Id(), Header.Length + First.Length),
                new SegmentEntry(Id(camera: "yard", stream: StreamRole.Sub), Header.Length),
            ],
            listed);
    }

    [Fact]
    public void Listing_gives_the_start_time_to_the_millisecond()
    {
        SegmentId finer = Id() with { StartUtc = Start.AddTicks(4_000) }; // 0.4 ms after a whole millisecond
        using ISegmentWriter writer = Store.Begin(finer, Header);

        SegmentEntry listed = Assert.Single(Store.List());

        Assert.Equal(Start, listed.Id.StartUtc);
    }

    [Fact]
    public void An_empty_store_lists_nothing()
    {
        Assert.Empty(Store.List());
    }

    [Fact]
    public void A_segment_can_be_read_through_a_seekable_stream_while_it_is_written()
    {
        using ISegmentWriter writer = Store.Begin(Id(), Header);
        writer.Append(First);

        using Stream? stream = Store.OpenRead(Id());

        Assert.NotNull(stream);
        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(Header.Length + First.Length, stream.Length);
        stream.Position = Header.Length;
        byte[] read = new byte[First.Length];
        stream.ReadExactly(read);
        Assert.Equal(First, read);
        writer.Append(Second);
    }

    [Fact]
    public void Reading_a_segment_that_is_not_there_gives_nothing()
    {
        Assert.Null(Store.OpenRead(Id()));
    }

    [Fact]
    public void A_deleted_segment_is_gone_and_the_others_stay()
    {
        foreach (SegmentId id in (SegmentId[])[Id(), Id(afterSeconds: 60)])
        {
            using ISegmentWriter writer = Store.Begin(id, Header);
            writer.Complete();
        }

        Store.Delete(Id());

        Assert.Null(Read(Id()));
        Assert.Null(Store.OpenRead(Id()));
        Assert.Equal(Header, Stored(Id(afterSeconds: 60)));
        Assert.Equal(Id(afterSeconds: 60), Assert.Single(Store.List()).Id);
    }

    [Fact]
    public void A_segment_that_is_being_written_cannot_be_deleted_until_it_is_completed_or_abandoned()
    {
        ISegmentWriter writer = Store.Begin(Id(), Header);
        writer.Append(First);

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() => Store.Delete(Id()));

        Assert.Equal(SegmentStoreFailure.InUse, error.Failure);
        writer.Append(Second);
        Assert.Equal([.. Header, .. First, .. Second], Stored(Id()));
        writer.Complete();
        Store.Delete(Id());
        Assert.Null(Read(Id()));

        ISegmentWriter abandoned = Store.Begin(Id(afterSeconds: 60), Header);
        Assert.Throws<SegmentStoreException>(() => Store.Delete(Id(afterSeconds: 60)));
        abandoned.Dispose();
        Store.Delete(Id(afterSeconds: 60));
        Assert.Empty(Store.List());
    }

    [Fact]
    public void Deleting_a_segment_that_is_not_there_does_nothing()
    {
        Store.Delete(Id());
        Store.Delete(Id());

        Assert.Empty(Store.List());
    }

    [Fact]
    public void A_deleted_segment_can_be_begun_again()
    {
        using (ISegmentWriter writer = Store.Begin(Id(), Header))
        {
            writer.Complete();
        }

        Store.Delete(Id());
        using ISegmentWriter again = Store.Begin(Id(), Second);

        Assert.Equal(Second, Stored(Id()));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/etc")]
    [InlineData("C:")]
    [InlineData("Gate")]
    [InlineData("")]
    public void A_camera_id_that_cannot_be_a_directory_name_is_refused_by_read_and_delete_as_a_bug_of_the_caller(string camera)
    {
        Assert.Throws<ArgumentException>(() => Store.OpenRead(Id(camera: camera)));
        Assert.Throws<ArgumentException>(() => Store.Delete(Id(camera: camera)));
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
