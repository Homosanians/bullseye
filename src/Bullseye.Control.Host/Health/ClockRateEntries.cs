using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Health;

/// <summary>
/// A camera clock that runs at the wrong rate, as the log keeps it: the media core corrects the timestamps itself, and only
/// the first minute or two, before the rate was measured, were stamped wrong, so it is no open problem. It is one finished information event
/// (<see cref="SystemEventKinds.CameraClockRateCorrected"/>, starting and ending when it is written) per camera and stream, written when the
/// stream is first seen corrected, and one more only when the correction changes materially: the rate moves by <see cref="MaterialChange"/> or
/// more from the entry last written, or the frames come to be stamped by their arrival, or back. A reconnect, which measures the rate again a
/// hair off, writes nothing, and neither does a restart: the last entry of each stream is read back from the log.
/// The camera's health keeps the media core's live <c>camera-clock-rate-corrected</c> alert, so the quirk can be found there too.
/// </summary>
/// <param name="streams">The streams as the media core last said.</param>
/// <param name="cameraName">A camera's name by its id; null for one that is gone.</param>
/// <param name="store">The log, read for each stream's last entry.</param>
/// <param name="events">Where the entries are written.</param>
/// <param name="time">The clock.</param>
public sealed class ClockRateEntries(Func<IReadOnlyList<Wire.StreamStatus>> streams, Func<string, string?> cameraName, EventStore store, OpenEvents events, TimeProvider time)
{
    /// <summary>The relative change of the rate that is written again: the media core's own threshold for correcting a clock at all (2 %).</summary>
    public const double MaterialChange = 0.02;

    /// <summary>The name in <see cref="BoxEvent.Data"/> of the stream: <c>main</c> or <c>sub</c>.</summary>
    public const string Role = "role";

    /// <summary>The name in <see cref="BoxEvent.Data"/> of what is done: <see cref="Scaled"/> or <see cref="Arrival"/>.</summary>
    public const string Correction = "correction";

    /// <summary>The name in <see cref="BoxEvent.Data"/> of the measured rate, for a <see cref="Scaled"/> correction: media seconds per real second.</summary>
    public const string Rate = "rate";

    /// <summary>The camera's timestamps, scaled by the rate its clock was measured to run at.</summary>
    public const string Scaled = "rate_corrected";

    /// <summary>The frames are stamped by the time they arrive: the rate keeps changing.</summary>
    public const string Arrival = "arrival_stamped";

    /// <summary>How many entries of a camera are read back to find a stream's last.</summary>
    private const int ReadBack = 50;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly Dictionary<(string Camera, string Role), (string Correction, double Rate)?> _last = [];

    /// <summary>One look at the streams. Called by <see cref="HealthAlertEvents.Pass"/> once the media core has settled, under its lock.</summary>
    public void Pass()
    {
        foreach (Wire.StreamStatus stream in streams())
        {
            (string Correction, double Rate)? now = stream.ClockCorrection switch
            {
                Wire.StreamClockCorrection.RateCorrected when stream.HasClockMediaSecondsPerSecond && stream.ClockMediaSecondsPerSecond > 0 => (Scaled, stream.ClockMediaSecondsPerSecond),
                Wire.StreamClockCorrection.ArrivalStamped => (Arrival, 0),
                _ => null,
            };
            if (now is not { } correction || string.IsNullOrEmpty(stream.CameraId))
            {
                continue;
            }

            string role = stream.Role == Wire.StreamRole.Sub ? "sub" : "main";
            var key = (stream.CameraId, role);
            if (!_last.TryGetValue(key, out (string Correction, double Rate)? last))
            {
                last = _last[key] = Written(stream.CameraId, role);
            }

            if (last is { } before && !Material(before, correction))
            {
                continue;
            }

            Write(stream.CameraId, role, correction);
            _last[key] = correction;
        }
    }

    /// <summary>True when the correction differs enough from the one last written to be written again.</summary>
    internal static bool Material((string Correction, double Rate) before, (string Correction, double Rate) now) =>
        before.Correction != now.Correction
        || (now.Correction == Scaled && (before.Rate <= 0 || Math.Abs((now.Rate / before.Rate) - 1) >= MaterialChange));

    /// <summary>The stream's last entry in the log; null when there is none (an open span from before the owner's decision holds no role).</summary>
    private (string Correction, double Rate)? Written(string camera, string role)
    {
        foreach (BoxEvent e in store.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.CameraClockRateCorrected, camera, null, ReadBack)))
        {
            if (e.Data.GetValueOrDefault(Role) == role && e.Data.GetValueOrDefault(Correction) is { Length: > 0 } correction)
            {
                double rate = double.TryParse(e.Data.GetValueOrDefault(Rate), NumberStyles.Float, CultureInfo.InvariantCulture, out double read) ? read : 0;
                return (correction, rate);
            }
        }

        return null;
    }

    private void Write(string camera, string role, (string Correction, double Rate) correction)
    {
        DateTimeOffset now = time.GetUtcNow();
        string name = cameraName(camera) ?? camera;
        string message = correction.Correction == Scaled
            ? string.Create(CultureInfo.InvariantCulture, $"{name}, {role} stream: its clock runs at {correction.Rate:0.00}× real time; Bullseye corrects the timestamps.")
            : $"{name}, {role} stream: its clock does not keep a steady rate; Bullseye stamps its frames by the time they arrive.";
        var data = new Dictionary<string, string>(StringComparer.Ordinal) { [Role] = role, [Correction] = correction.Correction };
        if (correction.Correction == Scaled)
        {
            data[Rate] = correction.Rate.ToString("0.0###", CultureInfo.InvariantCulture);
        }

        events.Record(new BoxEvent(
            EventIds.New(now, Random), EventSources.System, SystemEventKinds.CameraClockRateCorrected, camera, EventSeverity.Info, now, now, message, data));
    }
}
