using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tools.AiSpike;

/// <summary>A captured set of the hub's own units: <see cref="AccessUnit"/>s and the stream's <see cref="CodecConfiguration"/>.</summary>
internal sealed class UnitFile
{
    private static readonly byte[] Magic = "BHU1"u8.ToArray();

    public VideoCodec Codec { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public byte[] ConfigurationRecord { get; init; } = [];

    public List<AccessUnit> Units { get; } = [];

    public void Write(string path)
    {
        using FileStream f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write(Magic);
        w.Write((byte)Codec);
        w.Write(Width);
        w.Write(Height);
        w.Write(ConfigurationRecord.Length);
        w.Write(ConfigurationRecord);
        w.Write(Units.Count);
        foreach (AccessUnit u in Units)
        {
            w.Write(u.Time.Ticks);
            w.Write((byte)((u.IsKeyframe ? 1 : 0) | (u.TimelineBroke ? 2 : 0)));
            w.Write(u.Data.Length);
            w.Write(u.Data.Span);
        }
    }

    public static UnitFile Read(string path)
    {
        using FileStream f = File.OpenRead(path);
        using var r = new BinaryReader(f);
        if (!r.ReadBytes(4).AsSpan().SequenceEqual(Magic))
        {
            throw new InvalidDataException("Not a unit file.");
        }

        var codec = (VideoCodec)r.ReadByte();
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        byte[] record = r.ReadBytes(r.ReadInt32());
        var file = new UnitFile { Codec = codec, Width = w, Height = h, ConfigurationRecord = record };
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            long ticks = r.ReadInt64();
            byte flags = r.ReadByte();
            byte[] data = r.ReadBytes(r.ReadInt32());
            file.Units.Add(new AccessUnit(new MediaTime(ticks), (flags & 1) != 0, data) { TimelineBroke = (flags & 2) != 0 });
        }

        return file;
    }
}

/// <summary>
/// Step 2.4's capture: runs the media core's own RTSP ingest (RtspStreamReceiver, VideoAccessUnitBuilder, the unified timeline)
/// on a stream and writes the AccessUnits it delivers, with the CodecConfiguration built from the first keyframe as the
/// pipeline builds it. These are the units the LiveHub is handed (the hub passes Data through unchanged), not a demuxed file.
/// </summary>
internal static class Capture
{
    public static async Task<int> RunAsync(string[] args)
    {
        string url = args[1];
        string output = ModelBench.Arg(args, "--out") ?? "capture.bhu";
        int seconds = int.Parse(ModelBench.Arg(args, "--seconds") ?? "20");
        var options = new RtspStreamOptions { CameraId = "capture", Role = StreamRole.Sub, Address = new Uri(url), ReceiveAudio = false };
        var clock = new UnifiedClock(TimeProvider.System);
        var timelines = new RtspStreamTimelines(clock);
        var units = new List<AccessUnit>();
        VideoCodec codec = VideoCodec.H264;
        var callbacks = new RtspStreamCallbacks
        {
            Tracks = t => codec = t.Video,
            Video = u =>
            {
                lock (units)
                {
                    units.Add(u);
                }
            },
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var receiver = new RtspStreamReceiver(options, timelines, callbacks, TimeProvider.System, NullLogger.Instance);
        await receiver.RunAsync(cts.Token);
        lock (units)
        {
            AccessUnit firstKey = units.First(u => u.IsKeyframe);
            CodecConfiguration cfg = CodecConfiguration.FromAnnexB(codec, firstKey.Data);
            var file = new UnitFile { Codec = codec, Width = cfg.Width, Height = cfg.Height, ConfigurationRecord = cfg.ConfigurationRecord.ToArray() };
            file.Units.AddRange(units);
            file.Write(output);
            Console.WriteLine($"captured {units.Count} units ({units.Count(u => u.IsKeyframe)} keyframes) of {codec} {cfg.Width}x{cfg.Height}, codec string {cfg.CodecString}, record {cfg.ConfigurationRecord.Length} bytes, {units.Sum(u => (long)u.Data.Length) / 1024} KB, into {output}");
        }

        return 0;
    }
}
