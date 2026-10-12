using Bullseye.Media.Mp4;
using Microsoft.Extensions.Logging;
using Rtsp;
using Rtsp.Messages;
using Rtsp.Rtp;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>The request and answer exchange: OPTIONS, DESCRIBE, SETUP per track, PLAY, and the login.</summary>
public sealed partial class RtspStreamSession
{
    /// <summary>Marks a request as a keep-alive, whose failure must not end the session.</summary>
    private static readonly object KeepAliveMarker = new();

    /// <summary>Marks the SETUP of the audio track, which may fail without ending the session.</summary>
    private static readonly object AudioSetupMarker = new();

    /// <summary>A camera that keeps answering 401 after this many logins in a row is not going to accept one.</summary>
    private const int MaxLoginsInARow = 2;

    private const int VideoChannel = 0;
    private const int AudioChannel = 2;

    private Authentication? _authentication;
    private int _loginsInARow;
    private Uri _sessionControl;
    private string? _sessionId;
    private bool _keepAliveByGetParameter;
    private TimeSpan _keepAliveInterval;
    private StreamDescription? _description;

    private static string? Header(RtspMessage message, string name) =>
        message.Headers.TryGetValue(name, out string? value) ? value : null;

    /// <summary>Adds the login to a request once the camera has asked for one. Called under the send gate.</summary>
    private void Authorize(RtspRequest request)
    {
        if (_authentication is null || _transport is null)
        {
            return;
        }

        // The library writes the address into the request line with ToString(), so the login must use the same text.
        string address = request.RtspUri?.ToString() ?? "*";
        string value = _authentication.GetResponse(_transport.NextCommandIndex(), address, request.RequestTyped.ToString(), []);
        request.Headers[RtspHeaderNames.Authorization] = value;
    }

