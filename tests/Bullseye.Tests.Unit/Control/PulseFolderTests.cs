using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

public class PulseFolderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);

    [Fact]
    public void Pulses_inside_the_end_timeout_are_one_event()
    {
        var folder = new PulseFolder();

        PulseAction start = Assert.Single(folder.Pulse("s", "person", "k", T0, Ten));
        for (int i = 1; i <= 50; i++)
        {
            Assert.Empty(folder.Pulse("s", "person", "k", T0 + TimeSpan.FromSeconds(i * 0.5), Ten));
        }

        Assert.Equal((PulseChange.Started, T0), (start.Change, start.At));
        Assert.Empty(folder.Advance(T0 + TimeSpan.FromSeconds(30)));
        PulseAction end = Assert.Single(folder.Advance(T0 + TimeSpan.FromSeconds(25) + Ten));
        Assert.Equal((PulseChange.Ended, T0 + TimeSpan.FromSeconds(25) + Ten), (end.Change, end.At));
        Assert.Equal(0, folder.Count);
    }

    [Fact]
    public void A_pulse_after_the_timeout_starts_a_new_event_and_the_old_one_ended_at_its_last_pulse_plus_the_timeout()
    {
        var folder = new PulseFolder();
        folder.Pulse("s", "person", "k", T0, Ten);
        folder.Pulse("s", "person", "k", T0 + TimeSpan.FromSeconds(4), Ten);

        IReadOnlyList<PulseAction> actions = folder.Pulse("s", "person", "k", T0 + TimeSpan.FromSeconds(60), Ten);

        Assert.Equal(2, actions.Count);
        Assert.Equal((PulseChange.Ended, T0 + TimeSpan.FromSeconds(14)), (actions[0].Change, actions[0].At));
        Assert.Equal((PulseChange.Started, T0 + TimeSpan.FromSeconds(60)), (actions[1].Change, actions[1].At));
        Assert.Equal(1, folder.Count);
    }

    [Fact]
    public void Advance_ends_what_has_been_quiet_at_the_time_it_ended_and_not_at_the_time_it_was_noticed()
    {
        var folder = new PulseFolder();
        folder.Pulse("s", "person", "k", T0, Ten);

        PulseAction end = Assert.Single(folder.Advance(T0 + TimeSpan.FromMinutes(5)));

        Assert.Equal(T0 + Ten, end.At);
        Assert.Null(folder.NextEnd);
    }

    [Fact]
    public void Two_keys_are_two_events()
    {
        var folder = new PulseFolder();

        Assert.Single(folder.Pulse("s", "person", "zone 1", T0, Ten));
        Assert.Single(folder.Pulse("s", "person", "zone 2", T0 + TimeSpan.FromSeconds(1), Ten));

        Assert.Equal(2, folder.Count);
        Assert.Equal(T0 + Ten, folder.NextEnd);
    }

    [Fact]
    public void Pulses_of_two_sources_with_the_same_kind_are_two_events()
    {
        var folder = new PulseFolder();

        Assert.Single(folder.Pulse(CameraEventSources.ProfileT, "motion", "k", T0, Ten));
        Assert.Single(folder.Pulse(CameraEventSources.ProfileM, "motion", "k", T0, Ten));

        Assert.Equal(2, folder.Count);
    }

    [Fact]
    public void A_camera_that_names_a_new_key_every_time_cannot_grow_the_folder_without_end()
    {
        var folder = new PulseFolder();
        for (int i = 0; i < PulseFolder.MaxOpen + 20; i++)
        {
            folder.Pulse("s", "person", $"k{i}", T0, Ten);
        }

        Assert.Equal(PulseFolder.MaxOpen, folder.Count);
        Assert.Equal(20, folder.Refused);
    }

    [Fact]
    public void A_pulse_that_arrives_late_and_out_of_order_does_not_move_the_last_pulse_back()
    {
        var folder = new PulseFolder();
        folder.Pulse("s", "person", "k", T0 + TimeSpan.FromSeconds(5), Ten);

        Assert.Empty(folder.Pulse("s", "person", "k", T0 + TimeSpan.FromSeconds(2), Ten));

        Assert.Equal(T0 + TimeSpan.FromSeconds(15), folder.NextEnd);
    }
}
