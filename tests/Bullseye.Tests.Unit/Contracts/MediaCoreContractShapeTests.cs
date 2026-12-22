using System.Text.RegularExpressions;
using Bullseye.Contracts.Media;
using Google.Protobuf.Reflection;

namespace Bullseye.Tests.Unit.Contracts;

/// <summary>
/// The contract as the other process sees it: every name and every number. Two builds of
/// Bullseye may speak it to each other, so what is listed here is never changed and never
/// taken away; a change to the contract only adds lines to <see cref="Pinned"/>.
/// </summary>
public partial class MediaCoreContractShapeTests
{
    /// <summary>
    /// Written out from the built contract. When this test fails after a change to the file:
    /// an added line is added here too; a changed or missing line means the change breaks a
    /// peer of another version and must be made another way (the file's header says how).
    /// </summary>
    private const string Pinned = """
        package bullseye.media.v1
        service MediaCoreControl
          rpc Apply(DesiredConfiguration) returns (ApplyReply)
          rpc GetStatus(StatusRequest) returns (StatusReply)
          rpc GetCoverage(CoverageRequest) returns (CoverageReply)
          rpc ListSegments(SegmentsRequest) returns (SegmentsReply)
          rpc StartPreview(PreviewRequest) returns (PreviewReply)
          rpc StopPreview(StopPreviewRequest) returns (StopPreviewReply)
          rpc RetryCamera(RetryCameraRequest) returns (RetryCameraReply)
          rpc GetNextFootage(NextFootageRequest) returns (FootageReply)
          rpc GetPreviousFootage(PreviousFootageRequest) returns (FootageReply)
          rpc GetExtent(ExtentRequest) returns (ExtentReply)
          rpc GetFootageDays(FootageDaysRequest) returns (FootageDaysReply)
          rpc OpenAnalysisFeed(stream FeedControl) returns (stream FeedBatch)
          rpc SetEventFootage(EventFootage) returns (EventFootageReply)
          rpc AcknowledgeOutages(AcknowledgeOutagesRequest) returns (AcknowledgeOutagesReply)
          rpc ProbeBackchannel(BackchannelProbeRequest) returns (BackchannelProbeReply)
          rpc ReadRecorded(RecordedRead) returns (stream RecordedBatch)
          rpc DeleteCameraFootage(DeleteCameraFootageRequest) returns (DeleteCameraFootageReply)
        enum StreamRole
          0 STREAM_ROLE_UNSPECIFIED
          1 STREAM_ROLE_MAIN
          2 STREAM_ROLE_SUB
        enum SlowDiskPriority
          0 SLOW_DISK_PRIORITY_UNSPECIFIED
          1 SLOW_DISK_PRIORITY_PROTECT_LOW_QUALITY
          2 SLOW_DISK_PRIORITY_PROTECT_HIGH_QUALITY
          3 SLOW_DISK_PRIORITY_EQUAL
        enum EventFootageMode
          0 EVENT_FOOTAGE_MODE_UNSPECIFIED
          1 EVENT_FOOTAGE_MODE_OFF
          2 EVENT_FOOTAGE_MODE_DAYS
          3 EVENT_FOOTAGE_MODE_SHARE
        enum EventFootageQuality
          0 EVENT_FOOTAGE_QUALITY_UNSPECIFIED
          1 EVENT_FOOTAGE_QUALITY_SPLIT
          2 EVENT_FOOTAGE_QUALITY_HIGH
          3 EVENT_FOOTAGE_QUALITY_LOW
        enum QualitySplit
          0 QUALITY_SPLIT_UNSPECIFIED
          1 QUALITY_SPLIT_TIME
          2 QUALITY_SPLIT_SPACE
        enum CameraSharing
          0 CAMERA_SHARING_UNSPECIFIED
          1 CAMERA_SHARING_EQUAL_TIME
          2 CAMERA_SHARING_EQUAL_SPACE
        enum RetentionStrategy
          0 RETENTION_STRATEGY_UNSPECIFIED
          1 RETENTION_STRATEGY_SPACE
          2 RETENTION_STRATEGY_DAYS
        enum TimestampPolicy
          0 TIMESTAMP_POLICY_UNSPECIFIED
          1 TIMESTAMP_POLICY_AUTO
          2 TIMESTAMP_POLICY_CAMERA
          3 TIMESTAMP_POLICY_ARRIVAL
        enum ApplyOutcome
          0 APPLY_OUTCOME_UNSPECIFIED
          1 APPLY_OUTCOME_APPLIED
          2 APPLY_OUTCOME_SUPERSEDED
          3 APPLY_OUTCOME_OLDER_VERSION
        enum StreamStatusState
          0 STREAM_STATUS_STATE_UNSPECIFIED
          1 STREAM_STATUS_STATE_CONNECTING
          2 STREAM_STATUS_STATE_RECEIVING
          3 STREAM_STATUS_STATE_RECONNECTING
          4 STREAM_STATUS_STATE_STOPPED
        enum StreamClockCorrection
          0 STREAM_CLOCK_CORRECTION_UNSPECIFIED
          1 STREAM_CLOCK_CORRECTION_RATE_CORRECTED
          2 STREAM_CLOCK_CORRECTION_ARRIVAL_STAMPED
        enum AlertSeverity
          0 ALERT_SEVERITY_UNSPECIFIED
          1 ALERT_SEVERITY_WARNING
          2 ALERT_SEVERITY_ERROR
          3 ALERT_SEVERITY_INFO
        enum DropCause
          0 DROP_CAUSE_UNSPECIFIED
          1 DROP_CAUSE_STORAGE_FAILURE
          2 DROP_CAUSE_WRITER_BEHIND
          3 DROP_CAUSE_GROUP_REFUSED
          4 DROP_CAUSE_GROUP_OVERSIZE
          5 DROP_CAUSE_LONE_KEYFRAME
        enum TalkMethod
          0 TALK_METHOD_UNSPECIFIED
          1 TALK_METHOD_ONVIF_BACKCHANNEL
          2 TALK_METHOD_HTTP_POST
        enum OutageReason
          0 OUTAGE_REASON_UNSPECIFIED
          1 OUTAGE_REASON_STOPPED
          2 OUTAGE_REASON_UPDATED
          3 OUTAGE_REASON_LOST_POWER
          4 OUTAGE_REASON_STOPPED_UNEXPECTEDLY
        message RetentionSettings
          1 total_days int32
          2 tiered bool
          3 high_quality_days optional int32
          4 event_days optional int32
          5 high_quality_percent optional int32
          6 max_days optional int32
          7 quality_split QualitySplit
          8 audio_retention_days optional int32
          9 alert_hq_days optional int32
          10 event_percent optional int32
          11 event_mode EventFootageMode
          12 event_hq_days optional int32
          13 event_lq_days optional int32
          14 event_space_percent optional int32
          15 event_quality EventFootageQuality
          16 event_quality_own bool
          17 event_hq_percent optional int32
          18 hold_seconds optional int32
          19 cap_regular_hq_hours optional int32
          20 cap_regular_lq_hours optional int32
          21 cap_event_hq_hours optional int32
          22 cap_event_lq_hours optional int32
        message StreamSettings
          1 role StreamRole
          2 address string
          3 silence_seconds optional int32
          4 recorded bool
          5 restart_generation optional uint64
          6 timestamps TimestampPolicy
          7 record_audio bool
        message CameraSettings
          1 id string
          2 user_name string
          3 password string
          4 streams repeated StreamSettings
          5 retention RetentionSettings
          6 talk TalkTarget
          7 tier2_reads bool
        message LockedRange
          1 camera_id string
          2 start_unix_ms int64
          3 end_unix_ms int64
        message DesiredConfiguration
          1 version int64
          2 segment_seconds int32
          3 write_queue_budget_bytes optional int64
          4 slow_disk_priority SlowDiskPriority
          5 space_limit_percent double
          6 space_limit_bytes optional int64
          7 global_retention RetentionSettings
          8 cameras repeated CameraSettings
          9 contract_revision int32
          10 kept_cameras repeated string
          11 retention_strategy RetentionStrategy
          12 camera_sharing CameraSharing
          13 locked_ranges repeated LockedRange
        message CameraRefusal
          1 camera_id string
          2 reason string
        message ApplyReply
          1 applied_version int64
          2 streams_started int32
          3 streams_stopped int32
          4 streams_restarted int32
          5 outcome ApplyOutcome
          6 refused repeated CameraRefusal
        message StatusRequest
        message StreamStatus
          1 camera_id string
          2 role StreamRole
          3 state StreamStatusState
          4 codec string
          5 width int32
          6 height int32
          7 frames_per_second optional double
          8 gop_seconds optional double
          9 bits_per_second optional double
          10 reconnects int64
          11 frames_dropped int64
          12 storage_failures int64
          13 stopped_reason string
          14 last_frame_unix_ms optional int64
          15 frames_received int64
          16 frames_written int64
          17 clock_drift_ms optional double
          18 last_stall_unix_ms optional int64
          19 last_stall_ms optional int64
          20 live_viewers int32
          21 live_waiting_bytes int64
          22 live_viewers_too_slow int64
          23 audio_codec string
          24 audio_sample_rate int32
          25 audio_channels int32
          26 audio_frames_dropped int64
          27 audio_frames_received int64
          28 audio_bits_per_second optional double
          29 audio_frames_filled int64
          30 audio_recorded bool
          31 audio_listeners int32
          32 audio_transcodes repeated AudioTranscodeStatus
          33 frames_dropped_slow_disk int64
          34 frames_dropped_too_large int64
          35 frames_dropped_writer_stopped int64
          36 clock_correction StreamClockCorrection
          37 clock_media_seconds_per_second optional double
        message AudioTranscodeStatus
          1 target string
          2 audio_sample_rate int32
          3 audio_channels int32
          4 bits_per_second optional double
          5 listeners int32
          6 cpu_seconds double
          7 running_ms int64
        message Alert
          1 kind string
          2 severity AlertSeverity
          3 message string
          4 camera_id string
          5 since_unix_ms int64
        message StorageStatus
          1 limit_bytes int64
          2 used_bytes int64
          3 filesystem_bytes optional int64
          4 reach_days optional double
          5 segments int64
          6 space_skipped bool
          7 margin_capped bool
          8 delete_failures int32
          9 limit_capped bool
          10 strategy RetentionStrategy
          11 estimates repeated StreamEstimate
          12 audio_space_freed optional bool
          13 locked_bytes optional int64
          14 cases_only_bytes optional int64
        message StreamEstimate
          1 camera_id string
          2 role StreamRole
          3 budget_bytes int64
          4 used_bytes int64
          5 daily_bytes optional double
          6 estimated_days optional double
          7 oldest_unix_ms optional int64
          8 settled bool
          9 alert_daily_bytes optional double
          10 event_daily_bytes optional double
          11 event_used_bytes optional int64
          12 event_oldest_unix_ms optional int64
          13 provisional bool
          14 continuous_oldest_unix_ms optional int64
        message CameraState
          1 camera_id string
          2 runs_version optional int64
          3 refused_reason string
        message StatusReply
          1 applied_version int64
          2 streams repeated StreamStatus
          3 storage StorageStatus
          4 alerts repeated Alert
          5 working_set_bytes int64
          6 contract_revision int32
          7 cameras repeated CameraState
          8 started_unix_ms int64
          9 cameras_with_footage repeated string
          10 cameras_with_footage_known bool
          11 process_cpu_percent optional double
          12 system_cpu_percent optional double
          13 event_footage_digest bytes
          14 outages repeated Outage
          15 write_queue_used_bytes int64
          16 write_queue_budget_bytes int64
          17 disk_writes int64
          18 disk_write_seconds double
        message TimeRange
          1 start_unix_ms int64
          2 end_unix_ms int64
        message CoverageRequest
          1 camera_id string
          2 from_unix_ms int64
          3 to_unix_ms int64
        message StreamCoverage
          1 role StreamRole
          2 ranges repeated TimeRange
        message DroppedRange
          1 role StreamRole
          2 range TimeRange
          3 cause DropCause
        message CoverageReply
          1 streams repeated StreamCoverage
          2 drops repeated DroppedRange
        message NextFootageRequest
          1 camera_id string
          2 role StreamRole
          3 after_unix_ms int64
          4 count int32
        message PreviousFootageRequest
          1 camera_id string
          2 role StreamRole
          3 before_unix_ms int64
          4 count int32
        message FootageReply
          1 ranges repeated TimeRange
        message ExtentRequest
          1 camera_id string
        message StreamExtent
          1 role StreamRole
          2 range TimeRange
        message ExtentReply
          1 streams repeated StreamExtent
        message SegmentsRequest
          1 camera_id string
          2 role StreamRole
          3 from_unix_ms int64
          4 to_unix_ms int64
          5 accept_incomplete bool
        message Segment
          1 start_unix_ms int64
          2 duration_ms int64
          3 size_bytes int64
          4 open bool
          5 audio_codec string
          6 audio_sample_rate int32
          7 audio_channels int32
          8 audio_expired_unix_ms optional int64
        message SegmentsReply
          1 segments repeated Segment
          2 index_incomplete bool
        message PreviewRequest
          1 preview_id string
          2 user_name string
          3 password string
          4 streams repeated StreamSettings
          5 wait_seconds int32
          6 lifetime_seconds int32
        message PreviewStream
          1 role StreamRole
          2 connected bool
          3 codec string
          4 width int32
          5 height int32
          6 frames_per_second optional double
          7 gop_seconds optional double
          8 bits_per_second optional double
          9 problem string
        message PreviewReply
          1 streams repeated PreviewStream
        message StopPreviewRequest
          1 preview_id string
        message StopPreviewReply
        message RetryCameraRequest
          1 camera_id string
        message RetryCameraReply
          1 streams_restarted int32
        message FootageDaysRequest
          1 camera_id string
          2 boundaries_unix_ms repeated int64
        message FootageDayStream
          1 role StreamRole
          2 recorded_ms int64
          3 holes int32
          4 dropped_ms int64
          5 first_unix_ms int64
          6 last_unix_ms int64
        message FootageDay
          1 streams repeated FootageDayStream
        message FootageDaysReply
          1 days repeated FootageDay
        message FeedControl
          1 add_camera_ids repeated string
          2 remove_camera_ids repeated string
        message FeedBatch
          1 packets repeated FeedPacket
          2 codecs repeated FeedCodec
          3 ended repeated FeedEnded
          4 sent_unix_us int64
        message FeedPacket
          1 camera_id string
          2 sequence uint64
          3 unix_us int64
          4 flags uint32
          5 data bytes
        message FeedCodec
          1 camera_id string
          2 codec string
          3 width int32
          4 height int32
          5 configuration_record bytes
          6 from_sequence uint64
          7 annexb_parameter_sets repeated bytes
          8 picture_width int32
          9 picture_height int32
        message FeedEnded
          1 camera_id string
          2 reason string
        message EventFootage
          1 digest bytes
          2 cameras repeated CameraEventFootage
        message CameraEventFootage
          1 camera_id string
          2 start_unix_ms repeated int64
          3 end_unix_ms repeated int64
          4 open_from_unix_ms optional int64
          5 alert_start_unix_ms repeated int64
          6 alert_end_unix_ms repeated int64
          7 alert_open_from_unix_ms optional int64
        message EventFootageReply
        message BackchannelProbeRequest
          1 address string
          2 user_name string
          3 password string
        message BackchannelProbeReply
          1 answered bool
          2 has_backchannel bool
          3 codec string
          4 audio_sample_rate int32
          5 problem string
        message Outage
          1 id string
          2 start_unix_ms int64
          3 end_unix_ms int64
          4 reason OutageReason
          5 from_version string
          6 to_version string
        message AcknowledgeOutagesRequest
          1 ids repeated string
        message AcknowledgeOutagesReply
        message TalkTarget
          1 method TalkMethod
          2 address string
          3 content_type string
          4 codec string
          5 audio_sample_rate int32
          6 user_name string
          7 password string
          8 volume_percent optional double
        message RecordedRead
          1 camera_id string
          2 role StreamRole
          3 from_unix_ms int64
          4 to_unix_ms int64
          5 wait_ms int32
          6 background bool
        message RecordedBatch
          1 codec string
          2 parameter_sets bytes
          3 units repeated RecordedUnit
          4 end bool
          5 reason string
          6 fragments_skipped int32
        message RecordedUnit
          1 pts_unix_ms int64
          2 keyframe bool
          3 annex_b bytes
        message DeleteCameraFootageRequest
          1 camera_id string
          2 keep repeated LockedRange
          3 dry_run bool
        message DeleteCameraFootageReply
          1 segments int32
          2 deleted_bytes int64
          3 kept_segments int32
          4 kept_bytes int64
          5 delete_failures int32
          6 left_segments int32
          7 left_bytes int64
          8 stopped bool
        """;

