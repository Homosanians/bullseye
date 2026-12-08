using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The licence-plate module's tier-2 family: in each frame's cut-out the plate detector finds the plates, the track's own
/// (<see cref="Pick"/>: one lying on the car, its centre in the track's reach over the frame's time slack and most of it on the box,
/// never the camera's clock beside it) of those at least <c>plates.min_height</c> high is read by the fixed-slot OCR and decoded into the best-fitting of
/// the formats <c>plates.formats</c> enables (<see cref="PlateDecoder"/>); a read that fits none of them is read again by the CTC reader
/// of an enabled format of another script, when one is loaded (<see cref="PlateReaders"/>). A read that fits none is kept as unknown format, unless it is
/// junk (<see cref="Plausible"/>: too short, one character over and over, or digits alone, the camera's date and clock, when no
/// enabled format allows a plate of digits only), at its own confidence: its value's <c>"unfitted": true</c> has the ingest mark it low, so it is
/// stored and searchable but never alerts. The job keeps it only when its frames back it (<see cref="Supported"/>: two frames read it
/// alike on boxes the detector is sure of), so lettering read once as a plate is dropped. Once the job's frames are run its reads are voted per character (<see cref="PlateVote"/>)
/// within one format into the read kept as the job's raw record, carrying the picture of the frame that read it best; and the frames of
/// the fixed-slot reader are pooled and decoded once (<see cref="PlateConsensus"/>) into the consensus read, marked with how many frames
/// went into it (<see cref="PlateModule.ConsensusKey"/>), which the track's event, its lists and its alerts follow; it shares the vote's
/// picture, so a job stores one crop. A vote of a CTC reader's format has no consensus (CTC pooling is not measured): it stays on the vote.
/// A plate below the
/// least height is not read at all. What loads the two models is given: ONNX Runtime on the model library's files in the product, fakes
/// in tests and e2e.
/// </summary>
public sealed class PlateTier2Family : ITier2Family
{
    private readonly Func<CancellationToken, PlateStages> _load;
    private readonly IReadOnlyList<PlateFormat> _formats;

    /// <param name="load">Loads the detector and the reader; throws when they cannot be loaded (the job fails "model").</param>
    /// <param name="formats">The formats there are; the build's own (<see cref="PlateFormats.Builtin"/>) when left out.</param>
    public PlateTier2Family(Func<CancellationToken, PlateStages> load, IReadOnlyList<PlateFormat>? formats = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _formats = formats ?? PlateFormats.Builtin;
    }

    public string ModuleId => PlateModule.Id;

    public int InputSize => PlateModule.DetectorInput;

    public int MaxCutOutSide => PlateModule.MaxCutOut;

    public ITier2Models Load(CancellationToken cancellation) => new Models(_load(cancellation), _formats);

    /// <summary>The least plate height of the job's settings; 0 (every plate is read) when it sent none.</summary>
    public static int MinHeight(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TryGetValue(PlateModule.MinHeightSetting, out string? text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) ? Math.Max(0, height) : 0;
    }

    /// <summary>
    /// How sure the reader must be of a read before it can alert (<c>plates.min_confidence</c>): the setting, else its default, 0.6.
    /// </summary>
    public static double MinConfidence(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TryGetValue(PlateModule.MinConfidenceSetting, out string? text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double least) && double.IsFinite(least) ? least : 0.6;
    }

    /// <summary>
    /// How much the track's box is widened on each side, as a share of its size, for a plate to count as lying on it: the sub-stream
    /// box mapped onto the main picture is a little off, more so for a moving car.
    /// </summary>
    public const double TargetMargin = 0.25;

    /// <summary>
    /// How much the track's reach is widened on each side, as a share of its size, for a plate's centre to count as lying on the car
    /// (<see cref="Pick"/>): small, so the camera's clock beside a still car is refused, while the reach itself covers a moving car.
    /// </summary>
    public const double CentreMargin = 0.05;

