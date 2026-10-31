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
/// Gaps (D9): audio more than two frames, or more than 100 ms, behind is filled with the pipe's silence, up to 30 s.
/// The fill is driven by time, not by the next frame: a hole in the audio SourceBuffer stalls the picture (V2), so while
/// the camera sends no audio the session fills up to <see cref="FillLag"/> before now (now: the newest frame's time moved on by the session's clock) in
/// the fragments' cadence. Frames that come back inside time already filled are dropped, so nothing overlaps; a step
/// the clock did not fill (the backlog, the start) is filled when the next frame shows it. Past 30 s the listener is sent
/// <c>{"type":"audio-gap"}</c> once, nothing more is filled, and the audio starts again at the next frame. The text
/// <c>alive</c> and the close codes are <see cref="LiveSession"/>'s.
/// </para>
/// <para>
/// A session runs on the thread pool, apart from the stream's receive thread and every other listener; whatever goes
/// wrong in it ends this session and nothing else.
/// </para>
/// </summary>
public static class AudioSession
{
    /// <summary>
    /// The listener asked for a codec this session cannot give: a transcode that is not made, or the camera's own codec
    /// when no browser plays it (G.726). Sent by whoever found that, after the upgrade.
    /// </summary>
    public const int CloseCannotPass = 4005;

    /// <summary>How much audio a fragment holds before it is sent.</summary>
    public static readonly TimeSpan FragmentLength = TimeSpan.FromMilliseconds(100);

    /// <summary>The longest gap filled with silence live (D9); past it the listener is sent <see cref="Gap"/>.</summary>
    public static readonly TimeSpan MaxFill = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How far behind now the clock fills while the camera sends no audio: frames late by network jitter, or packed several
    /// to a packet (bursts of 100 to 200 ms), arrive before it and are passed whole. The picture stalls only when its
    /// playhead reaches the hole, which the player's live latency keeps further back than this.
    /// </summary>
    public static readonly TimeSpan FillLag = TimeSpan.FromMilliseconds(250);

    /// <summary>A step of more than this, or of more than two frames, is a gap (D9).</summary>
    public static readonly TimeSpan GapAfter = TimeSpan.FromMilliseconds(100);

    /// <summary><c>{"type":"audio-gap"}</c>: the audio stopped for longer than is filled; it starts again at the next frame.</summary>
    public static LiveMessage Gap { get; } = new(true, "{\"type\":\"audio-gap\"}"u8.ToArray());

    private static readonly long FragmentTicks = (long)(FragmentLength.TotalSeconds * MediaTime.ClockRate);
    private static readonly long MaxFillTicks = (long)(MaxFill.TotalSeconds * MediaTime.ClockRate);
    private static readonly long GapTicks = (long)(GapAfter.TotalSeconds * MediaTime.ClockRate);
    private static readonly long FillLagTicks = (long)(FillLag.TotalSeconds * MediaTime.ClockRate);

    /// <summary>
    /// Runs until the session is over and the socket closed or given up on. Does not throw for anything the listener,
    /// the stream or the socket does. The subscription is disposed when this returns; the socket stays the caller's.
    /// </summary>
    /// <param name="socket">The listener's connection, open. Nothing else sends on it or reads from it.</param>
    /// <param name="subscription">The listener's place in the stream's audio, from <see cref="AudioHub.Subscribe"/>.</param>
    /// <param name="pipe">What the audio goes through: <see cref="PassThroughAudioPipe"/> for <c>codec=pass</c>.</param>
    /// <param name="time">Times the flush of a part-filled fragment, the fill while the camera sends no audio, and the <c>alive</c> message.</param>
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

    /// <summary>
    /// One session's sending: what is waiting to go out, where the audio sent so far ends, the writer, and where the
    /// camera's audio stands now (the anchor: the time of the newest real frame, and when it came).
    /// </summary>
    private sealed class Pump(WebSocket socket, AudioSubscription subscription, IAudioPipe pipe, TimeProvider time, TimeSpan sendLimit, CancellationToken leaving)
    {
        /// <summary>What is taken for a frame's length before the first real frame says it.</summary>
        private static readonly long DefaultFrameTicks = GapTicks;

