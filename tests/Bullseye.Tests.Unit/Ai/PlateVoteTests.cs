using Bullseye.Ai.Domain.Plates;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1f Task 11: the per-character vote across a job's frames. Synthetic texts only.</summary>
public sealed class PlateVoteTests
{
    [Fact]
    public void Three_reads_of_one_plate_vote_to_the_majority_character_per_slot()
    {
        // Each read is wrong in a different slot; per slot two of three agree.
        PlateRead voted = PlateVote.Of([Read("AB12CD3", 0.9), Read("A812CD3", 0.9), Read("AB12C03", 0.9)])!;

        Assert.Equal("AB12CD3", voted.Text);
    }

    [Fact]
    public void The_vote_is_weighted_by_confidence()
    {
        // One sure read outweighs two doubtful ones in the slot they differ in.
        PlateRead voted = PlateVote.Of([Read("AB12CD3", 0.95), Read("A812CD3", 0.3), Read("A812CD3", 0.3)])!;

        Assert.Equal("AB12CD3", voted.Text);
    }

    [Fact]
    public void The_text_confidence_is_the_lowest_of_its_characters_and_of_the_pad_that_ends_it()
    {
        PlateSlot[] slots = [new('A', 0.99), new('B', 0.62), new('1', 0.97), new('_', 0.9), new('_', 0.2)];

        var read = new PlateRead(slots, '_');

        Assert.Equal("AB1", read.Text);
        Assert.Equal(0.62, read.Confidence, 6);

        // The end is doubtful (a character may have been dropped there): so is the read. Pads past it count for nothing.
        Assert.Equal(0.3, new PlateRead([new('A', 0.99), new('B', 0.62), new('_', 0.3), new('_', 0.1)], '_').Confidence, 6);
    }

    [Fact]
    public void A_character_the_reads_disagree_on_loses_the_dissenters_share_of_the_weight()
    {
        PlateRead agreed = PlateVote.Of([Read("AB1", 0.9), Read("AB1", 0.9), Read("AB1", 0.9)])!;
        PlateRead sureDissent = PlateVote.Of([Read("AB1", 0.95), Read("AB1", 0.95), Read("A81", 0.95)])!;
        PlateRead doubtfulDissent = PlateVote.Of([Read("AB1", 0.95), Read("AB1", 0.95), Read("A81", 0.1)])!;

        // Agreement keeps the reader's own confidence: the per-read calibration holds.
        Assert.Equal(0.9, agreed.Confidence, 6);

        // A sure frame that disagrees costs a third; a doubtful one costs little, in its own slot and in those it agrees on.
        Assert.Equal(2.0 / 3 * 0.95, sureDissent.Confidence, 6);
        Assert.Equal(1.9 / 2.0 * 0.95, doubtfulDissent.Confidence, 6);
        Assert.True(doubtfulDissent.Confidence >= 0.90);
    }

    [Fact]
    public void A_frame_that_missed_the_first_character_does_not_shift_the_others()
    {
        // The reader puts its characters left-aligned in its slots: a frame that misses the first one holds every later one a slot
        // early. Voted slot by slot, these reads made a text none of them read, at about half the confidence.
        PlateRead voted = PlateVote.Of([Read("ZZ42QQB", 0.9), Read("Z42QQB", 0.9), Read("ZZ42QQB", 0.9)])!;

        Assert.Equal("ZZ42QQB", voted.Text);

        // Only the missed character loses the dissenter's share; the rest keep the reader's confidence.
        Assert.Equal(2.0 / 3 * 0.9, voted.Confidence, 6);
    }

    [Fact]
    public void Frames_that_each_missed_a_different_character_vote_to_the_whole_text()
    {
        PlateRead voted = PlateVote.Of([Read("TW73KQ", 0.8), Read("W73KQ", 0.9), Read("TW7KQ", 0.9), Read("TW73Q", 0.9)])!;

        Assert.Equal("TW73KQ", voted.Text);

        // At each character one frame of four missed it: its weight is the dissent.
        Assert.Equal(((0.8 * 0.8) + (2 * 0.9 * 0.9)) / 3.5, voted.Confidence, 6);
    }

