using Bullseye.Ai.Domain.Plates;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Format-constrained decoding of a CTC reader's frames (the plate scripts spike, 2026-11-14: <c>constrained.py::viterbi</c>). Invented
/// readers and texts generated from the formats' own sets; the shipped Russian format for its optional third region digit.
/// </summary>
public sealed class PlateSequenceDecoderTests
{
    /// <summary>An invented reader's characters after its blank: digits, the Russian format's letters, a separator, and lower-case Cyrillic.</summary>
    private const string Alphabet = "0123456789ABEKMHOPCTYXQ-абвгдезэөү";

    private const double Gate = 0.1;

    private static PlateFormat Russian => PlateFormats.Builtin.Single(format => format.Id == "ru-car");

    private static PlateFormat Mongolian => PlateFormats.Builtin.Single(format => format.Id == "mn-car");

    [Fact]
    public void The_russian_format_reads_its_region_of_two_or_three_digits()
    {
        var random = new Random(20261116);
        for (int i = 0; i < 20; i++)
        {
            string text = Generate(Russian.Templates[i % 2], random);
            PlateDecoded decoded = PlateDecoder.DecodeSequence(Spoken(text, separated: true), [Russian], Gate);

            Assert.Equal(text, decoded.Read.Text);
            Assert.Same(Russian, decoded.Format);
            Assert.Equal(0, decoded.Gap, 6);
        }
    }

    [Fact]
    public void A_doubled_character_needs_a_blank_between_its_frames()
    {
        // Each character on two frames. With a blank between equal neighbours the read is the format's 8 characters; without one, CTC
        // collapses each pair into one character, and the reader is too sure of that for the format to push it back.
        const string Text = "X000XX00";

        PlateDecoded separated = PlateDecoder.DecodeSequence(Spoken(Text, separated: true), [Russian], Gate);
        PlateDecoded collapsed = PlateDecoder.DecodeSequence(Spoken(Text, separated: false), [Russian], Gate);

        Assert.Equal(Text, separated.Read.Text);
        Assert.Null(collapsed.Format);
        Assert.True(collapsed.Gap > Gate);
        Assert.Equal("X0X0", collapsed.Read.Text);
    }

    [Fact]
    public void A_separator_the_reader_sees_is_no_character_of_the_plate()
    {
        // The reader is sure of a dash between the main part and the region: the format has no dash, so the blank takes it at no cost.
        string[] frames = [.. Frames("A123BC"), "-", "-", "", .. Frames("77")];

        PlateDecoded decoded = PlateDecoder.DecodeSequence(Sequence(0.9, frames), [Russian], Gate);

        Assert.Equal("A123BC77", decoded.Read.Text);
        Assert.Same(Russian, decoded.Format);
        Assert.True(decoded.Gap < 0.01, $"gap {decoded.Gap}");
    }

    [Fact]
    public void Lower_case_and_look_alike_letters_count_for_the_format_s_own()
    {
        // The reader gives lower-case Cyrillic: ө and б are the Mongolian format's own letters, а its look-alike of the Latin A.
        string[] frames = [.. Frames("1234"), "ө", "ө", "", "б", "б", "", "а", "а", ""];

        PlateDecoded decoded = PlateDecoder.DecodeSequence(Sequence(0.9, frames), [Russian, Mongolian], Gate);

        Assert.Same(Mongolian, decoded.Format);
        Assert.Equal("1234ӨБA", decoded.Read.Text);
        Assert.Equal(0.9, decoded.Read.Confidence, 5);
    }

    [Fact]
    public void A_format_with_a_letter_the_reader_cannot_give_is_passed_over()
    {
        // A reader without Ү can never read every Mongolian plate: the format needs a reader of its script.
        PlateSequence sequence = Sequence(0.9, "0123456789ABEKMHPCTYXБГДЭӨЗ", [.. Frames("1234"), "Ө", "Ө", "", "Б", "Б", "", "A", "A"]);

        Assert.Null(PlateDecoder.DecodeSequence(sequence, [Mongolian], Gate).Format);
    }

