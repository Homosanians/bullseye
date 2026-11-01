using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// An AI host in memory: it keeps every configuration pushed to it, answers the status a test sets (null: not running), and raises
/// <see cref="IAiHost.Connected"/> when a test says it came back.
/// </summary>
internal sealed class FakeAiHost : IAiHost
{
    private readonly Lock _gate = new();
    private readonly List<AnalysisConfiguration> _applied = [];
    private readonly Channel<AnalysisResult> _results = Channel.CreateUnbounded<AnalysisResult>();
    private TaskCompletionSource<AnalysisConfiguration> _next = NewNext();

    public event Action? Connected;

    /// <summary>What <see cref="StatusAsync"/> answers; null, the default, is an AI host that is not running.</summary>
    public AiStatusReply? Status { get; set; }

    /// <summary>What <see cref="ApplyAsync"/> answers besides the version; null for a plain acceptance.</summary>
    public Func<AnalysisConfiguration, ApplyAnalysisReply>? Reply { get; set; }

    public IReadOnlyList<AnalysisConfiguration> Applied
    {
        get
        {
            lock (_gate)
            {
                return [.. _applied];
            }
        }
    }

    public AnalysisConfiguration? Last
    {
        get
        {
            lock (_gate)
            {
                return _applied.Count > 0 ? _applied[^1] : null;
            }
        }
    }

    /// <summary>The next configuration pushed from now on that <paramref name="match"/> takes; bounded so a test cannot hang.</summary>
    public async Task<AnalysisConfiguration> NextAsync(Func<AnalysisConfiguration, bool> match)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            Task<AnalysisConfiguration> next;
            lock (_gate)
            {
                if (_applied.Count > 0 && match(_applied[^1]))
                {
                    return _applied[^1];
                }

                next = _next.Task;
            }

            await next.WaitAsync(timeout.Token);
        }
    }

    /// <summary>Says the AI host is reachable again, as the client does when a watch opens.</summary>
    public void RaiseConnected() => Connected?.Invoke();

    /// <summary>How many of the next applies fail as an AI host that does not answer.</summary>
    public int FailuresLeft { get; set; }

    /// <summary>Every apply asked for, failed ones too.</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>How many of the next watches fault at once, as a broken link would.</summary>
    public int WatchFailuresLeft { get; set; }

    /// <summary>Every watch opened.</summary>
    public int Watches => Volatile.Read(ref _watches);

    private int _attempts;
    private int _watches;

    /// <summary>The time limit each apply was asked with, in order; null for the default one.</summary>
    public IReadOnlyList<TimeSpan?> Limits
    {
        get
        {
            lock (_gate)
            {
                return [.. _limits];
            }
        }
    }

    /// <summary>When set, the next apply throws what it makes, as an AI host that breaks in an unexpected way.</summary>
    public Func<Exception>? BreakNext { get; set; }

    private readonly List<TimeSpan?> _limits = [];

    public Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, CancellationToken cancellation) => Apply(configuration, null);

    public Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, TimeSpan limit, CancellationToken cancellation) => Apply(configuration, limit);

    private Task<ApplyAnalysisReply> Apply(AnalysisConfiguration configuration, TimeSpan? limit)
    {
        Interlocked.Increment(ref _attempts);
        lock (_gate)
        {
            _limits.Add(limit);
            if (BreakNext is { } make)
            {
                BreakNext = null;
                return Task.FromException<ApplyAnalysisReply>(make());
            }

            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                return Task.FromException<ApplyAnalysisReply>(new AiHostUnavailableException("The fake AI host does not answer."));
            }
        }

        TaskCompletionSource<AnalysisConfiguration> done;
        lock (_gate)
        {
            _applied.Add(configuration.Clone());
            done = _next;
            _next = NewNext();
        }

        done.TrySetResult(configuration);
        ApplyAnalysisReply reply = Reply?.Invoke(configuration) ?? new ApplyAnalysisReply();
        reply.AppliedVersion = configuration.Version;
        return Task.FromResult(reply);
    }

    public Task<AiStatusReply?> StatusAsync(CancellationToken cancellation) => Task.FromResult(Status?.Clone());

    public async IAsyncEnumerable<AnalysisResult> WatchAsync([EnumeratorCancellation] CancellationToken cancellation)
    {
        Interlocked.Increment(ref _watches);
        bool fail;
        lock (_gate)
        {
            fail = WatchFailuresLeft > 0;
            if (fail)
            {
                WatchFailuresLeft--;
            }
        }

        if (fail)
        {
            throw new InvalidOperationException("The fake watch broke.");
        }

        await foreach (AnalysisResult result in _results.Reader.ReadAllAsync(cancellation))
        {
            yield return result;
        }
    }

    /// <summary>Every wake of a camera's detector asked for, in order.</summary>
    public IReadOnlyList<(string CameraId, DateTimeOffset Until, string Source, string Kind)> Triggers
    {
        get
        {
            lock (_gate)
            {
                return [.. _triggers];
            }
        }
    }

    /// <summary>While set, a wake is refused as by an AI host that is not dialled.</summary>
    public bool TriggerUnavailable { get; set; }

    private readonly List<(string, DateTimeOffset, string, string)> _triggers = [];

    public Task TriggerAsync(string cameraId, DateTimeOffset until, string source, string kind, CancellationToken cancellation)
    {
        if (TriggerUnavailable)
        {
            return Task.FromException(new AiHostUnavailableException("The fake AI host is not dialled."));
        }

        lock (_gate)
        {
            _triggers.Add((cameraId, until, source, kind));
        }

        return Task.CompletedTask;
    }

    /// <summary>Every PTZ state sent, in order (Task 12c).</summary>
    public IReadOnlyList<(string CameraId, bool AtHome, bool Moving)> PtzStates
    {
        get
        {
            lock (_gate)
            {
                return [.. _ptzStates];
            }
        }
    }

    /// <summary>Every PTZ state asked for, refused ones too.</summary>
    public int PtzAttempts => Volatile.Read(ref _ptzAttempts);

    /// <summary>While set, a PTZ state is refused as by an AI host that is not dialled.</summary>
    public bool PtzUnavailable { get; set; }

    private readonly List<(string, bool, bool)> _ptzStates = [];
    private int _ptzAttempts;

    public Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _ptzAttempts);
        if (PtzUnavailable)
        {
            return Task.FromException(new AiHostUnavailableException("The fake AI host is not dialled."));
        }

        lock (_gate)
        {
            _ptzStates.Add((cameraId, atHome, moving));
        }

        return Task.CompletedTask;
    }

    private static TaskCompletionSource<AnalysisConfiguration> NewNext() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
