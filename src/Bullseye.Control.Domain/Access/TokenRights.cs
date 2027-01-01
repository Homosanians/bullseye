namespace Bullseye.Control.Domain.Access;

/// <summary>
/// What a token or an added module may do, each right chosen by a person. Some rights need another one: a set without it is not closed
/// (<see cref="TokenRightRules.IsClosed"/>, <see cref="ModuleRightRules.IsClosed"/>) and allows nothing.
/// </summary>
[Flags]
public enum TokenRights
{
    None = 0,

    /// <summary>Read events and what they say.</summary>
    Read = 1,

    /// <summary>See pictures and recordings. Needs Read.</summary>
    Images = 2,

    /// <summary>Be told who or what was recognised, by name. Needs Read.</summary>
    Names = 4,

    /// <summary>See whether the mode is Home or Away.</summary>
    SeeMode = 8,

    /// <summary>Switch the mode. Needs SeeMode.</summary>
    SwitchMode = 16,

    /// <summary>Send events of its own. A module's alone: no token holds it (<see cref="TokenRightRules.All"/>).</summary>
    SendEvents = 32,
}

/// <summary>Pure rules over <see cref="TokenRights"/>: what each needs, which action each opens, the wire names.</summary>
public static class TokenRightRules
{
    public const TokenRights All =
        TokenRights.Read | TokenRights.Images | TokenRights.Names | TokenRights.SeeMode | TokenRights.SwitchMode;

    private static readonly TokenRights[] Singles =
    [
        TokenRights.Read,
        TokenRights.Images,
        TokenRights.Names,
        TokenRights.SeeMode,
        TokenRights.SwitchMode,
    ];

    private static readonly string[] WireNames =
    [
        "read",
        "images",
        "names",
        "see_mode",
        "switch_mode",
    ];

    /// <summary>True when every right in the set has the one it needs and none is unknown to this version.</summary>
    public static bool IsClosed(TokenRights rights)
    {
        if ((rights & ~All) != TokenRights.None)
        {
            return false;
        }

        foreach (TokenRights one in Singles)
        {
            if (rights.HasFlag(one) && !rights.HasFlag(Parent(one)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The right a token needs for an action, or None when no token may do it. Only the actions named here are open to tokens, so an
    /// action added later stays closed to them until someone opens it here.
    /// </summary>
    public static TokenRights NeededFor(AccessAction action) => action switch
    {
        AccessAction.ViewEvents => TokenRights.Read,
        AccessAction.ViewRecordings => TokenRights.Images,
        AccessAction.SeeMode => TokenRights.SeeMode,
        AccessAction.SwitchMode => TokenRights.SwitchMode,
        _ => TokenRights.None,
    };

    /// <summary>
    /// True when the rights are enough for an action, whatever camera it is about: for a request about every camera the token may read, each of
    /// which <see cref="AccessControl.Decide"/> then judges.
    /// </summary>
    public static bool Allows(TokenRights rights, AccessAction action) =>
        NeededFor(action) is var needed and not TokenRights.None && IsClosed(rights) && rights.HasFlag(needed);

    /// <summary>The wire names: "read", "images", "names", "see_mode", "switch_mode".</summary>
    /// <exception cref="ArgumentException">Not a single right.</exception>
    public static string WireName(TokenRights one)
    {
        int i = Array.IndexOf(Singles, one);
        return i >= 0 ? WireNames[i] : throw new ArgumentException("Not a single right.", nameof(one));
    }

    /// <summary>The wire names of a set, in the order of the rights.</summary>
    public static IReadOnlyList<string> NamesOf(TokenRights rights) => [.. Singles.Where(one => rights.HasFlag(one)).Select(WireName)];

    /// <summary>
    /// The set the wire names spell; false, and no right at all, when one of them is unknown. It does not ask whether the set is
    /// closed: that is <see cref="IsClosed"/>.
    /// </summary>
    public static bool TryParse(IEnumerable<string> names, out TokenRights rights)
    {
        ArgumentNullException.ThrowIfNull(names);
        rights = TokenRights.None;
        TokenRights read = TokenRights.None;
        foreach (string name in names)
        {
            int i = Array.IndexOf(WireNames, name);
            if (i < 0)
            {
                return false;
            }

            read |= Singles[i];
        }

        rights = read;
        return true;
    }

    /// <summary>The one right a single right needs, or None.</summary>
    private static TokenRights Parent(TokenRights one) => one switch
    {
        TokenRights.Images or TokenRights.Names => TokenRights.Read,
        TokenRights.SwitchMode => TokenRights.SeeMode,
        _ => TokenRights.None,
    };
}

/// <summary>Pure rules over the rights of an added module: a token's, and <see cref="TokenRights.SendEvents"/>, which needs no other.</summary>
public static class ModuleRightRules
{
    public const TokenRights All = TokenRightRules.All | TokenRights.SendEvents;

    private const string SendEventsName = "send_events";

    /// <summary>True when every right in the set has the one it needs and none is unknown to this version.</summary>
    public static bool IsClosed(TokenRights rights) => TokenRightRules.IsClosed(rights & ~TokenRights.SendEvents);

    /// <summary>
    /// True when the rights are enough for an action, whatever camera it is about: for a request about every camera the module has, each of
    /// which <see cref="AccessControl.Decide"/> then judges.
    /// </summary>
    public static bool Allows(TokenRights held, AccessAction action) =>
        NeededFor(action) is var needed and not TokenRights.None && IsClosed(held) && held.HasFlag(needed);

    /// <summary>The wire names of a set, in the order of the rights: a token's, then "send_events".</summary>
    public static IReadOnlyList<string> NamesOf(TokenRights rights) =>
        rights.HasFlag(TokenRights.SendEvents) ? [.. TokenRightRules.NamesOf(rights), SendEventsName] : TokenRightRules.NamesOf(rights);

    /// <summary>
    /// The set the wire names spell; false, and no right at all, when one of them is unknown. It does not ask whether the set is
    /// closed: that is <see cref="IsClosed"/>.
    /// </summary>
    public static bool TryParse(IEnumerable<string> names, out TokenRights rights)
    {
        ArgumentNullException.ThrowIfNull(names);
        string[] all = [.. names];
        if (!TokenRightRules.TryParse(all.Where(name => name != SendEventsName), out rights))
        {
            return false;
        }

        if (all.Contains(SendEventsName))
        {
            rights |= TokenRights.SendEvents;
        }

        return true;
    }

    /// <summary>The right a module needs for an action, or None when no module may do it: a token's table, and sending events.</summary>
    internal static TokenRights NeededFor(AccessAction action) =>
        action == AccessAction.SendEvents ? TokenRights.SendEvents : TokenRightRules.NeededFor(action);
}
