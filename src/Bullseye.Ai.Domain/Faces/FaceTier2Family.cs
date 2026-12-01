using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The faces module's tier-2 family (1h Task 4, D3): in each frame the detector looks for faces in an upright person's head crop, else in
/// the track's box widened by <see cref="FaceModule.TargetMargin"/> (<see cref="Region"/>); each face at least <c>faces.min_size</c> high is aligned from the frame's original pixels
/// (<see cref="FaceAlign"/>) and scored (<see cref="FaceQuality"/>); a detection that is not a face (<see cref="FaceShape"/>: the detector
/// unsure, or landmarks no face has) is dropped first. Once the job's frames are run, the best
/// <see cref="FaceModule.BestCrops"/> crops by quality are embedded, each answered with its own unit vector. A face below the least size
/// is never aligned or embedded, and a picture flagged enhanced is refused before anything looks at it. The vectors carry the embedder's
/// name and version, so vectors of different embedders are never compared. What loads the two models is given: ONNX Runtime on the
/// model library's files in the product, a fake in tests.
/// <para>
/// The middle tier's half (1h Task 6, D5 as amended on 2026-11-24), on a camera where <see cref="FaceModule.MiddleTierOn"/>: a face below
/// the least size is kept too, marked <c>small</c> (it only links the track: it never names or suggests), and each frame with a face has its person crop (the track's box)
/// run through body re-ID once it passes <see cref="ReidGates"/>. Each answered crop is then scored against a body gallery of the job's
/// other frames (<see cref="ReidGallery"/>, built in time order: the first vector, then each one <see cref="ReidLink"/> links), and its value
/// gains <c>middle_tier</c>, <c>body</c> (the top-3 score, null when unchecked) and <c>body_linked</c>. The body vectors never leave the
/// job (1h Q4): only the scores do. A job holds one track and its frames carry no other person's box, so the overlap gate has nothing to
/// compare with and the link's margin over a next track holds; the job's track is confirmed, so the detector-confidence gate is met.
/// </para>
/// </summary>
public sealed class FaceTier2Family : ITier2Family
{
    private readonly Func<CancellationToken, FaceStages> _load;

