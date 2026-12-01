using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.Tier2;

/// <summary>
/// One tier-2 module's models as the AI host runs them (1f Task 7): the plate family (Task 11), faces later, a fake in tests and e2e.
/// The executor owns when its models load and unload, one job at a time; the family owns what they are and how they run.
/// </summary>
public interface ITier2Family
{
    /// <summary>The module it serves: its manifest id. The core never names one.</summary>
    string ModuleId { get; }

    /// <summary>The square input of the model the cut-out is fitted to, in pixels.</summary>
    int InputSize { get; }

    /// <summary>The largest cut-out side it is handed, 0 for none (<see cref="CutOut.Around"/>).</summary>
    int MaxCutOutSide => 0;

    /// <summary>
    /// How many jobs may run at once on its one copy of the models, on the CPU runtime. More than 1 only when <see cref="ITier2Models.Run"/>
    /// may be called from several threads at once there; on any other device the host runs one at a time. By default 1.
    /// </summary>
    int ConcurrentJobs => 1;

    /// <summary>Loads its models. Throws when they cannot be loaded; the job fails and counts against the module.</summary>
    ITier2Models Load(CancellationToken cancellation);
}

/// <summary>A family's loaded models. Disposing them unloads them. One call at a time, unless the family's <see cref="ITier2Family.ConcurrentJobs"/> says more.</summary>
public interface ITier2Models : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    /// <summary>What they run on: "openvino-gpu", "openvino-cpu", "cpu" or "fake".</summary>
    string Device { get; }

    /// <summary>What it finds in one frame's cut-out. A throw fails the job, and the models are loaded afresh for the next one.</summary>
    IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation);

    /// <summary>
    /// What the job answers with, once its last frame is run: the module's own reduction of everything it found across the frames (the
    /// plates' per-character vote). Each conclusion keeps the picture and moment of one finding. By default every finding as it was.
    /// </summary>
    /// <param name="found">The job's findings, in the order found.</param>
    IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return [.. found.Select((finding, index) => new Tier2Conclusion(index, finding.ValueJson, finding.Confidence))];
    }

    /// <summary>
    /// The same, for a module whose reduction runs a model (the faces' embedder): the job's cancellation stops it. The executor calls this
    /// one; by default it is <see cref="Conclude(IReadOnlyList{Tier2Finding})"/>.
    /// </summary>
    IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found, CancellationToken cancellation) => Conclude(found);

    /// <summary>
    /// The module's own figures now (AI load, 2026-11-15), read after each job: values of the metrics its manifest declares, by id
    /// (a counter as its running total, a gauge as its value). The host passes on at most 8 and the control host keeps only the
    /// declared ids with finite values. None by default.
    /// </summary>
    IReadOnlyList<Tier2Figure> Figures => [];
}

/// <summary>One of a module's own figures (<see cref="ITier2Models.Figures"/>).</summary>
public readonly record struct Tier2Figure(string Id, double Value);

/// <summary>One thing a job answers with (<see cref="ITier2Models.Conclude"/>).</summary>
/// <param name="Finding">The index, in the job's findings, of the one whose kind, picture and moment it keeps.</param>
/// <param name="ValueJson">Its value.</param>
public sealed record Tier2Conclusion(int Finding, string ValueJson, double Confidence)
{
    /// <summary>
    /// Its enrichment's kind when not its finding's (1g D3: a smart search job answers <c>appearance</c> per kept crop, and a scene
    /// job <c>scene</c>); null keeps the finding's.
    /// </summary>
    public string? Kind { get; init; }

    /// <summary>
    /// Its picture as a vector of the models' image model (1g D3), sent as the enrichment's vector with the models' name and version;
    /// null for none. The executor makes it unit length.
    /// </summary>
    public float[]? Vector { get; init; }
}

/// <summary>A full-resolution main-stream frame and where in it to look.</summary>
/// <param name="Frame">The frame, valid only during the call.</param>
/// <param name="Area">The cut-out (<see cref="CutOut.Around"/>).</param>
/// <param name="At">The moment on the sub stream's timeline the frame stands for.</param>
public sealed record Tier2Frame(DecodedFrame Frame, CutOutArea Area, DateTimeOffset At)
{
    /// <summary>
    /// The module's own settings for the job's camera, by path, as the control host resolved them (the job's <c>settings</c>): what a
    /// family needs of its settings, such as the least plate height. Empty when the control host sent none.
    /// </summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The track's own box in the frame's pixels, the one the cut-out is centred on: what a family prefers over others the cut-out also
    /// shows (a neighbour's plate). Null when the job has no box path and the whole frame is searched.
    /// </summary>
    public PixelRect? Target { get; init; }

    /// <summary>
    /// Where the track may be in the frame's pixels: the union of its boxes over the frame's time slack (the offset's widening while the
    /// camera's offset is unmeasured, else about a frame) and of the records bracketing it (<see cref="CutOut.Reach"/>), so what a fast
    /// object carries, which the sub-stream box lags behind, still lies in it. It always holds <see cref="Target"/>'s record, and for a
    /// still track it is the target. Null when the job has no box path.
    /// </summary>
    public PixelRect? Reach { get; init; }

    /// <summary>The track's label (<c>person</c>, <c>vehicle</c>, ...) as the job names it; empty for a scene or from an older control host.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Whether the job is a scene's (1g D7): no object, the whole frame searched.</summary>
    public bool Scene { get; init; }

    /// <summary>
    /// Whether the picture was enhanced or upscaled rather than decoded as recorded. Nothing makes such a picture today; the faces family
    /// refuses one outright (1h: never match on an enhanced or upscaled face).
    /// </summary>
    public bool Enhanced { get; init; }

    /// <summary>The job class of a measurement (the control host's <c>measure</c>): a family that measures reads, never stores them.</summary>
    public const string MeasureClass = "measure";

    /// <summary>
    /// Whether the job is a measurement (<see cref="MeasureClass"/>): an admin's look at what could be read, whose answers the control
    /// host only counts. A family without a measurement of its own reads as usual.
    /// </summary>
    public bool Measure { get; init; }

    /// <summary>
    /// Learned places in the frame's pixels where the module's finding is known not to be one (on-screen text such as the camera's clock),
    /// as the job sent them: the family drops a finding on one, and chooses among the rest, unless the finding proves itself (a plate read
    /// that fits an enabled format is kept, so the control host un-learns the place). Empty when the job sent none.
    /// </summary>
    public IReadOnlyList<Tier2Ignored> Ignored { get; init; } = [];

    /// <summary>
    /// What the family calls with a place's id (<see cref="Ignored"/>) when it drops a finding on it, so the control host knows the place is
    /// still in use. Null when nothing listens.
    /// </summary>
    public Action<string>? IgnoredHit { get; init; }
}

/// <summary>A learned place a family drops findings on (<see cref="Tier2Frame.Ignored"/>).</summary>
/// <param name="Id">The control host's id of the place.</param>
/// <param name="Rect">Where it is, in the frame's pixels.</param>
public sealed record Tier2Ignored(string Id, PixelRect Rect);

/// <summary>One thing a family found.</summary>
/// <param name="Kind">The enrichment's kind: <c>plate</c>, <c>face</c>.</param>
/// <param name="ValueJson">Its value as the module defines it.</param>
/// <param name="Crop">Where in the frame it is, for its picture; empty for none.</param>
public sealed record Tier2Finding(string Kind, string ValueJson, double Confidence, PixelRect Crop)
{
    /// <summary>Its picture as a vector (1g D3), for the module's <see cref="ITier2Models.Conclude"/>; null for none.</summary>
    public float[]? Vector { get; init; }
}
