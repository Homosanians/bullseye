using System.Globalization;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;
using Rtsp.Rtcp;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The receive path of one session, apart from the socket: interleaved packets in,
/// frames and sender reports out to the caller's callbacks. One instance per session,
/// used from one thread at a time.
/// What it guarantees to the caller: <see cref="RtspStreamCallbacks.Tracks"/> is raised
/// by <see cref="Start"/> before anything else, and video then begins with a keyframe.
/// Packets are untrusted input. Video is put together by the driver's own depacketizers
/// (<see cref="VideoDepacketizer"/>), which hold no more than <c>maxFrameBytes</c> for a
/// frame in progress and hand a frame over whole or not at all; what they throw away is
/// counted here and logged without flooding the log. A packet whose RTP header does not
/// fit it (<see cref="RtpHeader"/>) is dropped before anything reads it.
/// An exception from one of the caller's callbacks is not a malformed packet: it ends
/// the session with <see cref="RtspEndReason.SinkFailed"/>.
/// </summary>
public sealed class RtspMediaReceiver : IDisposable
{
    private const int SenderReportType = 200;
    private const int GoodbyeType = 203;
    private const int SenderReportLength = 28;

    /// <summary>The first of a kind of anomaly is logged, then every this many, so a broken camera cannot flood the log.</summary>
    private const int AnomaliesPerLogLine = 250;

    /// <summary>At most one line per kind of timeline anomaly per this long; the rest are counted in the next line.</summary>
    private static readonly TimeSpan AnomalyLineInterval = TimeSpan.FromSeconds(60);

    /// <summary>While the camera's clock is corrected its drift from the clock is expected, so the warning about it is rarer.</summary>
    private static readonly TimeSpan CorrectedDriftLineInterval = TimeSpan.FromMinutes(10);

    /// <summary>A clock that is corrected is told of when that starts or ends, and again this often.</summary>
    private static readonly TimeSpan CorrectionLineInterval = TimeSpan.FromHours(1);

    private readonly RtspStreamTimelines _timelines;
    private readonly RtspStreamCallbacks _callbacks;
    private readonly SessionWatchdog _watchdog;
    private readonly int _maxFrameBytes;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly long _createdAt;
    private readonly VideoDepacketizer _depacketizer;
    private readonly VideoAccessUnitBuilder _builder;

    private readonly string? _unsupportedAudio;
    private AacDepacketizer? _aac;
    private int _g726Bits;
    private StreamTimeline? _audioTimeline;
    private int _videoData;
    private int _videoControl = 1;
    private int _audioData = 2;
    private int _audioControl = 3;
    private long _audioFrames;
    private long _videoFrames;
    private long _framesBeforeKeyframe;
    private long _malformedPackets;
    private bool _started;
    private bool _failed;
    private bool _disposed;
    private bool _sawKeyframe;
    private DriftWatch _driftWatch;
    private LineLimit _driftLine;
    private LineLimit _videoJumpLine;
    private LineLimit _audioJumpLine;

    /// <param name="video">The video track the camera described.</param>
    /// <param name="audio">The audio track to receive, or null for none. One the driver cannot read is not received; its name goes to <see cref="RtspStreamTracks.UnsupportedAudio"/>.</param>
    /// <param name="timelines">The stream's timelines, already restarted for this session.</param>
    /// <param name="callbacks">Where frames and reports go.</param>
    /// <param name="watchdog">Told about every video frame delivered to the caller, and about nothing else.</param>
    /// <param name="maxFrameBytes">The most bytes one video frame may hold while its packets are collected.</param>
    /// <param name="time">The clock, for the log.</param>
    /// <param name="logger">The stream's logger; the caller has opened the camera scope.</param>
    public RtspMediaReceiver(
        VideoTrackDescription video,
        AudioTrackDescription? audio,
        RtspStreamTimelines timelines,
        RtspStreamCallbacks callbacks,
        SessionWatchdog watchdog,
        int maxFrameBytes,
        TimeProvider time,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(timelines);
        ArgumentNullException.ThrowIfNull(callbacks);
        ArgumentNullException.ThrowIfNull(watchdog);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        Video = video;
        if (audio is { IsSupported: false })
        {
            _unsupportedAudio = audio.Codec;
            audio = null;
        }

        Audio = audio;
        _timelines = timelines;
        _callbacks = callbacks;
        _watchdog = watchdog;
        _maxFrameBytes = maxFrameBytes;
        _time = time;
        _logger = logger;
        _createdAt = time.GetTimestamp();
        _builder = new VideoAccessUnitBuilder(video.Codec, timelines.Video, video.ParameterSets);
        _depacketizer = VideoDepacketizer.Create(video.Codec, video.HasDecodingOrderNumbers, maxFrameBytes, TakeFrame);
    }

