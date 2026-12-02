using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.CameraSim.Onvif;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core's backchannel probe against the simulator's backchannel responder, in process on a loopback port:
/// its own session, DESCRIBE only with the backchannel's Require header (kept through the digest login), and the recording sessions of a
/// running camera left as they were.
/// </summary>
public sealed class BackchannelProbeTests : IAsyncDisposable
{
    private const string User = "viewer";
    private const string Secret = "sim-password";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly SegmentIndex _index;
    private readonly MediaCore _core;
    private readonly PreviewStreams _previews;
    private readonly MediaControl _control;
    private readonly BackchannelResponder _camera = new(User, Secret, "127.0.0.1", 9);
    private int _sessions;
    private RtspStreamOptions? _recordingOptions;

    public BackchannelProbeTests()
    {
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _core = new MediaCore("volume", CoreConfiguration.Empty, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Session, Index = _index });
        var saved = new AppliedConfigurationFile(Path.Combine(_directory.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        _previews = new PreviewStreams(_core.Services, _time, _log);
        _control = new MediaControl(_core, saved, _previews, () => (RetentionReport?)null, _log, TimeProvider.System, ServeStart.Clean);
        _camera.Start(IPAddress.Loopback, 0);
    }

    public async ValueTask DisposeAsync()
    {
        await _camera.DisposeAsync();
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _index.Dispose();
        _directory.Dispose();
    }

    /// <summary>A recording session of the stand-in camera: a picture, then it runs until it is stopped.</summary>
    private RtspSessionRunner Session(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        Volatile.Write(ref _recordingOptions, options);
        callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
        callbacks.Video(Key(0));
        Interlocked.Increment(ref _sessions);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        return new RtspSessionEnd(RtspEndReason.Canceled, 1, "never reached");
    };

    private Uri Address => new($"rtsp://127.0.0.1:{_camera.Port}/cam1/main");

    private Wire.BackchannelProbeRequest Request(string password = Secret) =>
        new() { Address = Address.ToString(), UserName = User, Password = password };

    [Fact]
    public async Task The_probe_never_sends_setup_and_never_touches_the_recording_session()
    {
        _core.Start();
        var desired = new Wire.DesiredConfiguration { Version = 1, SegmentSeconds = 2, SpaceLimitPercent = 90, GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 } };
        desired.Cameras.Add(new Wire.CameraSettings
        {
            Id = "gate",
            UserName = User,
            Password = Secret,
            Retention = new Wire.RetentionSettings { TotalDays = 30 },
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.31/cam1/main", SilenceSeconds = 20, Recorded = true } },
        });
        await _control.ApplyAsync(desired);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _sessions) == 1, Soon), "the recording session never started");
        Task? recording = _core.RunOf("gate", StreamRole.Main);

        Wire.BackchannelProbeReply reply = await _control.ProbeBackchannelAsync(Request(), CancellationToken.None);

        Assert.Equal((true, true, "PCMA", 8000, string.Empty), (reply.Answered, reply.HasBackchannel, reply.Codec, reply.AudioSampleRate, reply.Problem));
        Assert.Equal(
            [new BackchannelRequest("DESCRIBE", true, false), new BackchannelRequest("DESCRIBE", true, true)],
            _camera.Requests);
        Assert.Equal(1, _camera.Connections);
        Assert.Equal(1, Volatile.Read(ref _sessions));
        Assert.Same(recording, _core.RunOf("gate", StreamRole.Main));
        Assert.False(recording!.IsCompleted);
        Assert.Equal(Wire.StreamStatusState.Receiving, Assert.Single(_control.Status().Streams).State);
    }

    [Fact]
    public async Task Recording_sessions_and_the_probe_share_the_cores_one_record_of_the_cameras_that_offered_digest()
    {
        // One record for the process: a camera that offered Digest to one stream is never answered with Basic by another, nor by the probe.
        var seen = new List<RtspStreamOptions>();
        var control = new MediaControl(_core, new AppliedConfigurationFile(Path.Combine(_directory.Path, "probe-" + AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration)),
            _previews, () => (RetentionReport?)null, _log, TimeProvider.System, ServeStart.Clean)
        {
            Prober = (options, _) =>
            {
                seen.Add(options);
                return Task.FromResult(new BackchannelFinding(true, null, RtspEndReason.Described));
            },
        };
        await control.ProbeBackchannelAsync(Request(), CancellationToken.None);
        _core.Start();
        var desired = new Wire.DesiredConfiguration { Version = 1, SegmentSeconds = 2, SpaceLimitPercent = 90, GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 } };
        desired.Cameras.Add(new Wire.CameraSettings
        {
            Id = "gate",
            UserName = User,
            Password = Secret,
            Retention = new Wire.RetentionSettings { TotalDays = 30 },
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.31/cam1/main", SilenceSeconds = 20, Recorded = true } },
        });
        await _control.ApplyAsync(desired);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _recordingOptions) is not null, Soon), "the recording session never started");

        Assert.NotNull(_core.Services().DigestOffers);
        Assert.Same(_core.Services().DigestOffers, Volatile.Read(ref _recordingOptions)!.DigestOffers);
        Assert.Same(_core.Services().DigestOffers, _core.Services().DigestOffers);
        Assert.Same(_core.Services().DigestOffers, Assert.Single(seen).DigestOffers);
    }

    [Fact]
    public async Task A_refused_login_learns_nothing_and_is_said_without_the_login()
    {
        Wire.BackchannelProbeReply reply = await _control.ProbeBackchannelAsync(Request(password: "not-the-password"), CancellationToken.None);

        Assert.Equal((false, false, "The camera refused the login for this stream."), (reply.Answered, reply.HasBackchannel, reply.Problem));
        Assert.All(_camera.Requests, request => Assert.Equal("DESCRIBE", request.Method));
        Assert.DoesNotContain(_log.Lines, line => line.Message.Contains("not-the-password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_address_that_holds_a_login_or_is_not_rtsp_is_refused_before_anything_is_dialled()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _control.ProbeBackchannelAsync(new Wire.BackchannelProbeRequest { Address = $"rtsp://{User}:{Secret}@127.0.0.1:{_camera.Port}/cam1/main" }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => _control.ProbeBackchannelAsync(new Wire.BackchannelProbeRequest { Address = "http://127.0.0.1/" }, CancellationToken.None));

        Assert.Equal(0, _camera.Connections);
    }

    [Theory]
    [InlineData(400, "Bad Request")]
    [InlineData(501, "Not Implemented")]
    [InlineData(551, "Option not supported")]
    public async Task A_camera_that_does_not_take_the_require_header_has_answered_and_has_no_backchannel(int code, string reason)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task<string> answering = AnswerOnceAsync(listener, $"RTSP/1.0 {code} {reason}\r\nCSeq: 1\r\n\r\n");

        Wire.BackchannelProbeReply reply = await _control.ProbeBackchannelAsync(
            new Wire.BackchannelProbeRequest { Address = $"rtsp://127.0.0.1:{port}/cam1/main" }, CancellationToken.None);

        Assert.Equal((true, false, string.Empty), (reply.Answered, reply.HasBackchannel, reply.Problem));
        Assert.StartsWith("DESCRIBE ", await answering.WaitAsync(Soon), StringComparison.Ordinal);
    }

    /// <summary>Takes one connection, reads one request and answers it as given; the request's head.</summary>
    private static async Task<string> AnswerOnceAsync(TcpListener listener, string answer)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        var head = new StringBuilder();
        byte[] one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one);
            head.Append((char)one[0]);
        }

        string cseq = head.ToString().Split("\r\n").First(line => line.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase))["CSeq:".Length..].Trim();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(answer.Replace("CSeq: 1", "CSeq: " + cseq, StringComparison.Ordinal)));
        await stream.FlushAsync();
        return head.ToString();
    }

    [Fact]
    public void A_description_with_a_sendonly_audio_track_offers_a_backchannel_and_one_without_does_not()
    {
        Uri address = new("rtsp://192.0.2.31/cam1/main");
        byte[] talk = Encoding.ASCII.GetBytes(BackchannelResponder.BackchannelSdp("192.0.2.31"));
        byte[] plain = Encoding.ASCII.GetBytes(
            "v=0\r\no=- 0 0 IN IP4 192.0.2.31\r\ns=x\r\nt=0 0\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\nm=audio 0 RTP/AVP 8\r\na=rtpmap:8 PCMA/8000\r\na=recvonly\r\n");

        AudioTrackDescription? found = StreamDescription.Backchannel(talk, address);

        Assert.Equal(("PCMA", 8000), (found?.Codec, found?.ClockRate));
        Assert.Null(StreamDescription.Backchannel(plain, address));
        Assert.Null(StreamDescription.Backchannel(ReadOnlyMemory<byte>.Empty, address));
    }
}
