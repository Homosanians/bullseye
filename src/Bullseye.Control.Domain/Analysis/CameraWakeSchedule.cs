using Bullseye.Control.Domain.Events;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// When the camera's own events wake its detector (1d Q5): a wake at the event's start, then one every <see cref="RenewEvery"/> while the
/// event is open, each lasting <see cref="Window"/>, and none once the event has been open <c>events.max_duration</c>. Live sends these as
/// they fall due; an analysis replay rebuilds them from the stored events. Both read the rules here. They still differ where the inputs do:
/// <list type="bullet">
/// <item>live anchors its wakes at the time the bus delivered the start; the schedule anchors them at the stored <c>StartUtc</c>;</item>
/// <item>a restart of the control host drops live's timers, so live sends no more renewals for an event open across it; the schedule does;</item>
/// <item>the schedule ignores <c>detection.enabled</c> and takes the settings as they are now, not as they changed during an event, as the
/// owner chose; live reads both again at each renewal.</item>
/// </list>
/// </summary>
public static class CameraWakeSchedule
{
    /// <summary>How long one wake keeps the detector on (the plan's tier-0 constant; no setting holds it).</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    /// <summary>How often a wake is renewed while its event is open: well within <see cref="Window"/>, so the detector never lapses.</summary>
    public static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The <c>detection.wake</c> value under which a camera event wakes the detector: <c>camera_events</c> for the kinds
    /// <see cref="CameraEventGate.IsCoveredByTheDetector"/> names, <c>sound</c> for the camera's audio alarm, none for any other. Under
    /// <c>always</c> none wakes it: the detector is running already.
    /// </summary>
    public static string? WakeFor(string source, string kind) =>
        CameraEventGate.IsCoveredByTheDetector(source, kind) ? DetectorWake.CameraEvents
        : (source, kind) == (CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm) ? DetectorWake.Sound
        : null;

    /// <summary>Whether an event of this source and kind wakes the detector under <paramref name="detectionWake"/>.</summary>
    public static bool Wakes(string source, string kind, IReadOnlyList<string> detectionWake) =>
        WakeFor(source, kind) is { } wake && DetectorWake.Has(detectionWake, wake);

    /// <summary>
    /// Whether a wake at <paramref name="at"/> still falls inside an event that started at <paramref name="start"/>: it has been open for
    /// less than <c>events.max_duration</c>, the cap at which the box ends an event itself.
    /// </summary>
    public static bool WithinCap(DateTimeOffset start, DateTimeOffset at, TimeSpan maxDuration) => at - start < maxDuration;

    /// <summary>
    /// The earliest start of an event whose wakes can reach <paramref name="from"/>: a capped event's last wake is sent just under
    /// <paramref name="maxDuration"/> after its start and lasts <see cref="Window"/>. Pass <see cref="Wakes(IEnumerable{BoxEvent}, IReadOnlyList{string}, TimeSpan, DateTimeOffset, DateTimeOffset)"/>
    /// every event of the camera that starts from here.
    /// </summary>
    public static DateTimeOffset EventsFrom(DateTimeOffset from, TimeSpan maxDuration) => from - maxDuration - Window;

    /// <summary>
    /// The wakes the camera's events give, in time order, kept when they are alive somewhere in [<paramref name="from"/>,
    /// <paramref name="to"/>). One per send, as live sends them: at the event's start and every <see cref="RenewEvery"/> after it while
    /// the event is open (before its end, and within the cap), each until <see cref="Window"/> later. A caller passes every event of the
    /// camera that starts from <see cref="EventsFrom"/>, or a long event begun before the span is lost.
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> Wakes(
        IEnumerable<BoxEvent> events, IReadOnlyList<string> detectionWake, TimeSpan maxDuration, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(detectionWake);
        List<(DateTimeOffset At, DateTimeOffset Until)> wakes = [];
        foreach (BoxEvent e in events)
        {
            if (!Wakes(e.Source, e.Kind, detectionWake))
            {
                continue;
            }

            for (DateTimeOffset at = e.StartUtc; at < to; at += RenewEvery)
            {
                bool isStart = at == e.StartUtc;
                bool beforeEnd = e.EndUtc is not { } end || at < end;
                if (!WithinCap(e.StartUtc, at, maxDuration) || !(isStart || beforeEnd))
                {
                    break;
                }

                bool aliveInSpan = at + Window > from;
                if (aliveInSpan)
                {
                    wakes.Add((at, at + Window));
                }
            }
        }

        wakes.Sort((a, b) => a.At.CompareTo(b.At));
        return wakes;
    }
}
