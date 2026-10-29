using System.Text.Json;

namespace Bullseye.Tools.AudioSpike;

/// <summary>One file the tool made: what it holds, its MIME type for MSE, and which V-lines it serves.</summary>
public sealed record MadeFile(string File, string Mime, string Video, string Audio, string Variant, string Lines);

/// <summary>
/// <c>audiospike make &lt;inputs&gt; &lt;out&gt;</c>: every segment of V1, V2, V6 and V11 to V13 from the elementary streams that
/// inputs.sh made (H.264, VP9, AAC, G.726) and the tone the tool makes itself (G.711, Opus, FLAC).
/// </summary>
public static class Make
{
    public const double HoleFrom = 3.0;
    public const double HoleTo = 5.0;

    public static IReadOnlyList<MadeFile> Run(string inputs, string output)
    {
        Directory.CreateDirectory(output);
        short[] pcm = Synth.ToneWithClicks(8000, 10.5);
        VideoTrack h264 = Segments.H264("h264", File.ReadAllBytes(Path.Combine(inputs, "video.h264")), 640, 360);
        VideoTrack vp9 = Segments.Vp9("vp9", File.ReadAllBytes(Path.Combine(inputs, "video.ivf")));
        var audio = new List<AudioTrack>
        {
            Segments.Aac("aac", File.ReadAllBytes(Path.Combine(inputs, "aac8.aac"))),
            Segments.Aac("aac16", File.ReadAllBytes(Path.Combine(inputs, "aac16.aac"))),
            Segments.HeAac("heaac", File.ReadAllBytes(Path.Combine(inputs, "aac16.aac"))),
            Segments.Opus("opus", pcm),
            Segments.Flac("flac", pcm),
            Segments.G711("alaw", pcm, aLaw: true),
            Segments.G711("ulaw", pcm, aLaw: false),
        };
        var made = new List<MadeFile>();

        void Save(string file, VideoTrack? video, AudioTrack? track, SegmentPlan plan, string variant, string lines)
        {
            File.WriteAllBytes(Path.Combine(output, file), Segments.Write(video, track, plan));
            VideoTrack? shownVideo = plan.WithVideo ? video : null;
            AudioTrack? shownAudio = plan.WithAudio && !plan.VideoOnlyInit ? track : null;
            made.Add(new MadeFile(file, Segments.Mime(shownVideo, shownAudio), video?.Name ?? "", track?.Name ?? "", variant, lines));
        }

        Save("video-h264.mp4", h264, null, new SegmentPlan(WithAudio: false), "video only", "control");
        Save("video-vp9.mp4", vp9, null, new SegmentPlan(WithAudio: false), "video only", "control");
        foreach (AudioTrack track in audio)
        {
            Save($"audio-{track.Name}.mp4", null, track, new SegmentPlan(WithVideo: false), "audio only", "V1 V6 control");
            Save($"audio-{track.Name}-hole.mp4", null, track, new SegmentPlan(WithVideo: false, DropFrom: HoleFrom, DropTo: HoleTo), "audio only, 3-5 s missing", "V2");
            Save($"muxed-h264-{track.Name}.mp4", h264, track, new SegmentPlan(), "muxed", "V11");
        }

        foreach (AudioTrack track in audio.Where(a => a.Name is "aac" or "alaw" or "opus" or "flac"))
        {
            Save($"free-h264-{track.Name}.mp4", h264, track, new SegmentPlan(FreeFrom: HoleFrom, FreeTo: HoleTo), "muxed, audio 3-5 s overwritten by free", "V12");
            Save($"vinit-h264-{track.Name}.mp4", h264, track, new SegmentPlan(VideoOnlyInit: true), "video-only init, muxed media", "V12");
            Save($"vinitfree-h264-{track.Name}.mp4", h264, track, new SegmentPlan(VideoOnlyInit: true, FreeFrom: HoleFrom, FreeTo: HoleTo), "video-only init, muxed media with free", "V12");
            Save($"seq-pertrack-h264-{track.Name}.mp4", h264, track, new SegmentPlan(Sequence: SequenceMode.PerTrack), "mfhd per track", "V13");
            Save($"seq-gaps-h264-{track.Name}.mp4", h264, track, new SegmentPlan(Sequence: SequenceMode.Gaps), "mfhd shared with jumps", "V13");
        }

        // The royalty-free control: the same layout with VP9, for a browser without H.264.
        foreach (AudioTrack track in audio.Where(a => a.Name is "opus" or "flac"))
        {
            Save($"muxed-vp9-{track.Name}.mp4", vp9, track, new SegmentPlan(), "muxed", "V11");
            Save($"free-vp9-{track.Name}.mp4", vp9, track, new SegmentPlan(FreeFrom: HoleFrom, FreeTo: HoleTo), "muxed, audio 3-5 s overwritten by free", "V12");
            Save($"vinit-vp9-{track.Name}.mp4", vp9, track, new SegmentPlan(VideoOnlyInit: true), "video-only init, muxed media", "V12");
            Save($"vinitfree-vp9-{track.Name}.mp4", vp9, track, new SegmentPlan(VideoOnlyInit: true, FreeFrom: HoleFrom, FreeTo: HoleTo), "video-only init, muxed media with free", "V12");
            Save($"seq-pertrack-vp9-{track.Name}.mp4", vp9, track, new SegmentPlan(Sequence: SequenceMode.PerTrack), "mfhd per track", "V13");
            Save($"seq-gaps-vp9-{track.Name}.mp4", vp9, track, new SegmentPlan(Sequence: SequenceMode.Gaps), "mfhd shared with jumps", "V13");
        }

        // V6: G.726 under the sample entries a reader might take for it. Which, if any, ffprobe reads is the finding.
        foreach ((string file, int bits) in new[] { ("g726-32.raw", 4), ("g726le-32.raw", 4) })
        {
            string path = Path.Combine(inputs, file);
            if (!File.Exists(path))
            {
                continue;
            }

            byte[] raw = File.ReadAllBytes(path);
            string packing = file.StartsWith("g726le", StringComparison.Ordinal) ? "le" : "be";
            // 'ms' and a WAVE format tag is how QuickTime names a Windows codec: 0x0045 and 0x0064 are both G.726 to ffmpeg.
            foreach ((string fourcc, string tag) in new[] { ("g726", "g726"), ("ms\0E", "ms0045"), ("ms\0d", "ms0064") })
            {
                AudioTrack track = Segments.G726($"g726{packing}-{tag}", raw, fourcc, bits);
                Save($"g726{packing}-{tag}.mp4", null, track, new SegmentPlan(WithVideo: false), $"G.726-32 ({packing}) as '{tag}'", "V6");
            }
        }

        File.WriteAllText(Path.Combine(output, "manifest.json"), JsonSerializer.Serialize(made, JsonOptions));
        return made;
    }

    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
}
