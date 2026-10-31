namespace Bullseye.Tools.AudioSpike;

/// <summary>An audio track ready to write: its init description and its frames, each with its duration.</summary>
public sealed record AudioTrack(string Name, TrackInfo Info, List<Sample> Frames);

/// <summary>A video track ready to write: 25 fps, a keyframe every second.</summary>
public sealed record VideoTrack(string Name, TrackInfo Info, List<Sample> Frames);

/// <summary>How the mfhd sequence numbers run (V13).</summary>
public enum SequenceMode
{
    /// <summary>One counter for every moof of the file, whatever its track.</summary>
    Shared,

    /// <summary>One counter per track.</summary>
    PerTrack,

    /// <summary>One shared counter that jumps forward by seven before each video fragment from the third on.</summary>
    Gaps,
}

/// <summary>What one segment file holds.</summary>
public sealed record SegmentPlan(
    bool WithVideo = true,
    bool WithAudio = true,
    bool VideoOnlyInit = false,
    SequenceMode Sequence = SequenceMode.Shared,
    double FreeFrom = -1,
    double FreeTo = -1,
    double DropFrom = -1,
    double DropTo = -1,
    double AudioFragmentSeconds = 0.5);

/// <summary>Builds the spike's segment files from the elementary streams ffmpeg made, in the layout of plan D3.</summary>
public static class Segments
{
    public const uint VideoTrackId = 1;
    public const uint AudioTrackId = 2;
    public const int Fps = 25;

    public static VideoTrack H264(string name, byte[] annexB, int width, int height)
    {
        Elementary.AnnexB stream = Elementary.ReadAnnexB(annexB);
        var info = new TrackInfo(VideoTrackId, true, 90000, stream.Codec, w => Elementary.AvcEntry(w, stream, width, height), width, height);
        return new VideoTrack(name, info, stream.Frames.Select(f => new Sample(f.Avcc, 90000 / Fps, f.Key)).ToList());
    }

    public static VideoTrack Vp9(string name, byte[] ivf)
    {
        Elementary.Ivf stream = Elementary.ReadIvf(ivf);
        var info = new TrackInfo(VideoTrackId, true, 90000, "vp09.00.30.08", w => Elementary.Vp9Entry(w, stream.Width, stream.Height), stream.Width, stream.Height);
        return new VideoTrack(name, info, stream.Frames.Select(f => new Sample(f.Data, 90000 / Fps, f.Key)).ToList());
    }

    /// <summary>AAC-LC from ADTS. The encoder's first frame (its priming) is dropped, so that sample 0 is the source's first.</summary>
    public static AudioTrack Aac(string name, byte[] adts)
    {
        Elementary.Adts stream = Elementary.ReadAdts(adts);
        var info = new TrackInfo(AudioTrackId, false, (uint)stream.SampleRate, "mp4a.40.2",
            w => Fmp4.AudioEntry(w, "mp4a", stream.Channels, stream.SampleRate, b => Esds(b, stream.AudioSpecificConfig)));
        return new AudioTrack(name, info, stream.Frames.Skip(1).Select(f => new Sample(f, 1024, true)).ToList());
    }

    /// <summary>The same AAC-LC frames signalled as HE-AAC (mp4a.40.5) with the SBR rate twice the core's.</summary>
    public static AudioTrack HeAac(string name, byte[] adts)
    {
        Elementary.Adts stream = Elementary.ReadAdts(adts);
        byte[] config = Elementary.HeAacConfig(Elementary.AacRateIndex(stream.SampleRate), stream.Channels);
        int rate = stream.SampleRate * 2;
        var info = new TrackInfo(AudioTrackId, false, (uint)rate, "mp4a.40.5",
            w => Fmp4.AudioEntry(w, "mp4a", stream.Channels, rate, b => Esds(b, config)));
        return new AudioTrack(name, info, stream.Frames.Skip(1).Select(f => new Sample(f, 2048, true)).ToList());
    }

    public static AudioTrack G711(string name, short[] pcm8k, bool aLaw)
    {
        byte[] coded = aLaw ? AudioSpike.G711.ALaw(pcm8k) : AudioSpike.G711.MuLaw(pcm8k);
        string type = aLaw ? "alaw" : "ulaw";
        var info = new TrackInfo(AudioTrackId, false, 8000, type, w => Fmp4.AudioEntry(w, type, 1, 8000, null));
        return new AudioTrack(name, info, Chunks(coded.Length, 160).Select(c => new Sample(coded[c], 160, true)).ToList());
    }

    public static AudioTrack Opus(string name, short[] pcm8k, int bitrate = 24000)
    {
        var encoder = new OpusFrames(8000, bitrate);
        var frames = new List<Sample>();
        for (int i = 0; i + 160 <= pcm8k.Length; i += 160)
        {
            frames.Add(new Sample(encoder.Encode(pcm8k.AsSpan(i, 160)), 960, true));
        }

        byte[] dops = encoder.DOps();
        var info = new TrackInfo(AudioTrackId, false, 48000, "opus", w => Fmp4.AudioEntry(w, "Opus", 1, 48000, b => b.Begin("dOps").Bytes(dops).End()));
        return new AudioTrack(name, info, frames);
    }

    public static AudioTrack Flac(string name, short[] pcm8k, int block = 160)
    {
        var encoder = new FlacEncoder(8000, block);
        var frames = new List<Sample>();
        for (int i = 0; i + block <= pcm8k.Length; i += block)
        {
            frames.Add(new Sample(encoder.EncodeFrame(pcm8k.AsSpan(i, block)), (uint)block, true));
        }

        byte[] streamInfo = encoder.StreamInfoBlock();
        var info = new TrackInfo(AudioTrackId, false, 8000, "flac", w => Fmp4.AudioEntry(w, "fLaC", 1, 8000, b => b.BeginFull("dfLa", 0, 0).Bytes(streamInfo).End()));
        return new AudioTrack(name, info, frames);
    }