    /// <summary>Called when the session must end: a goodbye from the camera, or a callback of the caller's that threw.</summary>
    public Action<RtspEndReason, string> Ended { get; init; } = static (_, _) => { };

    /// <summary>
    /// Called with a control channel when a sender report arrived on it and a receiver report
    /// should go back. The receiver never sends anything itself, so it never blocks on the socket.
    /// </summary>
    public Action<int> ReceiverReportWanted { get; init; } = static _ => { };

    /// <summary>The camera the stream belongs to, for log lines that name it in their text.</summary>
    public string CameraId { get; init; } = "unknown";

    /// <summary>The name of the stream's role ("main", "sub"), for log lines that name it in their text.</summary>
    public string StreamName { get; init; } = "unknown";

    public VideoTrackDescription Video { get; }

    /// <summary>The audio track being received; null when the camera has none or it was dropped.</summary>
    public AudioTrackDescription? Audio { get; private set; }

    /// <summary>Video access units delivered to the caller. May be read from any thread.</summary>
    public long VideoFrames => Interlocked.Read(ref _videoFrames);

    /// <summary>Frames dropped because they came before the session's first keyframe. May be read from any thread.</summary>
    public long FramesBeforeKeyframe => Interlocked.Read(ref _framesBeforeKeyframe);

    /// <summary>
    /// Video frames in progress that were thrown away: larger than the cap, hit by a lost,
    /// malformed or unsupported packet, holding a piece of a unit that has no beginning or no end,
    /// stuffed with more units or parameter sets than a frame has, a keyframe whose parameter
    /// sets the camera has not sent, or a frame of a group of pictures that was given up
    /// (<see cref="VideoAccessUnitBuilder.OutOfChainFrames"/>).
    /// </summary>
    public long DiscardedFrames => DiscardedOneByOne + _builder.OutOfChainFrames;

    /// <summary>
    /// Video frames thrown away because a slice named a picture parameter set that the keyframe
    /// of its group of pictures did not leave with, with the frames after them up to the next keyframe,
    /// and the frames after a keyframe whose parameter sets were not known.
    /// </summary>
    public long OutOfChainFrames => _builder.OutOfChainFrames;

    /// <summary>Middle and end fragments dropped because no start fragment had opened a unit for them.</summary>
    public long OrphanFragments => _depacketizer.OrphanFragments;

    /// <summary>The bytes held for the video frame in progress. Never more than the cap.</summary>
    public int HeldFrameBytes => _depacketizer.HeldBytes;

    /// <summary>The most bytes ever held for a video frame in this session. Never more than the cap.</summary>
    public int MostHeldFrameBytes => _depacketizer.MostHeldBytes;

    /// <summary>
    /// What the session threw away of its video, by reason, in one line for the log: the frames, then the packets dropped
    /// on their own. The log names a reason only for the first frame thrown away and then once per 250, so a session that
    /// ended with no keyframe says here whether its keyframes were lost, and why. Read once the session is over.
    /// </summary>
    public string ThrownAway()
    {
        var reasons = new List<string>();
        foreach (AccessUnitDiscard reason in Enum.GetValues<AccessUnitDiscard>())
        {
            if (reason != AccessUnitDiscard.None && _depacketizer.DiscardsFor(reason) is > 0 and long count)
            {
                reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{count} because {Describe(reason)}"));
            }
        }

        if (_builder.RefusedAccessUnits > 0)
        {
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{_builder.RefusedAccessUnits} because of more parameter sets than a stream can have"));
        }

        if (_builder.UnresolvedKeyframes > 0)
        {
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{_builder.UnresolvedKeyframes} keyframe(s) whose parameter sets are not known ({_builder.LastUnresolved})"));
        }

        if (_builder.OutOfChainFrames > 0)
        {
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{_builder.OutOfChainFrames} in groups of pictures given up"));
        }

        VideoDepacketizer video = _depacketizer;
        string frames = DiscardedFrames == 0
            ? "no frame thrown away"
            : string.Create(CultureInfo.InvariantCulture, $"{DiscardedFrames} frame(s) thrown away: {string.Join("; ", reasons)}");
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{frames}. Packets dropped: {video.MalformedPackets} malformed, {video.UnsupportedPackets} of a kind not read, {video.OrphanFragments} fragment(s) without a start{(video.FirstOrphanHeaders is { } first ? $" (the first {first}, header bytes after those of the packet before it)" : "")}, {video.LatePackets} late or repeated; {video.SequenceGaps} gap(s) in the sequence numbers");
    }

