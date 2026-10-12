using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Settings;

public enum ChangeImpact
{
    Live,
    RestartsSession,
}

/// <summary>
/// One setting that differs between two effective configs of a camera.
/// <paramref name="RestartStreams"/> lists the stream sessions the change restarts; it
/// is empty when the change applies live.
/// </summary>
public sealed record SettingChange(string Path, ChangeImpact Impact, IReadOnlyList<StreamRole> RestartStreams);

/// <summary>
/// Says which settings differ between two effective configs of one camera, and what
/// applying each change costs.
///
/// Spec choices, since the spec does not yet say which Phase 1 settings restart a session:
/// <list type="bullet">
/// <item>Recorded streams: a stream that starts or stops being recorded has its
/// session restarted; the other stream's session is untouched.</item>
/// <item>Audio: the audio track is negotiated when a session is set up, so the
/// sessions of the recorded streams restart.</item>
/// <item>Everything else applies live, including the segment length (from the next
/// segment) and the silence timeouts (the watchdog reads them on each check).</item>
/// </list>
/// </summary>
public static class SettingsComparison
{
    private static readonly StreamRole[] AllStreams = [StreamRole.Main, StreamRole.Sub];

    public static IReadOnlyList<SettingChange> Compare(EffectiveSettings before, EffectiveSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changes = new List<SettingChange>();

        Live(SettingPaths.Mode, before.Mode == after.Mode);
        Live(SettingPaths.Schedule, Equals(before.Schedule, after.Schedule));
        if (before.Streams != after.Streams)
        {
            Restart(SettingPaths.Streams, role => before.Streams.Includes(role) != after.Streams.Includes(role));
        }

        if (before.Audio != after.Audio)
        {
            Restart(SettingPaths.Audio, role => after.Streams.Includes(role));
        }

        Live(SettingPaths.SegmentLength, before.SegmentLength == after.SegmentLength);
        Live(SettingPaths.PreRoll, before.PreRoll == after.PreRoll);
        Live(SettingPaths.PostRoll, before.PostRoll == after.PostRoll);
        Live(SettingPaths.CountedEvents, SameSet(before.CountedEvents, after.CountedEvents));
        Live(SettingPaths.HoldWindow, before.HoldWindow == after.HoldWindow);

        foreach (string eventType in EventTypesOf(before).Union(EventTypesOf(after), StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            EventTypeSettings? was = Entry(before, eventType);
            EventTypeSettings? now = Entry(after, eventType);
            Live(SettingPaths.PreRollFor(eventType), was?.PreRoll == now?.PreRoll);
            Live(SettingPaths.PostRollFor(eventType), was?.PostRoll == now?.PostRoll);
            Live(SettingPaths.RetentionFor(eventType), was?.RetentionDays == now?.RetentionDays);
        }

        Live(SettingPaths.RetentionMain, before.RetentionMainDays == after.RetentionMainDays);
        Live(SettingPaths.RetentionSub, before.RetentionSubDays == after.RetentionSubDays);
        Live(SettingPaths.CameraShare, before.CameraSharePercent == after.CameraSharePercent);
        Live(SettingPaths.EventCap, before.EventCapPercent == after.EventCapPercent);
        Live(SettingPaths.MainSilenceTimeout, before.MainSilenceTimeout == after.MainSilenceTimeout);
        Live(SettingPaths.SubSilenceTimeout, before.SubSilenceTimeout == after.SubSilenceTimeout);
        Live(SettingPaths.LogRules, (before.LogRules ?? []).SequenceEqual(after.LogRules ?? []));

        return changes;

        void Live(string path, bool same)
        {
            if (!same)
            {
                changes.Add(new SettingChange(path, ChangeImpact.Live, []));
            }
        }

        void Restart(string path, Func<StreamRole, bool> affects) =>
            changes.Add(new SettingChange(path, ChangeImpact.RestartsSession, [.. AllStreams.Where(affects)]));
    }

    /// <summary>The stream sessions a set of changes restarts, each once.</summary>
    public static IReadOnlyList<StreamRole> StreamsToRestart(IEnumerable<SettingChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return [.. changes.SelectMany(change => change.RestartStreams).Distinct().Order()];
    }

    private static bool SameSet(IReadOnlyList<string>? left, IReadOnlyList<string>? right) =>
        new HashSet<string>(left ?? [], StringComparer.Ordinal).SetEquals(right ?? []);

    private static IEnumerable<string> EventTypesOf(EffectiveSettings settings) => settings.PerEventType?.Keys ?? [];

    private static EventTypeSettings? Entry(EffectiveSettings settings, string eventType) =>
        settings.PerEventType is not null && settings.PerEventType.TryGetValue(eventType, out EventTypeSettings? entry)
            ? entry
            : null;
}