    [Fact]
    public void A_sure_read_of_another_shape_is_kept_as_the_reader_s_own_of_unknown_format()
    {
        // A foreign plate: four characters, the reader sure of each. The separator is no character of the read either.
        PlateDecoded decoded = PlateDecoder.DecodeSequence(Sequence(0.97, [.. Frames("Q12"), "-", "", .. Frames("Q")]), [Russian, Mongolian], Gate);

        Assert.Null(decoded.Format);
        Assert.Equal(PlateFormat.Unknown, decoded.FormatId);
        Assert.Equal("Q12Q", decoded.Read.Text);
        Assert.True(decoded.Gap > Gate);
    }

    [Fact]
    public void The_gate_is_the_reader_s()
    {
        // One doubtful letter: Q (0.55) where the format allows only its letters, X close behind (0.4).
        PlateSequence sequence = Doubtful("A123", ("Q", 0.55, "X", 0.4), "C77");
        double gap = PlateDecoder.DecodeSequence(sequence, [Russian], double.PositiveInfinity).Gap;

        Assert.Equal("A123XC77", PlateDecoder.DecodeSequence(sequence, [Russian], gap).Read.Text);
        Assert.Null(PlateDecoder.DecodeSequence(sequence, [Russian], gap * 0.99).Format);
    }

    [Fact]
    public void Formats_that_fit_alike_go_to_the_admin_s_order()
    {
        IReadOnlyList<PlateFormat> twins = PlateFormats.Parse(PlateFormatTests.Formats(PlateFormatTests.Format("zz-car"), PlateFormatTests.Format("zx-car", country: "ZX")));
        PlateSequence sequence = Sequence(0.9, "12345QWZ", Frames("Q12W"));

        Assert.Equal("zz-car", PlateDecoder.DecodeSequence(sequence, twins, Gate).FormatId);
        Assert.Equal("zx-car", PlateDecoder.DecodeSequence(sequence, [twins[1], twins[0]], Gate).FormatId);
    }

    [Fact]
    public void Too_few_frames_fit_no_format_and_never_fail()
    {
        PlateDecoded decoded = PlateDecoder.DecodeSequence(Sequence(0.9, ["A"]), [Russian], Gate);

        Assert.Null(decoded.Format);
        Assert.Equal(double.PositiveInfinity, decoded.Gap);
        Assert.Null(PlateDecoder.DecodeSequence(new PlateSequence(Alphabet, 0, []), [Russian], Gate).Format);
    }

    [Fact]
    public void A_value_that_is_not_a_number_counts_as_none()
    {
        float[] values = new float[3 * (Alphabet.Length + 1)];
        Array.Fill(values, float.NaN);
        var sequence = new PlateSequence(Alphabet, 3, values);

        Assert.Equal(Math.Log(1e-9), sequence.LogProbability(1, 2), 9);
        Assert.Null(PlateDecoder.DecodeSequence(sequence, [Russian], Gate).Format);
        Assert.Throws<ArgumentException>(() => new PlateSequence(Alphabet, 2, values));
    }

    /// <summary>
    /// The spike's own decoder on random frames (<c>constrained.py::decode</c>, numpy seed 20261116, probabilities rounded to 3 places): an
    /// invented reader of blank, 1, 2, 3, A, B, a separator and a lower-case a, and an invented format of a digit, a letter, a digit and an
    /// optional digit. The port must find the same template, text and gap.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpikeCases))]
    public void The_port_decodes_as_the_spike_did(int frames, float[] probabilities, string text, double gap)
    {
        IReadOnlyList<PlateFormat> invented = PlateFormats.Parse(PlateFormatTests.Formats($$"""
            {
              "id": "zz-car", "country": "ZZ", "kind": "car", "script": "latin", "enabledByDefault": false, "source": "invented for a test",
              "layout": { "lines": 1, "aspect": 4, "regionBox": "none" },
              "sets": [ { "name": "D", "characters": "123" }, { "name": "L", "characters": "AB" } ],
              "fold": [],
              "fields": [ { "name": "main", "pattern": ["D", "L", "D", "D?"] } ]
            }
            """));
        float[] logs = [.. probabilities.Select(p => MathF.Log(p))];

        PlateDecoded decoded = PlateDecoder.DecodeSequence(new PlateSequence("123AB-a", frames, logs), invented, double.PositiveInfinity);

        Assert.Equal(text, decoded.Read.Text);
        Assert.Equal(gap, decoded.Gap, 5);
    }

