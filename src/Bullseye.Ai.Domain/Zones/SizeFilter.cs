namespace Bullseye.Ai.Domain.Zones;

/// <summary>D27: drops detections under the minimum box height (a fraction of the frame), the zone's value where the ground point is in a zone that sets one.</summary>
public sealed class SizeFilter
{
    private readonly float _cameraMinHeight;
    private readonly ZoneSpec[] _zones;
    private long _dropped;

    public SizeFilter(float cameraMinHeight, IReadOnlyList<ZoneSpec> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        _cameraMinHeight = cameraMinHeight;
        _zones = [.. zones.Where(z => z.MinBoxHeight.HasValue)];
    }

    public long Dropped => Interlocked.Read(ref _dropped);

    public bool Keep(in Detection.Detection detection)
    {
        float minimum = _cameraMinHeight;
        (float x, float y) = detection.Box.GroundPoint;

        // Where several zones with a minimum overlap, the smallest of them applies: the most permissive wins.
        float? zoneMinimum = null;
        foreach (ZoneSpec zone in _zones)
        {
            if (zone.Shape.Contains(x, y) && (zoneMinimum is null || zone.MinBoxHeight < zoneMinimum))
            {
                zoneMinimum = zone.MinBoxHeight;
            }
        }

        if (zoneMinimum is { } replaced)
        {
            minimum = replaced;
        }

        if (detection.Box.Height >= minimum)
        {
            return true;
        }

        Interlocked.Increment(ref _dropped);
        return false;
    }
}
