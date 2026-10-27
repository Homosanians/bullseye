namespace Bullseye.Control.Domain.Search;

/// <summary>One ordered index range: null Camera means any camera (or, with <see cref="NoCamera"/>, events about no camera); null Type means any type.</summary>
public sealed record Lane(string? Camera, bool NoCamera, EventType? Type);

/// <summary>
/// The lanes of a search: the product of the cameras and the pairs. Search finds detections only, and every
/// event about no camera is the server's own, so a search plans no lane about no camera.
/// </summary>
public static class LanePlan
{
    public const int MaxLanes = 256;

    /// <param name="cameras">The cameras to search: null for any camera (admins only).</param>
    /// <param name="types">The pairs to search, sources already expanded to their kinds: null for any type.</param>
    /// <returns>The lanes, or null when they would be more than <see cref="MaxLanes"/> (the caller filters cameras in SQL instead).</returns>
    public static IReadOnlyList<Lane>? Plan(IReadOnlyList<string>? cameras, IReadOnlyList<EventType>? types)
    {
        long cameraCount = cameras?.Count ?? 1;
        long typeCount = types?.Count ?? 1;
        if (cameraCount * typeCount > MaxLanes)
        {
            return null;
        }

        List<Lane> lanes = [];
        for (int c = 0; c < cameraCount; c++)
        {
            for (int t = 0; t < typeCount; t++)
            {
                lanes.Add(new Lane(cameras?[c], false, types is null ? null : types[t]));
            }
        }

        return lanes;
    }
}