    /// <param name="load">Loads the detector and the embedder; throws when they cannot be loaded (the job fails "model").</param>
    public FaceTier2Family(Func<CancellationToken, FaceStages> load)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
    }

    public string ModuleId => FaceModule.Id;

    public int InputSize => FaceModule.DetectorInput;

    public ITier2Models Load(CancellationToken cancellation) => new Models(_load(cancellation));

    /// <summary>The least face height of the job's settings; 0 (every face is kept) when it sent none.</summary>
    public static int MinSize(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TryGetValue(FaceModule.MinSizeSetting, out string? text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int size) ? Math.Max(0, size) : 0;
    }

    /// <summary>
    /// Where faces are looked for and on what canvas. An upright person (<see cref="FaceModule.UprightRatio"/>) whose
    /// widened box would be shrunk onto <see cref="FaceModule.DetectorInput"/>: their head crop (<see cref="FaceHead"/>) on a canvas of its own
    /// size up to <see cref="FaceModule.HeadCanvas"/>, so a near face keeps its pixels. Otherwise the track's box widened by
    /// <see cref="FaceModule.TargetMargin"/> on each side, inside the frame, on <see cref="FaceModule.DetectorInput"/>: a box read unshrunk
    /// anyway, or a person lying, bending or cut at the chest, whose head may lie anywhere in it; the cut-out when the job has no box. The
    /// faces found are in the frame's pixels either way, and aligned from them. Null when the region has no pixels inside the frame.
    /// </summary>
    public static (PixelRect Region, int Canvas)? Region(Tier2Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (Whole(frame) is not { } whole)
        {
            return null;
        }

        if (frame.Target is { } person
            && person.Height >= FaceModule.UprightRatio * person.Width
            && Math.Max(whole.Width, whole.Height) > FaceModule.DetectorInput
            && FaceHead.Region(person, frame.Frame.Width, frame.Frame.Height) is { } head)
        {
            return (head, FaceModule.HeadCanvas);
        }

        return (whole, FaceModule.DetectorInput);
    }

    /// <summary>The track's box widened by <see cref="FaceModule.TargetMargin"/> on each side, inside the frame; the cut-out without a box.</summary>
    private static PixelRect? Whole(Tier2Frame frame)
    {
        PixelRect box = frame.Target ?? frame.Area.Source;
        int x = frame.Target is null ? 0 : (int)Math.Round(box.Width * FaceModule.TargetMargin);
        int y = frame.Target is null ? 0 : (int)Math.Round(box.Height * FaceModule.TargetMargin);
        int x1 = Math.Clamp(box.X - x, 0, frame.Frame.Width), y1 = Math.Clamp(box.Y - y, 0, frame.Frame.Height);
        int x2 = Math.Clamp(box.Right + x, 0, frame.Frame.Width), y2 = Math.Clamp(box.Bottom + y, 0, frame.Frame.Height);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : null;
    }

    /// <summary>
    /// A face's value as the module stores it (the contract's <c>value_json</c>): <c>{"box": [x, y, w, h], "landmarks": [[x, y] x 5],
    /// "quality": q, "factors": {"size", "sharpness", "frontal", "detector"}, "size_px": h, "detector": name}</c>, in the main frame's
    /// pixels. The factors are the quality's parts (<see cref="FaceQualityFactors"/>): the control host says by them why a face is unclear.
    /// </summary>
    public static string ValueJson(FaceBox face, FaceQualityFactors factors, string detector)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentNullException.ThrowIfNull(factors);
        var value = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["box"] = new[] { face.Rect.X, face.Rect.Y, face.Rect.Width, face.Rect.Height },
            ["landmarks"] = face.Landmarks.Select(point => new[] { Math.Round(point.X, 1), Math.Round(point.Y, 1) }).ToArray(),
            ["quality"] = Math.Round(factors.Score, 4),
            ["factors"] = new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["size"] = Math.Round(factors.Size, 4),
                ["sharpness"] = Math.Round(factors.Sharpness, 4),
                ["frontal"] = Math.Round(factors.Frontal, 4),
                ["detector"] = Math.Round(factors.Detector, 4),
            },
            ["size_px"] = face.Rect.Height,
            ["detector"] = detector,
        };
        return JsonSerializer.Serialize(value);
    }

    private sealed class Models(FaceStages stages) : ITier2Models, IFacePhotoCount
    {
        public int CountFaces(Tier2Frame frame, int maxSide, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            return frame.Enhanced ? 0 : stages.Detector.Detect(frame.Frame, new PixelRect(0, 0, frame.Frame.Width, frame.Frame.Height), maxSide, cancellation).Count;
        }

        // Each finding's aligned crop and quality, for the job's reduction: the finding is the key, so a job that fails before its end
        // leaves nothing behind. A crop is 112 x 112 x 3 bytes.
        private readonly ConditionalWeakTable<Tier2Finding, Aligned> _aligned = [];

        // The body re-ID model, loaded at the first middle-tier frame (null after that when none was sent).
        private readonly Lock _bodyGate = new();
        private IBodyEmbedder? _body;
        private bool _bodyLoaded;

        // The vectors are the embedder's: they carry its name and version (the executor sends the models' own as the vector's model).
        public string Model => stages.Embedder.Model;

        public string ModelVersion => stages.Embedder.ModelVersion;

        public string Device { get; } = stages.Detector.Device == stages.Embedder.Device ? stages.Detector.Device : stages.Detector.Device + "+" + stages.Embedder.Device;

        public IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (frame.Measure)
            {
                // A measurement reads the head crop at its own resolution and keeps nothing (FaceMeasure).
                return frame.Enhanced || FaceMeasure.Read(frame, stages.Detector, cancellation) is not { } measured ? [] : [measured];
            }

            // Never on an enhanced or upscaled picture: refused before the detector sees it.
            if (frame.Enhanced || Region(frame) is not (var region, var canvas))
            {
                return [];
            }

            int least = MinSize(frame.Settings);
            // The middle tier needs the body re-ID model: auto without it runs single faces; on without it says the model is needed.
            bool wanted = FaceModule.MiddleTierOn(frame.Settings, frame.Frame.Width, frame.Frame.Height);
            bool middle = wanted && Embedder(cancellation) is not null;
            bool missing = wanted && !middle && FaceModule.MiddleTierForced(frame.Settings);
            var found = new List<Tier2Finding>();
            Body? body = null;
            foreach (FaceBox face in stages.Detector.Detect(frame.Frame, region, canvas, cancellation))
            {
                bool small = face.Rect.Height < least;
                if ((small && !middle) || face.Rect.Width <= 0 || face.Landmarks.Count != FaceAlign.Template.Count)
                {
                    continue;
                }

                // Not a face: the detector unsure, or landmarks no face has (a hat, the back of a head).
                if (FaceShape.Judge(face) != FaceShapeFault.None)
                {
                    continue;
                }

                cancellation.ThrowIfCancellationRequested();

                // The frame's person crop goes through body re-ID once, at its first face kept.
                body ??= middle ? new Body(BodyVector(frame, cancellation)) : null;
                byte[] crop = FaceAlign.Align(frame.Frame.Bgr.Span, frame.Frame.Width, frame.Frame.Height, face.Landmarks);
                FaceQualityFactors factors = FaceQuality.Factors(face.Rect.Height, FaceQuality.Sharpness(crop, FaceAlign.Size), FaceQuality.Pose(face.Landmarks),
                    face.Score);
                double quality = factors.Score;
                string value = ValueJson(face, factors, stages.Detector.Model);
                if (small || missing)
                {
                    var marked = (JsonObject)JsonNode.Parse(value)!;
                    if (small)
                    {
                        marked["small"] = true;
                    }

                    if (missing)
                    {
                        marked[FaceModule.ReidMissingKey] = true;
                    }

                    value = marked.ToJsonString();
                }

                var finding = new Tier2Finding(FaceModule.Kind, value, face.Score, face.Rect);
                _aligned.AddOrUpdate(finding, new Aligned(crop, quality, frame.At, body));
                found.Add(finding);
            }

            return found;
        }

        /// <summary>
        /// The frame's person crop as a unit body vector; null when there is no box, it fails a gate, or no body re-ID model was sent.
        /// The model is loaded at the first call, so a camera without the middle tier never loads it.
        /// </summary>
        private float[]? BodyVector(Tier2Frame frame, CancellationToken cancellation)
        {
            if (frame.Target is not { } person
                || ReidGates.Check(person, 1, [], frame.Frame.Width, frame.Frame.Height) != ReidGate.Passed
                || Embedder(cancellation) is not { } embedder)
            {
                return null;
            }

            int width = frame.Frame.Width;
            byte[] pixels = new byte[person.Width * person.Height * 3];
            ReadOnlySpan<byte> source = frame.Frame.Bgr.Span;
            for (int y = 0; y < person.Height; y++)
            {
                source.Slice((((person.Y + y) * width) + person.X) * 3, person.Width * 3).CopyTo(pixels.AsSpan(y * person.Width * 3));
            }

            return BodyReid.Normalise(embedder.Embed(pixels, person.Width, person.Height, cancellation));
        }

        private IBodyEmbedder? Embedder(CancellationToken cancellation)
        {
            lock (_bodyGate)
            {
                if (!_bodyLoaded)
                {
                    _body = stages.Body?.Invoke(cancellation);
                    _bodyLoaded = true;
                }

                return _body;
            }
        }

        /// <summary>
        /// The answered crop's body check, as its value carries it: its top-3 score against a gallery of the job's other frames (the first
        /// vector, then each one linked, in time order) and whether it is linked. Null score when its frame or every other frame was unchecked.
        /// </summary>
        private (double? Score, bool Linked) BodyCheck(Aligned face, IReadOnlyList<Aligned> frames)
        {
            if (face.Body?.Vector is not { } own || _body is null || BodyReid.ThresholdOf(_body.Model) is not { } threshold)
            {
                return (null, false);
            }

            var gallery = new ReidGallery();
            foreach (Aligned other in frames.Where(each => each.At != face.At && each.Body?.Vector is not null).OrderBy(each => each.At))
            {
                if (gallery.Count == 0 || gallery.Score(other.Body!.Vector) >= threshold)
                {
                    gallery.Admit(other.Body!.Vector);
                }
            }

            if (gallery.Score(own) is not { } score)
            {
                return (null, false);
            }

            return (score, ReidLink.Decide([("track", score)], threshold).Track is not null);
        }

        /// <summary>The best <see cref="FaceModule.BestCrops"/> faces by quality, best first, each with its own unit vector.</summary>
        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found) => Conclude(found, default);

        /// <summary>The same, the job's cancellation stopping the embedder between crops and inside it.</summary>
        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(found);
            if (found.Any(finding => finding.Kind == FaceMeasure.Kind))
            {
                return FaceMeasure.Conclude(found);
            }

            var faces = new List<(int Index, Aligned Face)>();
            for (int i = 0; i < found.Count; i++)
            {
                if (_aligned.TryGetValue(found[i], out Aligned? face))
                {
                    faces.Add((i, face));
                }
            }

            // One body vector per frame: frames with several faces share theirs.
            Aligned[] frames = [.. faces.Select(each => each.Face).DistinctBy(each => each.At)];
            return [.. faces
                .OrderByDescending(each => each.Face.Quality)
                .ThenBy(each => each.Index)
                .Take(FaceModule.BestCrops)
                .Select(each =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    string value = found[each.Index].ValueJson;
                    if (each.Face.Body is not null)
                    {
                        (double? score, bool linked) = BodyCheck(each.Face, frames);
                        var checkedValue = (JsonObject)JsonNode.Parse(value)!;
                        checkedValue["middle_tier"] = true;
                        checkedValue["body"] = score is { } s ? Math.Round(s, 4) : null;
                        checkedValue["body_linked"] = linked;
                        value = checkedValue.ToJsonString();
                    }

                    return new Tier2Conclusion(each.Index, value, found[each.Index].Confidence)
                    {
                        Vector = TrackVector.Unit(stages.Embedder.Embed(each.Face.Crop, cancellation)),
                    };
                })];
        }

        public void Dispose()
        {
            stages.Detector.Dispose();
            stages.Embedder.Dispose();
            lock (_bodyGate)
            {
                _body?.Dispose();
                _body = null;
            }
        }

        /// <summary>A kept face's aligned crop and quality, its frame's moment, and its frame's body check (null: the middle tier is off).</summary>
        private sealed record Aligned(byte[] Crop, double Quality, DateTimeOffset At, Body? Body);

        /// <summary>A frame's body vector; null inside when the frame's person crop could not be checked. Never leaves the job.</summary>
        private sealed record Body(float[]? Vector);
    }
}
