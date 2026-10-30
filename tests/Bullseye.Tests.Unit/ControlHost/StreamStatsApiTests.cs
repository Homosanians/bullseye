using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The stats route of the overlay (task 88): numbers from known counters, ages from the clock, who may ask, and nothing that names a camera's address.</summary>
public class StreamStatsApiTests
{
    private const string Path = "api/v1/devices/gate/streams/main/stats";
    private static readonly DateTimeOffset T0 = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("someone", "made-up-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return host;
    }

    private static Wire.StreamStatus MainStream(long lastFrameMs) => new()
    {
        CameraId = "gate",
        Role = Wire.StreamRole.Main,
        State = Wire.StreamStatusState.Receiving,
        Codec = "avc1.640028",
        Width = 2560,
        Height = 1440,
        FramesPerSecond = 19.876,
        GopSeconds = 2.04,
        BitsPerSecond = 6_123_456,
        Reconnects = 3,
        FramesDropped = 12,
        LastFrameUnixMs = lastFrameMs,
        FramesReceived = 1000,
        FramesWritten = 988,
        ClockDriftMs = -42.26,
        LastStallUnixMs = lastFrameMs - 60_000,
        LastStallMs = 1_500,
        LiveViewers = 2,
        LiveWaitingBytes = 262_144,
        LiveViewersTooSlow = 1,
    };

    private static JsonElement Read(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public async Task The_numbers_are_the_media_cores_counters_and_the_age_is_the_boxs_clock_minus_the_last_frame()
    {
        await using ControlHostFixture host = await HostAsync();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Media.Status = new Wire.StatusReply { WorkingSetBytes = 123_456_789, ProcessCpuPercent = 12.34, SystemCpuPercent = 40.06, Streams = { MainStream(now - 1_500) } };

        JsonElement stats = Read(await host.Client.GetStringAsync(Path));
        JsonElement ingest = stats.GetProperty("ingest");

        Assert.Equal("main", stats.GetProperty("role").GetString());
        Assert.Equal("receiving", stats.GetProperty("state").GetString());
        Assert.Equal("avc1.640028", ingest.GetProperty("codec").GetString());
        Assert.Equal((2560, 1440), (ingest.GetProperty("width").GetInt32(), ingest.GetProperty("height").GetInt32()));
        Assert.Equal(19.88, ingest.GetProperty("framesPerSecond").GetDouble());
        Assert.Equal(6123, ingest.GetProperty("bitrateKbps").GetDouble());
        Assert.Equal(2.04, ingest.GetProperty("gopSeconds").GetDouble());
        Assert.Equal((1000, 988, 12, 3), (ingest.GetProperty("framesReceived").GetInt64(), ingest.GetProperty("framesWritten").GetInt64(), ingest.GetProperty("framesDropped").GetInt64(), ingest.GetProperty("reconnects").GetInt64()));
        Assert.Equal(1_500, ingest.GetProperty("lastFrameAgeMs").GetInt64());
        Assert.Equal(-42.3, ingest.GetProperty("clockDriftMs").GetDouble());
        Assert.Equal(1_500, ingest.GetProperty("lastStall").GetProperty("durationMs").GetInt64());

        JsonElement box = stats.GetProperty("box");
        Assert.Equal(12.3, box.GetProperty("mediaCpuPercent").GetDouble());
        Assert.Equal(40.1, box.GetProperty("systemCpuPercent").GetDouble());
        Assert.Equal(123_456_789, box.GetProperty("mediaWorkingSetBytes").GetInt64());
    }

    [Fact]
    public async Task The_age_of_the_last_frame_grows_with_the_clock_and_a_stream_with_no_frame_has_none()
    {
        await using ControlHostFixture host = await HostAsync();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Media.Status = new Wire.StatusReply { Streams = { MainStream(now) } };
        Assert.Equal(0, Read(await host.Client.GetStringAsync(Path)).GetProperty("ingest").GetProperty("lastFrameAgeMs").GetInt64());

        host.Time.Advance(TimeSpan.FromSeconds(7));
        Assert.Equal(7_000, Read(await host.Client.GetStringAsync(Path)).GetProperty("ingest").GetProperty("lastFrameAgeMs").GetInt64());

        host.Media.Status = new Wire.StatusReply { Streams = { new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Connecting } } };
        JsonElement ingest = Read(await host.Client.GetStringAsync(Path)).GetProperty("ingest");
        Assert.Equal(JsonValueKind.Null, ingest.GetProperty("lastFrameAgeMs").ValueKind);
        Assert.Equal(JsonValueKind.Null, ingest.GetProperty("framesPerSecond").ValueKind);
        Assert.Equal(JsonValueKind.Null, ingest.GetProperty("lastStall").ValueKind);
        Assert.Equal(JsonValueKind.Null, ingest.GetProperty("codec").ValueKind);
    }

