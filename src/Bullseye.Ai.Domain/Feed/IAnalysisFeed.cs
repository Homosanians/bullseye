using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.Feed;

/// <summary>One camera's part of the analysis feed (D3): its formats, its units and why it ended.</summary>
public interface IAnalysisFeed
{
    string CameraId { get; }

    /// <summary>
    /// The camera's items in order, until the camera is removed or <paramref name="cancellation"/> fires. One reader at a time.
    /// A <see cref="FeedItem.Unit"/>'s bytes stay valid until the reader asks for the next item.
    /// </summary>
    IAsyncEnumerable<FeedItem> ReadAsync(CancellationToken cancellation);
}

/// <summary>What a camera's feed carries.</summary>
public abstract record FeedItem
{
    private FeedItem()
    {
    }

    /// <summary>The units from here on decode with this format. Flush the decoder and open it again.</summary>
    public sealed record Format(StreamFormat Value) : FeedItem;

    /// <summary>One encoded frame.</summary>
    public sealed record Unit(EncodedUnit Value) : FeedItem;

    /// <summary>The media core ended the camera's feed (<c>camera_gone</c>, <c>slow</c>, <c>stopping</c>, <c>refused</c>, <c>removed</c>), or the call ended (<c>disconnected</c>). More may follow if the camera is added again.</summary>
    public sealed record Ended(string Reason) : FeedItem;
}
