using System.Net;
using Bullseye.Control.Host.Cases;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.ControlHost;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// Every reader of segment files there was before audio could be recorded, given one segment recorded twice from the same
/// frames: with <c>recording.audio</c> off, and on (track 2 between the video's fragments). Each must read the video of the
/// muxed one exactly as it reads the other.
/// </summary>
public sealed class MuxedReadersTests : IDisposable
{
    private const long S = RecorderHarness.S;

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    public static TheoryData<string> Readers => ["FragmentReader", "keyframe offsets", "index recovery", "still slice", "gapcheck", "case export"];

    /// <summary>Two segments of 10 s each (cut at 10 s), recorded with and without audio, with a hole in the camera's audio in the first.</summary>
    private static (List<StoredSegment> Plain, List<StoredSegment> Muxed, AudioRun PlainRun, AudioRun MuxedRun) Record()
    {
        var options = new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(10) };
        AudioRun plain = new AudioRun(recordAudio: false, options: options).Feed(0, (20 * S) - RecorderHarness.F, silentAt: ticks => ticks > 3 * S && ticks < 4 * S);
        AudioRun muxed = new AudioRun(options: options).Feed(0, (20 * S) - RecorderHarness.F, silentAt: ticks => ticks > 3 * S && ticks < 4 * S);
        plain.Recorder.Complete();
        muxed.Recorder.Complete();
        List<StoredSegment> without = [.. plain.Harness.Store.Inner.Segments];
        List<StoredSegment> with = [.. muxed.Harness.Store.Inner.Segments];
        Assert.Equal(2, without.Count);
        Assert.Equal(without.Select(segment => segment.Id), with.Select(segment => segment.Id));
        Assert.All(with, segment => Assert.Contains(SegmentAudioMuxTests.Boxes(segment.Bytes), box => box.Track == 2));
        return (without, with, plain, muxed);
    }

    [Theory]
    [MemberData(nameof(Readers))]
    public async Task Every_existing_reader_reads_the_video_of_a_muxed_segment_as_before(string reader)
    {
        (List<StoredSegment> plain, List<StoredSegment> muxed, AudioRun plainRun, AudioRun muxedRun) = Record();
        switch (reader)
        {
            case "FragmentReader":
                foreach ((StoredSegment without, StoredSegment with) in plain.Zip(muxed))
                {
                    FragmentScan a = FragmentReader.Read(without.Open());
                    FragmentScan b = FragmentReader.Read(with.Open());
                    Assert.False(b.Truncated);
                    Assert.Equal(a.Timescales[1], b.Timescales[1]);
                    Assert.Equal(a.Fragments, b.Fragments.Where(fragment => fragment.TrackId == 1));
                    Assert.Equal(a.SampleStats.Select(Stats), b.SampleStats.Where(stats => stats.TrackId == 1).Select(Stats));
                }

                break;

            case "keyframe offsets":
                // Same times; each offset is that of the same video fragment, moved by the audio before it.
                List<SegmentGrowth> a1 = [.. plainRun.Growths.Select(growth => growth.Growth)];
                List<SegmentGrowth> b1 = [.. muxedRun.Growths.Where(growth => !growth.Growth.AudioOnly).Select(growth => growth.Growth)];
                Assert.Equal(a1.Select(growth => (growth.FragmentTimeTicks, growth.FragmentOrdinal, growth.DurationTicks)), b1.Select(growth => (growth.FragmentTimeTicks, growth.FragmentOrdinal, growth.DurationTicks)));
                foreach ((SegmentId id, SegmentGrowth growth) in muxedRun.Growths.Where(growth => !growth.Growth.AudioOnly))
                {
                    byte[] file = muxed.Single(segment => segment.Id == id).Bytes;
                    byte[] before = plain.Single(segment => segment.Id == id).Bytes;
                    SegmentGrowth same = plainRun.Growths.Single(each => each.Id == id && each.Growth.FragmentOrdinal == growth.FragmentOrdinal).Growth;
                    Assert.Equal(VideoFragmentAt(before, same.FragmentOffset), VideoFragmentAt(file, growth.FragmentOffset));
                }

                break;

            case "index recovery":
                using (SegmentIndex a = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, "a", SegmentIndex.FileName), plainRun.Harness.Store.Inner, TimeProvider.System, out _))
                using (SegmentIndex b = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, "b", SegmentIndex.FileName), muxedRun.Harness.Store.Inner, TimeProvider.System, out _))
                {
                    Assert.Equal(a.AllClosed().Select(segment => (segment.Id, segment.DurationTicks)), b.AllClosed().Select(segment => (segment.Id, segment.DurationTicks)));
                    Assert.Equal(muxed.Select(segment => (long)segment.Bytes.Length), b.AllClosed().Select(segment => segment.SizeBytes));
                }

                break;

            case "still slice":
                foreach ((StoredSegment without, StoredSegment with) in plain.Zip(muxed))
                {
                    for (double second = 0; second < 10; second += 0.7)
                    {
                        DateTimeOffset at = without.Id.StartUtc.AddSeconds(second);
                        StillPlace? a = StillSlicer.FromFile(without.Open(), new IndexedSegment(without.Id, 10 * S, without.Bytes.Length, false), at, 90_000);
                        StillPlace? b = StillSlicer.FromFile(with.Open(), new IndexedSegment(with.Id, 10 * S, with.Bytes.Length, false), at, 90_000);
                        Assert.Equal(a!.KeyframeUtc, b!.KeyframeUtc);
                        Assert.Equal(await Slice(without.Bytes, a), await Slice(with.Bytes, b, videoOnly: true));
                    }
                }

                // From the index's keyframe offsets: the slice runs to the next keyframe, and holds that moment's video.
                using (SegmentIndex index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, "c", SegmentIndex.FileName), new InMemorySegmentStore(), TimeProvider.System, out _))
                {
                    foreach ((SegmentId id, SegmentGrowth growth) in muxedRun.Growths)
                    {
                        if (index.Find(id) is null)
                        {
                            index.Opened(id, 100);
                        }

                        index.Grown(id, growth.SizeBytes, growth.DurationTicks, growth.AudioOnly ? null : growth.Keyframe, growth.Audio);
                    }

                    foreach (StoredSegment with in muxed)
                    {
                        index.Closed(with.Id);
                    }

                    StillPlace place = index.KeyframeAt("gate", StreamRole.Main, muxed[0].Id.StartUtc.AddSeconds(4.5))!;
                    StillPlace before = StillSlicer.FromFile(plain[0].Open(), new IndexedSegment(plain[0].Id, 10 * S, plain[0].Bytes.Length, false), muxed[0].Id.StartUtc.AddSeconds(4.5), 90_000)!;
                    Assert.Equal(before.KeyframeUtc, place.KeyframeUtc);
                    Assert.Equal(await Slice(plain[0].Bytes, before), await Slice(muxed[0].Bytes, place, videoOnly: true));
                }

                break;

            case "gapcheck":
                GapReport plainReport = GapScanner.Scan(Write("plain", plain), TimeSpan.FromMilliseconds(50));
                GapReport muxedReport = GapScanner.Scan(Write("muxed", muxed), TimeSpan.FromMilliseconds(50));
                Assert.Equal(plainReport.Summary(), muxedReport.Summary());
                Assert.True(muxedReport.IsClean, muxedReport.Summary());
                Assert.Equal(plainReport.Coverage, muxedReport.Coverage);
                Assert.Equal(plainReport.Stalls, muxedReport.Stalls);
                break;

            case "case export":
                (ClipMp4Writer.Result a2, byte[] fileA) = await ExportAsync(plain);
                (ClipMp4Writer.Result b2, byte[] fileB) = await ExportAsync(muxed);
                Assert.Equal((a2.Fragments, a2.Samples), (b2.Fragments, b2.Samples));
                Assert.Equal(20 * 25, b2.Samples);
                Assert.Empty(b2.Rest);
                Assert.Equal(1, b2.OtherTracks);

                // The media data are the same bytes; only the moov, which names the next free track id, may differ.
                Assert.Equal(Mdat(fileA), Mdat(fileB));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(reader), reader, null);
        }
    }

    private static (long, long, long, string) Stats(FragmentSampleStats stats) =>
        (stats.BaseDecodeTime, stats.LongestDuration, stats.LongestStart, string.Join(',', stats.DurationCounts));

    /// <summary>The bytes of the video fragment (moof and mdat) at an offset of a file.</summary>
    private static byte[] VideoFragmentAt(byte[] file, long offset)
    {
        using var stream = new MemoryStream(file);
        TopLevelBox box = TopLevelBoxes.Walk(stream).Single(each => each.Offset == offset);
        Assert.Equal(1u, box.TrackId);
        return file.AsSpan((int)box.Offset, (int)box.Size).ToArray();
    }

    /// <summary>A still's slice; with <paramref name="videoOnly"/> the init as video only and the slice's audio fragments left out.</summary>
    private static async Task<byte[]> Slice(byte[] file, StillPlace place, bool videoOnly = false)
    {
        using var output = new MemoryStream();
        await StillSlicer.CopyAsync(new MemoryStream(file), place, output, CancellationToken.None);
        byte[] slice = output.ToArray();
        if (!videoOnly)
        {
            return slice;
        }

        List<(uint Type, uint? Track, byte[] Bytes)> boxes = SegmentAudioMuxTests.Boxes(slice);
        byte[] init = MuxedInitSegment.WithoutAudio([.. boxes.Where(box => box.Type != TopLevelBoxes.Moof).SelectMany(box => box.Bytes)]);
        return [.. init, .. boxes.Where(box => box.Type == TopLevelBoxes.Moof && box.Track == 1).SelectMany(box => box.Bytes)];
    }

    private string Write(string name, List<StoredSegment> segments)
    {
        string root = Path.Combine(_directory.Path, name);
        foreach (StoredSegment segment in segments)
        {
            string path = Path.Combine(root, SegmentPath.For(segment.Id));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, segment.Bytes);
        }

        return root;
    }

    private static async Task<(ClipMp4Writer.Result Result, byte[] File)> ExportAsync(List<StoredSegment> segments)
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Media.Segments = _ =>
        {
            var reply = new Wire.SegmentsReply();
            foreach (StoredSegment segment in segments)
            {
                reply.Segments.Add(new Wire.Segment { StartUnixMs = segment.Id.StartUtc.ToUnixTimeMilliseconds(), DurationMs = 10_000, SizeBytes = segment.Bytes.Length });
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(segments.Single(segment => segment.Id.StartUtc.ToUnixTimeMilliseconds() == start).Bytes),
        };
        SegmentReader reader = host.Services.GetRequiredService<SegmentReader>();
        DateTimeOffset from = segments[0].Id.StartUtc;
        IReadOnlyList<Wire.Segment> listed = await reader.ListAsync("gate", "main", from, from.AddSeconds(20), CancellationToken.None);
        using var output = new MemoryStream();
        ClipMp4Writer.Result result = await ClipMp4Writer.WriteAsync("gate", "main", listed, from, from.AddSeconds(20), reader, (_, _) => ValueTask.FromResult<Stream>(output), CancellationToken.None);
        return (result, output.ToArray());
    }

    private static byte[] Mdat(byte[] file) =>
        [.. SegmentAudioMuxTests.Boxes(file).Where(box => box.Type == TopLevelBoxes.Mdat).SelectMany(box => box.Bytes)];
}