    [Fact]
    public async Task Stream_stats_carry_the_audio_ingest_and_the_running_transcodes()
    {
        await using ControlHostFixture host = await HostAsync();
        Wire.StreamStatus stream = MainStream(host.Time.GetUtcNow().ToUnixTimeMilliseconds());
        stream.AudioCodec = "PCMA";
        stream.AudioSampleRate = 8000;
        stream.AudioChannels = 1;
        stream.AudioBitsPerSecond = 64_049;
        stream.AudioFramesReceived = 3_000;
        stream.AudioFramesFilled = 25;
        stream.AudioFramesDropped = 2;
        stream.AudioRecorded = true;
        stream.AudioListeners = 1;
        stream.AudioTranscodes.Add(new Wire.AudioTranscodeStatus { Target = "opus", AudioSampleRate = 48_000, AudioChannels = 1, BitsPerSecond = 24_310, Listeners = 2, CpuSeconds = 0.6, RunningMs = 60_000 });
        host.Media.Status = new Wire.StatusReply { Streams = { stream } };

        JsonElement audio = Read(await host.Client.GetStringAsync(Path)).GetProperty("audio");

        Assert.Equal("PCMA", audio.GetProperty("codec").GetString());
        Assert.Equal((8000, 1), (audio.GetProperty("sampleRate").GetInt32(), audio.GetProperty("channels").GetInt32()));
        Assert.Equal(64, audio.GetProperty("bitrateKbps").GetDouble());
        Assert.Equal((3_000, 25, 2), (audio.GetProperty("framesReceived").GetInt64(), audio.GetProperty("framesFilled").GetInt64(), audio.GetProperty("framesDropped").GetInt64()));
        Assert.True(audio.GetProperty("recorded").GetBoolean());
        Assert.Equal(1, audio.GetProperty("listeners").GetInt32());
        JsonElement transcode = Assert.Single(audio.GetProperty("transcodes").EnumerateArray());
        Assert.Equal("opus", transcode.GetProperty("target").GetString());
        Assert.Equal((48_000, 1, 2), (transcode.GetProperty("sampleRate").GetInt32(), transcode.GetProperty("channels").GetInt32(), transcode.GetProperty("listeners").GetInt32()));
        Assert.Equal(24.3, transcode.GetProperty("bitrateKbps").GetDouble());
        Assert.Equal(0.01, transcode.GetProperty("cpuSecondsPerSecond").GetDouble());
    }

    [Fact]
    public async Task A_stream_without_audio_has_no_audio_stats()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status = new Wire.StatusReply { Streams = { MainStream(host.Time.GetUtcNow().ToUnixTimeMilliseconds()) } };

        Assert.Equal(JsonValueKind.Null, Read(await host.Client.GetStringAsync(Path)).GetProperty("audio").ValueKind);
    }

    [Fact]
    public async Task The_relay_lists_the_open_live_sockets_of_this_stream_only()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status = new Wire.StatusReply { Streams = { MainStream(host.Time.GetUtcNow().ToUnixTimeMilliseconds()) } };
        var registry = host.Services.GetRequiredService<RelayRegistry>();
        using IDisposable first = registry.Open("gate", "main", out RelaySocketStats stats);
        using IDisposable other = registry.Open("gate", "sub", out _);
        using IDisposable another = registry.Open("yard", "main", out _);
        host.Time.Advance(TimeSpan.FromSeconds(3));
        stats.SendStarted(host.Time.GetUtcNow());
        stats.SendEnded(4_000, taken: true, TimeSpan.FromMilliseconds(10));
        stats.SendStarted(host.Time.GetUtcNow());
        stats.SendEnded(9_000, taken: true, TimeSpan.FromMilliseconds(400));
        host.Time.Advance(TimeSpan.FromMilliseconds(700));
        stats.SendStarted(host.Time.GetUtcNow());
        host.Time.Advance(TimeSpan.FromMilliseconds(1_200));

        JsonElement relay = Read(await host.Client.GetStringAsync(Path)).GetProperty("relay");

        Assert.Equal((1, 2, 262_144, 1), (relay.GetProperty("sockets").GetInt32(), relay.GetProperty("viewers").GetInt32(), relay.GetProperty("waitingBytes").GetInt64(), relay.GetProperty("viewersTooSlow").GetInt64()));
        JsonElement socket = relay.GetProperty("items")[0];
        Assert.Equal((13_000, 1_200, 1, 400, 4_900), (socket.GetProperty("bytesSent").GetInt64(), socket.GetProperty("sendingForMs").GetInt64(), socket.GetProperty("slowSends").GetInt64(), socket.GetProperty("longestSendMs").GetInt64(), socket.GetProperty("openMs").GetInt64()));

        first.Dispose();
        Assert.Equal(0, Read(await host.Client.GetStringAsync(Path)).GetProperty("relay").GetProperty("sockets").GetInt32());
    }

    [Fact]
    public async Task A_device_or_stream_that_does_not_exist_or_does_not_run_is_404()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status = new Wire.StatusReply { Streams = { MainStream(host.Time.GetUtcNow().ToUnixTimeMilliseconds()) } };

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/nowhere/streams/main/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/gate/streams/third/stats")).StatusCode);

        // Configured, but the media core runs no such stream (yet).
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/gate/streams/sub/stats")).StatusCode);
    }

    [Fact]
    public async Task Without_a_session_the_route_is_401_and_a_user_who_may_not_watch_the_camera_gets_403()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status = new Wire.StatusReply { Streams = { MainStream(host.Time.GetUtcNow().ToUnixTimeMilliseconds()) } };
        using HttpClient stranger = host.NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(Path)).StatusCode);

        using (Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE users SET role = 'Viewer', view_scope = '{\"kind\":\"noneExcept\",\"cameras\":[]}';";
            command.ExecuteNonQuery();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(Path)).StatusCode);
    }

    [Fact]
    public async Task The_answer_holds_no_address_and_no_login()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status = new Wire.StatusReply { Streams = { MainStream(host.Time.GetUtcNow().ToUnixTimeMilliseconds()) } };
        using IDisposable open = host.Services.GetRequiredService<RelayRegistry>().Open("gate", "main", out _);

        string text = await host.Client.GetStringAsync(Path);

        Assert.DoesNotContain("192.0.2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("someone", text, StringComparison.Ordinal);
        Assert.DoesNotContain("made-up-password", text, StringComparison.Ordinal);
        Assert.DoesNotContain("made-up-password", host.Logs.Text, StringComparison.Ordinal);
    }
}