    public static TheoryData<int, float[], string, double> SpikeCases() => new()
    {
        { 9, [0.016f, 0.262f, 0.009f, 0.037f, 0.081f, 0.045f, 0.545f, 0.006f, 0.001f, 0.039f, 0.001f, 0.406f, 0.024f, 0.048f, 0.482f, 0.001f, 0.023f, 0.005f, 0.011f, 0.433f, 0.085f, 0.091f, 0.17f, 0.181f, 0.717f, 0.013f, 0.019f, 0.017f, 0.218f, 0.001f, 0.015f, 0.001f, 0.019f, 0.46f, 0.38f, 0.014f, 0.042f, 0.05f, 0.034f, 0.001f, 0.001f, 0.004f, 0.201f, 0.036f, 0.245f, 0.347f, 0.067f, 0.1f, 0.001f, 0.131f, 0.029f, 0.652f, 0.002f, 0.036f, 0.002f, 0.147f, 0.003f, 0.001f, 0.002f, 0.002f, 0.005f, 0.165f, 0.007f, 0.815f, 0.02f, 0.004f, 0.181f, 0.027f, 0.29f, 0.329f, 0.007f, 0.143f], "1A2", 0.31464343629813996 },
        { 10, [0.017f, 0.001f, 0.018f, 0.214f, 0.145f, 0.003f, 0.574f, 0.028f, 0.004f, 0.082f, 0.536f, 0.044f, 0.092f, 0.168f, 0.069f, 0.005f, 0.445f, 0.055f, 0.249f, 0.029f, 0.017f, 0.013f, 0.192f, 0.001f, 0.195f, 0.01f, 0.068f, 0.349f, 0.137f, 0.038f, 0.148f, 0.055f, 0.006f, 0.488f, 0.372f, 0.084f, 0.013f, 0.004f, 0.015f, 0.019f, 0.001f, 0.02f, 0.014f, 0.001f, 0.688f, 0.154f, 0.088f, 0.033f, 0.016f, 0.037f, 0.055f, 0.38f, 0.085f, 0.298f, 0.09f, 0.037f, 0.001f, 0.033f, 0.013f, 0.816f, 0.028f, 0.048f, 0.004f, 0.057f, 0.027f, 0.088f, 0.091f, 0.005f, 0.383f, 0.002f, 0.402f, 0.002f, 0.005f, 0.284f, 0.001f, 0.004f, 0.683f, 0.001f, 0.001f, 0.022f], "1A31", 0.23903706996579391 },
        { 11, [0.056f, 0.019f, 0.195f, 0.003f, 0.002f, 0.01f, 0.51f, 0.204f, 0.175f, 0.006f, 0.743f, 0.013f, 0.012f, 0.005f, 0.043f, 0.002f, 0.087f, 0.321f, 0.023f, 0.06f, 0.022f, 0.479f, 0.001f, 0.008f, 0.001f, 0.098f, 0.829f, 0.014f, 0.003f, 0.004f, 0.05f, 0.003f, 0.748f, 0.012f, 0.2f, 0.001f, 0.002f, 0.001f, 0.029f, 0.007f, 0.001f, 0.003f, 0.779f, 0.001f, 0.064f, 0.009f, 0.001f, 0.145f, 0.627f, 0.053f, 0.001f, 0.057f, 0.005f, 0.177f, 0.026f, 0.056f, 0.314f, 0.231f, 0.012f, 0.031f, 0.013f, 0.066f, 0.019f, 0.314f, 0.241f, 0.089f, 0.002f, 0.006f, 0.029f, 0.001f, 0.08f, 0.553f, 0.02f, 0.071f, 0.06f, 0.004f, 0.04f, 0.024f, 0.038f, 0.743f, 0.001f, 0.998f, 0.001f, 0.001f, 0.001f, 0.001f, 0.001f, 0.001f], "2A1", 0.3582447409757108 },
        { 12, [0.037f, 0.003f, 0.287f, 0.116f, 0.006f, 0.001f, 0.515f, 0.036f, 0.195f, 0.69f, 0.082f, 0.001f, 0.003f, 0.011f, 0.017f, 0.001f, 0.018f, 0.003f, 0.001f, 0.098f, 0.001f, 0.853f, 0.024f, 0.003f, 0.001f, 0.001f, 0.005f, 0.001f, 0.001f, 0.001f, 0.908f, 0.086f, 0.001f, 0.001f, 0.001f, 0.012f, 0.982f, 0.002f, 0.002f, 0.001f, 0.021f, 0.109f, 0.684f, 0.026f, 0.074f, 0.072f, 0.002f, 0.013f, 0.001f, 0.017f, 0.972f, 0.001f, 0.001f, 0.005f, 0.001f, 0.006f, 0.012f, 0.091f, 0.091f, 0.673f, 0.021f, 0.056f, 0.007f, 0.049f, 0.017f, 0.026f, 0.135f, 0.014f, 0.292f, 0.002f, 0.016f, 0.498f, 0.07f, 0.529f, 0.093f, 0.24f, 0.031f, 0.019f, 0.018f, 0.001f, 0.081f, 0.368f, 0.228f, 0.022f, 0.038f, 0.041f, 0.172f, 0.049f, 0.001f, 0.011f, 0.002f, 0.828f, 0.086f, 0.072f, 0.001f, 0.002f], "1A23", 0.69877162055000885 },
    };