    /// <summary>The frames thrown away each for a reason of its own, which the log names one at a time.</summary>
    private long DiscardedOneByOne => _depacketizer.DiscardedAccessUnits + _builder.RefusedAccessUnits + _builder.UnresolvedKeyframes;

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

        RtspAudioTrack? audioTrack = null;
        if (Audio is { } audio)
        {
            _aac = audio.Codec == "AAC" ? new AacDepacketizer() : null;
            _g726Bits = G726Names.Parse(audio.Codec);
            _audioTimeline = _timelines.Audio(audio.ClockRate);
            byte[] configuration = audio.Codec == "OPUS" ? OpusDepacketizer.Head(audio.Channels) : Convert.FromHexString(audio.AacConfiguration);
            audioTrack = new RtspAudioTrack(audio.Codec, audio.ClockRate, configuration) { Channels = audio.Channels };
        }

        var tracks = new RtspStreamTracks(Video.Codec, audioTrack) { UnsupportedAudio = _unsupportedAudio };
        _started = Deliver(_callbacks.Tracks, tracks, nameof(RtspStreamCallbacks.Tracks));
        if (_started && Video.HasDecodingOrderNumbers)
        {
            // The depacketizer steps over the decoding order numbers and delivers in arrival order.
            IngestLog.ReorderingNotSupported(_logger, Video.Codec);
        }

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
            Malformed("interleaved", packet.Length);
        }
    }

    /// <summary>Ends the receiving, and sums up once what the session dropped, when it dropped anything.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        VideoDepacketizer video = _depacketizer;
        long packets = video.MalformedPackets + video.UnsupportedPackets + video.OrphanFragments + video.LatePackets + video.IgnoredPackets;
        if (DiscardedFrames + packets + video.SequenceGaps > 0)
        {
            IngestLog.VideoDropped(
                _logger,
                DiscardedFrames,
                video.MalformedPackets,
                video.UnsupportedPackets,
                video.OrphanFragments,
                video.LatePackets,
                video.IgnoredPackets,
                video.SequenceGaps);
        }
    }

    private static bool IsParseError(Exception error) =>
        error is IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException or OverflowException;

    /// <summary>Reads the RTP header. Returns false for a packet that is malformed or not of this track.</summary>
    private bool TryRead(ReadOnlySpan<byte> data, int payloadType, string kind, out RtpHeader header)
    {
        if (!RtpHeader.TryRead(data, out header))
        {
            Malformed(kind, data.Length);
            return false;
        }

        // Anything else on the channel (a second payload type, comfort noise) is not for this track.
        return header.PayloadType == payloadType;
    }

    /// <summary>Counts a packet that could not be read, and says so for the first and every 250th.</summary>
    private void Malformed(string kind, int length)
    {
        _malformedPackets++;
        if (_malformedPackets == 1 || _malformedPackets % AnomaliesPerLogLine == 0)
        {
            IngestLog.MalformedPacket(_logger, kind, length, _malformedPackets);
        }
    }

    private void ReceiveVideo(ReadOnlySpan<byte> data)
    {
        if (!TryRead(data, Video.PayloadType, "video RTP", out RtpHeader packet))
        {
            return;
        }

        // The depacketizer calls TakeFrame for every frame this packet completes. What it throws away
        // instead, and what the builder refuses, shows in their counts: the first is logged, and then
        // whenever the count passes a multiple of 250.
        long before = DiscardedOneByOne;
        long refusedBefore = _builder.RefusedAccessUnits;
        long unresolvedBefore = _builder.UnresolvedKeyframes;
        long mismatchesBefore = _builder.PictureSetMismatches;
        _depacketizer.Push(packet.SequenceNumber, packet.Timestamp, packet.Marker, packet.Payload);

        // A group of pictures given up for a picture parameter set has a line of its own, with the
        // stream, the number named and the numbers the group has, and its own count: other frames thrown away before it must not keep it out
        // of the log, and the frames that go with it are not each a line.
        long mismatches = _builder.PictureSetMismatches;
        if (mismatches != mismatchesBefore && (mismatchesBefore == 0 || mismatches / AnomaliesPerLogLine != mismatchesBefore / AnomaliesPerLogLine))
        {
            PictureSetMismatch mismatch = _builder.LastMismatch;
            string named = mismatch.Named is { } number
                ? string.Create(CultureInfo.InvariantCulture, $"picture parameter set {number}")
                : "a picture parameter set number that none can have";
            string configured = string.Join(", ", mismatch.Configured.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            IngestLog.GroupGivenUp(_logger, CameraId, StreamName, named, configured, mismatch.SequenceSet, mismatches);
        }

        long discarded = DiscardedOneByOne;
        if (discarded != before && (before == 0 || discarded / AnomaliesPerLogLine != before / AnomaliesPerLogLine))
        {
            string reason = _builder.RefusedAccessUnits != refusedBefore
                ? $"more parameter sets than a stream can have (more of a type than the type has numbers, one with a number that does not exist, or one over {VideoAccessUnitBuilder.MaxParameterSetBytes} bytes)"
                : _builder.UnresolvedKeyframes != unresolvedBefore
                    ? $"a keyframe whose parameter sets are not known: {_builder.LastUnresolved}. The camera has not sent what its first slice names, in the stream or in its description"
                    : Describe(_depacketizer.LastDiscard);
            IngestLog.FrameDiscarded(_logger, reason, discarded);
        }
    }

    private string Describe(AccessUnitDiscard reason) => reason switch
    {
        AccessUnitDiscard.TooLarge => $"larger than {_maxFrameBytes} bytes",
        AccessUnitDiscard.PacketLoss => "a packet of it was lost or came out of order",
        AccessUnitDiscard.OrphanFragment => "a piece of a unit came without its beginning",
        AccessUnitDiscard.UnfinishedFragment => "a unit split over packets never ended",
        AccessUnitDiscard.MalformedPacket => "a malformed packet",
        AccessUnitDiscard.UnsupportedPacket => "a packet of a kind the driver does not read",
        AccessUnitDiscard.ReceiverFailed => "its first packet was lost when the frame before it could not be handed over",
        AccessUnitDiscard.StartedInTheMiddle => "the session began in the middle of it",
        AccessUnitDiscard.StartCodeInUnit => "a unit holds 00 00 00, 00 00 01 or 00 00 02, which no unit may: it would be cut apart there",
        AccessUnitDiscard.TooManyUnits => $"more than {_depacketizer.MaxUnits} units in one frame",
        _ => "unknown",
    };

    /// <summary>
    /// One whole frame from the depacketizer, with the timestamp its own packets carried. The
    /// units lie in the depacketizer's buffer; the builder copies them into the access unit.
    /// </summary>
    private void TakeFrame(IReadOnlyList<ReadOnlyMemory<byte>> nalUnits, uint rtpTimestamp)
    {
        // One packet can complete two frames: the one before it by its timestamp, its own by its marker.
        // When the first of them ended the session, the second is not delivered.
        if (_failed || _disposed)
        {
            return;
        }

        if (_builder.Build(nalUnits, rtpTimestamp) is { } unit)
        {
            DeliverVideo(unit, rtpTimestamp);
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
            if (_videoJumpLine.Passes(_time, AnomalyLineInterval, out long jumpsLeftOut))
            {
                IngestLog.TimelineJumped(_logger, RtspTrackKind.Video, unit.Sample.Drift.TotalMilliseconds, rtpTimestamp, jumpsLeftOut);
            }
        }

        // A camera that sends faster or slower than its own timestamps say pulls the timeline away from
        // the clock. The timeline follows the clock by StreamTimeline.MaxSlew within StreamTimeline.FollowFrom, faster past it,
        // so such a camera, or one that fell far behind at once, drifts for a while; it is logged when it starts and when it is over.
        // A frame that arrives long after its time (a camera that sends in bursts) is not a clock that has moved;
        // the bounds differ so that a drift hovering at the first does not flap, a drift that doubles is told of
        // again, and the lines are limited in time.
        _timelines.NoteVideoDrift(unit.Sample.Drift);
        TimeSpan driftInterval = _timelines.Video.Correction.IsActive ? CorrectedDriftLineInterval : AnomalyLineInterval;
        DriftChange change = _driftWatch.Update(unit.Sample.Drift, _driftLine.WouldPass(_time, driftInterval));
        if (change != DriftChange.None && _driftLine.Passes(_time, driftInterval, out long suppressed))
        {
            IngestLog.Drift(_logger, change == DriftChange.Over ? "is back to" : "has moved", unit.Sample.Drift.TotalMilliseconds, suppressed);
        }

        ReportClock(RtspTrackKind.Video, _timelines.Video, ref _timelines.VideoCorrectionLine, unit.Sample.Retimed);

        // A frame the caller can use: that, and nothing else, keeps the session alive. Frames dropped
        // while waiting for a keyframe do not, so a stream that never sends one ends with a timeout.
        _watchdog.PacketReceived();
        Interlocked.Increment(ref _videoFrames);
        AccessUnit delivered = unit.Sample.Jumped || unit.Sample.Retimed ? unit.Unit with { TimelineBroke = true } : unit.Unit;
        Deliver(_callbacks.Video, delivered, nameof(RtspStreamCallbacks.Video));
    }

    private void ReceiveAudio(AudioTrackDescription description, ReadOnlySpan<byte> data)
    {
        if (_audioTimeline is not { } timeline || !TryRead(data, description.PayloadType, "audio RTP", out RtpHeader packet))
        {
            return;
        }

        // G.711 and G.726 are the payload as it is, Opus one packet: one RTP packet, one frame. AAC packets
        // hold whole frames or a piece of one. A payload that cannot be is dropped here, without a line.
        IReadOnlyList<byte[]> frames;
        if (_aac is { } aac)
        {
            frames = aac.Read(packet.Payload, packet.Marker);
        }
        else
        {
            byte[]? frame = description.Codec == "OPUS" ? OpusDepacketizer.Read(packet.Payload)
                : _g726Bits > 0 ? G726Depacketizer.Read(_g726Bits, packet.Payload)
                : packet.Payload.IsEmpty ? null : packet.Payload.ToArray();
            frames = frame is null ? [] : [frame];
        }

        uint rtpTimestamp = packet.Timestamp;
        foreach (byte[] payload in frames)
        {
            TimelineSample sample = timeline.Map(rtpTimestamp);
            if (sample.Jumped && _audioFrames > 0)
            {
                if (_audioJumpLine.Passes(_time, AnomalyLineInterval, out long suppressed))
                {
                    IngestLog.TimelineJumped(_logger, RtspTrackKind.Audio, sample.Drift.TotalMilliseconds, rtpTimestamp, suppressed);
                }
            }

            ReportClock(RtspTrackKind.Audio, timeline, ref _timelines.AudioCorrectionLine, sample.Retimed);
            _audioFrames++;
            var frame = new AudioFrame(sample.Time, description.Codec, description.ClockRate, payload) { TimelineBroke = sample.Jumped || sample.Retimed };
            if (!Deliver(_callbacks.Audio, frame, nameof(RtspStreamCallbacks.Audio)))
            {
                return;
            }

            // The timestamp is that of the packet's first frame; each further one is a frame length later.
            rtpTimestamp = unchecked(rtpTimestamp + (uint)StreamDescription.AacFrameTicks);
        }
    }

    /// <summary>
    /// Tells of a track's clock when it starts or stops being corrected, and every hour while it is. The limit lives in the
    /// stream's timelines, which outlive the session, so a reconnect does not tell again.
    /// </summary>
    private void ReportClock(RtspTrackKind track, StreamTimeline timeline, ref LineLimit line, bool changed)
    {
        ClockCorrection correction = timeline.Correction;
        if (!changed && (!correction.IsActive || !line.WouldPass(_time, CorrectionLineInterval)))
        {
            return;
        }

        string clock = track == RtspTrackKind.Video ? "clock" : "audio clock";
        if (!correction.IsActive)
        {
            IngestLog.ClockCorrectionEnded(_logger, CameraId, StreamName, clock);
            return;
        }

        _ = line.Passes(_time, CorrectionLineInterval, out _);
        if (correction.Mode == ClockCorrectionMode.ArrivalStamped)
        {
            IngestLog.ClockStampedByArrival(_logger, CameraId, StreamName, clock);
        }
        else
        {
            string rate = correction.MediaRate.ToString("0.00", CultureInfo.InvariantCulture);
            IngestLog.ClockRateCorrected(_logger, CameraId, StreamName, clock, rate);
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
                Malformed("RTCP", data.Length);
                return;
            }

            if (packet.PacketType == SenderReportType && length >= SenderReportLength)
            {
                // On the receive thread, as every Map of the track's timeline is.
                StreamTimeline? timeline = kind == RtspTrackKind.Video ? _timelines.Video : _audioTimeline;
                var report = new RtcpSenderReport(
                    kind,
                    new DateTimeOffset(DateTime.SpecifyKind(packet.SenderReport.Clock, DateTimeKind.Utc)),
                    packet.SenderReport.RtpTimestamp,
                    timeline?.TimeOf(packet.SenderReport.RtpTimestamp));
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
}
