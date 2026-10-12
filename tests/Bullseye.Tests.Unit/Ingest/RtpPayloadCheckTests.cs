using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class RtpPayloadCheckTests
{
    private static bool H264(params byte[] payload) => RtpPayloadCheck.IsWellFormed(VideoCodec.H264, payload, false);

    private static bool H265(params byte[] payload) => RtpPayloadCheck.IsWellFormed(VideoCodec.H265, payload, false);

    [Fact]
    public void An_empty_payload_is_malformed()
    {
        Assert.False(H264());
        Assert.False(H265());
        Assert.False(H265(0x02));
    }

    [Fact]
    public void A_single_h264_unit_is_well_formed()
    {
        Assert.True(H264(0x65, 1, 2, 3));
        Assert.True(H264(0x41));
    }

    [Fact]
    public void An_h264_aggregation_packet_whose_units_fit_is_well_formed()
    {
        // STAP-A: one byte of header, then a 16-bit size and that many bytes per unit.
        Assert.True(H264(24, 0, 2, 0x67, 1, 0, 3, 0x68, 2, 3));
    }

    [Theory]
    [InlineData(new byte[] { 24, 0, 9, 0x67, 1 })] // claims nine bytes, has two
    [InlineData(new byte[] { 24, 0, 2, 0x67, 1, 0, 200, 0x68, 2, 3 })] // the second unit overruns
    [InlineData(new byte[] { 24, 0xFF, 0xFF, 0x67, 1, 2, 3 })]
    [InlineData(new byte[] { 24, 0, 0, 0x67, 1, 2 })] // a unit of no bytes
    [InlineData(new byte[] { 24 })]
    [InlineData(new byte[] { 24, 0, 1 })] // a size with nothing after it
    public void An_h264_aggregation_packet_whose_unit_overruns_is_malformed(byte[] payload)
    {
        Assert.False(H264(payload));
    }

    [Fact]
    public void An_h264_fragment_needs_its_two_header_bytes()
    {
        Assert.True(H264(28, 0x85, 1, 2));
        Assert.True(H264(28, 0x45));
        Assert.False(H264(28));
    }

    [Fact]
    public void A_single_h265_unit_is_well_formed()
    {
        Assert.True(H265(0x26, 0x01, 0xAF));
        Assert.True(H265(0x02, 0x01));
    }

    [Fact]
    public void An_h265_aggregation_packet_whose_units_fit_is_well_formed()
    {
        // Type 48: two bytes of header, then a 16-bit size and that many bytes per unit.
        Assert.True(H265(0x60, 0x01, 0, 3, 0x40, 0x01, 0x0C, 0, 2, 0x42, 0x01));
    }

    [Theory]
    [InlineData(new byte[] { 0x60, 0x01, 0, 30, 0x40, 0x01, 0x0C })] // claims thirty bytes, has three
    [InlineData(new byte[] { 0x60, 0x01, 0, 3, 0x40, 0x01, 0x0C, 0, 9, 0x42, 0x01 })] // the second unit overruns
    [InlineData(new byte[] { 0x60, 0x01, 0xFF, 0xFF, 0x40 })]
    [InlineData(new byte[] { 0x60, 0x01, 0, 1, 0x40 })] // a unit shorter than its own header
    [InlineData(new byte[] { 0x60, 0x01 })]
    [InlineData(new byte[] { 0x60, 0x01, 0 })]
    public void An_h265_aggregation_packet_whose_unit_overruns_is_malformed(byte[] payload)
    {
        Assert.False(H265(payload));
    }

    [Fact]
    public void An_h265_aggregation_packet_with_decoding_order_numbers_is_checked_past_them()
    {
        byte[] payload = [0x60, 0x01, 0, 7, 0, 3, 0x40, 0x01, 0x0C];

        Assert.True(RtpPayloadCheck.IsWellFormed(VideoCodec.H265, payload, hasDecodingOrderNumbers: true));
        Assert.False(RtpPayloadCheck.IsWellFormed(VideoCodec.H265, [0x60, 0x01, 0, 7, 0, 9, 0x40, 0x01, 0x0C], hasDecodingOrderNumbers: true));
    }

    [Fact]
    public void An_h265_fragment_needs_its_three_header_bytes()
    {
        Assert.True(H265(0x62, 0x01, 0x93, 1, 2));
        Assert.True(H265(0x62, 0x01, 0x53));
        Assert.False(H265(0x62, 0x01));
        Assert.False(RtpPayloadCheck.IsWellFormed(VideoCodec.H265, [0x62, 0x01, 0x93, 1], hasDecodingOrderNumbers: true));
    }
}

public class FrameAssemblyGuardTests
{
    [Fact]
    public void Packets_of_one_frame_that_ends_with_the_marker_pass()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);

        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 400, marker: false));
        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 400, marker: false));
        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 200, marker: true));
    }

    [Fact]
    public void The_count_starts_over_after_every_completed_frame()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);

        for (uint frame = 0; frame < 100; frame++)
        {
            Assert.Equal(FrameProgress.Continue, guard.Add(frame * 3600, 900, marker: true));
        }
    }

    [Fact]
    public void A_frame_that_passes_the_cap_without_a_marker_is_too_large()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 600, marker: false);

        Assert.Equal(FrameProgress.TooLarge, guard.Add(9000, 401, marker: false));
    }

    [Fact]
    public void After_too_large_the_count_starts_over_so_an_endless_frame_is_cut_again_and_again()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 1001, marker: false);

        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 600, marker: false));
        Assert.Equal(FrameProgress.TooLarge, guard.Add(9000, 600, marker: false));
    }

    [Fact]
    public void A_new_timestamp_before_the_marker_reports_the_change_and_starts_a_new_frame()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 900, marker: false);

        Assert.Equal(FrameProgress.TimestampChanged, guard.Add(12600, 900, marker: false));
        Assert.Equal(FrameProgress.Continue, guard.Add(12600, 50, marker: true));
    }

    [Fact]
    public void A_new_timestamp_after_the_marker_is_just_the_next_frame()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 900, marker: true);

        Assert.Equal(FrameProgress.Continue, guard.Add(12600, 900, marker: false));
    }

    [Fact]
    public void Reset_forgets_the_frame_in_progress()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 900, marker: false);

        guard.Reset();

        Assert.Equal(FrameProgress.Continue, guard.Add(12600, 900, marker: false));
    }
}
