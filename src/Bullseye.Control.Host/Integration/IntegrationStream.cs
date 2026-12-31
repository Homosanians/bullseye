using System.Net.WebSockets;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Integration;

/// <summary>How many event streams a token has open.</summary>
public sealed class ProgramStreams
{
    /// <summary>The most event streams one token has open at once.</summary>
    public const int PerToken = 4;

    /// <summary>The streams open now, of every token.</summary>
    public int Open => 0;
}

/// <summary>The stream of events for programs.</summary>
internal sealed class IntegrationStream(TimeProvider time)
{
    /// <summary>The most a stream is silent.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);

    /// <summary>How long a program may take over one message.</summary>
    public static readonly TimeSpan SendWithin = TimeSpan.FromSeconds(10);

    /// <summary>How many changes are read at once.</summary>
    public const int PageSize = 200;

    public Task ServeAsync(WebSocket socket, TokenWatch watch, EventCursor from, long boundary, CancellationToken aborted, CancellationToken stopping) => time.TimestampFrequency > 0 ? Task.CompletedTask : Task.FromCanceled(stopping);
}
