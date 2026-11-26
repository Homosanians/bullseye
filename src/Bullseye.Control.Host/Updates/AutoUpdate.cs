using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;

namespace Bullseye.Control.Host.Updates;

/// <summary>The schedule's settings: <c>updates.auto</c>, <c>updates.window</c>, <c>time.zone</c> and <c>updates.channel</c>.</summary>
public sealed record AutoUpdateSettings(bool Enabled, TimeOnly Window, TimeZoneInfo Zone, UpdateChannel Channel);

/// <summary>What one pass of the schedule did.</summary>
public enum AutoUpdatePass
{
    Off,
    DevelopmentBuild,
    OutsideWindow,
    NothingOffered,
    UpdaterNotIdle,
    HistoryUnreadable,
    AlreadyTried,
    NotAllowed,
    Requested,
    Refused,
}

/// <summary>Automatic updates (release plumbing, Task 10).</summary>
public sealed class AutoUpdate(
    UpdaterLink link,
    Func<AutoUpdateSettings> settings,
    Func<UpdateOfferModel?> offer,
    bool developmentBuild,
    IAuditLog audit,
    TimeProvider time,
    ILogger logger)
{
    private readonly object[] _parts = [link, settings, offer, developmentBuild, audit, time, logger];

    public AutoUpdatePass RunOnce() => throw new NotImplementedException(_parts.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
