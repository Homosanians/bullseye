using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// The plate module's family with no model, for tests and e2e builds: the real <see cref="PlateTier2Family"/> (least height,
/// one plate per frame, the formats, the vote) over a fake detector that finds one plate in the middle of each cut-out and a fake reader
/// that reads the next of <see cref="Reads"/>, round and round: each character at its confidence, the rest of each slot spread over the
/// other characters. Synthetic texts only; the default fits no shipped format, so it is kept as unknown format.
/// </summary>
public sealed class FakePlateFamily : ITier2Family
{
    /// <summary>The fake reader's characters: fast-plate-ocr's, its pad last (as its model entry would give it).</summary>
    public const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_";

    private readonly Lazy<PlateTier2Family> _family;
    private int _loads;
    private int _unloads;
    private int _reads;

    public FakePlateFamily()
    {
        _family = new(() => new PlateTier2Family(
            _ =>
            {
                Interlocked.Increment(ref _loads);
                return new PlateStages(new Finder(this), new Reader(this));
            },
            Formats));
    }

    /// <summary>What the reader reads, frame after frame: a text and its characters' confidence. One synthetic plate by default.</summary>
    public IReadOnlyList<(string Text, double Confidence)> Reads { get; init; } = [("FAKE01", 0.95)];

    /// <summary>The formats there are; the build's own when left out (a test brings invented ones).</summary>
    public IReadOnlyList<PlateFormat>? Formats { get; init; }

    /// <summary>The plate's height in the frame's pixels.</summary>
    public int PlateHeight { get; init; } = 40;

    /// <summary>The detector's score of the plate it finds.</summary>
    public double PlateScore { get; init; } = 0.9;

    /// <summary>The fixed slot count of the fake reader (the pick's, cct-xs-v2: 10).</summary>
    public int Slots { get; init; } = 10;

    public int Loads => Volatile.Read(ref _loads);

    public int Unloads => Volatile.Read(ref _unloads);

    /// <summary>Plates read: a plate below the least height is found but never read.</summary>
    public int ReadCount => Volatile.Read(ref _reads);

    public string ModuleId => _family.Value.ModuleId;

    public int InputSize => _family.Value.InputSize;

    public int MaxCutOutSide => _family.Value.MaxCutOutSide;

    public ITier2Models Load(CancellationToken cancellation) => _family.Value.Load(cancellation);

    /// <summary>
    /// A reader's output for <paramref name="text"/> in <paramref name="slots"/> slots: each character at <paramref name="confidence"/>,
    /// the rest of its slot spread evenly over the other characters; the slots after it the pad at 0.99.
    /// </summary>
    public static PlateOutput Output(string text, double confidence, int slots)
    {
        ArgumentNullException.ThrowIfNull(text);
        float[] probabilities = new float[slots * Alphabet.Length];
        for (int s = 0; s < slots; s++)
        {
            (char character, double sure) = s < text.Length ? (text[s], confidence) : (Alphabet[^1], 0.99);
            int at = Alphabet.IndexOf(character, StringComparison.Ordinal);
            for (int c = 0; c < Alphabet.Length; c++)
            {
                probabilities[(s * Alphabet.Length) + c] = (float)(c == at ? sure : (1 - sure) / (Alphabet.Length - 1));
            }
        }

        return new PlateOutput(Alphabet, Alphabet[^1], slots, probabilities);
    }

    private sealed class Finder(FakePlateFamily owner) : IPlateFinder
    {
        public string Model => "fake-plate-detect";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation)
        {
            PixelRect source = area.Source;
            int height = Math.Min(owner.PlateHeight, source.Height);
            int width = Math.Min(height * 4, source.Width);
            return [new PlateBox(new PixelRect(source.X + ((source.Width - width) / 2), source.Y + ((source.Height - height) / 2), width, height), owner.PlateScore)];
        }

        public void Dispose() => Interlocked.Increment(ref owner._unloads);
    }

    private sealed class Reader(FakePlateFamily owner) : IPlateReader
    {
        public string Model => "fake-plate-ocr";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            int n = Interlocked.Increment(ref owner._reads) - 1;
            (string text, double confidence) = owner.Reads[n % owner.Reads.Count];
            return Output(text, confidence, owner.Slots);
        }

        public void Dispose()
        {
        }
    }
}
