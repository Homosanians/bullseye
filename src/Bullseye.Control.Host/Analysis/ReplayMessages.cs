using System.Text.Json.Serialization;
using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// A message of a replay's socket (<c>events/stream?replay=</c>): <c>{"type":"replayTrace","replayId",…}</c>, one per batch of the AI
/// host, in the web's field names. Every field of a record is written, defaults too (proto3 leaves them out); <c>start</c> and
/// <c>end</c> only on the batch that carries them, never as null.
/// </summary>
public sealed record ReplayTraceMessage(
    string Type,
    string ReplayId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReplayStartModel? Start,
    IReadOnlyList<TraceRecordModel> Records,
    long ReachedMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReplayEndModel? End,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReplayProgressModel? Progress = null)
{
    public const string TypeName = "replayTrace";

    /// <summary>The track hold the web reads for "nothing held it" (the proto leaves it empty).</summary>
    public const string NoHold = "none";

    /// <summary>
    /// The message for <paramref name="batch"/>, or for an end the control host writes itself (<paramref name="end"/>, with
    /// <paramref name="reached"/> the footage time done so far).
    /// </summary>
    public static ReplayTraceMessage Of(string replayId, ReplayBatch? batch, ReplayEnd? end = null, long reached = 0)
    {
        ReplayEnd? last = batch?.End ?? end;
        return new ReplayTraceMessage(
            TypeName,
            replayId,
            batch?.Start is { } start ? new ReplayStartModel(start.Stream, start.Width, start.Height, start.Model, start.ModelVersion) : null,
            batch is null ? [] : [.. batch.Records.Select(Record)],
            batch?.ReachedUnixMs is { } at && at > 0 ? at : reached,
            last is null ? null : new ReplayEndModel(last.State, last.Reason, last.FragmentsSkipped),
            batch?.Progress is { } progress ? new ReplayProgressModel(progress.Phase, progress.Model) : null);
    }

    private static TraceRecordModel Record(TraceRecord record) => new(
        record.AtUnixMs,
        record.Stage,
        record.Code,
        record.Value,
        record.Line,
        [.. record.Boxes.Select(box => new TraceBoxModel(box.X1, box.Y1, box.X2, box.Y2, box.Score, box.Label, box.Code, box.Track))],
        record.Track,
        record.ZoneId,
        Convert.ToBase64String(record.Cells.Span),
        record.Weak,
        record.Hold.Length == 0 && record.Stage == "track" ? NoHold : record.Hold);
}

/// <summary>The first batch's <c>start</c>: the stream read, its decoded size, and the model.</summary>
public sealed record ReplayStartModel(string Stream, int Width, int Height, string Model, string ModelVersion);

/// <summary>
/// What the replay waits for before its first footage, on a message of its own: <c>loading_model</c> (its own model, named) or
/// <c>waiting_detector</c> (live cameras hold the detector).
/// </summary>
public sealed record ReplayProgressModel(string Phase, string Model);

/// <summary>The last batch's <c>end</c>: <c>done</c>, <c>cancelled</c> or <c>failed</c>, the reason (empty when done with all of it), and the fragments skipped.</summary>
public sealed record ReplayEndModel(string State, string Reason, int FragmentsSkipped);

/// <summary>One verdict as the web reads it (<c>TraceRecord</c>): <c>cells</c> is the motion sample's 18 bytes in base64.</summary>
public sealed record TraceRecordModel(
    long AtMs,
    string Stage,
    string Code,
    float Value,
    float Line,
    IReadOnlyList<TraceBoxModel> Boxes,
    long Track,
    string ZoneId,
    string Cells,
    bool Weak,
    string Hold);

/// <summary>A box in frame fractions, with its score, label, verdict and track (0: none).</summary>
public sealed record TraceBoxModel(float X1, float Y1, float X2, float Y2, float Score, string Label, string Code, long Track);
