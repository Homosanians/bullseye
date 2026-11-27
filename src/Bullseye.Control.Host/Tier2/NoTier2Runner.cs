using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;

namespace Bullseye.Control.Host.Tier2;

/// <summary>Where the AI host in use runs no tier-2 jobs (a test's double of the detector): every job waits, nothing is counted against it.</summary>
public sealed class NoTier2Runner : ITier2Runner
{
    public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation) =>
        Task.FromException<Tier2Reply>(new AiHostUnavailableException("This AI host runs no tier-2 jobs."));

    /// <summary>No worker, no text model: a sentence is refused <c>unavailable</c> (1g D11), and a filter that needs it fails as without a vector.</summary>
    public Task<TextEmbedReply> EmbedTextAsync(TextEmbedRequest request, CancellationToken cancellation) =>
        Task.FromResult(new TextEmbedReply { Refused = "unavailable" });

    /// <summary>No worker, no faces models: an uploaded photo is refused <c>unavailable</c> (1h Q6).</summary>
    public Task<FacePhotoReply> ReadFacePhotoAsync(FacePhotoRequest request, CancellationToken cancellation) =>
        Task.FromResult(new FacePhotoReply { Refused = "unavailable" });
}
