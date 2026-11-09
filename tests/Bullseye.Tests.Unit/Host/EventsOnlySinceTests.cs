using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// When each camera became Events only: recorded by the media core at the apply that turns the hold on, kept while it
/// stays on, cleared when it goes off, and the latest switch taken.
/// </summary>
public class EventsOnlySinceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 8, 0, 0, TimeSpan.Zero);
    private static readonly CameraRetention Always = CoreConfiguration.DefaultRetention;
    private static readonly CameraRetention EventsOnly = Always with { EventsOnlyHold = TimeSpan.FromMinutes(10) };

    private static CoreCamera Camera(string id, CameraRetention retention) =>
        new(id, null, null, [new CoreStream(StreamRole.Main, new Uri($"rtsp://192.0.2.1/{id}"), TimeSpan.FromSeconds(20), true)], retention);

    private static CoreConfiguration Config(CameraRetention global, params CoreCamera[] cameras) =>
        CoreConfiguration.Empty with { Version = 1, GlobalRetention = global, Cameras = cameras };

    private static DateTimeOffset? Since(CoreConfiguration configuration, string id) =>
        configuration.Cameras.Single(camera => camera.Id == id).Retention.EventsOnlySince;

    [Fact]
    public void The_apply_that_turns_the_hold_on_records_its_time_and_a_changed_hold_keeps_it()
    {
        CoreConfiguration on = EventsOnlySince.Stamp(Config(Always, Camera("gate", Always)), Config(Always, Camera("gate", EventsOnly)), T0);
        CoreConfiguration longer = EventsOnlySince.Stamp(on, Config(Always, Camera("gate", EventsOnly with { EventsOnlyHold = TimeSpan.FromMinutes(30) })), T0.AddHours(1));

        Assert.Equal(T0, Since(on, "gate"));
        Assert.Equal(T0, Since(longer, "gate"));
    }

    [Fact]
    public void Always_events_only_always_events_only_takes_the_latest_switch()
    {
        CoreConfiguration running = Config(Always, Camera("gate", Always));
        running = EventsOnlySince.Stamp(running, Config(Always, Camera("gate", EventsOnly)), T0);
        running = EventsOnlySince.Stamp(running, Config(Always, Camera("gate", Always)), T0.AddHours(1));
        Assert.Null(Since(running, "gate"));

        running = EventsOnlySince.Stamp(running, Config(Always, Camera("gate", EventsOnly)), T0.AddHours(2));

        Assert.Equal(T0.AddHours(2), Since(running, "gate"));
    }

    [Fact]
    public void An_inherited_switch_global_first_then_the_cameras_own_is_recorded_for_each_camera_as_it_takes_effect()
    {
        // The control plane resolves the layers: the global Events only reaches both cameras, then the yard's own Always takes it back.
        CoreConfiguration running = Config(Always, Camera("gate", Always), Camera("yard", Always));
        running = EventsOnlySince.Stamp(running, Config(EventsOnly, Camera("gate", EventsOnly), Camera("yard", EventsOnly)), T0);
        running = EventsOnlySince.Stamp(running, Config(EventsOnly, Camera("gate", EventsOnly), Camera("yard", Always)), T0.AddHours(1));

        Assert.Equal((T0, (DateTimeOffset?)null), (Since(running, "gate"), Since(running, "yard")));
        Assert.Equal(((TimeSpan?)null, (DateTimeOffset?)null), (running.GlobalRetention.EventsOnlyHold, running.GlobalRetention.EventsOnlySince));

        // A camera added later under the global Events only becomes Events only when it is added.
        running = EventsOnlySince.Stamp(running, Config(EventsOnly, Camera("gate", EventsOnly), Camera("yard", Always), Camera("door", EventsOnly)), T0.AddHours(2));
        Assert.Equal((T0, T0.AddHours(2)), (Since(running, "gate"), Since(running, "door")));
    }

    [Fact]
    public void A_camera_removed_and_added_again_becomes_events_only_when_it_is_added_again()
    {
        CoreConfiguration running = EventsOnlySince.Stamp(Config(Always), Config(Always, Camera("gate", EventsOnly)), T0);
        running = EventsOnlySince.Stamp(running, Config(Always), T0.AddHours(1));
        running = EventsOnlySince.Stamp(running, Config(Always, Camera("gate", EventsOnly)), T0.AddHours(2));

        Assert.Equal(T0.AddHours(2), Since(running, "gate"));
    }

    [Fact]
    public void With_the_clock_behind_the_switch_is_never_before_the_newest_footage_the_camera_has()
    {
        // The clock was set back an hour: footage stamped up to now plus an hour was recorded before the switch, and keeps its retention.
        DateTimeOffset newest = T0.AddHours(1);

        CoreConfiguration running = EventsOnlySince.Stamp(Config(Always, Camera("gate", Always), Camera("yard", Always)), Config(Always, Camera("gate", EventsOnly), Camera("yard", EventsOnly)), T0, id => id == "gate" ? newest : T0.AddHours(-1));

        Assert.Equal((newest, T0), (Since(running, "gate"), Since(running, "yard")));
    }

    [Fact]
    public void The_global_retention_never_holds()
    {
        CoreConfiguration running = EventsOnlySince.Stamp(Config(Always), Config(EventsOnly), T0);

        Assert.Null(running.GlobalRetention.EventsOnlyHold);
    }

    [Fact]
    public void A_saved_time_is_kept_at_a_start_and_one_never_recorded_is_the_start()
    {
        // A start applies the saved configuration to a core that runs nothing.
        CoreConfiguration saved = Config(Always, Camera("gate", EventsOnly with { EventsOnlySince = T0 }), Camera("yard", EventsOnly));

        CoreConfiguration started = EventsOnlySince.Stamp(CoreConfiguration.Empty, saved, T0.AddDays(3));

        Assert.Equal((T0, T0.AddDays(3)), (Since(started, "gate"), Since(started, "yard")));
    }

    [Fact]
    public void A_configuration_without_events_only_is_returned_as_it_is()
    {
        CoreConfiguration next = Config(Always, Camera("gate", Always));

        Assert.Same(next, EventsOnlySince.Stamp(CoreConfiguration.Empty, next, T0));
    }
}
