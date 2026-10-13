using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Component;

/// <summary>
/// The real media core process (Bullseye.Media.Host, built next to these tests), started with a
/// configuration file written for the test and recording into a temporary directory of its own.
/// </summary>
internal sealed class HostProcess : IAsyncDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    /// <summary>How long a wait for segment files may take: a wait is not a check, and a busy runner is slow.</summary>
    private static readonly TimeSpan Patient = TimeSpan.FromSeconds(120);

    private readonly StringBuilder _output = new();
    private readonly string _directory;
    private readonly Process _process;

    private HostProcess(IReadOnlyList<SimulatedStream> streams, int segmentSeconds)
    {
        _directory = Path.Combine(Path.GetTempPath(), "bullseye-component", Guid.NewGuid().ToString("N"));
        Root = Path.Combine(_directory, "recordings");
        Directory.CreateDirectory(_directory);
        string configuration = Path.Combine(_directory, "media.json");
        File.WriteAllText(configuration, JsonSerializer.Serialize(new
        {
            volumeRoot = Root,
            segmentSeconds,
            cameras = SimulatedStream.Cameras(streams).Select(camera => new
            {
                id = camera.Id,
                streams = camera.Streams.Select(stream => new { role = stream.Role == StreamRole.Main ? "main" : "sub", address = stream.Address.OriginalString, silenceSeconds = (int?)stream.SilenceTimeout?.TotalSeconds }),
            }),
        }));

        string assembly = Path.Combine(AppContext.BaseDirectory, "Bullseye.Media.Host.dll");
        Assert.True(File.Exists(assembly), $"{assembly} is missing: the host is built with the tests.");
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = _directory,
        };
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add(configuration);

        _process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start.");
        _process.OutputDataReceived += Collect;
        _process.ErrorDataReceived += Collect;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>The volume root the process records under.</summary>
    public string Root { get; }

    public bool HasExited => _process.HasExited;

    public int ExitCode => _process.ExitCode;

    /// <summary>Everything the process wrote to its output and error streams so far.</summary>
    public string Log
    {
        get
        {
            lock (_output)
            {
                return _output.ToString();
            }
        }
    }

    public static HostProcess Start(IReadOnlyList<SimulatedStream> streams, int segmentSeconds) => new(streams, segmentSeconds);

    /// <summary>Waits until every stream has a segment file, which is one group of pictures after its first keyframe.</summary>
    public async Task UntilRecordingAsync(IReadOnlyList<SimulatedStream> streams)
    {
        var waited = Stopwatch.StartNew();
        while (!streams.All(stream => RecordingRun.SegmentFiles(Root, stream).Count > 0))
        {
            Assert.False(_process.HasExited, $"The host ended by itself.\n{Log}");
            Assert.True(waited.Elapsed < Soon, $"No segment file of every stream after {Soon.TotalSeconds:F0} s.\n{Log}");
            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }

    /// <summary>
    /// Waits until every stream has at least this many segment files, however long the runner takes
    /// over it. The host is another process, so its files are the only thing a test can count; a file
    /// exists from its first group of pictures.
    /// </summary>
    public async Task UntilSegmentsAsync(IReadOnlyList<SimulatedStream> streams, int files)
    {
        var waited = Stopwatch.StartNew();
        while (!streams.All(stream => RecordingRun.SegmentFiles(Root, stream).Count >= files))
        {
            Assert.False(_process.HasExited, $"The host ended by itself.\n{Log}");
            Assert.True(waited.Elapsed < Patient, $"No {files} segment files of every stream after {Patient.TotalSeconds:F0} s.\n{Log}");
            await Task.Delay(TimeSpan.FromMilliseconds(200));
        }
    }

    /// <summary>Ends the process at once. Not a shutdown: it gets no chance to complete anything.</summary>
    public async Task KillAsync()
    {
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync().WaitAsync(Soon);
    }

    /// <summary>Asks the process to stop as a service manager or a container runtime does, with SIGTERM. Not on Windows.</summary>
    public void Terminate()
    {
        using Process kill = Process.Start("kill", ["-TERM", _process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        kill.WaitForExit();
        Assert.Equal(0, kill.ExitCode);
    }

    /// <summary>Waits for the process to end by itself; false when it is still there after the time given.</summary>
    public async Task<bool> ExitsWithinAsync(TimeSpan timeout)
    {
        try
        {
            await _process.WaitForExitAsync().WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            await KillAsync();
        }

        _process.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left for whoever empties the temporary directory.
        }
    }

    private void Collect(object sender, DataReceivedEventArgs line)
    {
        if (line.Data is not null)
        {
            lock (_output)
            {
                _output.AppendLine(line.Data);
            }
        }
    }
}