    [Fact]
    public void A_frame_that_read_one_character_twice_is_aligned_too()
    {
        PlateRead voted = PlateVote.Of([Read("PL5591", 0.9), Read("PL55591", 0.9), Read("PL5591", 0.9)])!;

        Assert.Equal("PL5591", voted.Text);

        // The character the anchor lacks is dissent: its weight joins the whole weight of the character before it.
        Assert.Equal(3 * 0.9 * 0.9 / (4 * 0.9), voted.Confidence, 6);
    }

    [Fact]
    public void A_character_most_frames_missed_is_dropped()
    {
        PlateRead voted = PlateVote.Of([Read("RT88Z", 0.9), Read("RT8Z", 0.9), Read("RT8Z", 0.9), Read("RT8Z", 0.9)])!;

        Assert.Equal("RT8Z", voted.Text);
        Assert.Equal(4 * 0.9 * 0.9 / (5 * 0.9), voted.Confidence, 6);
    }

    [Fact]
    public void The_order_the_frames_came_in_does_not_change_the_vote()
    {
        // Two equally sure reads, one a character longer: the anchors tie, and the longer one is taken whatever the order.
        PlateRead first = PlateVote.Of([Read("QB", 0.9), Read("B", 0.9)])!;
        PlateRead second = PlateVote.Of([Read("B", 0.9), Read("QB", 0.9)])!;

        Assert.Equal("QB", first.Text);
        Assert.Equal(first.Text, second.Text);
        Assert.Equal(first.Confidence, second.Confidence, 9);

        PlateRead[] reads = [Read("ZZ42QQB", 0.9), Read("Z42QQB", 0.8), Read("ZZ42Q0B", 0.7), Read("ZZ442QQB", 0.6)];
        PlateRead forward = PlateVote.Of(reads)!;
        PlateRead backward = PlateVote.Of([.. reads.Reverse()])!;
        Assert.Equal(forward.Text, backward.Text);
        Assert.Equal(forward.Confidence, backward.Confidence, 9);
    }

    [Fact]
    public void Only_reads_of_the_slot_count_most_reads_have_are_counted()
    {
        PlateRead seven = new([.. "WW11XX7".Select(c => new PlateSlot(c, 0.99))], '_');

        PlateRead voted = PlateVote.Of([seven, Read("ZZ42QQB", 0.9), Read("ZZ42QQB", 0.9)])!;

        Assert.Equal("ZZ42QQB", voted.Text);
        Assert.Equal(0.9, voted.Confidence, 6);
        Assert.Equal(9, voted.Slots.Count);
    }

    [Fact]
    public void The_pad_and_slots_come_from_a_read_with_characters()
    {
        PlateRead empty = new([.. Enumerable.Repeat(new PlateSlot('#', 0.99), 9)], '#');

        PlateRead voted = PlateVote.Of([empty, Read("ZZ42QQB", 0.9)])!;

        Assert.Equal('_', voted.Pad);
        Assert.Equal("ZZ42QQB", voted.Text);
    }

    [Fact]
    public void Reads_without_a_character_take_no_part()
    {
        PlateRead voted = PlateVote.Of([Read(string.Empty, 0.9), Read("GH12", 0.8)])!;
        PlateRead nothing = PlateVote.Of([Read(string.Empty, 0.9)])!;

        Assert.Equal("GH12", voted.Text);
        Assert.Equal(0.8, voted.Confidence, 6);
        Assert.Equal(string.Empty, nothing.Text);
    }

    [Fact]
    public void One_read_votes_to_itself_and_none_to_nothing()
    {
        PlateRead one = Read("XY987", 0.8);

        Assert.Equal(one.Text, PlateVote.Of([one])!.Text);
        Assert.Equal(one.Confidence, PlateVote.Of([one])!.Confidence, 6);
        Assert.Null(PlateVote.Of([]));
    }

    /// <summary>A read of nine slots, the text left-aligned and padded with <c>_</c>.</summary>
    internal static PlateRead Read(string text, double confidence) =>
        new([.. Enumerable.Range(0, 9).Select(i => i < text.Length ? new PlateSlot(text[i], confidence) : new PlateSlot('_', 0.99))], '_');
}
