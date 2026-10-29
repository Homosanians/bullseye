using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Delivery;

/// <summary>
/// Serves one live listener over a WebSocket (the media route <c>/live/{camera}/{stream}/audio</c>): first the text
/// <c>{"type":"audio-init","codec":…}</c> with the MSE codec string, then the init segment of one audio track (track 1),
/// then fragments of about 100 ms. Its timeline starts at <see cref="AudioSubscription.From"/>, which is where the
/// listener's video timeline starts, so the two SourceBuffers line up.
/// <para>
/// Gaps (D9): a step of more than two frames, or more than 100 ms, from where the audio before ended to the next frame,
/// the start included, is filled with the pipe's silence when it is 30 s at most. A longer one is not: the listener is
/// sent <c>{"type":"audio-gap"}</c> and the audio starts again at the next frame. The text <c>alive</c> and the close
/// codes are <see cref="LiveSession"/>'s.
/// </para>
/// <para>
/// A session runs on the thread pool, apart from the stream's receive thread and every other listener; whatever goes
/// wrong in it ends this session and nothing else.
/// </para>
/// </summary>
public static class AudioSession
{
    /// <summary>
    /// The listener asked for a codec this session cannot give: a transcode (until Task 8), or the camera's own codec
    /// when no browser plays it (G.726). Sent by whoever found that, after the upgrade.
    /// </summary>
    public const int CloseCannotPass = 4005;

    /// <summary>How much audio a fragment holds before it is sent.</summary>
    public static readonly TimeSpan FragmentLength = TimeSpan.FromMilliseconds(100);

    /// <summary>The longest gap filled with silence live (D9); past it the listener is sent <see cref="Gap"/>.</summary>
    public static readonly TimeSpan MaxFill = TimeSpan.FromSeconds(30);

    /// <summary>A step of more than this, or of more than two frames, is a gap (D9).</summary>
    public static readonly TimeSpan GapAfter = TimeSpan.FromMilliseconds(100);

    /// <summary><c>{"type":"audio-gap"}</c>: the audio stopped for longer than is filled; it starts again at the next frame.</summary>
    public static LiveMessage Gap { get; } = new(true, "{\"type\":\"audio-gap\"}"u8.ToArray());

    private static readonly long FragmentTicks = (long)(FragmentLength.TotalSeconds * MediaTime.ClockRate);
    private static readonly long MaxFillTicks = (long)(MaxFill.TotalSeconds * MediaTime.ClockRate);
    private static readonly long GapTicks = (long)(GapAfter.TotalSeconds * MediaTime.ClockRate);

    /// <summary>
    /// Runs until the session is over and the socket closed or given up on. Does not throw for anything the listener,
    /// the stream or the socket does. The subscription is disposed when this returns; the socket stays the caller's.
    /// </summary>
    /// <param name="socket">The listener's connection, open. Nothing else sends on it or reads from it.</param>
    /// <param name="subscription">The listener's place in the stream's audio, from <see cref="AudioHub.Subscribe"/>.</param>
    /// <param name="pipe">What the audio goes through: <see cref="PassThroughAudioPipe"/> for <c>codec=pass</c>.</param>
    /// <param name="time">Times the flush of a part-filled fragment and the <c>alive</c> message.</param>
    /// <param name="cancellationToken">The host stops: the listener is closed with 1001.</param>
    /// <param name="sendTimeout">How long one message may take to send; <see cref="LiveSession.DefaultSendTimeout"/> when null.</param>
    public static async Task<LiveSessionOutcome> RunAsync(WebSocket socket, AudioSubscription subscription, IAudioPipe pipe, TimeProvider time, CancellationToken cancellationToken, TimeSpan? sendTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(pipe);
        ArgumentNullException.ThrowIfNull(time);
        TimeSpan sendLimit = sendTimeout ?? LiveSession.DefaultSendTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sendLimit, TimeSpan.Zero, nameof(sendTimeout));

        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watching = new CancellationTokenSource();
        Task listenerLeft = LiveSession.WatchForCloseAsync(socket, leaving, watching.Token);
        var code = WebSocketCloseStatus.EndpointUnavailable;
        Exception? fault = null;
        bool listenerGone = false;
        try
        {
            code = await new Pump(socket, subscription, pipe, time, sendLimit, leaving.Token).RunAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            // A frame the writer could not take: a new connection starts clean.
            code = (WebSocketCloseStatus)LiveSession.CloseRestarted;
            fault = error;
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
            listenerGone = !cancellationToken.IsCancellationRequested;
        }
#pragma warning disable CA1031 // One listener's bug ends that listener's session and nothing else.
        catch (Exception error)
#pragma warning restore CA1031
        {
            code = WebSocketCloseStatus.InternalServerError;
            fault = error;
        }
        finally
        {
            subscription.Dispose();
        }

        try
        {
            await LiveSession.CloseAsync(socket, code, listenerLeft).ConfigureAwait(false);
        }
        finally
        {
            await watching.CancelAsync().ConfigureAwait(false);
            await listenerLeft.ConfigureAwait(false);
        }

