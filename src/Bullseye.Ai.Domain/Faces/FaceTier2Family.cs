using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The faces module's tier-2 family (1h Task 4, D3): in each frame the detector looks for faces in the track's box widened by
/// <see cref="FaceModule.TargetMargin"/>; each face at least <c>faces.min_size</c> high is aligned from the frame's original pixels
/// (<see cref="FaceAlign"/>) and scored (<see cref="FaceQuality"/>). Once the job's frames are run, the best
/// <see cref="FaceModule.BestCrops"/> crops by quality are embedded, each answered with its own unit vector. A face below the least size
/// is never aligned or embedded, and a picture flagged enhanced is refused before anything looks at it. The vectors carry the embedder's
/// name and version, so vectors of different embedders are never compared. What loads the two models is given: ONNX Runtime on the
/// model library's files in the product, a fake in tests.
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
    /// Where faces are looked for: the track's box widened by <see cref="FaceModule.TargetMargin"/> on each side, inside the frame; the
    /// cut-out when the job has no box. Null when that has no pixels inside the frame.
    /// </summary>
    public static PixelRect? Region(Tier2Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        PixelRect box = frame.Target ?? frame.Area.Source;
        int x = frame.Target is null ? 0 : (int)Math.Round(box.Width * FaceModule.TargetMargin);
        int y = frame.Target is null ? 0 : (int)Math.Round(box.Height * FaceModule.TargetMargin);
        int x1 = Math.Clamp(box.X - x, 0, frame.Frame.Width), y1 = Math.Clamp(box.Y - y, 0, frame.Frame.Height);
        int x2 = Math.Clamp(box.Right + x, 0, frame.Frame.Width), y2 = Math.Clamp(box.Bottom + y, 0, frame.Frame.Height);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : null;
    }

    /// <summary>
    /// A face's value as the module stores it (the contract's <c>value_json</c>): <c>{"box": [x, y, w, h], "landmarks": [[x, y] x 5],
    /// "quality": q, "size_px": h, "detector": name}</c>, in the main frame's pixels.
    /// </summary>
    public static string ValueJson(FaceBox face, double quality, string detector)
    {
        ArgumentNullException.ThrowIfNull(face);
        var value = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["box"] = new[] { face.Rect.X, face.Rect.Y, face.Rect.Width, face.Rect.Height },
            ["landmarks"] = face.Landmarks.Select(point => new[] { Math.Round(point.X, 1), Math.Round(point.Y, 1) }).ToArray(),
            ["quality"] = Math.Round(quality, 4),
            ["size_px"] = face.Rect.Height,
            ["detector"] = detector,
        };
        return JsonSerializer.Serialize(value);
    }

    private sealed class Models(FaceStages stages) : ITier2Models
    {
        // Each finding's aligned crop and quality, for the job's reduction: the finding is the key, so a job that fails before its end
        // leaves nothing behind. A crop is 112 x 112 x 3 bytes.
        private readonly ConditionalWeakTable<Tier2Finding, Aligned> _aligned = [];

        // The vectors are the embedder's: they carry its name and version (the executor sends the models' own as the vector's model).
        public string Model => stages.Embedder.Model;

        public string ModelVersion => stages.Embedder.ModelVersion;

        public string Device { get; } = stages.Detector.Device == stages.Embedder.Device ? stages.Detector.Device : stages.Detector.Device + "+" + stages.Embedder.Device;

        public IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);

            // Never on an enhanced or upscaled picture: refused before the detector sees it.
            if (frame.Enhanced || Region(frame) is not { } region)
            {
                return [];
            }

            int least = MinSize(frame.Settings);
            var found = new List<Tier2Finding>();
            foreach (FaceBox face in stages.Detector.Detect(frame.Frame, region, cancellation))
            {
                if (face.Rect.Height < least || face.Rect.Width <= 0 || face.Landmarks.Count != FaceAlign.Template.Count)
                {
                    continue;
                }

                cancellation.ThrowIfCancellationRequested();
                byte[] crop = FaceAlign.Align(frame.Frame.Bgr.Span, frame.Frame.Width, frame.Frame.Height, face.Landmarks);
                double quality = FaceQuality.Score(face.Rect.Height, FaceQuality.Sharpness(crop, FaceAlign.Size), FaceQuality.Pose(face.Landmarks), face.Score);
                var finding = new Tier2Finding(FaceModule.Kind, ValueJson(face, quality, stages.Detector.Model), face.Score, face.Rect);
                _aligned.AddOrUpdate(finding, new Aligned(crop, quality));
                found.Add(finding);
            }

            return found;
        }

        /// <summary>The best <see cref="FaceModule.BestCrops"/> faces by quality, best first, each with its own unit vector.</summary>
        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found) => Conclude(found, default);

        /// <summary>The same, the job's cancellation stopping the embedder between crops and inside it.</summary>
        public IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(found);
            var faces = new List<(int Index, Aligned Face)>();
            for (int i = 0; i < found.Count; i++)
            {
                if (_aligned.TryGetValue(found[i], out Aligned? face))
                {
                    faces.Add((i, face));
                }
            }

            return [.. faces
                .OrderByDescending(each => each.Face.Quality)
                .ThenBy(each => each.Index)
                .Take(FaceModule.BestCrops)
                .Select(each =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    return new Tier2Conclusion(each.Index, found[each.Index].ValueJson, found[each.Index].Confidence)
                    {
                        Vector = TrackVector.Unit(stages.Embedder.Embed(each.Face.Crop, cancellation)),
                    };
                })];
        }

        public void Dispose()
        {
            stages.Detector.Dispose();
            stages.Embedder.Dispose();
        }

        private sealed record Aligned(byte[] Crop, double Quality);
    }
}
