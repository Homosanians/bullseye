using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Stills;

/// <summary>
/// Makes a JPEG of a recorded fragment by starting ffmpeg (decision D8). The slice goes in on stdin and the picture comes out on
/// stdout: ffmpeg is given no file path at all, so it never reads the recordings directory. The run is bounded: at most
/// <see cref="MaxRuns"/> at once, up to eight more wait two seconds for a place and the rest are told <see cref="StillEncoding.Busy"/>;
/// a run that takes longer than <see cref="Timeout"/> is killed, by the PID of the process this started and its own children.
/// </summary>
public sealed class FfmpegStillEncoder : IStillEncoder, IDisposable
{
    /// <summary>The most runs at once, on the box.</summary>
    public const int MaxRuns = 2;

    /// <summary>The most requests that wait for a place to run.</summary>
    public const int MaxWaiting = 8;

    /// <summary>How long a request waits for a place to run.</summary>
    public static readonly TimeSpan WaitForPlace = TimeSpan.FromSeconds(2);

    /// <summary>How long a run may take. Unverified: Task 13 sets it from the box.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>The width of a picture unless one is asked for (<see cref="StillWidths"/>); the height keeps the aspect ratio and is even.</summary>
    public const int WidthPx = StillWidths.Default;

    /// <summary>The most bytes of a picture that are read from stdout.</summary>
    public const int MaxPictureBytes = 1024 * 1024;

    /// <summary>The most bytes of stderr that are read (the rest is drained and dropped).</summary>
    public const int MaxErrorBytes = 8 * 1024;

    /// <summary>
    /// The arguments of a run at <see cref="WidthPx"/>, exactly: stdin is the input (so no <c>-nostdin</c>), one frame is made, scaled to
    /// the width, as a JPEG on stdout. No argument names a file.
    /// </summary>
    public static IReadOnlyList<string> Arguments { get; } = ArgumentsFor(WidthPx);

    /// <summary>The arguments of a run at <paramref name="widthPx"/>, one of <see cref="StillWidths"/>: <see cref="Arguments"/> with the width changed.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The width is not one of <see cref="StillWidths"/>.</exception>
    public static IReadOnlyList<string> ArgumentsFor(int widthPx) =>
        StillWidths.IsAllowed(widthPx)
            ?
            [
                "-hide_banner", "-loglevel", "error",
                "-f", "mp4", "-i", "pipe:0",
                "-frames:v", "1",
                "-vf", string.Create(CultureInfo.InvariantCulture, $"scale={widthPx}:-2"),
                "-q:v", "5",
                "-f", "image2", "-c:v", "mjpeg", "pipe:1",
            ]
            : throw new ArgumentOutOfRangeException(nameof(widthPx), widthPx, "A still is 320 or 640 pixels wide.");

    /// <summary>
    /// The arguments of a run at <paramref name="widthPx"/> with the camera's privacy masks laid over the frame: <paramref name="maskAddress"/>
    /// is their picture (<see cref="Bullseye.Control.Domain.Analysis.PrivacyMaskPicture.ToDataAddress"/>), a second input that is no file.
    /// <see cref="ArgumentsFor(int)"/> exactly when it is null.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The width is not one of <see cref="StillWidths"/>.</exception>
    public static IReadOnlyList<string> ArgumentsFor(int widthPx, string? maskAddress)
    {
        if (maskAddress is null)
        {
            return ArgumentsFor(widthPx);
        }

        if (!StillWidths.IsAllowed(widthPx))
        {
            throw new ArgumentOutOfRangeException(nameof(widthPx), widthPx, "A still is 320 or 640 pixels wide.");
        }

        return
        [
            "-hide_banner", "-loglevel", "error",
            "-f", "mp4", "-i", "pipe:0",
            "-f", "png_pipe", "-i", RequireMask(maskAddress),
            "-frames:v", "1",
            "-filter_complex", string.Create(CultureInfo.InvariantCulture, $"[0:v]scale={widthPx}:-2,split[v][r];{MaskOver}"),
            "-q:v", "5",
            "-f", "image2", "-c:v", "mjpeg", "pipe:1",
        ];
    }

