using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The licence-plate module's tier-2 family (1f Task 11): in each frame's cut-out the plate detector finds the plates, the track's own
/// (<see cref="Pick"/>) of those at least <c>plates.min_height</c> high is read by the fixed-slot OCR and decoded into the best-fitting of
/// the formats <c>plates.formats</c> enables (<see cref="PlateDecoder"/>); a read that fits none of them is read again by the CTC reader
/// of an enabled format of another script, when one is loaded (<see cref="PlateReaders"/>). A read that fits none is kept as unknown format, unless it is
/// junk (<see cref="Plausible"/>), with a confidence below any <c>plates.min_confidence</c> (<see cref="UnknownFormatConfidence"/>), so it is
/// stored and searchable but never alerts. Once the job's frames are run its reads are voted per character (<see cref="PlateVote"/>)
/// within one format into the read kept as the job's raw record, carrying the picture of the frame that read it best; and the frames of
/// the reader of that format are pooled and decoded once (<see cref="PlateConsensus"/>) into the consensus read, marked with how many
/// frames went into it (<see cref="PlateModule.ConsensusKey"/>), which the track's event, its lists and its alerts follow. A plate below the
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
    /// How much the track's box is widened on each side, as a share of its size, for a plate to count as lying on it: the sub-stream
    /// box mapped onto the main picture is a little off, more so for a moving car.
    /// </summary>
    public const double TargetMargin = 0.25;

    /// <summary>The fewest characters an unknown-format read must have to be kept (<see cref="Plausible"/>).</summary>
    public const int MinCharacters = 4;

    /// <summary>
    /// The largest share of an unknown-format read one character may take (<see cref="Plausible"/>): gravel and car paint read as one
    /// digit over and over. 0.7, not lower: a prized plate of nine may hold one digit six times (two thirds).
    /// </summary>
    public const double MaxRepeatedShare = 0.7;

    /// <summary>
    /// The highest confidence an unknown-format read is given: below 0.5, the least <c>plates.min_confidence</c> there is, so the ingest
    /// marks it low whatever the setting. It is stored, shown and searchable, never offered to an alert as a sure read.
    /// </summary>
    public const double UnknownFormatConfidence = 0.49;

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
    /// The junk guard of a read that fits no format: at least <see cref="MinCharacters"/> characters, and no one character more than
    /// <see cref="MaxRepeatedShare"/> of them. A read that fails is dropped before the vote and never stored. A read that fits a format
    /// is never put to it: the format is the far better test of a plate.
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

    /// <summary>
    /// A read's value as the module stores it: <c>{"text": ..., "format": ..., "country": ...}</c>, the format's id and its country; a read
    /// that fits no format has the format <c>unknown</c> and no country. A read another reader than the job's fixed-slot one decided
    /// (<paramref name="decider"/>) names it (<c>reader</c>, <c>readerVersion</c>), and says <c>"calibrated": false</c> while that reader's
    /// gate is uncalibrated, so the UI can say so. A consensus read says how many frames were pooled into it (<paramref name="consensus"/>,
    /// <see cref="PlateModule.ConsensusKey"/>).
    /// </summary>
    public static string ValueJson(string text, PlateFormat? format, PlateDecider? decider = null, int consensus = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = new Dictionary<string, object>(StringComparer.Ordinal) { ["text"] = text, ["format"] = format?.Id ?? PlateFormat.Unknown };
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

        if (consensus > 0)
        {
            value[PlateModule.ConsensusKey] = consensus;
        }

        return JsonSerializer.Serialize(value);
    }

    /// <summary>
    /// A decoded read's confidence as stored: its own, held below any confidence setting when it fits no format. A read of an
    /// uncalibrated reader keeps its own (the truth); its value's <c>"calibrated": false</c> keeps it from every list match and notice.
    /// </summary>
    private static double Stored(PlateDecoded decoded, double confidence) =>
        decoded.Format is null ? Math.Min(confidence, UnknownFormatConfidence) : confidence;

    private sealed class Models(PlateStages stages, IReadOnlyList<PlateFormat> formats) : ITier2Models
    {
        // Each finding's decoded read and its format's place in the admin's order, for the vote, and what its readers gave, for the
        // consensus: the finding is the key, so a job that fails before its end leaves nothing behind. A frame holds its fixed-slot
        // output (10 x 37 values) and the CTC reads made of it (one per reader tried), so a job's memory grows with its frames only.
        private readonly ConditionalWeakTable<Tier2Finding, Decoded> _reads = [];

        // The finder and the fixed-slot reader only: the reindex counts every read of another model or version as stale (D15), so a CTC
        // reader installed for another script must not make every Russian read stale. A read the CTC reader made is recorded under them
        // too, until a finding can name its own reader.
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
            IReadOnlyList<PlateFormat> enabled = Enabled(formats, frame.Settings);
            PlateOutput output = stages.Reader.Read(frame.Frame, plate.Rect, cancellation);
            PlateDecoded decoded = PlateDecoder.Decode(output, enabled);
            var slot = new SlotRead(output, decoded.Gap, enabled);
            PlateDecider? decider = null;
            List<SequenceRead> sequences = [];
            if (decoded.Format is null && stages.SequenceReaders.Count > 0 && Sequenced(frame, plate.Rect, enabled, output.Alphabet, sequences, cancellation) is { } other)
            {
                (decoded, decider) = other;
            }

            string text = decoded.Read.Text;
            if (decoded.Format is null && !Plausible(text))
            {
                return [];
            }

            var finding = new Tier2Finding(PlateModule.Kind, ValueJson(text, decoded.Format, decider), Stored(decoded, decoded.Read.Confidence), plate.Rect);
            _reads.AddOrUpdate(finding, new Decoded(decoded, decoded.Format is null ? int.MaxValue : IndexOf(enabled, decoded.Format), decider, slot, sequences));
            return [finding];
        }

        /// <summary>
        /// The job's answer. Its frames vote within one format: the format the most confidence went to (a tie to the admin's order), and
        /// unknown format only when no frame fitted one, so one frame that read the plate well outweighs blurred frames that fitted none.
        /// The vote is per character among that format's reads; should it make a text the format does not allow (reads of different
        /// lengths), the surest of them is taken.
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
            var raw = new Tier2Conclusion(index, ValueJson(text, format, chosen.Decider), Stored(chosen.Value, voted.Confidence));
            return Consensus(reads, group[0].Read.Decider, unknown: format is null) is { } consensus ? [raw, consensus] : [raw];
        }

        /// <summary>
        /// The consensus read: the frames of the reader of the voted format pooled and decoded once (<see cref="PlateConsensus"/>), one
        /// reader's frames only, never a fixed-slot reader's with a CTC reader's. The fixed-slot reader's are all of the job's frames,
        /// each weighed by its own fit; a CTC reader's, the frames it read. When no frame fitted a format, the readers are tried in the
        /// order a frame tries them, the first pooled read that fits winning, else the fixed-slot reader's own as unknown format. Its
        /// picture is the surest pooled frame whose own read is its text, else the surest pooled frame. Null when it is junk.
        /// </summary>
        private static Tier2Conclusion? Consensus(List<(int Index, Decoded Read)> reads, PlateDecider? decider, bool unknown)
        {
            Pooled? chosen = decider is null ? Slots(reads) : Sequences(reads, decider);
            if (unknown && chosen?.Decoded.Format is null)
            {
                foreach (PlateDecider reader in reads.SelectMany(each => each.Read.Sequences).Select(each => each.Decider).Distinct())
                {
                    if (Sequences(reads, reader) is { Decoded.Format: not null } fitted)
                    {
                        chosen = fitted;
                        break;
                    }
                }
            }

            if (chosen is null || chosen.Decoded.Read.Text is not { Length: > 0 } text || (chosen.Decoded.Format is null && !Plausible(text)))
            {
                return null;
            }

            int index = chosen.Frames
                .OrderByDescending(at => reads[at].Read.Value.Read.Text == text)
                .ThenByDescending(at => reads[at].Read.Value.Read.Confidence)
                .Select(at => reads[at].Index)
                .First();
            return new Tier2Conclusion(index, ValueJson(text, chosen.Decoded.Format, chosen.Decider, chosen.Frames.Count), Stored(chosen.Decoded, chosen.Decoded.Read.Confidence));
        }

        /// <summary>The fixed-slot reader's frames pooled, through the formats the job enables.</summary>
        private static Pooled? Slots(List<(int Index, Decoded Read)> reads)
        {
            if (PlateConsensus.Pool([.. reads.Select(each => (each.Read.Slot.Output, each.Read.Slot.Gap))]) is not { } pooled)
            {
                return null;
            }

            PlateOutput shape = pooled.Output;
            int[] frames = [.. Enumerable.Range(0, reads.Count).Where(i => reads[i].Read.Slot.Output is var output
                && output.Slots == shape.Slots && output.Pad == shape.Pad && output.Alphabet == shape.Alphabet)];
            return new Pooled(PlateDecoder.Decode(shape, reads[frames[^1]].Read.Slot.Formats), null, frames);
        }

        /// <summary>One CTC reader's frames pooled, through its formats and its gate.</summary>
        private static Pooled? Sequences(List<(int Index, Decoded Read)> reads, PlateDecider decider)
        {
            var mine = new List<(int At, SequenceRead Read)>();
            for (int i = 0; i < reads.Count; i++)
            {
                if (reads[i].Read.Sequences.FirstOrDefault(each => each.Decider == decider) is { } read)
                {
                    mine.Add((i, read));
                }
            }

            if (PlateConsensus.PoolSequences([.. mine.Select(each => (each.Read.Sequence, each.Read.Gap))]) is not { } pooled)
            {
                return null;
            }

            PlateSequence shape = pooled.Sequence;
            (int At, SequenceRead Read)[] used = [.. mine.Where(each => each.Read.Sequence.Frames == shape.Frames && each.Read.Sequence.Alphabet == shape.Alphabet)];
            PlateDecoded decoded = PlateDecoder.DecodeSequence(shape, used[^1].Read.Formats, used[^1].Read.Gate);
            return new Pooled(decoded, decoded.Format is null ? null : decider, [.. used.Select(each => each.At)]);
        }

        /// <summary>
        /// A read the fixed-slot reader fitted to no format, read again by the CTC reader of each enabled format it cannot read
        /// (<see cref="PlateReaders"/>), in the readers' order: the first fit through its reader's gate, or null. A format the fixed-slot
        /// reader reads is never decoded here, so its reads stay exactly as they were (Russia's, read by cct-xs-v2).
        /// </summary>
        private (PlateDecoded Decoded, PlateDecider Decider)? Sequenced(Tier2Frame frame, PixelRect plate, IReadOnlyList<PlateFormat> enabled, string slotAlphabet,
            List<SequenceRead> read, CancellationToken cancellation)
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
                PlateSequence sequence = readers[i].Read(frame.Frame, plate, cancellation);
                PlateDecoded decoded = PlateDecoder.DecodeSequence(sequence, formats, readers[i].Gate);
                var decider = new PlateDecider(readers[i].Model, readers[i].ModelVersion, readers[i].Calibrated);
                read.Add(new SequenceRead(decider, sequence, decoded.Gap, formats, readers[i].Gate));
                if (decoded.Format is not null)
                {
                    return (decoded, decider);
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

        /// <summary>
        /// A frame's decoded read, its format's place in the admin's order (unknown last), its fixed-slot read and the CTC reads made of it.
        /// </summary>
        private sealed record Decoded(PlateDecoded Value, int Rank, PlateDecider? Decider, SlotRead Slot, IReadOnlyList<SequenceRead> Sequences);

        /// <summary>A frame's fixed-slot output, its gap to the formats, and the formats the job enables.</summary>
        private sealed record SlotRead(PlateOutput Output, double Gap, IReadOnlyList<PlateFormat> Formats);

        /// <summary>A frame's read by one CTC reader, its gap to that reader's formats, those formats and the reader's gate.</summary>
        private sealed record SequenceRead(PlateDecider Decider, PlateSequence Sequence, double Gap, PlateFormat[] Formats, double Gate);

        /// <summary>A consensus: the pooled decode, the CTC reader that decided it (null for the fixed-slot one), and the reads pooled, by place.</summary>
        private sealed record Pooled(PlateDecoded Decoded, PlateDecider? Decider, IReadOnlyList<int> Frames);
    }
}
