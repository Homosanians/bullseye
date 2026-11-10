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
    public void The_text_confidence_is_the_lowest_character_confidence()
    {
        PlateSlot[] slots = [new('A', 0.99), new('B', 0.62), new('1', 0.97), new('_', 0.2)];

        var read = new PlateRead(slots, '_');

        Assert.Equal("AB1", read.Text);
        Assert.Equal(0.62, read.Confidence, 6);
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
