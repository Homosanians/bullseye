using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Testing;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Format-constrained decoding from the reader's per-slot probabilities. Invented formats (country ZZ and ZY), and the
/// shipped Russian one with texts generated from its own sets or with letters it never uses (Q).
/// </summary>
public sealed class PlateDecoderTests
{
    private const int Slots = 6;

    private static readonly IReadOnlyList<PlateFormat> Invented = PlateFormats.Parse(PlateFormatTests.Formats(
        PlateFormatTests.Format("zz-car"),
        PlateFormatTests.Format("zy-car", pattern: """["N", "N", "W", "W"]""", country: "ZY")));

    private static PlateFormat Zz => Invented[0];

    private static PlateFormat Zy => Invented[1];

    [Fact]
    public void A_doubtful_character_is_pushed_to_the_likeliest_one_the_format_allows()
    {
        // The reader is torn between 1 and Q in the first slot, and leans to 1, which the format puts no digit at.
        PlateOutput output = Output(Slots, ("1", 0.55, "Q", 0.4), "3", "4", "W");

        PlateDecoded decoded = PlateDecoder.Decode(output, [Zz]);

        Assert.Equal("Q34W", decoded.Read.Text);
        Assert.Same(Zz, decoded.Format);
        Assert.Equal(0.4, decoded.Read.Confidence, 5);

        // The gap: the reader's own log-probability less the format's, over every slot (pad slots too).
        Assert.Equal((Math.Log(0.55) - Math.Log(0.4)) / Slots, decoded.Gap, 6);
    }

    [Fact]
    public void A_sure_read_that_breaks_the_format_is_not_forced_into_it()
    {
        // The reader is sure of a digit where the format wants a letter: pushing it costs too much.
        PlateOutput output = Output(Slots, ("1", 0.98, "Q", 0.001), "3", "4", "W");

        PlateDecoded decoded = PlateDecoder.Decode(output, [Zz]);

        Assert.Null(decoded.Format);
        Assert.Equal(PlateFormat.Unknown, decoded.FormatId);
        Assert.Equal("134W", decoded.Read.Text);
        Assert.True(decoded.Gap > PlateDecoder.Gate);
    }

    [Fact]
    public void The_format_that_fits_best_wins_whatever_its_place_in_the_order()
    {
        // A plain read of the second format's shape: the first format would have to change all four characters.
        PlateOutput output = Output(Slots, "1", "2", "Q", "W");

        PlateDecoded decoded = PlateDecoder.Decode(output, [Zz, Zy]);

        Assert.Same(Zy, decoded.Format);
        Assert.Equal("12QW", decoded.Read.Text);
    }

    [Fact]
    public void Formats_that_fit_alike_go_to_the_admin_s_order()
    {
        // Two formats of the same shape: an even tie, so the first listed wins either way round.
        IReadOnlyList<PlateFormat> twins = PlateFormats.Parse(PlateFormatTests.Formats(PlateFormatTests.Format("zz-car"), PlateFormatTests.Format("zx-car", country: "ZX")));
        PlateOutput output = Output(Slots, "Q", "1", "2", "W");

        Assert.Equal("zz-car", PlateDecoder.Decode(output, twins).FormatId);
        Assert.Equal("zx-car", PlateDecoder.Decode(output, [twins[1], twins[0]]).FormatId);
    }

    [Fact]
    public void A_later_format_must_fit_better_by_more_than_the_tie_margin()
    {
        // The second format fits a little better (no character pushed), the first must push one doubtful slot a little.
        IReadOnlyList<PlateFormat> pair = PlateFormats.Parse(PlateFormatTests.Formats(
            PlateFormatTests.Format("zz-car", pattern: """["W", "N", "N", "N"]"""),
            PlateFormatTests.Format("zx-car", pattern: """["W", "N", "N", "W"]""", country: "ZX")));
        PlateOutput nearTie = Output(Slots, "Q", "1", "2", ("W", 0.5, "3", 0.45));
        PlateOutput clear = Output(Slots, "Q", "1", "2", ("W", 0.8, "3", 0.1));

        Assert.Equal("zz-car", PlateDecoder.Decode(nearTie, pair).FormatId);
        Assert.Equal("zx-car", PlateDecoder.Decode(clear, pair).FormatId);
    }

    [Fact]
    public void The_reader_s_characters_that_fold_onto_one_count_for_it()
    {
        // An invented reader that reads ж, which the invented format folds onto Q: ж and Q together outweigh 1.
        const string Alphabet = "12345QWZж_";
        float[] slot1 = [0.40f, 0, 0, 0, 0, 0.25f, 0, 0, 0.30f, 0.05f];
        float[] digit3 = [0, 0, 0.95f, 0, 0, 0, 0, 0, 0, 0.05f];
        float[] letterW = [0, 0, 0, 0, 0, 0, 0.95f, 0, 0, 0.05f];
        float[] pad = [0, 0, 0, 0, 0, 0, 0, 0, 0, 1];
        var output = new PlateOutput(Alphabet, '_', 5, [.. slot1, .. digit3, .. digit3, .. letterW, .. pad]);

        PlateDecoded decoded = PlateDecoder.Decode(output, [Zz]);

        Assert.Equal("Q33W", decoded.Read.Text);
        Assert.Equal(0.55, decoded.Read.Slots[0].Confidence, 5);
    }

