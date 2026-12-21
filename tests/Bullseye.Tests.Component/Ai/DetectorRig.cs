using System.Diagnostics;
using System.Security.Cryptography;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Inference;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// What the detector's component tests need from the machine, none of it in git: the model files
/// (<c>BULLSEYE_TEST_MODELS</c>), the owner's clips (<c>BULLSEYE_DETECT_CLIPS</c>, default <c>.superpowers/fixtures/detect/</c>),
/// the <c>ffmpeg</c> binary (<c>BULLSEYE_FFMPEG</c>, else the PATH) and, for the two-runtime check, the OpenVINO plugin library
/// (<c>BULLSEYE_OPENVINO_EP_LIBRARY</c>).
/// </summary>
internal static class DetectorRig
{
    public static string? ModelsDirectory => Environment.GetEnvironmentVariable("BULLSEYE_TEST_MODELS") is { Length: > 0 } path && Directory.Exists(path) ? path : null;

    public static string? OpenVinoLibrary => Environment.GetEnvironmentVariable("BULLSEYE_OPENVINO_EP_LIBRARY") is { Length: > 0 } path && File.Exists(path) ? path : null;

    public static string RepositoryRoot { get; } = FindRoot();

    public static string ClipsDirectory => Environment.GetEnvironmentVariable("BULLSEYE_DETECT_CLIPS") is { Length: > 0 } path
        ? path
        : Path.Combine(RepositoryRoot, ".superpowers", "fixtures", "detect");

    public static string? Ffmpeg { get; } = FindFfmpeg();

    /// <summary>The shipped entries, read from the built-in registry beside the tests (their files are not there, so they are listed as refused).</summary>
    public static IReadOnlyList<ModelEntry> ShippedEntries { get; } =
        ModelRegistry.Load(Path.Combine(AppContext.BaseDirectory, "models"), null, [new OnnxDetectorFamily(new DetectorOptions(), NullLogger.Instance)], NullLogger.Instance).Known;

    public static TheoryData<string> ShippedModels => [.. ShippedEntries.Select(e => e.Name)];

    public static ModelEntry Entry(string name) => ShippedEntries.Single(e => e.Name == name);

    /// <summary>Loads a shipped entry from <see cref="ModelsDirectory"/> on the given devices, after checking the file is the pinned one.</summary>
    public static IDetector Load(string name, IReadOnlyList<string> devices, ILogger? logger = null, string? openVino = null) =>
        Load(name, new OnnxDetectorFamily(new DetectorOptions { DeviceOrder = devices, OpenVinoLibrary = openVino }, logger ?? NullLogger.Instance));

