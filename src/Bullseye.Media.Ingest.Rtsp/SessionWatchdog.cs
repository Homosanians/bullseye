namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Notices a dead session. The RTSP library raises no event when a camera stops sending
/// or closes the connection, so the session tells the watchdog about what counts as a sign
/// of life (answers during the handshake, video frames delivered to the caller after it) and the
/// watchdog ends the wait when none came for the timeout, or when the connection is gone.
/// The clock starts at construction, so a camera that accepts the connection and then
/// says nothing is caught too.
/// </summary>
public sealed class SessionWatchdog
{
    /// <summary>How often the connection is checked. The timeout itself is exact.</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider _time;
    private long _timeoutTicks;
    private long _lastPacket;
    private Func<TimeSpan>? _liveTimeout;

    public SessionWatchdog(TimeProvider time, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        _time = time;
        _timeoutTicks = timeout.Ticks;
        _lastPacket = time.GetTimestamp();
    }

    /// <summary>How long it has been since the last packet.</summary>
    public TimeSpan Silence => _time.GetElapsedTime(Interlocked.Read(ref _lastPacket));

    /// <summary>Called for every sign of life. Safe from any thread.</summary>
    public void PacketReceived() => Interlocked.Exchange(ref _lastPacket, _time.GetTimestamp());

    /// <summary>
    /// Changes the timeout and starts counting from now. A session uses one timeout while it
    /// shakes hands and another, fed by video only, once the stream plays. Safe from any thread.
    /// </summary>
    public void Restart(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        Volatile.Write(ref _liveTimeout, null);
        Interlocked.Exchange(ref _timeoutTicks, timeout.Ticks);
        PacketReceived();
    }

    /// <summary>
    /// As <see cref="Restart(TimeSpan)"/>, with a timeout that may change while the session goes on:
    /// <paramref name="timeout"/> is asked at every check, so a new value counts within a quarter of a
    /// second, against the silence there already is, and without the session being connected again.
    /// It is called on the watchdog's thread and must return at once. An answer that is not above
    /// zero is ignored, the first one too: the last usable timeout stays in force, which before the
    /// first usable answer is the one the watchdog had. Nothing is thrown for such an answer: a session
    /// must not end over a setting. Safe from any thread.
    /// </summary>
    public void Restart(Func<TimeSpan> timeout)
    {
        ArgumentNullException.ThrowIfNull(timeout);
        if (timeout() is { } first && first > TimeSpan.Zero)
        {
            Interlocked.Exchange(ref _timeoutTicks, first.Ticks);
        }

        Volatile.Write(ref _liveTimeout, timeout);
        PacketReceived();
    }

    /// <summary>
    /// Completes with <see cref="RtspEndReason.Timeout"/> once the silence reaches the
    /// timeout, or with <see cref="RtspEndReason.ClosedByCamera"/> once
    /// <paramref name="isConnected"/> turns false. Cancelling throws.
    /// </summary>
    public async Task<RtspEndReason> WaitAsync(Func<bool> isConnected, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(isConnected);
        while (true)
        {
            if (!isConnected())
            {
                return RtspEndReason.ClosedByCamera;
            }

            if (Volatile.Read(ref _liveTimeout) is { } live && live() is { } now && now > TimeSpan.Zero)
            {
                Interlocked.Exchange(ref _timeoutTicks, now.Ticks);
            }

            TimeSpan left = TimeSpan.FromTicks(Interlocked.Read(ref _timeoutTicks)) - Silence;
            if (left <= TimeSpan.Zero)
            {
                return RtspEndReason.Timeout;
            }

            await Task.Delay(left < CheckInterval ? left : CheckInterval, _time, cancellation).ConfigureAwait(false);
        }
    }
}
