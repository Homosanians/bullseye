using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// The event footage rules of a project decision, in one place for the planner and the executor, so that what the executor reads for a plan
/// and checks before a deletion is what the planner decided by.
/// <para>
/// Event footage is the footage of a counted event, with its pre-roll and post-roll. A stream's event footage is <b>covered</b> when the
/// mode is not off and the quality takes the stream (both, or only main, or only sub). Covered footage is <b>protected</b> in
/// <see cref="EventFootageMode.Days"/> while younger than its stream's days, and in <see cref="EventFootageMode.Share"/> within the
/// stream's share cap, the newest first. Protected footage goes for space only after the regular footage; footage that is not protected
/// is regular footage, whatever overlaps it.
/// </para>
/// <para>
/// Targets, by cell: the age at which a segment has aged out. A segment's <b>regular cell</b> is, under the days strategy, its stream's
/// days (<c>high_quality_days</c> for the main stream when tiered, else <c>total_days</c>), and under the space strategy the age limit
/// (<c>max_days</c>, none when unset); its stream's regular cap (<c>cap_regular_hq</c>, <c>cap_regular_lq</c>) shortens it. Covered event
/// footage has an <b>event cell</b> too: under the days strategy its stream's event days in <see cref="EventFootageMode.Days"/> (none in
/// any other mode), under the space strategy the age limit; either is shortened by its stream's event cap (<c>cap_event_hq</c>,
/// <c>cap_event_lq</c>). Its target is the longer of the two cells: an event never goes before the regular footage of its stream, a
/// regular cap never cuts it, and an event cap only says how much longer than its regular footage it stays. A cap is read under both
/// strategies, and unset is no cap, so a camera that sets none keeps exactly what it kept before the caps.
/// </para>
/// <para>
/// The share keeps nothing past its cells; it only orders. Expiry is decided before the share demotes the oldest event footage beyond
/// it, so a regular cap never expires footage the share demotes: that footage goes for space, if at all.
/// </para>
/// </summary>
public static class EventFootageRules
{
    /// <summary>Whether the mode keeps any event footage of <paramref name="stream"/>.</summary>
    public static bool Covers(CameraRetention camera, StreamRole stream) =>
        camera.EventMode != EventFootageMode.Off && camera.EventQuality switch
        {
            EventFootageQuality.High => stream == StreamRole.Main,
            EventFootageQuality.Low => stream == StreamRole.Sub,
            _ => true,
        };

    /// <summary>In <see cref="EventFootageMode.Days"/>: how long the stream's covered event footage is protected, in ticks; else zero.</summary>
    public static long DaysTicks(CameraRetention camera, StreamRole stream) =>
        camera.EventMode == EventFootageMode.Days && Covers(camera, stream)
            ? Ticks(stream == StreamRole.Main ? camera.EventHighQualityDays : camera.EventLowQualityDays)
            : 0;

    /// <summary>
    /// The regular cell of the stream, in ticks (<see cref="long.MaxValue"/> is no age): under the days strategy the stream's days, under
    /// the space strategy the age limit or none, either shortened by the stream's regular cap.
    /// </summary>
    public static long RegularTarget(CameraRetention camera, StreamRole stream, RetentionStrategy strategy)
    {
        long cell = strategy == RetentionStrategy.Space
            ? camera.MaxDays is { } limit ? Ticks(limit) : long.MaxValue
            : Ticks(stream == StreamRole.Main && camera.Tiered && camera.HighQualityDays is { } high ? high : camera.TotalDays);
        return Capped(cell, stream == StreamRole.Main ? camera.RegularHighQualityCap : camera.RegularLowQualityCap);
    }

    /// <summary>
    /// The age at which a segment of event footage has aged out, given its regular target (<see cref="RegularTarget"/>): the longer of that
    /// and its event cell when the mode covers the stream, otherwise the regular target. The event cell is, under the days strategy, the
    /// stream's event days in <see cref="EventFootageMode.Days"/> (zero in any other mode), and under the space strategy the age limit or
    /// none; either is shortened by the stream's event cap.
    /// </summary>
    public static long Target(CameraRetention camera, StreamRole stream, long regularTarget, RetentionStrategy strategy)
    {
        if (!Covers(camera, stream))
        {
            return regularTarget;
        }

        TimeSpan? cap = stream == StreamRole.Main ? camera.EventHighQualityCap : camera.EventLowQualityCap;
        long cell = strategy == RetentionStrategy.Space
            ? Capped(camera.MaxDays is { } limit ? Ticks(limit) : long.MaxValue, cap)
            : Capped(DaysTicks(camera, stream), cap);
        return Math.Max(regularTarget, cell);
    }