    /// <summary>Each character on two frames, a blank after it.</summary>
    private static string[] Frames(string text) => [.. text.SelectMany(character => new[] { character.ToString(), character.ToString(), string.Empty })];

    /// <summary>The frames of <paramref name="text"/>, each character on two, with a blank after each (or only between unequal ones).</summary>
    private static PlateSequence Spoken(string text, bool separated)
    {
        var frames = new List<string>();
        for (int i = 0; i < text.Length; i++)
        {
            frames.Add(text[i].ToString());
            frames.Add(text[i].ToString());
            if (separated)
            {
                frames.Add(string.Empty);
            }
        }

        return Sequence(0.9, [.. frames]);
    }

    private static PlateSequence Sequence(double sure, string[] frames) => Sequence(sure, Alphabet, frames);

    /// <summary>
    /// A reader's frames over <paramref name="alphabet"/> (its blank first): each frame one class at <paramref name="sure"/> (the empty
    /// string for the blank), the rest spread evenly over the other classes.
    /// </summary>
    private static PlateSequence Sequence(double sure, string alphabet, string[] frames)
    {
        int classes = alphabet.Length + 1;
        float[] values = new float[frames.Length * classes];
        for (int t = 0; t < frames.Length; t++)
        {
            int at = frames[t].Length == 0 ? 0 : alphabet.IndexOf(frames[t], StringComparison.Ordinal) + 1;
            Assert.True(at >= 0, frames[t]);
            for (int c = 0; c < classes; c++)
            {
                values[(t * classes) + c] = (float)Math.Log(c == at ? sure : (1 - sure) / (classes - 1));
            }
        }

        return new PlateSequence(alphabet, frames.Length, values);
    }

    /// <summary>Sure characters, then one frame pair torn between two characters, then sure characters again.</summary>
    private static PlateSequence Doubtful(string before, (string First, double P, string Second, double Q) torn, string after)
    {
        int classes = Alphabet.Length + 1;
        PlateSequence head = Sequence(0.97, Frames(before)), tail = Sequence(0.97, Frames(after));
        var values = new List<float>();
        for (int t = 0; t < head.Frames; t++)
        {
            values.AddRange(Enumerable.Range(0, classes).Select(c => (float)head.LogProbability(t, c)));
        }

        float[] middle = new float[classes];
        int first = Alphabet.IndexOf(torn.First, StringComparison.Ordinal) + 1, second = Alphabet.IndexOf(torn.Second, StringComparison.Ordinal) + 1;
        double rest = (1 - torn.P - torn.Q) / (classes - 2);
        for (int c = 0; c < classes; c++)
        {
            middle[c] = (float)Math.Log(c == first ? torn.P : c == second ? torn.Q : rest);
        }

        float[] blank = [.. Enumerable.Range(0, classes).Select(c => (float)Math.Log(c == 0 ? 0.97 : 0.03 / (classes - 1)))];
        values.AddRange(middle);
        values.AddRange(middle);
        values.AddRange(blank);
        for (int t = 0; t < tail.Frames; t++)
        {
            values.AddRange(Enumerable.Range(0, classes).Select(c => (float)tail.LogProbability(t, c)));
        }

        return new PlateSequence(Alphabet, values.Count / classes, [.. values]);
    }

    private static string Generate(IReadOnlyList<string> template, Random random) => string.Concat(template.Select(set => set[random.Next(set.Length)]));
}