    [Fact]
    public void Every_name_and_number_of_the_contract_is_the_one_that_was_agreed()
    {
        Assert.Equal(Pinned.ReplaceLineEndings("\n").Split('\n'), Describe(MediaCoreReflection.Descriptor));
    }

    [Fact]
    public void Every_service_method_message_field_and_enum_value_of_the_file_says_what_it_is()
    {
        string[] lines = File.ReadAllLines(SolutionFiles.File("src", "Bullseye.Contracts", "media_core.proto"));
        var bare = new List<string>();
        int declarations = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!Declaration().IsMatch(lines[i]))
            {
                continue;
            }

            declarations++;
            if (i == 0 || !lines[i - 1].TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                bare.Add(lines[i].Trim());
            }
        }

        // As many as the built contract has, so the pattern cannot quietly stop matching.
        FileDescriptor file = MediaCoreReflection.Descriptor;
        int expected = file.Services.Sum(service => 1 + service.Methods.Count)
            + file.MessageTypes.Sum(message => 1 + message.Fields.InDeclarationOrder().Count)
            + file.EnumTypes.Sum(type => 1 + type.Values.Count);
        Assert.Equal(expected, declarations);
        Assert.Empty(bare);
    }

    [Fact]
    public void A_time_a_size_and_a_duration_say_their_unit_in_their_name()
    {
        // Integers only where a unit is meant, and the unit is in the name: no reader has to guess
        // seconds from milliseconds. Counts and ids are listed here by name, once, as what they are.
        string[] counts =
        [
            "version", "applied_version", "runs_version", "streams_started", "streams_stopped", "streams_restarted", "contract_revision", "fragments_skipped",
            "reconnects", "frames_dropped", "frames_dropped_slow_disk", "frames_dropped_too_large", "frames_dropped_writer_stopped", "frames_received", "frames_written", "disk_writes", "live_viewers", "live_viewers_too_slow", "storage_failures", "segments", "kept_segments", "left_segments", "width", "height", "picture_width", "picture_height", "delete_failures", "count", "holes",
            "audio_channels", "audio_frames_dropped", "audio_frames_received", "audio_frames_filled", "audio_listeners", "listeners",
        ];
        // The analysis feed's packet times are microseconds (the file's UNITS rule): "unix_us" and "*_unix_us".
        // A sample rate is always in hertz, the one unit it has (the contract names it audio_sample_rate in every message).
        string[] units = ["_unix_ms", "_ms", "_seconds", "_hours", "_days", "_bytes", "_percent", "_per_second", "unix_us", "_sample_rate"];

        string[] unclear =
        [
            .. MediaCoreReflection.Descriptor.MessageTypes
                .SelectMany(message => message.Fields.InDeclarationOrder())
                .Where(field => field.FieldType is FieldType.Int32 or FieldType.Int64 or FieldType.Double)
                .Where(field => !counts.Contains(field.Name) && !units.Any(unit => field.Name.EndsWith(unit, StringComparison.Ordinal)))
                .Select(field => field.FullName),
        ];

        Assert.Empty(unclear);
        Assert.All(
            MediaCoreReflection.Descriptor.MessageTypes.SelectMany(message => message.Fields.InDeclarationOrder()).Where(field => field.Name.EndsWith("_unix_ms", StringComparison.Ordinal)),
            field => Assert.Equal(FieldType.Int64, field.FieldType));
    }

    private static string[] Describe(FileDescriptor file)
    {
        var lines = new List<string> { $"package {file.Package}" };
        foreach (ServiceDescriptor service in file.Services)
        {
            lines.Add($"service {service.Name}");
            lines.AddRange(service.Methods.Select(method =>
                $"  rpc {method.Name}({(method.IsClientStreaming ? "stream " : string.Empty)}{method.InputType.Name}) returns ({(method.IsServerStreaming ? "stream " : string.Empty)}{method.OutputType.Name})"));
        }

        foreach (EnumDescriptor type in file.EnumTypes)
        {
            lines.Add($"enum {type.Name}");
            lines.AddRange(type.Values.OrderBy(value => value.Number).Select(value => $"  {value.Number} {value.Name}"));
        }

        foreach (MessageDescriptor message in file.MessageTypes)
        {
            Assert.Empty(message.NestedTypes);
            Assert.Empty(message.EnumTypes);
            lines.Add($"message {message.Name}");
            lines.AddRange(message.Fields.InFieldNumberOrder().Select(field =>
            {
                string type = field.FieldType switch
                {
                    FieldType.Message => field.MessageType.Name,
                    FieldType.Enum => field.EnumType.Name,
                    _ => field.FieldType.ToString().ToLowerInvariant(),
                };
                string label = field.IsRepeated ? "repeated " : field.ToProto().Proto3Optional ? "optional " : string.Empty;
                return $"  {field.FieldNumber} {field.Name} {label}{type}";
            }));
        }

        return [.. lines];
    }

    /// <summary>A line of the file that declares a service, a method, a message, an enum, a field or an enum value.</summary>
    [GeneratedRegex(@"^\s*(service \w+ \{|rpc \w+\(|message \w+ \{|enum \w+ \{|(optional |repeated )?[\w.]+ \w+ = \d+[ ;]|[A-Z][A-Z0-9_]* = \d+;)")]
    private static partial Regex Declaration();
}
