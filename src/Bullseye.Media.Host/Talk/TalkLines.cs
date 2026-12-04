using System.Collections.Concurrent;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Media.Host.Talk;

/// <summary>Opens the way to one camera's speaker for <paramref name="talk"/>.</summary>
/// <exception cref="IOException">It could not be opened.</exception>
public delegate Task<IBackchannelSender> TalkSenderFactory(string camera, CoreTalk talk, CancellationToken cancellation);

/// <summary>
/// The talk lines of the media core (talk): one per camera that was talked to. A line has two lifetimes, kept apart. The talker:
/// one at a time per camera (a second is refused, 4009). The way to the speaker (<see cref="IBackchannelSender"/>): opened at the first
/// frame of a talk, closed <see cref="Linger"/> after the last one, so that quick repeated presses reuse it.
/// </summary>
public sealed class TalkLines(TalkSenderFactory open, TimeProvider time, ILogger logger) : IAsyncDisposable
{
    /// <summary>How long the way to a camera's speaker stays open after the last frame (5 s). No setting holds it (SettingCatalog has no talk setting).</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, TalkLine> _lines = new(StringComparer.Ordinal);

    /// <summary>
    /// The way the media core opens a camera's speaker: its backchannel (<see cref="BackchannelSession"/>) or its audio API
    /// (<see cref="HttpTalkSender"/>), each dialled only where <paramref name="mayConnectTo"/> allows, as a stream is. A backchannel login
    /// reads and adds to <paramref name="digestOffers"/> (<see cref="MediaCore.DigestOffers"/>), as a stream's does; null remembers nothing.
    /// </summary>
    public static TalkSenderFactory Senders(Func<Func<System.Net.IPAddress, bool>?> mayConnectTo, TimeProvider time, ILogger logger, DigestOffers? digestOffers = null)
    {
        ArgumentNullException.ThrowIfNull(mayConnectTo);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        return async (camera, talk, cancellation) =>
        {
            if (talk.Method == CoreTalkMethod.HttpPost)
            {
                return await HttpTalkSender.OpenAsync(talk, HttpTalkSender.Handler(talk, mayConnectTo()), time, logger, camera, cancellation).ConfigureAwait(false);
            }

            var options = new RtspStreamOptions
            {
                CameraId = camera,
                Role = StreamRole.Main,
                Address = talk.Address,
                UserName = talk.UserName,
                Password = talk.UserName is null ? null : talk.Password,
                ReceiveAudio = false,
                MayConnectTo = mayConnectTo(),
                BackchannelCodec = (talk.Codec, talk.SampleRate),
                DigestOffers = digestOffers,
            };
            BackchannelSession session;
            try
            {
                session = await BackchannelSession.OpenAsync(options, time, logger, cancellation).ConfigureAwait(false);
            }
            catch (BackchannelUnavailableException error)
            {
                throw new IOException("The camera's backchannel could not be opened.", error);
            }

            if (!string.Equals(session.Track.Codec, talk.Codec, StringComparison.OrdinalIgnoreCase) || session.Track.ClockRate != talk.SampleRate)
            {
                // The camera no longer offers what the voice is encoded in: sent under another codec's number it would play as noise.
                await session.DisposeAsync().ConfigureAwait(false);
                throw new IOException($"The camera's backchannel no longer takes {talk.Codec} at {talk.SampleRate} Hz; check the camera's talk again.");
            }

            return session;
        };
    }

    /// <summary>The line of <paramref name="camera"/>, claimed for one talker; null when someone talks on it already.</summary>
    public TalkLine? TryClaim(string camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        TalkLine line = _lines.GetOrAdd(camera, id => new TalkLine(id, open, time, logger));
        return line.TryClaim() ? line : null;
    }

    /// <summary>The line of <paramref name="camera"/>, or null when it was never talked to (tests).</summary>
    internal TalkLine? Find(string camera) => _lines.TryGetValue(camera, out TalkLine? line) ? line : null;

    public async ValueTask DisposeAsync()
    {
        foreach (TalkLine line in _lines.Values)
        {
            await line.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>One camera's talk line (<see cref="TalkLines"/>): its talker, and its way to the speaker with the timer that closes it.</summary>
public sealed class TalkLine : IAsyncDisposable
{
    private readonly string _camera;
    private readonly TalkSenderFactory _open;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IBackchannelSender? _sender;
    private CoreTalk? _senderTalk;
    private ITimer? _closing;
    private long _lastFrame;
    private int _claimed;
    private int _opened;

    internal TalkLine(string camera, TalkSenderFactory open, TimeProvider time, ILogger logger)
    {
        _camera = camera;
        _open = open;
        _time = time;
        _logger = logger;
    }

    /// <summary>True while a way to the speaker is open.</summary>
    public bool IsOpen => Volatile.Read(ref _sender) is not null;

    /// <summary>How many times a way to the speaker was opened on this line.</summary>
    public int Opened => Volatile.Read(ref _opened);

    /// <summary>True while someone talks on this line.</summary>
    public bool Claimed => Volatile.Read(ref _claimed) != 0;

    internal bool TryClaim() => Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;

    /// <summary>
    /// Sends one encoded frame: opens the way to the speaker first when none is open (or the camera's target changed), and keeps it from
    /// closing while frames come.
    /// </summary>
    /// <exception cref="IOException">The speaker could not be reached; the way to it is closed, and the next frame tries again.</exception>
    public async ValueTask SendAsync(CoreTalk talk, ReadOnlyMemory<byte> encoded, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(talk);
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            _closing?.Dispose();
            _closing = null;
            if (_sender is not null && _senderTalk?.SameAs(talk) != true)
            {
                await CloseLockedAsync().ConfigureAwait(false);
            }

            if (_sender is null)
            {
                IBackchannelSender opened = await _open(_camera, talk, cancellation).ConfigureAwait(false);
                Volatile.Write(ref _sender, opened);
                _senderTalk = talk;
                Interlocked.Increment(ref _opened);
            }

            // The linger counts from when the frame came, however long the camera takes it.
            _lastFrame = _time.GetTimestamp();
            try
            {
                await _sender.SendAsync(encoded, cancellation).ConfigureAwait(false);
            }
            catch (IOException)
            {
                await CloseLockedAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The talker is done: the line is free for the next one, and the way to the speaker closes <see cref="TalkLines.Linger"/> after the last frame.</summary>
    public async ValueTask ReleaseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_sender is not null)
            {
                // A way to the speaker is open only once a frame came, so the last frame's time is known.
                TimeSpan left = TalkLines.Linger - _time.GetElapsedTime(_lastFrame);
                _closing?.Dispose();
                _closing = _time.CreateTimer(_ => _ = CloseIdleAsync(), null, left > TimeSpan.Zero ? left : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            }
        }
        finally
        {
            _gate.Release();
            Volatile.Write(ref _claimed, 0);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _closing?.Dispose();
            _closing = null;
            await CloseLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CloseIdleAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A talk that began since the timer was set keeps the way open: its frames moved the timer on, or its talker holds the line.
            if (_closing is null || Claimed)
            {
                return;
            }

            _closing.Dispose();
            _closing = null;
            if (_sender is not null)
            {
                double seconds = _time.GetElapsedTime(_lastFrame).TotalSeconds;
                HostLog.TalkSenderClosed(_logger, _camera, seconds);
            }

            await CloseLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CloseLockedAsync()
    {
        IBackchannelSender? sender = Interlocked.Exchange(ref _sender, null);
        _senderTalk = null;
        if (sender is not null)
        {
            await sender.DisposeAsync().ConfigureAwait(false);
        }
    }
}
