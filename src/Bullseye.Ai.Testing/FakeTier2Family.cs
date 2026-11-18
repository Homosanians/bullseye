using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// A tier-2 family with no model (1f Task 7), for tests and e2e builds: each run finds one thing in the middle of the cut-out, with the
/// value and confidence it was made with. The real plate family arrives in Task 11.
/// </summary>
/// <param name="module">The module it serves.</param>
/// <param name="kind">The enrichment kind it reports.</param>
public sealed class FakeTier2Family(string module = "plates", string kind = "plate", string valueJson = """{"text":"FAKE01"}""", double confidence = 0.95) : ITier2Family
{
    private int _loads;
    private int _unloads;
    private int _runs;
    private int _runsOnDisposed;

    public string ModuleId { get; } = module;

    public string Kind { get; } = kind;

    public string ValueJson { get; } = valueJson;

    public double Confidence { get; } = confidence;

    public int InputSize { get; init; } = 384;

    public int MaxCutOutSide { get; init; } = 800;

    public int ConcurrentJobs { get; init; } = 1;

    /// <summary>What its models say they run on; "fake" (the CPU, for the AI load) by default.</summary>
    public string Device { get; init; } = "fake";

    /// <summary>The module's own figures its models report after each job (AI load); none by default.</summary>
    public IReadOnlyList<Tier2Figure> Figures { get; set; } = [];

    /// <summary>Thrown when its models' figures are read, while set: a module whose figures fail.</summary>
    public Exception? FiguresThrow { get; set; }

    /// <summary>Thrown by every run while set: a module that fails.</summary>
    public Exception? Throws { get; set; }

    /// <summary>Called inside every run, before it answers: a test can hold a run here.</summary>
    public Action<Tier2Frame>? OnRun { get; set; }

    public int Loads => Volatile.Read(ref _loads);

    public int Unloads => Volatile.Read(ref _unloads);

    public int Runs => Volatile.Read(ref _runs);

    /// <summary>Runs on models already disposed: what an unload that races a job would cause.</summary>
    public int RunsOnDisposed => Volatile.Read(ref _runsOnDisposed);

    /// <summary>The frames' cut-outs, in the order run.</summary>
    public List<CutOutArea> Areas { get; } = [];

    /// <summary>Called inside every load, before it answers: a test can hold a load here.</summary>
    public Action? OnLoad { get; set; }

    public ITier2Models Load(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _loads);
        OnLoad?.Invoke();
        return new Models(this);
    }

    private sealed class Models(FakeTier2Family family) : ITier2Models
    {
        private int _disposed;

        public string Model => "fake-" + family.ModuleId;

        public string ModelVersion => "1";

        public string Device => family.Device;

        public IReadOnlyList<Tier2Figure> Figures => family.FiguresThrow is { } error ? throw error : family.Figures;

        public IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            Interlocked.Increment(ref family._runs);
            if (Volatile.Read(ref _disposed) != 0)
            {
                Interlocked.Increment(ref family._runsOnDisposed);
            }

            lock (family.Areas)
            {
                family.Areas.Add(frame.Area);
            }

            family.OnRun?.Invoke(frame);
            if (family.Throws is { } error)
            {
                throw error;
            }

            PixelRect area = frame.Area.Source;
            var crop = new PixelRect(area.X + (area.Width / 4), area.Y + (area.Height / 4), Math.Max(2, area.Width / 2), Math.Max(2, area.Height / 2));
            return [new Tier2Finding(family.Kind, family.ValueJson, family.Confidence, crop)];
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Interlocked.Increment(ref family._unloads);
        }
    }
}