    /// <summary>
    /// The least share of a plate's area that must lie on the track's reach widened by <see cref="TargetMargin"/> (<see cref="Pick"/>):
    /// a large box centred just inside the edge but mostly beside the car is not its plate.
    /// </summary>
    public const double MinOverlapShare = 0.6;

    /// <summary>
    /// The least intersection over union of a detector box with a learned place (<see cref="Tier2Frame.Ignored"/>) for the box to be dropped
    /// when its read fits no enabled format: the camera's clock sits at the same pixels each time, while a real plate only partly over the
    /// place is kept, and one on it that fits a format is kept too (a car parked there), so the control host un-learns the place.
    /// </summary>
    public const double IgnoredIoU = 0.8;

    /// <summary>
    /// The least detector score of a frame's box for that frame to count as evidence for a read that fits no format
    /// (<see cref="Supported"/>). Measured on a month of two cameras' boxes, 121 of 131 on real plates scored 0.6 or more, and 12 of 23 on
    /// other things less. On the same footage 0.5, 0.6 and 0.7 kept and dropped the same reads, though a jacket's print had a second
    /// frame at 0.50; 0.8 dropped 3 more real plates' reads.
    /// </summary>
    public const double UnfittedMinScore = 0.6;

    /// <summary>
    /// The fewest frames of a job that must agree on a read that fits no format (<see cref="Supported"/>). Of the 47 reads of lettering
    /// and on-screen text kept in a month of two cameras' footage (a taxi's door, a jacket, a van's side, a clock), 2 had two frames on
    /// boxes scored 0.6 or more; the rest came from one frame of their job or from boxes the detector doubted.
    /// </summary>
    public const int UnfittedMinFrames = 2;

    /// <summary>
    /// How many characters two frames' reads may differ by and still agree (<see cref="Supported"/>): a blurred real plate seldom reads
    /// the same twice. Measured on real footage, exact agreement dropped 6 real plates' reads and one character's tolerance 2, and both
    /// dropped the same lettering.
    /// </summary>
    public const int UnfittedTolerance = 1;

    /// <summary>The fewest characters an unknown-format read must have to be kept (<see cref="Plausible"/>).</summary>
    public const int MinCharacters = 4;

    /// <summary>
    /// The largest share of an unknown-format read one character may take (<see cref="Plausible"/>): gravel and car paint read as one
    /// digit over and over. 0.7, not lower: a prized plate of nine may hold one digit six times (two thirds).
    /// </summary>
    public const double MaxRepeatedShare = 0.7;

    /// <summary>
    /// The formats <c>plates.formats</c> enables among <paramref name="formats"/> and the admin's own (<c>plates.own_formats</c>,
    /// <see cref="PlateFormats.Own"/>), in the admin's order (<see cref="PlateFormats.Enabled"/>).
    /// </summary>
    public static IReadOnlyList<PlateFormat> Enabled(IReadOnlyList<PlateFormat> formats, IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentNullException.ThrowIfNull(settings);
        IReadOnlyList<PlateFormat> own = PlateFormats.Own(settings.TryGetValue(PlateModule.OwnFormatsSetting, out string? defined) ? defined : null);
        IReadOnlyList<PlateFormat> catalogue = own.Count == 0 ? formats : [.. formats, .. own.Where(format => formats.All(other => other.Id != format.Id))];
        return PlateFormats.Enabled(catalogue, settings.TryGetValue(PlateModule.FormatsSetting, out string? text) ? text : null);
    }

    /// <summary>
    /// The plate of the track among those found: the cut-out is twice the track's box, so it may show a neighbour's plate, the camera's
    /// clock beside the car, or gravel or paint the detector takes for one. A plate can be the track's only when it lies on the car: its
    /// centre inside the track's reach (<paramref name="reach"/>, else the target) widened by <see cref="CentreMargin"/>, and at least
    /// <see cref="MinOverlapShare"/> of it on the reach widened by <see cref="TargetMargin"/>. Of those, one centred in the target comes
    /// first, then the one overlapping the target most, the highest score within each. None when no plate lies there. Without a target,
    /// the highest score.
    /// </summary>
    /// <param name="reach">
    /// Where the track may be over the frame's time slack (<see cref="Tier2Frame.Reach"/>): a fast car's plate lies ahead of the sub-stream
    /// box. It always holds the target, so for a still car it is the target. Null: the target alone.
    /// </param>
    public static PlateBox? Pick(IReadOnlyList<PlateBox> plates, PixelRect? target, PixelRect? reach = null)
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

