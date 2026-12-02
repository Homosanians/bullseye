using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The plate family's consensus conclusion (the plate consensus comparison's integration sketch, 2026-11-16): beside the voted read, kept as
/// the raw record, a job answers with the read its frames make when pooled, marked with how many frames went into it. One reader's frames
/// only. Invented formats and texts.
/// </summary>
public sealed class PlateConsensusFamilyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 9, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<PlateFormat> Formats = [.. PlateConsensusTests.Region, PlateConsensusTests.Cyrillic];

    [Fact]
    public void A_track_whose_frames_drop_the_region_s_last_digit_comes_out_right_by_consensus_and_the_voted_read_is_kept()
    {
        using ITier2Models models = Family([PlateConsensusTests.Right(0.8), PlateConsensusTests.Dropped(), PlateConsensusTests.Dropped()]).Load(default);
        List<Tier2Finding> found = Run(models, 3);

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.Equal(2, concluded.Count);
        // The voted read, as today: the surer frames dropped the digit, so the vote does too. It drives nothing now.
        Assert.Equal("""{"text":"Q12W34","format":"zz-car","country":"ZZ"}""", concluded[0].ValueJson);

        // The consensus: the whole plate, from all three frames, at its own confidence, sharing the vote's picture (one crop a job).
        Assert.Equal("""{"text":"Q12W345","format":"zz-car","country":"ZZ","consensus":3}""", concluded[1].ValueJson);
        Assert.Equal(concluded[0].Finding, concluded[1].Finding);
        Assert.InRange(concluded[1].Confidence, 0.5, 1);
    }

    [Fact]
    public void One_frame_concludes_as_its_own_read_and_as_a_consensus_of_one()
    {
        using ITier2Models models = Family([PlateConsensusTests.Right(0.8)]).Load(default);
        Tier2Finding finding = Assert.Single(Run(models, 1));

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude([finding]);

        Assert.Equal(finding.ValueJson, concluded[0].ValueJson);
        Assert.Equal(1, Consensus(concluded[1]));
        Assert.Equal(finding.Confidence, concluded[1].Confidence, 4);
    }

    [Fact]
    public void A_fixed_slot_consensus_pools_no_ctc_read()
    {
        // Two frames the fixed-slot reader fits, one only the CTC reader fits: the fixed-slot format wins the vote, and its consensus is
        // the fixed-slot reader's frames' (the CTC frame's fixed-slot read counted for nearly nothing), never its CTC read.
        var ctc = new SequenceReader([PlateConsensusTests.Spoken("ж12я", 0.95)]);
        PlateOutput unfit = PlateConsensusTests.Output([('5', 0.9), ('5', 0.9), ('5', 0.9), ('1', 0.9)]);
        using ITier2Models models = Family([PlateConsensusTests.Right(0.9), unfit, PlateConsensusTests.Right(0.9)], ctc).Load(default);
        List<Tier2Finding> found = Run(models, 3);
        Assert.Contains(found, finding => finding.ValueJson.Contains("zc-car", StringComparison.Ordinal));

        Tier2Conclusion consensus = models.Conclude(found)[1];

        Assert.Equal("""{"text":"Q12W345","format":"zz-car","country":"ZZ","consensus":3}""", consensus.ValueJson);
    }

    [Fact]
    public void A_ctc_reader_s_vote_has_no_consensus_and_stays_on_the_vote()
    {
        // The CTC reader's format wins the vote: CTC pooling is not measured, so the job answers with the vote alone, named as its reader's.
        var ctc = new SequenceReader([PlateConsensusTests.Spoken("ж12я", 0.95), PlateConsensusTests.Spoken("ж12я", 0.9)]);
        PlateOutput unfit = PlateConsensusTests.Output([('5', 0.9), ('5', 0.9), ('5', 0.9), ('1', 0.9)]);
        using ITier2Models models = Family([unfit, unfit, PlateConsensusTests.Right(0.6)], ctc).Load(default);
        List<Tier2Finding> found = Run(models, 3);

        Tier2Conclusion voted = Assert.Single(models.Conclude(found));

        using JsonDocument value = JsonDocument.Parse(voted.ValueJson);
        Assert.Equal("Ж12Я", value.RootElement.GetProperty("text").GetString());
        Assert.Equal("invented-ctc", value.RootElement.GetProperty("reader").GetString());
        Assert.False(value.RootElement.TryGetProperty(PlateModule.ConsensusKey, out _));
    }

    [Fact]
    public void An_unknown_format_read_keeps_its_own_confidence()
    {
        // No clamp: the value's "format": "unknown" has the ingest mark it low, whatever its confidence.
        // A letter in it: a read of digits only is junk under these formats (A_consensus_of_digits_only_is_junk).
        PlateOutput unfit = PlateConsensusTests.Output([('5', 0.9), ('1', 0.9), ('2', 0.9), ('3', 0.9), ('K', 0.9)]);
        // Two frames: a read of no format one frame made is not kept (A_read_of_no_format_one_frame_made_is_not_kept).
        using ITier2Models models = Family([unfit, unfit]).Load(default);
        List<Tier2Finding> found = Run(models, 2);
        Tier2Finding finding = found[0];

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.Contains("\"format\":\"unknown\"", finding.ValueJson, StringComparison.Ordinal);
        Assert.Equal(0.9, finding.Confidence, 4);
        Assert.Equal(2, concluded.Count);
        Assert.All(concluded, conclusion => Assert.Equal(0.9, conclusion.Confidence, 2));
    }

    [Fact]
    public void An_unknown_format_read_one_frame_made_concludes_neither_a_vote_nor_a_consensus()
    {
        // The consensus of no format is put to the same test as the vote: one frame backs neither.
        PlateOutput unfit = PlateConsensusTests.Output([('5', 0.9), ('1', 0.9), ('2', 0.9), ('3', 0.9), ('K', 0.9)]);
        using ITier2Models models = Family([unfit]).Load(default);
        Tier2Finding finding = Assert.Single(Run(models, 1));

        Assert.Empty(models.Conclude([finding]));
    }

    [Fact]
    public void A_consensus_of_digits_only_is_junk()
    {
        // Each frame holds one letter, at a different place, so each is kept; pooled, the digits outvote every letter, and a read of digits
        // only is a clock under formats that allow no plate of digits only. The vote is put to the same test, so the job concludes nothing:
        // neither row could become the event's read or a Plates row.
        const string Digits = "2026112";
        PlateOutput Lettered(int at) => PlateConsensusTests.Output([.. Digits.Select((character, i) => (i == at ? 'K' : character, 0.9))]);
        using ITier2Models models = Family([Lettered(0), Lettered(1), Lettered(2)]).Load(default);
        List<Tier2Finding> found = Run(models, 3);
        Assert.Equal(3, found.Count);

        Assert.Empty(models.Conclude(found));
    }

    [Fact]
    public void A_consensus_that_fits_a_format_is_kept_when_the_unfitted_vote_is_junk()
    {
        // An invented Russian-format plate, A123BC77, whose letter places each frame doubts: a decoy digit on top at 0.5, the letter at
        // 0.4. Each frame also misreads one letter place, a different one, as a sure Q (no Russian letter), so no frame fits the format,
        // each holds a letter, and their vote is digits only (41235677): junk. Pooled, the Q is outvoted and the letters lead, so the
        // consensus fits Russia's car format and must be kept as the job's read; the vote row is dropped.
        (char Top, double Sure, char Second, double AlsoSure)[] Doubted(int sure) =>
        [
            sure == 0 ? ('Q', 0.9, 'A', 0.01) : ('4', 0.5, 'A', 0.4),
            ('1', 0.9, '_', 0), ('2', 0.9, '_', 0), ('3', 0.9, '_', 0),
            sure == 4 ? ('Q', 0.9, 'B', 0.01) : ('5', 0.5, 'B', 0.4),
            sure == 5 ? ('Q', 0.9, 'C', 0.01) : ('6', 0.5, 'C', 0.4),
            ('7', 0.9, '_', 0), ('7', 0.9, '_', 0),
        ];
        PlateOutput[] frames = [Slots(Doubted(0)), Slots(Doubted(4)), Slots(Doubted(5))];
        using ITier2Models models = new PlateTier2Family(_ => new PlateStages(new Finder(), new Reader(frames)), PlateFormats.Builtin).Load(default);
        List<Tier2Finding> found = Run(models, 3, """["ru-car"]""");
        Assert.Equal(3, found.Count);
        Assert.All(found, finding => Assert.Contains("\"format\":\"unknown\"", finding.ValueJson, StringComparison.Ordinal));

        Tier2Conclusion consensus = Assert.Single(models.Conclude(found));

        Assert.Contains("\"text\":\"A123BC77\",\"format\":\"ru-car\"", consensus.ValueJson, StringComparison.Ordinal);
        Assert.Equal(3, Consensus(consensus));
    }

    [Fact]
    public void An_unfitted_vote_of_a_lettered_read_is_kept()
    {
        // The same frames, but the letter at one place in all of them: the vote and the pool hold it, so both rows stay.
        PlateOutput lettered = PlateConsensusTests.Output([.. "2026K12".Select(character => (character, 0.9))]);
        using ITier2Models models = Family([lettered, lettered, lettered]).Load(default);
        List<Tier2Finding> found = Run(models, 3);

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.Equal(2, concluded.Count);
        Assert.Contains("\"text\":\"2026K12\",\"format\":\"unknown\"", concluded[0].ValueJson, StringComparison.Ordinal);
        Assert.Equal(3, Consensus(concluded[1]));
    }

    [Fact]
    public void A_job_with_no_reads_concludes_nothing()
    {
        using ITier2Models models = Family([PlateConsensusTests.Right(0.8)]).Load(default);

        Assert.Empty(models.Conclude([]));
    }

    private static int Consensus(Tier2Conclusion conclusion)
    {
        using JsonDocument value = JsonDocument.Parse(conclusion.ValueJson);
        return value.RootElement.GetProperty(PlateModule.ConsensusKey).GetInt32();
    }

    /// <summary>
    /// A fixed-slot output of ten slots: each given slot its top character, and a second one when its probability is above 0, the rest
    /// spread evenly; the slots after them the pad at 0.99.
    /// </summary>
    private static PlateOutput Slots((char Top, double Sure, char Second, double AlsoSure)[] slots)
    {
        const string Alphabet = Bullseye.Ai.Testing.FakePlateFamily.Alphabet;
        const int Count = 10;
        float[] probabilities = new float[Count * Alphabet.Length];
        for (int s = 0; s < Count; s++)
        {
            (char top, double sure, char second, double alsoSure) = s < slots.Length ? slots[s] : ('_', 0.99, '_', 0);
            int a = Alphabet.IndexOf(top, StringComparison.Ordinal), b = alsoSure > 0 ? Alphabet.IndexOf(second, StringComparison.Ordinal) : -1;
            double rest = (1 - sure - alsoSure) / (Alphabet.Length - (b >= 0 ? 2 : 1));
            for (int c = 0; c < Alphabet.Length; c++)
            {
                probabilities[(s * Alphabet.Length) + c] = (float)(c == a ? sure : c == b ? alsoSure : rest);
            }
        }

        return new PlateOutput(Alphabet, Alphabet[^1], Count, probabilities);
    }

    private static List<Tier2Finding> Run(ITier2Models models, int frames, string formats = """["zz-car", "zc-car"]""")
    {
        List<Tier2Finding> found = [];
        for (int i = 0; i < frames; i++)
        {
            found.AddRange(models.Run(Frame(formats), default));
        }

        return found;
    }

    private static PlateTier2Family Family(IReadOnlyList<PlateOutput> reads, IPlateSequenceReader? sequence = null) =>
        new(_ => new PlateStages(new Finder(), new Reader(reads)) { SequenceReaders = sequence is null ? [] : [sequence] }, Formats);

    private static Tier2Frame Frame(string formats = """["zz-car", "zc-car"]""")
    {
        const int Width = 640, Height = 480;
        var frame = new DecodedFrame(T0, Width, Height, new byte[Width * Height * 3], new GreyPlane(160, 120, new byte[160 * 120]));
        var settings = new Dictionary<string, string> { [SettingPaths.PlateFormats] = formats };
        return new Tier2Frame(frame, new CutOutArea(new PixelRect(0, 0, Width, Height), 0.6f), T0) { Settings = settings };
    }

    private sealed class Finder : IPlateFinder
    {
        public string Model => "finder";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation) => [new PlateBox(new PixelRect(200, 200, 160, 40), 0.9)];

        public void Dispose()
        {
        }
    }

    /// <summary>A fixed-slot reader giving its outputs in turn.</summary>
    private sealed class Reader(IReadOnlyList<PlateOutput> reads) : IPlateReader
    {
        private int _next;

        public string Model => "fake-plate-ocr";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => reads[_next++ % reads.Count];

        public void Dispose()
        {
        }
    }

    /// <summary>An invented, uncalibrated CTC reader giving its reads in turn.</summary>
    private sealed class SequenceReader(IReadOnlyList<PlateSequence> reads) : IPlateSequenceReader
    {
        private int _next;

        public string Model => "invented-ctc";

        public string ModelVersion => "1";

        public string Alphabet => PlateConsensusTests.SequenceAlphabet;

        public double Gate => 0.1;

        public bool Calibrated => false;

        public PlateSequence Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => reads[_next++ % reads.Count];

        public void Dispose()
        {
        }
    }
}
