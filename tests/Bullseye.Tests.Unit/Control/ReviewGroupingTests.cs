using Bullseye.Control.Domain.Objects;

namespace Bullseye.Tests.Unit.Control;

public sealed class ReviewGroupingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 29, 8, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void An_object_that_starts_within_thirty_seconds_of_the_item_end_joins_it()
    {
        var item = new ReviewSpan("a", At(0), At(60));

        ReviewChoice choice = ReviewGrouping.Choose(At(90), At(120), item, null);

        Assert.Equal(new ReviewChoice.Into("a", At(0), At(120)), choice);
    }

    [Fact]
    public void An_object_that_starts_later_opens_a_new_item()
    {
        var item = new ReviewSpan("a", At(0), At(60));

        ReviewChoice choice = ReviewGrouping.Choose(At(91), At(100), item, null);

        Assert.Equal(new ReviewChoice.New(At(91), At(100)), choice);
    }

    [Fact]
    public void An_open_item_takes_every_object_that_starts_within_its_maximum_length()
    {
        var open = new ReviewSpan("a", At(0), null);

        Assert.Equal(new ReviewChoice.Into("a", At(0), null), ReviewGrouping.Choose(At(600), At(700), open, null));
        Assert.Equal(new ReviewChoice.Into("a", At(0), null), ReviewGrouping.Choose(At(1800), null, open, null));
        Assert.IsType<ReviewChoice.New>(ReviewGrouping.Choose(At(1801), null, open, null));
    }

    [Fact]
    public void No_item_spans_more_than_thirty_minutes_and_the_next_object_opens_a_new_one()
    {
        // The object starts within Join of the item's end, but past the item's maximum length.
        var item = new ReviewSpan("a", At(0), At(1790));
        Assert.IsType<ReviewChoice.New>(ReviewGrouping.Choose(At(1810), At(1900), item, null));

        // One that joins and lasts longer than the item may grow it only to its maximum length.
        ReviewChoice grown = ReviewGrouping.Choose(At(1700), At(4000), item, null);
        Assert.Equal(new ReviewChoice.Into("a", At(0), At(1800)), grown);

        // An object longer than the maximum length opens an item no longer than it.
        Assert.Equal(new ReviewChoice.New(At(5000), At(6800)), ReviewGrouping.Choose(At(5000), At(9000), null, null));
    }

    [Fact]
    public void An_older_object_that_ends_just_before_a_newer_item_joins_it_and_moves_its_start_back()
    {
        var newer = new ReviewSpan("b", At(100), At(160));

        ReviewChoice choice = ReviewGrouping.Choose(At(60), At(80), null, newer);

        Assert.Equal(new ReviewChoice.Into("b", At(60), At(160)), choice);
    }

    [Fact]
    public void An_older_object_never_joins_an_open_later_item_and_its_own_item_ends_before_that_one_starts()
    {
        // The open item's real extent is unknown (its members may run on), so moving its start back could leave them outside its span.
        var open = new ReviewSpan("b", At(1800), null);

        ReviewChoice running = ReviewGrouping.Choose(At(0), null, null, open);
        ReviewChoice touching = ReviewGrouping.Choose(At(1700), At(1790), null, open);

        Assert.Equal(new ReviewChoice.New(At(0), At(1800) - ReviewGrouping.EndBefore), running);
        Assert.Equal(new ReviewChoice.New(At(1700), At(1790)), touching);
    }

    [Fact]
    public void An_older_object_far_from_any_item_opens_its_own_item_without_overlap()
    {
        var older = new ReviewSpan("a", At(0), At(10));
        var newer = new ReviewSpan("b", At(1000), At(1100));

        // Ended long before the newer item: its own item, its own times.
        Assert.Equal(new ReviewChoice.New(At(500), At(520)), ReviewGrouping.Choose(At(500), At(520), older, newer));

        // Still open, and too far from the newer item's end to join it: its item ends before the newer one starts.
        var later = new ReviewSpan("c", At(3000), At(3100));
        ReviewChoice open = ReviewGrouping.Choose(At(1200), null, newer, later);
        var made = Assert.IsType<ReviewChoice.New>(open);
        Assert.Equal(At(1200), made.Start);
        Assert.True(made.End < later.Start);
        Assert.True(made.End - made.Start <= ReviewGrouping.MaxLength);
    }
}