    /// <summary>A G.726 stream (raw codewords from ffmpeg) under a sample entry of the caller's choice, for V6.</summary>
    public static AudioTrack G726(string name, byte[] raw, string fourcc, int bitsPerSample)
    {
        int bytesPer20Ms = 160 * bitsPerSample / 8;
        var info = new TrackInfo(AudioTrackId, false, 8000, fourcc.Replace('\0', '_'), w => Fmp4.AudioEntry(w, fourcc, 1, 8000, null, bitsPerSample));
        return new AudioTrack(name, info, Chunks(raw.Length, bytesPer20Ms).Select(c => new Sample(raw[c], 160, true)).ToList());
    }

    public static string Mime(VideoTrack? video, AudioTrack? audio)
    {
        string kind = video is null ? "audio" : "video";
        string codecs = string.Join(",", new[] { video?.Info.Codec, audio?.Info.Codec }.Where(c => c is not null));
        return $"{kind}/mp4; codecs=\"{codecs}\"";
    }

    /// <summary>
    /// The segment: an init with the tracks the plan asks for, then for each one-second video fragment, the video's moof+mdat
    /// followed by the audio fragments that start within that second (D3: audio fragments written between video fragments).
    /// </summary>
    public static byte[] Write(VideoTrack? video, AudioTrack? audio, SegmentPlan plan)
    {
        var output = new MemoryStream();
        var initTracks = new List<TrackInfo>();
        if (video is not null && plan.WithVideo)
        {
            initTracks.Add(video.Info);
        }

        if (audio is not null && plan.WithAudio && !plan.VideoOnlyInit)
        {
            initTracks.Add(audio.Info);
        }

        output.Write(Fmp4.Init(initTracks));

        uint shared = 1, videoSeq = 1, audioSeq = 1;
        uint Next(bool isVideo)
        {
            return plan.Sequence switch
            {
                SequenceMode.PerTrack => isVideo ? videoSeq++ : audioSeq++,
                _ => shared++,
            };
        }

        List<(double Start, ulong Base, List<Sample> Samples)> audioFragments = audio is null || !plan.WithAudio
            ? []
            : AudioFragments(audio, plan.AudioFragmentSeconds);
        int nextAudio = 0;

        void WriteAudioUntil(double end)
        {
            while (nextAudio < audioFragments.Count && audioFragments[nextAudio].Start < end - 1e-9)
            {
                (double start, ulong baseTime, List<Sample> samples) = audioFragments[nextAudio++];
                if (start >= plan.DropFrom - 1e-9 && start < plan.DropTo - 1e-9)
                {
                    continue;
                }

                byte[] fragment = Fmp4.Fragment(Next(false), AudioTrackId, baseTime, samples);
                if (start >= plan.FreeFrom - 1e-9 && start < plan.FreeTo - 1e-9)
                {
                    fragment = Fmp4.FreeOfSize(fragment.Length);
                }

                output.Write(fragment);
            }
        }

        if (video is not null && plan.WithVideo)
        {
            int perFragment = Fps;
            for (int first = 0, index = 0; first < video.Frames.Count; first += perFragment, index++)
            {
                if (plan.Sequence == SequenceMode.Gaps && index >= 2)
                {
                    shared += 7;
                }

                List<Sample> frames = video.Frames.Skip(first).Take(perFragment).ToList();
                output.Write(Fmp4.Fragment(Next(true), VideoTrackId, (ulong)first * (90000 / Fps), frames));
                WriteAudioUntil((double)(first + frames.Count) / Fps);
            }
        }
        else
        {
            WriteAudioUntil(double.MaxValue);
        }

        return output.ToArray();
    }

    private static List<(double Start, ulong Base, List<Sample> Samples)> AudioFragments(AudioTrack audio, double seconds)
    {
        var fragments = new List<(double, ulong, List<Sample>)>();
        ulong time = 0;
        double timescale = audio.Info.Timescale;
        List<Sample>? current = null;
        double currentStart = 0;
        ulong currentBase = 0;
        foreach (Sample frame in audio.Frames)
        {
            double start = time / timescale;
            int slot = (int)Math.Floor(start / seconds + 1e-9);
            if (current is null || slot != (int)Math.Floor(currentStart / seconds + 1e-9))
            {
                if (current is not null)
                {
                    fragments.Add((currentStart, currentBase, current));
                }

                current = [];
                currentStart = start;
                currentBase = time;
            }

            current.Add(frame);
            time += frame.Duration;
        }

        if (current is not null)
        {
            fragments.Add((currentStart, currentBase, current));
        }

        return fragments;
    }

    private static void Esds(BoxWriter w, byte[] audioSpecificConfig)
    {
        w.BeginFull("esds", 0, 0);
        int decSpecific = 2 + audioSpecificConfig.Length;
        int decoderConfig = 2 + 13 + decSpecific;
        int es = 3 + decoderConfig + 3;
        w.U8(0x03).U8(es).U16(0).U8(0);
        w.U8(0x04).U8(decoderConfig - 2).U8(0x40).U8(0x15).U24(0).U32(0).U32(0);
        w.U8(0x05).U8(audioSpecificConfig.Length).Bytes(audioSpecificConfig);
        w.U8(0x06).U8(1).U8(2);
        w.End();
    }

    private static IEnumerable<Range> Chunks(int length, int size)
    {
        for (int i = 0; i + size <= length; i += size)
        {
            yield return new Range(i, i + size);
        }
    }
}
