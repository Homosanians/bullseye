using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// What a CTC reader gives for one plate (the plate scripts spike, 2026-11-14): for each of its <see cref="Frames"/>, left to right, a
/// log-probability for its blank (class 0) and for every character of its <see cref="Alphabet"/> (classes 1 on). The formats are decoded
/// from all of them (<see cref="PlateDecoder.DecodeSequence"/>), never from the likeliest characters alone.
/// </summary>
public sealed class PlateSequence
{
    /// <summary>The least probability counted, so a class the reader gives none costs a finite amount (the spike's clip).</summary>
    internal const double Floor = 1e-9;

    private readonly float[] _logProbabilities;

    /// <exception cref="ArgumentException">The values are not <paramref name="frames"/> × (the alphabet's length + 1).</exception>
    public PlateSequence(string alphabet, int frames, ReadOnlySpan<float> logProbabilities)
    {
        ArgumentNullException.ThrowIfNull(alphabet);
        if (frames < 0 || logProbabilities.Length != frames * (alphabet.Length + 1))
        {
            throw new ArgumentException($"The output has {logProbabilities.Length} values, not {frames} frames of {alphabet.Length + 1} classes.", nameof(logProbabilities));
        }

        Alphabet = alphabet;
        Frames = frames;
        _logProbabilities = logProbabilities.ToArray();
    }

    /// <summary>The reader's characters, after its blank.</summary>
    public string Alphabet { get; }

    public int Frames { get; }

    /// <summary>The blank and the alphabet's characters.</summary>
    public int Classes => Alphabet.Length + 1;

    /// <summary>
    /// The log-probability of class <paramref name="cls"/> (0 the blank) in frame <paramref name="frame"/>, at least log 1e-9 and at most
    /// 0. A value that is not a number (a model fault) counts as the least, so one bad value costs its read, never the job.
    /// </summary>
    public double LogProbability(int frame, int cls)
    {
        float value = _logProbabilities[(frame * Classes) + cls];
        return float.IsNaN(value) ? Math.Log(Floor) : Math.Clamp(value, Math.Log(Floor), 0);
    }
}

/// <summary>
/// A loaded CTC plate reader (the <c>plate-ocr-ctc</c> family): one of a script, chosen for the formats whose letters the fixed-slot reader
/// cannot give (<see cref="PlateReaders"/>). One call at a time; disposing it unloads it.
/// </summary>
public interface IPlateSequenceReader : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    /// <summary>Its characters after its blank, as its output's classes 1 on: what decides the formats it can read.</summary>
    string Alphabet { get; }

    /// <summary>The largest gap a format may have to be its read's: the reader's calibration, from its catalogue entry.</summary>
    double Gate { get; }

    /// <summary>Whether <see cref="Gate"/> was calibrated on real plates (its entry's <c>gateCalibrated</c>); until it is, its reads never alert.</summary>
    bool Calibrated { get; }

    /// <summary>Reads the plate at <paramref name="plate"/> (the frame's pixels): every frame's log-probabilities, for the formats to be decoded from.</summary>
    PlateSequence Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation);
}

/// <summary>
/// The reader that decided a read when it is not the job's fixed-slot reader (a CTC reader of another script): its model and version, and
/// whether its gate is calibrated on real plates. Recorded in the read's value, so the truth of who read it is kept.
/// </summary>
public sealed record PlateDecider(string Model, string ModelVersion, bool Calibrated);

/// <summary>
/// Which reader reads a format (the plate scripts spike's "per-script reader chosen by the camera's formats"), decided by
/// the format's characters alone, so no country is named in code: the fixed-slot reader (cct-xs-v2, 0-9 and A-Z) every format it can read,
/// a format with letters outside it the first CTC reader whose characters cover all of its, none when no reader does (the format is passed
/// over, as before). Pure.
/// </summary>
public static class PlateReaders
{
    /// <summary>What <see cref="ReaderFor"/> answers for the fixed-slot reader.</summary>
    public const int SlotReader = -1;

    /// <summary>
    /// The reader of <paramref name="format"/>: <see cref="SlotReader"/>, the index of one of <paramref name="sequenceAlphabets"/>, or null
    /// for none.
    /// </summary>
    public static int? ReaderFor(PlateFormat format, string slotAlphabet, IReadOnlyList<string> sequenceAlphabets)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(slotAlphabet);
        ArgumentNullException.ThrowIfNull(sequenceAlphabets);
        if (format.Unreadable(slotAlphabet).Length == 0)
        {
            return SlotReader;
        }

        for (int i = 0; i < sequenceAlphabets.Count; i++)
        {
            if (format.Unreadable(Characters(sequenceAlphabets[i])).Length == 0)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// A CTC reader's characters as a plate's: each in upper case (a reader of a script with cases gives both, and a plate prints capitals),
    /// then the format's fold.
    /// </summary>
    public static string Characters(string alphabet)
    {
        ArgumentNullException.ThrowIfNull(alphabet);
        return string.Create(alphabet.Length, alphabet, static (span, text) =>
        {
            for (int i = 0; i < text.Length; i++)
            {
                span[i] = char.ToUpperInvariant(text[i]);
            }
        });
    }
}
