using System.Diagnostics.Metrics;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.ControlHost;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>The live transcodes (Phase 1e, Task 8, D8): one per camera, stream and target, shared, stopped 10 s after the last listener.</summary>
public sealed class AudioTranscodesTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly ManualTimeProvider _time = new(TranscodingPipeTests.Start.ToUtc());
    private readonly CapturedLogs _logs = new();
    private readonly LoggerFactory _loggers;
    private readonly Meter _meter = new("Bullseye.Tests.AudioTranscodes");

    public AudioTranscodesTests() => _loggers = new LoggerFactory([_logs]);

    public void Dispose()
    {
        _loggers.Dispose();
        _meter.Dispose();
    }

    private AudioTranscodes Transcodes(Func<int, int, IAudioEncoder>? newEncoder = null) =>
        new(newEncoder ?? AudioTranscodes.NewOpusEncoder, _time, _loggers.CreateLogger<AudioTranscodes>(), _meter);

    /// <summary>A stream's audio hub with <paramref name="backlog"/> seconds of A-law tone before now, and a second more to come.</summary>
    private static AudioHub Source(out List<AudioUnit> later, int backlog = 1)
    {
        var hub = new AudioHub(budget: null);
        hub.BeginSession(TranscodingPipeTests.Pcma);
        var start = new MediaTime(TranscodingPipeTests.Start.Ticks - (backlog * MediaTime.ClockRate));
        List<AudioUnit> tone = TranscodingPipeTests.PcmaTone(backlog + 1, from: start);
        foreach (AudioUnit unit in tone.Take(backlog * 50))
        {
            hub.Publish(unit);
        }

        later = tone[(backlog * 50)..];
        return hub;
    }

    private static DateTimeOffset From => TranscodingPipeTests.Start.ToUtc().AddSeconds(-1);

    /// <summary>The subscription's first <paramref name="count"/> frames: its backlog, then what comes, each taken.</summary>
    private static async Task<List<AudioUnit>> ReadAsync(AudioSubscription subscription, int count)
    {
        List<AudioUnit> units = [.. subscription.Backlog.Take(count)];
        while (units.Count < count)
        {
            AudioUnit unit = await subscription.Frames.ReadAsync().AsTask().WaitAsync(Wait);
            subscription.Taken(unit);
            units.Add(unit);
        }

        return units;
    }

    [Fact]
    public async Task Two_listeners_of_one_stream_share_one_transcode()
    {
        using AudioTranscodes transcodes = Transcodes();
        AudioHub source = Source(out List<AudioUnit> later);

        using IAudioPipeLease one = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using IAudioPipeLease two = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using AudioSubscription first = (await one.SubscribeAsync(From))!;
        using AudioSubscription second = (await two.SubscribeAsync(From))!;

        Assert.Equal(1, transcodes.Running);
        Assert.Equal(1, source.Listeners);
        Assert.Equal(AudioCodecs.Opus, one.Pipe.Output.Codec);

        foreach (AudioUnit unit in later)
        {
            source.Publish(unit);
        }

        // Both hear the same frames of the one transcode, as Opus from the camera's times.
        List<AudioUnit> heardFirst = await ReadAsync(first, 60);
        List<AudioUnit> heardSecond = await ReadAsync(second, 60);
        for (int i = 0; i < 60; i++)
        {
            Assert.Same(heardFirst[i], heardSecond[i]);
            Assert.Equal(960, heardFirst[i].Samples);
        }

        Assert.Equal(From, heardFirst[0].Time.ToUtc());

        // Another stream of the camera is another transcode.
        using IAudioPipeLease sub = transcodes.Acquire("gate", StreamRole.Sub, Source(out _), TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        Assert.Equal(2, transcodes.Running);
    }

    [Fact]
    public async Task The_stats_list_a_streams_running_transcodes_with_their_listeners_output_and_time()
    {
        using AudioTranscodes transcodes = Transcodes();
        AudioHub source = Source(out _);
        using IAudioPipeLease one = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using IAudioPipeLease two = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using AudioSubscription heard = (await one.SubscribeAsync(From))!;
        using IAudioPipeLease other = transcodes.Acquire("gate", StreamRole.Sub, Source(out _), TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        _time.Advance(TimeSpan.FromSeconds(4));

        AudioTranscodeStats stats = Assert.Single(transcodes.Stats("gate", StreamRole.Main, source));

        Assert.Equal((AudioTranscodes.Opus, 48_000, 1, 2), (stats.Target, stats.SampleRate, stats.Channels, stats.Listeners));
        Assert.Equal(TimeSpan.FromSeconds(4), stats.Running);
        Assert.True(stats.Cpu >= TimeSpan.Zero);

        // The backlog's second, measured on what came out: Opus at its 24 kbit/s, give or take what VBR does.
        Assert.InRange(stats.BitsPerSecond!.Value, 8_000, 64_000);

        // A hub the stream has replaced is not this stream's audio any more.
        Assert.Empty(transcodes.Stats("gate", StreamRole.Main, Source(out _)));
        Assert.Empty(transcodes.Stats("yard", StreamRole.Main, source));
    }

    [Fact]
    public async Task The_transcode_stops_ten_seconds_after_its_last_listener()
    {
        using AudioTranscodes transcodes = Transcodes();
        AudioHub source = Source(out _);
        IAudioPipeLease first = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        first.Dispose();

        // A listener back within the 10 s finds it running.
        _time.Advance(TimeSpan.FromSeconds(5));
        IAudioPipeLease again = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        Assert.Same(first.Completion, again.Completion);
        again.Dispose();

        _time.Advance(AudioTranscodes.StopAfterLastListener - TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, transcodes.Running);
        Assert.False(again.Completion.IsCompleted);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, transcodes.Running);
        await again.Completion.WaitAsync(Wait);
        Assert.Equal(0, source.Listeners);
        Assert.Contains(_logs.Lines, line => line.Message.Contains("stopped: no listener for 10 s", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_transcoder_that_throws_ends_its_listeners_and_nothing_else()
    {
        int made = 0;
        using AudioTranscodes transcodes = Transcodes((rate, channels) => Interlocked.Increment(ref made) == 1 ? new ThrowingEncoder() : new OpusEncoderAdapter(rate, channels));
        AudioHub badSource = Source(out List<AudioUnit> badLater, backlog: 0);
        AudioHub goodSource = Source(out List<AudioUnit> later);

        using IAudioPipeLease bad = transcodes.Acquire("yard", StreamRole.Main, badSource, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using AudioSubscription badListener = (await bad.SubscribeAsync(From))!;
        using IAudioPipeLease good = transcodes.Acquire("gate", StreamRole.Main, goodSource, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using AudioSubscription goodListener = (await good.SubscribeAsync(From))!;

        badSource.Publish(badLater[0]);
        await bad.Completion.WaitAsync(Wait);
        Assert.Equal(LiveEnd.Closed, badListener.End);
        Assert.Equal(0, badSource.Listeners);

        foreach (AudioUnit unit in later)
        {
            goodSource.Publish(unit);
        }

        Assert.Equal(960, (await ReadAsync(goodListener, 70))[^1].Samples);
        Assert.Equal(LiveEnd.None, goodListener.End);
        Assert.Equal(1, transcodes.Running);
        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Warning && line.Exception is not null && line.Values.Contains("Camera=yard"));

        // The next listener of the failed stream starts a new transcode.
        using IAudioPipeLease retry = transcodes.Acquire("yard", StreamRole.Main, badSource, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using AudioSubscription retried = (await retry.SubscribeAsync(From))!;
        badSource.Publish(badLater[1]);
        Assert.Equal(960, (await ReadAsync(retried, 1))[0].Samples);
        Assert.Equal(2, transcodes.Running);
    }

    [Fact]
    public async Task Every_start_and_stop_is_logged_with_camera_stream_codec_and_reason()
    {
        using AudioTranscodes transcodes = Transcodes();
        AudioHub source = Source(out _);
        IAudioPipeLease lease = transcodes.Acquire("gate", StreamRole.Sub, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        lease.Dispose();
        _time.Advance(AudioTranscodes.StopAfterLastListener);
        await lease.Completion.WaitAsync(Wait);

        // A stream whose audio session ends ends its transcode too.
        AudioHub restarted = Source(out _);
        IAudioPipeLease other = transcodes.Acquire("yard", StreamRole.Main, restarted, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        restarted.EndSession();
        await other.Completion.WaitAsync(Wait);
        other.Dispose();

        List<CapturedLogs.Line> lines = [.. _logs.Lines.Where(line => line.Category == typeof(AudioTranscodes).FullName)];
        Assert.Equal(4, lines.Count);
        foreach (CapturedLogs.Line line in lines)
        {
            Assert.Contains("Codec=PCMA", line.Values);
            Assert.Contains("Target=opus", line.Values);
            Assert.Contains(line.Values, value => value.StartsWith("Reason=", StringComparison.Ordinal) && value.Length > "Reason=".Length);
        }

        Assert.Equal(["Camera=gate", "Camera=gate", "Camera=yard", "Camera=yard"], lines.Select(line => line.Values.Single(value => value.StartsWith("Camera=", StringComparison.Ordinal))));
        Assert.Equal(["Stream=sub", "Stream=sub", "Stream=main", "Stream=main"], lines.Select(line => line.Values.Single(value => value.StartsWith("Stream=", StringComparison.Ordinal))));
        Assert.Contains("Reason=the stream's audio restarted", lines[3].Values);
    }

    [Fact]
    public async Task A_first_listener_starting_far_back_in_the_backlog_is_handed_it_and_not_cut_as_too_slow()
    {
        // A viewer's video backlog can start several seconds back (a long group of pictures): the transcode makes the
        // stream's 10 s before the listener subscribes, so they come as its backlog, not as frames it must take within 2 s.
        using AudioTranscodes transcodes = Transcodes();
        AudioHub source = Source(out _, backlog: 9);
        using IAudioPipeLease lease = transcodes.Acquire("gate", StreamRole.Main, source, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        using AudioSubscription listener = (await lease.SubscribeAsync(TranscodingPipeTests.Start.ToUtc().AddSeconds(-8)))!;

        Assert.Equal(400, listener.Backlog.Count);
        Assert.Equal(LiveEnd.None, listener.End);
    }

    [Fact]
    public async Task A_stream_made_anew_gets_a_new_transcode_of_its_new_hub()
    {
        using AudioTranscodes transcodes = Transcodes();
        using IAudioPipeLease old = transcodes.Acquire("gate", StreamRole.Main, Source(out _), TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
        AudioHub renewed = Source(out _);
        using IAudioPipeLease fresh = transcodes.Acquire("gate", StreamRole.Main, renewed, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;

        Assert.NotSame(old.Completion, fresh.Completion);
        Assert.Equal(1, renewed.Listeners);
        Assert.NotNull(await fresh.SubscribeAsync(From));
    }

    [Fact]
    public void Only_g711_and_g726_are_transcoded_and_only_to_opus()
    {
        Assert.True(AudioTranscodes.CanTranscode(TranscodingPipeTests.Pcma, "opus"));
        Assert.True(AudioTranscodes.CanTranscode(new AudioFormat("G726-24", 8000, 1, ReadOnlyMemory<byte>.Empty), "opus"));
        Assert.False(AudioTranscodes.CanTranscode(TranscodingPipeTests.Pcma, "flac"));
        Assert.False(AudioTranscodes.CanTranscode(new AudioFormat(AudioCodecs.Aac, 16000, 1, ReadOnlyMemory<byte>.Empty), "opus"));
    }

    private sealed class ThrowingEncoder : IAudioEncoder
    {
        public string Codec => "opus";

        public int SampleRate => 48000;

        public int Channels => 1;

        public int FrameSamples => 960;

        public ReadOnlyMemory<byte> SampleEntryConfiguration => ReadOnlyMemory<byte>.Empty;

        public IReadOnlyList<EncodedAudio> Encode(ReadOnlySpan<short> pcm) => throw new InvalidOperationException("The encoder broke.");

        public IReadOnlyList<EncodedAudio> Flush() => [];

        public void Dispose()
        {
        }
    }
}
