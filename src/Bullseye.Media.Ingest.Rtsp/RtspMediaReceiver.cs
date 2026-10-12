using System.Buffers;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;
using Rtsp.Rtcp;
using Rtsp.Rtp;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The receive path of one session, apart from the socket: interleaved packets in,
/// frames and sender reports out to the caller's callbacks. One instance per session,
/// used from one thread at a time.
/// What it guarantees to the caller: <see cref="RtspStreamCallbacks.Tracks"/> is raised
/// by <see cref="Start"/> before anything else, and video then begins with a keyframe.
/// What it guards against, because packets are untrusted input: a frame that never
/// ends (<see cref="FrameAssemblyGuard"/>), fragments that belong to no unit or to one
/// that never ends (<see cref="FragmentTracker"/>), aggregation packets that do not add
/// up (<see cref="RtpPayloadCheck"/>), and anything else malformed, which is dropped.
/// An exception from one of the caller's callbacks is not a malformed packet: it ends
/// the session with <see cref="RtspEndReason.SinkFailed"/>.
/// </summary>
public sealed class RtspMediaReceiver : IDisposable
{
    private const int SenderReportType = 200;
    private const int GoodbyeType = 203;
    private const int SenderReportLength = 28;
    private const int RtpHeaderLength = 12;

    /// <summary>The first abandoned frame is logged, then every this many, so a broken camera cannot flood the log.</summary>
    private const int AbandonedFramesPerLogLine = 250;

    private static readonly TimeSpan DriftWorthLogging = TimeSpan.FromSeconds(1);

    private readonly RtspStreamTimelines _timelines;
    private readonly RtspStreamCallbacks _callbacks;
    private readonly SessionWatchdog _watchdog;
    private readonly int _maxFrameBytes;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly MemoryPool<byte>? _pool;
    private readonly long _createdAt;
    private readonly FrameAssemblyGuard _guard;
    private readonly FragmentTracker _fragments;
    private readonly VideoAccessUnitBuilder _builder;

    private IPayloadProcessor _depacketizer;
    private AacDepacketizer? _aac;
    private StreamTimeline? _audioTimeline;
    private int _videoData;
    private int _videoControl = 1;
    private int _audioData = 2;
    private int _audioControl = 3;
    private long _audioFrames;
    private long _videoFrames;
    private long _framesBeforeKeyframe;
    private bool _started;
    private bool _failed;
    private bool _disposed;
    private bool _sawKeyframe;
    private bool _drifting;
    private bool _warnedAboutParameterSets;

