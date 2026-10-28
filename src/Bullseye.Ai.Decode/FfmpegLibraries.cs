using FFmpeg.AutoGen;

namespace Bullseye.Ai.Decode;

/// <summary>Whether FFmpeg's libraries could be loaded, and why not.</summary>
/// <param name="Directory">Where they were looked for.</param>
/// <param name="Version">libavcodec's version (major.minor.micro) when it loaded.</param>
/// <param name="Problem">Why decoding is unavailable; null when it is available.</param>
public sealed record FfmpegAvailability(string Directory, string? Version, string? Problem)
{
    public bool Available => Problem is null;
}

/// <summary>
/// Finds FFmpeg's shared libraries for the AI host: <c>BULLSEYE_FFMPEG_LIB</c>, default <c>/app/ffmpeg/lib</c>, where the image puts
/// BtbN's <c>lgpl-shared</c> build. libavcodec's major version must be the one FFmpeg.AutoGen 9 binds. A missing or mismatched
/// library makes decoding unavailable, with the reason, rather than crashing the process: the AI host reports
/// "decoder unavailable" and keeps answering the control host.
/// </summary>
public static class FfmpegLibraries
{
    public const string Variable = "BULLSEYE_FFMPEG_LIB";

    public const string DefaultDirectory = "/app/ffmpeg/lib";

    private static readonly object Gate = new();
    private static FfmpegAvailability? _loaded;

    /// <summary>The libavcodec major version FFmpeg.AutoGen 9 binds.</summary>
    public static int ExpectedAvcodecMajor => ffmpeg.LIBAVCODEC_VERSION_MAJOR;

    /// <summary>
    /// Loads the libraries once per process. Later calls return the first answer and do not read <paramref name="environment"/>
    /// again, since the libraries cannot be loaded again from somewhere else.
    /// </summary>
    /// <param name="environment">Where the variable is read on the first call: the process environment when null.</param>
    public static FfmpegAvailability Load(Func<string, string?>? environment = null)
    {
        lock (Gate)
        {
            if (_loaded is not null)
            {
                return _loaded;
            }

            string directory = (environment ?? Environment.GetEnvironmentVariable)(Variable) is { Length: > 0 } named ? named : DefaultDirectory;
            _loaded = Try(directory);
            return _loaded;
        }
    }

    private static FfmpegAvailability Try(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return new FfmpegAvailability(directory, null, $"There is no FFmpeg library directory {directory} (set {Variable}).");
        }

        try
        {
            ffmpeg.RootPath = directory;
            int version = (int)ffmpeg.avcodec_version();
            int major = version >> 16;
            string text = $"{major}.{(version >> 8) & 0xFF}.{version & 0xFF}";
            if (major != ExpectedAvcodecMajor)
            {
                return new FfmpegAvailability(directory, text, $"libavcodec {text} in {directory} is not the major version {ExpectedAvcodecMajor} that FFmpeg.AutoGen 9 binds.");
            }

            // The other two libraries the decoder uses; a failure here is the same as a missing libavcodec.
            _ = ffmpeg.avutil_version();
            _ = ffmpeg.swscale_version();

            // libav's own log goes to stderr, and a damaged unit logs a line per packet ("error while decoding MB ..."). No line
            // may be written per packet: it is silenced, and the decoder counts the units that fail (IDecoder.Failures, the
            // bullseye.ai.decode.failures counter) instead.
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
            return new FfmpegAvailability(directory, text, null);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException or TypeInitializationException)
        {
            return new FfmpegAvailability(directory, null, $"FFmpeg's libraries in {directory} could not be loaded: {error.Message}");
        }
    }
}
