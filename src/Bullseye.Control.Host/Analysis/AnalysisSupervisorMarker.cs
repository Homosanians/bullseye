using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Whether the AI host is wanted: true while any module has work for it (1f D18): a camera with <c>detection.enabled</c> (1d Q3,
/// a project decision), or a camera with a module such as plates on, whose tier-2 jobs run with detection off everywhere. On this box it writes
/// &lt;data&gt;/ai/run while that is so and deletes it otherwise, and the supervisor runs the AI host only while the file is there. For an
/// AI host on another machine there is no file (null path): only the answer, which the client asks before it dials. May be used from
/// several threads at once.
/// </summary>
public sealed class AnalysisSupervisorMarker : IDisposable
{
    private readonly string? _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private TaskCompletionSource _wanted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource _scope = Ended();
    private bool? _last;
    private bool _configured;
    private bool _tier2;
    private bool _replay;

    /// <param name="path">The supervisor's marker file; null for an AI host on another machine, which no supervisor here starts.</param>
    /// <param name="logger">Where a change and a failure to write the file are logged.</param>
    public AnalysisSupervisorMarker(string? path, ILogger logger)
    {
        _path = path;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>True while a module has work for the AI host, as the last <see cref="Update"/> said; false before the first.</summary>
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

    /// <summary>Writes &lt;data&gt;/ai/run while any module has work for the AI host; deletes it otherwise.</summary>
    /// <remarks>The file is made to match on every call, so one removed by hand comes back with the next change.</remarks>
    public void Update(bool wanted)
    {
        lock (_gate)
        {
            _configured = wanted;
        }

        Apply();
    }

    /// <summary>
    /// D18 (1f): the AI host is wanted while the tier-2 queue holds work too, and for a few minutes after (the dispatcher keeps that).
    /// Wanted is the configuration's word (<see cref="Update"/>) or this one.
    /// </summary>
    public void UpdateTier2(bool work)
    {
        lock (_gate)
        {
            _tier2 = work;
        }

        Apply();
    }

    /// <summary>
    /// Analysis replay (D14): the AI host is wanted while a replay runs, even on a box with detection off on every camera. The
    /// configuration pusher pushes the box's configuration meanwhile (<see cref="ReplayChanged"/>), so the AI host has a model in force.
    /// </summary>
    public void UpdateReplay(bool running)
    {
        lock (_gate)
        {
            _replay = running;
        }

        Apply();
        ReplayChanged?.Invoke();
    }

    /// <summary>True while an analysis replay holds the AI host (<see cref="UpdateReplay"/>).</summary>
    public bool IsReplaying
    {
        get
        {
            lock (_gate)
            {
                return _replay;
            }
        }
    }

    /// <summary>Raised after every <see cref="UpdateReplay"/>: the configuration pusher pushes, or lets go, on it.</summary>
    public event Action? ReplayChanged;

    private void Apply()
    {
        TaskCompletionSource? release = null;
        CancellationTokenSource? end = null;
        lock (_gate)
        {
            bool wanted = _configured || _tier2 || _replay;
            if (_last != wanted)
            {
                ControlLog.AiHostWanted(_logger, wanted);
                if (wanted)
                {
                    release = _wanted;
                    _scope = new CancellationTokenSource();
                }
                else
                {
                    if (_wanted.Task.IsCompleted)
                    {
                        _wanted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    }

                    end = _scope;
                }

                _last = wanted;
            }

            Follow(wanted);
        }

        release?.TrySetResult();

        // Outside the lock: a link held open on the token closes now. The source is not disposed, so a token already handed out stays usable.
        if (end is not null)
        {
            end.Cancel();
            Released?.Invoke();
        }
    }

    /// <summary>Raised when the AI host stops being wanted (the last module's work went), after <see cref="WantedToken"/> is cancelled.</summary>
    public event Action? Released;

    /// <summary>
    /// A token for as long as the AI host stays wanted: cancelled when no module has work any more (already cancelled while none has).
    /// A link held open, the watch of results, is closed on it, so nothing stays connected without work.
    /// </summary>
    public CancellationToken WantedToken
    {
        get
        {
            lock (_gate)
            {
                return _scope.Token;
            }
        }
    }

    /// <summary>Ends the current scope's source; the file is left as it is, for the supervisor.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _scope.Dispose();
        }
    }

    private static CancellationTokenSource Ended()
    {
        var ended = new CancellationTokenSource();
        ended.Cancel();
        return ended;
    }

    /// <summary>Completes when a module has work for the AI host (at once when one has now).</summary>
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