    /// <param name="video">The video track the camera described.</param>
    /// <param name="audio">The audio track to receive, or null for none.</param>
    /// <param name="timelines">The stream's timelines, already restarted for this session.</param>
    /// <param name="callbacks">Where frames and reports go.</param>
    /// <param name="watchdog">Told about every video frame delivered to the caller, and about nothing else.</param>
    /// <param name="maxFrameBytes">The most payload bytes one frame may collect before it is thrown away.</param>
    /// <param name="time">The clock, for the log.</param>
    /// <param name="logger">The stream's logger; the caller has opened the camera scope.</param>
    /// <param name="pool">Where the library's depacketizers rent buffers; the shared pool when null.</param>
    public RtspMediaReceiver(
        VideoTrackDescription video,
        AudioTrackDescription? audio,
        RtspStreamTimelines timelines,
        RtspStreamCallbacks callbacks,
        SessionWatchdog watchdog,
        int maxFrameBytes,
        TimeProvider time,
        ILogger logger,
        MemoryPool<byte>? pool = null)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(timelines);
        ArgumentNullException.ThrowIfNull(callbacks);
        ArgumentNullException.ThrowIfNull(watchdog);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        Video = video;
        Audio = audio;
        _timelines = timelines;
        _callbacks = callbacks;
        _watchdog = watchdog;
        _maxFrameBytes = maxFrameBytes;
        _time = time;
        _logger = logger;
        _pool = pool;
        _createdAt = time.GetTimestamp();
        _guard = new FrameAssemblyGuard(maxFrameBytes);
        _fragments = new FragmentTracker(video.Codec, maxFrameBytes);
        _builder = new VideoAccessUnitBuilder(video.Codec, timelines.Video, video.ParameterSets);
        _depacketizer = NewDepacketizer();
    }

    /// <summary>Called when the session must end: a goodbye from the camera, or a callback of the caller's that threw.</summary>
    public Action<RtspEndReason, string> Ended { get; init; } = static (_, _) => { };

    /// <summary>
    /// Called with a control channel when a sender report arrived on it and a receiver report
    /// should go back. The receiver never sends anything itself, so it never blocks on the socket.
    /// </summary>
    public Action<int> ReceiverReportWanted { get; init; } = static _ => { };

    public VideoTrackDescription Video { get; }

    /// <summary>The audio track being received; null when the camera has none or it was dropped.</summary>
    public AudioTrackDescription? Audio { get; private set; }

    /// <summary>Video access units delivered to the caller. May be read from any thread.</summary>
    public long VideoFrames => Interlocked.Read(ref _videoFrames);

    /// <summary>Frames dropped because they came before the session's first keyframe. May be read from any thread.</summary>
    public long FramesBeforeKeyframe => Interlocked.Read(ref _framesBeforeKeyframe);

    /// <summary>Middle and end fragments dropped because no start fragment was open for them.</summary>
    public long OrphanFragments { get; private set; }

    /// <summary>The bytes of the fragmented unit being collected: a bound on what the library's fragment buffer holds.</summary>
    public long OpenFragmentBytes => _fragments.OpenBytes;

    /// <summary>Frames in progress that were thrown away: too large, never ended, or hit by a malformed packet.</summary>
    public long AbandonedFrames { get; private set; }

    /// <summary>Sets the interleaved channels of a track. A camera may choose its own in its SETUP answer.</summary>
    public void SetChannels(RtspTrackKind track, int data, int control)
    {
        if (track == RtspTrackKind.Video)
        {
            _videoData = data;
            _videoControl = control;
        }
        else
        {
            _audioData = data;
            _audioControl = control;
        }
    }

    /// <summary>Gives up the audio track, for a camera that refuses to set it up.</summary>
    public void DropAudio() => Audio = null;

    /// <summary>
    /// Tells the caller which tracks are coming, and lets packets through from then on.
    /// Returns false when the caller's callback threw; the session has then been ended.
    /// </summary>
    public bool Start()
    {
        if (_started || _failed)
        {
            return !_failed;
        }

        if (Audio is { } audio)
        {
            _aac = audio.Codec == "AAC" ? new AacDepacketizer() : null;
            _audioTimeline = _timelines.Audio(audio.ClockRate);
        }

        var tracks = new RtspStreamTracks(
            Video.Codec,
            Audio is null ? null : new RtspAudioTrack(Audio.Codec, Audio.ClockRate, Convert.FromHexString(Audio.AacConfiguration)));
        _started = Deliver(_callbacks.Tracks, tracks, nameof(RtspStreamCallbacks.Tracks));
        return _started;
    }

    /// <summary>Takes one interleaved packet. Never throws, whatever the packet holds.</summary>
    public void Receive(int channel, ReadOnlySpan<byte> packet)
    {
        if (!_started || _failed || _disposed || packet.IsEmpty)
        {
            return;
        }

        try
        {
            if (channel == _videoData)
            {
                ReceiveVideo(packet);
            }
            else if (Audio is not null && channel == _audioData)
            {
                ReceiveAudio(Audio, packet);
            }
            else if (channel == _videoControl)
            {
                ReceiveControl(RtspTrackKind.Video, channel, packet);
            }
            else if (Audio is not null && channel == _audioControl)
            {
                ReceiveControl(RtspTrackKind.Audio, channel, packet);
            }
        }
        catch (Exception error) when (IsParseError(error))
        {
            // Only parsing can end up here: the caller's callbacks are guarded one by one in Deliver,
            // which catches everything they throw, so their failures are never taken for a bad packet.
            IngestLog.MalformedPacket(_logger, "interleaved", packet.Length);
        }
    }

    /// <summary>Returns the pooled buffers of a frame that was still being collected.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            Drain(_depacketizer);
        }
    }

    private static bool IsParseError(Exception error) =>
        error is IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException or OverflowException;

    private IPayloadProcessor NewDepacketizer() =>
        Video.Codec == VideoCodec.H264
            ? new H264Payload(null, _pool)
            : new H265Payload(Video.HasDecodingOrderNumbers, null, _pool);

    private bool IsUsable(RtpPacket packet, int length, int payloadType, string kind)
    {
        if (length < RtpHeaderLength || !packet.IsWellFormed)
        {
            IngestLog.MalformedPacket(_logger, kind, length);
            return false;
        }

        // Anything else on the channel (a second payload type, comfort noise) is not for this track.
        return packet.PayloadType == payloadType;
    }

    private void ReceiveVideo(ReadOnlySpan<byte> data)
    {
        var packet = new RtpPacket(data);
        if (!IsUsable(packet, data.Length, Video.PayloadType, "video RTP"))
        {
            return;
        }

        uint timestamp = packet.Timestamp;
        ReadOnlySpan<byte> payload = packet.Payload;
        if (!RtpPayloadCheck.IsWellFormed(Video.Codec, payload, Video.HasDecodingOrderNumbers))
        {
            // The library must not see it: it would put a pooled buffer it never filled into the frame.
            Abandon("a malformed packet");
            _guard.Reset();
            return;
        }

        // Fragments first: one without a start must never reach the library, whose fragment buffer
        // is emptied by a start fragment and by nothing else.
        FragmentVerdict fragment = _fragments.Check(payload);
        if (fragment == FragmentVerdict.Orphan)
        {
            DropOrphan();
            return;
        }

        if (fragment == FragmentVerdict.TooLarge)
        {
            Abandon($"a fragmented unit larger than {_maxFrameBytes} bytes");
            _guard.Reset();
            return;
        }

        switch (_guard.Add(timestamp, payload.Length))
        {
            case FrameProgress.TooLarge:
                Abandon($"larger than {_maxFrameBytes} bytes without the marker that ends a frame");
                _guard.Reset();
                return;
            case FrameProgress.TimestampChanged:
                // The packets collected so far are thrown away; this packet starts the next frame,
                // and the guard already holds it as that frame's first.
                Abandon("a new timestamp without the marker that ends a frame");

                // Throwing them away closed the open unit. A start fragment opens the next one; a
                // middle or end fragment has lost its start and must not go into the new depacketizer.
                if (fragment == FragmentVerdict.Accept && _fragments.Check(payload) != FragmentVerdict.Accept)
                {
                    _guard.Reset();
                    DropOrphan();
                    return;
                }

                break;
            default:
                break;
        }

        List<ReadOnlyMemory<byte>> nalUnits;
        BuiltAccessUnit? built;
        try
        {
            // The library collects NAL units until the packet with the marker bit, which ends the frame.
            using RawMediaFrame frame = _depacketizer.ProcessPacket(packet);
            nalUnits = [.. frame.Data];
            if (nalUnits.Count == 0)
            {
                if (packet.IsMarker)
                {
                    // On a marker the library hands over every unit it holds. It held none, so no frame
                    // is in progress: the packet was of a kind it ignores, or a fragment of a unit that
                    // is still open, and that unit's bytes are counted by the fragment tracker, which
                    // no marker and no frame starts over.
                    _guard.Reset();
                }

                return;
            }

            // The frame is over, and so is any fragmented unit that did not end inside it.
            _guard.Completed();
            _fragments.Close();

            // The builder copies, so the pooled buffers can go back as soon as it returns.
            built = _builder.Build(nalUnits, timestamp);
        }
        catch (Exception error) when (IsParseError(error))
        {
            Abandon("a packet the depacketizer could not read");
            _guard.Reset();
            return;
        }

        if (built is { } unit)
        {
            DeliverVideo(unit, timestamp);
        }
    }

    private void DeliverVideo(BuiltAccessUnit unit, uint rtpTimestamp)
    {
        if (!_sawKeyframe)
        {
            if (!unit.Unit.IsKeyframe)
            {
                // Nothing can be decoded before a keyframe, and a consumer starting a new file needs one first.
                Interlocked.Increment(ref _framesBeforeKeyframe);
                return;
            }

            _sawKeyframe = true;
            if (_logger.IsEnabled(LogLevel.Information))
            {
                long milliseconds = (long)_time.GetElapsedTime(_createdAt).TotalMilliseconds;
                IngestLog.FirstKeyframe(_logger, milliseconds);
            }

            IngestLog.FramesBeforeKeyframe(_logger, FramesBeforeKeyframe);
        }
        else if (unit.Sample.Jumped)
        {
            IngestLog.TimelineJumped(_logger, RtspTrackKind.Video, unit.Sample.Drift.TotalMilliseconds, rtpTimestamp);
        }

        // A camera that sends faster or slower than its own timestamps say pulls the timeline away from
        // the clock. The timeline does not correct that; it is logged when it starts and when it is over.
        bool drifting = unit.Sample.Drift.Duration() > DriftWorthLogging;
        if (drifting != _drifting)
        {
            _drifting = drifting;
            IngestLog.Drift(_logger, drifting ? "has moved" : "is back to", unit.Sample.Drift.TotalMilliseconds);
        }

        if (unit.MissingParameterSets && !_warnedAboutParameterSets)
        {
            _warnedAboutParameterSets = true;
            IngestLog.MissingParameterSets(_logger);
        }

        // A frame the caller can use: that, and nothing else, keeps the session alive. Frames dropped
        // while waiting for a keyframe do not, so a stream that never sends one ends with a timeout.
        _watchdog.PacketReceived();
        Interlocked.Increment(ref _videoFrames);
        Deliver(_callbacks.Video, unit.Unit, nameof(RtspStreamCallbacks.Video));
    }

    private void ReceiveAudio(AudioTrackDescription description, ReadOnlySpan<byte> data)
    {
        var packet = new RtpPacket(data);
        if (_audioTimeline is not { } timeline || !IsUsable(packet, data.Length, description.PayloadType, "audio RTP"))
        {
            return;
        }

        // G.711 is the payload as it is: one packet, one frame. AAC packets hold whole frames or a piece of one.
        IReadOnlyList<byte[]> frames = _aac is { } aac
            ? aac.Read(packet.Payload, packet.IsMarker)
            : packet.PayloadSize > 0 ? [packet.Payload.ToArray()] : [];
        uint rtpTimestamp = packet.Timestamp;
        foreach (byte[] payload in frames)
        {
            TimelineSample sample = timeline.Map(rtpTimestamp);
            if (sample.Jumped && _audioFrames > 0)
            {
                IngestLog.TimelineJumped(_logger, RtspTrackKind.Audio, sample.Drift.TotalMilliseconds, rtpTimestamp);
            }

            _audioFrames++;
            if (!Deliver(_callbacks.Audio, new AudioFrame(sample.Time, description.Codec, description.ClockRate, payload), nameof(RtspStreamCallbacks.Audio)))
            {
                return;
            }

            // The timestamp is that of the packet's first frame; each further one is a frame length later.
            rtpTimestamp = unchecked(rtpTimestamp + (uint)StreamDescription.AacFrameTicks);
        }
    }

    private void ReceiveControl(RtspTrackKind kind, int channel, ReadOnlySpan<byte> data)
    {
        // One RTCP packet usually holds several: a sender report followed by a source description.
        ReadOnlySpan<byte> rest = data;
        while (rest.Length >= 4)
        {
            var packet = new RtcpPacket(rest);
            int length = (packet.Length + 1) * 4;
            if (!packet.IsWellFormed || length > rest.Length)
            {
                IngestLog.MalformedPacket(_logger, "RTCP", data.Length);
                return;
            }

            if (packet.PacketType == SenderReportType && length >= SenderReportLength)
            {
                var report = new RtcpSenderReport(
                    kind,
                    new DateTimeOffset(DateTime.SpecifyKind(packet.SenderReport.Clock, DateTimeKind.Utc)),
                    packet.SenderReport.RtpTimestamp);
                IngestLog.SenderReport(_logger, kind, report.NtpTime, report.RtpTimestamp);
                if (!Deliver(_callbacks.SenderReport, report, nameof(RtspStreamCallbacks.SenderReport)))
                {
                    return;
                }

                ReceiverReportWanted(channel);
            }
            else if (packet.PacketType == GoodbyeType)
            {
                _failed = true;
                Ended(RtspEndReason.ClosedByCamera, "the camera said goodbye");
                return;
            }

            rest = rest[length..];
        }
    }

    /// <summary>
    /// Calls one of the caller's callbacks. Whatever it throws is the caller's failure, not
    /// a bad packet: it is logged with the exception and ends the session, naming the callback.
    /// </summary>
    private bool Deliver<T>(Action<T> sink, T item, string name)
    {
        try
        {
            sink(item);
            return true;
        }
#pragma warning disable CA1031 // Any exception from the caller's code must end the session cleanly instead of killing the reader thread.
        catch (Exception error)
#pragma warning restore CA1031
        {
            _failed = true;
            IngestLog.SinkFailed(_logger, error, name);
            Ended(RtspEndReason.SinkFailed, $"the {name} callback threw {error.GetType().Name}");
            return false;
        }
    }

    /// <summary>Counts a fragment that was not handed to the library, and says so without flooding the log.</summary>
    private void DropOrphan()
    {
        OrphanFragments++;
        IngestLog.OrphanFragment(_logger, OrphanFragments);
        if (OrphanFragments == 1 || OrphanFragments % AbandonedFramesPerLogLine == 0)
        {
            IngestLog.OrphanFragments(_logger, OrphanFragments);
        }
    }

    /// <summary>Throws away the frame being collected and starts the depacketizer afresh.</summary>
    private void Abandon(string why)
    {
        AbandonedFrames++;
        if (AbandonedFrames == 1 || AbandonedFrames % AbandonedFramesPerLogLine == 0)
        {
            IngestLog.FrameAbandoned(_logger, why, AbandonedFrames);
        }

        Drain(_depacketizer);
        _depacketizer = NewDepacketizer();
        _fragments.Close();
    }

    /// <summary>
    /// Makes a depacketizer hand over what it holds, so its pooled buffers go back. The
    /// library offers no way to ask; a packet with the marker bit and a one-unit payload
    /// makes it end the frame, and disposing that frame returns every buffer.
    /// </summary>
    private void Drain(IPayloadProcessor depacketizer)
    {
        Span<byte> packet = stackalloc byte[RtpHeaderLength + 2];
        packet.Clear();
        packet[0] = 0x80;
        packet[1] = (byte)(0x80 | Video.PayloadType);
        if (Video.Codec == VideoCodec.H264)
        {
            // One byte: a unit of type 1 with nothing in it.
            packet[RtpHeaderLength] = 0x01;
            packet = packet[..(RtpHeaderLength + 1)];
        }
        else
        {
            packet[RtpHeaderLength] = 0x02;
            packet[RtpHeaderLength + 1] = 0x01;
        }

        try
        {
            depacketizer.ProcessPacket(new RtpPacket(packet)).Dispose();
        }
        catch (Exception error) when (IsParseError(error))
        {
            // Nothing more can be done for this one; its buffers are left to the garbage collector.
        }
    }
}
