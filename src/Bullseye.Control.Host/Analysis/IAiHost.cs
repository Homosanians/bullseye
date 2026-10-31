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
    /// The AI host's results for as long as <paramref name="cancellation"/> lets it: it dials only while a camera uses the detector, and
    /// reconnects with backoff when the link is lost. Ends with <see cref="OperationCanceledException"/> only.
    /// </summary>
    IAsyncEnumerable<AnalysisResult> WatchAsync(CancellationToken cancellation);

    /// <summary>A camera's own event that wakes its detector until <paramref name="until"/> (Q5). Nothing is sent while the AI host is not dialled.</summary>
    Task TriggerAsync(string cameraId, DateTimeOffset until, string source, string kind, CancellationToken cancellation);

    /// <summary>Whether a PTZ camera is at its home preset and whether it moves (D26; the callers are Task 12c's).</summary>
    Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, CancellationToken cancellation);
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
