using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Runs one tier-2 job on the AI host (<c>RunTier2</c>, 1f D5): the queue's dispatcher calls it, one job in flight per module. Kept apart
/// from <see cref="IAiHost"/> so the detector's callers and their test doubles do not grow a member they never use.
/// </summary>
public interface ITier2Runner
{
    /// <summary>The AI host's answer to the job.</summary>
    /// <exception cref="AiHostUnavailableException">The job never started: the AI host is not wanted, not reachable, or refused the call at the door.</exception>
    /// <exception cref="Tier2MayHaveRunException">The job went out and no answer came: it may have run, so its time and the attempt count.</exception>
    Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation);

    /// <summary>
    /// A search sentence as a vector of the asked text model (<c>EmbedText</c>, 1g D11), on the worker. Not a tier-2 job: it is not
    /// queued and not counted against the hourly cap. One that runs no text model answers refused <c>unavailable</c>.
    /// </summary>
    /// <exception cref="AiHostUnavailableException">The AI host is not wanted or not reachable.</exception>
    Task<TextEmbedReply> EmbedTextAsync(TextEmbedRequest request, CancellationToken cancellation) =>
        Task.FromResult(new TextEmbedReply { Refused = "unavailable" });

    /// <summary>
    /// The faces in one uploaded picture (<c>ReadFacePhoto</c>, 1h Q6), on the worker: how many the detector found and, with exactly one,
    /// its crop, value and vector. Not a tier-2 job: it is not queued and not counted against the hourly cap. One that runs no faces
    /// module answers refused <c>unavailable</c>.
    /// </summary>
    /// <exception cref="AiHostUnavailableException">The AI host is not wanted or not reachable.</exception>
    Task<FacePhotoReply> ReadFacePhotoAsync(FacePhotoRequest request, CancellationToken cancellation) =>
        Task.FromResult(new FacePhotoReply { Refused = "unavailable" });
}

/// <summary>A tier-2 call that went out and brought no answer (timed out, or broke after it started): the AI host may have done the work.</summary>
public sealed class Tier2MayHaveRunException : Exception
{
    public Tier2MayHaveRunException()
        : base("The AI host did not answer the tier-2 job.")
    {
    }

    public Tier2MayHaveRunException(string message)
        : base(message)
    {
    }

    public Tier2MayHaveRunException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public Tier2MayHaveRunException(TimeSpan waited, Exception inner)
        : base("The AI host did not answer the tier-2 job.", inner) => Waited = waited;

    /// <summary>How long the call was waited on: charged to the budget as the job's wall time.</summary>
    public TimeSpan Waited { get; }
}
