using System.Net.WebSockets;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// The media core does not answer: it is starting, stopped, unreachable, too slow, or it is not the
/// process this one trusts. Recording may well be running all the same. The message names no host,
/// no address and no login, so it may be shown and logged.
/// </summary>
public sealed class MediaUnavailableException : Exception
{
    /// <summary>
    /// True when the media core answered, and what it answered cannot be used yet: its index of the recordings is still
    /// being rebuilt after a restart, so a list of segments may be missing footage. The API says "being indexed", not
    /// "does not answer".
    /// </summary>
    public bool RecordingsIndexing { get; init; }

    /// <summary>
    /// True when the media core lists a segment and does not give its file: the file is gone while its row stays (removed
    /// outside the recorder, a volume that lists nothing just now). A clip made without it would be shorter than the
    /// footage the box says it keeps, so it is not made of that stream.
    /// </summary>
    public bool SegmentFileMissing { get; init; }

    public MediaUnavailableException()
        : base("The media core does not answer.")
    {
    }

    public MediaUnavailableException(string message)
        : base(message)
    {
    }

    public MediaUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The media core answered and refused the request as a whole (gRPC <c>INVALID_ARGUMENT</c>);
/// nothing was changed. <see cref="Exception.Message"/> is the media core's reason, which by the
/// contract holds no address and no login.
/// </summary>
public sealed class MediaRefusedException : Exception
{
    /// <summary>
    /// True when the media core refused because it runs as much of something as it may (gRPC RESOURCE_EXHAUSTED: as many
    /// previews as it allows). The request was right; it may be asked again once something else has ended.
    /// </summary>
    public bool LimitReached { get; init; }

    public MediaRefusedException()
        : base("The media core refused the request.")
    {
    }

    public MediaRefusedException(string message)
        : base(message)
    {
    }

    public MediaRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The media core answered a request for video with an HTTP status instead of the stream: 401 for
/// a ticket it does not take (signed with a key it no longer has, say), 404 for a stream it does
/// not know, 400 for a request that is not a WebSocket. Nothing was opened.
/// </summary>
public sealed class MediaStreamRefusedException : Exception
{
    public MediaStreamRefusedException()
        : base("The media core refused to open the stream.")
    {
    }

    public MediaStreamRefusedException(string message)
        : base(message)
    {
    }

    public MediaStreamRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The HTTP status the media core answered.</summary>
    public int Status { get; init; }
}

/// <summary>
/// The media core as the control plane sees it. A seam because it has two implementations: the
/// gRPC client, and the fake the API tests run against. Every member throws
/// <see cref="MediaUnavailableException"/> when the media core does not answer, and nothing else for
/// that; <see cref="MediaRefusedException"/> when it answers that it cannot use the request at all;
/// and, from the video openers (<see cref="OpenLiveAsync"/>, <see cref="OpenPreviewAsync"/>),
/// <see cref="MediaStreamRefusedException"/> with the HTTP status the media core answered instead of
/// the stream (401 for a ticket it does not take). <see cref="GetSegmentAsync"/> returns the media
/// core's status as it is, 401 included. A cancelled <see cref="CancellationToken"/> throws
/// <see cref="OperationCanceledException"/>.
/// </summary>
public interface IMediaCore
{
    Task<Wire.StatusReply> GetStatusAsync(CancellationToken cancellation);

    Task<Wire.ApplyReply> ApplyAsync(Wire.DesiredConfiguration desired, CancellationToken cancellation);

    /// <summary>Replaces the footage counted events protect (revision 3). A set the media core cannot use throws <see cref="MediaRefusedException"/>.</summary>
    Task<Wire.EventFootageReply> SetEventFootageAsync(Wire.EventFootage footage, CancellationToken cancellation);

    /// <summary>Drops the outages with these ids from the media core's status. Only to be called for ids the status offered.</summary>
    Task<Wire.AcknowledgeOutagesReply> AcknowledgeOutagesAsync(Wire.AcknowledgeOutagesRequest request, CancellationToken cancellation);

    /// <summary>
    /// Deletes the footage of a camera the media core no longer runs (a deleted camera), except the kept ranges; with
    /// <c>dry_run</c>, says what would go. A camera it still runs, or an id that is no camera's, throws
    /// <see cref="MediaRefusedException"/>. A media core older than the method throws <see cref="MediaUnavailableException"/>.
    /// </summary>
    Task<Wire.DeleteCameraFootageReply> DeleteCameraFootageAsync(Wire.DeleteCameraFootageRequest request, CancellationToken cancellation);

    Task<Wire.CoverageReply> GetCoverageAsync(Wire.CoverageRequest request, CancellationToken cancellation);

    Task<Wire.SegmentsReply> ListSegmentsAsync(Wire.SegmentsRequest request, CancellationToken cancellation);

    /// <summary>Where footage of one stream is next from a moment on: one bounded read of the media core's index.</summary>
    Task<Wire.FootageReply> GetNextFootageAsync(Wire.NextFootageRequest request, CancellationToken cancellation);

