using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// The plate module's family with no model (1f Task 11), for tests and e2e builds: the real <see cref="PlateTier2Family"/> (least height,
/// one plate per frame, the vote) over a fake detector that finds one plate in the middle of each cut-out and a fake reader that reads the
/// next of <see cref="Reads"/>, round and round. Synthetic texts only.
/// </summary>
public sealed class FakePlateFamily : ITier2Family
{
    private readonly PlateTier2Family _family;
    private int _loads;
    private int _unloads;
    private int _reads;

    public FakePlateFamily()
    {
        _family = new PlateTier2Family(_ =>
        {
            Interlocked.Increment(ref _loads);
            return new PlateStages(new Finder(this), new Reader(this));
        });
    }

    /// <summary>What the reader reads, frame after frame: a text and its characters' confidence. One synthetic plate by default.</summary>
    public IReadOnlyList<(string Text, double Confidence)> Reads { get; init; } = [("FAKE01", 0.95)];

    /// <summary>The plate's height in the frame's pixels.</summary>
    public int PlateHeight { get; init; } = 40;

    /// <summary>The fixed slot count of the fake reader (the pick's: 9).</summary>
    public int Slots { get; init; } = 9;

    public int Loads => Volatile.Read(ref _loads);

    public int Unloads => Volatile.Read(ref _unloads);

    /// <summary>Plates read: a plate below the least height is found but never read.</summary>
    public int ReadCount => Volatile.Read(ref _reads);

    public string ModuleId => _family.ModuleId;

    public int InputSize => _family.InputSize;

    public int MaxCutOutSide => _family.MaxCutOutSide;

    public ITier2Models Load(CancellationToken cancellation) => _family.Load(cancellation);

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
            return [new PlateBox(new PixelRect(source.X + ((source.Width - width) / 2), source.Y + ((source.Height - height) / 2), width, height), 0.9)];
        }

        public void Dispose() => Interlocked.Increment(ref owner._unloads);
    }

    private sealed class Reader(FakePlateFamily owner) : IPlateReader
    {
        private const char Pad = '_';

        public string Model => "fake-plate-ocr";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateRead Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            int n = Interlocked.Increment(ref owner._reads) - 1;
            (string text, double confidence) = owner.Reads[n % owner.Reads.Count];
            var slots = new PlateSlot[owner.Slots];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = i < text.Length ? new PlateSlot(text[i], confidence) : new PlateSlot(Pad, 0.99);
            }

            return new PlateRead(slots, Pad);
        }

        public void Dispose()
        {
        }
    }
}
