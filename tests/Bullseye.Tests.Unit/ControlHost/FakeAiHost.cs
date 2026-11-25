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

    /// <summary>What <see cref="ContractRevisionAsync"/> answers: the revision of this build, or null for a host that does not answer.</summary>
    public int? Contract { get; set; } = Bullseye.Contracts.Ai.AiContractRevision.Current;

    /// <summary>The limit the last <see cref="ContractRevisionAsync"/> was given.</summary>
    public TimeSpan? ContractLimit { get; private set; }

    public Task<int?> ContractRevisionAsync(TimeSpan limit, CancellationToken cancellation)
    {
        ContractLimit = limit;
        return Task.FromResult(Contract);
    }

    /// <summary>What <see cref="StatusAsync"/> answers; null, the default, is an AI host that is not running.</summary>
    public AiStatusReply? Status { get; set; }

    /// <summary>Makes each <see cref="StatusAsync"/> reply from the status as it is when called; runs after the reply is made (a late reply).</summary>
    public Func<AiStatusReply?>? StatusNow { get; set; }

    /// <summary>Runs after <see cref="StatusAsync"/> has made its reply and before the caller gets it: a reply that arrives late.</summary>
    public Action? AfterStatus { get; set; }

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

    /// <summary>The models sent to it (1d Task 18b), by name: the entry as sent and the file's bytes.</summary>
    public Dictionary<string, (string Entry, byte[] File)> Models { get; } = new(StringComparer.Ordinal);

    /// <summary>What <see cref="TestModelAsync"/> answers; null throws as an AI host that does not answer.</summary>
    public Func<TestModelRequest, TestModelReply>? TestReply { get; set; }

    /// <summary>Every model sent refused, as an AI host whose cache is full.</summary>
    public bool RefusePut { get; set; }

    /// <summary>How many models were sent, refused ones too.</summary>
    public int PutAttempts => Volatile.Read(ref _putAttempts);

    private int _putAttempts;

    /// <summary>When set, every model sent waits for it before it is taken: a large file still on its way.</summary>
    public TaskCompletionSource? PutGate { get; set; }

    public async Task<PutModelReply> PutModelAsync(ModelPart first, Stream? file, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _putAttempts);
        if (PutGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellation);
        }

        if (RefusePut)
        {
            return new PutModelReply { Refused = "The AI host's model cache is full." };
        }

        using var bytes = new MemoryStream();
        if (file is not null)
        {
            await file.CopyToAsync(bytes, cancellation);
        }

        if (first.Size != bytes.Length)
        {
            return new PutModelReply { Refused = "The file's size is not the one said." };
        }

        string name = System.Text.Json.Nodes.JsonNode.Parse(first.EntryJson)!["name"]!.GetValue<string>();
        string sha256 = System.Text.Json.Nodes.JsonNode.Parse(first.EntryJson)!["sha256"]?.GetValue<string>() ?? string.Empty;
        lock (_gate)
        {
            Models[name] = (first.EntryJson, bytes.ToArray());
            Status?.SentModels.Add(new SentModel { Name = name, Sha256 = sha256 });
        }

        return new PutModelReply { Accepted = true };
    }

    public Task<bool> RemoveModelAsync(string name, CancellationToken cancellation)
    {
        lock (_gate)
        {
            SentModel? kept = Status?.SentModels.FirstOrDefault(model => model.Name == name);
            if (kept is not null)
            {
                Status!.SentModels.Remove(kept);
            }

            return Task.FromResult(Models.Remove(name));
        }
    }

    public Task<TestModelReply> TestModelAsync(TestModelRequest request, CancellationToken cancellation) =>
        TestReply is { } reply ? Task.FromResult(reply(request)) : throw new AiHostUnavailableException();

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

    public Task<AiStatusReply?> StatusAsync(CancellationToken cancellation)
    {
        AiStatusReply? reply = StatusNow is { } now ? now() : Status?.Clone();
        AfterStatus?.Invoke();
        return Task.FromResult(reply);
    }

    private readonly List<ReplayRequest> _replays = [];
    private int _replaysCancelled;

    /// <summary>Every replay asked for, in order.</summary>
    public IReadOnlyList<ReplayRequest> Replays
    {
        get
        {
            lock (_gate)
            {
                return [.. _replays];
            }
        }
    }

    /// <summary>How many replays were cancelled by the caller while they ran.</summary>
    public int ReplaysCancelled => Volatile.Read(ref _replaysCancelled);

    /// <summary>
    /// What a replay sends; by default its start, then nothing until it is cancelled (a long replay). A test sends its own batches,
    /// or throws as an AI host that refuses the request.
    /// </summary>
    public Func<ReplayRequest, CancellationToken, IAsyncEnumerable<ReplayBatch>>? RunReplay { get; set; }

    public async IAsyncEnumerable<ReplayBatch> ReplayAsync(ReplayRequest request, [EnumeratorCancellation] CancellationToken cancellation)
    {
        lock (_gate)
        {
            _replays.Add(request.Clone());
        }

        IAsyncEnumerator<ReplayBatch> batches = (RunReplay ?? Endless)(request, cancellation).GetAsyncEnumerator(cancellation);
        try
        {
            while (true)
            {
                bool more;
                try
                {
                    more = await batches.MoveNextAsync();
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _replaysCancelled);
                    throw;
                }

                if (!more)
                {
                    yield break;
                }

                yield return batches.Current;
            }
        }
        finally
        {
            await batches.DisposeAsync();
        }
    }

    /// <summary>The start of a replay of the stream asked, then nothing until it is cancelled.</summary>
    public static async IAsyncEnumerable<ReplayBatch> Endless(ReplayRequest request, [EnumeratorCancellation] CancellationToken cancellation)
    {
        yield return new ReplayBatch { Start = new ReplayStart { Stream = request.Stream, Width = 640, Height = 360, Model = request.Model }, ReachedUnixMs = request.FromUnixMs };
        await Task.Delay(Timeout.Infinite, cancellation);
    }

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

    /// <summary>The own-move flag of each PTZ state sent through the 1k overload, in order, with the state (1k D4).</summary>
    public IReadOnlyList<(string CameraId, bool AtHome, bool Moving, bool OwnMove)> OwnMoves
    {
        get
        {
            lock (_gate)
            {
                return [.. _ownMoves];
            }
        }
    }

    private readonly List<(string, bool, bool, bool)> _ownMoves = [];

    public async Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, bool ownMove, CancellationToken cancellation)
    {
        await SetPtzStateAsync(cameraId, atHome, moving, cancellation);
        lock (_gate)
        {
            _ownMoves.Add((cameraId, atHome, moving, ownMove));
        }
    }

    /// <summary>A result as the AI host's watch sends it (1k: a followed target's box).</summary>
    public void Send(AnalysisResult result) => _results.Writer.TryWrite(result);

    /// <summary>What <see cref="FollowAsync"/> answers (1k D2); null throws as an AI host that does not answer.</summary>
    public Func<FollowRequest, FollowReply>? FollowReply { get; set; }

    /// <summary>Every follow asked for, stops too, in order.</summary>
    public IReadOnlyList<FollowRequest> Follows
    {
        get
        {
            lock (_gate)
            {
                return [.. _follows];
            }
        }
    }

    private readonly List<FollowRequest> _follows = [];

    /// <summary>When set, answers a pick (not a stop) in its own time: a slow AI host, or one that fails after a while. It comes before <see cref="FollowReply"/>.</summary>
    public Func<FollowRequest, CancellationToken, Task<FollowReply>>? FollowAnswer { get; set; }

    /// <summary>Called after each follow request is noted in <see cref="Follows"/>: a test's wait for one, with no polling.</summary>
    public Action? Asked { get; set; }

    public async Task<FollowReply> FollowAsync(FollowRequest request, CancellationToken cancellation)
    {
        lock (_gate)
        {
            _follows.Add(request.Clone());
        }

        Asked?.Invoke();

        if (request.Stop)
        {
            return new FollowReply();
        }

        if (FollowAnswer is { } answer)
        {
            return await answer(request, cancellation);
        }

        if (FollowReply is { } reply)
        {
            return reply(request);
        }

        throw new AiHostUnavailableException("The fake AI host does not answer.");
    }

    /// <summary>Every image motion sent (1k D2, D4), in order.</summary>
    public IReadOnlyList<PtzMotion> Motions
    {
        get
        {
            lock (_gate)
            {
                return [.. _motions];
            }
        }
    }

    private readonly List<PtzMotion> _motions = [];

    /// <summary>Every image motion asked for, failed ones too.</summary>
    public int MotionAttempts => Volatile.Read(ref _motionAttempts);

    private int _motionAttempts;

    /// <summary>While set, a motion fails as by an AI host that is not reached.</summary>
    public bool MotionUnavailable { get; set; }

    /// <summary>While set, a motion waits for this, whatever its caller's cancellation says: an AI host that hangs.</summary>
    public Task? MotionGate { get; set; }

    /// <summary>The camera's live picture a test makes (null: none, as while its analysis does not run); asked for click to move's check.</summary>
    public Func<string, Bullseye.Control.Domain.Ptz.PictureSample?>? Picture { get; set; }

    public Task<Bullseye.Control.Domain.Ptz.PictureSample?> PictureAsync(string cameraId, CancellationToken cancellation) =>
        Task.FromResult(Picture?.Invoke(cameraId));

    public async Task SetPtzMotionAsync(PtzMotion motion, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _motionAttempts);
        if (MotionGate is { } gate)
        {
            await gate;
        }

        if (MotionUnavailable)
        {
            throw new AiHostUnavailableException("The fake AI host is not reached.");
        }

        lock (_gate)
        {
            _motions.Add(motion.Clone());
        }
    }

    private static TaskCompletionSource<AnalysisConfiguration> NewNext() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
