using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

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

/// <summary>What happened when the camera was asked for a keyframe during a capture.</summary>
public enum KeyframeRequestOutcome
{
    Honored,
    NotSeen,
    CannotTell,
    Refused,
}

/// <summary>Reads what ffprobe prints. Pure text handling, so it is tested without ffprobe.</summary>
public static class FfprobeOutput
{
    /// <summary>Reads the JSON of <c>ffprobe -show_streams -of json</c>.</summary>
    public static StreamFacts ParseStreams(string json, int? gopFrames)
    {
        string? videoCodec = null, videoProfile = null, audioCodec = null;
        int? width = null, height = null, sampleRate = null;
        double? frameRate = null;
        bool? hasBFrames = null;

        using JsonDocument document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        if (document.RootElement.TryGetProperty("streams", out JsonElement streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stream in streams.EnumerateArray())
            {
                string? type = Text(stream, "codec_type");
                if (type == "video" && videoCodec is null)
                {
                    videoCodec = Text(stream, "codec_name");
                    videoProfile = Text(stream, "profile");
                    width = Number(stream, "width");
                    height = Number(stream, "height");
                    frameRate = Rate(Text(stream, "avg_frame_rate")) ?? Rate(Text(stream, "r_frame_rate"));
                    hasBFrames = Number(stream, "has_b_frames") is { } count ? count > 0 : null;
                }
                else if (type == "audio" && audioCodec is null)
                {
                    audioCodec = Text(stream, "codec_name");
                    sampleRate = Number(stream, "sample_rate");
                }
            }
        }

        return new StreamFacts(videoCodec, videoProfile, width, height, frameRate, hasBFrames, gopFrames, audioCodec, sampleRate);
    }

    /// <summary>
    /// Works out the GOP length in frames from <c>ffprobe -show_entries packet=flags -of csv=p=0</c>:
    /// the median number of packets from one keyframe to the next. Packets are counted
    /// instead of timestamps, because timestamps over RTSP are adjusted mid-stream.
    /// Returns null when fewer than two keyframes were seen.
    /// </summary>
    public static int? GopFrames(string packetFlagsCsv)
    {
        List<int> intervals = KeyframeIntervals(packetFlagsCsv);
        if (intervals.Count == 0)
        {
            return null;
        }

        intervals.Sort();
        return intervals[intervals.Count / 2];
    }

    /// <summary>
    /// Whether a keyframe asked for in the middle of a capture showed up. It shows as a
    /// GOP clearly shorter than the stream's usual one. When the usual GOP is already
    /// short, an extra keyframe cannot be told apart from an ordinary one.
    /// </summary>
    public static KeyframeRequestOutcome KeyframeRequestOutcome(string packetFlagsCsv, int? usualGopFrames)
    {
        if (usualGopFrames is not { } usual || usual < 20)
        {
            return CameraProbe.KeyframeRequestOutcome.CannotTell;
        }

        return KeyframeIntervals(packetFlagsCsv).Any(interval => interval < usual * 0.8)
            ? CameraProbe.KeyframeRequestOutcome.Honored
            : CameraProbe.KeyframeRequestOutcome.NotSeen;
    }

    /// <summary>Packet counts from each keyframe to the next, in the order seen.</summary>
    private static List<int> KeyframeIntervals(string packetFlagsCsv)
    {
        ArgumentNullException.ThrowIfNull(packetFlagsCsv);
        var intervals = new List<int>();
        int? sinceKey = null;
        foreach (string line in packetFlagsCsv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Contains('K', StringComparison.Ordinal))
            {
                // Two keyframes in a row are parameter sets plus the picture, not a one-frame GOP.
                if (sinceKey is > 1)
                {
                    intervals.Add(sinceKey.Value);
                }

                sinceKey = 1;
            }
            else if (sinceKey is not null)
            {
                sinceKey++;
            }
        }

        return intervals;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out int number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => null,
        };
    }

    private static double? Rate(string? fraction)
    {
        if (string.IsNullOrEmpty(fraction))
        {
            return null;
        }

        string[] parts = fraction.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double numerator))
        {
            return null;
        }

        double denominator = 1;
        if (parts.Length == 2 && !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out denominator))
        {
            return null;
        }

        return denominator > 0 && numerator > 0 ? numerator / denominator : null;
    }
}

/// <summary>
/// Opens a stream with ffprobe and reports what it carries. This is a stand-in until the
/// project has its own RTSP ingest; the wizard's "test" step will use that instead.
/// </summary>
public static class StreamProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static async Task<StreamFacts> ProbeAsync(Uri address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        string url = address.AbsoluteUri;

        string streams = await RunAsync(
            ["-v", "error", "-rtsp_transport", "tcp", "-timeout", "8000000", "-show_streams", "-of", "json", url],
            cancellationToken).ConfigureAwait(false);
        string packets = await RunAsync(
            ["-v", "error", "-rtsp_transport", "tcp", "-timeout", "8000000", "-select_streams", "v:0", "-read_intervals", "%+15", "-show_entries", "packet=flags", "-of", "csv=p=0", url],
            cancellationToken).ConfigureAwait(false);

        return FfprobeOutput.ParseStreams(streams, FfprobeOutput.GopFrames(packets));
    }

    /// <summary>Records which video packets are keyframes for the given number of seconds.</summary>
    public static Task<string> CapturePacketFlagsAsync(Uri address, int seconds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        string interval = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"%+{seconds}");
        return RunAsync(
            ["-v", "error", "-rtsp_transport", "tcp", "-timeout", "8000000", "-select_streams", "v:0", "-read_intervals", interval, "-show_entries", "packet=flags", "-of", "csv=p=0", address.AbsoluteUri],
            cancellationToken);
    }

    private static async Task<string> RunAsync(string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("ffprobe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        process.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return await output.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }
}
