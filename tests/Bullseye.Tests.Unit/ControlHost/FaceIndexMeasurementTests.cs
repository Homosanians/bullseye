using System.Diagnostics;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 17: the enrolled people's gallery (<see cref="FaceIndex"/>, brute force over every sample) timed on the machine that runs it,
/// for the plan's "index rebuild time per 100 identities" and the cost of matching one face against it. CI's unit stage leaves
/// Category=Measurement out; <c>tools/gate/measure-1h.sh bench</c> runs them. The vectors are synthetic unit vectors of the picks' 512, five
/// samples a person; no real face. Each records its figures through <see cref="BenchOutput"/> and checks one only when the owner's figure
/// for it is in the environment: none is guessed here.
/// </summary>
public sealed class FaceIndexMeasurementTests : IDisposable
{
    private const string Module = "faces";
    private const string Model = "bench-face-embed";
    private const int Dim = 512, SamplesEach = 5;

    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));

    public FaceIndexMeasurementTests() => _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
    }

    private static float[] UnitVector(Random random)
    {
        float[] vector = new float[Dim];
        for (int d = 0; d < Dim; d++)
        {
            vector[d] = (float)(random.NextDouble() - 0.5);
        }

        double norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        for (int d = 0; d < Dim; d++)
        {
            vector[d] = (float)(vector[d] / norm);
        }

        return vector;
    }

    /// <summary>
    /// The gallery is read again from <c>faces_samples</c> after every change to it (an enrolment, a sample added or removed, a delete or a
    /// merge). Timed at 100, 500 and 1,000 people (the median of five reads each), and one match of a face against the whole gallery.
    /// </summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public void Gallery_rebuild_and_one_match_per_100_people()
    {
        var random = new Random(17);
        var identities = new IdentityStore(_control, _time);
        var samples = new FaceSampleStore(_control, Module, _time);
        var index = new FaceIndex(samples);
        int people = 0;
        foreach (int target in new[] { 100, 500, 1_000 })
        {
            for (; people < target; people++)
            {
                Identity person = identities.Create(Module, "person", null, "bench");
                for (int s = 0; s < SamplesEach; s++)
                {
                    Assert.NotNull(samples.Add(person.Id, $"bench/{person.Id}/{s}.jpg", "upload", null, 0.5 + (s * 0.01), Model, "1", UnitVector(random), "bench"));
                }
            }

            var rebuilds = new List<double>();
            IReadOnlyList<GalleryFace> gallery = [];
            for (int run = 0; run < 5; run++)
            {
                index.Invalidate();
                var watch = Stopwatch.StartNew();
                gallery = index.Gallery();
                rebuilds.Add(watch.Elapsed.TotalMilliseconds);
            }

            Assert.Equal(target * SamplesEach, gallery.Count);
            var crop = new FaceCrop("bench", UnitVector(random), Model, "1", 0.9);
            var matches = new List<double>();
            for (int run = 0; run < 5; run++)
            {
                var watch = Stopwatch.StartNew();
                _ = FaceMatcher.Scores(crop, gallery);
                matches.Add(watch.Elapsed.TotalMilliseconds);
            }

            double rebuild = Median(rebuilds), match = Median(matches);
            BenchOutput.Record($"faces_gallery_{target}", ("people", target), ("samples", target * SamplesEach), ("rebuild_ms", rebuild),
                ("rebuild_ms_per_100_people", rebuild / target * 100), ("match_ms", match));
            CheckAgainst("BULLSEYE_FACES_REBUILD_MS_PER_100", rebuild / target * 100, "the rebuild per 100 people, ms,");
        }
    }

    private static double Median(List<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    private static void CheckAgainst(string variable, double value, string what)
    {
        string? figure = Environment.GetEnvironmentVariable(variable);
        if (figure is not null)
        {
            Assert.True(value <= double.Parse(figure, System.Globalization.CultureInfo.InvariantCulture), $"{what} {value:F2} is over {variable}={figure}.");
        }
    }
}
