namespace Bullseye.Control.Host.Store;

/// <summary>
/// How long sessions last: <see cref="Idle"/> without use ("sign out after inactivity", every use extends it) and
/// <see cref="Lifetime"/> in all ("longest session", however much it is used). The settings <c>sessions.idle_limit</c> and
/// <c>sessions.longest</c>.
/// </summary>
public sealed record SessionLimits(TimeSpan Idle, TimeSpan Lifetime)
{
    /// <summary>The built-in limits: 30 days idle, 90 days in all.</summary>
    public static SessionLimits Default { get; } = new(AccountStore.SessionIdleLimit, AccountStore.SessionLifetime);
}

/// <summary>Why a request had no live session.</summary>
public enum SessionRefusal
{
    /// <summary>It had one.</summary>
    None,

    /// <summary>It carried no session cookie (counted only when the request was answered 401).</summary>
    NoCookie,

    /// <summary>The token names no session: it never did, or the session ended and was removed (signed out, replaced, swept).</summary>
    UnknownToken,

    /// <summary>The session was not used for the idle limit.</summary>
    Idle,

    /// <summary>The session is older than the longest session.</summary>
    Lifetime,

    /// <summary>The session's user is disabled or not yet active.</summary>
    UserNotActive,

    /// <summary>The session is dated ahead of the clock by more than <see cref="AccountStore.ClockTolerance"/>.</summary>
    ClockAhead,
}

/// <summary>The words a refusal is logged and counted by.</summary>
public static class SessionRefusals
{
    public static string Name(SessionRefusal reason) => reason switch
    {
        SessionRefusal.None => "none",
        SessionRefusal.NoCookie => "no_cookie",
        SessionRefusal.UnknownToken => "unknown_token",
        SessionRefusal.Idle => "idle",
        SessionRefusal.Lifetime => "lifetime",
        SessionRefusal.UserNotActive => "user_not_active",
        SessionRefusal.ClockAhead => "clock_ahead",
        _ => "other",
    };
}

/// <summary>
/// What a session token came to: the user, or why there is none. For a session that was found and refused, whose it was
/// (<see cref="UserId"/>), how long ago it was last used (<see cref="IdleFor"/>), how old it is (<see cref="Age"/>) and when it was opened
/// (<see cref="OpenedMs"/>, which with the user tells one session from another in a log); never the token.
/// </summary>
public sealed record SessionLookup(UserRecord? User, SessionRefusal Refusal, string? UserId, TimeSpan? IdleFor, TimeSpan? Age, long? OpenedMs = null)
{
    internal static SessionLookup Refused(SessionRefusal reason) => new(null, reason, null, null, null);

    internal static SessionLookup Refused(SessionRefusal reason, string userId, long idleMs, long ageMs, long openedMs) =>
        new(null, reason, userId, TimeSpan.FromMilliseconds(idleMs), TimeSpan.FromMilliseconds(ageMs), openedMs);
}

/// <summary>The session limits the settings say, read once and again after each save: never per request.</summary>
public static class SessionLimitsSource
{
    /// <summary>
    /// A cheap reader of the global <c>sessions.idle_limit</c> and <c>sessions.longest</c> for <see cref="AccountStore"/>: every
    /// request looks its session up, and resolving the settings reads the whole layer, so the value is kept and renewed on
    /// <see cref="SettingsStore.Changed"/>.
    /// </summary>
    public static Func<SessionLimits> Follow(SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SessionLimits limits = Read(settings);
        settings.Changed += () => Volatile.Write(ref limits, Read(settings));
        return () => Volatile.Read(ref limits);
    }

    private static SessionLimits Read(SettingsStore settings)
    {
        Bullseye.Control.Domain.Settings.EffectiveSettings global = settings.ResolveGlobal().Settings;
        return new SessionLimits(global.SessionIdleLimit, global.SessionLongest);
    }
}
