using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// The smart search family with no model (1g Task 4), for tests and e2e builds: the real <see cref="SmartSearchTier2Family"/> over a fake
/// image tower whose vector is a part's mean colour (red, green, blue, and a constant so black has a length), and whose zero-shot prompts
/// are the D5 colours' own colours. A red crop therefore reads red, as the real tower should.
/// </summary>
public sealed class FakeSmartSearchFamily : ITier2Family
{
    /// <summary>The fake prompts' colours, as red, green and blue fractions.</summary>
    public static readonly IReadOnlyList<(string Name, float R, float G, float B)> Colours =
    [
        ("black", 0f, 0f, 0f), ("white", 1f, 1f, 1f), ("grey", 0.5f, 0.5f, 0.5f), ("red", 1f, 0f, 0f), ("orange", 1f, 0.5f, 0f),
        ("yellow", 1f, 1f, 0f), ("green", 0f, 0.6f, 0f), ("blue", 0f, 0f, 1f), ("purple", 0.5f, 0f, 0.5f), ("pink", 1f, 0.75f, 0.8f),
        ("brown", 0.6f, 0.3f, 0.1f), ("beige", 0.96f, 0.96f, 0.86f),
    ];

    private readonly SmartSearchTier2Family _family;
    private int _loads;
    private int _unloads;

    public FakeSmartSearchFamily(string model = "fake-embed", string version = "1", SmartSearchCounters? counters = null)
    {
        Model = model;
        Version = version;
        _family = new SmartSearchTier2Family(_ =>
        {
            Interlocked.Increment(ref _loads);
            return new Tower(this);
        }, counters);
    }

    public string ModuleId => _family.ModuleId;

    /// <summary>Its tower's input side, which a crop's quality is measured against; SigLIP 2's 224 by default.</summary>
    public int InputSize { get; init; } = SmartSearchModule.CutOutInput;

    public string Model { get; }

    public string Version { get; }

    public SmartSearchCounters Counters => _family.Counters;

    /// <summary>The prompts: per D5 colour attribute of its label, one vector per colour.</summary>
    public static ZeroShotAttributes Prompts { get; } = new(
        [
            new ZeroShotPrompts("upper_color", "person", [.. Colours.Select(c => (c.Name, Of(c.R, c.G, c.B)))]),
            new ZeroShotPrompts("lower_color", "person", [.. Colours.Select(c => (c.Name, Of(c.R, c.G, c.B)))]),
            new ZeroShotPrompts("color", "vehicle", [.. Colours.Select(c => (c.Name, Of(c.R, c.G, c.B)))]),
        ],
        100.0);

    public int Loads => Volatile.Read(ref _loads);

    public int Unloads => Volatile.Read(ref _unloads);

    /// <summary>The parts embedded, in order.</summary>
    public List<PixelRect> Parts { get; } = [];

    public ITier2Models Load(CancellationToken cancellation) => _family.Load(cancellation);

    /// <summary>A colour's vector: its fractions and a constant, at unit length.</summary>
    public static float[] Of(float r, float g, float b) => TrackVector.Unit([r, g, b, 0.1f]);

    private sealed class Tower(FakeSmartSearchFamily family) : IImageTower
    {
        public string Model => family.Model;

        public string ModelVersion => family.Version;

        public string Device => "fake";

        public IAttributeSource Attributes => Prompts;

        public int InputSize => family.InputSize;

        public float[] Embed(DecodedFrame frame, PixelRect part, CancellationToken cancellation)
        {
            lock (family.Parts)
            {
                family.Parts.Add(part);
            }

            ReadOnlySpan<byte> bgr = frame.Bgr.Span;
            double b = 0, g = 0, r = 0;
            for (int y = part.Y; y < part.Y + part.Height; y++)
            {
                for (int x = part.X; x < part.X + part.Width; x++)
                {
                    int at = ((y * frame.Width) + x) * 3;
                    b += bgr[at];
                    g += bgr[at + 1];
                    r += bgr[at + 2];
                }
            }

            double n = 255.0 * part.Width * part.Height;
            return Of((float)(r / n), (float)(g / n), (float)(b / n));
        }

        public void Dispose() => Interlocked.Increment(ref family._unloads);
    }
}
