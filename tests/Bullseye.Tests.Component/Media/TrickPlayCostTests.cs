using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using Bullseye.Control.Host.Stills;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Media;

/// <summary>
/// What a picture of trick play costs the box, measured: the still path (one ffmpeg run per still, the slice in on stdin, a
/// JPEG out) against the keyframe path (the moof and the keyframe read, nothing decoded). The footage is a fixture ffmpeg makes
/// here, 640×360 at 15 fps with a keyframe every 2 s, as fragmented MP4 that starts each fragment with a keyframe as the recorder
/// does; the numbers are this machine's, not the box's. Opt in: <c>BULLSEYE_BENCH=1</c> (and ffmpeg on the PATH); otherwise it
/// returns at once.
/// </summary>
public sealed class TrickPlayCostTests(ITestOutputHelper output)
{
    private const int Fragments = 10;
    private const int Rounds = 200;

    private static readonly string[] Hevc = ["-tag:v", "hvc1", "-x265-params", "log-level=error:keyint=30:min-keyint=30:scenecut=0"];

    [Theory]
    [InlineData("libx264")]
    [InlineData("libx265")]
    public async Task A_keyframe_costs_the_box_far_less_than_a_still(string encoder)
    {
        if (Environment.GetEnvironmentVariable("BULLSEYE_BENCH") != "1")
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "bullseye-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string clip = Path.Combine(directory, "clip.mp4");
            Run("ffmpeg", [
                "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=15,noise=alls=12:allf=t",
                "-t", "24", "-c:v", encoder, "-preset", "veryfast", "-b:v", "512k", "-g", "30", "-keyint_min", "30", "-sc_threshold", "0",
                .. encoder == "libx265" ? Hevc : [],
                "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", clip,
            ]);
            byte[] file = await File.ReadAllBytesAsync(clip);
            List<long> moofs = TopLevel(file, "moof");
            Assert.True(moofs.Count > Fragments, $"{moofs.Count} fragments");
            var segment = new IndexedSegment(new SegmentId("gate", StreamRole.Sub, DateTimeOffset.UnixEpoch), 0, file.Length, false);
            StillPlace Place(int i) => new(segment, moofs[0], moofs[i], i + 1 < moofs.Count ? moofs[i + 1] : file.Length, DateTimeOffset.UnixEpoch.AddSeconds(2 * i), false, false);

            // The still path: the slice (the init and the fragment) through ffmpeg as FfmpegStillEncoder runs it, its CPU read off the process.
            TimeSpan stillCpu = TimeSpan.Zero;
            TimeSpan stillWall = TimeSpan.Zero;
            long jpegBytes = 0;
            for (int i = 1; i <= Fragments; i++)
            {
                StillPlace place = Place(i);
                byte[] slice = [.. file.AsSpan(0, (int)place.InitLength), .. file.AsSpan((int)place.FragmentStart, (int)(place.FragmentEnd - place.FragmentStart))];
                (TimeSpan cpu, TimeSpan wall, int bytes) = Encode(slice);
                stillCpu += cpu;
                stillWall += wall;
                jpegBytes += bytes;
            }

            // The keyframe path, as the media core runs it for each moment.
            await using var stream = new MemoryStream(file, writable: false);
            SegmentVideo video = await KeyframeReader.VideoAsync(stream, Place(1), CancellationToken.None) ?? throw new InvalidOperationException("no video track");
            long keyframeBytes = 0;
            long fragmentBytes = 0;
            for (int i = 1; i <= Fragments; i++)
            {
                var found = (KeyframeRead.Found)await KeyframeReader.ReadAsync(stream, Place(i), video, CancellationToken.None);
                keyframeBytes += found.Sample.Length;
                fragmentBytes += Place(i).FragmentEnd - Place(i).FragmentStart;
            }

            TimeSpan cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            for (int round = 0; round < Rounds; round++)
            {
                for (int i = 1; i <= Fragments; i++)
                {
                    StillPlace place = Place(i);
                    _ = await KeyframeReader.VideoAsync(stream, place, CancellationToken.None);
                    _ = await KeyframeReader.ReadAsync(stream, place, video, CancellationToken.None);
                }
            }

            watch.Stop();
            double keyframeCpuMs = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds / (Rounds * Fragments);
            double keyframeWallMs = watch.Elapsed.TotalMilliseconds / (Rounds * Fragments);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{encoder} ({video.Configuration.CodecString}, {video.Configuration.Width}x{video.Configuration.Height}): still {stillCpu.TotalMilliseconds / Fragments:0.0} ms CPU ({stillWall.TotalMilliseconds / Fragments:0.0} ms wall), JPEG {jpegBytes / Fragments} B, slice {fragmentBytes / Fragments} B; keyframe {keyframeCpuMs:0.000} ms CPU ({keyframeWallMs:0.000} ms wall, init re-read included), {keyframeBytes / Fragments} B"));
            Assert.True(keyframeCpuMs * 20 < stillCpu.TotalMilliseconds / Fragments);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (TimeSpan Cpu, TimeSpan Wall, int Bytes) Encode(byte[] slice)
    {
        var start = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in FfmpegStillEncoder.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var watch = Stopwatch.StartNew();
        using Process process = Process.Start(start)!;
        Task<int> read = Task.Run(() =>
        {
            using var jpeg = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(jpeg);
            return (int)jpeg.Length;
        });
        Task drain = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.BaseStream.Write(slice);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // ffmpeg has its one frame and stops reading, as FfmpegStillEncoder's runs do.
        }
        process.WaitForExit();
        int bytes = read.GetAwaiter().GetResult();
        drain.GetAwaiter().GetResult();
        watch.Stop();
        Assert.True(bytes > 0, "ffmpeg made no picture");
        return (process.TotalProcessorTime, watch.Elapsed, bytes);
    }

    private static void Run(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, errors);
    }

    /// <summary>The offsets of the top-level boxes of a type.</summary>
    private static List<long> TopLevel(byte[] file, string type)
    {
        uint wanted = BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(type));
        var found = new List<long>();
        long at = 0;
        while (at + 8 <= file.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at));
            if (BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at + 4)) == wanted)
            {
                found.Add(at);
            }

            if (size < 8)
            {
                break;
            }

            at += size;
        }

        return found;
    }
}
