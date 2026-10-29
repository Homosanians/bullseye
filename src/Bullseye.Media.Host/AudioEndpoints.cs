using System.Globalization;
using System.Net.WebSockets;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Security;

namespace Bullseye.Media.Host;

/// <summary>
/// Live audio beside the picture (Phase 1e, Task 5): <c>GET /live/{camera}/{stream}/audio?codec=&amp;from=</c> over a
/// WebSocket, ticket use <c>live</c> with the route's <c>/audio</c> part in its stream (D12,
/// <see cref="MediaTicket.AudioOf"/>). What is sent is <see cref="AudioSession"/>'s.
/// <list type="bullet">
/// <item>Before the upgrade: 404 for a route that names no stream, 401 for a ticket that is not for exactly this, 400 for
/// a plain request, a codec that is none of <c>pass</c>, <c>opus</c>, <c>flac</c> and <c>aac</c>, or a <c>from</c> that
/// is not a time in Unix milliseconds.</item>
/// <item>After it: 4004 when the stream does not run, has no audio now, or has no room; 4005
/// (<see cref="AudioSession.CloseCannotPass"/>) for a transcode, which comes with Task 8, and for <c>pass</c> of a codec
/// no browser plays (G.726).</item>
/// </list>
/// </summary>
public static class AudioEndpoints
{
    /// <summary>The codecs a listener may ask for: the camera's own, or a transcode target.</summary>
    private static readonly string[] Codecs = ["pass", "opus", "flac", "aac"];

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/live/{camera}/{stream}" + MediaTicket.AudioRoute, LiveAsync);
    }

    private static async Task LiveAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        if (!SegmentPath.IsValidCameraId(camera) || !MediaEndpoints.TryRole(stream, out StreamRole role))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such stream.").ConfigureAwait(false);
            return;
        }

        IServiceProvider services = context.RequestServices;
        if (!MediaEndpoints.Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, MediaTicket.AudioOf(stream), MediaTicket.UseLive))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, "Live audio is served over a WebSocket.").ConfigureAwait(false);
            return;
        }

        string codec = context.Request.Query["codec"].ToString();
        if (!Codecs.Contains(codec, StringComparer.Ordinal) || !TryFrom(context.Request.Query["from"].ToString(), out DateTimeOffset from))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, "Live audio needs a codec (pass, opus, flac or aac) and a from time in Unix milliseconds.").ConfigureAwait(false);
            return;
        }

        StreamPipeline? pipeline = services.GetRequiredService<MediaCore>().Streams.FirstOrDefault(candidate => candidate.CameraId == camera && candidate.Role == role);
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        VideoMetrics? metrics = services.GetService<VideoMetrics>();
        TimeProvider time = services.GetService<TimeProvider>() ?? TimeProvider.System;

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        AudioFormat? format = pipeline?.AudioHub.Format;
        string? refusal = pipeline is null ? "no such stream runs" : format is null ? "the stream has no audio now" : null;
        int code = LiveSession.CloseNoStream;
        if (format is not null && (codec != "pass" || !PassThroughAudioPipe.CanPass(format)))
        {
            // Until Task 8 nothing is transcoded, and a codec no browser plays is not sent as it is.
            refusal = codec != "pass" ? "no transcode is served yet" : "no browser plays the stream's codec as it is";
            code = AudioSession.CloseCannotPass;
        }

        AudioSubscription? subscription = refusal is null ? pipeline!.AudioHub.Subscribe(from) : null;
        if (subscription is null)
        {
            refusal ??= "no audio to start from, or every place is taken";
            HostLog.AudioNotStarted(logger, camera, stream, refusal);
            metrics?.Ended("audio", code);
            await MediaEndpoints.TurnAwayAsync(socket, code).ConfigureAwait(false);
            return;
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None);
        using (subscription)
        {
            LiveSessionOutcome outcome = await AudioSession.RunAsync(socket, subscription, new PassThroughAudioPipe(subscription.Format), time, stopping.Token, MediaEndpoints.SendTimeout).ConfigureAwait(false);
            metrics?.Ended("audio", outcome.CloseCode);
            if (outcome.Fault is { } fault)
            {
                HostLog.AudioFailed(logger, fault, camera, stream, outcome.CloseCode);
            }
            else
            {
                HostLog.AudioEnded(logger, camera, stream, outcome.CloseCode, outcome.ViewerGone);
            }
        }
    }

    /// <summary>Unix milliseconds, to a thousandth at most as the video's <c>startMs</c> says them; none before 1970.</summary>
    internal static bool TryFrom(string text, out DateTimeOffset from)
    {
        from = default;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal ms)
            || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return false;
        }

        from = DateTimeOffset.UnixEpoch.AddTicks((long)Math.Round(ms * TimeSpan.TicksPerMillisecond));
        return true;
    }
}
