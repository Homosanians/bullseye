using System.Diagnostics;
using System.Net.WebSockets;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Delivery.AudioHubTests;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>A live listener's session against a real WebSocket: what reaches the browser's audio SourceBuffer.</summary>
public class AudioSessionTests
{
    private static AudioHub Started(params AudioUnit[] units)
    {
        var hub = new AudioHub(null);
        hub.BeginSession(Aac);
        foreach (AudioUnit unit in units)
        {
            hub.Publish(unit);
        }

        return hub;
    }

    private static Task<LiveSessionOutcome> Run(LiveViewer viewer, AudioSubscription subscription) =>
        AudioSession.RunAsync(viewer.Server, subscription, new PassThroughAudioPipe(subscription.Format), TimeProvider.System, CancellationToken.None)
            .WaitAsync(LiveViewer.Patience, CancellationToken.None);

    private static List<AudioUnit> Units(LiveViewer viewer, MediaTime origin)
    {
        byte[] file = viewer.File();
        if (file.Length == 0 || viewer.Messages.Count(message => !message.IsText) < 2)
        {
            return [];
        }

        using var stream = new MemoryStream(file);
        return [.. AudioFragmentReader.Read(stream, origin).Units];
    }

    /// <summary>Waits until the listener has been sent audio up to <paramref name="until"/>, and gives every unit it holds.</summary>
    private static async Task<List<AudioUnit>> UntilHeardAsync(LiveViewer viewer, MediaTime origin, MediaTime until)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            List<AudioUnit> units = Units(viewer, origin);
            if (units.Count > 0 && units[^1].Time >= until)
            {
                return units;
            }

