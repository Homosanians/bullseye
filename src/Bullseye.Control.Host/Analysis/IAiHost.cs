using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// The AI host as the control host speaks to it (1d D5, D6), wherever it runs: on this box over its Unix socket, or on another machine
/// over mutual TLS. Nothing sent names a file on this box, a camera's address or a login. While no camera uses the
/// detector it is never dialled.
/// </summary>
public interface IAiHost
{
    /// <summary>Raised each time the AI host is reached again after it was not (a watch opened): the current configuration then goes to it.</summary>
    event Action? Connected;

    /// <summary>Sends the configuration; the reply names the version in force and any camera or model the AI host refused.</summary>
    /// <exception cref="AiHostUnavailableException">The AI host is not dialled now, cannot be reached, or is not the AI host.</exception>
    Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, CancellationToken cancellation);

    /// <summary>The same within <paramref name="limit"/>: shorter for a configuration that switches no model, such as the final empty one.</summary>
    /// <exception cref="AiHostUnavailableException">As for the other overload, or the AI host did not answer within the limit.</exception>
    Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, TimeSpan limit, CancellationToken cancellation);

    /// <summary>The AI host's status; null when it is not running, not reached, or not dialled now.</summary>
    Task<AiStatusReply?> StatusAsync(CancellationToken cancellation);

    /// <summary>
    /// The contract revision the AI host speaks, for the update gate, asked within <paramref name="limit"/> whether or not a camera uses
    /// the detector; null when it does not answer in time.
    /// </summary>
    Task<int?> ContractRevisionAsync(TimeSpan limit, CancellationToken cancellation);

    /// <summary>
    /// The AI host's results for as long as <paramref name="cancellation"/> lets it: it dials only while a camera uses the detector, and
    /// reconnects with backoff when the link is lost. Ends with <see cref="OperationCanceledException"/> only.
    /// </summary>
    IAsyncEnumerable<AnalysisResult> WatchAsync(CancellationToken cancellation);

    /// <summary>A camera's own event that wakes its detector until <paramref name="until"/> (Q5). Nothing is sent while the AI host is not dialled.</summary>
    Task TriggerAsync(string cameraId, DateTimeOffset until, string source, string kind, CancellationToken cancellation);

    /// <summary>Whether a PTZ camera is at its home preset and whether it moves (D26; the callers are Task 12c's).</summary>
    Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, CancellationToken cancellation);

    /// <summary>
    /// The same, saying (1k D4) whether the move is autotrack's own, whose motion <see cref="SetPtzMotionAsync"/> sent: its end then keeps
    /// the camera's tracks. A link that cannot say it sends the state alone, and the move's end ends the tracks (D26).
    /// </summary>
    Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, bool ownMove, CancellationToken cancellation) =>
        SetPtzStateAsync(cameraId, atHome, moving, cancellation);

    /// <summary>
    /// 1k D2: follows the camera's track at the request's point (its reply names the track, or why not: <c>nothing_there</c>,
    /// <c>not_running</c>), or with <c>stop</c> follows nothing. The followed track's boxes come in <see cref="WatchAsync"/> as targets.
    /// </summary>
    /// <exception cref="AiHostUnavailableException">The AI host cannot be reached or did not answer in time.</exception>
    Task<FollowReply> FollowAsync(FollowRequest request, CancellationToken cancellation) =>
        throw new AiHostUnavailableException("This AI host link follows nothing.");

    /// <summary>
    /// 1k D2, D4: the image motion autotrack's commands should cause (picture motion, on the frames' timeline). Nothing is sent while the
    /// AI host is not dialled.
    /// </summary>
    /// <exception cref="AiHostUnavailableException">The AI host cannot be reached, did not answer, or refused the segments.</exception>
    Task SetPtzMotionAsync(PtzMotion motion, CancellationToken cancellation) =>
        throw new AiHostUnavailableException("This AI host link sends no motion.");

    /// <summary>
    /// The camera's last picture, small and grey, for click to move's check that a command turned it (2026-11-15); null when there is none (the camera's
    /// analysis is not running, the AI host is not dialled or does not answer). Never throws for an AI host that is away.
    /// </summary>
    Task<Bullseye.Control.Domain.Ptz.PictureSample?> PictureAsync(string cameraId, CancellationToken cancellation) =>
        Task.FromResult<Bullseye.Control.Domain.Ptz.PictureSample?>(null);

    /// <summary>
    /// Sends one model of the library (1d Task 18b): <paramref name="first"/> carries its entry and size, <paramref name="file"/> its bytes
    /// (null for an entry without a file). The AI host keeps it only when the hash is the entry's.
    /// </summary>
    /// <exception cref="AiHostUnavailableException">The AI host is not dialled now, cannot be reached, or did not answer in time.</exception>
    Task<PutModelReply> PutModelAsync(ModelPart first, Stream? file, CancellationToken cancellation) =>
        throw new AiHostUnavailableException("This AI host link sends no models.");

    /// <summary>Takes a model the library sent out of the AI host's cache; false when it had none of that name.</summary>
    /// <exception cref="AiHostUnavailableException">As for <see cref="PutModelAsync"/>.</exception>
    Task<bool> RemoveModelAsync(string name, CancellationToken cancellation) =>
        throw new AiHostUnavailableException("This AI host link sends no models.");

    /// <summary>Runs one model once on one picture (a custom model's test).</summary>
    /// <exception cref="AiHostUnavailableException">As for <see cref="PutModelAsync"/>.</exception>
    Task<TestModelReply> TestModelAsync(TestModelRequest request, CancellationToken cancellation) =>
        throw new AiHostUnavailableException("This AI host link tests no models.");

    /// <summary>
    /// Runs one analysis replay (<c>RunReplay</c>): its batches as the AI host sends them, the last one carrying the end. Cancelling
    /// <paramref name="cancellation"/> cancels the replay on the AI host.
    /// </summary>
    /// <exception cref="AiHostUnavailableException">The AI host is not dialled now, cannot be reached, or the call broke.</exception>
    /// <exception cref="ReplayRefusedException">The AI host refused the request as malformed (gRPC <c>InvalidArgument</c>).</exception>
    IAsyncEnumerable<ReplayBatch> ReplayAsync(ReplayRequest request, CancellationToken cancellation) =>
        throw new AiHostUnavailableException("This AI host link runs no replays.");
}

/// <summary>The AI host refused an analysis replay's request as one it cannot run (gRPC <c>InvalidArgument</c>): the API's 422.</summary>
public sealed class ReplayRefusedException : Exception
{
    public ReplayRefusedException()
        : base("The AI host refused the replay.")
    {
    }

    public ReplayRefusedException(string message)
        : base(message)
    {
    }

    public ReplayRefusedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>The AI host could not be asked: it is not dialled now, did not answer, or is not the AI host. The message names no address.</summary>
public sealed class AiHostUnavailableException : Exception
{
    public AiHostUnavailableException()
        : base("The AI host is not available.")
    {
    }

    public AiHostUnavailableException(string message)
        : base(message)
    {
    }

    public AiHostUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
