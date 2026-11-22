using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public class CameraStateTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 22, 9, 0, 0, TimeSpan.Zero);

    private static CameraRecord Gate { get; } = new("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Start);

    private static CameraRecord WithOfferedCertificate(CameraCertificate? trusted) =>
        Gate with { Certificate = trusted, OfferedCertificate = new CameraCertificate(new string('A', 64), "CN=other", Start, Start.AddYears(1)) };

    private static Wire.StatusReply Status(params Wire.StreamStatusState[] states)
    {
        var reply = new Wire.StatusReply();
        Wire.StreamRole[] roles = [Wire.StreamRole.Main, Wire.StreamRole.Sub];
        for (int i = 0; i < states.Length; i++)
        {
            reply.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = roles[i], State = states[i] });
        }

        return reply;
    }

    private static string StateOf(CameraRecord camera, Wire.StatusReply? status, CameraStateInput input, RecordingMode mode = RecordingMode.Always) =>
        DeviceStateOf(DeviceApiModel(camera, status, input, mode));

    private static string DeviceStateOf(DeviceModel model) => model.Status;

    private static DeviceModel DeviceApiModel(CameraRecord camera, Wire.StatusReply? status, CameraStateInput input, RecordingMode mode = RecordingMode.Always) =>
        DeviceApi.Model(camera, status, BuiltInDefaults.Settings with { Mode = mode }, input);

    private static CameraStateInput Input(TimeSpan notReceivingFor, TimeSpan? offlineAfter = null, bool needsLogin = false) =>
        new(Start, offlineAfter ?? CameraStates.DefaultStreamDownAfter, needsLogin, Start - notReceivingFor);

    [Fact]
    public void A_camera_the_media_core_does_not_list_yet_is_connecting()
    {
        Assert.Equal("connecting", StateOf(Gate, new Wire.StatusReply(), Input(TimeSpan.Zero)));
    }

    [Fact]
    public void A_camera_with_a_receiving_stream_is_online()
    {
        Assert.Equal("online", StateOf(Gate, Status(Wire.StreamStatusState.Receiving, Wire.StreamStatusState.Stopped), Input(TimeSpan.Zero)));
    }

    [Theory]
    [InlineData(0, "connecting")]
    [InlineData(29, "connecting")]
    [InlineData(30, "unreachable")]
    [InlineData(600, "unreachable")]
    public void A_camera_that_is_reconnecting_is_connecting_until_the_offline_delay_and_unreachable_from_it(int seconds, string expected)
    {
        Assert.Equal(expected, StateOf(Gate, Status(Wire.StreamStatusState.Reconnecting), Input(TimeSpan.FromSeconds(seconds))));
    }

    [Theory]
    [InlineData(29, "connecting")]
    [InlineData(30, "unreachable")]
    public void A_cameras_own_offline_delay_is_respected(int seconds, string expected)
    {
        Assert.Equal(expected, StateOf(Gate, Status(Wire.StreamStatusState.Reconnecting), Input(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(30))));
    }

    [Fact]
    public void A_camera_whose_login_is_refused_needs_attention_and_says_why()
    {
        DeviceModel model = DeviceApiModel(Gate, Status(Wire.StreamStatusState.Reconnecting), Input(TimeSpan.Zero, needsLogin: true));

        Assert.Equal("needs-attention", model.Status);
        Assert.Contains("login cannot be opened", model.StatusReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_whose_certificate_changed_needs_attention_and_says_why()
    {
        DeviceModel model = DeviceApiModel(WithOfferedCertificate(null), Status(Wire.StreamStatusState.Connecting), Input(TimeSpan.Zero));

        Assert.Equal("needs-attention", model.Status);
        Assert.Contains("certificate", model.StatusReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_that_still_receives_needs_nothing_even_when_its_login_cannot_be_opened()
    {
        Assert.Equal("online", StateOf(Gate, Status(Wire.StreamStatusState.Receiving), Input(TimeSpan.Zero, needsLogin: true)));
    }

    [Fact]
    public void A_camera_set_never_to_record_is_disabled()
    {
        Assert.Equal("disabled", StateOf(Gate, new Wire.StatusReply(), Input(TimeSpan.FromHours(1)), RecordingMode.Never));
    }

    [Fact]
    public void A_missing_status_is_unknown()
    {
        Assert.Equal("unknown", StateOf(Gate, null, Input(TimeSpan.Zero)));
    }

    [Fact]
    public void The_clock_starts_a_camera_as_connecting_and_makes_it_unreachable_after_the_delay_and_resets_on_receiving()
    {
        var time = new ManualTimeProvider(Start);
        var states = new CameraStates(time);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Reconnecting);

        Assert.Equal("connecting", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Status);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal("connecting", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Status);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("unreachable", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Status);

        Wire.StatusReply up = Status(Wire.StreamStatusState.Receiving);
        Assert.Equal("online", DeviceApi.Model(Gate, up, BuiltInDefaults.Settings, states.InputOf(Gate, up, false)).Status);
        Assert.Equal("connecting", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Status);
    }

    [Fact]
    public void A_camera_that_received_and_stopped_is_dropped_while_one_that_never_received_is_only_starting()
    {
        var time = new ManualTimeProvider(Start);
        var states = new CameraStates(time);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Reconnecting);
        Wire.StatusReply up = Status(Wire.StreamStatusState.Receiving);

        Assert.False(DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Dropped);
        _ = states.InputOf(Gate, up, false);
        DeviceModel dropped = DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false));
        Assert.Equal(("connecting", true), (dropped.Status, dropped.Dropped));
        time.Advance(TimeSpan.FromSeconds(30));
        dropped = DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false));
        Assert.Equal(("unreachable", true), (dropped.Status, dropped.Dropped));
        Assert.False(DeviceApi.Model(Gate, up, BuiltInDefaults.Settings, states.InputOf(Gate, up, false)).Dropped);
    }

    [Fact]
    public void The_cameras_own_offline_after_sets_when_it_turns_unreachable()
    {
        var time = new ManualTimeProvider(Start);
        var states = new CameraStates(time);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Reconnecting);
        EffectiveSettings quick = BuiltInDefaults.Settings with { StreamDownAfter = TimeSpan.FromSeconds(10) };

        _ = states.Model(Gate, new MediaLinkSnapshot(true, down, null, null, System.Collections.Frozen.FrozenSet<string>.Empty, null), quick);
        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal("unreachable", states.Model(Gate, new MediaLinkSnapshot(true, down, null, null, System.Collections.Frozen.FrozenSet<string>.Empty, null), quick).Status);
    }

    [Fact]
    public void A_restarted_control_host_starts_a_dark_camera_as_connecting_again()
    {
        var time = new ManualTimeProvider(Start);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Stopped);
        var before = new CameraStates(time);
        _ = before.InputOf(Gate, down, false);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal("unreachable", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, before.InputOf(Gate, down, false)).Status);

        var after = new CameraStates(time);

        Assert.Equal("connecting", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, after.InputOf(Gate, down, false)).Status);
    }

    [Fact]
    public void Not_knowing_the_status_neither_starts_nor_resets_the_count()
    {
        var time = new ManualTimeProvider(Start);
        var states = new CameraStates(time);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Connecting);
        _ = states.InputOf(Gate, down, false);
        time.Advance(TimeSpan.FromSeconds(90));

        CameraStateInput unknown = states.InputOf(Gate, null, false);

        Assert.Equal(Start, unknown.NotReceivingSince);
    }

    [Fact]
    public void A_deleted_camera_is_forgotten_and_starts_again_if_its_id_comes_back()
    {
        var time = new ManualTimeProvider(Start);
        var states = new CameraStates(time);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Connecting);
        _ = states.InputOf(Gate, down, false);
        time.Advance(TimeSpan.FromMinutes(5));

        states.Forget("gate");

        Assert.Equal("connecting", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Status);
    }

    [Fact]
    public void A_camera_set_to_never_does_not_age_and_starts_as_connecting_when_switched_on()
    {
        var time = new ManualTimeProvider(Start);
        var states = new CameraStates(time);
        Wire.StatusReply down = Status(Wire.StreamStatusState.Connecting);
        _ = states.InputOf(Gate, down, false);
        time.Advance(TimeSpan.FromMinutes(5));

        _ = states.InputOf(Gate, down, false, disabled: true);
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal("connecting", DeviceApi.Model(Gate, down, BuiltInDefaults.Settings, states.InputOf(Gate, down, false)).Status);
    }
}