            Assert.True(waited.Elapsed < LiveViewer.Patience, $"The listener heard {units.Count} units, none at {until}.");
            await Task.Delay(10);
        }
    }

    private static void AssertContinuous(List<AudioUnit> units)
    {
        for (int i = 1; i < units.Count; i++)
        {
            long step = units[i].Time.Ticks - units[i - 1].Time.Ticks;
            Assert.InRange(step, AacFrameTicks - 1, AacFrameTicks + 1);
        }
    }

    [Fact]
    public async Task A_listener_is_sent_the_codec_the_init_segment_and_fragments_of_about_100_ms_on_its_own_timeline()
    {
        AudioHub hub = Started(Frame(0), Frame(1), Frame(2));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task<LiveSessionOutcome> session = Run(viewer, hub.Subscribe(Start.ToUtc())!);
        for (int i = 3; i < 10; i++)
        {
            hub.Publish(Frame(i));
        }

        List<AudioUnit> units = await UntilHeardAsync(viewer, Start, Frame(9).Time);
        hub.Close();

        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await viewer.ClosedAsync());
        Assert.Equal(1001, (await session).CloseCode);
        IReadOnlyList<ReceivedMessage> messages = viewer.Messages;
        Assert.Equal("{\"type\":\"audio-init\",\"codec\":\"mp4a.40.2\"}", messages[0].Text);
        Assert.Equal(["ftyp", "moov"], Mp4.Mp4Box.Parse(messages[1].Payload).Select(box => box.Type));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => Frame(i).Time), units.Select(unit => unit.Time));

        // About 100 ms each: two AAC frames of 64 ms, never one alone but for a fragment flushed by the clock.
        Assert.All(viewer.Fragments.Take(1), fragment => Assert.Equal(["moof", "mdat"], Mp4.Mp4Box.Parse(fragment.Payload).Select(box => box.Type)));
        Assert.InRange(viewer.Fragments.Count, 4, 10);
    }

    [Fact]
    public async Task A_listener_gets_silence_across_a_gap_in_the_camera_audio()
    {
        // 500 ms of audio missing between frame 4 and frame 12.
        AudioUnit[] heard = [.. Enumerable.Range(0, 5).Select(i => Frame(i)), .. Enumerable.Range(12, 5).Select(i => Frame(i))];
        AudioHub hub = Started(heard);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task<LiveSessionOutcome> session = Run(viewer, hub.Subscribe(Start.ToUtc())!);

        List<AudioUnit> units = await UntilHeardAsync(viewer, Start, Frame(16).Time);
        hub.Close();
        await session;

        AssertContinuous(units);
        Assert.Equal(17, units.Count);
        byte[] silent = SilentFrames.AacLc(1).ToArray();
        Assert.All(units.Skip(5).Take(7), unit => Assert.Equal(silent, unit.Data.ToArray()));
        Assert.All(units.Take(5).Concat(units.Skip(12)), unit => Assert.Equal(100, unit.Data.Length));
        Assert.DoesNotContain(viewer.Messages, message => message.IsText && message.Text.Contains("audio-gap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_listener_whose_start_is_before_the_first_frame_hears_silence_up_to_it()
    {
        AudioHub hub = Started(Frame(0), Frame(1));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        MediaTime from = new(Start.Ticks - (3 * AacFrameTicks));
        Task<LiveSessionOutcome> session = Run(viewer, hub.Subscribe(from.ToUtc())!);

        List<AudioUnit> units = await UntilHeardAsync(viewer, from, Frame(1).Time);
        hub.Close();
        await session;

        AssertContinuous(units);
        Assert.Equal(from, units[0].Time);
        Assert.Equal(5, units.Count);
    }

    [Fact]
    public async Task A_gap_of_more_than_30_seconds_is_told_and_the_audio_starts_again_at_the_next_frame()
    {
        AudioHub hub = Started(Frame(0), Frame(1));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task<LiveSessionOutcome> session = Run(viewer, hub.Subscribe(Start.ToUtc())!);
        await UntilHeardAsync(viewer, Start, Frame(1).Time);

        // 31 s later.
        int later = (int)(31 * MediaTime.ClockRate / AacFrameTicks);
        hub.Publish(Frame(later));
        hub.Publish(Frame(later + 1));
        List<AudioUnit> units = await UntilHeardAsync(viewer, Start, Frame(later + 1).Time);
        hub.Close();
        await session;

        Assert.Equal([Frame(0).Time, Frame(1).Time, Frame(later).Time, Frame(later + 1).Time], units.Select(unit => unit.Time));
        Assert.Contains(viewer.Messages, message => message.IsText && message.Text == "{\"type\":\"audio-gap\"}");
    }

    [Fact]
    public async Task A_new_session_of_the_stream_ends_the_listener_with_4001()
    {
        AudioHub hub = Started(Frame(0));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task<LiveSessionOutcome> session = Run(viewer, hub.Subscribe(Start.ToUtc())!);
        await viewer.UntilAsync(2);

        hub.BeginSession(Aac);

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        Assert.Equal(LiveSession.CloseRestarted, (await session).CloseCode);
        Assert.Equal(0, hub.Listeners);
    }

    [Fact]
    public void The_audio_init_message_escapes_whatever_the_codec_string_holds()
    {
        LiveMessage message = AudioSession.Init(AudioTrackConfiguration.G726SampleEntry);

        Assert.Equal("{\"type\":\"audio-init\",\"codec\":\"ms\\u0000E\"}", System.Text.Encoding.UTF8.GetString(message.Payload.Span));
    }

    [Theory]
    [InlineData("PCMA", 0xD5)]
    [InlineData("PCMU", 0xFF)]
    public void G711_silence_is_the_zero_code_and_fills_the_gap_exactly(string codec, byte zero)
    {
        var pipe = new PassThroughAudioPipe(new AudioFormat(codec, 8000, 1, ReadOnlyMemory<byte>.Empty));

        // 50 ms: two frames of 20 ms and one of 10 ms.
        IReadOnlyList<AudioUnit> silence = pipe.Silence(Start, Start.Add(TimeSpan.FromMilliseconds(50)));

        Assert.Equal([160, 160, 80], silence.Select(unit => unit.Samples));
        Assert.Equal([Start, Start.Add(TimeSpan.FromMilliseconds(20)), Start.Add(TimeSpan.FromMilliseconds(40))], silence.Select(unit => unit.Time));
        Assert.All(silence, unit => Assert.All(unit.Data.ToArray(), code => Assert.Equal(zero, code)));
    }

    [Fact]
    public void Aac_and_opus_silence_are_whole_frames_that_stop_short_of_the_next_frame()
    {
        var aac = new PassThroughAudioPipe(Aac);
        var opus = new PassThroughAudioPipe(new AudioFormat("OPUS", 48000, 2, ReadOnlyMemory<byte>.Empty));

        IReadOnlyList<AudioUnit> aacSilence = aac.Silence(Start, Start.Add(TimeSpan.FromMilliseconds(200)));
        IReadOnlyList<AudioUnit> opusSilence = opus.Silence(Start, Start.Add(TimeSpan.FromMilliseconds(50)));

        Assert.Equal(3, aacSilence.Count);
        Assert.All(aacSilence, unit => Assert.Equal(1024, unit.Samples));
        Assert.All(aacSilence, unit => Assert.Equal(SilentFrames.AacLc(1).ToArray(), unit.Data.ToArray()));
        Assert.Equal(2, opusSilence.Count);
        Assert.All(opusSilence, unit => Assert.Equal(960, unit.Samples));
        Assert.All(opusSilence, unit => Assert.Equal(new byte[] { 0xFC, 0xFF, 0xFE }, unit.Data.ToArray()));
    }

    [Fact]
    public void A_codec_no_browser_plays_is_not_passed()
    {
        Assert.False(PassThroughAudioPipe.CanPass(new AudioFormat("G726-32", 8000, 1, ReadOnlyMemory<byte>.Empty)));
        Assert.Throws<ArgumentException>(() => new PassThroughAudioPipe(new AudioFormat("G726-32", 8000, 1, ReadOnlyMemory<byte>.Empty)));
        Assert.True(PassThroughAudioPipe.CanPass(new AudioFormat("PCMU", 8000, 1, ReadOnlyMemory<byte>.Empty)));
    }
}
