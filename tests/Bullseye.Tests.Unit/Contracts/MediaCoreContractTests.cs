using Bullseye.Contracts.Media;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Bullseye.Tests.Unit.Contracts;

/// <summary>Pins the properties of the contract the two hosts rely on without saying so.</summary>
public class MediaCoreContractTests
{
    private static DesiredConfiguration Desired() => new()
    {
        Version = 7,
        SegmentSeconds = 60,
        SlowDiskPriority = SlowDiskPriority.ProtectLowQuality,
        SpaceLimitPercent = 90,
        GlobalRetention = new RetentionSettings { TotalDays = 30 },
        Cameras =
        {
            new CameraSettings
            {
                Id = "gate",
                UserName = "viewer",
                Password = "sim-password",
                Retention = new RetentionSettings { TotalDays = 14, Tiered = true, HighQualityDays = 7 },
                Streams =
                {
                    new StreamSettings { Role = StreamRole.Main, Address = "rtsp://192.0.2.10/main", SilenceSeconds = 20, Recorded = true },
                    new StreamSettings { Role = StreamRole.Sub, Address = "rtsp://192.0.2.10/sub", SilenceSeconds = 20, Recorded = true },
                },
            },
        },
    };

    [Fact]
    public void An_optional_number_that_was_not_set_is_told_apart_from_zero()
    {
        var retention = new RetentionSettings { TotalDays = 30, Tiered = false };
        RetentionSettings read = RetentionSettings.Parser.ParseFrom(retention.ToByteArray());

        Assert.False(read.HasHighQualityDays);
        Assert.False(read.HasEventDays);

        read.EventDays = 0;
        Assert.True(RetentionSettings.Parser.ParseFrom(read.ToByteArray()).HasEventDays);
    }

    [Fact]
    public void A_desired_configuration_survives_the_wire_with_its_cameras_and_their_logins()
    {
        DesiredConfiguration desired = Desired();

        DesiredConfiguration read = DesiredConfiguration.Parser.ParseFrom(desired.ToByteArray());

        Assert.Equal(desired, read);
        Assert.False(read.HasWriteQueueBudgetBytes);
        Assert.False(read.HasSpaceLimitBytes);
        Assert.Equal(7, read.Cameras[0].Retention.HighQualityDays);
        Assert.Equal(("viewer", "sim-password"), (read.Cameras[0].UserName, read.Cameras[0].Password));
    }

    [Fact]
    public void A_silence_that_was_not_set_is_told_apart_from_one_that_was()
    {
        // HostConfiguration leaves an unset silence to the ingest driver's default; so does the wire.
        var stream = new StreamSettings { Role = StreamRole.Main, Address = "rtsp://192.0.2.10/main" };

        Assert.False(StreamSettings.Parser.ParseFrom(stream.ToByteArray()).HasSilenceSeconds);

        stream.SilenceSeconds = 40;
        StreamSettings read = StreamSettings.Parser.ParseFrom(stream.ToByteArray());
        Assert.True(read.HasSilenceSeconds);
        Assert.Equal(40, read.SilenceSeconds);
    }

    [Fact]
    public void A_field_that_is_missing_reads_as_unspecified_in_every_enum_and_never_as_a_real_value()
    {
        Assert.Equal(StreamRole.Unspecified, default(StreamRole));
        Assert.Equal(SlowDiskPriority.Unspecified, default(SlowDiskPriority));
        Assert.Equal(StreamStatusState.Unspecified, default(StreamStatusState));
        Assert.Equal(AlertSeverity.Unspecified, default(AlertSeverity));

        // And for every enum there is or will be, read from the file's own description.
        Assert.All(MediaCoreReflection.Descriptor.EnumTypes, type =>
        {
            EnumValueDescriptor zero = type.FindValueByNumber(0);
            Assert.NotNull(zero);
            Assert.EndsWith("_UNSPECIFIED", zero.Name, StringComparison.Ordinal);
        });
        Assert.Equal(StreamRole.Unspecified, new StreamSettings().Role);
        Assert.Equal(StreamRole.Unspecified, StreamSettings.Parser.ParseFrom(new StreamSettings { Address = "rtsp://192.0.2.10/main" }.ToByteArray()).Role);
    }

    [Fact]
    public void No_field_is_required_so_an_empty_message_of_every_kind_is_written_and_read()
    {
        Assert.All(MediaCoreReflection.Descriptor.MessageTypes, type =>
        {
            IMessage empty = type.Parser.ParseFrom(ByteString.Empty);

            Assert.Equal(0, empty.CalculateSize());
            Assert.Equal(empty, type.Parser.ParseFrom(empty.ToByteArray()));
        });
    }

