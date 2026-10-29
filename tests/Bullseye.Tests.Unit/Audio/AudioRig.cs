using Bullseye.Media.Audio;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Audio;

/// <summary>Synthetic signals, the measurements on them, and ffmpeg on the PATH as an outside decoder.</summary>
internal static class AudioRig
{
    public static string? FfmpegSkipReason { get; } = FindFfmpeg() is null ? "ffmpeg is not on the PATH." : null;

    /// <summary>A sine of <paramref name="amplitude"/> at <paramref name="frequency"/>, starting at <paramref name="phase"/> radians.</summary>
    public static short[] Tone(int sampleRate, double frequency, int samples, double amplitude, double phase = 0)
    {
        short[] pcm = new short[samples];
        for (int i = 0; i < samples; i++)
        {
            pcm[i] = (short)Math.Round(amplitude * Math.Sin((2 * Math.PI * frequency * i / sampleRate) + phase));
        }

        return pcm;
    }

    public static double MeanSquare(ReadOnlySpan<short> pcm)
    {
        double sum = 0;
        foreach (short sample in pcm)
        {
            sum += (double)sample * sample;
        }

        return pcm.IsEmpty ? 0 : sum / pcm.Length;
    }

    /// <summary>The tone's power over everything else in the block, in decibels.</summary>
    public static double SignalToNoise(ReadOnlySpan<short> pcm, int sampleRate, double frequency)
    {
        double tone = Goertzel.Power(pcm, sampleRate, frequency);
        double rest = Math.Max(MeanSquare(pcm) - tone, 1e-9);
        return 10 * Math.Log10(tone / rest);
    }

    public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Audio", "Fixtures", name);

    /// <summary>Decodes <paramref name="input"/> with ffmpeg to mono 16-bit samples, the input described by <paramref name="inputOptions"/>.</summary>
    public static short[] DecodeWithFfmpeg(byte[] input, params string[] inputOptions)
    {
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-audio-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string source = Path.Combine(directory, "in.bin");
            string target = Path.Combine(directory, "out.pcm");
            File.WriteAllBytes(source, input);
            string[] arguments = ["-hide_banner", "-v", "error", "-y", .. inputOptions, "-i", source, "-ac", "1", "-f", "s16le", target];
            (int exitCode, _, string errors) = MediaTools.Run("ffmpeg", arguments);
            Assert.True(exitCode == 0, errors);
            byte[] raw = File.ReadAllBytes(target);
            short[] pcm = new short[raw.Length / 2];
            Buffer.BlockCopy(raw, 0, pcm, 0, pcm.Length * 2);
            return pcm;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string? FindFfmpeg()
    {
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }
}

/// <summary>A fact that decodes with the ffmpeg binary on the PATH, skipped without one.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class FfmpegOnPathFactAttribute : FactAttribute
{
    public FfmpegOnPathFactAttribute()
    {
        Skip = AudioRig.FfmpegSkipReason;
    }
}

/// <summary>A theory that decodes with the ffmpeg binary on the PATH, skipped without one.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class FfmpegOnPathTheoryAttribute : TheoryAttribute
{
    public FfmpegOnPathTheoryAttribute()
    {
        Skip = AudioRig.FfmpegSkipReason;
    }
}
