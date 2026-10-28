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
/// </summary>
internal sealed class CameraEventRecording(SettingsStore? settings, string cameraId, ILogger logger)
{
    private IReadOnlyDictionary<string, bool>? _entries;
    private long _generation;
    private bool _failing;

    /// <summary>How many times the settings were read. For a test of the cache.</summary>
    public int Reads { get; private set; }

    /// <summary>
    /// Whether the settings record this source and kind for the camera: its resolved entry, or the default when no layer sets it
    /// (<see cref="EventRecordPaths.DefaultOf"/>). With no settings store, every type has its default.
    /// </summary>
    public bool Records(string source, string kind)
    {
        if (settings is null)
        {
            return EventRecordPaths.DefaultOf(EventRecordPaths.Of(source, kind));
        }

        // The generation is read before the settings, so a save that lands between the two is read again next time.
        long generation = settings.Generation;
        if (_entries is null || generation != _generation)
        {
            try
            {
                Reads++;
                _entries = settings.Resolve(cameraId).Settings.EventRecording;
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

                return true;
            }
        }

        return EventRecordPaths.Records(_entries, source, kind);
    }
}
