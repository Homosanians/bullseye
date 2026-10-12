using System.Diagnostics;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Component;

/// <summary>Something a stream delivered, with the clock reading at the moment it arrived.</summary>
internal sealed record Arrival<T>(T Item, MediaTime At);

/// <summary>
/// One <see cref="RtspStreamReceiver"/> running against an address, with everything it
/// delivered and logged kept for the test to look at.
/// </summary>
internal sealed class StreamRun : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<Arrival<AccessUnit>> _video = [];
    private readonly List<Arrival<AudioFrame>> _audio = [];
    private readonly List<RtcpSenderReport> _reports = [];
    private readonly List<Arrival<RtspSessionEnd>> _ends = [];
    private readonly List<RtspStreamTracks> _tracks = [];
    private readonly StringWriter _log = new();
    private readonly TextWriter _logWriter;
    private readonly CancellationTokenSource _cancel = new();

    private StreamRun(Uri address, string? user, string? password, TimeSpan? handshakeTimeout)
    {
        Clock = new UnifiedClock(TimeProvider.System);

        // The synchronized writer locks on itself; Log takes the same lock to read.
        _logWriter = TextWriter.Synchronized(_log);
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Debug)), _logWriter, TimeProvider.System);
        var options = new RtspStreamOptions
        {
            CameraId = "sim",
            Role = StreamRole.Main,
            Address = address,
            UserName = user,
            Password = password,
            HandshakeTimeout = handshakeTimeout ?? TimeSpan.FromSeconds(10),

            // The simulator sends a keyframe every second; the default of 20 s is for real cameras.
            SilenceTimeout = TimeSpan.FromSeconds(5),
        };
        var callbacks = new RtspStreamCallbacks
        {
            Tracks = tracks => Add(_tracks, tracks),
            Video = unit => Add(_video, new Arrival<AccessUnit>(unit, Clock.Now)),
            Audio = frame => Add(_audio, new Arrival<AudioFrame>(frame, Clock.Now)),
            SenderReport = report => Add(_reports, report),
            SessionEnded = end => Add(_ends, new Arrival<RtspSessionEnd>(end, Clock.Now)),
        };
        var receiver = new RtspStreamReceiver(
            options,
            new RtspStreamTimelines(Clock),
            callbacks,
            TimeProvider.System,
            provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"));
        Completion = Task.Run(() => receiver.RunAsync(_cancel.Token));
    }

    public UnifiedClock Clock { get; }

    /// <summary>Completes when the receiver stops by itself or is stopped.</summary>
    public Task<RtspSessionEnd> Completion { get; }

    public IReadOnlyList<Arrival<AccessUnit>> Video => Snapshot(_video);

    public IReadOnlyList<Arrival<AudioFrame>> Audio => Snapshot(_audio);

    public IReadOnlyList<RtcpSenderReport> Reports => Snapshot(_reports);

    public IReadOnlyList<Arrival<RtspSessionEnd>> Ends => Snapshot(_ends);

    public IReadOnlyList<RtspStreamTracks> Tracks => Snapshot(_tracks);

    public int VideoCount
    {
        get
        {
            lock (_gate)
            {
                return _video.Count;
            }
        }
    }

    public Arrival<AccessUnit>? LastVideo
    {
        get
        {
            lock (_gate)
            {
                return _video.Count == 0 ? null : _video[^1];
            }
        }
    }

    public int EndCount
    {
        get
        {
            lock (_gate)
            {
                return _ends.Count;
            }
        }
    }

    /// <summary>Everything logged so far.</summary>
    public string Log
    {
        get
        {
            lock (_logWriter)
            {
                return _log.ToString();
            }
        }
    }

    public static StreamRun Start(Uri address, string? user = null, string? password = null, TimeSpan? handshakeTimeout = null) =>
        new(address, user, password, handshakeTimeout);

    /// <summary>Waits until the condition holds, and fails with the log when it does not in time.</summary>
    public async Task UntilAsync(Func<StreamRun, bool> condition, TimeSpan timeout, string what)
    {
        var waited = Stopwatch.StartNew();
        while (!condition(this))
        {
            Assert.True(waited.Elapsed < timeout, $"Timed out after {timeout.TotalSeconds:F0} s waiting for {what}.\n{Log}");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>Waits for the receiver to stop by itself, and fails with the log when it keeps going.</summary>
    public async Task<RtspSessionEnd> EndsByItselfAsync(TimeSpan timeout)
    {
        Task first = await Task.WhenAny(Completion, Task.Delay(timeout));
        Assert.True(first == Completion, $"The receiver was still running after {timeout.TotalSeconds:F0} s.\n{Log}");
        return await Completion;
    }

    public async Task<RtspSessionEnd> StopAsync()
    {
        await _cancel.CancelAsync();
        return await Completion.WaitAsync(TimeSpan.FromSeconds(15));
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cancel.Dispose();
        await _logWriter.DisposeAsync();
    }

    private void Add<T>(List<T> list, T item)
    {
        lock (_gate)
        {
            list.Add(item);
        }
    }

    private List<T> Snapshot<T>(List<T> list)
    {
        lock (_gate)
        {
            return [.. list];
        }
    }
}