        return new LiveSessionOutcome((int)code, listenerGone, fault);
    }

    /// <summary>The <c>audio-init</c> text, written as JSON so that no codec string can break out of it.</summary>
    internal static LiveMessage Init(string codec)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", "audio-init");
            json.WriteString("codec", codec);
            json.WriteEndObject();
        }

        return new LiveMessage(true, buffer.ToArray());
    }

    /// <summary>One session's sending: what is waiting to go out, where the audio sent so far ends, and the writer.</summary>
    private sealed class Pump(WebSocket socket, AudioSubscription subscription, IAudioPipe pipe, TimeProvider time, TimeSpan sendLimit, CancellationToken leaving)
    {
        private readonly List<AudioUnit> _waiting = [];
        private AudioFragmentWriter _writer = null!;
        private long _waitingTicks;
        private long _since = long.MinValue;
        private MediaTime _end = subscription.From;

        public async Task<WebSocketCloseStatus> RunAsync()
        {
            var configuration = new AudioTrackConfiguration(pipe.Output);
            uint sequence = 0;
            _writer = new AudioFragmentWriter(configuration, trackId: 1, () => ++sequence, subscription.From);
            await SendAsync([Init(configuration.CodecString), new LiveMessage(false, MuxedInitSegment.AudioOnly(configuration))]).ConfigureAwait(false);

            foreach (AudioUnit unit in subscription.Backlog)
            {
                if (subscription.End != LiveEnd.None)
                {
                    break;
                }

                await AcceptAsync(unit).ConfigureAwait(false);
            }

            subscription.ReleaseBacklog();
            await FlushAsync().ConfigureAwait(false);

            ChannelReader<AudioUnit> frames = subscription.Frames;
            long lastSent = time.GetTimestamp();
            while (subscription.End == LiveEnd.None)
            {
                // A part-filled fragment goes out 100 ms after its first frame came; with nothing waiting, the
                // listener is told the connection is alive once a second.
                TimeSpan wait = _waiting.Count > 0
                    ? FragmentLength - time.GetElapsedTime(_since)
                    : LiveSession.DefaultAliveInterval - time.GetElapsedTime(lastSent);
                bool ready = true;
                if (wait > TimeSpan.Zero)
                {
                    using var timer = new CancellationTokenSource(wait, time);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(leaving, timer.Token);
                    try
                    {
                        ready = await frames.WaitToReadAsync(linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!leaving.IsCancellationRequested)
                    {
                        if (_waiting.Count > 0)
                        {
                            await FlushAsync().ConfigureAwait(false);
                        }
                        else
                        {
                            await SendAsync([LiveFragmenter.Alive]).ConfigureAwait(false);
                        }

                        lastSent = time.GetTimestamp();
                        continue;
                    }
                }
                else if (_waiting.Count > 0)
                {
                    await FlushAsync().ConfigureAwait(false);
                    lastSent = time.GetTimestamp();
                    continue;
                }
                else
                {
                    await SendAsync([LiveFragmenter.Alive]).ConfigureAwait(false);
                    lastSent = time.GetTimestamp();
                    continue;
                }

                if (!ready)
                {
                    break;
                }

                while (subscription.End == LiveEnd.None && frames.TryRead(out AudioUnit? unit))
                {
                    subscription.Taken(unit);
                    if (await AcceptAsync(unit).ConfigureAwait(false))
                    {
                        lastSent = time.GetTimestamp();
                    }
                }
            }

            return subscription.End switch
            {
                LiveEnd.TooSlow => (WebSocketCloseStatus)LiveSession.CloseTooSlow,
                LiveEnd.Restarted => (WebSocketCloseStatus)LiveSession.CloseRestarted,
                _ => WebSocketCloseStatus.EndpointUnavailable,
            };
        }

        /// <summary>Takes one camera frame, the silence before it first when it follows a gap. True when something was sent.</summary>
        private async Task<bool> AcceptAsync(AudioUnit unit)
        {
            if (unit.Time < subscription.From || unit.Samples <= 0)
            {
                return false;
            }

            bool sent = false;
            long frameTicks = (long)unit.Samples * MediaTime.ClockRate / subscription.Format.SampleRate;
            long step = unit.Time.Ticks - _end.Ticks;
            if (step > Math.Min(2 * frameTicks, GapTicks))
            {
                if (step <= MaxFillTicks)
                {
                    Add(pipe.Silence(_end, unit.Time));
                }
                else
                {
                    await FlushAsync().ConfigureAwait(false);
                    await SendAsync([Gap]).ConfigureAwait(false);
                    sent = true;
                }
            }

            Add(pipe.Push(unit));
            MediaTime end = new(unit.Time.Ticks + frameTicks);
            if (end > _end)
            {
                _end = end;
            }

            if (_waitingTicks >= FragmentTicks)
            {
                sent |= await FlushAsync().ConfigureAwait(false);
            }

            return sent;
        }

        private void Add(IReadOnlyList<AudioUnit> units)
        {
            foreach (AudioUnit unit in units)
            {
                if (unit.Samples <= 0 || unit.Data.IsEmpty || unit.Time < subscription.From)
                {
                    continue;
                }

                if (_waiting.Count == 0)
                {
                    _since = time.GetTimestamp();
                }

                _waiting.Add(unit);
                _waitingTicks += (long)unit.Samples * MediaTime.ClockRate / pipe.Output.SampleRate;
            }
        }

        private async Task<bool> FlushAsync()
        {
            if (_waiting.Count == 0)
            {
                return false;
            }

            ReadOnlyMemory<byte> fragment = _writer.WriteFragment(_waiting);
            _waiting.Clear();
            _waitingTicks = 0;
            await SendAsync([new LiveMessage(false, fragment)]).ConfigureAwait(false);
            return true;
        }

        private Task SendAsync(IReadOnlyList<LiveMessage> messages) => LiveSession.SendAsync(socket, messages, sendLimit, leaving);
    }
}
