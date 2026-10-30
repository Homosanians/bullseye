using System.Buffers.Binary;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Microsoft.Win32.SafeHandles;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// Expiring a segment's audio in place (D18): each audio fragment becomes a zeroed free box of its size, the free header
/// first and synced, then the body. A real file store on a temporary directory, with a muxed segment the recorder wrote.
/// </summary>
public sealed class ExpireAudioTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly SegmentId Id = new("gate", StreamRole.Main, DateTimeOffset.FromUnixTimeMilliseconds(Now.AddDays(-3).ToUnixTimeMilliseconds()));

    private readonly TempDirectory _directory = new();
    private readonly byte[] _recorded = SegmentViewsTests.Record(audio: true).Bytes;

    private readonly ITestOutputHelper _output;

    public ExpireAudioTests(ITestOutputHelper output)
    {
        _output = output;
        Root = Path.Combine(_directory.Path, "volume");
        var store = new FileSegmentStore(Root);
        using ISegmentWriter writer = store.Begin(Id, _recorded);
        writer.Complete();
    }

    private string Root { get; }

    private string FilePath => Path.Combine(Root, SegmentPath.For(Id));

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose() => _directory.Dispose();

    private FileSegmentStore Store(Func<SafeFileHandle, long, long, bool>? punch = null, Action<int>? afterHeader = null) =>
        new(Root) { Punch = punch ?? Refuse, AfterFreeHeader = afterHeader };

    private static bool Refuse(SafeFileHandle file, long offset, long length) => false;

    private byte[] OnDisk() => TempDirectory.ReadShared(FilePath)!;

    private static List<AudioFragmentPlace> AudioOf(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return [.. SegmentAudioInfo.Read(stream)!.Fragments];
    }

    /// <summary>The boxes that are not audio, each with its bytes: the init and every video fragment, where it is.</summary>
    private static List<(long Offset, byte[] Bytes)> Video(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return [.. TopLevelBoxes.Walk(stream)
            .Where(box => box.TrackId != MuxedInitSegment.AudioTrackId)
            .Select(box => (box.Offset, file.AsSpan((int)box.Offset, (int)box.Size).ToArray()))];
    }

    /// <summary>The offset of each video fragment's moof: where each keyframe starts.</summary>
    private static List<long> KeyframeOffsets(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return [.. TopLevelBoxes.Walk(stream).Where(box => box.Type == TopLevelBoxes.Moof && box.TrackId != MuxedInitSegment.AudioTrackId).Select(box => box.Offset)];
    }

    private static void AssertFreeAndZero(byte[] file, AudioFragmentPlace place)
    {
        ReadOnlySpan<byte> range = file.AsSpan((int)place.Offset, place.Size);
        Assert.Equal((uint)place.Size, BinaryPrimitives.ReadUInt32BigEndian(range));
        Assert.Equal("free"u8.ToArray(), range[4..8].ToArray());
        Assert.True(range[8..].IndexOfAnyExcept((byte)0) < 0, $"The free box at {place.Offset} holds bytes that are not zero.");
    }

    [Fact]
    public void Expiring_audio_keeps_the_file_size_the_keyframe_offsets_and_every_video_byte()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);
        Assert.True(audio.Count > 3, $"{audio.Count} audio fragments");

        AudioExpiryOutcome outcome = Store().ExpireAudio(Id, audio);

        byte[] expired = OnDisk();
        Assert.Equal(audio.Count, outcome.Fragments);
        Assert.Equal(_recorded.Length, expired.Length);
        Assert.Equal(KeyframeOffsets(_recorded), KeyframeOffsets(expired));
        Assert.Equal(Video(_recorded), Video(expired), (one, other) => one.Offset == other.Offset && one.Bytes.AsSpan().SequenceEqual(other.Bytes));

        // Every byte outside the audio ranges is the recorder's.
        var outside = new bool[expired.Length];
        Array.Fill(outside, true);
        foreach (AudioFragmentPlace place in audio)
        {
            Array.Fill(outside, false, (int)place.Offset, place.Size);
        }

        Assert.All(Enumerable.Range(0, expired.Length).Where(at => outside[at]), at => Assert.Equal(_recorded[at], expired[at]));

        // The video-only view is the recording's own video, byte for byte.
        using var before = new MemoryStream(_recorded);
        using var after = new MemoryStream(expired);
        Assert.Equal(ReadAll(SegmentViews.VideoOnly(before)), ReadAll(SegmentViews.VideoOnly(after)));
    }

    [Fact]
    public void An_expired_fragment_is_one_free_box_of_the_same_size_full_of_zeros()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);

        Store().ExpireAudio(Id, audio);

        byte[] expired = OnDisk();
        foreach (AudioFragmentPlace place in audio)
        {
            AssertFreeAndZero(expired, place);
        }

        // The walk sees no audio fragment any more, and the init still says there was a track 2.
        using var stream = new MemoryStream(expired);
        Assert.DoesNotContain(TopLevelBoxes.Walk(stream), box => box.TrackId == MuxedInitSegment.AudioTrackId);
        stream.Position = 0;
        Assert.True(MuxedInitSegment.HasAudio(SegmentViews.ReadInit(stream)!));

        // Expiring again changes nothing: each place is a free box of its size already.
        Store().ExpireAudio(Id, audio);
        Assert.Equal(expired, OnDisk());
    }

    [Fact]
    public void A_crash_halfway_through_an_expiry_leaves_a_file_that_still_plays()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);
        const int Written = 2;

        Assert.Throws<InvalidOperationException>(() => Store(afterHeader: count =>
        {
            if (count == Written)
            {
                throw new InvalidOperationException("The process stops here.");
            }
        }).ExpireAudio(Id, audio));

        // Each fragment is still whole or already one free box; the walk reads every video fragment and the rest of the audio.
        byte[] half = OnDisk();
        Assert.Equal(_recorded.Length, half.Length);
        using (var stream = new MemoryStream(half))
        {
            List<TopLevelBox> boxes = [.. TopLevelBoxes.WalkWithFree(stream)];
            Assert.Equal(boxes.Sum(box => box.Size), half.Length);
            Assert.Equal(Written, boxes.Count(box => box.Type == TopLevelBoxes.Free));
            Assert.Equal(audio.Count - Written, boxes.Count(box => box.TrackId == MuxedInitSegment.AudioTrackId));
            Assert.Equal(KeyframeOffsets(_recorded), KeyframeOffsets(half));
            stream.Position = 0;
            Assert.Equal(audio.Count - Written, AudioFragmentReader.ReadByFragment(stream, default).Fragments.Count());
        }

        if (MediaTools.SkipReason is null)
        {
            // The harness's pictures are stand-in bytes that no decoder takes, so ffmpeg is asked to demux only: it reads
            // every video packet of the half-expired file, as many as of the recording, and the audio that is left.
            string whole = Path.Combine(_directory.Path, "whole.mp4");
            string copy = Path.Combine(_directory.Path, "half.mp4");
            File.WriteAllBytes(whole, _recorded);
            File.WriteAllBytes(copy, half);
            (int exitCode, string packets, _) = MediaTools.Run("ffprobe", "-v", "fatal", "-show_entries", "packet=stream_index", "-of", "csv=p=0", copy);
            (int wholeExit, string wholePackets, _) = MediaTools.Run("ffprobe", "-v", "fatal", "-show_entries", "packet=stream_index", "-of", "csv=p=0", whole);
            Assert.Equal((0, 0), (exitCode, wholeExit));
            int Count(string listed, string stream) => listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Count(line => line == stream);
            Assert.True(Count(packets, "0") > 0, packets);
            Assert.Equal(Count(wholePackets, "0"), Count(packets, "0"));
            Assert.InRange(Count(packets, "1"), 1, Count(wholePackets, "1") - 1);
        }

        // The next run finishes it.
        AudioExpiryOutcome outcome = Store().ExpireAudio(Id, audio);
        Assert.Equal(audio.Count, outcome.Fragments);
        byte[] done = OnDisk();
        foreach (AudioFragmentPlace place in audio)
        {
            AssertFreeAndZero(done, place);
        }

        Assert.Equal(Video(_recorded).Select(box => box.Offset), Video(done).Select(box => box.Offset));
    }

    [Fact]
    public void Recovery_marks_a_segment_with_free_boxes_where_audio_was_as_expired()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);
        var time = new ManualTimeProvider(Now);

        // Halfway: the row lists every place, the free ones too, and the audio is not yet expired.
        Assert.Throws<InvalidOperationException>(() => Store(afterHeader: count => throw new InvalidOperationException("Stopped.")).ExpireAudio(Id, audio));
        using (SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, Store(), time, out _))
        {
            SegmentAudioInfo half = index.AudioOf(Id)!;
            Assert.Null(half.ExpiredAt);
            Assert.Equal(audio.Select(place => (place.Offset, place.Size)), half.Fragments.Select(place => (place.Offset, place.Size)));
        }

        foreach (string file in Directory.GetFiles(_directory.Path, SegmentIndex.FileName + "*"))
        {
            File.Delete(file);
        }

        Store().ExpireAudio(Id, audio);
        using (SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, Store(), time, out IndexRecovery recovery))
        {
            Assert.Equal(1, recovery.Added);
            SegmentAudioInfo rebuilt = index.AudioOf(Id)!;
            Assert.Equal(Now, rebuilt.ExpiredAt);
            Assert.Equal(("AAC", 16000, 1), (rebuilt.Format.Codec, rebuilt.Format.SampleRate, rebuilt.Format.Channels));
            Assert.Equal(audio.Select(place => (place.Offset, place.Size)), rebuilt.Fragments.Select(place => (place.Offset, place.Size)));
            Assert.Equal(Now, index.AudioIn(Id.CameraId, Id.Stream, Id.StartUtc.AddMinutes(-1), Id.StartUtc.AddMinutes(1))[Id.StartUtc].ExpiredAt);
            Assert.Empty(index.AudioToExpire(Id.CameraId, Id.Stream, Now, 10));
        }
    }

    [Fact]
    public void Recovery_after_a_crash_before_the_bodies_were_zeroed_leaves_the_segment_for_the_job()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);
        var time = new ManualTimeProvider(Now);

        // Every header is written, and the process stops before any body is zeroed: the old sound is inside the free boxes.
        Assert.Throws<InvalidOperationException>(() => Store(afterHeader: count =>
        {
            if (count == audio.Count)
            {
                throw new InvalidOperationException("The process stops before the bodies.");
            }
        }).ExpireAudio(Id, audio));
        using (var stream = new MemoryStream(OnDisk()))
        {
            Assert.DoesNotContain(TopLevelBoxes.Walk(stream), box => box.TrackId == MuxedInitSegment.AudioTrackId);
        }

        using (SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, Store(), time, out _))
        {
            SegmentAudioInfo rebuilt = index.AudioOf(Id)!;
            Assert.Null(rebuilt.ExpiredAt);
            Assert.Equal(audio.Select(place => (place.Offset, place.Size)), rebuilt.Fragments.Select(place => (place.Offset, place.Size)));
            Assert.Equal([Id], index.AudioToExpire(Id.CameraId, Id.Stream, Now, 10).Select(row => row.Id));

            // The job runs again on the places the row lists, and zeros the bodies.
            Store().ExpireAudio(Id, rebuilt.Fragments);
        }

        byte[] done = OnDisk();
        foreach (AudioFragmentPlace place in audio)
        {
            AssertFreeAndZero(done, place);
        }
    }

    [Fact]
    public async Task Hole_punching_is_skipped_where_the_filesystem_refuses_it_and_storage_says_so()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);
        var asked = new List<(long Offset, long Length)>();

        // A filesystem that refuses: the store writes the zeros itself and says no space was freed.
        AudioExpiryOutcome refused = Store(punch: (_, offset, length) =>
        {
            asked.Add((offset, length));
            return false;
        }).ExpireAudio(Id, audio);

        Assert.False(refused.SpaceFreed);
        Assert.Equal(audio.Select(place => (place.Offset + 8, (long)place.Size - 8)), asked);
        foreach (AudioFragmentPlace place in audio)
        {
            AssertFreeAndZero(OnDisk(), place);
        }

        // The retention executor carries it into its report, which is the media core's StorageStatus.audio_space_freed.
        var time = new ManualTimeProvider(Now);
        File.WriteAllBytes(FilePath, _recorded);
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, Store(), time, out _);
        Assert.Null(index.AudioOf(Id)!.ExpiredAt);
        CoreConfiguration configuration = CoreConfiguration.Empty with
        {
            Version = 1,
            GlobalRetention = CoreConfiguration.DefaultRetention with { AudioRetentionDays = 1 },
        };
        using var executor = new RetentionExecutor(index, Store(), work =>
        {
            work();
            return true;
        }, () => configuration, () => new VolumeFigures(1L << 40, 1L << 39), time, new RecordedLog(), new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 });

        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.AudioExpired);
        Assert.False(report.AudioSpaceFreed);
        Assert.Equal(Now, index.AudioOf(Id)!.ExpiredAt);
        Assert.Equal(_recorded.Length, OnDisk().Length);
        Assert.Single(index.AllClosed());

        // Where the punch is taken, the bodies are given back and the report says so.
        File.WriteAllBytes(FilePath, _recorded);
        AudioExpiryOutcome punched = Store(punch: (file, offset, length) =>
        {
            RandomAccess.Write(file, new byte[length], offset);
            return true;
        }).ExpireAudio(Id, audio);
        Assert.True(punched.SpaceFreed);
    }

    [Fact]
    public async Task Expiring_audio_does_not_hold_up_the_video_writer()
    {
        var time = new ManualTimeProvider(Now);
        FileSegmentStore store = null!;
        bool deleteRefused = false;
        bool beginRefused = false;
        store = Store(afterHeader: _ =>
        {
            // While the expiry works the segment is the store's: a writer cannot take it, and a deletion is refused.
            deleteRefused = Assert.Throws<SegmentStoreException>(() => store.Delete(Id)).Failure == SegmentStoreFailure.InUse;
            beginRefused = Assert.Throws<SegmentStoreException>(() => store.Begin(Id, new byte[8])).Failure == SegmentStoreFailure.Io;
        });
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, store, time, out _);
        CoreConfiguration configuration = CoreConfiguration.Empty with
        {
            Version = 1,
            GlobalRetention = CoreConfiguration.DefaultRetention with { AudioRetentionDays = 1 },
        };

        // A writing thread that is busy for as long as the test lasts: what is posted to it never runs.
        var posted = new List<Action>();
        using var executor = new RetentionExecutor(index, store, work =>
        {
            posted.Add(work);
            return true;
        }, () => configuration, () => new VolumeFigures(1L << 40, 1L << 39), time, new RecordedLog(), new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 });

        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, report.AudioExpired);
        Assert.Empty(posted);
        Assert.Equal(Now, index.AudioOf(Id)!.ExpiredAt);
        Assert.True(deleteRefused);
        Assert.True(beginRefused);
        foreach (AudioFragmentPlace place in AudioOf(_recorded))
        {
            AssertFreeAndZero(OnDisk(), place);
        }

        // Done, the segment is let go.
        Assert.False(store.IsWriting(Id));
    }

    [HolePunchFact]
    public void Hole_punching_on_this_filesystem_leaves_zeros_and_the_size()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);

        AudioExpiryOutcome outcome = new FileSegmentStore(Root).ExpireAudio(Id, audio);
        _output.WriteLine($"This filesystem {(outcome.SpaceFreed ? "took the hole punch: the bodies were given back" : "refused the hole punch: the zeros were written")}.");

        // Whether this filesystem took the punch is its own business; either way the bodies read as zeros.
        byte[] expired = OnDisk();
        Assert.Equal(_recorded.Length, expired.Length);
        Assert.Equal(audio.Count, outcome.Fragments);
        foreach (AudioFragmentPlace place in audio)
        {
            AssertFreeAndZero(expired, place);
        }
    }

    [Fact]
    public void A_place_that_holds_no_audio_fragment_refuses_the_whole_segment_and_writes_nothing()
    {
        List<AudioFragmentPlace> audio = AudioOf(_recorded);
        long video = KeyframeOffsets(_recorded)[1];
        List<AudioFragmentPlace> wrong = [.. audio, new AudioFragmentPlace(video, audio[0].Size, 0, 0)];

        SegmentStoreException refused = Assert.Throws<SegmentStoreException>(() => Store().ExpireAudio(Id, wrong));

        Assert.Equal(SegmentStoreFailure.Refused, refused.Failure);
        Assert.Equal(_recorded, OnDisk());
    }

    private static byte[] ReadAll(Stream view)
    {
        using var copy = new MemoryStream();
        view.Position = 0;
        view.CopyTo(copy);
        return copy.ToArray();
    }
}

/// <summary>Hole punching is a Linux syscall (fallocate); elsewhere the store writes the zeros itself, which the other tests cover.</summary>
internal sealed class HolePunchFactAttribute : FactAttribute
{
    public HolePunchFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "Hole punching (fallocate) is Linux only; on this system expiry writes the zeros itself.";
        }
    }
}
