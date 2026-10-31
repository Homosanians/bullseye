using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public class PtzHomeStateTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 31, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_sent_move_makes_the_camera_away_and_moving()
    {
        var state = new PtzHomeState(reportsPosition: true);
        state.HomeReached(Start, positionMatches: true);

        state.MoveSent(Start.AddSeconds(10));

        Assert.True(state.Known);
        Assert.Equal((false, true), state.At(Start.AddSeconds(10)));
    }

    [Fact]
    public void Two_seconds_without_a_move_ends_moving_but_not_away()
    {
        var state = new PtzHomeState(reportsPosition: true);
        state.MoveSent(Start);
        state.MoveSent(Start.AddSeconds(1));

        Assert.Equal((false, true), state.At(Start.AddSeconds(2.9)));
        Assert.Equal((false, false), state.At(Start.AddSeconds(1) + PtzHomeState.SettleAfter));
        Assert.Equal(Start.AddSeconds(1) + PtzHomeState.SettleAfter, state.SettlesAt);
    }

    [Fact]
    public void A_go_home_with_a_matching_read_back_makes_it_home()
    {
        var state = new PtzHomeState(reportsPosition: true);
        state.MoveSent(Start);

        state.HomeReached(Start.AddSeconds(5), positionMatches: false);
        Assert.False(state.At(Start.AddSeconds(5)).AtHome);

        state.HomeReached(Start.AddSeconds(6), positionMatches: true);
        Assert.Equal((true, false), state.At(Start.AddSeconds(6)));
    }

    [Fact]
    public void A_poll_that_no_longer_matches_home_makes_it_away()
    {
        var state = new PtzHomeState(reportsPosition: true);
        state.PositionRead(Start, matchesHome: true);
        Assert.Equal((true, false), state.At(Start));

        // Someone else moved it, with the camera's own app or its patrol.
        state.PositionRead(Start.AddSeconds(30), matchesHome: false);
        Assert.Equal((false, false), state.At(Start.AddSeconds(30)));

        state.PositionRead(Start.AddSeconds(60), matchesHome: true);
        Assert.Equal((true, false), state.At(Start.AddSeconds(60)));
    }

    [Fact]
    public void A_read_during_a_move_is_not_taken_as_where_the_camera_rests()
    {
        var state = new PtzHomeState(reportsPosition: true);
        state.MoveSent(Start);

        // Passing through home on its way somewhere else.
        state.PositionRead(Start.AddSeconds(1), matchesHome: true);

        Assert.Equal((false, true), state.At(Start.AddSeconds(1)));
    }

    [Fact]
    public void A_camera_without_position_reporting_is_home_only_after_a_go_home()
    {
        var state = new PtzHomeState(reportsPosition: false);
        Assert.False(state.Known);

        state.MoveSent(Start);
        state.PositionRead(Start.AddSeconds(30), matchesHome: true);
        Assert.False(state.At(Start.AddSeconds(30)).AtHome);

        // Nothing read back can say otherwise: the go-home that the camera took is the fact.
        state.HomeReached(Start.AddSeconds(31), positionMatches: false);
        Assert.True(state.At(Start.AddSeconds(31)).AtHome);
    }

    [Fact]
    public void Nothing_is_known_before_a_move_a_go_home_or_a_read()
    {
        var state = new PtzHomeState(reportsPosition: true);

        Assert.False(state.Known);
        Assert.Null(state.SettlesAt);
    }
}
