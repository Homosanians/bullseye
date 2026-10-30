using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// What a camera's description said of an ONVIF audio backchannel. <paramref name="Answered"/> false: the camera was not
/// reached, refused the login or answered with an error, and nothing is known (<paramref name="Ended"/> says why).
/// <paramref name="Track"/> is the backchannel, or null when the camera answered without one.
/// </summary>
public sealed record BackchannelFinding(bool Answered, AudioTrackDescription? Track, RtspEndReason Ended);

/// <summary>
/// Asks one stream address for its ONVIF audio backchannel (Phase 1e, talk): a session of its own (<see cref="RtspStreamSession"/>,
/// with its login, its dial rule and its handshake timeout) that sends DESCRIBE with <see cref="BackchannelRequire"/>, reads the
/// description and closes. It never sends SETUP or PLAY, so the camera plays nothing, and it shares nothing with a recording session.
/// </summary>
public static class RtspDescribeProbe
{
    /// <summary>The <c>Require</c> header that asks an ONVIF camera to add its backchannel to the description.</summary>
    public const string BackchannelRequire = "www.onvif.org/ver20/backchannel";

    /// <summary>
    /// Asks <paramref name="options"/>' address for its backchannel. Only the address, the login, <see cref="RtspStreamOptions.HandshakeTimeout"/>
    /// and <see cref="RtspStreamOptions.MayConnectTo"/> are read. Never throws for what the camera or the network does.
    /// </summary>
    public static Task<BackchannelFinding> ProbeBackchannelAsync(RtspStreamOptions options, TimeProvider time, ILogger logger, CancellationToken cancellation) =>
        ProbeBackchannelAsync(options, time, logger, connect: null, cancellation);

    /// <summary>As above, through <paramref name="connect"/> instead of a TCP connection when it is given (tests).</summary>
    internal static async Task<BackchannelFinding> ProbeBackchannelAsync(
        RtspStreamOptions options,
        TimeProvider time,
        ILogger logger,
        Func<ChallengeSniffer, global::Rtsp.IRtspTransport>? connect,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        using var session = new RtspStreamSession(options, new RtspStreamTimelines(new UnifiedClock(time)), new RtspStreamCallbacks(), time, logger)
        {
            DescribeRequire = BackchannelRequire,
            ConnectOverride = connect,
        };
        RtspSessionEnd end = await session.RunAsync(cancellation).ConfigureAwait(false);
        if (end.Reason != RtspEndReason.Described || session.Description is not { } description)
        {
            return new BackchannelFinding(false, null, end.Reason);
        }

        try
        {
            return new BackchannelFinding(true, StreamDescription.Backchannel(description, options.Address), end.Reason);
        }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException)
        {
            // A description that cannot be read is the camera's; it offers nothing this box can use.
            return new BackchannelFinding(false, null, RtspEndReason.Unusable);
        }
    }
}
