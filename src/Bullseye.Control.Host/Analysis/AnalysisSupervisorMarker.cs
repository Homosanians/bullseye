using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Whether the AI host is wanted: true while any camera has <c>detection.enabled</c> (1d Q3). On this box it writes
/// &lt;data&gt;/ai/run while that is so and deletes it otherwise, and the supervisor runs the AI host only while the file is there. For an
/// AI host on another machine there is no file (null path): only the answer, which the client asks before it dials. May be used from
/// several threads at once.
/// </summary>
public sealed class AnalysisSupervisorMarker
{
    private readonly string? _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private TaskCompletionSource _wanted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool? _last;

    /// <param name="path">The supervisor's marker file; null for an AI host on another machine, which no supervisor here starts.</param>
    /// <param name="logger">Where a change and a failure to write the file are logged.</param>
    public AnalysisSupervisorMarker(string? path, ILogger logger)
    {
        _path = path;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>True while a camera uses the detector, as the last <see cref="Update"/> said; false before the first.</summary>
    public bool IsWanted
    {
        get
        {
            lock (_gate)
            {
                return _last == true;
            }
        }
    }

    /// <summary>Writes &lt;data&gt;/ai/run while any camera has detection.enabled; deletes it otherwise.</summary>
    /// <remarks>The file is made to match on every call, so one removed by hand comes back with the next change.</remarks>
    public void Update(bool anyCameraEnabled)
    {
        TaskCompletionSource? release = null;
        lock (_gate)
        {
            if (_last != anyCameraEnabled)
            {
                ControlLog.AiHostWanted(_logger, anyCameraEnabled);
                if (anyCameraEnabled)
                {
                    release = _wanted;
                }
                else if (_wanted.Task.IsCompleted)
                {
                    _wanted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                _last = anyCameraEnabled;
            }

            Follow(anyCameraEnabled);
        }

        release?.TrySetResult();
    }

    /// <summary>Completes when a camera uses the detector (at once when one does now).</summary>
    public Task WhenWantedAsync(CancellationToken cancellation)
    {
        lock (_gate)
        {
            return _wanted.Task.WaitAsync(cancellation);
        }
    }

    private void Follow(bool wanted)
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            if (wanted && !File.Exists(_path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                File.WriteAllBytes(_path, []);
            }
            else if (!wanted && File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.AiMarkerFailed(_logger, _path, error.GetType().Name);
        }
    }
}