    /// <summary>The arguments that lay the privacy masks' picture over a JPEG kept on the box (a best frame, a crop), as a JPEG of the same size.</summary>
    public static IReadOnlyList<string> MaskArgumentsFor(string maskAddress) =>
    [
        "-hide_banner", "-loglevel", "error",
        "-f", "image2pipe", "-c:v", "mjpeg", "-i", "pipe:0",
        "-f", "png_pipe", "-i", RequireMask(maskAddress),
        "-frames:v", "1",
        "-filter_complex", "[0:v]split[v][r];" + MaskOver,
        "-q:v", "3",
        "-f", "image2", "-c:v", "mjpeg", "pipe:1",
    ];

    /// <summary>
    /// The filter that lays input 1, the masks' picture, over <c>[v]</c> at the size of <c>[r]</c>: scaled by area, then every pixel any
    /// part of a mask reached made wholly black, so that no rim is ever blended whatever size the frame comes at. Laid over in RGB, so
    /// the black is black whatever range the frame's YUV is in (a JPEG's full range would show it dark grey).
    /// </summary>
    public const string MaskOver = MaskPicture + "[v][m]overlay=0:0:format=rgb";

    /// <summary>
    /// <see cref="MaskOver"/> for video: laid over in the video's own YUV, which costs no conversion a frame; a recording's limited range
    /// makes the mask's black black.
    /// </summary>
    public const string VideoMaskOver = MaskPicture + "[v][m]overlay=0:0";

    private const string MaskPicture = "[1:v]format=rgba[c];[c][r]scale=rw:rh:flags=area,lut=a='if(gt(val,0),255,0)'[m];";

    /// <summary>A mask's picture is only ever a <c>data:</c> address of a PNG: ffmpeg is still given no file.</summary>
    public static string RequireMask(string maskAddress)
    {
        ArgumentNullException.ThrowIfNull(maskAddress);
        return maskAddress.StartsWith("data:image/png;base64,", StringComparison.Ordinal)
            ? maskAddress
            : throw new ArgumentException("A mask is a data address of a PNG, never a file.", nameof(maskAddress));
    }

    private readonly SemaphoreSlim _places = new(MaxRuns, MaxRuns);
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string? _searchPath;
    private int _waiting;

    /// <param name="time">The clock of the timeout and of the wait for a place.</param>
    /// <param name="logger">Where a failed run is logged, as a count of bytes and never as text.</param>
    /// <param name="searchPath">The directories ffmpeg is looked for in, as a PATH is written; the process's own PATH when null.</param>
    public FfmpegStillEncoder(TimeProvider time, ILogger logger, string? searchPath = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _time = time;
        _logger = logger;
        _searchPath = searchPath;
    }

    /// <summary>How many requests wait for a place to run now.</summary>
    public int Queued
    {
        get
        {
            lock (_gate)
            {
                return _waiting;
            }
        }
    }

