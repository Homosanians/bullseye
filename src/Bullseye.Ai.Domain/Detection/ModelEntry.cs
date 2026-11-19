namespace Bullseye.Ai.Domain.Detection;

/// <summary>
/// One registry entry (D2). Data only: a new model of a known family is a new entry, never new code. Nothing in it names a
/// runtime's device: the device order is the AI host's configuration (D1).
/// </summary>
/// <param name="Name">The name <c>detection.model</c> takes.</param>
/// <param name="Version">Recorded with every derived value (the model-and-version rule).</param>
/// <param name="Family">yolox | yolo | yolo-e2e | detr | detr-post | colorblob.</param>
/// <param name="File">The model file, relative to its models directory; null for a family that has none (colorblob).</param>
/// <param name="Sha256">The file's SHA-256 in hex; the registry refuses a file that differs.</param>
/// <param name="InputWidth">The model's input width in pixels; with a <paramref name="Stride"/>, the widest input it is given.</param>
/// <param name="InputHeight">The model's input height in pixels; with a <paramref name="Stride"/>, the tallest input it is given.</param>
/// <param name="Resize">letterbox (centred, padded with grey 114) | stretch.</param>
/// <param name="ChannelOrder">rgb | bgr: the order of the input's three planes.</param>
/// <param name="Scale">Each 0..255 value is multiplied by it (1/255 or 1).</param>
/// <param name="Mean">Subtracted per channel after the scale, in the input's channel order; null for none.</param>
/// <param name="Std">Divided per channel after the mean; null for none.</param>
/// <param name="OutputNames">The output tensors, in the order the family's decoder takes them.</param>
/// <param name="Classes">The model's class indices mapped to our label and sub-label; an index not listed, or listed with no label, is dropped.</param>
/// <param name="Licence">The model's licence, recorded; it never refuses an entry.</param>
/// <param name="LicenceUrl">Where the licence is published.</param>
/// <param name="TrainingData">What the weights were trained on, recorded.</param>
/// <param name="Runtimes">The runtimes the file runs on ("onnx").</param>
/// <param name="SizeInput">
/// The name of an int64 <c>[1, 2]</c> input that takes the model's own input size as (width, height), in that order:
/// <c>orig_target_sizes</c> of the DETR deploy exports, so their boxes come back in input pixels. Null for none; any other
/// extra input refuses the model at load.
/// </param>
/// <param name="Task">
/// What the model does: <c>detect</c> for the detector <c>detection.model</c> names, or a module's task such as a plate
/// reader's. Null reads as <c>detect</c>. The detector's registry takes only <c>detect</c> entries.
/// </param>
/// <param name="Alphabet">
/// A fixed-slot reader's characters, in the order of its output (1f Task 11: the plate OCR's); a CTC reader's (<c>plate-ocr-ctc</c>), its
/// classes after the blank, which is its output's first; null for other models.
/// </param>
/// <param name="Slots">A fixed-slot reader's slot count; 0 for other models.</param>
/// <param name="Pad">The character of <see cref="Alphabet"/> that marks an empty slot; null for other models.</param>
/// <param name="EmbedModel">
/// An embedding tower's model (1g Task 4): the name its vectors carry, shared by the image and the text tower of one model, which must
/// also share <see cref="Version"/>; null for other models.
/// </param>
/// <param name="Gate">
/// A CTC plate reader's gate: the largest gap a plate format may have to be its read's (log-probability per frame), its calibration; 0 for
/// other models.
/// </param>
/// <param name="TextOrder">A CTC plate reader's output order: <c>ltr</c> (its frames read left to right) or <c>rtl</c>; null for other models.</param>
/// <param name="GateCalibrated">Whether a CTC plate reader's <see cref="Gate"/> was calibrated on real plates; until it is, its reads never alert.</param>
/// <param name="Stride">
/// 0 for a model of one fixed input size, <see cref="InputWidth"/> x <see cref="InputHeight"/>. Positive for a detector exported with a
/// dynamic input (2026-11-19, Ultralytics' rect inference): each frame size gets its own input, the frame letterboxed to fit
/// <see cref="InputWidth"/> x <see cref="InputHeight"/> and each side then rounded up to a multiple of the stride
/// (<see cref="Letterbox.InputFor"/>), so a 16:9 frame runs at 640 x 384 instead of 640 x 640 with grey bands.
/// </param>
public sealed record ModelEntry(
    string Name, string Version, string Family,
    string? File, string? Sha256,
    int InputWidth, int InputHeight, string Resize,
    string ChannelOrder, float Scale, float[]? Mean, float[]? Std,
    IReadOnlyList<string> OutputNames,
    IReadOnlyList<ClassMapping> Classes,
    string Licence, string? LicenceUrl, string TrainingData,
    IReadOnlyList<string> Runtimes,
    string? SizeInput = null,
    string? Task = null,
    string? Alphabet = null,
    int Slots = 0,
    string? Pad = null,
    string? EmbedModel = null,
    double Gate = 0,
    string? TextOrder = null,
    bool GateCalibrated = false,
    int Stride = 0)
{
    /// <summary>The task of the detector, and of an entry that names none.</summary>
    public const string DetectTask = "detect";

    public const string LetterboxResize = "letterbox";
    public const string StretchResize = "stretch";
    public const string Rgb = "rgb";
    public const string Bgr = "bgr";
}

/// <summary>One class of a model: its index in the model's output, its name there, and our label and sub-label (null label: dropped).</summary>
public sealed record ClassMapping(int Index, string Source, string? Label, string? SubLabel);
