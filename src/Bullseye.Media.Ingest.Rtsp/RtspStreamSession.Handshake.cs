using Microsoft.Extensions.Logging;
using Rtsp;
using Rtsp.Messages;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>The request and answer exchange: OPTIONS, DESCRIBE, SETUP per track, PLAY, and the login.</summary>
internal sealed partial class RtspStreamSession
{
    /// <summary>Marks a request as a keep-alive, whose failure must not end the session.</summary>
    private static readonly object KeepAliveMarker = new();

    /// <summary>Marks the SETUP of the audio track, which may fail without ending the session.</summary>
    private static readonly object AudioSetupMarker = new();

    private const int VideoChannel = 0;
    private const int AudioChannel = 2;

    private Authentication? _authentication;
    private int _loginsInARow;
    private Uri _sessionControl;
    private string? _sessionId;
    private bool _keepAliveByGetParameter;
    private int? _sessionTimeoutSeconds;
    private TimeSpan _keepAliveInterval;

    private static string? Header(RtspMessage message, string name) =>
        message.Headers.TryGetValue(name, out string? value) ? value : null;

    /// <summary>
    /// Names the session on a request once a SETUP answer has given one, and never before: a camera that checks the header answers
    /// 454 Session Not Found to an empty or unknown one. The library writes a null Session as an empty header, so it is not set at all.
    /// </summary>
    private void NameSession(RtspRequest request)
    {
        if (_sessionId is { Length: > 0 } session)
        {
            request.Session = session;
        }
    }