        private readonly List<AudioUnit> _waiting = [];
        private AudioFragmentWriter _writer = null!;
        private long _waitingTicks;
        private long _since;
        private long _lastSent;
        private MediaTime _end = subscription.From;
        private MediaTime _anchor;
        private long _anchorAt;
        private long _frameTicks = DefaultFrameTicks;
        private long _filled;
        private bool _gapTold;

        public async Task<WebSocketCloseStatus> RunAsync()
        {
            var configuration = new AudioTrackConfiguration(pipe.Output);
            uint sequence = 0;
            _writer = new AudioFragmentWriter(configuration, trackId: 1, () => ++sequence, subscription.From);
            await SendAsync([Init(configuration.CodecString), new LiveMessage(false, MuxedInitSegment.AudioOnly(configuration))]).ConfigureAwait(false);

            bool heard = false;
            foreach (AudioUnit unit in subscription.Backlog)
            {
                if (subscription.End != LiveEnd.None)
                {
                    break;
                }

                heard |= await AcceptAsync(unit).ConfigureAwait(false);
            }

            subscription.ReleaseBacklog();

            // The backlog reaches the live edge: its newest frame is where the camera's audio stands now. Without one, the
            // timeline's own clock says where now is (it is anchored to the arrival of the stream's packets).
            if (!heard)
            {
                _anchor = MediaTime.FromUtc(time.GetUtcNow());
            }

            _anchorAt = time.GetTimestamp();
            await FlushAsync().ConfigureAwait(false);

            ChannelReader<AudioUnit> frames = subscription.Frames;
            while (subscription.End == LiveEnd.None)
            {
                await FillToNowAsync().ConfigureAwait(false);
                if (_waiting.Count > 0 && time.GetElapsedTime(_since) >= FragmentLength)
                {
                    await FlushAsync().ConfigureAwait(false);
                }
                else if (_waiting.Count == 0 && time.GetElapsedTime(_lastSent) >= LiveSession.DefaultAliveInterval)
                {
                    await SendAsync([LiveFragmenter.Alive]).ConfigureAwait(false);
                }

                // Woken by a frame, or by the first of: a part-filled fragment that is due, the camera's audio falling far
                // enough behind to be filled, and the alive message.
                TimeSpan wait = _waiting.Count > 0
                    ? FragmentLength - time.GetElapsedTime(_since)
                    : LiveSession.DefaultAliveInterval - time.GetElapsedTime(_lastSent);
                if (FillDue() is { } fill && fill < wait)
                {
                    wait = fill;
                }

                bool ready;
                using (var timer = new CancellationTokenSource(wait > TimeSpan.Zero ? wait : TimeSpan.FromTicks(1), time))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(leaving, timer.Token))
                {
                    try
                    {
                        ready = await frames.WaitToReadAsync(linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!leaving.IsCancellationRequested)
                    {
                        continue;
                    }
                }

                if (!ready)
                {
                    break;
                }

                while (subscription.End == LiveEnd.None && frames.TryRead(out AudioUnit? unit))
                {
                    subscription.Taken(unit);
                    await AcceptAsync(unit).ConfigureAwait(false);
                }
            }

            return subscription.End switch
            {
                LiveEnd.TooSlow => (WebSocketCloseStatus)LiveSession.CloseTooSlow,
                LiveEnd.Restarted => (WebSocketCloseStatus)LiveSession.CloseRestarted,
                _ => WebSocketCloseStatus.EndpointUnavailable,
            };
        }

        /// <summary>Where the camera's audio stands now: the newest real frame's time, moved on by the time since it came.</summary>
        private MediaTime Now() => new(_anchor.Ticks + (long)(time.GetElapsedTime(_anchorAt).TotalSeconds * MediaTime.ClockRate));

        /// <summary>How far the clock fills: <see cref="FillLag"/> behind now, so frames that come late or in bursts are not taken for a gap.</summary>
        private MediaTime Behind() => new(Now().Ticks - FillLagTicks);

        /// <summary>The audio is a gap behind when it is more than two frames, or more than 100 ms, behind (D9).</summary>
        private long Threshold => Math.Min(2 * _frameTicks, GapTicks);

