using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Plates;

/// <summary>A plate the finder found: where, in the frame's own pixels, and its score.</summary>
public readonly record struct PlateBox(PixelRect Rect, double Score);

/// <summary>A loaded model that finds plates (the plate detector). One call at a time; disposing it unloads it.</summary>
public interface IPlateFinder : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    string Device { get; }

    /// <summary>The plates in the cut-out <paramref name="area"/> of the frame, in the frame's pixels, best first.</summary>
    IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation);
}

/// <summary>A loaded model that reads a plate (the fixed-slot OCR). One call at a time; disposing it unloads it.</summary>
public interface IPlateReader : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    string Device { get; }

    /// <summary>Reads the plate at <paramref name="plate"/> (the frame's pixels): every slot's probabilities, for the formats to be decoded from.</summary>
    PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation);

    /// <summary>
    /// Reads the plate again, rotated back to level by the slope of its rows; null when it lies level enough to be read once, or the
    /// reader does not level plates. The family keeps whichever of the two reads fits a format, the surer when both do.
    /// </summary>
    PlateOutput? ReadLevelled(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => null;

    /// <summary>
    /// Reads the plate again from a crop wider to its sides, for a read the box may have cut short; null when the reader does not read
    /// wide. The family decides which read to keep (<see cref="PlateTier2Family.Widened"/>).
    /// </summary>
    PlateOutput? ReadWide(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => null;
}

/// <summary>
/// The plates' models, loaded together: the finder, the fixed-slot reader, and the CTC readers of other scripts the model library sent
/// (none when it sent none), each read only for a format the fixed-slot reader cannot read (<see cref="PlateReaders"/>).
/// </summary>
public sealed record PlateStages(IPlateFinder Finder, IPlateReader Reader)
{
    public IReadOnlyList<IPlateSequenceReader> SequenceReaders { get; init; } = [];
}
