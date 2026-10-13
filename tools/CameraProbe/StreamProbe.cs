using System.Globalization;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;

namespace Bullseye.Tools.CameraProbe;

/// <summary>What one stream turned out to carry when it was actually opened.</summary>
public sealed record StreamFacts(
    string? VideoCodec,
    string? VideoProfile,
    int? Width,
    int? Height,
    double? FrameRate,
    bool? HasBFrames,
    int? GopFrames,
    string? AudioCodec,
    int? AudioSampleRate)
{
    /// <summary>GOP length in seconds, when both the frame count and the frame rate are known.</summary>
    public double? GopSeconds => GopFrames is { } frames && FrameRate is > 0 ? frames / FrameRate : null;
}

/// <summary>What happened when the camera was asked for a keyframe while its stream was watched.</summary>
public enum KeyframeRequestOutcome
{
    /// <summary>A keyframe came where none was due.</summary>
    Honored,

    /// <summary>The camera accepted the request, and every keyframe after it came when it was due anyway.</summary>
    NotSeen,

    /// <summary>The usual GOP is so short that an extra keyframe could not be told from an ordinary one.</summary>
    CannotTell,

    /// <summary>Fewer than two keyframes came before the request, so it is not known when one was due.</summary>
    GopUnknown,

    /// <summary>The camera refused the request.</summary>
    Refused,
}

/// <summary>One video frame as it arrived: when it is shown, and whether it is a keyframe.</summary>
public sealed record WatchedFrame(MediaTime Time, bool IsKeyframe);

/// <summary>
/// What watching one stream gave: the tracks the camera described, the first keyframe with
/// its parameter sets, and the frames in the order they arrived, those before the keyframe
/// request apart from those after it. <see cref="Failure"/> is set when the stream ended by
/// itself; whatever arrived before that is still here.
/// </summary>
public sealed class StreamWatch
{
    public RtspEndReason? Failure { get; init; }

    /// <summary>The driver's own words for the failure. They quote the camera: untrusted text.</summary>
    public string FailureDetail { get; init; } = string.Empty;

    public VideoCodec? Video { get; init; }

    /// <summary>The first frame of the session, Annex B, parameter sets included. Empty when none arrived.</summary>
    public ReadOnlyMemory<byte> FirstKeyframe { get; init; }

    /// <summary><c>PCMA</c>, <c>PCMU</c> or <c>AAC</c>, as the driver names it.</summary>
    public string? AudioCodec { get; init; }

    public int? AudioClockRate { get; init; }

    public IReadOnlyList<WatchedFrame> Before { get; init; } = [];

    public IReadOnlyList<WatchedFrame> After { get; init; } = [];
}

/// <summary>Counting from keyframe to keyframe. Frames are counted, not timed, because cameras adjust their timestamps mid-stream.</summary>
public static class KeyframeMath
{
    /// <summary>A usual GOP shorter than this cannot show an extra keyframe: it could not be told from an ordinary one.</summary>
    private const int ShortestTellingGop = 20;

    /// <summary>How far into a GOP the keyframe request goes out, as a part of the GOP.</summary>
    private const double RequestPoint = 0.4;

    /// <summary>
    /// The GOP length in frames: the median number of frames from one keyframe to the next.
    /// Null when fewer than two keyframes were seen.
    /// </summary>
    public static int? GopFrames(IReadOnlyList<bool> keyframes)
    {
        List<int> lengths = [.. Intervals(keyframes).Select(interval => interval.Frames)];
        if (lengths.Count == 0)
        {
            return null;
        }

        lengths.Sort();
        return lengths[lengths.Count / 2];
    }

    /// <summary>
    /// Whether a keyframe asked for between <paramref name="before"/> and <paramref name="after"/>
    /// showed up. The usual GOP is taken from the frames before the request. A keyframe after
    /// the request is an answer when it ends a GOP clearly shorter than the usual one, or,
    /// for a camera whose GOPs before the request were all of one length, when it does not
    /// fall where a keyframe was due: the keyframes of such a camera lie on a grid, and one
    /// off the grid was asked for, even when it ends a GOP that is nearly whole. A frame or
    /// two off the grid is a lost frame, not an answer.
    /// </summary>
    public static KeyframeRequestOutcome RequestOutcome(IReadOnlyList<bool> before, IReadOnlyList<bool> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (GopFrames(before) is not { } usual)
        {
            return KeyframeRequestOutcome.GopUnknown;
        }

        if (usual < ShortestTellingGop)
        {
            return KeyframeRequestOutcome.CannotTell;
        }

        List<(int Frames, int End)> gops = Intervals([.. before, .. after]);
        if (gops.Any(gop => gop.End >= before.Count && gop.Frames < usual * 0.8))
        {
            return KeyframeRequestOutcome.Honored;
        }

        int slack = Math.Max(2, usual / 20);
        bool onGrid = gops.Where(gop => gop.End < before.Count).All(gop => Math.Abs(gop.Frames - usual) <= slack);
        int last = gops.Where(gop => gop.End < before.Count).Max(gop => gop.End);
        bool OffGrid(int keyframe)
        {
            int past = (keyframe - last) % usual;
            return Math.Min(past, usual - past) > slack;
        }

        return onGrid && gops.Any(gop => gop.End >= before.Count && OffGrid(gop.End))
            ? KeyframeRequestOutcome.Honored
            : KeyframeRequestOutcome.NotSeen;
    }

