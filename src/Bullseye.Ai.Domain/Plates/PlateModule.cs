namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The licence-plate module's names and the numbers its AI side works with (the picks of the plate model comparison).
/// The core names no module: only the plates code reads these.
/// </summary>
public static class PlateModule
{
    /// <summary>Its manifest id.</summary>
    public const string Id = "plates";

    /// <summary>Its enrichments' kind (the manifest's <c>tier2.kind</c>).</summary>
    public const string Kind = "plate";

    /// <summary>
    /// The key of a consensus read's value (the manifest's <c>tier2.consensusKey</c>): how many frames were pooled into it
    /// (<see cref="PlateConsensus"/>). A read without it is a frame's or the vote's, kept as the raw record.
    /// </summary>
    public const string ConsensusKey = "consensus";

    /// <summary>
    /// The key of a read's value that is true when it fitted no format (the manifest's <c>tier2.unfittedKey</c>): the ingest keeps it low at
    /// its own confidence.
    /// </summary>
    public const string UnfittedKey = "unfitted";

    /// <summary>
    /// The key of a read's value that is true when only its levelled read, its wide re-read or its look-alikes counted alike (0 and O)
    /// fitted a format, or its wide re-read read another plate (the manifest's <c>tier2.unsureKey</c>): the
    /// ingest keeps it low at its own confidence, so it is stored, searchable and shown, but never alerts.
    /// </summary>
    public const string UnsureKey = "unsure";

    /// <summary>The setting of the least plate height, in the main frame's pixels of the detector's box (<c>plates.min_height</c>).</summary>
    public const string MinHeightSetting = "plates.min_height";

    /// <summary>The setting of how sure the reader must be of a read before it can alert, 0.5 to 0.99 (<c>plates.min_confidence</c>).</summary>
    public const string MinConfidenceSetting = "plates.min_confidence";

    /// <summary>The setting of the formats tried, in the admin's order, as a JSON array of format ids (<c>plates.formats</c>).</summary>
    public const string FormatsSetting = "plates.formats";

    /// <summary>The setting of the admin's own formats, as a JSON array (<c>plates.own_formats</c>, <see cref="PlateFormats.Own"/>).</summary>
    public const string OwnFormatsSetting = "plates.own_formats";

    /// <summary>The model tasks of its catalogue entries (the manifest's <c>models</c>).</summary>
    public const string DetectTask = "plate_detect";

    public const string ReadTask = "plate_ocr";

    /// <summary>The plate detector's square input: oim-v9t-384's, the pick.</summary>
    public const int DetectorInput = 384;

    /// <summary>
    /// The largest cut-out the plate detector is handed: its recall falls from 0.92 at 640 px to 0.74 at 1280 px, and to 7 of
    /// 95 for plates under 20 px.
    /// </summary>
    public const int MaxCutOut = 800;
}