    private static string MethodOf(RtspResponse response) => response.OriginalRequest?.RequestTyped.ToString() ?? "an unknown request";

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
        // Once the stream plays, only video keeps the session alive; an answer to a keep-alive must not. A backchannel receives no
        // video: every answer of the camera's keeps it alive, as every packet sent to it does.
        if (!_isPlaying || Backchannel)
        {
            _watchdog?.PacketReceived();
        }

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
                // The caller's Tracks callback is not in reach of this catch: the media receiver guards it itself.
                End(RtspEndReason.Unusable, $"the answer to {MethodOf(response)} could not be used: {error.GetType().Name}");
            }
        }
    }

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
        if (DescribeRequire is not null && request is RtspRequestDescribe)
        {
            HandleDescribeOnly(response);
            return;
        }

        if (Backchannel)
        {
            HandleBackchannel(response, request, isKeepAlive);
            return;
        }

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
                _media?.DropAudio();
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
                SendDescribe();
                break;
            case RtspRequestDescribe:
                HandleDescription(response);
                break;
            case RtspRequestSetup setup:
                HandleSetup(response, setup);
                break;
            case RtspRequestPlay:
                // From here on the watchdog listens for video only, with the stream's own timeout.
                _isPlaying = true;
                if (_options.LiveSilenceTimeout is { } live)
                {
                    _watchdog?.Restart(live);
                }
                else
                {
                    _watchdog?.Restart(_options.SilenceTimeout);
                }

                _playing.TrySetResult();
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// A 401 is a request to log in the first time, and a rejection after that. What to do is
    /// decided by <see cref="LoginPolicy"/>; a rejected login ends the session with its own
    /// reason, so nothing retries a wrong password.
    /// </summary>
    private void HandleUnauthorized(RtspResponse response, RtspRequest? request, bool isKeepAlive)
    {
        // The library keeps only the last WWW-Authenticate header; the sniffer saw them all, unless it
        // says it could not keep one or saw none. Then the library's header is all there is to go on,
        // the full offer is unknown, and the policy answers Digest but never Basic.
        IReadOnlyList<string> offered = _sniffer.Take(out bool complete);
        bool fullOfferKnown = complete && offered.Count > 0;
        if (!fullOfferKnown && Header(response, RtspHeaderNames.WWWAuthenticate) is { } seen && !offered.Contains(seen, StringComparer.Ordinal))
        {
            offered = [.. offered, seen];
        }

        // Read before this offer is noted: a camera that offered Digest before and Basic alone now is refused Basic.
        bool digestBefore = _options.DigestOffers?.OfferedBefore(_address) == true;
        if (offered.Any(LoginPolicy.IsDigest))
        {
            _options.DigestOffers?.Remember(_address);
        }

        ChallengeChoice choice = LoginPolicy.Choose(offered, fullOfferKnown, digestBefore);
        string? challenge = choice.Challenge;
        bool sentLogin = request?.Headers.ContainsKey(RtspHeaderNames.Authorization) == true;
        LoginDecision decision = LoginPolicy.Decide(_credentials is not null, challenge, sentLogin, isKeepAlive, _loginsInARow, choice.Refusal);
        if (decision.Action == LoginAction.Fail || _credentials is null || challenge is null)
        {
            End(RtspEndReason.AuthenticationFailed, decision.Reason);
            return;
        }

        if (request?.Clone() is not RtspRequest again)
        {
            End(RtspEndReason.Unusable, "the camera answered 401 to a request that was never sent");
            return;
        }

        _loginsInARow++;
        _authentication = Authentication.Create(_credentials, challenge);
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string scheme = challenge.Split(' ', 2)[0];
            IngestLog.Challenge(_logger, scheme, offered.Count);
        }

        again.ContextData = request.ContextData;
        Send(again);
    }

    /// <summary>Asks for the description; a session that only asks for one sends its <c>Require</c> header with it.</summary>
    private void SendDescribe()
    {
        var describe = new RtspRequestDescribe { RtspUri = _address };
        describe.Headers["Accept"] = "application/sdp";
        if (DescribeRequire is { } require)
        {
            describe.Headers["Require"] = require;
        }

        Send(describe);
    }

    /// <summary>
    /// The answer to the only request of a session that asks for the description alone: kept, and the session ends. 551 (Option not
    /// supported), 400 (Bad Request) and 501 (Not Implemented) are answers too: a camera that does not know the <c>Require</c> header
    /// answers one of them, so its description has none of what was asked for.
    /// </summary>
    private void HandleDescribeOnly(RtspResponse response)
    {
        if (response.ReturnCode is 551 or 400 or 501)
        {
            Description = ReadOnlyMemory<byte>.Empty;
            End(RtspEndReason.Described, $"the camera does not take the option asked for ({response.ReturnCode})");
        }
        else if (!response.IsOk)
        {
            End(RtspEndReason.Refused, $"{MethodOf(response)} answered {response.ReturnCode} {response.ReturnMessage}");
        }
        else
        {
            Description = response.Data.ToArray();
            End(RtspEndReason.Described, "described");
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
        StreamDescription description = StreamDescription.Read(response.Data, _address, contentBase);
        foreach (string skipped in description.Skipped)
        {
            IngestLog.TrackSkipped(_logger, "described", skipped);
        }

        VideoTrackDescription? video = description.Video;
        if (video is null)
        {
            End(RtspEndReason.Unusable, "the description has no H.264 or H.265 video track");
            return;
        }

        _sessionControl = description.SessionControl;
        _media = new RtspMediaReceiver(
            video,
            _options.ReceiveAudio ? description.Audio : null,
            _timelines,
            _callbacks,
            _watchdog!,
            _options.MaxFrameBytes,
            _time,
            _logger)
        {
            CameraId = _options.CameraId,
            StreamName = _options.RoleName,
            Ended = (reason, detail) => End(reason, detail),
            ReceiverReportWanted = channel => _receiverReports.Writer.TryWrite(channel),
        };
        _media.SetChannels(RtspTrackKind.Video, VideoChannel, VideoChannel + 1);
        _media.SetChannels(RtspTrackKind.Audio, AudioChannel, AudioChannel + 1);

        Send(NewSetup(video.Control, VideoChannel));
    }

    private RtspRequestSetup NewSetup(Uri control, int channel)
    {
        var setup = new RtspRequestSetup { RtspUri = control };
        NameSession(setup);
        setup.AddTransport(new RtspTransport
        {
            LowerTransport = RtspTransport.LowerTransportType.TCP,
            Interleaved = new PortCouple(channel, channel + 1),
        });
        return setup;
    }

    private void HandleSetup(RtspResponse response, RtspRequestSetup setup)
    {
        if (_media is not { } media)
        {
            return;
        }

        bool isAudio = ReferenceEquals(setup.ContextData, AudioSetupMarker);
        _sessionId = response.Session ?? _sessionId;

        // Each SETUP answer may repeat the timeout; the shortest one any of them gave is the one to beat.
        if (KeepAlive.SessionTimeoutSeconds(Header(response, RtspHeaderNames.Session)) is { } timeout
            && (_sessionTimeoutSeconds is null || timeout < _sessionTimeoutSeconds))
        {
            _sessionTimeoutSeconds = timeout;
        }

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
                media.SetChannels(
                    isAudio ? RtspTrackKind.Audio : RtspTrackKind.Video,
                    channels.First,
                    channels.IsSecondPortPresent ? channels.Second : channels.First + 1);
            }
        }

        if (!isAudio && media.Audio is { } audio)
        {
            RtspRequestSetup audioSetup = NewSetup(audio.Control, AudioChannel);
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
        if (_media is not { } media)
        {
            return;
        }

        _keepAliveInterval = KeepAlive.IntervalFor(_options.KeepAliveInterval, _sessionTimeoutSeconds ?? KeepAlive.DefaultSessionTimeoutSeconds);

        // The caller hears about the tracks before PLAY is sent, so before any frame can arrive.
        if (!media.Start())
        {
            return;
        }

        IngestLog.Playing(
            _logger,
            media.Video.Codec,
            media.Audio?.Codec ?? "none",
            media.Audio?.ClockRate ?? 0,
            _keepAliveInterval.TotalSeconds,
            _keepAliveByGetParameter ? "GET_PARAMETER" : "OPTIONS");

        var play = new RtspRequestPlay { RtspUri = _sessionControl };
        NameSession(play);

        // Some older cameras do not start without a range.
        play.Headers["Range"] = "npt=0.000-";
        Send(play);
    }
}