    /// <summary>
    /// How long to wait before asking for a keyframe, given the frames watched so far. A
    /// keyframe that comes on request is only told from the one that was due anyway when it
    /// comes well before that one: so the request goes out two fifths of a GOP after a
    /// keyframe, where the keyframe it brings ends a GOP less than half the usual length.
    /// Asked at any fixed moment instead, a camera with a long GOP is asked late in it as
    /// often as not, and an answer cannot be seen. Zero when the GOP is unknown or too short
    /// to tell anything.
    /// </summary>
    public static TimeSpan RequestDelay(IReadOnlyList<WatchedFrame> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        bool[] keyframes = [.. before.Select(frame => frame.IsKeyframe)];
        if (GopFrames(keyframes) is not { } usual || usual < ShortestTellingGop)
        {
            return TimeSpan.Zero;
        }

        double seconds = before.Max(frame => frame.Time).Since(before.Min(frame => frame.Time)).TotalSeconds;
        if (seconds <= 0)
        {
            return TimeSpan.Zero;
        }

        // How far into its GOP the next frame will be, and how many frames until it is two fifths in.
        int into = before.Count - Array.LastIndexOf(keyframes, true);
        int wait = (int)Math.Round(usual * RequestPoint) - into;
        while (wait < 0)
        {
            wait += usual;
        }

        return TimeSpan.FromSeconds(wait * seconds / (before.Count - 1));
    }

    /// <summary>Each complete GOP: how many frames it has, and the position of the keyframe that ended it.</summary>
    private static List<(int Frames, int End)> Intervals(IReadOnlyList<bool> keyframes)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        var intervals = new List<(int Frames, int End)>();
        int last = -1;
        for (int i = 0; i < keyframes.Count; i++)
        {
            if (!keyframes[i])
            {
                continue;
            }

            if (last >= 0)
            {
                intervals.Add((i - last, i));
            }

            last = i;
        }

        return intervals;
    }
}

/// <summary>Works the facts of a stream out of what was watched. Pure, so it is tested without a camera.</summary>
public static class StreamFactsReader
{
    public static StreamFacts Read(StreamWatch watch)
    {
        ArgumentNullException.ThrowIfNull(watch);
        if (watch.Video is not { } codec)
        {
            return new StreamFacts(null, null, null, null, null, null, null, AudioName(watch.AudioCodec), watch.AudioClockRate);
        }

        (string? profile, int? width, int? height) = Picture(codec, watch.FirstKeyframe);
        WatchedFrame[] frames = [.. watch.Before, .. watch.After];
        return new StreamFacts(
            codec == VideoCodec.H264 ? "h264" : "hevc",
            profile,
            width,
            height,
            FrameRate(frames),
            HasBFrames(frames),
            KeyframeMath.GopFrames([.. watch.Before.Select(frame => frame.IsKeyframe)]),
            AudioName(watch.AudioCodec),
            watch.AudioCodec is null ? null : watch.AudioClockRate);
    }

    /// <summary>Frames per second over the whole watch: the frames after the first, over the time from the earliest to the latest.</summary>
    private static double? FrameRate(WatchedFrame[] frames)
    {
        if (frames.Length < 2)
        {
            return null;
        }

        double seconds = frames.Max(frame => frame.Time).Since(frames.Min(frame => frame.Time)).TotalSeconds;
        return seconds > 0 ? (frames.Length - 1) / seconds : null;
    }

    /// <summary>
    /// A stream has B-frames when a frame is shown before one that arrived ahead of it. Without
    /// them every frame is shown later than the one before.
    /// </summary>
    private static bool? HasBFrames(WatchedFrame[] frames)
    {
        if (frames.Length < 2)
        {
            return null;
        }

        for (int i = 1; i < frames.Length; i++)
        {
            if (frames[i].Time < frames[i - 1].Time)
            {
                return true;
            }
        }

        return false;
    }

    private static (string? Profile, int? Width, int? Height) Picture(VideoCodec codec, ReadOnlyMemory<byte> keyframe)
    {
        int spsType = codec == VideoCodec.H264 ? 7 : 33;
        foreach (ReadOnlyMemory<byte> nal in NalUnits.Split(keyframe))
        {
            try
            {
                if (NalUnits.TypeOf(codec, nal.Span) != spsType)
                {
                    continue;
                }

                if (codec == VideoCodec.H264)
                {
                    H264Sps sps = H264Sps.Parse(nal.Span);
                    return (H264Profile(sps), sps.Width, sps.Height);
                }
                else
                {
                    H265Sps sps = H265Sps.Parse(nal.Span);
                    return (H265Profile(sps), sps.Width, sps.Height);
                }
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or NotSupportedException)
            {
                // A parameter set this tool cannot read: the codec is still known, the rest is not.
                return (null, null, null);
            }
        }

        return (null, null, null);
    }

    /// <summary>The names ffprobe uses, so the table reads as it did.</summary>
    private static string H264Profile(H264Sps sps)
    {
        bool constraint1 = (sps.ConstraintFlags & 0x40) != 0;
        return sps.ProfileIdc switch
        {
            66 => constraint1 ? "Constrained Baseline" : "Baseline",
            77 => "Main",
            88 => "Extended",
            100 => "High",
            110 => "High 10",
            122 => "High 4:2:2",
            244 => "High 4:4:4 Predictive",
            _ => string.Create(CultureInfo.InvariantCulture, $"profile {sps.ProfileIdc}"),
        };
    }

    private static string H265Profile(H265Sps sps) => sps.ProfileIdc switch
    {
        1 => "Main",
        2 => "Main 10",
        3 => "Main Still Picture",
        4 => "Rext",
        _ => string.Create(CultureInfo.InvariantCulture, $"profile {sps.ProfileIdc}"),
    };

    private static string? AudioName(string? codec) => codec switch
    {
        null => null,
        "PCMA" => "pcm_alaw",
        "PCMU" => "pcm_mulaw",
        "AAC" => "aac",
        _ => codec,
    };
}