    /// <summary>Where footage of one stream was last before a moment.</summary>
    Task<Wire.FootageReply> GetPreviousFootageAsync(Wire.PreviousFootageRequest request, CancellationToken cancellation);

    /// <summary>The oldest start and the newest end of a camera's footage, per stream.</summary>
    Task<Wire.ExtentReply> GetExtentAsync(Wire.ExtentRequest request, CancellationToken cancellation);

    /// <summary>The footage of a camera per bucket of time, both streams (2 to 32 ascending boundaries).</summary>
    Task<Wire.FootageDaysReply> GetFootageDaysAsync(Wire.FootageDaysRequest request, CancellationToken cancellation);

    Task<Wire.PreviewReply> StartPreviewAsync(Wire.PreviewRequest request, CancellationToken cancellation);

    Task StopPreviewAsync(string previewId, CancellationToken cancellation);

    /// <summary>
    /// Whether a stream address offers an ONVIF audio backchannel (Phase 1e, talk): the media core's own short session, DESCRIBE only.
    /// A camera that was not reached is <c>answered</c> false. An older media core throws <see cref="MediaUnavailableException"/>.
    /// </summary>
    Task<Wire.BackchannelProbeReply> ProbeBackchannelAsync(Wire.BackchannelProbeRequest request, CancellationToken cancellation);

    /// <summary>
    /// A connected WebSocket to a configured camera's live stream (ticket use <c>live</c>). The caller disposes it.
    /// <paramref name="keyframeAsked"/>: the camera was just asked for a keyframe for this viewer, which the media core
    /// may wait a moment for (<see cref="KeyframeRequests"/>).
    /// </summary>
    /// <exception cref="MediaStreamRefusedException">The media core answered with a status instead (401: the ticket).</exception>
    Task<WebSocket> OpenLiveAsync(string camera, string stream, string ticket, bool keyframeAsked, CancellationToken cancellation);

    /// <summary>
    /// A connected WebSocket to the live audio of a configured camera's stream (Phase 1e, Task 5): the media core's
    /// <c>/live/{camera}/{stream}/audio</c>, ticket use <c>live</c> for the stream with its <c>/audio</c> part. The caller disposes it.
    /// </summary>
    /// <param name="codec"><c>pass</c>, <c>opus</c>, <c>flac</c> or <c>aac</c>.</param>
    /// <param name="fromMs">Where the listener's timeline starts, in Unix milliseconds: the start of its video backlog.</param>
    /// <exception cref="MediaStreamRefusedException">The media core answered with a status instead (401: the ticket).</exception>
    Task<WebSocket> OpenLiveAudioAsync(string camera, string stream, string codec, decimal fromMs, string ticket, CancellationToken cancellation);

    /// <summary>
    /// A connected WebSocket to the talk socket of a configured camera (Phase 1e, talk): the media core's <c>/talk/{camera}</c>, ticket
    /// use <c>talk</c>. The caller disposes it.
    /// </summary>
    /// <exception cref="MediaStreamRefusedException">The media core answered with a status instead (401: the ticket).</exception>
    Task<WebSocket> OpenTalkAsync(string camera, string ticket, CancellationToken cancellation);

    /// <summary>
    /// A connected WebSocket to a stream of a preview (ticket use <c>preview</c>): the media core's
    /// own route for previews, never the live route, so a preview id spelled like a camera id
    /// reaches only the preview. The caller disposes it.
    /// </summary>
    /// <exception cref="MediaStreamRefusedException">The media core answered with a status instead (401: the ticket).</exception>
    Task<WebSocket> OpenPreviewAsync(string previewId, string stream, string ticket, CancellationToken cancellation);

    /// <summary>The media core's answer for one segment file, headers read and body not yet. The caller disposes it.</summary>
    Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, CancellationToken cancellation);

    /// <summary>
    /// The same in one of D19's views (Phase 1e, Task 7); a null view is the default, the one of
    /// <see cref="GetSegmentAsync(string, string, long, string, string?, CancellationToken)"/>.
    /// </summary>
    Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, RecordingView? view, CancellationToken cancellation);

    /// <summary>
    /// The media core's answer for the bytes of a still at a moment (Unix milliseconds): with <paramref name="head"/> the place only
    /// (the time of the keyframe in <c>X-Bullseye-Still-At</c>, no body), otherwise the init segment and the fragment of that keyframe.
    /// Headers read, body not yet; the status is the media core's as it is, 401 included. The caller disposes it.
    /// </summary>
    Task<HttpResponseMessage> GetStillAsync(string camera, string stream, long atMs, string ticket, bool head, CancellationToken cancellation);

    /// <summary>
    /// The media core's keyframe answer for some moments (Unix milliseconds, at most <c>KeyframeWire.MaxMoments</c>): the recording's
    /// own keyframes and decoder configuration for the browser to decode (trick play). Headers read, body not yet; the status is the
    /// media core's as it is, 401 included. The caller disposes it.
    /// </summary>
    Task<HttpResponseMessage> GetKeyframesAsync(string camera, string stream, IReadOnlyList<long> moments, string ticket, CancellationToken cancellation);
}
