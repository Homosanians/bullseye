using System.Diagnostics.Metrics;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// The video relay's instruments on the process's <c>Bullseye.Control</c> meter. Tags are the
/// kind (<c>live</c>, <c>preview</c>, <c>audio</c>, <c>recording</c>), the stream, a camera id for live and
/// recordings (a preview's id is not a camera's, so previews carry none), and fixed reasons;
/// never an address, a user or anything the browser sent.
/// </summary>
public sealed class VideoMeasurements
{
    private readonly UpDownCounter<long> _sockets;
    private readonly Counter<long> _socketsEnded;
    private readonly UpDownCounter<long> _recordings;
    private readonly Counter<long> _recordingResponses;
    private readonly Counter<long> _refusals;
    private readonly Counter<long> _bytes;
    private readonly Counter<long> _keyReloads;
    private readonly Counter<long> _keyframes;

    public VideoMeasurements(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _sockets = meter.CreateUpDownCounter<long>("bullseye.video.relay.sockets", "{socket}", "Live and preview sockets being relayed now, by kind, stream and camera.");
        _socketsEnded = meter.CreateCounter<long>("bullseye.video.relay.sockets_ended", "{socket}", "Relayed sockets that ended, by kind, how they ended (core, browser, ended, browser_lost, core_lost, session_ended) and the close code.");
        _recordings = meter.CreateUpDownCounter<long>("bullseye.video.relay.recordings", "{response}", "Segment files being relayed now.");
        _recordingResponses = meter.CreateCounter<long>("bullseye.video.relay.recording_responses", "{response}", "Segment files answered, by the status the browser got.");
        _refusals = meter.CreateCounter<long>("bullseye.video.relay.refusals", "{request}", "Video requests the relay could not serve, by kind and reason: core_unavailable, ticket_refused, core_status, too_many_recordings.");
        _bytes = meter.CreateCounter<long>("bullseye.video.relay.bytes", "By", "Bytes of live and preview video (when a socket ends) and of recordings (when a response ends) relayed to browsers, by kind.");
        _keyReloads = meter.CreateCounter<long>("bullseye.video.relay.ticket_key_reloads", "{reload}", "Times the media ticket key was read again after the media core refused a ticket.");
        _keyframes = meter.CreateCounter<long>("bullseye.video.keyframe_requests", "{event}", "Keyframe requests to cameras (ONVIF SetSynchronizationPoint) and what came of them, by stream and outcome: asked, limited, answered, refused, login_refused, unreachable, fresh, missed, off.");
    }

    public void SocketOpened(string kind, string stream, string? camera) => _sockets.Add(1, Tags(kind, stream, camera));

    public void SocketEnded(string kind, string stream, string? camera, RelayOutcome outcome)
    {
        _sockets.Add(-1, Tags(kind, stream, camera));
        _socketsEnded.Add(1, new("kind", kind), new("end", EndName(outcome.End)), new("code", outcome.Code));
        _bytes.Add(outcome.BytesToBrowser, new KeyValuePair<string, object?>("kind", kind));
    }

    public void RecordingOpened() => _recordings.Add(1);

    public void RecordingEnded() => _recordings.Add(-1);

    /// <summary>The bytes of a segment file handed to the browser, counted when its response ends (kind recording).</summary>
    public void RecordingRelayed(long bytes) => _bytes.Add(bytes, new KeyValuePair<string, object?>("kind", "recording"));

    public void RecordingAnswered(int status) => _recordingResponses.Add(1, new KeyValuePair<string, object?>("status", status));

    public void Refused(string kind, string reason) => _refusals.Add(1, new("kind", kind), new("reason", reason));

    public void KeyReloaded() => _keyReloads.Add(1);

    /// <summary>
    /// A step of a keyframe request (<see cref="KeyframeRequests"/>), by stream: asked, limited,
    /// answered, refused, login_refused, unreachable, fresh, missed, off.
    /// </summary>
    public void Keyframe(string stream, string outcome) => _keyframes.Add(1, new("stream", stream), new("outcome", outcome));

    private static string EndName(RelayEnd end) => end switch
    {
        RelayEnd.Core => "core",
        RelayEnd.Browser => "browser",
        RelayEnd.Ended => "ended",
        RelayEnd.BrowserLost => "browser_lost",
        RelayEnd.CoreLost => "core_lost",
        RelayEnd.SessionEnded => "session_ended",
        _ => "unknown",
    };

    private static KeyValuePair<string, object?>[] Tags(string kind, string stream, string? camera) =>
        camera is null
            ? [new("kind", kind), new("stream", stream)]
            : [new("kind", kind), new("stream", stream), new("camera", camera)];
}
