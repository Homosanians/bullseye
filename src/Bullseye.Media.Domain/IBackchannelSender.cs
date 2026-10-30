namespace Bullseye.Media.Domain;

/// <summary>
/// The way to one camera's speaker (Phase 1e, talk): its ONVIF backchannel or its maker's HTTP audio API. Opened at the first frame of
/// a talk and disposed when it is over; disposing ends the camera's session and never throws for what the camera or the network does.
/// </summary>
public interface IBackchannelSender : IAsyncDisposable
{
    /// <summary>Encoded audio in the camera's codec and rate, 20 ms at a time.</summary>
    /// <exception cref="IOException">The camera's session is gone: nothing more can be sent on this sender.</exception>
    ValueTask SendAsync(ReadOnlyMemory<byte> encoded, CancellationToken cancellationToken);
}