    /// <summary>
    /// The retention of a camera the policy does not list, a removed or refused one: the global one, never in Events only. Its kept events
    /// are not sent, so a hold would cut its event footage too.
    /// </summary>
    public static CameraRetention Unconfigured(CameraRetention global) =>
        global.EventsOnlyHold is null && global.EventsOnlySince is null ? global : global with { EventsOnlyHold = null, EventsOnlySince = null };

    /// <summary>
    /// The age at which a segment that no kept event's range overlaps, starting at <paramref name="startTicks"/>, has aged out, given its
    /// regular target: for a camera in Events only (<see cref="CameraRetention.EventsOnlyHold"/>) whose segment starts at or after the
    /// switch (<see cref="CameraRetention.EventsOnlySince"/>), the smaller of that and the hold, under both strategies; otherwise the regular
    /// target. Footage an event's range overlaps keeps its regular target, or its event target, whatever the event mode, and footage
    /// recorded before the switch keeps its retention: the hold cuts only what no event keeps, from the switch on.
    /// </summary>
    public static long Held(CameraRetention camera, long regularTarget, long startTicks) =>
        camera is { EventsOnlyHold: { } hold, EventsOnlySince: { } since } && startTicks >= since.UtcTicks
            ? Math.Min(regularTarget, Math.Max(0, hold.Ticks))
            : regularTarget;

    /// <summary>
    /// Whether event footage of the stream, <paramref name="ageTicks"/> old from its end, is protected before any share cap: in
    /// <see cref="EventFootageMode.Days"/> while younger than its days, in <see cref="EventFootageMode.Share"/> whenever covered.
    /// </summary>
    public static bool Protects(CameraRetention camera, StreamRole stream, long ageTicks) => camera.EventMode switch
    {
        EventFootageMode.Days => Covers(camera, stream) && ageTicks < DaysTicks(camera, stream),
        EventFootageMode.Share => Covers(camera, stream),
        _ => false,
    };

    /// <summary>
    /// In <see cref="EventFootageMode.Share"/>: the most bytes of protected event footage each stream holds, out of the space the camera's
    /// streams are given (under the space strategy their budgets; under the days strategy what they hold, which is the space recordings
    /// take once the disk is full, the only time the share decides anything). The share is <c>event_space_percent</c> of the camera's
    /// space: split as the streams' own space is ("Same as the camera"), or by <c>event_hq_share</c>, or all to the one stream the quality
    /// names. Zero for a stream that is not covered, and in any other mode.
    /// </summary>
    public static (long Main, long Sub) ShareCaps(CameraRetention camera, long mainSpace, long subSpace)
    {
        if (camera.EventMode != EventFootageMode.Share)
        {
            return (0, 0);
        }

        decimal percent = Math.Clamp(camera.EventSpacePercent, RetentionLimits.MinEventSpacePercent, RetentionLimits.MaxEventSpacePercent) / 100m;
        decimal main = Math.Max(0, mainSpace);
        decimal sub = Math.Max(0, subSpace);
        decimal whole = main + sub;
        (decimal mainCap, decimal subCap) = camera.EventQuality switch
        {
            EventFootageQuality.High => (whole * percent, 0m),
            EventFootageQuality.Low => (0m, whole * percent),
            _ when camera.EventQualityOwn => Own(whole * percent, camera.EventHighQualityShare),
            _ => (main * percent, sub * percent),
        };
        return (Floor(mainCap), Floor(subCap));

        static (decimal Main, decimal Sub) Own(decimal share, int highQualityShare)
        {
            decimal high = Math.Clamp(highQualityShare, RetentionLimits.MinHighQualityShare, RetentionLimits.MaxHighQualityShare) / 100m;
            return (share * high, share * (1 - high));
        }

        static long Floor(decimal bytes) => (long)Math.Min(long.MaxValue, Math.Floor(bytes));
    }

    /// <summary>The smaller of <paramref name="ticks"/> and the cap; no cap leaves it as it is.</summary>
    private static long Capped(long ticks, TimeSpan? cap) => cap is { } c ? Math.Min(ticks, c.Ticks) : ticks;

    /// <summary>Days to ticks, rounded as the planner rounds every number of days.</summary>
    internal static long Ticks(double days) => (long)Math.Round(days * TimeSpan.TicksPerDay);
}
