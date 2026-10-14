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
/// The media core as the control plane sees it. A seam because it has two implementations: the
/// gRPC client, and the fake the API tests run against. Every member throws
/// <see cref="MediaUnavailableException"/> when the media core does not answer, and nothing else for
/// that; <see cref="MediaRefusedException"/> when it answers that it cannot use the request at all.
/// A cancelled <see cref="CancellationToken"/> throws <see cref="OperationCanceledException"/>.
/// </summary>
public interface IMediaCore
{
    Task<Wire.StatusReply> GetStatusAsync(CancellationToken cancellation);

    Task<Wire.ApplyReply> ApplyAsync(Wire.DesiredConfiguration desired, CancellationToken cancellation);

    Task<Wire.CoverageReply> GetCoverageAsync(Wire.CoverageRequest request, CancellationToken cancellation);

    Task<Wire.SegmentsReply> ListSegmentsAsync(Wire.SegmentsRequest request, CancellationToken cancellation);

    Task<Wire.PreviewReply> StartPreviewAsync(Wire.PreviewRequest request, CancellationToken cancellation);

    Task StopPreviewAsync(string previewId, CancellationToken cancellation);

    /// <summary>A connected WebSocket to a live or preview stream. The caller disposes it.</summary>
    Task<WebSocket> OpenLiveAsync(string camera, string stream, string ticket, CancellationToken cancellation);

    /// <summary>The media core's answer for one segment file, headers read and body not yet. The caller disposes it.</summary>
    Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, CancellationToken cancellation);
}