    public void Dispose() => _places.Dispose();

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, CancellationToken cancellation) => EncodeAsync(slice, widthPx, null, cancellation);

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, string? maskAddress, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(slice);
        return RunAsync(ArgumentsFor(widthPx, maskAddress), slice, cancellation);
    }

    public async Task<StillEncoding> MaskAsync(byte[] jpeg, string maskAddress, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        IReadOnlyList<string> arguments = MaskArgumentsFor(maskAddress);
        using var input = new MemoryStream(jpeg, writable: false);
        return await RunAsync(arguments, input, cancellation).ConfigureAwait(false);
    }

    private async Task<StillEncoding> RunAsync(IReadOnlyList<string> arguments, Stream slice, CancellationToken cancellation)
    {
        using IDisposable? place = await EnterAsync(cancellation).ConfigureAwait(false);
        if (place is null)
        {
            ControlLog.StillEncoderBusy(_logger, MaxRuns, MaxWaiting);
            return new StillEncoding.Busy();
        }

        string program = Resolve();
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // Nothing is inherited. ffmpeg's own folder, and the system's, are on its PATH (a program that is a script needs them);
        // on Windows the three variables the system needs to start a program are kept too.
        start.Environment.Clear();
        string[] folders = OperatingSystem.IsWindows()
            ? [Path.GetDirectoryName(program) ?? string.Empty, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System)), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0")]
            : [Path.GetDirectoryName(program) ?? string.Empty, "/usr/bin", "/bin"];
        start.Environment["PATH"] = string.Join(Path.PathSeparator, folders.Where(folder => folder.Length > 0));
        if (OperatingSystem.IsWindows())
        {
            foreach (string name in new[] { "SystemRoot", "ComSpec", "PATHEXT" })
            {
                if (Environment.GetEnvironmentVariable(name) is { } value)
                {
                    start.Environment[name] = value;
                }
            }
        }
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
            ControlLog.StillEncoderNotStarted(_logger, error.GetType().Name);
            return new StillEncoding.Failed("ffmpeg could not be started");
        }

        using var timeout = new CancellationTokenSource(Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        Task<byte[]> picture = ReadAsync(process.StandardOutput.BaseStream, MaxPictureBytes);
        Task<byte[]> errors = ReadAsync(process.StandardError.BaseStream, MaxErrorBytes);
        Task feeding = FeedAsync(process.StandardInput.BaseStream, slice, linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The timeout, or the caller gave up: either way this process, and what it started, is stopped by the PID this started.
            Kill(process);
            await Task.WhenAll(Quietly(picture), Quietly(errors), Quietly(feeding)).ConfigureAwait(false);
            if (cancellation.IsCancellationRequested)
            {
                throw;
            }

            ControlLog.StillEncoderTimedOut(_logger, (int)Timeout.TotalSeconds);
            return new StillEncoding.Failed("ffmpeg took too long");
        }

        byte[] frame = await picture.ConfigureAwait(false);
        byte[] errorText = await errors.ConfigureAwait(false);
        await Quietly(feeding).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            ControlLog.StillEncoderFailed(_logger, process.ExitCode, errorText.Length);
            return new StillEncoding.Failed("ffmpeg exited with an error");
        }

        // A JPEG starts with FF D8; anything else (or nothing, or more than a picture may be) is no frame.
        if (frame.Length < 4 || frame.Length > MaxPictureBytes || frame[0] != 0xFF || frame[1] != 0xD8)
        {
            ControlLog.StillEncoderNoFrame(_logger, frame.Length, errorText.Length);
            return new StillEncoding.Failed("ffmpeg made no picture");
        }

        return new StillEncoding.Jpeg(frame);
    }

    /// <summary>A place to run in, to be disposed when the run is done; null when eight wait already or two seconds passed.</summary>
    private async Task<IDisposable?> EnterAsync(CancellationToken cancellation)
    {
        if (!_places.Wait(0, CancellationToken.None))
        {
            lock (_gate)
            {
                if (_waiting >= MaxWaiting)
                {
                    return null;
                }

                _waiting++;
            }

            try
            {
                using var timeout = new CancellationTokenSource(WaitForPlace, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
                await _places.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return null;
            }
            finally
            {
                lock (_gate)
                {
                    _waiting--;
                }
            }
        }

        return new Place(_places);
    }

    /// <summary>Writes the slice to stdin and closes it. A pipe that ffmpeg closed early (it has what it needs) is not a failure.</summary>
    private static async Task FeedAsync(Stream stdin, Stream slice, CancellationToken cancellation)
    {
        try
        {
            await slice.CopyToAsync(stdin, cancellation).ConfigureAwait(false);
            await stdin.FlushAsync(cancellation).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        finally
        {
            try
            {
                await stdin.DisposeAsync().ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Reads to the end, keeps at most one byte more than <paramref name="limit"/> (so that too much is seen) and drops the rest, so that the process never blocks on a full pipe.</summary>
    private static async Task<byte[]> ReadAsync(Stream stream, int limit)
    {
        using var kept = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            int room = limit + 1 - (int)kept.Length;
            if (room > 0)
            {
                kept.Write(buffer, 0, Math.Min(read, room));
            }
        }

        return kept.ToArray();
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            // It ended on its own just before.
        }
    }

    /// <summary>The ffmpeg to run: the first in the search path, or the bare name for the system to find.</summary>
    private string Resolve()
    {
        string path = _searchPath ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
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

    private sealed class Place(SemaphoreSlim places) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                places.Release();
            }
        }
    }
}