        /// <summary>The clock fills once the audio is a gap behind and a whole silent frame fits.</summary>
        private long FillAfter => Math.Max(Threshold, _frameTicks);

        /// <summary>How long until the audio sent falls a gap behind now; null while nothing is to be filled (past 30 s).</summary>
        private TimeSpan? FillDue()
        {
            if (_gapTold)
            {
                return null;
            }

            long ticks = _end.Ticks + FillAfter - Behind().Ticks + 1;
            return TimeSpan.FromSeconds(Math.Max(0, ticks) / (double)MediaTime.ClockRate);
        }

        /// <summary>
        /// The camera's audio stopped while time goes on (D9, V2: a hole in the audio SourceBuffer stalls the picture):
        /// silence up to now, in whole frames, once the audio sent is a gap behind. Past 30 s of it the listener is told
        /// <see cref="Gap"/> and nothing more is filled until the camera's audio comes back.
        /// </summary>
        private async Task FillToNowAsync()
        {
            if (_gapTold)
            {
                return;
            }

            MediaTime now = Behind();
            if (now.Ticks - _end.Ticks <= FillAfter)
            {
                return;
            }

            MediaTime until = new(Math.Min(now.Ticks, _end.Ticks + (MaxFillTicks - _filled)));
            IReadOnlyList<AudioUnit> silence = pipe.Silence(_end, until);
            Add(silence);
            if (silence.Count > 0)
            {
                MediaTime end = EndOf(silence[^1], pipe.Output.SampleRate);
                _filled += end.Ticks - _end.Ticks;
                _end = end;
            }

            if (_filled >= MaxFillTicks - _frameTicks || silence.Count == 0 && until < now)
            {
                await FlushAsync().ConfigureAwait(false);
                await SendAsync([Gap]).ConfigureAwait(false);
                _gapTold = true;
            }
            else if (_waitingTicks >= FragmentTicks)
            {
                await FlushAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Takes one camera frame: the silence before it first when it follows a gap the clock did not fill; none when it
        /// falls inside time already filled, so nothing overlaps. True when the frame was a real one of the listener's.
        /// </summary>
        private async Task<bool> AcceptAsync(AudioUnit unit)
        {
            if (unit.Time < subscription.From || unit.Samples <= 0)
            {
                return false;
            }

            long frameTicks = (long)unit.Samples * MediaTime.ClockRate / subscription.Format.SampleRate;
            _frameTicks = frameTicks;
            _anchor = unit.Time;
            _anchorAt = time.GetTimestamp();
            bool afterGap = _gapTold;
            _gapTold = false;
            _filled = 0;

            // Inside what was sent already (silence filled while the camera was away): the audio goes on after it.
            if (unit.Time.Ticks < _end.Ticks - (frameTicks / 2))
            {
                return true;
            }

            long step = unit.Time.Ticks - _end.Ticks;
            if (step > Threshold)
            {
                if (afterGap || step > MaxFillTicks)
                {
                    // Past 30 s the audio starts again at this frame, told once.
                    await FlushAsync().ConfigureAwait(false);
                    if (!afterGap)
                    {
                        await SendAsync([Gap]).ConfigureAwait(false);
                    }
                }
                else
                {
                    Add(pipe.Silence(_end, unit.Time));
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
                await FlushAsync().ConfigureAwait(false);
            }

            return true;
        }

        private static MediaTime EndOf(AudioUnit unit, int rate) => new(unit.Time.Ticks + ((long)unit.Samples * MediaTime.ClockRate / rate));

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

        private async Task FlushAsync()
        {
            if (_waiting.Count == 0)
            {
                return;
            }

            ReadOnlyMemory<byte> fragment = _writer.WriteFragment(_waiting);
            _waiting.Clear();
            _waitingTicks = 0;
            await SendAsync([new LiveMessage(false, fragment)]).ConfigureAwait(false);
        }

        private async Task SendAsync(IReadOnlyList<LiveMessage> messages)
        {
            await LiveSession.SendAsync(socket, messages, sendLimit, leaving).ConfigureAwait(false);
            _lastSent = time.GetTimestamp();
        }
    }
}
