using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Testing;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The joint decoding of a track's frames (the plate consensus spike, 2026-11-16): each frame's slot probabilities pooled, weighted by
/// the decoder's gap, and decoded once through the formats. Invented formats (letters Q, W, Z and digits 1 to 5, a "region" of two or
/// three digits) and invented texts only.
/// </summary>
public sealed class PlateConsensusTests
{
    /// <summary>An invented plate: W N N W, then a region of two or three digits.</summary>
    internal static readonly IReadOnlyList<PlateFormat> Region = PlateFormats.Parse(PlateFormatTests.Formats(
        PlateFormatTests.Format("zz-car", pattern: """["W", "N", "N", "W", "N", "N", "N?"]""")));

    internal const string Whole = "Q12W345";

    [Fact]
    public void A_burst_of_frames_that_drop_the_region_s_last_digit_is_outvoted_by_the_frame_that_saw_it()
    {
        // Two frames surer than the right one, each dropping the last digit, yet still giving it much of the slot.
        PlateOutput right = Right(0.8), dropped = Dropped();
        Assert.Equal("Q12W34", PlateDecoder.Decode(dropped, Region).Read.Text);

        PlateDecoded? pooled = PlateConsensus.Of([Frame(right), Frame(dropped), Frame(dropped)], Region);

        Assert.NotNull(pooled);
        Assert.Equal(Whole, pooled.Read.Text);
        Assert.Equal("zz-car", pooled.FormatId);
    }

    [Fact]
    public void One_frame_is_its_own_decode()
    {
        PlateOutput right = Right(0.8);
        PlateDecoded alone = PlateDecoder.Decode(right, Region);

        PlateDecoded pooled = PlateConsensus.Of([Frame(right)], Region)!;

        Assert.Equal(alone.Read.Text, pooled.Read.Text);
        Assert.Equal(alone.FormatId, pooled.FormatId);
        Assert.Equal(alone.Read.Confidence, pooled.Read.Confidence, 4);
    }

    [Fact]
    public void The_order_of_the_frames_does_not_matter()
    {
        PlateOutput right = Right(0.8), dropped = Dropped();

        PlateDecoded first = PlateConsensus.Of([Frame(right), Frame(dropped), Frame(dropped)], Region)!;
        PlateDecoded last = PlateConsensus.Of([Frame(dropped), Frame(dropped), Frame(right)], Region)!;

        Assert.Equal(first.Read.Text, last.Read.Text);
        Assert.Equal(first.Read.Confidence, last.Read.Confidence, 9);
    }

    [Fact]
    public void A_frame_that_fits_no_format_counts_for_little()
    {
        // A frame sure there is no third digit, but far from any format: its gap all but silences it.
        PlateOutput junk = Output([('5', 0.99), ('5', 0.99), ('5', 0.99), ('5', 0.99), ('5', 0.99), ('5', 0.99), ('_', 0.99)]);
        double gap = PlateDecoder.Decode(junk, Region).Gap;
        Assert.True(gap > PlateDecoder.Gate);

        PlateDecoded pooled = PlateConsensus.Of([Frame(Right(0.8)), (junk, gap), (junk, gap), (junk, gap)], Region)!;

        Assert.Equal(Whole, pooled.Read.Text);
    }

    [Fact]
    public void No_frames_pool_into_nothing()
    {
        Assert.Null(PlateConsensus.Of([], Region));
        Assert.Null(PlateConsensus.Pool([]));
    }

    [Fact]
    public void The_weights_survive_a_frame_no_format_was_tried_on()
    {
        // No format fits a frame with fewer slots than any template: its gap is infinite, and it is left out rather than dividing by 0.
        double[] weights = PlateConsensus.Weights([0, double.PositiveInfinity, 0.05]);

        Assert.Equal(1, weights[0], 9);
        Assert.Equal(0, weights[1]);
        Assert.Equal(Math.Exp(-1), weights[2], 9);
        Assert.All(PlateConsensus.Weights([double.PositiveInfinity, double.PositiveInfinity]), weight => Assert.Equal(1, weight));
    }

    [Fact]
    public void The_slot_after_a_dropped_digit_counts_in_the_read_s_confidence()
    {
        // The read stops after six characters, but the pad after them is only 0.55 sure: so is the read.
        PlateDecoded decoded = PlateDecoder.Decode(Dropped(), Region);

        Assert.Equal("Q12W34", decoded.Read.Text);
        Assert.Equal(0.55, decoded.Read.Confidence, 4);

        // A read that fills its slots has no slot after it.
        Assert.Equal(0.7, new PlateRead([new PlateSlot('Q', 0.9), new PlateSlot('1', 0.7)], '_').Confidence, 9);
    }

