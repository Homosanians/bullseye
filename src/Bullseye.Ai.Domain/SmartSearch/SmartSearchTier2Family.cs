using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>A loaded image tower (1g Task 4): a part of a frame as a vector, and the attributes it can tell from one. Disposing it unloads it.</summary>
public interface IImageTower : IDisposable
{
    /// <summary>The name its vectors carry, shared with its text tower (the catalogue's <c>embedModel</c>).</summary>
    string Model { get; }

    /// <summary>Its version, shared with its text tower.</summary>
    string ModelVersion { get; }

    /// <summary>What it runs on: "openvino-gpu", "openvino-cpu", "cpu" or "fake".</summary>
    string Device { get; }

    /// <summary>Where its attributes come from (zero-shot since Task 1).</summary>
    IAttributeSource Attributes { get; }

    /// <summary>Its square input's side in pixels (224 for SigLIP 2, 256 for MobileCLIP2-S0): what a crop's quality is measured against.</summary>
    int InputSize { get; }

    /// <summary>The part's vector, of any length the tower gives (the family makes it unit length). May be called from several threads at once.</summary>
    float[] Embed(DecodedFrame frame, PixelRect part, CancellationToken cancellation);
}

/// <summary>The smart search module's figures that the worker counts (its manifest's <c>metrics</c>), shared by its image and text models.</summary>
public sealed class SmartSearchCounters
{
    private long _objectJobs;
    private long _sceneJobs;
    private long _textEncodes;

    public long ObjectJobs => Interlocked.Read(ref _objectJobs);

    public long SceneJobs => Interlocked.Read(ref _sceneJobs);

    public long TextEncodes => Interlocked.Read(ref _textEncodes);

    public void ObjectJob() => Interlocked.Increment(ref _objectJobs);

    public void SceneJob() => Interlocked.Increment(ref _sceneJobs);

    public void TextEncode() => Interlocked.Increment(ref _textEncodes);

    /// <summary>The figures as the manifest names them; the control host's own (<c>scenes_extended</c>, <c>query_ms</c>, <c>index_rows</c>) are not the worker's.</summary>
    public IReadOnlyList<Tier2Figure> Figures =>
    [
        new("object_jobs", ObjectJobs),
        new("scene_jobs", SceneJobs),
        new("text_encodes", TextEncodes),
    ];
}

/// <summary>
/// The smart search module's tier-2 family (1g Task 4): each frame's track box (the whole frame for a scene job) through the image tower
/// into one unit vector, with its label's attributes from that vector; once the job's frames are run, <see cref="TrackVector.Conclude"/>
/// keeps the best <see cref="SmartSearchModule.BestCrops"/> crops' vectors and each attribute value's best probability (D3). What loads
/// the tower is given: ONNX Runtime on the model library's files in the product, a fake in tests and e2e.
/// </summary>
public sealed class SmartSearchTier2Family : ITier2Family
{
    private readonly Func<CancellationToken, IImageTower> _load;

    /// <param name="load">Loads the image tower; throws when it cannot be loaded (the job fails "model").</param>
    /// <param name="counters">The module's figures, shared with its text models; its own when left out.</param>
    public SmartSearchTier2Family(Func<CancellationToken, IImageTower> load, SmartSearchCounters? counters = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        Counters = counters ?? new SmartSearchCounters();
    }

    public string ModuleId => SmartSearchModule.Id;

    public int InputSize => SmartSearchModule.CutOutInput;

    /// <summary>A tower's <see cref="IImageTower.Embed"/> may be called from several threads, and a job keeps nothing in the models.</summary>
    public int ConcurrentJobs => 3;

    public SmartSearchCounters Counters { get; }

    public ITier2Models Load(CancellationToken cancellation) => new Models(_load(cancellation), Counters);

    /// <summary>
    /// The whole frame for a scene; else the track's box inside the frame, or null when there is none or it has no pixels inside the
    /// frame (a track's job never embeds the whole frame in place of its crop).
    /// </summary>
    public static PixelRect? Part(Tier2Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        int width = frame.Frame.Width, height = frame.Frame.Height;
        if (frame.Scene)
        {
            return new PixelRect(0, 0, width, height);
        }

        if (frame.Target is not { } box)
        {
            return null;
        }

        int x1 = Math.Clamp(box.X, 0, width), y1 = Math.Clamp(box.Y, 0, height);
        int x2 = Math.Clamp(box.X + box.Width, 0, width), y2 = Math.Clamp(box.Y + box.Height, 0, height);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : null;
    }

    private sealed class Models(IImageTower tower, SmartSearchCounters counters) : ITier2Models
    {
        public string Model => tower.Model;

        public string ModelVersion => tower.ModelVersion;

        public string Device => tower.Device;

        public IReadOnlyList<Tier2Figure> Figures => counters.Figures;

        public IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);

            // A scene has no track: the whole frame, no crop and no attributes. A track's job whose box path is gone, or whose box has
            // no pixels in the frame, has no crop to embed.
            bool scene = frame.Scene;
            if (Part(frame) is not { } part)
            {
                return [];
            }

            float[] vector = TrackVector.Unit(tower.Embed(frame.Frame, part, cancellation));
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> attributes = scene
                ? new Dictionary<string, IReadOnlyDictionary<string, double>>()
                : tower.Attributes.Probabilities(vector, frame.Label);
            return [TrackVector.Finding(vector, attributes, scene ? default : part)];
        }

        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found)
        {
            IReadOnlyList<Tier2Conclusion> answer = TrackVector.Conclude(found, tower.InputSize);
            if (answer.Count > 0)
            {
                if (found[answer[0].Finding].Crop.Width > 0)
                {
                    counters.ObjectJob();
                }
                else
                {
                    counters.SceneJob();
                }
            }

            return answer;
        }

        public void Dispose() => tower.Dispose();
    }
}
