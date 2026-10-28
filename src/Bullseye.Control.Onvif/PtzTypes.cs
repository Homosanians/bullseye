namespace Bullseye.Control.Onvif;

/// <summary>A range of values a PTZ space accepts.</summary>
public readonly record struct PtzRange(double Min, double Max)
{
    public double Width => Max - Min;

    public double Clamp(double value) => Math.Min(Max, Math.Max(Min, value));
}

/// <summary>
/// Where a camera points, in the camera's own generic space (pan and tilt usually -1..1, zoom 0..1).
/// A member the camera does not report is null.
/// </summary>
public readonly record struct PtzPosition(double? Pan, double? Tilt, double? Zoom);

/// <summary>Whether a part of the camera is moving, as it says.</summary>
public enum PtzMoveState
{
    Unknown,
    Idle,
    Moving,
}

/// <summary>What <c>GetStatus</c> answered. <see cref="Position"/> is null where the camera reports none.</summary>
public sealed record PtzStatus(PtzPosition? Position, PtzMoveState PanTilt, PtzMoveState Zoom)
{
    /// <summary>True only when the camera says something is moving. A camera that does not say is not assumed to move.</summary>
    public bool Moving => PanTilt == PtzMoveState.Moving || Zoom == PtzMoveState.Moving;
}

/// <summary>A preset the camera lists. Its name is what the camera says, which a camera with fixed slots makes up itself.</summary>
public sealed record PtzPreset(string Token, string? Name, PtzPosition? Position);

/// <summary>
/// What a camera's PTZ node says it supports. A range is null when the node lists no such space. The
/// field-of-view translation spaces are kept apart from the generic ones because their numbers mean
/// something else (percent of the picture, not a share of the camera's range).
/// </summary>
public sealed record PtzNode(string Token)
{
    public int MaxPresets { get; init; }

    /// <summary>What the node claims. Never trusted: the self-test decides.</summary>
    public bool HomeSupported { get; init; }

    /// <summary>The node's <c>FixedHomePosition</c>: the camera's home cannot be set, only gone to.</summary>
    public bool FixedHomePosition { get; init; }

    public PtzRange? AbsolutePan { get; init; }

    public PtzRange? AbsoluteTilt { get; init; }

    public PtzRange? AbsoluteZoom { get; init; }

    public PtzRange? ContinuousPan { get; init; }

    public PtzRange? ContinuousTilt { get; init; }

    public PtzRange? ContinuousZoom { get; init; }

    /// <summary>The URI of the velocity space <see cref="ContinuousPan"/> and <see cref="ContinuousTilt"/> are read in; sent with every continuous move.</summary>
    public string? ContinuousPanTiltSpace { get; init; }

    /// <summary>The URI of the velocity space <see cref="ContinuousZoom"/> is read in.</summary>
    public string? ContinuousZoomSpace { get; init; }

    /// <summary>The URIs of the generic (or first listed) relative and absolute spaces, named in every relative and absolute move.</summary>
    public string? RelativePanTiltSpace { get; init; }

    public string? RelativeZoomSpace { get; init; }

    public string? AbsolutePanTiltSpace { get; init; }

    public string? AbsoluteZoomSpace { get; init; }

    public PtzRange? RelativePan { get; init; }

    public PtzRange? RelativeTilt { get; init; }

    public PtzRange? RelativeZoom { get; init; }

    public PtzRange? FovPan { get; init; }

    public PtzRange? FovTilt { get; init; }

    public PtzRange? FovZoom { get; init; }

    public bool CanAbsolute => AbsolutePan is not null && AbsoluteTilt is not null;

    public bool CanContinuous => ContinuousPan is not null || ContinuousZoom is not null;

    public bool CanRelativePanTilt => (RelativePan is not null && RelativeTilt is not null) || (FovPan is not null && FovTilt is not null);

    public bool HasFovPanTilt => FovPan is not null && FovTilt is not null;
}

/// <summary>
/// A relative move. With <paramref name="Fov"/> the pan and tilt are in the camera's field-of-view space (percent of the
/// picture); otherwise in its generic translation space.
/// </summary>
public sealed record PtzRelativeMove(double Pan, double Tilt, double? Zoom, bool Fov);

/// <summary>The profile PTZ is driven through, and the node it names.</summary>
public sealed record PtzProfile(string ProfileToken, string? NodeToken);

/// <summary>A camera's PTZ, over ONVIF or, in a test, by other means. Every call may throw <see cref="OnvifException"/>.</summary>
public interface IPtz : IDisposable
{
    PtzNode Node { get; }

    Task ContinuousMoveAsync(double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken);

    Task StopAsync(bool panTilt, bool zoom, CancellationToken cancellationToken);

    Task RelativeMoveAsync(PtzRelativeMove move, CancellationToken cancellationToken);

    Task AbsoluteMoveAsync(PtzPosition position, CancellationToken cancellationToken);

    Task<PtzStatus> GetStatusAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<PtzPreset>> GetPresetsAsync(CancellationToken cancellationToken);

    Task GotoPresetAsync(string token, CancellationToken cancellationToken);

    /// <summary>Saves the camera's present position. Returns the token the camera answered with, null when it named none.</summary>
    Task<string?> SetPresetAsync(string? name, string? token, CancellationToken cancellationToken);

    Task RemovePresetAsync(string token, CancellationToken cancellationToken);

    Task GotoHomeAsync(CancellationToken cancellationToken);

    Task SetHomeAsync(CancellationToken cancellationToken);
}
