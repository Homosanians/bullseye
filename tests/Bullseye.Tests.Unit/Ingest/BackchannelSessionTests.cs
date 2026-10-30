using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Bullseye.Media.Domain;
using Bullseye.Media.Host.Talk;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Host;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// The ONVIF backchannel session (Phase 1e, Task 18; D14) against the simulator's talk camera on the loopback interface: its own RTSP
/// session with the backchannel's Require header, the digest login, the sendonly track alone, and RTP over the RTSP connection.
/// </summary>
public sealed class BackchannelSessionTests : IAsyncLifetime, IAsyncDisposable
{
    private const string User = "viewer";
    private const string Password = "sim-password";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly RecordedLog _log = new();
    private TcpListener _recording = null!;
    private BackchannelResponder _camera = null!;
    private int _recordingConnections;

    public Task InitializeAsync()
    {
        // What the talk camera passes every session without the header on to: the recording session's server.
        _recording = new TcpListener(IPAddress.Loopback, 0);
        _recording.Start();
        _ = CountAsync();
        _camera = new BackchannelResponder(User, Password, "127.0.0.1", ((IPEndPoint)_recording.LocalEndpoint).Port);
        _camera.Start(IPAddress.Loopback, 0);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _camera.DisposeAsync();
        _recording.Dispose();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private async Task CountAsync()
    {
        try
        {
            while (true)
            {
                using TcpClient client = await _recording.AcceptTcpClientAsync();
                Interlocked.Increment(ref _recordingConnections);
            }
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            // The test is over.
        }
    }

    private RtspStreamOptions Options(string password = Password) => new()
    {
        CameraId = "talk",
        Role = StreamRole.Main,
        Address = new Uri($"rtsp://127.0.0.1:{_camera.Port}/cam1/main"),
        UserName = User,
        Password = password,
        ReceiveAudio = false,
    };

    [Fact]
    public async Task The_backchannel_is_its_own_rtsp_session_and_the_recording_session_sees_no_request()
    {
        BackchannelSession session = await BackchannelSession.OpenAsync(Options(), TimeProvider.System, _log, CancellationToken.None);
        await session.SendAsync(new byte[160], CancellationToken.None);
        await session.DisposeAsync();

        Assert.True(SpinWait.SpinUntil(() => _camera.Requests.Any(request => request.Method == "TEARDOWN"), Soon), "no TEARDOWN came");
        IReadOnlyList<BackchannelRequest> requests = _camera.Requests;
        Assert.Equal(1, _camera.Connections);
        Assert.Equal(0, Volatile.Read(ref _recordingConnections));
        Assert.All(requests, request => Assert.True(request.AsksBackchannel, $"{request.Method} came without the backchannel's header"));
        Assert.DoesNotContain(requests, request => request.Method == "OPTIONS");
        Assert.Single(requests, request => request.Method == "SETUP" && request.LoggedIn);
        Assert.Single(requests, request => request.Method == "PLAY" && request.LoggedIn);
        Assert.Equal(("PCMA", 8, 8000), (session.Track.Codec, session.Track.PayloadType, session.Track.ClockRate));
    }

    [Fact]
    public async Task A_tone_sent_on_the_backchannel_reaches_the_speaker_at_one_kilohertz()
    {
        var encoder = new TalkEncoder("PCMA", 8000);
        BackchannelSession session = await BackchannelSession.OpenAsync(Options(), TimeProvider.System, _log, CancellationToken.None);
        long sent = 0;
        await using (session)
        {
            foreach (byte[] frame in TalkTone.Frames(50))
            {
                byte[] encoded = encoder.Encode(frame);
                sent += encoded.Length;
                await session.SendAsync(encoded, CancellationToken.None);
            }

            Assert.True(SpinWait.SpinUntil(() => _camera.Speaker.Read().Samples == sent, Soon), "the tone did not arrive");
        }

        Assert.InRange(_camera.Speaker.Read().Power1k, 0.8 * TalkTone.Power, 1.2 * TalkTone.Power);
        Assert.Equal(50, _camera.Speaker.Read().Packets);
    }

    [Fact]
    public async Task A_wrong_login_opens_nothing_and_names_no_login()
    {
        BackchannelUnavailableException refused = await Assert.ThrowsAsync<BackchannelUnavailableException>(
            () => BackchannelSession.OpenAsync(Options("not-the-password"), TimeProvider.System, _log, CancellationToken.None));

        Assert.Equal(RtspEndReason.AuthenticationFailed, refused.Reason);
        Assert.DoesNotContain(_camera.Requests, request => request.Method == "SETUP");
        Assert.All(_log.Lines, line =>
        {
            Assert.DoesNotContain(User, line.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("not-the-password", line.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Each_packet_is_rtp_of_the_tracks_payload_type_with_the_marker_on_the_first_and_the_clock_moving_by_its_samples()
    {
        BackchannelSession session = await BackchannelSession.OpenAsync(Options(), TimeProvider.System, _log, CancellationToken.None);
        await using (session)
        {
            byte[] first = session.Packet(new byte[160]);
            byte[] second = session.Packet(new byte[160]);

            Assert.Equal((0x80, 0x80 | 8, 0x80, 8), (first[0], first[1], second[0], second[1]));
            Assert.Equal(1, (ushort)(BinaryPrimitives.ReadUInt16BigEndian(second.AsSpan(2)) - BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(2))));
            Assert.Equal(160u, BinaryPrimitives.ReadUInt32BigEndian(second.AsSpan(4)) - BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(4)));
            Assert.Equal(BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(8)), BinaryPrimitives.ReadUInt32BigEndian(second.AsSpan(8)));
        }
    }
}
