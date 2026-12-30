using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Component;

/// <summary>Something a stream delivered, with the clock reading at the moment it arrived.</summary>
internal sealed record Arrival<T>(T Item, MediaTime At);

/// <summary>What the receiver's own log says about a run, for assertions and for their failure messages.</summary>
internal static partial class ReceiverLog
{
    /// <summary>
    /// How many gaps in the RTP sequence numbers the receiver counted in the sessions that have ended.
    /// A gap is a packet that never reached the receiver: the simulator or the network lost it. With
    /// none, a frame that is missing was lost inside the receiver.
    /// </summary>
    public static int SequenceGaps(string log) =>
        GapsLine().Matches(log).Sum(line => int.Parse(line.Groups[1].Value, CultureInfo.InvariantCulture));

    /// <summary>The sentence a failure about missing or misplaced frames ends with, and the log after it.</summary>
    public static string Losses(string log)
    {
        int gaps = SequenceGaps(log);
        string verdict = gaps == 0
            ? "The receiver counted no gap in the RTP sequence numbers: every packet reached it, so what is missing was lost in the product."
            : $"The receiver counted {gaps} gap(s) in the RTP sequence numbers: packets were lost before they reached it, by the simulator or the network, and the frames they belonged to are missing for that reason.";
        return $"{verdict}\n{log}";
    }

    /// <summary>How many frames each session dropped while it waited for its first keyframe, in the order of the sessions that saw one.</summary>
    public static IReadOnlyList<int> DroppedBeforeKeyframe(string log) =>
        [.. DroppedLine().Matches(log).Select(line => int.Parse(line.Groups[1].Value, CultureInfo.InvariantCulture))];

    /// <summary>
    /// The time of day of every line that holds the text, as the log's own clock wrote it. Two of them
    /// are readings of one clock in the order the receiver did the two things.
    /// </summary>
    public static IReadOnlyList<TimeSpan> TimesOf(string log, string text) =>
        [
            .. log.Split('\n')
                .Where(line => line.Contains(text, StringComparison.Ordinal))
                .Select(line => TimeSpan.ParseExact(line[..12], @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture)),
        ];

    /// <summary>The time from one line of the log to a later one, across midnight too.</summary>
    public static TimeSpan Between(TimeSpan earlier, TimeSpan later) =>
        later >= earlier ? later - earlier : later - earlier + TimeSpan.FromDays(1);

    [GeneratedRegex(@"(\d+) gap\(s\) in the sequence numbers", RegexOptions.CultureInvariant)]
    private static partial Regex GapsLine();

    [GeneratedRegex(@"Dropped (\d+) frame\(s\) before the first keyframe", RegexOptions.CultureInvariant)]
    private static partial Regex DroppedLine();
}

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
    private readonly List<Arrival<RtspStreamTracks>> _tracks = [];
    private readonly StringWriter _log = new();
    private readonly TextWriter _logWriter;
    private readonly CancellationTokenSource _cancel = new();

    private StreamRun(Uri address, string? user, string? password, TimeSpan? handshakeTimeout, TimeSpan? silenceTimeout)
    {
        Clock = new UnifiedClock(TimeProvider.System);
        Started = Clock.Now;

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

            // Most of the simulator's streams have a keyframe every second; the default of 20 s is for real cameras.
            SilenceTimeout = silenceTimeout ?? TimeSpan.FromSeconds(5),
        };
        var callbacks = new RtspStreamCallbacks
        {
            Tracks = tracks => Add(_tracks, new Arrival<RtspStreamTracks>(tracks, Clock.Now)),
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

    /// <summary>The clock's reading before the receiver was started: nothing it delivers was anchored earlier.</summary>
    public MediaTime Started { get; }

    /// <summary>Completes when the receiver stops by itself or is stopped.</summary>
    public Task<RtspSessionEnd> Completion { get; }

    public IReadOnlyList<Arrival<AccessUnit>> Video => Snapshot(_video);

    public IReadOnlyList<Arrival<AudioFrame>> Audio => Snapshot(_audio);

    public IReadOnlyList<RtcpSenderReport> Reports => Snapshot(_reports);

    public IReadOnlyList<Arrival<RtspSessionEnd>> Ends => Snapshot(_ends);

    public IReadOnlyList<RtspStreamTracks> Tracks => [.. Described.Select(described => described.Item)];

    /// <summary>
    /// The description of each session, with the clock's reading when the receiver handed it over.
    /// The receiver does that before it asks the camera to play, so no frame of the session exists
    /// yet: the session's timeline is anchored after this reading, whatever the runner does.
    /// </summary>
    public IReadOnlyList<Arrival<RtspStreamTracks>> Described => Snapshot(_tracks);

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

    /// <summary>
    /// How long a wait for frames may take before the test fails. Generous on purpose: a wait is
    /// not a check. Ten seconds of video take ten seconds on an idle machine and may take thirty
    /// on a busy runner; only a stream that has really stopped takes a minute.
    /// </summary>
    public static readonly TimeSpan Patient = TimeSpan.FromSeconds(60);

    /// <param name="silenceTimeout">
    /// 5 s when not given. A stream whose keyframes are further apart needs more than the time between two of
    /// them: frames before the first keyframe do not count as life, so a shorter one ends the session before it comes.
    /// </param>
    public static StreamRun Start(Uri address, string? user = null, string? password = null, TimeSpan? handshakeTimeout = null, TimeSpan? silenceTimeout = null) =>
        new(address, user, password, handshakeTimeout, silenceTimeout);

    /// <summary>Waits until the condition holds, and fails with the log when it does not in time.</summary>
    public async Task UntilAsync(Func<StreamRun, bool> condition, TimeSpan timeout, string what)
    {
        var waited = Stopwatch.StartNew();
        while (!condition(this))
        {
            Assert.True(waited.Elapsed < timeout, $"Timed out after {timeout.TotalSeconds:F0} s waiting for {what}; {VideoCount} video frames had arrived.\n{Log}");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>Waits until this many video frames have arrived, however long the runner takes over it.</summary>
    public Task UntilFramesAsync(int frames, string what) =>
        UntilAsync(run => run.VideoCount >= frames, Patient, $"{frames} video frames ({what})");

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
