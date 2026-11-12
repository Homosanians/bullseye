namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// D26: a PTZ camera's place, as the control host reports it. <see cref="OwnMove"/> (1k D4) says the move is autotrack's own,
/// whose image motion the pipeline was told and shifts its boxes by, so its end does not end the tracks.
/// </summary>
public readonly record struct PtzState(bool IsPtz, bool AtHome, bool Moving, bool OwnMove = false)
{
    /// <summary>A camera without PTZ: always at home, never moving.</summary>
    public static PtzState Fixed { get; } = new(IsPtz: false, AtHome: true, Moving: false);

    /// <summary>A PTZ camera before the control host has said where it is: at home and still, as after its go-home at start.</summary>
    public static PtzState Home { get; } = new(IsPtz: true, AtHome: true, Moving: false);

    /// <summary>Zones are drawn on the home view, so they mean something only there (D26).</summary>
    public bool ZonesApply => !IsPtz || (AtHome && !Moving);

    /// <summary>A PTZ camera that is moving or away from its home preset.</summary>
    public bool Away => IsPtz && (!AtHome || Moving);
}
