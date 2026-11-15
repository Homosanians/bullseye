using Bullseye.Control.Host.Stills;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The rules of the ffmpeg run, over a stand-in program the test writes (<see cref="StandInFfmpeg"/>), never ffmpeg itself.
/// The clock is one only the test moves, so the five seconds and the two seconds pass when the test says.
/// </summary>
public sealed class FfmpegStillEncoderTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly StandInFfmpeg _ffmpeg = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 25, 9, 0, 0, TimeSpan.Zero));
    private readonly CapturedLogs _logs = new();
    private readonly FfmpegStillEncoder _encoder;

    public FfmpegStillEncoderTests()
    {
        _encoder = new FfmpegStillEncoder(_time, _logs.CreateLogger("test"), _ffmpeg.Path);
    }

    public void Dispose()
    {
        _ffmpeg.Dispose();
        _encoder.Dispose();
    }

    private static MemoryStream Slice(string text = "an init segment and one fragment") => new(System.Text.Encoding.ASCII.GetBytes(text));

    private void UntilStarted(int count) => Assert.True(SpinWait.SpinUntil(() => _ffmpeg.Started >= count, Soon), $"{count} runs never reached the stand-in");

    [Fact]
    public async Task The_slice_goes_to_stdin_and_no_path_is_on_the_command_line()
    {
        StillEncoding result = await _encoder.EncodeAsync(Slice("slice bytes for the test"), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);

        Assert.IsType<StillEncoding.Jpeg>(result);
        Assert.Equal(
            ["-hide_banner", "-loglevel", "error", "-f", "mp4", "-i", "pipe:0", "-frames:v", "1", "-vf", "scale=320:-2", "-q:v", "5", "-f", "image2", "-c:v", "mjpeg", "pipe:1"],
            _ffmpeg.Arguments);
        Assert.DoesNotContain(_ffmpeg.Arguments, argument => argument.Contains('/', StringComparison.Ordinal) || argument.Contains('\\', StringComparison.Ordinal));
        Assert.DoesNotContain("-nostdin", _ffmpeg.Arguments);
        Assert.Equal("slice bytes for the test", System.Text.Encoding.ASCII.GetString(Assert.Single(_ffmpeg.Inputs)));
        Assert.Equal(320, FfmpegStillEncoder.WidthPx);
    }

    [Fact]
    public async Task Privacy_masks_go_to_ffmpeg_as_a_second_input_that_is_a_data_address_and_never_a_file()
    {
        const string Mask = "data:image/png;base64,iVBORw0KGgo=";

        StillEncoding still = await _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, Mask, CancellationToken.None).WaitAsync(Soon);
        IReadOnlyList<string> stillArguments = [.. _ffmpeg.Arguments];

        Assert.IsType<StillEncoding.Jpeg>(still);
        Assert.Equal(
            ["-hide_banner", "-loglevel", "error", "-f", "mp4", "-i", "pipe:0", "-f", "png_pipe", "-i", Mask, "-frames:v", "1",
             "-filter_complex", "[0:v]scale=320:-2,split[v][r];" + FfmpegStillEncoder.MaskOver, "-q:v", "5", "-f", "image2", "-c:v", "mjpeg", "pipe:1"],
            stillArguments);
        Assert.Equal(FfmpegStillEncoder.Arguments, FfmpegStillEncoder.ArgumentsFor(320, null));
        Assert.Contains("lut=a='if(gt(val,0),255,0)'", FfmpegStillEncoder.MaskOver, StringComparison.Ordinal);

        StillEncoding crop = await _encoder.MaskAsync([0xFF, 0xD8, 1, 2], Mask, CancellationToken.None).WaitAsync(Soon);
        Assert.IsType<StillEncoding.Jpeg>(crop);
        Assert.Equal(["-f", "image2pipe", "-c:v", "mjpeg", "-i", "pipe:0"], _ffmpeg.Arguments.Skip(3).Take(6));
        Assert.Throws<ArgumentException>(() => FfmpegStillEncoder.ArgumentsFor(320, "/data/mask.png"));
        Assert.Throws<ArgumentException>(() => FfmpegStillEncoder.MaskArgumentsFor("file:mask.png"));
    }

    [Fact]
    public async Task A_still_of_six_hundred_forty_pixels_asks_ffmpeg_to_scale_to_that_width_and_no_other_is_made()
    {
        StillEncoding result = await _encoder.EncodeAsync(Slice(), StillWidths.Large, CancellationToken.None).WaitAsync(Soon);

        Assert.IsType<StillEncoding.Jpeg>(result);
        Assert.Equal([.. FfmpegStillEncoder.Arguments.Select(argument => argument == "scale=320:-2" ? "scale=640:-2" : argument)], _ffmpeg.Arguments);
        Assert.Throws<ArgumentOutOfRangeException>(() => FfmpegStillEncoder.ArgumentsFor(1920));
    }

    [Fact]
    public async Task The_child_gets_a_minimal_environment_and_none_of_the_hosts()
    {
        const string Name = "BULLSEYE_STILL_TEST_SECRET";
        System.Environment.SetEnvironmentVariable(Name, "do-not-inherit");
        try
        {
            _ffmpeg.Mode = "env";

            StillEncoding result = await _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);

            Assert.IsType<StillEncoding.Jpeg>(result);
            Assert.DoesNotContain(_ffmpeg.Environment, line => line.Contains(Name, StringComparison.Ordinal) || line.Contains("do-not-inherit", StringComparison.Ordinal));
            Assert.DoesNotContain(_ffmpeg.Environment, line => line.StartsWith("DOTNET_", StringComparison.Ordinal) || line.StartsWith("BULLSEYE_", StringComparison.Ordinal));
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(Name, null);
        }
    }

    [Fact]
    public async Task The_picture_is_what_ffmpeg_wrote_on_stdout()
    {
        StillEncoding result = await _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);

        byte[] jpeg = Assert.IsType<StillEncoding.Jpeg>(result).Bytes;
        Assert.Equal([0xFF, 0xD8, 0xFF, 0xE0], jpeg[..4]);
        Assert.Equal(0xD9, jpeg[^1]);
    }

    [Fact]
    public async Task At_most_two_encoder_runs_at_once_and_the_next_waits_or_is_refused()
    {
        _ffmpeg.Mode = "hold";
        var running = new List<Task<StillEncoding>>();
        for (int i = 0; i < FfmpegStillEncoder.MaxRuns; i++)
        {
            running.Add(_encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None));
        }

        UntilStarted(FfmpegStillEncoder.MaxRuns);
        for (int i = 0; i < FfmpegStillEncoder.MaxWaiting; i++)
        {
            running.Add(_encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None));
        }

        Assert.True(SpinWait.SpinUntil(() => _encoder.Queued == FfmpegStillEncoder.MaxWaiting, Soon), "eight requests never waited");
        Assert.Equal(FfmpegStillEncoder.MaxRuns, _ffmpeg.Runs.Length);

        // The eleventh finds ten taken and is turned away at once, with no run.
        StillEncoding refused = await _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);
        Assert.IsType<StillEncoding.Busy>(refused);
        Assert.Equal(FfmpegStillEncoder.MaxRuns, _ffmpeg.Runs.Length);

        _ffmpeg.Release();
        StillEncoding[] done = await Task.WhenAll(running).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.All(done, one => Assert.IsType<StillEncoding.Jpeg>(one));
        Assert.Equal(FfmpegStillEncoder.MaxRuns + FfmpegStillEncoder.MaxWaiting, _ffmpeg.Runs.Length);
    }

    [Fact]
    public async Task A_request_that_waits_two_seconds_for_a_place_is_refused()
    {
        _ffmpeg.Mode = "hold";
        Task<StillEncoding> first = _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None);
        Task<StillEncoding> second = _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None);
        UntilStarted(2);
        Task<StillEncoding> waiting = _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => _encoder.Queued == 1, Soon), "the request never waited");

        _time.Advance(FfmpegStillEncoder.WaitForPlace + TimeSpan.FromMilliseconds(1));

        Assert.IsType<StillEncoding.Busy>(await waiting.WaitAsync(Soon));
        Assert.Equal(0, _encoder.Queued);
        _ffmpeg.Release();
        await Task.WhenAll(first, second).WaitAsync(Soon);
    }

    [Fact]
    public async Task A_run_over_five_seconds_is_killed_and_answers_still_unavailable()
    {
        _ffmpeg.Mode = "sleep";
        Task<StillEncoding> run = _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None);
        UntilStarted(1);
        int pid = Assert.Single(_ffmpeg.Runs);
        Assert.False(StandInFfmpeg.Gone(pid));

        _time.Advance(FfmpegStillEncoder.Timeout + TimeSpan.FromMilliseconds(1));
        StillEncoding result = await run.WaitAsync(Soon);

        Assert.IsType<StillEncoding.Failed>(result);
        Assert.True(SpinWait.SpinUntil(() => StandInFfmpeg.Gone(pid), Soon), "the process outlived its timeout");
        Assert.Equal(TimeSpan.FromSeconds(5), FfmpegStillEncoder.Timeout);
    }

    [Fact]
    public async Task A_caller_that_gives_up_stops_the_run()
    {
        _ffmpeg.Mode = "sleep";
        using var cancel = new CancellationTokenSource();
        Task<StillEncoding> run = _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, cancel.Token);
        UntilStarted(1);
        int pid = Assert.Single(_ffmpeg.Runs);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Soon));
        Assert.True(SpinWait.SpinUntil(() => StandInFfmpeg.Gone(pid), Soon), "the process outlived its caller");
    }

    [Fact]
    public async Task A_run_that_exits_with_an_error_caches_nothing_and_logs_a_count_never_its_text()
    {
        _ffmpeg.Mode = "fail";

        StillEncoding result = await _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);

        Assert.IsType<StillEncoding.Failed>(result);
        string log = _logs.Text;
        Assert.Contains("exit code 3", log, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", log, StringComparison.Ordinal);
        Assert.DoesNotContain("boom", log, StringComparison.Ordinal);
        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Warning && line.Values.Any(value => value.StartsWith("ErrorBytes=", StringComparison.Ordinal) && value != "ErrorBytes=0"));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("big")]
    public async Task Output_that_is_not_a_picture_or_is_over_a_mebibyte_is_a_failure(string mode)
    {
        _ffmpeg.Mode = mode;

        StillEncoding result = await _encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);

        Assert.IsType<StillEncoding.Failed>(result);
    }

    [Fact]
    public async Task An_ffmpeg_that_cannot_be_started_is_a_failure_not_an_exception()
    {
        using var empty = new Bullseye.Tests.Unit.Storage.TempDirectory();
        using var encoder = new FfmpegStillEncoder(_time, _logs.CreateLogger("test"), empty.Path);

        // With no ffmpeg in the search path the bare name is tried; where the machine has one, it is given a slice that is no video.
        StillEncoding result = await encoder.EncodeAsync(Slice(), FfmpegStillEncoder.WidthPx, CancellationToken.None).WaitAsync(Soon);

        Assert.IsType<StillEncoding.Failed>(result);
    }
}
