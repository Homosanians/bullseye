using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Which of one camera's event types the settings record (<c>events.record.&lt;source&gt;.&lt;kind&gt;</c>), as its event loop asks at
/// each event that would start. The camera's resolved entries are kept with the <see cref="SettingsStore.Generation"/> they were read at
/// and read again only when a save has moved it, so a change applies to the next event and a busy camera costs no settings read per
/// event. One per event loop, used on that loop's task only, so a camera deleted and added again under its id starts afresh.
/// <para>
/// Settings that cannot be read are no reason to lose an event: every type is recorded, and a warning is logged once, until a read
/// succeeds again.
/// </para>
/// <para>
/// A type that is not recorded is noted in <paramref name="seen"/> (throttled there), so the Event types tree has a row for it even
/// though the event log holds none: a type that starts off can be switched on once the camera has sent it once.
/// </para>
/// </summary>
internal sealed class CameraEventRecording(SettingsStore? settings, string cameraId, ILogger logger, SeenKindStore? seen = null)
{
    private IReadOnlyDictionary<string, bool>? _entries;
    private TimeSpan _maxDuration = BuiltInDefaults.Settings.MaxEventDuration;
    private bool _detectionEnabled = BuiltInDefaults.Settings.DetectionEnabled;
    private long _generation;
    private bool _failing;
    private bool _seenFailing;

    /// <summary>How many times the settings were read. For a test of the cache.</summary>
    public int Reads { get; private set; }

    /// <summary>
    /// Whether the settings record this source and kind for the camera: its resolved entry, or the default when no layer sets it
    /// (<see cref="EventRecordPaths.DefaultOf(string, bool)"/>, for the camera's <c>detection.enabled</c>). With no settings store, every
    /// type has its default. A type that is not recorded is noted as seen.
    /// </summary>
    public bool Records(string source, string kind)
    {
        if (Resolve(source, kind))
        {
            return true;
        }

        Saw(source, kind);
        return false;
    }

    /// <summary>
    /// The camera's <c>events.max_duration</c>: how long one of its state events may stay open before its loop ends it. Read with the
    /// event types, at the same generation: the default with no settings store, and the last value read while the settings cannot be read.
    /// </summary>
    public TimeSpan MaxDuration()
    {
        Refresh();
        return _maxDuration;
    }

    private bool Resolve(string source, string kind)
    {
        if (settings is null)
        {
            return EventRecordPaths.DefaultOf(EventRecordPaths.Of(source, kind), _detectionEnabled);
        }

        return !Refresh() || _entries is null || EventRecordPaths.Records(_entries, source, kind, _detectionEnabled);
    }

    // Reads the camera's settings again when a save has moved the generation. False when they cannot be read: every type is then recorded.
    private bool Refresh()
    {
        if (settings is null)
        {
            return true;
        }

        // The generation is read before the settings, so a save that lands between the two is read again next time.
        long generation = settings.Generation;
        if (_entries is null || generation != _generation)
        {
            try
            {
                Reads++;
                EffectiveSettings resolved = settings.Resolve(cameraId).Settings;
                _entries = resolved.EventRecording;
                _maxDuration = resolved.MaxEventDuration;
                _detectionEnabled = resolved.DetectionEnabled;
                _generation = generation;
                _failing = false;
            }
            catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
            {
                _entries = null;
                if (!_failing)
                {
                    _failing = true;
                    ControlLog.CameraEventRecordingUnreadable(logger, cameraId, error.GetType().Name);
                }

                return false;
            }
        }

        return true;
    }

    // Only a path that can be set is noted: a camera's status reports are always recorded and never listed.
    private void Saw(string source, string kind)
    {
        if (seen is null || !EventRecordPaths.IsValid(EventRecordPaths.Of(source, kind)))
        {
            return;
        }

        try
        {
            seen.Saw(cameraId, source, kind);
            _seenFailing = false;
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            if (!_seenFailing)
            {
                _seenFailing = true;
                ControlLog.CameraSeenKindUnwritable(logger, cameraId, error.GetType().Name);
            }
        }
    }
}