        PixelRect on = reach ?? box;
        PixelRect centre = Widened(on, CentreMargin), wide = Widened(on, TargetMargin);
        PlateBox[] near = [.. plates.Where(plate => Inside(plate.Rect, centre) && Share(plate.Rect, wide) >= MinOverlapShare)];
        return near.Length == 0
            ? null
            : near
                .OrderByDescending(plate => Inside(plate.Rect, box))
                .ThenByDescending(plate => Overlap(plate.Rect, box))
                .ThenByDescending(plate => plate.Score)
                .First();
    }

    /// <summary>
    /// The junk guard of a read that fits no format: at least <see cref="MinCharacters"/> characters, no one character more than
    /// <see cref="MaxRepeatedShare"/> of them, and a letter in it that looks like no digit (<see cref="DigitLike"/>) unless a format of
    /// <paramref name="enabled"/> allows a plate of digits only (<see cref="PlateFormat.AllowsDigitsOnly"/>): the camera's date and clock
    /// beside a car read as digits alone, or with a digit misread as its look-alike letter (a clock's 2027-08 read as 2O27OB). A read that fails is
    /// dropped before the vote and never stored. A read that fits a format is never put to it: the format is the far better test of a plate.
    /// </summary>
    /// <param name="enabled">The formats the job enables.</param>
    public static bool Plausible(string text, IReadOnlyList<PlateFormat> enabled)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(enabled);
        return text.Length >= MinCharacters
            && text.GroupBy(character => character).Max(group => group.Count()) <= text.Length * MaxRepeatedShare
            && (text.Any(character => char.IsLetter(character) && !DigitLike.Contains(character)) || enabled.Any(format => format.AllowsDigitsOnly));
    }

    /// <summary>
    /// The letters the reader gives for a digit of on-screen text, counted as digits by the junk guard (<see cref="Plausible"/>): B for 8
    /// and O for 0. Only these two: measured on real footage, they turned the clock's reads into digits only. Folding D, Q, I or L as well
    /// caught no more on-screen text and made more misread real plates digits only; Z, S, G and T made several real plates digits only
    /// for each piece of on-screen text they caught.
    /// </summary>
    public const string DigitLike = "BO";

    /// <summary>
    /// Whether a job's frames back a read that fits no format: at least <see cref="UnfittedMinFrames"/> of them read a box the detector
    /// scored <see cref="UnfittedMinScore"/> or more, as <paramref name="text"/> within <see cref="UnfittedTolerance"/> characters. A plate
    /// is read again frame after frame; lettering on a car (a taxi's door, a jacket's print) or a sign is read once as a plate and then
    /// as something else, or by a box the detector doubts. A read that fits a format is never put to it.
    /// </summary>
    /// <param name="frames">Each of the job's frames' read and its box's detector score.</param>
    public static bool Supported(string text, IEnumerable<(string Text, double Score)> frames)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(frames);
        return frames.Count(frame => frame.Score >= UnfittedMinScore && Distance(frame.Text, text) <= UnfittedTolerance) >= UnfittedMinFrames;
    }

    /// <summary>
    /// The levelled read (<see cref="IPlateReader.ReadLevelled"/>) when it is the one to keep: it fits a format and the plain read fits
    /// none; null to keep the plain read. A plain read that fits always stays, even against a surer levelled fit: a right plain fit lost
    /// to a wrong levelled one that was surer, and a wrong fitted read can alert. Measured on a month of one camera's crops (129 tracks), it read 4 more plates exactly and fitted 8 more, 4 of them wrongly, so such a read is stored unsure (<see cref="PlateModule.UnsureKey"/>): kept, searchable and shown, never alerting.
    /// </summary>
    public static PlateDecoded? Levelled(PlateDecoded plain, PlateDecoded levelled)
    {
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(levelled);
        return levelled.Format is not null && plain.Format is null ? levelled : null;
    }

    /// <summary>
    /// The least <see cref="PlateDecoder.Incomplete"/> of a fitted read that is read again wide (<see cref="IPlateReader.ReadWide"/>). Measured
    /// on real plate crops, 0.02 passed no exact read and caught the cut ones; most plates are read once.
    /// </summary>
    public const double CutSuspected = 0.02;

    /// <summary>
    /// Which read to keep after a wide re-read, and whether it is unsure:
    /// <list type="bullet">
    /// <item>the wide read fits and the kept one fits nothing: the wide read, unsure, since only a crop wider than the box fitted it;</item>
    /// <item>the wide read is the kept one with one more character after it (the region's cut digit), in the same format: the wide read,
    /// sure, so it can alert; unsure when the reader was less sure of the extra character than <paramref name="extraLeast"/>
    /// (<c>plates.min_confidence</c>). Measured on one camera's crops, the 4 such reads were all right, their extra characters at 0.51
    /// to 0.89; with a tenth of each box cut off, the one wrong one's was at 0.51;</item>
    /// <item>the two fit but read otherwise: the kept one, unsure;</item>
    /// <item>otherwise (the same read, a wide read cut shorter, or one that fits nothing): the kept one, as it was.</item>
    /// </list>
    /// Measured on a month of one camera's crops (66 known tracks), it read 3 more plates exactly, all sure, and 3 fewer wrongly sure; with a
    /// tenth of each box cut off, 3 more exactly and 5 fewer wrongly sure. The longer read stored unsure instead read no fewer wrongly
    /// sure and 3 fewer sure. Pure.
    /// </summary>
    /// <param name="extraLeast">The least probability of a longer wide read's extra character for it to be taken sure.</param>
    public static (bool TakeWide, bool Unsure) Widened(PlateDecoded kept, PlateDecoded wide, double extraLeast = 0)
    {
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(wide);
        if (wide.Format is null)
        {
            return (false, false);
        }

        if (kept.Format is null)
        {
            return (true, true);
        }

        string plain = kept.Read.Text, wider = wide.Read.Text;
        if (wider == plain || (plain.Length > wider.Length && plain.StartsWith(wider, StringComparison.Ordinal)))
        {
            return (false, false);
        }

        // Only the kept read's own format may take the longer read sure: another country's longer plate is a different read.
        return wide.Format == kept.Format && wider.Length == plain.Length + 1 && wider.StartsWith(plain, StringComparison.Ordinal)
            ? (true, wide.Read.Slots[plain.Length].Confidence < extraLeast)
            : (false, true);
    }

    /// <summary>The fewest single-character insertions, deletions and substitutions that turn one text into the other.</summary>
    private static int Distance(string a, string b)
    {
        int[] row = [.. Enumerable.Range(0, b.Length + 1)];
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }

    /// <summary>
    /// The learned place a box lies on (<see cref="Tier2Frame.Ignored"/>, an intersection over union of at least <see cref="IgnoredIoU"/>);
    /// null for none. The box is read before it is set aside: only a read that fits no enabled format is dropped on a place.
    /// </summary>
    private static Tier2Ignored? IgnoredAt(PlateBox box, Tier2Frame frame) =>
        frame.Ignored.Count == 0 ? null : frame.Ignored.FirstOrDefault(region => IoU(box.Rect, region.Rect) >= IgnoredIoU);

    /// <summary>The intersection over union of two boxes, 0 to 1.</summary>
    private static double IoU(PixelRect a, PixelRect b)
    {
        long w = Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X));
        long h = Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));
        long both = w * h;
        long union = ((long)a.Width * a.Height) + ((long)b.Width * b.Height) - both;
        return union <= 0 ? 0 : (double)both / union;
    }

    private static PixelRect Widened(PixelRect box, double margin)
    {
        int x = (int)Math.Round(box.Width * margin), y = (int)Math.Round(box.Height * margin);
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

        return Share(plate, box);
    }

    /// <summary>The share of the plate's area that lies in the box, 0 to 1, wherever its centre is.</summary>
    private static double Share(PixelRect plate, PixelRect box)
    {
        long w = Math.Max(0, Math.Min(plate.Right, box.Right) - Math.Max(plate.X, box.X));
        long h = Math.Max(0, Math.Min(plate.Bottom, box.Bottom) - Math.Max(plate.Y, box.Y));
        long area = (long)plate.Width * plate.Height;
        return area == 0 ? 0 : (double)(w * h) / area;
    }

    /// <summary>
    /// A read's value as the module stores it: <c>{"text": ..., "format": ..., "country": ...}</c>, the format's id and its country; a read
    /// that fits no format has the format <c>unknown</c> and no country. A read another reader than the job's fixed-slot one decided
    /// (<paramref name="decider"/>) names it (<c>reader</c>, <c>readerVersion</c>), and says <c>"calibrated": false</c> while that reader's
    /// gate is uncalibrated, so the UI can say so. A read some frame of which only its levelled read, its wide re-read or its look-alikes fitted, or whose wide re-read read
    /// another plate, says <c>"unsure": true</c>
    /// (<paramref name="unsure"/>, <see cref="PlateModule.UnsureKey"/>). A consensus read says how many frames were pooled into it
    /// (<paramref name="consensus"/>, <see cref="PlateModule.ConsensusKey"/>).
    /// </summary>
    public static string ValueJson(string text, PlateFormat? format, PlateDecider? decider = null, int consensus = 0, bool unsure = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = new Dictionary<string, object>(StringComparer.Ordinal) { ["text"] = text, ["format"] = format?.Id ?? PlateFormat.Unknown };
        if (format is null)
        {
            value[PlateModule.UnfittedKey] = true;
        }

        if (format is { Country.Length: > 0 })
        {
            value["country"] = format.Country;
        }

        // The format's script, so a read is shown in it (the text stays as the reader wrote it); Latin says nothing.
        if (format is not null && format.Script != "latin")
        {
            value["script"] = format.Script;
        }

        if (decider is not null)
        {
            value["reader"] = decider.Model;
            value["readerVersion"] = decider.ModelVersion;
            if (!decider.Calibrated)
            {
                value["calibrated"] = false;
            }
        }

        // Only a levelled or wide re-read or the look-alikes fitted a format, or the wide re-read read another plate: kept, but the ingest
        // holds it low, so it never alerts (Levelled, Widened).
        if (unsure)
        {
            value[PlateModule.UnsureKey] = true;
        }

        if (consensus > 0)
        {
            value[PlateModule.ConsensusKey] = consensus;
        }

        return JsonSerializer.Serialize(value);
    }

    private sealed class Models(PlateStages stages, IReadOnlyList<PlateFormat> formats) : ITier2Models
    {
        // Each finding's decoded read and its format's place in the admin's order, for the vote, and what its readers gave, for the
        // consensus: the finding is the key, so a job that fails before its end leaves nothing behind. A frame holds its fixed-slot
        // output (10 x 37 values), so a job's memory grows with its frames only.
        private readonly ConditionalWeakTable<Tier2Finding, Decoded> _reads = [];

        // The finder and the fixed-slot reader only: the reindex counts every read of another model or version as stale, so a CTC
        // reader installed for another script must not make every Russian read stale. A read the CTC reader made is recorded under them
        // too, until a finding can name its own reader.
        public string Model { get; } = stages.Finder.Model + "+" + stages.Reader.Model;

        public string ModelVersion { get; } = stages.Finder.ModelVersion + "+" + stages.Reader.ModelVersion;

        public string Device { get; } = stages.Finder.Device == stages.Reader.Device ? stages.Finder.Device : stages.Finder.Device + "+" + stages.Reader.Device;

        public IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            int least = MinHeight(frame.Settings);
            PlateBox[] found = [.. stages.Finder.Find(frame.Frame, frame.Area, cancellation).Where(box => box.Rect.Height >= least && box.Rect.Width > 0)];
            IReadOnlyList<PlateFormat> enabled = Enabled(formats, frame.Settings);
            List<PlateBox> left = [.. found];
            PlateBox plate;
            PlateDecoded decoded;
            SlotRead slot;
            PlateDecider? decider;
            bool unsure, doubted;
            while (true)
            {
                if (Pick(left, frame.Target, frame.Reach) is not { } picked)
                {
                    return [];
                }

                cancellation.ThrowIfCancellationRequested();
                plate = picked;
                PlateOutput output = stages.Reader.Read(frame.Frame, plate.Rect, cancellation);
                decoded = PlateDecoder.Decode(output, enabled);

                // Unsure: only a re-read or the look-alikes fitted it, no proof of a plate. Doubted: it fitted plainly, but the wide re-read read
                // another plate. Both are stored unsure; only the first counts as no plate on a learned place.
                unsure = false;
                doubted = false;

                // A plain read that fits no format is read again levelled when the plate is tilted (Levelled); the kept read's slots
                // are the ones the consensus pools. A plain read that fits is never read again, so a well-read plate costs nothing more.
                if (decoded.Format is null
                    && stages.Reader.ReadLevelled(frame.Frame, plate.Rect, cancellation) is { } levelled
                    && Levelled(decoded, PlateDecoder.Decode(levelled, enabled)) is { } better)
                {
                    output = levelled;
                    decoded = better;
                    unsure = true;
                }

                // A plain read that fits but whose reader saw a character after it, or that fits nothing, is read again from a crop
                // wider to its sides: the box may have cut the plate's end off (Widened). A read the reader was sure ended is read once.
                if (!unsure
                    && (decoded.Format is null || PlateDecoder.Incomplete(output, decoded) > CutSuspected)
                    && stages.Reader.ReadWide(frame.Frame, plate.Rect, cancellation) is { } wide)
                {
                    PlateDecoded wider = PlateDecoder.Decode(wide, enabled);
                    (bool take, bool doubt) = Widened(decoded, wider, MinConfidence(frame.Settings));

                    // A plain fit stays proof of a plate on a learned place, however the wide read doubts it; a fit only the wide read
                    // made is none.
                    if (decoded.Format is null)
                    {
                        unsure = doubt;
                    }
                    else
                    {
                        doubted = doubt;
                    }

                    if (take)
                    {
                        output = wide;
                        decoded = wider;
                    }
                }

                slot = new SlotRead(output, decoded.Gap, enabled);
                decider = null;
                if (decoded.Format is null && stages.SequenceReaders.Count > 0 && Sequenced(frame, plate.Rect, enabled, output.Alphabet, cancellation) is { } other)
                {
                    (decoded, decider) = other;
                }

                // Still no fit, the reader perhaps sure of 0 where the format puts O (or the other way): decoded again with the two counted
                // alike, and kept unsure (PlateDecoder.DecodeLookAlike). Its gap weighs the frame in the consensus, which tries the same.
                if (decoded.Format is null && decider is null && PlateDecoder.DecodeLookAlike(output, enabled) is { Format: not null } alike)
                {
                    decoded = alike;
                    slot = slot with { Gap = alike.Gap };
                    unsure = true;
                }

                // A box on a learned place is read first: one that fits an enabled format plainly is a real plate there (a car parked on the place),
                // kept so the control host un-learns the place. One that fits none is the on-screen text: set aside, the place reported, and
                // the rest chosen among again, so a real plate in the same frame still wins. A fit only the levelled or wide re-read made (unsure) is
                // no proof of a plate, so it counts as fitting none here.
                if ((decoded.Format is null || unsure) && IgnoredAt(plate, frame) is { } place)
                {
                    frame.IgnoredHit?.Invoke(place.Id);
                    left.Remove(plate);
                    continue;
                }

                break;
            }

            string text = decoded.Read.Text;
            if (decoded.Format is null && !Plausible(text, enabled))
            {
                return [];
            }

            var finding = new Tier2Finding(PlateModule.Kind, ValueJson(text, decoded.Format, decider, unsure: unsure || doubted), decoded.Read.Confidence, plate.Rect);
            _reads.AddOrUpdate(finding, new Decoded(decoded, decoded.Format is null ? int.MaxValue : IndexOf(enabled, decoded.Format), decider, slot, plate.Score, unsure || doubted));
            return [finding];
        }

        /// <summary>
        /// The job's answer. Its frames vote within one format: the format the most confidence went to (a tie to the admin's order), and
        /// unknown format only when no frame fitted one, so one frame that read the plate well outweighs blurred frames that fitted none.
        /// The vote is per character among that format's reads; should it make a text the format does not allow (reads of different
        /// lengths), the surest of them is taken. That is the raw record; the consensus (<see cref="Consensus"/>) follows it when there is one.
        /// </summary>
        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found)
        {
            ArgumentNullException.ThrowIfNull(found);
            var reads = new List<(int Index, Decoded Read)>();
            for (int i = 0; i < found.Count; i++)
            {
                if (_reads.TryGetValue(found[i], out Decoded? read))
                {
                    reads.Add((i, read));
                }
            }

            if (reads.Count == 0)
            {
                return [];
            }

            (int Index, Decoded Read)[] group = [.. reads
                .GroupBy(each => each.Read.Value.FormatId, StringComparer.Ordinal)
                .OrderBy(each => each.First().Read.Value.Format is null)
                .ThenByDescending(each => each.Sum(read => read.Read.Value.Read.Confidence))
                .ThenBy(each => each.First().Read.Rank)
                .First()];
            PlateFormat? format = group[0].Read.Value.Format;
            if (PlateVote.Of([.. group.Select(each => each.Read.Value.Read)]) is not { } voted || voted.Text.Length == 0)
            {
                return [];
            }

            if (format is not null && !format.Fits(voted.Text))
            {
                voted = group.MaxBy(each => each.Read.Value.Read.Confidence).Read.Value.Read;
            }

            // The picture is the one of the read that agrees with the vote and is surest; failing that, the surest read's.
            string text = voted.Text;
            (int index, Decoded chosen) = group
                .OrderByDescending(each => each.Read.Value.Read.Text == text)
                .ThenByDescending(each => each.Read.Value.Read.Confidence)
                .First();
            Tier2Conclusion? consensus = chosen.Decider is null ? Consensus(reads, index) : null;

            // Each frame passed the junk guard, yet their vote need not: frames of the camera's clock, each with one letter misread at a
            // different place, vote to digits alone. Such a vote is dropped on its own, so it never becomes the event's read or a Plates
            // row. The consensus is put to its own test (a format, else the junk guard): pooled, the same frames may fit a format, and that
            // plate is kept, alone (the ingest leads with a consensus whenever one is sent). Only when both are junk does the job conclude
            // nothing. A vote of no format must also be one the job's frames back (Supported): one frame's read of lettering is dropped.
            if (format is null && (!Plausible(text, group[0].Read.Slot.Formats) || !Supported(text, Evidence(reads))))
            {
                return consensus is null ? [] : [consensus];
            }

            // No consensus (a CTC reader's vote, or a pooled read that is junk): the job answers with its vote alone, as before the consensus,
            // and the ingest takes the vote, which has passed the junk guard above.
            var raw = new Tier2Conclusion(index, ValueJson(text, format, chosen.Decider, unsure: group.Any(each => each.Read.Unsure)), voted.Confidence);
            return consensus is null ? [raw] : [raw, consensus];
        }

        /// <summary>
        /// The consensus read: every frame's fixed-slot read pooled and decoded once (<see cref="PlateConsensus"/>), each weighed by its
        /// own fit. Never a CTC reader's: CTC reads stay on the vote until a CTC pooling is measured. It takes the vote's picture
        /// (<paramref name="picture"/>), so the job's two rows share one crop. Null when it is junk.
        /// </summary>
        private static Tier2Conclusion? Consensus(List<(int Index, Decoded Read)> reads, int picture)
        {
            if (PlateConsensus.Pool([.. reads.Select(each => (each.Read.Slot.Output, each.Read.Slot.Gap))]) is not { } pooled)
            {
                return null;
            }

            // The formats of the job's settings, which every frame carries alike.
            IReadOnlyList<PlateFormat> enabled = reads[^1].Read.Slot.Formats;
            PlateDecoded decoded = PlateDecoder.Decode(pooled.Output, enabled);
            bool alike = false;
            if (decoded.Format is null && PlateDecoder.DecodeLookAlike(pooled.Output, enabled) is { Format: not null } fitted)
            {
                decoded = fitted;
                alike = true;
            }

            string text = decoded.Read.Text;
            if (text.Length == 0 || (decoded.Format is null && (!Plausible(text, enabled) || !Supported(text, Evidence(reads)))))
            {
                return null;
            }

            return new Tier2Conclusion(picture, ValueJson(text, decoded.Format, consensus: pooled.Frames, unsure: alike || reads.Any(each => each.Read.Unsure)), decoded.Read.Confidence);
        }

        /// <summary>
        /// A read the fixed-slot reader fitted to no format, read again by the CTC reader of each enabled format it cannot read
        /// (<see cref="PlateReaders"/>), in the readers' order: the first fit through its reader's gate, or null. A format the fixed-slot
        /// reader reads is never decoded here, so its reads stay exactly as they were (Russia's, read by cct-xs-v2).
        /// </summary>
        private (PlateDecoded Decoded, PlateDecider Decider)? Sequenced(Tier2Frame frame, PixelRect plate, IReadOnlyList<PlateFormat> enabled, string slotAlphabet, CancellationToken cancellation)
        {
            IReadOnlyList<IPlateSequenceReader> readers = stages.SequenceReaders;
            string[] alphabets = [.. readers.Select(reader => reader.Alphabet)];
            ILookup<int?, PlateFormat> byReader = enabled.ToLookup(format => PlateReaders.ReaderFor(format, slotAlphabet, alphabets));
            for (int i = 0; i < readers.Count; i++)
            {
                PlateFormat[] formats = [.. byReader[i]];
                if (formats.Length == 0)
                {
                    continue;
                }

                cancellation.ThrowIfCancellationRequested();
                PlateDecoded decoded = PlateDecoder.DecodeSequence(readers[i].Read(frame.Frame, plate, cancellation), formats, readers[i].Gate);
                if (decoded.Format is not null)
                {
                    return (decoded, new PlateDecider(readers[i].Model, readers[i].ModelVersion, readers[i].Calibrated));
                }
            }

            return null;
        }

        private static int IndexOf(IReadOnlyList<PlateFormat> enabled, PlateFormat format)
        {
            for (int i = 0; i < enabled.Count; i++)
            {
                if (enabled[i].Id == format.Id)
                {
                    return i;
                }
            }

            return int.MaxValue;
        }

        public void Dispose()
        {
            stages.Finder.Dispose();
            stages.Reader.Dispose();
            foreach (IPlateSequenceReader reader in stages.SequenceReaders)
            {
                reader.Dispose();
            }
        }

        /// <summary>Each frame's read and its box's detector score, for <see cref="Supported"/>.</summary>
        private static IEnumerable<(string Text, double Score)> Evidence(List<(int Index, Decoded Read)> reads) =>
            reads.Select(each => (each.Read.Value.Read.Text, each.Read.Score));

        /// <summary>
        /// A frame's decoded read, its format's place in the admin's order (unknown last), its fixed-slot read, and the detector's score of
        /// the box it read.
        /// </summary>
        private sealed record Decoded(PlateDecoded Value, int Rank, PlateDecider? Decider, SlotRead Slot, double Score, bool Unsure);

        /// <summary>A frame's fixed-slot output, its gap to the formats, and the formats the job enables.</summary>
        private sealed record SlotRead(PlateOutput Output, double Gap, IReadOnlyList<PlateFormat> Formats);
    }
}
