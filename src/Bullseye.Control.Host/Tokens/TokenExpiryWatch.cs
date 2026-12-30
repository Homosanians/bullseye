using System.Globalization;
using System.Threading.Channels;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Tokens;

/// <summary>
/// Warns before an access token expires: one open <see cref="SystemEventKinds.AccessTokenExpiring"/> event per token from
/// <see cref="Ahead"/> before its end, closed once the token has more time, is revoked, is replaced or has expired. A replaced token is not
/// warned of, as whoever replaced it chose when it stops, until it is given another end.
/// <para>
/// Each pass compares the tokens with the events that are open, so what happened while Bullseye was off is caught up with, and a restart
/// opens no second warning. A pass runs every <see cref="Interval"/>, and at once when a token was revoked, replaced or given another end.
/// </para>
/// </summary>
public sealed class TokenExpiryWatch(AccessTokens tokens, OpenEvents events, Func<TimeZoneInfo> zone, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>How long before a token's end its warning opens.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(14);

    /// <summary>The longest a warning is late.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);
    private readonly Lock _gate = new();

    /// <summary>One look asked for, however often: a look reads everything anew.</summary>
    private readonly Channel<bool> _asked = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>One look at the tokens. Passes run one at a time; the loop calls this, and a test may too.</summary>
    public void Pass()
    {
        lock (_gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            Dictionary<string, AccessToken> kept = tokens.List().ToDictionary(token => token.Id, StringComparer.Ordinal);
            TimeZoneInfo clock = zone();
            foreach (AccessToken token in kept.Values.Where(token => IsEnding(token, now)))
            {
                events.Ensure(EventSources.System, SystemEventKinds.AccessTokenExpiring, null, token.Id, EventSeverity.Info, Words(token, clock));
            }

            foreach ((string id, _) in events.OpenOf(EventSources.System, SystemEventKinds.AccessTokenExpiring))
            {
                AccessToken? token = kept.GetValueOrDefault(id);
                if (token is null || !IsEnding(token, now))
                {
                    // One that expired while Bullseye was off ended then, not now.
                    events.Close(EventSources.System, SystemEventKinds.AccessTokenExpiring, null, id, token is { ReplacedBy: null } && token.HasExpired(now) ? token.Expires : null);
                }
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Only a mark is left where a token changes: that is a request on its way to an answer.
        tokens.Ended += Ask;
        tokens.EndMoved += Ask;
        try
        {
            Ask();
            using ITimer tick = time.CreateTimer(_ => Ask(), null, Interval, Interval);
            await foreach (bool _ in _asked.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    Pass();
                }
#pragma warning disable CA1031 // A pass that fails must not end the loop: the next one looks again.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    ControlLog.TokenExpiryWatchFailed(_logger, error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            tokens.Ended -= Ask;
            tokens.EndMoved -= Ask;
        }
    }

    private void Ask() => _asked.Writer.TryWrite(true);

    private static bool IsEnding(AccessToken token, DateTimeOffset now) =>
        token is { Expires: { } end, ReplacedBy: null } && !token.HasExpired(now) && end <= now + Ahead;

    /// <summary>The day, and never "in 14 days": the words are written once and read on any day after.</summary>
    private static string Words(AccessToken token, TimeZoneInfo clock) =>
        string.Create(CultureInfo.InvariantCulture, $"The access token {token.Name} stops working on {TimeZoneInfo.ConvertTime(token.Expires!.Value, clock):d MMMM yyyy}.");
}
