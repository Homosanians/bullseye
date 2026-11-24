namespace Bullseye.Control.Domain.Access;

/// <summary>
/// The things a user may do, nested: each flag needs its parent (see
/// <see cref="PermissionRules.Parent"/>). Camera scopes say on which cameras.
/// </summary>
[Flags]
public enum Permissions
{
    None = 0,
    Live = 1,
    Playback = 2,
    PlaybackDownload = 4,
    DeleteFootage = 8,
    EditDeviceSettings = 16,
    RemoveDevice = 32,

    /// <summary>Talk through a camera's speaker (Phase 1e, slice 2). Needs Live.</summary>
    Talk = 64,

    /// <summary>
    /// Move the camera: pan, tilt, zoom, focus, and go to a preset or home. Needs Live. Saving, renaming and
    /// deleting presets, setting home and the self-test stay with <see cref="EditDeviceSettings"/>: they change the camera's setup.
    /// </summary>
    Ptz = 128,

    /// <summary>
    /// Switch the installation between Home and Away, or back to the schedule (spec 2026-11-23, O4). Not tied to cameras, and needs
    /// nothing else. Admins hold it; View only and Live only do not.
    /// </summary>
    SwitchMode = 256,
    All = Live | Playback | PlaybackDownload | DeleteFootage | EditDeviceSettings | RemoveDevice | Talk | Ptz | SwitchMode,
}

/// <summary>The presets the user picks, and Custom for any other set.</summary>
public enum AccessLevel
{
    Full,
    ViewOnly,
    LiveOnly,
    Custom,
}

/// <summary>Pure rules over <see cref="Permissions"/>: the nesting, the presets, the wire names.</summary>
public static class PermissionRules
{
    private static readonly Permissions[] Singles =
    [
        Permissions.Live,
        Permissions.Playback,
        Permissions.PlaybackDownload,
        Permissions.DeleteFootage,
        Permissions.EditDeviceSettings,
        Permissions.RemoveDevice,
        Permissions.Talk,
        Permissions.Ptz,
        Permissions.SwitchMode,
    ];

    private static readonly string[] Names =
    [
        "live",
        "playback",
        "playbackDownload",
        "deleteFootage",
        "editDeviceSettings",
        "removeDevice",
        "talk",
        "ptz",
        "switchMode",
    ];

    /// <summary>The one permission a single permission needs, or None for Live.</summary>
    public static Permissions Parent(Permissions permission) => permission switch
    {
        Permissions.Playback => Permissions.Live,
        Permissions.PlaybackDownload => Permissions.Playback,
        Permissions.DeleteFootage => Permissions.Playback,
        Permissions.EditDeviceSettings => Permissions.Live,
        Permissions.RemoveDevice => Permissions.EditDeviceSettings,
        Permissions.Talk => Permissions.Live,
        Permissions.Ptz => Permissions.Live,
        _ => Permissions.None,
    };

    /// <summary>Every (missing, needed by) pair in a set, in the order of the enum; empty when the set is closed.</summary>
    public static IReadOnlyList<(Permissions Missing, Permissions NeededBy)> Gaps(Permissions set)
    {
        var gaps = new List<(Permissions Missing, Permissions NeededBy)>();
        foreach (Permissions each in Singles)
        {
            Permissions parent = Parent(each);
            if (set.HasFlag(each) && parent != Permissions.None && !set.HasFlag(parent))
            {
                gaps.Add((parent, each));
            }
        }

        return gaps;
    }

    public static bool IsClosed(Permissions set) => Gaps(set).Count == 0;

    /// <summary>True when the set holds the one permission and its whole parent chain.</summary>
    public static bool Holds(Permissions set, Permissions permission)
    {
        for (Permissions p = permission; p != Permissions.None; p = Parent(p))
        {
            if (!set.HasFlag(p))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Full: All, Talk, Ptz and SwitchMode included. ViewOnly and LiveOnly never hold Talk or Ptz (an admin may tick Ptz for a user). ViewOnly: Live | Playback | PlaybackDownload. LiveOnly: Live. Custom: ArgumentException.</summary>
    public static Permissions Preset(AccessLevel level) => level switch
    {
        AccessLevel.Full => Permissions.All,
        AccessLevel.ViewOnly => Permissions.Live | Permissions.Playback | Permissions.PlaybackDownload,
        AccessLevel.LiveOnly => Permissions.Live,
        _ => throw new ArgumentException("Custom has no preset set.", nameof(level)),
    };

    /// <summary>Every permission before Phase 1e added <see cref="Permissions.Talk"/>: what a stored Full set was then.</summary>
    public const Permissions AllBeforeTalk =
        Permissions.Live | Permissions.Playback | Permissions.PlaybackDownload | Permissions.DeleteFootage | Permissions.EditDeviceSettings | Permissions.RemoveDevice;

    /// <summary>What an editor held by default before Phase 1e added <see cref="Permissions.Talk"/>.</summary>
    public const Permissions EditorBeforeTalk =
        Permissions.Live | Permissions.Playback | Permissions.PlaybackDownload | Permissions.EditDeviceSettings;

    /// <summary>Every permission before <see cref="Permissions.Ptz"/> was added: what a stored Full set was then.</summary>
    public const Permissions AllBeforePtz = AllBeforeTalk | Permissions.Talk;

    /// <summary>
    /// What a user of a role holds when nobody states a set: Phase 1's rights, Talk for admins and editors (Q3), and Ptz for
    /// them too, since they could move cameras before it was a permission of its own.
    /// </summary>
    public static Permissions DefaultFor(Role role) => role switch
    {
        Role.Admin => Permissions.All,
        Role.Editor => EditorBeforeTalk | Permissions.Talk | Permissions.Ptz,
        Role.Viewer => Preset(AccessLevel.ViewOnly),
        _ => Permissions.None,
    };

    /// <summary>Full gives Admin; a set holding EditDeviceSettings gives Editor; any other set gives Viewer.</summary>
    public static Role RoleFor(AccessLevel level, Permissions set) =>
        level == AccessLevel.Full ? Role.Admin
        : set.HasFlag(Permissions.EditDeviceSettings) ? Role.Editor
        : Role.Viewer;

    /// <summary>For display: Admin is Full; a set equal to a preset is that preset; anything else is Custom.</summary>
    public static AccessLevel LevelOf(Role role, Permissions set)
    {
        if (role == Role.Admin)
        {
            return AccessLevel.Full;
        }

        // A non-admin holding every permission is Custom: Full means Admin.
        if (set == Preset(AccessLevel.ViewOnly))
        {
            return AccessLevel.ViewOnly;
        }

        return set == Preset(AccessLevel.LiveOnly) ? AccessLevel.LiveOnly : AccessLevel.Custom;
    }

    /// <summary>The wire names: "live", "playback", "playbackDownload", "deleteFootage", "editDeviceSettings", "removeDevice", "talk", "ptz", "switchMode".</summary>
    public static string WireName(Permissions permission)
    {
        int i = Array.IndexOf(Singles, permission);
        return i >= 0 ? Names[i] : throw new ArgumentException("Not a single permission.", nameof(permission));
    }

    public static bool TryParse(string? wireName, out Permissions permission)
    {
        int i = wireName is null ? -1 : Array.IndexOf(Names, wireName);
        permission = i >= 0 ? Singles[i] : Permissions.None;
        return i >= 0;
    }

    public static IReadOnlyList<string> WireNames(Permissions set) =>
        [.. Singles.Where(each => set.HasFlag(each)).Select(WireName)];
}
