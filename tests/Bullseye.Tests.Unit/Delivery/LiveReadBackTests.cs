using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// A real encoded stream through the hub and a live session to a viewer that joins in the middle,
/// and what the viewer received through readers that are not ours: ffprobe reads the timing back
/// and ffmpeg decodes every picture. The source is the one <see cref="FfmpegReadBackTests"/>
/// encodes: fifty frames, a keyframe at the first and at the twenty-sixth. Skipped where ffmpeg,
/// ffprobe or the two encoders are not installed.
/// </summary>
public class LiveReadBackTests
{
    private const int Frames = FfmpegReadBackTests.Frames;
    private const int Frame = FfmpegReadBackTests.Frame;
    private const int JoinedAfter = 31;
    private const int SecondKeyframe = 25;

    [MediaToolsTheory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public async Task Ffmpeg_decodes_what_a_viewer_that_joined_in_the_middle_received(VideoCodec codec)
    {
        FfmpegReadBackTests.Source source = (codec == VideoCodec.H264 ? FfmpegReadBackTests.H264Source : FfmpegReadBackTests.H265Source).Value;
        long start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 14, 8, 0, 0, TimeSpan.Zero)).Ticks;
        List<AccessUnit> units = FfmpegReadBackTests.AccessUnits(codec, source.AnnexB, start);
        Assert.Equal(Frames, units.Count);
        Assert.Equal([0, SecondKeyframe], Enumerable.Range(0, Frames).Where(i => units[i].IsKeyframe));

        var hub = new LiveHub(16 * 1024 * 1024);
        hub.BeginSession(codec);
        foreach (AccessUnit unit in units[..JoinedAfter])
        {
            hub.Publish(unit);
        }

        // The viewer starts at the newest keyframe, not at the frame it joined at: the backlog is
        // frames 25 to 30, and every frame from there on but the newest reaches it.
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        LiveSubscription subscription = hub.Subscribe()!;
        Assert.Equal(units[SecondKeyframe..JoinedAfter], subscription.Backlog);
        Task session = LiveSession.RunAsync(viewer.Server, subscription, CancellationToken.None).WaitAsync(LiveViewer.Patience);
        foreach (AccessUnit unit in units[JoinedAfter..])
        {
            hub.Publish(unit);
        }

        const int Received = Frames - SecondKeyframe - 1;
        await viewer.UntilAsync(2 + Received);
        hub.Close();
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await viewer.ClosedAsync());
        await session;

        // The shape a browser is given: a description, the init segment, then one moof and mdat per frame.
        IReadOnlyList<ReceivedMessage> messages = viewer.Messages;
        Assert.Equal(2 + Received, messages.Count);
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(codec, units[0].Data);
        Assert.Equal(
            $"{{\"type\":\"init\",\"codec\":\"{configuration.CodecString}\",\"width\":{FfmpegReadBackTests.Width},\"height\":{FfmpegReadBackTests.Height},\"startMs\":{(units[SecondKeyframe].Time.Ticks / 90m).ToString("0.###", CultureInfo.InvariantCulture)}{LiveFragmenterTests.Backlog(units[JoinedAfter - 1].Time.Ticks - units[SecondKeyframe].Time.Ticks)}}}",
            messages[0].Text);
        Assert.Equal(["ftyp", "moov"], Mp4Box.Parse(messages[1].Payload).Select(box => box.Type));
        Assert.All(viewer.Fragments, fragment => Assert.Equal(["moof", "mdat"], Mp4Box.Parse(fragment.Payload).Select(box => box.Type)));
        Assert.Equal(Enumerable.Range(0, Received).Select(i => new Fragment(1, (long)i * Frame, Frame, 1)), viewer.Scan().Fragments);

        string directory = Directory.CreateTempSubdirectory("bullseye-live-").FullName;
        try
        {
            string file = Path.Combine(directory, "viewer.mp4");
            File.WriteAllBytes(file, viewer.File());

            // Decoding reports nothing: no missing reference, no broken sample, no bad box.
            (int exitCode, _, string errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", file, "-f", "null", "-");
            Assert.True(exitCode == 0 && errors.Length == 0, errors);

            (exitCode, string counted, errors) = MediaTools.Run(
                "ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames,codec_tag_string", "-of", "default=nw=1", file);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            Assert.Contains($"nb_read_frames={Received}", counted, StringComparison.Ordinal);
            Assert.Contains($"codec_tag_string={(codec == VideoCodec.H264 ? "avc1" : "hvc1")}", counted, StringComparison.Ordinal);

            // The viewer's timeline starts at zero and has a frame every 3,600 ticks; only the first is a sync sample.
            (exitCode, string packets, errors) = MediaTools.Run(
                "ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts,dts,duration,flags", "-of", "csv=p=0", file);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            string[][] rows = [.. packets.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(row => row.Split(','))];
            Assert.Equal(Enumerable.Range(0, Received).Select(i => (long)i * Frame), rows.Select(row => long.Parse(row[0], CultureInfo.InvariantCulture)));
            Assert.Equal(rows.Select(row => row[0]), rows.Select(row => row[1]));
            Assert.All(rows, row => Assert.Equal("3600", row[2]));
            Assert.Equal([0], Enumerable.Range(0, Received).Where(i => rows[i][3].StartsWith('K')));

            // The pictures that come out are the source's pictures 25 to 48.
            int picture = FfmpegReadBackTests.Width * FfmpegReadBackTests.Height;
            byte[] expected = source.Pictures[(SecondKeyframe * picture)..((SecondKeyframe + Received) * picture)];
            Assert.True(expected.AsSpan().SequenceEqual(FfmpegReadBackTests.Pictures(directory, file)), "The decoded pictures differ from the source's.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Assert.Equal(Encoding.ASCII.GetBytes("ftyp"), messages[1].Payload[4..8]);
    }
}
