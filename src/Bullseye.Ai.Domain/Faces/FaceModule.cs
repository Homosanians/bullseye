namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// What the AI host knows of the faces module (1h): its id, its model tasks, its enrichment kind and its constants (the 1h spike's picks,
/// the 1h spike notes). The core names no module: only the faces code reads these.
/// </summary>
public static class FaceModule
{
    /// <summary>Its manifest id.</summary>
    public const string Id = "faces";

    /// <summary>Its enrichments' kind: one per face crop kept (D6).</summary>
    public const string Kind = "face";

    /// <summary>The model library's task of the face detector (<c>models.json</c>, the manifest's <c>models</c>).</summary>
    public const string DetectTask = "face_detect";

    /// <summary>The model library's task of the face embedder.</summary>
    public const string EmbedTask = "face_embed";

    /// <summary>
    /// The setting of the least face height, in the main frame's pixels of the detector's box (<c>faces.min_size</c>). A face below it is
    /// neither aligned nor embedded.
    /// </summary>
    public const string MinSizeSetting = "faces.min_size";

    /// <summary>
    /// The setting of the middle tier (<c>faces.middle_tier</c>, 1h D5): <c>auto</c>, <c>on</c> or <c>off</c>. With it on, each face crop is
    /// checked by body re-ID within the job, and faces below <see cref="MinSizeSetting"/> are kept, marked small, for the middle tier.
    /// </summary>
    public const string MiddleTierSetting = "faces.middle_tier";

    /// <summary>
    /// <c>auto</c>'s line: the middle tier is on for a main stream of at most this many pixels ("4 MP or less": 2688 x 1520 is 4.09 million,
    /// a 5 MP 2592 x 1944 is 5.04 million). The job reads it off the decoded main-stream frame, so no stream size is sent.
    /// </summary>
    public const int MiddleTierMostPixels = 4_200_000;

    /// <summary>
    /// Whether the middle tier runs on a frame of <paramref name="width"/> x <paramref name="height"/> under the job's settings: <c>on</c>,
    /// or <c>auto</c> on a main stream of at most <see cref="MiddleTierMostPixels"/>. Off when the job sent no value (a control host before
    /// it). Case is ignored: the control host sends the setting's invariant text.
    /// </summary>
    public static bool MiddleTierOn(IReadOnlyDictionary<string, string> settings, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.TryGetValue(MiddleTierSetting, out string? mode))
        {
            return false;
        }

        return mode.Equals("on", StringComparison.OrdinalIgnoreCase)
            || (mode.Equals("auto", StringComparison.OrdinalIgnoreCase) && (long)width * height <= MiddleTierMostPixels);
    }

    /// <summary>Whether the job's settings set the middle tier <c>on</c> outright (not <c>auto</c>): then a missing re-ID model is reported.</summary>
    public static bool MiddleTierForced(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TryGetValue(MiddleTierSetting, out string? mode) && mode.Equals("on", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The key of a face's value that is true when the middle tier is set on but no body re-ID model was sent: the job runs single faces
    /// and the control host says the model is needed.
    /// </summary>
    public const string ReidMissingKey = "reid_missing";

    /// <summary>D3: the best this many face crops of a job are embedded, by quality (<see cref="FaceQuality"/>).</summary>
    public const int BestCrops = 3;

    /// <summary>
    /// The face detector's largest square canvas: SCRFD-500M at 320 (the spike's pick, 2026-11-23: 21 ms on the owner's server against 84
    /// at 640). A smaller region gets a canvas of its own size (<see cref="FaceCanvas"/>).
    /// </summary>
    public const int DetectorInput = 320;

    /// <summary>
    /// The canvas an uploaded photo's faces are counted on again (1h Q6): a background face too small for <see cref="DetectorInput"/>
    /// still counts, so a photo of two people is never one face. A multiple of <see cref="FaceCanvas.Multiple"/>.
    /// </summary>
    public const int PhotoCountInput = 640;

    /// <summary>
    /// How much the track's box is widened on each side, as a share of its size, before faces are looked for in it: the spike's cut-out
    /// margin (<c>faces_bench.py cut_out</c>), so a head at the box's edge is still inside.
    /// </summary>
    public const double TargetMargin = 0.1;

    /// <summary>
    /// The largest canvas the normal pass reads a head crop (<see cref="FaceHead"/>) on. A head crop's longer side is
    /// about four faces (a quarter of a person's box height, widened by half its width), so on 480 the face is about 120 px, past the
    /// embedder's 112: a larger canvas buys no better crop, while the detector's cost grows with the canvas's area (the 1h spike,
    /// SCRFD-500M on one thread: 4.6 ms at 320, 19.7 at 640, so about 10 at 480). A multiple of <see cref="FaceCanvas.Multiple"/>.
    /// </summary>
    public const int HeadCanvas = 480;

    /// <summary>
    /// How many times taller than wide a person's box must be for its faces to be looked for in its head crop: an upright person (a standing
    /// one is about 3 times, one cut at the knees about 2). A lower box not cut at the picture's bottom (a person lying, bending or sitting)
    /// may hold the head anywhere, so the whole box is read. A box cut at the bottom is judged by <see cref="FaceHead.Upright"/>.
    /// </summary>
    public const double UprightRatio = 2.0;
}
