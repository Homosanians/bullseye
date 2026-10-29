using System.Globalization;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;

namespace Bullseye.Control.Host.Audio;

/// <summary>
/// The browser's live audio socket (Phase 1e, Task 5): <c>GET devices/{id}/live/{stream}/audio?codec=&amp;from=</c>,
/// relayed to the media core's <c>/live/{camera}/{stream}/audio</c> as the video sockets are (<see cref="VideoApi"/>).
/// Hearing a camera live needs <c>ViewLive</c> on it, which the route's access decision checks (D12); the ticket is a live
/// one for the stream with its <c>/audio</c> part. Listening is not audited: watching already is.
/// </summary>
internal static class AudioRelay
{
    private static readonly string[] Codecs = ["pass", "opus", "flac", "aac"];

    internal static async Task<IResult> LiveAsync(string id, string stream, string? codec, string? from, HttpContext context, CameraStore cameras, IMediaCore media, MediaTickets tickets, VideoMeasurements measurements, TimeProvider time, IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (!VideoApi.IsDevice(id, cameras) || stream is not ("main" or "sub"))
        {
            return Problems.Missing("The stream");
        }

        if (codec is null || !Codecs.Contains(codec, StringComparer.Ordinal))
        {
            return Problems.Invalid(new FieldError("codec", "Must be pass, opus, flac or aac."));
        }

        // The upstream query is built again from what was read here, never passed on as it came.
        if (!decimal.TryParse(from, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal fromMs) || fromMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return Problems.Invalid(new FieldError("from", "Must be a time in Unix milliseconds."));
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            return VideoApi.NotASocket();
        }

        var relay = new VideoApi.SocketRelay("audio", id, id, stream, MediaTicket.UseLive, (ticket, cancellation) => media.OpenLiveAudioAsync(id, stream, codec, Math.Round(fromMs, 3), ticket, cancellation))
        {
            TicketStream = MediaTicket.AudioOf(stream),
        };
        return await VideoApi.RelayAsync(context, relay, tickets, measurements, time, loggers, lifetime.ApplicationStopping).ConfigureAwait(false);
    }
}
