using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The licence-plate module's tier-2 family (1f Task 11): in each frame's cut-out the plate detector finds the plates, the track's own
/// (<see cref="Pick"/>) of those at least <c>plates.min_height</c> high is read by the fixed-slot OCR, a read that cannot be a plate's
/// (<see cref="Plausible"/>) is dropped, and once the job's frames are run its reads are voted per
/// character (<see cref="PlateVote"/>) into the one read the job answers with, carrying the picture of the frame that read it best.
/// A plate below the least height is not read at all. What loads the two models is given: ONNX Runtime on the model library's files in
/// the product, fakes in tests and e2e.
/// </summary>
public sealed class PlateTier2Family : ITier2Family
{
    private readonly Func<CancellationToken, PlateStages> _load;

    /// <param name="load">Loads the detector and the reader; throws when they cannot be loaded (the job fails "model").</param>
    public PlateTier2Family(Func<CancellationToken, PlateStages> load)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
    }

    public string ModuleId => PlateModule.Id;

    public int InputSize => PlateModule.DetectorInput;

    public int MaxCutOutSide => PlateModule.MaxCutOut;

    public ITier2Models Load(CancellationToken cancellation) => new Models(_load(cancellation));

    /// <summary>The least plate height of the job's settings; 0 (every plate is read) when it sent none.</summary>
    public static int MinHeight(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TryGetValue(PlateModule.MinHeightSetting, out string? text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) ? Math.Max(0, height) : 0;
    }

    /// <summary>
    /// How much the track's box is widened on each side, as a share of its size, for a plate to count as lying on it: the sub-stream
    /// box mapped onto the main picture is a little off, more so for a moving car.
    /// </summary>
    public const double TargetMargin = 0.25;

    /// <summary>The fewest characters a read must have to be a plate's (<see cref="Plausible"/>).</summary>
    public const int MinCharacters = 4;

    /// <summary>
    /// The largest share of a read one character may take (<see cref="Plausible"/>): gravel and car paint read as one digit over and
    /// over. 0.7, not lower: a prized plate of nine may hold one digit six times (two thirds).
    /// </summary>
    public const double MaxRepeatedShare = 0.7;

    /// <summary>
    /// The plate of the track among those found: the cut-out is twice the track's box, so it may show a neighbour's plate, or gravel or
    /// paint the detector takes for one. Only a plate centred in the track's box or overlapping the box widened by
    /// <see cref="TargetMargin"/> on each side can be the track's; of those, one centred inside comes first, then the one overlapping
    /// the box most, the highest score within each. None when no plate lies there. Without a box, the highest score.
    /// </summary>
    public static PlateBox? Pick(IReadOnlyList<PlateBox> plates, PixelRect? target)
    {
        ArgumentNullException.ThrowIfNull(plates);
        if (plates.Count == 0)
        {
            return null;
        }

        if (target is not { } box)
        {
            return plates.MaxBy(plate => plate.Score);
        }

        PixelRect wide = Widened(box);
        PlateBox[] near = [.. plates.Where(plate => Inside(plate.Rect, box) || Overlap(plate.Rect, wide) > 0)];
        return near.Length == 0
            ? null
            : near
                .OrderByDescending(plate => Inside(plate.Rect, box))
                .ThenByDescending(plate => Overlap(plate.Rect, box))
                .ThenByDescending(plate => plate.Score)
                .First();
    }

    /// <summary>
    /// Whether a read can be a plate's: at least <see cref="MinCharacters"/> characters, and no one character more than
    /// <see cref="MaxRepeatedShare"/> of them. A read that fails is dropped before the vote and never stored. A stopgap until per-country
    /// plate formats come (owner's decision: formats as data, tried in a priority order, the country found from the plate's features;
    /// Russian first), which will tell a plate from noise far better than its length and repeats can.
    /// </summary>
    public static bool Plausible(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length >= MinCharacters && text.GroupBy(character => character).Max(group => group.Count()) <= text.Length * MaxRepeatedShare;
    }

    private static PixelRect Widened(PixelRect box)
    {
        int x = (int)Math.Round(box.Width * TargetMargin), y = (int)Math.Round(box.Height * TargetMargin);
        return new PixelRect(box.X - x, box.Y - y, box.Width + (2 * x), box.Height + (2 * y));
    }

    private static bool Inside(PixelRect plate, PixelRect box)
    {
        int x = plate.X + (plate.Width / 2), y = plate.Y + (plate.Height / 2);
        return x >= box.X && x < box.Right && y >= box.Y && y < box.Bottom;
    }

    /// <summary>How much of the plate lies in the box, 0 to 1. Plates centred inside are ranked by score alone, so this counts only outside.</summary>
    private static double Overlap(PixelRect plate, PixelRect box)
    {
        if (Inside(plate, box))
        {
            return 1;
        }

        long w = Math.Max(0, Math.Min(plate.Right, box.Right) - Math.Max(plate.X, box.X));
        long h = Math.Max(0, Math.Min(plate.Bottom, box.Bottom) - Math.Max(plate.Y, box.Y));
        long area = (long)plate.Width * plate.Height;
        return area == 0 ? 0 : (double)(w * h) / area;
    }

    /// <summary>A read's value as the module stores it: <c>{"text": ...}</c>.</summary>
    public static string ValueJson(string text) => JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { ["text"] = text });

    private sealed class Models(PlateStages stages) : ITier2Models
    {
        // Each finding's read, for the vote: the finding is the key, so a job that fails before its end leaves nothing behind.
        private readonly ConditionalWeakTable<Tier2Finding, PlateRead> _reads = [];

        public string Model { get; } = stages.Finder.Model + "+" + stages.Reader.Model;

        public string ModelVersion { get; } = stages.Finder.ModelVersion + "+" + stages.Reader.ModelVersion;

        public string Device { get; } = stages.Finder.Device == stages.Reader.Device ? stages.Finder.Device : stages.Finder.Device + "+" + stages.Reader.Device;

        public IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            int least = MinHeight(frame.Settings);
            if (Pick([.. stages.Finder.Find(frame.Frame, frame.Area, cancellation).Where(box => box.Rect.Height >= least && box.Rect.Width > 0)], frame.Target) is not { } plate)
            {
                return [];
            }

            cancellation.ThrowIfCancellationRequested();
            PlateRead read = stages.Reader.Read(frame.Frame, plate.Rect, cancellation);
            if (!Plausible(read.Text))
            {
                return [];
            }

            var finding = new Tier2Finding(PlateModule.Kind, ValueJson(read.Text), read.Confidence, plate.Rect);
            _reads.AddOrUpdate(finding, read);
            return [finding];
        }

        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found)
        {
            ArgumentNullException.ThrowIfNull(found);
            var reads = new List<(int Index, PlateRead Read)>();
            for (int i = 0; i < found.Count; i++)
            {
                if (_reads.TryGetValue(found[i], out PlateRead? read))
                {
                    reads.Add((i, read));
                }
            }

            if (PlateVote.Of([.. reads.Select(each => each.Read)]) is not { } voted || voted.Text.Length == 0)
            {
                return [];
            }

            // The picture is the one of the read that agrees with the vote and is surest; failing that, the surest read's.
            string text = voted.Text;
            (int index, PlateRead _) = reads
                .OrderByDescending(each => each.Read.Text == text)
                .ThenByDescending(each => each.Read.Confidence)
                .First();
            return [new Tier2Conclusion(index, ValueJson(text), voted.Confidence)];
        }

        public void Dispose()
        {
            stages.Finder.Dispose();
            stages.Reader.Dispose();
        }
    }
}