    [Fact]
    public void With_no_format_enabled_every_read_is_unknown()
    {
        PlateDecoded decoded = PlateDecoder.Decode(Output(Slots, "Q", "1", "2", "W"), []);

        Assert.Null(decoded.Format);
        Assert.Equal("Q12W", decoded.Read.Text);
        Assert.Equal(double.PositiveInfinity, decoded.Gap);
    }

    [Fact]
    public void A_format_longer_than_the_reader_s_slots_cannot_fit()
    {
        Assert.Null(PlateDecoder.Decode(Output(3, "Q", "1", "2"), [Zz]).Format);
    }

    [Fact]
    public void The_russian_format_reads_its_region_of_two_or_three_digits()
    {
        // Generated from the format's own sets (a letter, three digits, two letters, a region), not real plates.
        PlateFormat russian = PlateFormats.Builtin[0];
        var random = new Random(20261110);
        for (int i = 0; i < 20; i++)
        {
            string text = Generate(russian, russian.Templates[i % 2], random);
            PlateDecoded decoded = PlateDecoder.Decode(FakePlateFamily.Output(text, 0.9, 10), [russian]);

            Assert.Equal(text, decoded.Read.Text);
            Assert.Same(russian, decoded.Format);
            Assert.Equal(0, decoded.Gap, 9);
        }
    }

    [Fact]
    public void A_sure_q_is_no_russian_plate()
    {
        // Q is never on a Russian plate: read surely where a letter goes, the read stays unknown format rather than becoming another letter.
        PlateDecoded decoded = PlateDecoder.Decode(FakePlateFamily.Output("Q000QQ00", 0.97, 10), [PlateFormats.Builtin[0]]);

        Assert.Null(decoded.Format);
        Assert.Equal("Q000QQ00", decoded.Read.Text);
    }

    [Fact]
    public void A_letter_the_reader_mistakes_for_a_digit_comes_back_as_the_letter()
    {
        // The usual confusion: a letter read as 0 where the format puts a letter, the letter close behind. Generated from the format's
        // own sets, not a real plate.
        PlateFormat russian = PlateFormats.Builtin[0];
        PlateOutput output = Output(10, ("0", 0.6, "X", 0.35), "0", "0", "0", "X", "X", "0", "0");

        PlateDecoded decoded = PlateDecoder.Decode(output, [russian]);

        Assert.Equal("X000XX00", decoded.Read.Text);
        Assert.Same(russian, decoded.Format);
    }

    [Fact]
    public void A_probability_that_is_not_a_number_counts_as_none_and_never_fails_the_read()
    {
        // A model fault: one slot's values are NaN and infinity. The read goes on, that slot taken as having no character it is sure of.
        PlateOutput sound = Output(Slots, "Q", "1", "2", "W");
        float[] values = new float[Slots * FakePlateFamily.Alphabet.Length];
        for (int s = 0; s < Slots; s++)
        {
            for (int c = 0; c < FakePlateFamily.Alphabet.Length; c++)
            {
                values[(s * FakePlateFamily.Alphabet.Length) + c] = (float)sound.Probability(s, c);
            }
        }

        values[0] = float.NaN;
        values[1] = float.PositiveInfinity;
        var faulty = new PlateOutput(FakePlateFamily.Alphabet, '_', Slots, values);
        float[] all = [.. values.Select(_ => float.NaN)];

        Assert.Equal(0, faulty.Probability(0, 0));
        Assert.Equal(0, faulty.Probability(0, 1));
        Assert.Equal("Q12W", PlateDecoder.Decode(faulty, [Zz]).Read.Text);
        Assert.Equal(0, PlateDecoder.Decode(new PlateOutput(FakePlateFamily.Alphabet, '_', Slots, all), [Zz]).Read.Confidence);
    }

    /// <summary>A text generated from a template of the format's sets.</summary>
    private static string Generate(PlateFormat format, IReadOnlyList<string> template, Random random) =>
        string.Concat(template.Select(set => set[random.Next(set.Length)]));

    /// <summary>
    /// A reader's output over the fake reader's alphabet: per slot either one sure character (0.95) or the two likeliest with their
    /// probabilities, the rest spread over the other characters; the slots after them the pad.
    /// </summary>
    internal static PlateOutput Output(int slots, params object[] characters)
    {
        string alphabet = FakePlateFamily.Alphabet;
        float[] probabilities = new float[slots * alphabet.Length];
        for (int s = 0; s < slots; s++)
        {
            var given = new Dictionary<int, double>();
            switch (s < characters.Length ? characters[s] : "_")
            {
                case string one:
                    given[alphabet.IndexOf(one[0], StringComparison.Ordinal)] = 0.95;
                    break;
                case ValueTuple<string, double, string, double> two:
                    given[alphabet.IndexOf(two.Item1[0], StringComparison.Ordinal)] = two.Item2;
                    given[alphabet.IndexOf(two.Item3[0], StringComparison.Ordinal)] = two.Item4;
                    break;
            }

            double rest = (1 - given.Values.Sum()) / (alphabet.Length - given.Count);
            for (int c = 0; c < alphabet.Length; c++)
            {
                probabilities[(s * alphabet.Length) + c] = (float)(given.TryGetValue(c, out double p) ? p : rest);
            }
        }

        return new PlateOutput(alphabet, '_', slots, probabilities);
    }
}