    private void OnMessage(object? sender, RtspChunkEventArgs e)
    {
        _watchdog?.PacketReceived();
        if (e.Message is not RtspResponse response)
        {
            return;
        }

        lock (_deliveryGate)
        {
            if (_over || _ended.Task.IsCompleted)
            {
                return;
            }

            try
            {
                HandleResponse(response);
            }
            catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException)
            {
                // A camera's answer is untrusted input; whatever it breaks ends this session, not the stream.
                End(RtspEndReason.Unusable, $"the answer to {MethodOf(response)} could not be used: {error.GetType().Name}");
            }
        }
    }

    private static string MethodOf(RtspResponse response) => response.OriginalRequest?.RequestTyped.ToString() ?? "an unknown request";

    private void HandleResponse(RtspResponse response)
    {
        RtspRequest? request = response.OriginalRequest;
        bool isKeepAlive = ReferenceEquals(request?.ContextData, KeepAliveMarker);
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string method = MethodOf(response);
            string text = response.ReturnMessage ?? string.Empty;
            IngestLog.Response(_logger, method, response.ReturnCode, text);
        }

        if (response.ReturnCode == 401)
        {
            HandleUnauthorized(response, request, isKeepAlive);
            return;
        }

        _loginsInARow = 0;
        if (!response.IsOk)
        {
            if (isKeepAlive)
            {
                // Some cameras list GET_PARAMETER and then refuse it. OPTIONS keeps a session alive as well.
                _keepAliveByGetParameter = false;
            }
            else if (request is RtspRequestSetup && ReferenceEquals(request.ContextData, AudioSetupMarker))
            {
                // Video is what matters: a camera that will not set up its audio track still records.
                IngestLog.AudioSetupRefused(_logger, response.ReturnCode);
                _audio = null;
                SendPlay();
            }
            else
            {
                End(RtspEndReason.Refused, $"{MethodOf(response)} answered {response.ReturnCode} {response.ReturnMessage}");
            }

            return;
        }

        if (isKeepAlive)
        {
            return;
        }

        switch (request)
        {
            case RtspRequestOptions:
                _keepAliveByGetParameter = RTSPHeaderUtils.ParsePublicHeader(response)
                    .Contains("GET_PARAMETER", StringComparer.OrdinalIgnoreCase);
                var describe = new RtspRequestDescribe { RtspUri = _address };
                describe.Headers["Accept"] = "application/sdp";
                Send(describe);
                break;
            case RtspRequestDescribe:
                HandleDescription(response);
                break;
            case RtspRequestSetup setup:
                HandleSetup(response, setup);
                break;
            case RtspRequestPlay:
                _playing.TrySetResult();
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// A 401 is a request to log in the first time, and a rejection after that. A rejected
    /// login ends the session with its own reason, so nothing retries a wrong password.
    /// </summary>
    private void HandleUnauthorized(RtspResponse response, RtspRequest? request, bool isKeepAlive)
    {
        string? challenge = Header(response, RtspHeaderNames.WWWAuthenticate);
        bool sentLogin = request?.Headers.ContainsKey(RtspHeaderNames.Authorization) == true;
        bool stale = challenge?.Contains("stale=true", StringComparison.OrdinalIgnoreCase) == true
            || challenge?.Contains("stale=\"true\"", StringComparison.OrdinalIgnoreCase) == true;

        if (_credentials is null)
        {
            End(RtspEndReason.AuthenticationFailed, "the camera asks for a login and none is configured");
        }
        else if ((sentLogin && !stale && !isKeepAlive) || ++_loginsInARow > MaxLoginsInARow)
        {
            // Cameras replace the nonce now and then, which makes a keep-alive or a stale login fail once: that is not a wrong password.
            End(RtspEndReason.AuthenticationFailed, "the camera rejected the user name or password");
        }
        else if (challenge is null || request is null)
        {
            End(RtspEndReason.AuthenticationFailed, "the camera answered 401 without saying how to log in");
        }
        else
        {
            _authentication = Authentication.Create(_credentials, challenge);
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                string scheme = challenge.Split(' ', 2)[0];
                IngestLog.Challenge(_logger, scheme);
            }
            if (request.Clone() is RtspRequest again)
            {
                again.ContextData = request.ContextData;
                Send(again);
            }
        }
    }

    private void HandleDescription(RtspResponse response)
    {
        if (response.Data.IsEmpty)
        {
            End(RtspEndReason.Unusable, "the camera sent an empty description");
            return;
        }

        string? contentBase = Header(response, "Content-Base") ?? Header(response, "Content-Location");
        _description = StreamDescription.Read(response.Data, _address, contentBase);
        foreach (string skipped in _description.Skipped)
        {
            IngestLog.TrackSkipped(_logger, "described", skipped);
        }

        VideoTrackDescription? video = _description.Video;
        if (video is null)
        {
            End(RtspEndReason.Unusable, "the description has no H.264 or H.265 video track");
            return;
        }

        _sessionControl = _description.SessionControl;
        _video = new VideoTrack(
            video,
            video.Codec == VideoCodec.H264 ? new H264Payload() : new H265Payload(video.HasDecodingOrderNumbers),
            new VideoAccessUnitBuilder(video.Codec, _timelines.Video, video.ParameterSets))
        {
            DataChannel = VideoChannel,
            ControlChannel = VideoChannel + 1,
        };

        AudioTrackDescription? audio = _options.ReceiveAudio ? _description.Audio : null;
        if (audio is not null)
        {
            _audio = new AudioTrack(audio, _timelines.Audio(audio.ClockRate))
            {
                DataChannel = AudioChannel,
                ControlChannel = AudioChannel + 1,
            };
        }

        Send(NewSetup(video.Control, VideoChannel));
    }

    private RtspRequestSetup NewSetup(Uri control, int channel)
    {
        var setup = new RtspRequestSetup { RtspUri = control, Session = _sessionId };
        setup.AddTransport(new RtspTransport
        {
            LowerTransport = RtspTransport.LowerTransportType.TCP,
            Interleaved = new PortCouple(channel, channel + 1),
        });
        return setup;
    }

    private void HandleSetup(RtspResponse response, RtspRequestSetup setup)
    {
        bool isAudio = ReferenceEquals(setup.ContextData, AudioSetupMarker);
        Track? track = isAudio ? _audio : _video;
        if (track is null)
        {
            return;
        }

        _sessionId = response.Session ?? _sessionId;
        _keepAliveInterval = KeepAlive.IntervalFor(_options.KeepAliveInterval, response.Timeout);

        string? transportText = Header(response, RtspHeaderNames.Transport);
        if (transportText is not null)
        {
            RtspTransport transport = RtspTransport.Parse(transportText);
            if (transport.LowerTransport != RtspTransport.LowerTransportType.TCP)
            {
                End(RtspEndReason.Unusable, "the camera did not accept RTP over the RTSP connection");
                return;
            }

            // Some cameras pick their own channel numbers and say so in the answer.
            if (transport.Interleaved is { } channels)
            {
                track.DataChannel = channels.First;
                track.ControlChannel = channels.IsSecondPortPresent ? channels.Second : channels.First + 1;
            }
        }

        if (!isAudio && _audio is not null)
        {
            RtspRequestSetup audioSetup = NewSetup(_audio.Description.Control, AudioChannel);
            audioSetup.ContextData = AudioSetupMarker;
            Send(audioSetup);
        }
        else
        {
            SendPlay();
        }
    }

    private void SendPlay()
    {
        VideoTrackDescription video = _video!.Description;
        AudioTrackDescription? audio = _audio?.Description;
        if (_keepAliveInterval <= TimeSpan.Zero)
        {
            _keepAliveInterval = _options.KeepAliveInterval;
        }

        IngestLog.Playing(
            _logger,
            video.Codec,
            audio?.Codec ?? "none",
            audio?.ClockRate ?? 0,
            _keepAliveInterval.TotalSeconds,
            _keepAliveByGetParameter ? "GET_PARAMETER" : "OPTIONS");
        _callbacks.Tracks(new RtspStreamTracks(
            video.Codec,
            audio is null ? null : new RtspAudioTrack(audio.Codec, audio.ClockRate, Convert.FromHexString(audio.AacConfiguration))));

        var play = new RtspRequestPlay { RtspUri = _sessionControl, Session = _sessionId };

        // Some older cameras do not start without a range.
        play.Headers["Range"] = "npt=0.000-";
        Send(play);
    }
}
