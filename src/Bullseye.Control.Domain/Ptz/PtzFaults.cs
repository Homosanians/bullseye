namespace Bullseye.Control.Domain.Ptz;

/// <summary>What was being done to the camera when it failed.</summary>
public enum PtzOperation
{
    Move,
    Stop,
    Center,
    Zoom,
    ReadStatus,
    ReadPresets,
    GoToPreset,
    SavePreset,
    RemovePreset,
    GoHome,
    SetHome,
    SelfTest,
}

/// <summary>How the camera failed, as far as this box can tell without repeating its words.</summary>
public enum PtzFaultKind
{
    /// <summary>The camera answered with a fault.</summary>
    Refused,

    /// <summary>The camera does not do this (a fault that says so, or no such service).</summary>
    Unsupported,

    /// <summary>The camera did not answer, or not in time.</summary>
    Unreachable,

    /// <summary>The camera refused the login.</summary>
    LoginRefused,

    /// <summary>The camera answered, but not in a form this box can read.</summary>
    Unreadable,
}

/// <summary>A failure in this box's own plain words (spec rule 8): never "the camera rejected the request", never a word of the camera's.</summary>
/// <param name="Code">The problem type's last part, such as <c>ptz-cannot-save-presets</c>.</param>
public sealed record PtzFaultMessage(string Code, string Title, string Detail);

/// <summary>Maps each failure to its message.</summary>
public static class PtzFaults
{
    public const string CannotSave = "ptz-cannot-save-presets";
    public const string Unsupported = "ptz-unsupported";
    public const string CameraRefused = "ptz-camera-refused";
    public const string LoginRefused = "camera-login-refused";
    public const string Unreachable = "camera-unreachable";

    public static PtzFaultMessage For(PtzOperation operation, PtzFaultKind kind)
    {
        switch (kind)
        {
            case PtzFaultKind.LoginRefused:
                return new(LoginRefused, "The camera refused the login", "Check the camera's user name and password; a camera may need a separate ONVIF user.");
            case PtzFaultKind.Unreachable:
                return new(Unreachable, "The camera does not answer", "Check that it is on and on the network, then try again.");
            case PtzFaultKind.Unreadable:
                return new(CameraRefused, "The camera's answer could not be read", $"The camera answered, but not in a form this server understands, so it is not known whether it {Did(operation)}.");
        }

        return operation switch
        {
            PtzOperation.SavePreset => new(CannotSave, "This camera doesn't allow saving presets", "It refused to save one. Presets can still be gone to, and names can still be given in Bullseye."),
            PtzOperation.RemovePreset => new(Unsupported, "This camera doesn't allow removing presets", "The preset stays on the camera. It can be taken out of Bullseye's list, and a new one saved over it where the camera allows that."),
            PtzOperation.GoToPreset => Of(kind, "The camera didn't go to the preset", "It may have been removed on the camera, or the camera is busy moving. Reload the list."),
            PtzOperation.GoHome => Of(kind, "The camera didn't go home", "It does not do this on request."),
            PtzOperation.SetHome => Of(kind, "This camera doesn't allow setting its home position", "It may have a fixed one. Bullseye can keep a home position of its own where the camera reports where it points."),
            PtzOperation.Zoom => Of(kind, "The camera didn't zoom", "It refused the zoom."),
            PtzOperation.Center => Of(kind, "The camera didn't move to the middle of the picture", "It refused the move."),
            PtzOperation.ReadStatus => Of(kind, "The camera doesn't tell where it points", "It refused the question."),
            PtzOperation.ReadPresets => Of(kind, "The camera's presets could not be listed", "It refused to list them."),
            PtzOperation.SelfTest => Of(kind, "The PTZ test could not go on", "The camera refused a step the test cannot do without."),
            _ => Of(kind, "The camera didn't move", "It refused the move."),
        };
    }

    private static PtzFaultMessage Of(PtzFaultKind kind, string title, string detail) =>
        kind == PtzFaultKind.Unsupported
            ? new(Unsupported, title, detail)
            : new(CameraRefused, title, detail);

    private static string Did(PtzOperation operation) => operation switch
    {
        PtzOperation.SavePreset => "saved the preset",
        PtzOperation.RemovePreset => "removed the preset",
        PtzOperation.GoToPreset => "went to the preset",
        PtzOperation.GoHome => "went home",
        PtzOperation.SetHome => "set its home position",
        _ => "did what was asked",
    };
}
