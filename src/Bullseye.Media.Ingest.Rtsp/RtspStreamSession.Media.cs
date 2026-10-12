using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;
using Rtsp;
using Rtsp.Messages;
using Rtsp.Rtcp;
using Rtsp.Rtp;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>The receive path: RTP packets to frames, RTCP sender reports to the caller.</summary>
public sealed partial class RtspStreamSession
{
    private const int SenderReportType = 200;
    private const int ReceiverReportType = 201;
    private const int GoodbyeType = 203;
    private const int SenderReportLength = 28;

    private static readonly TimeSpan DriftWorthLogging = TimeSpan.FromSeconds(1);

    /// <summary>The SSRC this receiver reports under. It sends no media, so any constant will do.</summary>
    private const uint ReceiverSsrc = 0x42554C4C;

    private VideoTrack? _video;
    private AudioTrack? _audio;
    private bool _warnedAboutParameterSets;
    private bool _drifting;

    private void OnData(object? sender, RtspChunkEventArgs e)
    {
        _watchdog?.PacketReceived();
        if (e.Message is not RtspData data)
        {
            return;
        }

        // The buffer is rented from a pool by the library and must go back whatever happens here.
        using (data)
        {
            lock (_deliveryGate)
            {
                if (_over || _ended.Task.IsCompleted || data.Data.IsEmpty)
                {
                    return;
                }

                try
                {
                    Dispatch(data.Channel, data.Data);
                }
                catch (Exception error) when (error is IndexOutOfRangeException or ArgumentException or InvalidOperationException)
                {
                    // Packets are untrusted input. A broken one is dropped; the stream goes on.
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        string kind = error.GetType().Name;
                        IngestLog.MalformedPacket(_logger, kind, data.Data.Length);
                    }
                }
            }
        }
    }

    private void Dispatch(int channel, ReadOnlyMemory<byte> packet)
    {
        if (_video is { } video && channel == video.DataChannel)
        {
            ReceiveVideo(video, packet.Span);
        }
        else if (_audio is { } audio && channel == audio.DataChannel)
        {
            ReceiveAudio(audio, packet.Span);
        }
        else if (_video is { } videoControl && channel == videoControl.ControlChannel)
        {
            ReceiveControl(RtspTrackKind.Video, videoControl, packet.Span);
        }
        else if (_audio is { } audioControl && channel == audioControl.ControlChannel)
        {
            ReceiveControl(RtspTrackKind.Audio, audioControl, packet.Span);
        }
    }

    private bool IsUsable(RtpPacket packet, int length, Track track, string kind)
    {
        if (length < 12 || !packet.IsWellFormed)
        {
            IngestLog.MalformedPacket(_logger, kind, length);
            return false;
        }

        // Anything else on the channel (a second payload type, comfort noise) is not for this track.
        return packet.PayloadType == track.PayloadType;
    }

    private void ReceiveVideo(VideoTrack track, ReadOnlySpan<byte> data)
    {
        var packet = new RtpPacket(data);
        if (!IsUsable(packet, data.Length, track, "video RTP"))
        {
            return;
        }

        // The library collects NAL units until the packet with the marker bit, which ends the frame.
        using RawMediaFrame frame = track.Depacketizer.ProcessPacket(packet);
        if (!frame.Any())
        {
            return;
        }

        BuiltAccessUnit? built = track.Builder.Build([.. frame.Data], frame.RtpTimestamp);
        if (built is not { } unit)
        {
            return;
        }

        if (Interlocked.Increment(ref _videoFrames) == 1)
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                long milliseconds = (long)_time.GetElapsedTime(_startedAt).TotalMilliseconds;
                IngestLog.FirstFrame(_logger, milliseconds, unit.Unit.IsKeyframe);
            }
        }
        else if (unit.Sample.Jumped)
        {
            IngestLog.TimelineJumped(_logger, RtspTrackKind.Video, unit.Sample.Drift.TotalMilliseconds, frame.RtpTimestamp);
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

        _callbacks.Video(unit.Unit);
    }

    private void ReceiveAudio(AudioTrack track, ReadOnlySpan<byte> data)
    {
        var packet = new RtpPacket(data);
        if (!IsUsable(packet, data.Length, track, "audio RTP"))
        {
            return;
        }

        // G.711 is the payload as it is: one packet, one frame. AAC packets hold whole frames or a piece of one.
        AudioTrackDescription description = track.Description;
        IReadOnlyList<byte[]> frames = track.Aac is { } aac
            ? aac.Read(packet.Payload, packet.IsMarker)
            : packet.PayloadSize > 0 ? [packet.Payload.ToArray()] : [];
        uint rtpTimestamp = packet.Timestamp;
        foreach (byte[] payload in frames)
        {
            TimelineSample sample = track.Timeline.Map(rtpTimestamp);
            if (sample.Jumped && track.Frames > 0)
            {
                IngestLog.TimelineJumped(_logger, RtspTrackKind.Audio, sample.Drift.TotalMilliseconds, rtpTimestamp);
            }

            track.Frames++;
            _callbacks.Audio(new AudioFrame(sample.Time, description.Codec, description.ClockRate, payload));

            // The timestamp is that of the packet's first frame; each further one is a frame length later.
            rtpTimestamp = unchecked(rtpTimestamp + (uint)StreamDescription.AacFrameTicks);
        }
    }

    private void ReceiveControl(RtspTrackKind kind, Track track, ReadOnlySpan<byte> data)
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
                _callbacks.SenderReport(report);
                SendReceiverReport(track);
            }
            else if (packet.PacketType == GoodbyeType)
            {
                End(RtspEndReason.ClosedByCamera, "the camera said goodbye");
                return;
            }

            rest = rest[length..];
        }
    }

    /// <summary>
    /// Answers a sender report with an empty receiver report. Some cameras take the lack
    /// of any RTCP from the receiver as a dead client and stop the stream.
    /// </summary>
    private void SendReceiverReport(Track track)
    {
        Span<byte> report = stackalloc byte[8];
        RtcpPacketUtil.WriteHeader(report, RtcpPacketUtil.RTCP_VERSION, false, 0, ReceiverReportType, 1, ReceiverSsrc);
        lock (_sendGate)
        {
            try
            {
                _listener?.SendData(track.ControlChannel, report);
            }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                End(RtspEndReason.ClosedByCamera, $"sending a receiver report failed: {error.GetType().Name}");
            }
        }
    }

    private abstract class Track(int payloadType)
    {
        public int PayloadType { get; } = payloadType;

        public int DataChannel { get; set; }

        public int ControlChannel { get; set; }
    }

    private sealed class VideoTrack(VideoTrackDescription description, IPayloadProcessor depacketizer, VideoAccessUnitBuilder builder)
        : Track(description.PayloadType)
    {
        public VideoTrackDescription Description { get; } = description;

        public IPayloadProcessor Depacketizer { get; } = depacketizer;

        public VideoAccessUnitBuilder Builder { get; } = builder;
    }

    private sealed class AudioTrack(AudioTrackDescription description, StreamTimeline timeline)
        : Track(description.PayloadType)
    {
        public AudioTrackDescription Description { get; } = description;

        public AacDepacketizer? Aac { get; } = description.Codec == "AAC" ? new AacDepacketizer() : null;

        public StreamTimeline Timeline { get; } = timeline;

        public long Frames { get; set; }
    }
}