    [Fact]
    public void A_ctc_reader_s_frames_pool_into_one_decode()
    {
        PlateFormat format = Cyrillic;
        PlateSequence sure = Spoken("ж12я", 0.9), doubtful = Spoken("ж12я", 0.6);
        PlateDecoded alone = PlateDecoder.DecodeSequence(sure, [format], 0.1);

        PlateDecoded pooled = PlateConsensus.OfSequences([(sure, alone.Gap), (doubtful, PlateDecoder.DecodeSequence(doubtful, [format], 0.1).Gap)], [format], 0.1)!;

        Assert.Equal("Ж12Я", pooled.Read.Text);
        Assert.Same(format, pooled.Format);
        Assert.Null(PlateConsensus.OfSequences([], [format], 0.1));
    }

    [Fact]
    public void Frames_of_another_shape_are_left_out_of_the_pool()
    {
        PlateOutput other = FakePlateFamily.Output("Q12W345", 0.9, 9);

        (PlateOutput pooled, int frames) = PlateConsensus.Pool([Frame(Right(0.8)), Frame(Right(0.7)), (other, 0)])!.Value;

        Assert.Equal(10, pooled.Slots);
        Assert.Equal(2, frames);
    }

    /// <summary>An invented Cyrillic format: Ж or Я, two digits 1 to 5, Ж or Я.</summary>
    internal static PlateFormat Cyrillic => PlateFormats.Parse(PlateFormatTests.Formats("""
        {
          "id": "zc-car", "country": "ZC", "kind": "car", "script": "cyrillic", "enabledByDefault": false,
          "source": "invented for a test",
          "layout": { "lines": 1, "aspect": 4, "regionBox": "none" },
          "sets": [ { "name": "W", "characters": "ЖЯ" }, { "name": "N", "characters": "12345" } ],
          "fold": [],
          "fields": [ { "name": "main", "pattern": ["W", "N", "N", "W"] } ]
        }
        """)).Single();

    /// <summary>An invented CTC reader's characters after its blank.</summary>
    internal const string SequenceAlphabet = "12345жя";

    /// <summary>A CTC read of <paramref name="text"/>: each character on two frames at <paramref name="sure"/>, a blank after it.</summary>
    internal static PlateSequence Spoken(string text, double sure)
    {
        int classes = SequenceAlphabet.Length + 1;
        var values = new List<float>();
        foreach (char character in text)
        {
            int at = SequenceAlphabet.IndexOf(character, StringComparison.Ordinal) + 1;
            foreach (int cls in new[] { at, at, 0 })
            {
                values.AddRange(Enumerable.Range(0, classes).Select(c => (float)Math.Log(c == cls ? sure : (1 - sure) / (classes - 1))));
            }
        }

        return new PlateSequence(SequenceAlphabet, values.Count / classes, [.. values]);
    }

    private static (PlateOutput Output, double Gap) Frame(PlateOutput output) => (output, PlateDecoder.Decode(output, Region).Gap);

    /// <summary>The whole invented plate, each character at <paramref name="sure"/>.</summary>
    internal static PlateOutput Right(double sure) => Output([.. Whole.Select(character => (character, sure)), ('_', 0.99)]);

    /// <summary>The plate read without its last digit, each character at 0.97, the pad after them 0.55 and the dropped 5 at 0.43.</summary>
    internal static PlateOutput Dropped() =>
        Output([.. Whole[..6].Select(character => (character, 0.97)), ('_', 0.55)], (6, '5', 0.43));

    /// <summary>
    /// A ten-slot output over the fake reader's alphabet: each slot's character at its probability, an optional second character in one
    /// slot, the rest spread evenly; the slots after them the pad at 0.99.
    /// </summary>
    internal static PlateOutput Output(IReadOnlyList<(char Character, double Probability)> slots, (int Slot, char Character, double Probability)? second = null)
    {
        const string Alphabet = FakePlateFamily.Alphabet;
        const int Slots = 10;
        float[] probabilities = new float[Slots * Alphabet.Length];
        for (int s = 0; s < Slots; s++)
        {
            (char top, double sure) = s < slots.Count ? slots[s] : ('_', 0.99);
            int a = Alphabet.IndexOf(top, StringComparison.Ordinal);
            int b = second is { } other && other.Slot == s ? Alphabet.IndexOf(other.Character, StringComparison.Ordinal) : -1;
            double alsoSure = b >= 0 ? second!.Value.Probability : 0;
            double rest = (1 - sure - alsoSure) / (Alphabet.Length - (b >= 0 ? 2 : 1));
            for (int c = 0; c < Alphabet.Length; c++)
            {
                probabilities[(s * Alphabet.Length) + c] = (float)(c == a ? sure : c == b ? alsoSure : rest);
            }
        }

        return new PlateOutput(Alphabet, Alphabet[^1], Slots, probabilities);
    }
}
