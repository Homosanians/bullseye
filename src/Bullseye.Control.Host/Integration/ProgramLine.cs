using System.Net.WebSockets;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;

namespace Bullseye.Control.Host.Integration;

/// <summary>A program's socket while the server sends over it: each message has its time to be taken, and whatever ends it, the program is told why.</summary>
internal sealed class ProgramLine
{
    /// <summary>How long a program may take over one message before it is let go as too slow.</summary>
    public static readonly TimeSpan SendWithin = TimeSpan.FromSeconds(10);

    private readonly WebSocket _socket;
    private readonly TimeProvider _time;
    private readonly CancellationToken _cut;
    private Task? _sending;
    private bool _tooSlow;

    /// <param name="cut">Cancelled when a send may be broken off: that aborts the socket, and the close must still go out.</param>
    private ProgramLine(WebSocket socket, TimeProvider time, CancellationToken done, CancellationToken cut) => (_socket, _time, Done, _cut) = (socket, time, done, cut);

    /// <summary>Cancelled when nothing is to be sent any more.</summary>
    public CancellationToken Done { get; }

    /// <summary>Sends over the socket until something ends it, then closes it and answers what the program was told.</summary>
    /// <param name="send">Sends all there is to send, and goes on until <see cref="Done"/>.</param>
    /// <param name="why">What the program is told when <paramref name="ended"/> is cancelled; null while it is not.</param>
    /// <param name="failed">Told of an error of ours: the program is closed with 1011 then.</param>
    /// <param name="ended">Cancelled when the program is to be let go.</param>
    /// <param name="aborted">Cancelled when the line is gone.</param>
    /// <param name="stopping">Cancelled when the server stops.</param>
    public static async Task<(int Code, string Reason)> ServeAsync(
        WebSocket socket, Func<ProgramLine, Task> send, Func<(int Code, string Reason)?> why, Action<Exception> failed, TimeProvider time, CancellationToken ended, CancellationToken aborted, CancellationToken stopping)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(aborted, stopping, ended);

        // The program's side is read on a token of its own: cancelling a read aborts the socket, and the close must still go out. So the
        // server's stop does not cancel it either: the program is told, and the reading ends with its answer or a moment later.
        using var stopListening = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        Task listening = ListenAsync();
        var line = new ProgramLine(socket, time, done.Token, stopListening.Token);
        bool isOurs = false;
        try
        {
            await send(line).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException || line._tooSlow)
        {
            // Ended: the key, the host, the program, or a message it did not take in time.
        }
#pragma warning disable CA1031 // Whatever failed, the program is told that it is over and comes again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            // A line that is gone fails a send in other ways too, and that is no failure of ours.
            isOurs = !done.IsCancellationRequested;
            if (isOurs)
            {
                failed(error);
            }
        }

        return await EventsApi.CloseAsync(
            socket,
            line._sending,
            listening,
            stopListening,
            time,
            () => line._tooSlow ? (EventsApi.TooSlowCode, "too slow")
                : why() is { } told ? told
                : stopping.IsCancellationRequested ? (VideoRelay.GoingAway, "going away")
                : isOurs ? ((int)WebSocketCloseStatus.InternalServerError, "internal error")
                : ((int)WebSocketCloseStatus.NormalClosure, string.Empty),
            aborted).ConfigureAwait(false);

        // However the reading ends, a line found dead included, there is nobody to send to any more.
        async Task ListenAsync()
        {
            await EventsApi.ListenAsync(socket, done, stopListening.Token).ConfigureAwait(false);
            await done.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Sends one message, and comes back when the program has taken it.</summary>
    /// <exception cref="TimeoutException">It did not within <see cref="SendWithin"/>.</exception>
    public async Task SendAsync(byte[] message)
    {
        // Neither the end nor the limit cancels the send: that would abort the socket, and the close must still go out.
        _sending = _socket.SendAsync(message, WebSocketMessageType.Text, true, _cut);
        try
        {
            await _sending.WaitAsync(SendWithin, _time, Done).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _tooSlow = true;
            throw;
        }
    }
}
