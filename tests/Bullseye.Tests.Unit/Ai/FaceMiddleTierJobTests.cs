using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// 1h Task 6: the middle tier's half on the AI host. With <c>faces.middle_tier</c> on for the job's camera, each face crop is checked by
/// body re-ID against the body gallery of the job's other frames (the 2026-11-24 amendment: gallery, gates, top-3 score, link rule), and
/// faces below <c>faces.min_size</c> are kept, marked small, for the middle tier. Body vectors never leave the job. Synthetic faces and
/// bodies only: a face's id is its patch's red, a body's id the red of the bottom rows of the person's box.
/// </summary>
public sealed class FaceMiddleTierJobTests
{
    private const int Width = 320, Height = 240;
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    // A person's box well inside the frame and upright (h / w 2.2), so it passes the re-ID gates; the face at its top.
    private static readonly PixelRect Person = new(110, 10, 100, 220);
    private static readonly PixelRect Face = new(130, 20, 56, 56);

    [Fact]
    public void The_middle_tier_setting_is_the_catalogue_s_and_auto_follows_the_main_stream_size()
    {
        Assert.Equal(SettingPaths.FaceMiddleTier, FaceModule.MiddleTierSetting);
        Dictionary<string, string> Of(string value) => new(StringComparer.Ordinal) { [FaceModule.MiddleTierSetting] = value };

        // As the control host sends the enum (its invariant text) and as the codec names it.
        Assert.True(FaceModule.MiddleTierOn(Of("Auto"), 2688, 1520));
        Assert.True(FaceModule.MiddleTierOn(Of("auto"), 1920, 1080));
        Assert.False(FaceModule.MiddleTierOn(Of("Auto"), 2592, 1944));
        Assert.True(FaceModule.MiddleTierOn(Of("On"), 3840, 2160));
        Assert.False(FaceModule.MiddleTierOn(Of("Off"), 1920, 1080));

        // A control host that sent no value (before 1h Task 6) runs single faces only.
        Assert.False(FaceModule.MiddleTierOn(new Dictionary<string, string>(), 1920, 1080));
    }

    [Fact]
    public void The_reid_model_loads_only_for_middle_tier_cameras()
    {
        var family = new FakeFaceFamily { Faces = [new FakeFace(Face, 0.9)], WithBody = true };
        using ITier2Models models = family.Load(default);

        models.Conclude(models.Run(Frame(face: 10, body: 7, middleTier: "Off"), default));
        Assert.Equal(0, family.BodyLoads);
        Assert.Equal(0, family.BodyRuns);

        models.Conclude(models.Run(Frame(face: 10, body: 7, middleTier: "On"), default));
        models.Conclude(models.Run(Frame(face: 10, body: 7, middleTier: "On"), default));
        Assert.Equal(1, family.BodyLoads);
        Assert.Equal(2, family.BodyRuns);
    }

    [Fact]
    public void A_crop_from_another_person_in_a_switched_track_scores_low()
    {
        var family = new FakeFaceFamily { Faces = [new FakeFace(Face, 0.9)], WithBody = true };
        using ITier2Models models = family.Load(default);

        // Four frames of one track: the body is person 7 in three, and the tracker switched to person 9 in the third. The switched frame's
        // face is the sharpest, so it is among the best three crops.
        (byte Body, byte Contrast)[] frames = [(7, 20), (7, 30), (9, 60), (7, 40)];
        var found = new List<Tier2Finding>();
        for (int i = 0; i < frames.Length; i++)
        {
            found.AddRange(models.Run(Frame(face: 10, body: frames[i].Body, middleTier: "On", at: T0.AddSeconds(i), contrast: frames[i].Contrast), default));
        }

        IReadOnlyList<Tier2Conclusion> answer = models.Conclude(found);

        Assert.Equal(3, answer.Count);
        Tier2Conclusion switched = Assert.Single(answer, conclusion => conclusion.Finding == 2);
        JsonElement value = JsonDocument.Parse(switched.ValueJson).RootElement;
        Assert.True(value.GetProperty("middle_tier").GetBoolean());
        Assert.False(value.GetProperty("body_linked").GetBoolean());
        Assert.True(value.GetProperty("body").GetDouble() < BodyReid.OsnetX025Threshold);
        Assert.All(answer.Where(conclusion => conclusion.Finding != 2), conclusion =>
        {
            JsonElement same = JsonDocument.Parse(conclusion.ValueJson).RootElement;
            Assert.True(same.GetProperty("body_linked").GetBoolean());
            Assert.True(same.GetProperty("body").GetDouble() >= BodyReid.OsnetX025Threshold);
        });
    }

