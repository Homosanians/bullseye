using System.Net.WebSockets;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Talk;

/// <summary>
/// The browser's talk socket (Phase 1e, talk): <c>GET devices/{id}/talk</c>, relayed to the media core's <c>/talk/{camera}</c> as the
/// video sockets are (<see cref="VideoRelay"/>: nothing is buffered here, the next message is read only once the last was handed on, and
/// the media core's close codes, 4009 for a second talker among them, reach the browser unchanged).
/// <para>
/// Access is <see cref="AccessAction.Talk"/>, decided by <see cref="TalkAudit.TryIssueTicket"/> alone, which audits a refusal once as
/// <c>talk_refused</c>; the route states the action without the access filter, which would audit it a second time. A talk that sent
/// the camera anything leaves one <c>talk_session</c> row at its end: who, which camera, how, and for how long.
/// </para>
/// </summary>
public static class TalkApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("devices/{id}/talk", TalkAsync)
            .WithName("Talk").WithTags("Video")
            .WithMetadata(new Access.ActionMetadata(AccessAction.Talk))
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. Not in the document: OpenAPI has no CONNECT.
        api.MapMethods("devices/{id}/talk", ["CONNECT"], TalkAsync)
            .WithMetadata(new Access.ActionMetadata(AccessAction.Talk))
            .ExcludeFromDescription();
    }

    internal static async Task<IResult> TalkAsync(string id, HttpContext context, CameraStore cameras, IMediaCore media, MediaTickets tickets, IAuditLog audit, TimeProvider time, IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (!VideoApi.IsDevice(id, cameras) || cameras.Find(id) is not { } camera)
        {
            return Problems.Missing("The device");
        }

        if (context.SignedInUser() is not { } user)
        {
            return Problems.NoSession();
        }

        // Access is decided before the request's shape, as on every other route: a user who may not talk is told so (403), never
        // that the request was not a socket (400). The ticket is only signed, so one issued to a plain request just expires.
        string? source = ClientAddress.Of(context)?.ToString();
        if (TalkAudit.TryIssueTicket(user, null, camera, tickets, audit, source) is not { } ticket)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", "You may not talk through this camera.");
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            return VideoApi.NotASocket();
        }

        if (cameras.AudioFacts(id)?.Talk is not { Supported: true, How: { } how })
        {
            return Problems.Missing("Talk on this camera");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        WebSocket upstream;
        try
        {
            upstream = await media.OpenTalkAsync(id, ticket, context.RequestAborted).ConfigureAwait(false);
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }
        catch (MediaStreamRefusedException refused)
        {
            ControlLog.VideoRefused(logger, "talk", id, "talk", refused.Status);
            return refused.Status == StatusCodes.Status404NotFound ? Problems.Missing("The device") : AdoptionApi.MediaDown();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }

        using var counted = new CountingSocket(upstream);
        WebSocket browser;
        try
        {
            browser = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        }
        catch
        {
            upstream.Abort();
            throw;
        }

        using (browser)
        {
            ControlLog.VideoStarted(logger, user.Name, "talk", id, "talk");
            long started = time.GetTimestamp();
            RelayOutcome outcome = default;
            try
            {
                // A talk lives no longer than the session that opened it: sign-out, a password change and expiry end it.
                using var session = new SessionWatch(context.RequestServices.GetRequiredService<AccountStore>(), SessionMiddleware.SessionToken(context), time);
                outcome = await VideoRelay.PumpAsync(browser, counted, time, context.RequestAborted, lifetime.ApplicationStopping, session.Ended).ConfigureAwait(false);
            }
            finally
            {
                // Only a talk the media core took and that sent the camera its voice is a talk session; the first message is the sample
                // rate alone. A talker the core turned away (4009: someone talks already; 4004: no talk) may have had frames relayed
                // while the core closed, and is not a session. It is not audited either: talk_refused is for access refused.
                if (counted.BinaryMessages > 0 && !TurnedAway(outcome))
                {
                    audit.Write(TalkAudit.Session(user, camera, how, time.GetElapsedTime(started), source));
                }

                ControlLog.VideoEnded(logger, "talk", id, "talk", outcome.End, outcome.Code);
            }
        }

        return Results.Empty;
    }

    /// <summary>
    /// The media core's closes of a talk it did not take: 4009, someone talks on the camera already; 4004, no talk on it. A talk it took
    /// never ends with these: one whose speaker is lost after it was taken ends with 4010, and is a session.
    /// </summary>
    internal const int CoreBusy = 4009;

    internal const int CoreNoTalk = 4004;

    private static bool TurnedAway(RelayOutcome outcome) => outcome.End == RelayEnd.Core && outcome.Code is CoreBusy or CoreNoTalk;

    /// <summary>The media core's side of the relay, counting the frames handed to it. Everything else passes through as it is.</summary>
    private sealed class CountingSocket(WebSocket inner) : WebSocket
    {
        private long _binaryMessages;

        /// <summary>How many whole binary messages (voice frames) were handed to the media core.</summary>
        public long BinaryMessages => Interlocked.Read(ref _binaryMessages);

        public override WebSocketCloseStatus? CloseStatus => inner.CloseStatus;

        public override string? CloseStatusDescription => inner.CloseStatusDescription;

        public override WebSocketState State => inner.State;

        public override string? SubProtocol => inner.SubProtocol;

        public override void Abort() => inner.Abort();

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            inner.CloseAsync(closeStatus, statusDescription, cancellationToken);

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            inner.CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            inner.ReceiveAsync(buffer, cancellationToken);

        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            inner.ReceiveAsync(buffer, cancellationToken);

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Count(messageType, endOfMessage);
            return inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
        }

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Count(messageType, endOfMessage);
            return inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
        }

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, WebSocketMessageFlags messageFlags, CancellationToken cancellationToken)
        {
            Count(messageType, (messageFlags & WebSocketMessageFlags.EndOfMessage) != 0);
            return inner.SendAsync(buffer, messageType, messageFlags, cancellationToken);
        }

        public override void Dispose() => inner.Dispose();

        private void Count(WebSocketMessageType type, bool endOfMessage)
        {
            if (type == WebSocketMessageType.Binary && endOfMessage)
            {
                Interlocked.Increment(ref _binaryMessages);
            }
        }
    }
}
