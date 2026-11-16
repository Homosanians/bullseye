using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Which reader reads which format (Russia and full Cyrillic first): the fixed-slot reader every format it can read,
/// a CTC reader of its script a format with letters outside it. Synthetic texts only.
/// </summary>
public sealed class PlateReaderChoiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 9, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<ModelEntry> Catalogue { get; } =
        PlateModelFiles.Entries(Path.GetDirectoryName(SolutionFiles.File("src/Bullseye.Ai.Inference/models.json"))!);

    private static ModelEntry Slots => Catalogue.Single(entry => entry.Name == PlateOcrFamily.CalibratedModel);

    private static ModelEntry Cyrillic => Catalogue.Single(entry => entry.Family == PlateCtcFamily.Name);

    [Fact]
    public void The_catalogue_s_cyrillic_reader_carries_what_its_family_needs()
    {
        ModelEntry entry = Cyrillic;

        Assert.Equal("easyocr-cyrillic-g2", entry.Name);
        Assert.Equal(PlateModule.ReadTask, entry.Task);
        Assert.Matches("^[0-9a-f]{64}$", entry.Sha256);
        Assert.Equal(64, entry.InputHeight);
        Assert.Equal(PlateCtcFamily.Grey, entry.ChannelOrder);
        Assert.Equal(PlateCtcFamily.LeftToRight, entry.TextOrder);
        Assert.Equal(0.1, entry.Gate);
        Assert.Equal([0.5f], entry.Mean!);
        Assert.Equal([0.5f], entry.Std!);

        // Its dictionary: the classes after the blank, each once (EasyOCR gen-2 cyrillic: 207, so 208 outputs).
        Assert.Equal(207, entry.Alphabet!.Length);
        Assert.Equal(entry.Alphabet.Length, entry.Alphabet.Distinct().Count());
        Assert.False(string.IsNullOrWhiteSpace(entry.Licence));
        PlateCtcFamily.Check(entry);
    }

    [Fact]
    public void Every_format_the_fixed_slot_reader_reads_stays_with_it()
    {
        IReadOnlyList<string> sequences = [Cyrillic.Alphabet!];
        string slots = Slots.Alphabet!;

        // Russia's and the other Cyrillic countries' formats are written in the Latin twins: cct-xs-v2 reads them as it does today.
        foreach (string id in new[] { "ru-car", "ua-car", "bg-car", "by-car", "uz-car", "ge-car" })
        {
            Assert.Equal(PlateReaders.SlotReader, PlateReaders.ReaderFor(PlateFormats.Builtin.Single(format => format.Id == id), slots, sequences));
        }

        // Mongolia's letters outside the twins (Б, Г, Д, Э, Ө, Ү, З) need the Cyrillic reader; Japan's kana have no reader yet.
        Assert.Equal(
            ["mn-car", "jp-car"],
            PlateFormats.Builtin.Where(format => PlateReaders.ReaderFor(format, slots, sequences) != PlateReaders.SlotReader).Select(format => format.Id));
        Assert.Equal(0, PlateReaders.ReaderFor(PlateFormats.Builtin.Single(format => format.Id == "mn-car"), slots, sequences));
        Assert.Null(PlateReaders.ReaderFor(PlateFormats.Builtin.Single(format => format.Id == "jp-car"), slots, sequences));
        Assert.Null(PlateReaders.ReaderFor(PlateFormats.Builtin.Single(format => format.Id == "mn-car"), slots, []));
    }

    [Fact]
    public void An_own_format_with_letters_outside_the_twins_goes_to_the_cyrillic_reader()
    {
        IReadOnlyList<PlateFormat> own = PlateFormats.Own("""
            [{ "id": "own-zh", "name": "Invented", "script": "cyrillic", "mask": "LL 999", "sets": [{ "name": "L", "characters": "ЖЩ" }] }]
            """);
        IReadOnlyList<PlateFormat> twins = PlateFormats.Own("""
            [{ "id": "own-tw", "name": "Invented", "script": "cyrillic", "mask": "LL 999", "sets": [{ "name": "L", "characters": "АВЕ" }] }]
            """);

        Assert.Equal(0, PlateReaders.ReaderFor(Assert.Single(own), Slots.Alphabet!, [Cyrillic.Alphabet!]));
        Assert.Equal(PlateReaders.SlotReader, PlateReaders.ReaderFor(Assert.Single(twins), Slots.Alphabet!, [Cyrillic.Alphabet!]));
    }

    /// <summary>
    /// The regression pin: Russian plates read by cct-xs-v2 today read the same with the Cyrillic reader installed, whether Russia is the
    /// only format on or Mongolia is on too, and the Cyrillic reader is never run on them. Texts generated from the Russian format's own
    /// sets as <see cref="PlateDecoderTests"/> generates them (the same seed), read by the fake fixed-slot reader; the Cyrillic reader here
    /// would read every plate as an invented Mongolian one.
    /// </summary>
    [Theory]
    [InlineData("""["ru-car"]""")]
    [InlineData("""["ru-car", "mn-car"]""")]
    [InlineData("""["mn-car", "ru-car"]""")]
    public void Russian_plates_read_by_the_fixed_slot_reader_read_the_same_with_the_cyrillic_reader_installed(string formats)
    {
        PlateFormat russian = PlateFormats.Builtin.Single(format => format.Id == "ru-car");
        var random = new Random(20261110);
        var reads = new List<(string Text, double Confidence)>();
        for (int i = 0; i < 20; i++)
        {
            reads.Add((string.Concat(russian.Templates[i % 2].Select(set => set[random.Next(set.Length)])), 0.6 + (0.02 * i)));
        }

        reads.Add(("Q000QQ00", 0.97));
        reads.Add(("X0O0XX00", 0.55));
        var mongolian = new MongolianReader();
        using ITier2Models today = Family(reads, null).Load(default);
        using ITier2Models installed = Family(reads, mongolian).Load(default);

        int fitted = 0, unfitted = 0;
        for (int i = 0; i < reads.Count; i++)
        {
            Tier2Finding before = Assert.Single(today.Run(Frame(formats), default));
            Tier2Finding after = Assert.Single(installed.Run(Frame(formats), default));
            if (before.ValueJson.Contains("\"format\":\"unknown\"", StringComparison.Ordinal))
            {
                unfitted++;
                continue;
            }

            fitted++;
            Assert.Contains("\"format\":\"ru-car\"", before.ValueJson, StringComparison.Ordinal);
            Assert.Equal(before.ValueJson, after.ValueJson);
            Assert.Equal(before.Confidence, after.Confidence);
            Assert.Equal(before.ValueJson, PlateFamilyTests.Voted(installed.Conclude([after])).ValueJson);
        }

        // Every generated plate fitted; only the reads no format fitted are put to the Cyrillic reader, and only when a format needs it.
        Assert.Equal(20, fitted);
        Assert.Equal(2, unfitted);
        Assert.Equal(formats.Contains("mn-car", StringComparison.Ordinal) ? unfitted : 0, mongolian.Reads);
    }

    [Fact]
    public void A_plate_no_fixed_slot_format_fits_is_read_by_the_reader_of_the_enabled_format_s_script()
    {
        var mongolian = new MongolianReader();
        using ITier2Models models = Family([("1234ABE", 0.9)], mongolian).Load(default);

        Tier2Finding finding = Assert.Single(models.Run(Frame("""["ru-car", "mn-car"]"""), default));

        using (var value = System.Text.Json.JsonDocument.Parse(finding.ValueJson))
        {
            Assert.Equal("1234ӨБA", value.RootElement.GetProperty("text").GetString());
            Assert.Equal("mn-car", value.RootElement.GetProperty("format").GetString());
            Assert.Equal("cyrillic", value.RootElement.GetProperty("script").GetString());

            // Who decided is recorded, and that its gate is uncalibrated: the control host then matches it to no list and sends no notice.
            Assert.Equal("easyocr-cyrillic-g2", value.RootElement.GetProperty("reader").GetString());
            Assert.Equal("1", value.RootElement.GetProperty("readerVersion").GetString());
            Assert.False(value.RootElement.GetProperty("calibrated").GetBoolean());
        }

        // Its confidence is the reader's own (the lowest character's, 0.9 here), never held down.
        Assert.Equal(0.9, finding.Confidence, 2);

        Assert.Equal(1, mongolian.Reads);
        // A CTC reader's vote has no consensus: CTC pooling is not measured.
        Tier2Conclusion concluded = Assert.Single(models.Conclude([finding, finding]));
        Assert.Equal(finding.ValueJson, concluded.ValueJson);
        Assert.Equal(finding.Confidence, concluded.Confidence, 6);
        // The job's model stays the finder's and the fixed-slot reader's, so installing the Cyrillic reader makes no Russian read stale.
        Assert.Equal("finder+fake-plate-ocr", models.Model);
    }

    [Fact]
    public void A_fixed_slot_read_names_no_reader_and_a_calibrated_one_names_its_reader_only()
    {
        Assert.Equal("""{"text":"A12","format":"unknown","unfitted":true}""", PlateTier2Family.ValueJson("A12", null));
        Assert.Equal(
            """{"text":"A12","format":"unknown","unfitted":true,"reader":"r","readerVersion":"2"}""",
            PlateTier2Family.ValueJson("A12", null, new PlateDecider("r", "2", Calibrated: true)));
    }

    [Fact]
    public void Without_the_cyrillic_reader_a_mongolian_format_is_passed_over_as_before()
    {
        using ITier2Models models = Family([("1234ABE", 0.9)], null).Load(default);

        Tier2Finding finding = Assert.Single(models.Run(Frame("""["mn-car"]"""), default));

        Assert.Contains("\"format\":\"unknown\"", finding.ValueJson, StringComparison.Ordinal);
        Assert.Equal("finder+fake-plate-ocr", models.Model);
    }

    [Fact]
    public void The_sequence_readers_are_unloaded_with_the_rest()
    {
        var mongolian = new MongolianReader();
        Family([("1234ABE", 0.9)], mongolian).Load(default).Dispose();

        Assert.True(mongolian.Disposed);
    }

    private static PlateTier2Family Family(IReadOnlyList<(string Text, double Confidence)> reads, IPlateSequenceReader? sequence) =>
        new(_ => new PlateStages(new Finder(), new Reader(reads)) { SequenceReaders = sequence is null ? [] : [sequence] });

    private static Tier2Frame Frame(string formats)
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

    /// <summary>The fake fixed-slot reader over cct-xs-v2's alphabet, reading the next of its texts.</summary>
    private sealed class Reader(IReadOnlyList<(string Text, double Confidence)> reads) : IPlateReader
    {
        private int _next;

        public string Model => "fake-plate-ocr";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            (string text, double confidence) = reads[_next++ % reads.Count];
            return FakePlateFamily.Output(text, confidence, 10);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>A Cyrillic reader that reads every plate as the invented 1234ӨБА, each character on two frames and a blank after it.</summary>
    private sealed class MongolianReader : IPlateSequenceReader
    {
        public int Reads { get; private set; }

        public bool Disposed { get; private set; }

        public string Model => "easyocr-cyrillic-g2";

        public string ModelVersion => "1";

        public string Alphabet => Cyrillic.Alphabet!;

        public double Gate => 0.1;

        public bool Calibrated => false;

        public PlateSequence Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            Reads++;
            int classes = Alphabet.Length + 1;
            var values = new List<float>();
            foreach (char character in "1234өба")
            {
                int at = Alphabet.IndexOf(character, StringComparison.Ordinal) + 1;
                foreach (int cls in new[] { at, at, 0 })
                {
                    values.AddRange(Enumerable.Range(0, classes).Select(c => (float)Math.Log(c == cls ? 0.9 : 0.1 / (classes - 1))));
                }
            }

            return new PlateSequence(Alphabet, values.Count / classes, [.. values]);
        }

        public void Dispose() => Disposed = true;
    }
}