    [Fact]
    public void No_body_vector_leaves_the_job()
    {
        var family = new FakeFaceFamily { Faces = [new FakeFace(Face, 0.9)], WithBody = true };
        using ITier2Models models = family.Load(default);
        var found = new List<Tier2Finding>();
        for (int i = 0; i < 3; i++)
        {
            found.AddRange(models.Run(Frame(face: 10, body: 7, middleTier: "On", at: T0.AddSeconds(i)), default));
        }

        IReadOnlyList<Tier2Conclusion> answer = models.Conclude(found);

        float[] body = FakeFaceFamily.BodyVectorOf(7);
        Assert.NotEmpty(answer);
        Assert.All(answer, conclusion =>
        {
            // The vector sent is the face's, never the body's; the value holds one score, no array.
            Assert.Equal(1.0, Cosine(FakeFaceFamily.VectorOf(10), conclusion.Vector!), 5);
            Assert.True(Math.Abs(Cosine(body, conclusion.Vector!)) < 0.5);
            JsonElement value = JsonDocument.Parse(conclusion.ValueJson).RootElement;
            Assert.Equal(JsonValueKind.Number, value.GetProperty("body").ValueKind);
            Assert.DoesNotContain(value.EnumerateObject(), property => property.Value.ValueKind == JsonValueKind.Array
                && property.Value.GetArrayLength() > 10);
        });
    }

    [Fact]
    public void A_face_below_min_size_is_kept_small_only_for_the_middle_tier()
    {
        var small = new PixelRect(140, 20, 24, 24);
        var family = new FakeFaceFamily { Faces = [new FakeFace(small, 0.9)], WithBody = true };
        using ITier2Models models = family.Load(default);

        Assert.Empty(models.Run(Frame(face: 10, body: 7, middleTier: "Off", minSize: "32", faceRect: small), default));

        Tier2Finding kept = Assert.Single(models.Run(Frame(face: 10, body: 7, middleTier: "On", minSize: "32", faceRect: small), default));
        Assert.True(JsonDocument.Parse(kept.ValueJson).RootElement.GetProperty("small").GetBoolean());
    }

    [Fact]
    public void Auto_without_the_reid_model_runs_single_faces_only()
    {
        var small = new PixelRect(140, 90, 24, 24);
        var family = new FakeFaceFamily { Faces = [new FakeFace(Face, 0.9), new FakeFace(small, 0.9)] };
        using ITier2Models models = family.Load(default);

        IReadOnlyList<Tier2Finding> found = models.Run(Frame(face: 10, body: 7, middleTier: "Auto", minSize: "32"), default);

        Tier2Finding kept = Assert.Single(found);
        Assert.Equal(Face, kept.Crop);
        JsonElement value = JsonDocument.Parse(Assert.Single(models.Conclude(found)).ValueJson).RootElement;
        Assert.False(value.TryGetProperty("middle_tier", out _));
        Assert.False(value.TryGetProperty("reid_missing", out _));
    }

    [Fact]
    public void On_without_the_reid_model_says_the_model_is_needed()
    {
        var family = new FakeFaceFamily { Faces = [new FakeFace(Face, 0.9)] };
        using ITier2Models models = family.Load(default);

        Tier2Conclusion answer = Assert.Single(models.Conclude(models.Run(Frame(face: 10, body: 7, middleTier: "On"), default)));

        JsonElement value = JsonDocument.Parse(answer.ValueJson).RootElement;
        Assert.True(value.GetProperty("reid_missing").GetBoolean());
        Assert.False(value.TryGetProperty("middle_tier", out _));
    }

    [Fact]
    public void With_the_middle_tier_off_a_crop_carries_no_body_check()
    {
        var family = new FakeFaceFamily { Faces = [new FakeFace(Face, 0.9)], WithBody = true };
        using ITier2Models models = family.Load(default);

        Tier2Conclusion answer = Assert.Single(models.Conclude(models.Run(Frame(face: 10, body: 7, middleTier: "Off"), default)));

        JsonElement value = JsonDocument.Parse(answer.ValueJson).RootElement;
        Assert.False(value.TryGetProperty("middle_tier", out _));
        Assert.False(value.TryGetProperty("body", out _));
    }

    private static double Cosine(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();

    private static Tier2Frame Frame(byte face, byte body, string middleTier, DateTimeOffset? at = null, byte contrast = 40, string? minSize = null,
        PixelRect? faceRect = null)
    {
        byte[] bgr = new byte[Width * Height * 3];
        FakeFaceFamily.PaintBody(bgr, Width, Person, body);
        FakeFaceFamily.Paint(bgr, Width, faceRect ?? Face, face, contrast);
        DateTimeOffset when = at ?? T0;
        var frame = new DecodedFrame(when, Width, Height, bgr, new GreyPlane(8, 8, new byte[64]));
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { [FaceModule.MiddleTierSetting] = middleTier };
        if (minSize is not null)
        {
            settings[FaceModule.MinSizeSetting] = minSize;
        }

        return new Tier2Frame(frame, CutOut.Around(new Box(0.3f, 0.04f, 0.7f, 0.96f), Width, Height, FaceModule.DetectorInput), when)
        {
            Settings = settings,
            Target = Person,
            Label = "person",
        };
    }
}
