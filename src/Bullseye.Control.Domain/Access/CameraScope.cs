using System.Collections.Immutable;

namespace Bullseye.Control.Domain.Access;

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
/// except a list. Camera ids compare by ordinal. Two scopes are equal when they have
/// the same shape and the same list.
/// </summary>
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

    public static CameraScope AllExcept(params IEnumerable<string> cameras) => new(ScopeKind.AllExcept, ToSet(cameras));

    public static CameraScope NoneExcept(params IEnumerable<string> cameras) => new(ScopeKind.NoneExcept, ToSet(cameras));

    public bool Contains(string? cameraId) =>
        cameraId is not null && (Kind == ScopeKind.NoneExcept) == Cameras.Contains(cameraId);

    /// <summary>This scope with the camera inside it.</summary>
    public CameraScope Including(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return new CameraScope(Kind, Kind == ScopeKind.NoneExcept ? Cameras.Add(cameraId) : Cameras.Remove(cameraId));
    }

    /// <summary>
    /// This scope with the camera gone from its list, whichever shape it has. Used when
    /// a camera is deleted, so a later camera with the same id starts like any new camera.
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

    private static ImmutableHashSet<string> ToSet(IEnumerable<string>? cameras) =>
        (cameras ?? []).Where(camera => camera is not null).ToImmutableHashSet(StringComparer.Ordinal);
}
