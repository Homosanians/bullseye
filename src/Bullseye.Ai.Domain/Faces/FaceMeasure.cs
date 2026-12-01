using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>The faces module's measurement of what a track could give: a head crop per frame, read at its own resolution.</summary>
public static class FaceMeasure
{
    public const string Kind = "face_measure";

    public const double HeadShare = 0.3;

    public const double HeadWiden = 0.25;

    public const double HeadAbove = 0.1;

    public const float EdgeMargin = 0.005f;

    public const int MostCanvas = 1280;

    public static PixelRect? HeadRegion(PixelRect person, int width, int height) => throw new NotImplementedException();

    public static int CanvasFor(PixelRect region) => throw new NotImplementedException();

    public static bool Cut(PixelRect person, int width, int height) => throw new NotImplementedException();
}
