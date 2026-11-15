using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Stills;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// Encodes a clip again with the camera's privacy masks burned in (blacked out in exports): the one-file download, a case's
/// archive and a share link's archive. A clip of a camera without a mask is joined by copy as before and never comes here.
/// </summary>
public interface IClipMasker
{
    /// <summary>
    /// Reads the regular MP4 at <paramref name="clipPath"/> (a file of the box's own, made by <see cref="ClipMp4Writer"/> for this one
    /// export), lays <paramref name="maskAddress"/> over every frame and writes the result to <paramref name="output"/> as it is made.
    /// </summary>
    /// <exception cref="IOException">The encoder could not be started, or failed: nothing of the clip may go out unmasked instead.</exception>
    Task EncodeAsync(string clipPath, string maskAddress, Stream output, CancellationToken cancellation);
}

/// <summary>
/// <see cref="IClipMasker"/> by ffmpeg: decoded, the masks laid over (<see cref="FfmpegStillEncoder.MaskOver"/>), encoded as H.264 by
/// <see cref="Encoder"/> (the box's ffmpeg is the LGPL build, which has OpenH264 and no x264), and written as a fragmented MP4 to stdout,
/// so that the download streams while it is made. Only the video track is kept, as in a copied clip. One run at a time on the box is
/// <see cref="ClipMasking"/>'s to keep, from before the copy. A run uses <see cref="Threads"/> threads and is stopped after
/// <see cref="TimeLimit"/> of its clip's length, killed by its own PID whatever ends it. The cost is a full decode and encode: see the
/// pull request's measurements.
/// </summary>
public sealed class FfmpegClipMasker(ILogger logger, string? searchPath = null) : IClipMasker
{
    /// <summary>The H.264 encoder of the box's ffmpeg.</summary>
    public const string Encoder = "libopenh264";

    /// <summary>The threads a run may use: the box records and serves meanwhile.</summary>
    public const int Threads = 2;

    /// <summary>The longest a run may take: four times its clip's length, and at least five minutes.</summary>
    public static TimeSpan TimeLimit(TimeSpan span) => TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(5).Ticks, span.Ticks * 4));

    /// <summary>The arguments of a run; the clip is the only file named, a file this export made.</summary>
    public static IReadOnlyList<string> ArgumentsFor(string clipPath, string maskAddress, long bitsPerSecond) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-threads", Threads.ToString(CultureInfo.InvariantCulture),
        "-i", clipPath,
        "-f", "png_pipe", "-i", FfmpegStillEncoder.RequireMask(maskAddress),
        "-filter_complex", "[0:v]split[v][r];" + FfmpegStillEncoder.VideoMaskOver,
        "-an",
        "-filter_threads", Threads.ToString(CultureInfo.InvariantCulture),
        "-c:v", Encoder, "-threads", Threads.ToString(CultureInfo.InvariantCulture), "-b:v", bitsPerSecond.ToString(CultureInfo.InvariantCulture),
        "-movflags", "frag_keyframe+empty_moov+default_base_moof",
        "-f", "mp4", "pipe:1",
    ];

    /// <summary>The bit rate to encode at: the copied clip's own, from 1 to 16 Mbit/s.</summary>
    public static long BitRateOf(long bytes, TimeSpan span) =>
        Math.Clamp((long)(bytes * 8 / Math.Max(1, span.TotalSeconds)), 1_000_000, 16_000_000);

    public async Task EncodeAsync(string clipPath, string maskAddress, Stream output, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(clipPath);
        ArgumentNullException.ThrowIfNull(output);
        TimeSpan span = Duration(clipPath);
        IReadOnlyList<string> arguments = ArgumentsFor(clipPath, maskAddress, BitRateOf(new FileInfo(clipPath).Length, span));
        var start = new ProcessStartInfo(Resolve())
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
        try
        {
            process.Start();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            throw new IOException("The encoder could not be started.", error);
        }

        using var limit = new CancellationTokenSource(TimeLimit(span));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.StandardOutput.BaseStream.CopyToAsync(output, linked.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellation.IsCancellationRequested)
            {
                throw new IOException("The encoder took too long.");
            }

            string text = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                ControlLog.ClipMaskFailed(logger, process.ExitCode, text.Length);
                throw new IOException("The encoder failed.");
            }
        }
        finally
        {
            // Whatever ended it (a failure, the caller gone, the time limit), the process and what it started stop.
            if (!HasExited(process))
            {
                Kill(process);
            }
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>The clip's length from its <c>mvhd</c>, for the bit rate; a minute when it cannot be read.</summary>
    private static TimeSpan Duration(string clipPath)
    {
        try
        {
            // The moov is last (ClipMp4Writer), and its mvhd first in it: the file's end holds it.
            using var file = new FileStream(clipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int tail = (int)Math.Min(file.Length, 16 * 1024 * 1024);
            file.Seek(-tail, SeekOrigin.End);
            byte[] bytes = new byte[tail];
            file.ReadExactly(bytes);
            int at = bytes.AsSpan().LastIndexOf("mvhd"u8);
            if (at >= 4 && at + 24 <= bytes.Length && bytes[at + 4] == 0)
            {
                uint scale = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at + 16));
                uint duration = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at + 20));
                if (scale > 0)
                {
                    return TimeSpan.FromSeconds((double)duration / scale);
                }
            }
        }
        catch (IOException)
        {
        }

        return TimeSpan.FromMinutes(1);
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
        }
    }

    private string Resolve()
    {
        string path = searchPath ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] names = OperatingSystem.IsWindows() ? ["ffmpeg.exe", "ffmpeg.cmd"] : ["ffmpeg"];
        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in names)
            {
                string candidate = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return "ffmpeg";
    }
}

