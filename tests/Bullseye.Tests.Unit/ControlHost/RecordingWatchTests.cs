using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Which streams write their recordings, read from the recorder's status at each pass (the media core does not tell the
/// control host of its segments), and the events socket's <c>recording</c> message that tells the browsers.
/// </summary>
public sealed class RecordingWatchTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static Wire.StatusReply Status(params (string Camera, Wire.StreamStatusState State, long Written)[] streams)
    {
        var reply = new Wire.StatusReply();
        foreach (var (camera, state, written) in streams)
        {
            reply.Streams.Add(new Wire.StreamStatus { CameraId = camera, Role = Wire.StreamRole.Main, State = state, FramesWritten = written });
        }

        return reply;
    }

    private const Wire.StreamStatusState Receiving = Wire.StreamStatusState.Receiving;
    private const Wire.StreamStatusState Reconnecting = Wire.StreamStatusState.Reconnecting;

    [Fact]
    public void A_stream_first_seen_is_unknown_until_its_second_status_and_one_that_receives_without_writing_tells_nothing()
    {
        var watch = new RecordingWatch();
        // Receiving, with frames written before (a camera whose recording was turned off since).
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 100)), At));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 100)), At.AddSeconds(5)));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 100)), At.AddSeconds(10)));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 100)), At.AddSeconds(25)));
    }

    [Fact]
    public void A_stream_that_writes_once_a_fragment_does_not_flap_and_one_that_stops_writing_is_told_stopped_then_started()
    {
        var watch = new RecordingWatch();
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 100)), At));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 225)), At.AddSeconds(5)));
        // A fragment of 8 s: one pass without growth is no stop.
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 225)), At.AddSeconds(10)));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 400)), At.AddSeconds(15)));

        // No growth for two passes and more than 15 s: stopped, told once.
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 400)), At.AddSeconds(20)));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 400)), At.AddSeconds(25)));
        RecordingChange stopped = Assert.Single(watch.Observe(Status(("gate", Receiving, 400)), At.AddSeconds(31)));
        Assert.Equal(new RecordingChange("gate", "main", false, At.AddSeconds(31)), stopped);
        Assert.Empty(watch.Observe(Status(("gate", Reconnecting, 400)), At.AddSeconds(36)));

        // Back, and writing (its count started again from nothing).
        RecordingChange started = Assert.Single(watch.Observe(Status(("gate", Receiving, 40)), At.AddSeconds(41)));
        Assert.True(started.Started);
    }

    [Fact]
    public void A_stream_that_loses_its_camera_while_writing_is_told_stopped_at_once()
    {
        var watch = new RecordingWatch();
        watch.Observe(Status(("gate", Receiving, 100)), At);
        watch.Observe(Status(("gate", Receiving, 200)), At.AddSeconds(5));
        RecordingChange stopped = Assert.Single(watch.Observe(Status(("gate", Reconnecting, 200)), At.AddSeconds(10)));
        Assert.False(stopped.Started);
    }

    [Fact]
    public void A_stream_that_goes_and_a_recorder_that_does_not_answer_are_told_stopped()
    {
        var watch = new RecordingWatch();
        watch.Observe(Status(("gate", Receiving, 100), ("yard", Receiving, 100)), At);
        watch.Observe(Status(("gate", Receiving, 200), ("yard", Receiving, 200)), At.AddSeconds(5));

        RecordingChange gone = Assert.Single(watch.Observe(Status(("gate", Receiving, 300)), At.AddSeconds(10)));
        Assert.Equal(("yard", false), (gone.CameraId, gone.Started));

        RecordingChange lost = Assert.Single(watch.Lost(At.AddSeconds(15)));
        Assert.Equal(("gate", false), (lost.CameraId, lost.Started));
        // Back again: learnt afresh, nothing told.
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 400)), At.AddSeconds(20)));
        Assert.Empty(watch.Observe(Status(("gate", Receiving, 500)), At.AddSeconds(25)));
    }

    [Fact]
    public void A_listener_that_throws_costs_the_others_and_the_pass_nothing()
    {
        var watch = new RecordingWatch();
        var heard = new List<RecordingChange>();
        using IDisposable bad = watch.Subscribe(_ => throw new InvalidOperationException("listener broke"));
        using IDisposable good = watch.Subscribe(heard.Add);
        watch.Observe(Status(("gate", Receiving, 100)), At);
        watch.Observe(Status(("gate", Receiving, 200)), At.AddSeconds(5));

        Assert.Single(watch.Observe(Status(("gate", Reconnecting, 200)), At.AddSeconds(10)));
        Assert.Single(heard);
    }

    [Fact]
    public void The_events_socket_tells_a_change_only_to_a_viewer_who_may_see_the_camera_s_recordings()
    {
        using var harness = new LogsHarness();
        var watch = new RecordingWatch();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var admin = new Principal(User.Admin("admin-1"));
        var porchOnly = new Principal(User.Viewer("v", CameraScope.NoneExcept("porch")) with { Permissions = PermissionRules.Preset(AccessLevel.ViewOnly) });
        using var adminFeed = new EventStreamFeed(harness.Bus, admin, json, EventsApi.StreamQueueLength, () => { }, watch);
        using var porchFeed = new EventStreamFeed(harness.Bus, porchOnly, json, EventsApi.StreamQueueLength, () => { }, watch);
        // Sees the camera live, not its recordings: when it records is not told either.
        var liveOnly = new Principal(User.Viewer("l", CameraScope.All) with { Permissions = PermissionRules.Preset(AccessLevel.LiveOnly) });
        using var liveFeed = new EventStreamFeed(harness.Bus, liveOnly, json, EventsApi.StreamQueueLength, () => { }, watch);

        watch.Observe(Status(("gate", Receiving, 100)), At);
        watch.Observe(Status(("gate", Receiving, 200)), At.AddSeconds(5));
        watch.Observe(Status(("gate", Reconnecting, 200)), At.AddSeconds(10));

        Assert.True(adminFeed.Messages.TryRead(out byte[]? sent));
        using JsonDocument message = JsonDocument.Parse(Encoding.UTF8.GetString(sent!));
        Assert.Equal("recording", message.RootElement.GetProperty("type").GetString());
        JsonElement recording = message.RootElement.GetProperty("recording");
        Assert.Equal("gate", recording.GetProperty("cameraId").GetString());
        Assert.Equal("main", recording.GetProperty("role").GetString());
        Assert.Equal("stopped", recording.GetProperty("state").GetString());
        Assert.Equal(At.AddSeconds(10), recording.GetProperty("at").GetDateTimeOffset());
        Assert.False(porchFeed.Messages.TryRead(out _));
        Assert.False(liveFeed.Messages.TryRead(out _));
    }
}
