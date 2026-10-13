using System.Collections.Immutable;
using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Access;

/// <summary>
/// The one definition of a canonical camera id for access control. It is the rule
/// camera ids already follow as directory names (<see cref="SegmentPath.IsValidCameraId"/>):
/// lower-case ASCII letters, digits, '-' and '_', starting with a letter or digit, at
/// most 64 characters. So no id has a second spelling that differs by case or whitespace.
/// </summary>
public static class CameraIds
{
    public static bool IsCanonical(string? cameraId) => SegmentPath.IsValidCameraId(cameraId);
}

/// <summary>The two shapes a camera scope can have.</summary>
public enum ScopeKind
{
    /// <summary>Every camera except the listed ones. New cameras are inside.</summary>
    AllExcept,

    /// <summary>No camera except the listed ones. New cameras are outside.</summary>
    NoneExcept,
}

/// <summary>
/// Which cameras something applies to: all cameras except a list, or no cameras
/// except a list. Two scopes are equal when they have the same shape and the same list.
/// </summary>
/// <remarks>
/// Every id in a scope, and every id asked about, must be the stored id of an existing
/// camera, in its canonical form (<see cref="CameraIds.IsCanonical"/>). A scope cannot
/// be built with any other id, and it contains no other id, whatever its shape:
/// "all except gate" does not contain "Gate" or " gate". Ids compare by ordinal.
/// </remarks>
public sealed record CameraScope
{
    private CameraScope(ScopeKind kind, ImmutableHashSet<string> cameras)
    {
        Kind = kind;
        Cameras = cameras;
    }

    public static CameraScope All { get; } = AllExcept();

    public static CameraScope None { get; } = NoneExcept();

    public ScopeKind Kind { get; }

    /// <summary>The exceptions: the cameras left out of "all", or the cameras let into "none".</summary>
    public ImmutableHashSet<string> Cameras { get; }

    /// <exception cref="ArgumentException">An id is not canonical.</exception>
    public static CameraScope AllExcept(params IEnumerable<string> cameras) => new(ScopeKind.AllExcept, ToSet(cameras));

    /// <exception cref="ArgumentException">An id is not canonical.</exception>
    public static CameraScope NoneExcept(params IEnumerable<string> cameras) => new(ScopeKind.NoneExcept, ToSet(cameras));

    /// <summary>False for an id that is not canonical, in either shape.</summary>
    public bool Contains(string? cameraId) =>
        CameraIds.IsCanonical(cameraId) && (Kind == ScopeKind.NoneExcept) == Cameras.Contains(cameraId!);

    /// <summary>This scope with the camera inside it.</summary>
    /// <exception cref="ArgumentException">The id is not canonical.</exception>
    public CameraScope Including(string cameraId)
    {
        RequireCanonical(cameraId);
        return new CameraScope(Kind, Kind == ScopeKind.NoneExcept ? Cameras.Add(cameraId) : Cameras.Remove(cameraId));
    }

    /// <summary>
    /// This scope with the camera gone from its list, whichever shape it has. Used when
    /// a camera is deleted or added, so a camera with a reused id starts like any new camera.
    /// </summary>
    public CameraScope Forgetting(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return Cameras.Contains(cameraId) ? new CameraScope(Kind, Cameras.Remove(cameraId)) : this;
    }

    public bool Equals(CameraScope? other) =>
        other is not null && Kind == other.Kind && Cameras.SetEquals(other.Cameras);

    public override int GetHashCode()
    {
        int hash = (int)Kind;
        foreach (string camera in Cameras)
        {
            // XOR, so the order the set happens to enumerate in does not matter.
            hash ^= StringComparer.Ordinal.GetHashCode(camera);
        }

        return hash;
    }

    public override string ToString() =>
        $"{(Kind == ScopeKind.AllExcept ? "all except" : "none except")} [{string.Join(", ", Cameras.Order(StringComparer.Ordinal))}]";

    private static ImmutableHashSet<string> ToSet(IEnumerable<string>? cameras)
    {
        ImmutableHashSet<string>.Builder set = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string camera in cameras ?? [])
        {
            RequireCanonical(camera);
            set.Add(camera);
        }

        return set.ToImmutable();
    }

    private static void RequireCanonical(string? cameraId)
    {
        if (!CameraIds.IsCanonical(cameraId))
        {
            // A dropped or reshaped id in an "all except" list would let the camera in, so refuse it.
            throw new ArgumentException($"'{cameraId}' is not a canonical camera id.", nameof(cameraId));
        }
    }
}
