using Bullseye.Media.Storage;
using Grpc.Core;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Media.Host;

/// <summary>
/// The gRPC face of <see cref="MediaControl"/>, as the contract's ERRORS rule has it: a request that cannot be used is
/// INVALID_ARGUMENT with the reason in plain words (which never holds an address or a login), one that cannot be
/// answered now is UNAVAILABLE, which the caller asks again after, and a preview past the limit is RESOURCE_EXHAUSTED. Anything else is left to gRPC, which with detailed
/// errors off says nothing of it.
/// </summary>
public sealed class MediaControlService(MediaControl control, AnalysisFeeds? feeds = null, RecordedReads? recorded = null) : Wire.MediaCoreControl.MediaCoreControlBase
{
    /// <summary>
    /// Recorded reads. Who may call it is settled before the call gets here, as for the feed (<see cref="FeedCallGate"/>).
    /// A media core without them (no index of its recordings) answers UNIMPLEMENTED. A request that cannot be used is INVALID_ARGUMENT;
    /// a file or the index that cannot be read now is UNAVAILABLE, which the caller asks again after.
    /// </summary>
    public override async Task ReadRecorded(Wire.RecordedRead request, IServerStreamWriter<Wire.RecordedBatch> responseStream, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);
        if (recorded is null)
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "This media core has no recorded reads."));
        }

        try
        {
            RecordedReads.Validate(request);
        }
        catch (ArgumentException error)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message));
        }

        // Only the request's own check is INVALID_ARGUMENT: an ArgumentException from deeper is a fault, left to gRPC.
        try
        {
            string? grant = context.RequestHeaders?.GetValue(Bullseye.Security.ReadGrant.Header);
            await recorded.ReadAsync(request, grant, batch => responseStream.WriteAsync(batch, context.CancellationToken), context.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or SegmentStoreException or SegmentIndexException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The message of any of these may name a path; the caller needs only to know to ask again.
            throw new RpcException(new Status(StatusCode.Unavailable, "The recordings could not be read just now."));
        }
    }

    /// <summary>
    /// The analysis feed. Who may call it, and where, is settled before the call gets here (the feed socket's
    /// peer check and the identity gate in <see cref="ServeHost"/>). A media core without the feed answers UNIMPLEMENTED.
    /// </summary>
    public override Task OpenAnalysisFeed(IAsyncStreamReader<Wire.FeedControl> requestStream, IServerStreamWriter<Wire.FeedBatch> responseStream, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);
        if (feeds is null)
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "This media core has no analysis feed."));
        }

        // A call whose batch is not taken within the write deadline is broken off at the transport, so the pending write lets go too.
        return feeds.RunAsync(requestStream, responseStream.WriteAsync, context.CancellationToken, () => context.GetHttpContext().Abort());
    }

    public override Task<Wire.ApplyReply> Apply(Wire.DesiredConfiguration request, ServerCallContext context) => Guarded(() => control.ApplyAsync(request));

    public override Task<Wire.StatusReply> GetStatus(Wire.StatusRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.Status()));

    public override Task<Wire.CoverageReply> GetCoverage(Wire.CoverageRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.Coverage(request)));

    public override Task<Wire.SegmentsReply> ListSegments(Wire.SegmentsRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.Segments(request)));

    public override Task<Wire.FootageReply> GetNextFootage(Wire.NextFootageRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.NextFootage(request)));

    public override Task<Wire.FootageReply> GetPreviousFootage(Wire.PreviousFootageRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.PreviousFootage(request)));

    public override Task<Wire.ExtentReply> GetExtent(Wire.ExtentRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.Extent(request)));

    public override Task<Wire.FootageDaysReply> GetFootageDays(Wire.FootageDaysRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.FootageDays(request)));

    public override Task<Wire.PreviewReply> StartPreview(Wire.PreviewRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guarded(() => control.StartPreviewAsync(request, context.CancellationToken));
    }

    public override Task<Wire.StopPreviewReply> StopPreview(Wire.StopPreviewRequest request, ServerCallContext context) => Guarded(async () =>
    {
        await control.StopPreviewAsync(request.PreviewId).ConfigureAwait(false);
        return new Wire.StopPreviewReply();
    });

    public override Task<Wire.RetryCameraReply> RetryCamera(Wire.RetryCameraRequest request, ServerCallContext context) => Guarded(() => control.RetryCameraAsync(request));

    public override Task<Wire.EventFootageReply> SetEventFootage(Wire.EventFootage request, ServerCallContext context) => Guarded(() => Task.FromResult(control.SetEventFootage(request)));

    public override Task<Wire.AcknowledgeOutagesReply> AcknowledgeOutages(Wire.AcknowledgeOutagesRequest request, ServerCallContext context) => Guarded(() => Task.FromResult(control.AcknowledgeOutages(request)));

    public override Task<Wire.BackchannelProbeReply> ProbeBackchannel(Wire.BackchannelProbeRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guarded(() => control.ProbeBackchannelAsync(request, context.CancellationToken));
    }

    public override Task<Wire.DeleteCameraFootageReply> DeleteCameraFootage(Wire.DeleteCameraFootageRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guarded(() => control.DeleteCameraFootageAsync(request, context.CancellationToken));
    }

    private static async Task<T> Guarded<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ArgumentException error)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message));
        }
        catch (PreviewLimitException error)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, error.Message));
        }
        catch (MediaCoreNotReadyException error)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, error.Message));
        }
        catch (SegmentIndexException)
        {
            // Its message names the index file's path; the caller needs only to know to ask again.
            throw new RpcException(new Status(StatusCode.Unavailable, "The index of the recordings cannot be read now."));
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
        {
            // Disposed: the stop closed the index while this call still ran.
            throw new RpcException(new Status(StatusCode.Unavailable, "The index of the recordings cannot be read now."));
        }
    }
}
