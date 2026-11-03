using Rtsp;
using Rtsp.Messages;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The backchannel mode (Phase 1e, talk; D14): DESCRIBE, SETUP of the camera's <c>sendonly</c> audio track alone and PLAY, each with
/// the backchannel's <c>Require</c> header, then RTP sent on the RTSP connection. The login, the dial rule, the keep-alives and the
/// goodbye are the recording session's own.
/// </summary>
internal sealed partial class RtspStreamSession
{
    /// <summary>The channel the backchannel's RTP is sent on, unless the camera names another in its SETUP answer.</summary>
    private const int BackchannelChannel = 0;

    private AudioTrackDescription? _backchannelTrack;
    private int _backchannelChannel = BackchannelChannel;

    /// <summary>
    /// True: the session is a backchannel. It asks for the description with <see cref="RtspDescribeProbe.BackchannelRequire"/>, sets up
    /// the backchannel alone, plays, and then only sends (<see cref="SendBackchannel"/>). It receives nothing but answers, and they keep
    /// it alive, with the packets it sends; <see cref="RtspStreamOptions.SilenceTimeout"/> without either ends it.
    /// </summary>
    internal bool Backchannel { get; init; }

    /// <summary>The backchannel the camera described; null until the description came, and for every other session.</summary>
    internal AudioTrackDescription? BackchannelTrack => _backchannelTrack;

    /// <summary>Completes when the camera answered PLAY: from then on <see cref="SendBackchannel"/> reaches it.</summary>
    internal Task Playing => _playing.Task;

    /// <summary>Completes when the session has ended, with why; it ends before <see cref="RunAsync"/> returns.</summary>
    internal Task<RtspSessionEnd> Ended => _ended.Task;

    /// <summary>
    /// Sends one RTP packet on the backchannel. False when it could not be sent: the session is not playing, or is over (it then
    /// ends with <see cref="RtspEndReason.ClosedByCamera"/>). Blocks for as long as the connection takes the bytes, no longer than
    /// its send timeout (the handshake timeout).
    /// </summary>
    internal bool SendBackchannel(byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (!Backchannel || !_isPlaying || _over || _ended.Task.IsCompleted)
        {
            return false;
        }

        lock (_sendGate)
        {
            if (_listener is not { } listener)
            {
                return false;
            }

            try
            {
                listener.SendData(_backchannelChannel, packet);
            }
#pragma warning disable CA1031 // The library throws a bare System.Exception when the connection is gone; nothing it throws may escape.
            catch (Exception error)
#pragma warning restore CA1031
            {
                LogHelperFailed(error);
                End(RtspEndReason.ClosedByCamera, $"sending to the backchannel failed: {error.GetType().Name}");
                return false;
            }
        }

        _watchdog?.PacketReceived();
        return true;
    }

    /// <summary>Puts the backchannel's <c>Require</c> header on every request of a backchannel session.</summary>
    private void MarkBackchannel(RtspRequest request)
    {
        if (Backchannel)
        {
            request.Headers["Require"] = RtspDescribeProbe.BackchannelRequire;
        }
    }

    /// <summary>An answer of a backchannel session: the description, the SETUP of its one track, and PLAY.</summary>
    private void HandleBackchannel(RtspResponse response, RtspRequest? request, bool isKeepAlive)
    {
        if (isKeepAlive)
        {
            // A camera that refuses GET_PARAMETER is kept alive by OPTIONS; any answer keeps the session alive.
            _keepAliveByGetParameter &= response.IsOk;
            return;
        }

        if (!response.IsOk)
        {
            End(RtspEndReason.Refused, $"{MethodOf(response)} answered {response.ReturnCode} {response.ReturnMessage}");
            return;
        }

        switch (request)
        {
            case RtspRequestDescribe:
                HandleBackchannelDescription(response);
                break;
            case RtspRequestSetup:
                HandleBackchannelSetup(response);
                break;
            case RtspRequestPlay:
                // Nothing comes back on a backchannel: from here the camera's answers and the packets sent keep it alive.
                _isPlaying = true;
                _watchdog?.Restart(_options.SilenceTimeout);
                _playing.TrySetResult();
                break;
            default:
                break;
        }
    }

    private void HandleBackchannelDescription(RtspResponse response)
    {
        if (response.Data.IsEmpty)
        {
            End(RtspEndReason.Unusable, "the camera sent an empty description");
            return;
        }

        // The session's address as a recording session finds it (the request, Content-Base, an absolute session control); the
        // backchannel's control is resolved against it as every track's is.
        string? contentBase = Header(response, "Content-Base") ?? Header(response, "Content-Location");
        Uri sessionControl = StreamDescription.Read(response.Data, _address, contentBase).SessionControl;
        if (StreamDescription.Backchannel(response.Data, sessionControl, _options.BackchannelCodec) is not { } track)
        {
            End(RtspEndReason.Unusable, "the description has no backchannel");
            return;
        }

        _backchannelTrack = track;
        _sessionControl = sessionControl;
        var setup = new RtspRequestSetup { RtspUri = track.Control };
        setup.AddTransport(new RtspTransport
        {
            LowerTransport = RtspTransport.LowerTransportType.TCP,
            Interleaved = new PortCouple(BackchannelChannel, BackchannelChannel + 1),
        });
        Send(setup);
    }

    private void HandleBackchannelSetup(RtspResponse response)
    {
        _sessionId = response.Session ?? _sessionId;
        if (KeepAlive.SessionTimeoutSeconds(Header(response, RtspHeaderNames.Session)) is { } timeout)
        {
            _sessionTimeoutSeconds = timeout;
        }

        if (Header(response, RtspHeaderNames.Transport) is { } transportText)
        {
            RtspTransport transport = RtspTransport.Parse(transportText);
            if (transport.LowerTransport != RtspTransport.LowerTransportType.TCP)
            {
                End(RtspEndReason.Unusable, "the camera did not accept RTP over the RTSP connection");
                return;
            }

            // A camera may pick its own channel and say so in the answer.
            if (transport.Interleaved is { } channels)
            {
                _backchannelChannel = channels.First;
            }
        }

        _keepAliveInterval = KeepAlive.IntervalFor(_options.KeepAliveInterval, _sessionTimeoutSeconds ?? KeepAlive.DefaultSessionTimeoutSeconds);
        var play = new RtspRequestPlay { RtspUri = _sessionControl, Session = _sessionId };
        play.Headers["Range"] = "npt=0.000-";
        Send(play);
    }
}