    [Fact]
    public void A_field_this_side_does_not_know_is_carried_and_does_not_break_the_message()
    {
        // What a newer peer would send: the known fields, then a field numbered 1000 that this build has never heard of.
        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            new ApplyReply { AppliedVersion = 7, StreamsStarted = 2 }.WriteTo(output);
            output.WriteTag(1000, WireFormat.WireType.LengthDelimited);
            output.WriteString("from a later revision");
        }

        ApplyReply read = ApplyReply.Parser.ParseFrom(stream.ToArray());

        Assert.Equal((7L, 2), (read.AppliedVersion, read.StreamsStarted));
        Assert.Equal(stream.ToArray(), read.ToByteArray());
    }

    [Fact]
    public void An_enum_value_this_side_does_not_know_is_read_as_a_number_that_names_nothing()
    {
        // What a newer peer would send. The reader's rule is to treat it as unspecified; it must first be readable.
        var sent = new StreamStatus { CameraId = "gate", State = (StreamStatusState)99 };

        StreamStatus read = StreamStatus.Parser.ParseFrom(sent.ToByteArray());

        Assert.Equal("gate", read.CameraId);
        Assert.False(Enum.IsDefined(read.State));
        Assert.NotEqual(StreamStatusState.Receiving, read.State);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(7, true)]
    public void Only_a_media_core_of_revision_two_or_later_keeps_locked_footage(int revision, bool keeps)
    {
        Assert.Equal(keeps, ContractRevision.KeepsLockedFootage(new StatusReply { ContractRevision = revision }));
        Assert.False(ContractRevision.KeepsLockedFootage(null));
        Assert.True(ContractRevision.KeepsLockedFootage(new StatusReply { ContractRevision = ContractRevision.Current }));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(7, true)]
    public void Only_a_media_core_of_revision_three_or_later_keeps_event_footage(int revision, bool keeps)
    {
        Assert.Equal(keeps, ContractRevision.KeepsEventFootage(new StatusReply { ContractRevision = revision }));
        Assert.False(ContractRevision.KeepsEventFootage(null));
        Assert.True(ContractRevision.KeepsEventFootage(new StatusReply { ContractRevision = ContractRevision.Current }));
    }

    [Fact]
    public void A_status_from_a_core_that_holds_no_event_footage_reads_as_an_empty_digest()
    {
        Assert.True(new StatusReply().EventFootageDigest.IsEmpty);
        Assert.False(new CameraEventFootage().HasOpenFromUnixMs);
    }

    [Fact]
    public void The_revision_a_peer_did_not_send_reads_as_zero_which_stands_for_the_first()
    {
        Assert.Equal(0, new StatusReply().ContractRevision);
        Assert.Equal(0, new DesiredConfiguration().ContractRevision);
        Assert.Equal(1, ContractRevision.Of(new StatusReply()));
        Assert.Equal(1, ContractRevision.Of(new DesiredConfiguration()));
        Assert.Equal(3, ContractRevision.Of(new StatusReply { ContractRevision = 3 }));
        Assert.Equal(1, ContractRevision.Of(new DesiredConfiguration { ContractRevision = -4 }));
        Assert.True(ContractRevision.Current >= 1);
    }

    [Fact]
    public void Every_field_that_holds_a_login_is_marked_and_no_other_is()
    {
        // The mark is what a reader of the file, and a runtime that acts on it, goes by. A new
        // message that carries a login is added here and to the carriers of ContractLogTests.
        string[] marked =
        [
            .. MediaCoreReflection.Descriptor.MessageTypes
                .SelectMany(type => type.Fields.InFieldNumberOrder())
                .Where(field => field.GetOptions()?.DebugRedact == true)
                .Select(field => field.FullName)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(
            [
                "bullseye.media.v1.BackchannelProbeRequest.password",
                "bullseye.media.v1.BackchannelProbeRequest.user_name",
                "bullseye.media.v1.CameraSettings.password",
                "bullseye.media.v1.CameraSettings.user_name",
                "bullseye.media.v1.PreviewRequest.password",
                "bullseye.media.v1.PreviewRequest.user_name",
                "bullseye.media.v1.TalkTarget.password",
                "bullseye.media.v1.TalkTarget.user_name",
            ],
            marked);
    }
}