    /// <summary>Loads a shipped entry from <see cref="ModelsDirectory"/> through <paramref name="family"/>, after checking the file is the pinned one.</summary>
    public static IDetector Load(string name, OnnxDetectorFamily family)
    {
        ModelEntry entry = Entry(name);
        string directory = ModelsDirectory ?? throw new InvalidOperationException("BULLSEYE_TEST_MODELS is not set.");
        string file = Path.Combine(directory, entry.File!);
        using (FileStream stream = File.OpenRead(file))
        {
            Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(stream)));
        }

        return family.Create(entry, directory, CancellationToken.None);
    }

    /// <summary>
    /// A clip's frames at <paramref name="fps"/>, 640 px wide, as BGR24, decoded by the <c>ffmpeg</c> binary (test only: the
    /// AI host itself decodes with <c>FfmpegDecoder</c>). Frame <c>i</c> is at <c>i / fps</c> seconds after <paramref name="from"/> (the
    /// Unix epoch when null). With <paramref name="picture"/>
    /// (the camera's main stream size), the height follows its shape, not the clip's pixels, as a squeezed sub stream is analysed.
    /// </summary>
    public static IEnumerable<DecodedFrame> Frames(string clip, int fps, (int Width, int Height)? picture = null, DateTimeOffset? from = null)
    {
        (int width, int height) = picture is { Width: > 0, Height: > 0 } shape ? (640, Even(640.0 * shape.Height / shape.Width)) : AnalysisSize(clip);
        var start = new ProcessStartInfo(Ffmpeg ?? "ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in (string[])["-v", "error", "-nostdin", "-i", clip, "-vf", $"fps={fps},scale={width}:{height}:flags=bilinear", "-pix_fmt", "bgr24", "-f", "rawvideo", "-"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        _ = process.StandardError.ReadToEndAsync();
        Stream output = process.StandardOutput.BaseStream;
        int size = width * height * 3;
        bool finished = false;
        try
        {
            for (int index = 0; ; index++)
            {
                byte[] bgr = new byte[size];
                int read = 0;
                while (read < size)
                {
                    int got = output.Read(bgr, read, size - read);
                    if (got == 0)
                    {
                        break;
                    }

                    read += got;
                }

                if (read < size)
                {
                    break;
                }

                yield return new DecodedFrame((from ?? DateTimeOffset.UnixEpoch).AddMilliseconds(index * 1000.0 / fps), width, height, bgr, new GreyPlane(0, 0, ReadOnlyMemory<byte>.Empty));
            }

            process.WaitForExit();
            finished = true;
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            // A caller that stops early: the ffmpeg this started is stopped by its own handle.
            if (!finished && !process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
            }
        }
    }

    /// <summary>A clip's analysis size: 640 px wide, the height by the aspect, rounded to even, as a sub stream would be.</summary>
    private static (int Width, int Height) AnalysisSize(string clip)
    {
        string ffprobe = Ffmpeg is null ? "ffprobe" : Path.Combine(Path.GetDirectoryName(Ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        var start = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in (string[])["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=p=0", clip])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string[] parts = process.StandardOutput.ReadToEnd().Trim().Split(',');
        process.WaitForExit();
        int width = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        int height = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        return (640, Even(640.0 * height / width));
    }

    private static int Even(double height) => (int)Math.Round(height / 2) * 2;

    private static string? FindFfmpeg()
    {
        if (Environment.GetEnvironmentVariable("BULLSEYE_FFMPEG") is { Length: > 0 } named && File.Exists(named))
        {
            return named;
        }

        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(folder, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Bullseye.slnx was not found above the test directory.");
    }
}

/// <summary>A theory over the shipped models, skipped when the model files are not on this machine (<c>BULLSEYE_TEST_MODELS</c>).</summary>
internal sealed class ModelsTheoryAttribute : TheoryAttribute
{
    public ModelsTheoryAttribute(bool needsOpenVino = false, bool needsClips = false)
    {
        if (DetectorRig.ModelsDirectory is null)
        {
            Skip = "The model files are not in git: set BULLSEYE_TEST_MODELS to a folder holding the shipped entries' files (models.json).";
        }
        else if (needsOpenVino && DetectorRig.OpenVinoLibrary is null)
        {
            Skip = "The default build has no OpenVINO: set BULLSEYE_OPENVINO_EP_LIBRARY to the plugin library to compare the two runtimes.";
        }
        else if (needsClips && !Directory.Exists(DetectorRig.ClipsDirectory))
        {
            Skip = $"The owner's clips are not in git, since they show people who have not agreed to publication: put them in {DetectorRig.ClipsDirectory} or set BULLSEYE_DETECT_CLIPS.";
        }
        else if (needsClips && DetectorRig.Ffmpeg is null)
        {
            Skip = "The golden test decodes the clips with the ffmpeg binary: put it on the PATH or set BULLSEYE_FFMPEG.";
        }
    }
}

/// <summary>A test of one shipped model, skipped as <see cref="ModelsTheoryAttribute"/> is.</summary>
internal sealed class ModelsFactAttribute : FactAttribute
{
    public ModelsFactAttribute(bool needsClips = false) => Skip = new ModelsTheoryAttribute(needsClips: needsClips).Skip;
}

/// <summary>Log lines kept for a test to read.</summary>
internal sealed class ListLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        lock (Lines)
        {
            Lines.Add((logLevel, formatter(state, exception)));
        }
    }
}
