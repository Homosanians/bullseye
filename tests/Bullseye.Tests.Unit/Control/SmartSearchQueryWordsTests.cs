using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1g Task 10 (D16): camera and zone names and day words are lifted out of a sentence into chips the user sees and can take back; the rest
/// is what is encoded. English and Russian.
/// </summary>
public sealed class SmartSearchQueryWordsTests
{
    // A Wednesday, 10:00 on the box's clock (UTC+3).
    private static readonly TimeZoneInfo Box = TimeZoneInfo.CreateCustomTimeZone("box", TimeSpan.FromHours(3), "box", "box");
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 7, 0, 0, TimeSpan.Zero);

    private static readonly QueryPlace[] Cameras = [new("cam-gate", "Gate"), new("cam-back", "Back gate"), new("cam-park", "Парковка")];
    private static readonly QueryPlace[] Zones = [new("z-porch", "Porch", "cam-gate")];

    private static readonly DateTimeOffset YesterdayStart = new(2026, 11, 17, 0, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void Yesterday_and_a_camera_name_become_chips_and_leave_the_encoded_text()
    {
        QuerySplit english = QueryWords.Split("a man in a red jacket at the Gate yesterday", Cameras, Zones, Now, Box);
        QuerySplit russian = QueryWords.Split("белая машина, парковка, вчера", Cameras, Zones, Now, Box);

        Assert.Equal("a man in a red jacket", english.Rest);
        Assert.Equal(
            [new QueryChip(QueryChip.Camera, "Gate", "cam-gate"), new QueryChip(QueryChip.Day, "yesterday", null, YesterdayStart, YesterdayStart.AddDays(1))],
            english.Chips);
        Assert.Equal("белая машина", russian.Rest);
        Assert.Equal(
            [new QueryChip(QueryChip.Camera, "парковка", "cam-park"), new QueryChip(QueryChip.Day, "вчера", null, YesterdayStart, YesterdayStart.AddDays(1))],
            russian.Chips);
    }

    [Fact]
    public void The_longest_name_wins_and_only_whole_words_are_lifted()
    {
        QuerySplit split = QueryWords.Split("a van by the back gate near the Porch", Cameras, Zones, Now, Box);

        Assert.Equal("a van", split.Rest);
        Assert.Equal([QueryChip.Camera, QueryChip.Zone], split.Chips.Select(chip => chip.Kind));
        Assert.Equal("cam-back", split.Chips[0].Id);
        // "Gatehouse" is no camera's name, and "today" inside "todays" is no day.
        Assert.Empty(QueryWords.Split("the gatehouse todays post", Cameras, Zones, Now, Box).Chips);
    }

    [Fact]
    public void A_name_several_cameras_share_lifts_a_chip_for_each()
    {
        QueryPlace[] cameras = [new("cam-a", "Entrance"), new("cam-b", "entrance"), new("cam-c", "Yard")];
        QueryPlace[] zones = [new("z-1", "Door", "cam-a"), new("z-2", "Door", "cam-c")];

        QuerySplit split = QueryWords.Split("a courier at the entrance by the door", cameras, zones, Now, Box);

        Assert.Equal("a courier", split.Rest);
        Assert.Equal(["cam-a", "cam-b"], split.Chips.Where(chip => chip.Kind == QueryChip.Camera).Select(chip => chip.Id));
        Assert.Equal(["z-1", "z-2"], split.Chips.Where(chip => chip.Kind == QueryChip.Zone).Select(chip => chip.Id));
    }

    [Fact]
    public void A_weekday_is_its_latest_day_today_included()
    {
        QueryChip monday = Assert.Single(QueryWords.Split("on Monday", Cameras, Zones, Now, Box).Chips);
        QueryChip wednesday = Assert.Single(QueryWords.Split("в среду", Cameras, Zones, Now, Box).Chips);

        Assert.Equal(new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.FromHours(3)), monday.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 18, 0, 0, 0, TimeSpan.FromHours(3)), wednesday.From);
        Assert.Equal(string.Empty, QueryWords.Split("в среду", Cameras, Zones, Now, Box).Rest);
    }

    [Theory]
    [InlineData("a car parked in an entrance")]
    [InlineData("this dune at night")]
    [InlineData("машина и эта подъездная")]
    public void A_name_used_as_an_ordinary_noun_after_an_article_stays_in_the_sentence(string sentence)
    {
        QueryPlace[] cameras = [new("cam-drive", "Dune"), new("cam-in", "Подъездная")];

        QuerySplit split = QueryWords.Split(sentence, cameras, [], Now, Box);

        Assert.Empty(split.Chips);
        Assert.Equal(sentence, split.Rest);
    }

    [Theory]
    [InlineData("a car parked in the dune", "a car parked")]
    [InlineData("a car in front of the dune", "a car")]
    [InlineData("car next to the dune", "car")]
    [InlineData("a car next to dune yesterday", "a car")]
    [InlineData("машина возле dune", "машина")]
    [InlineData("машина со стороны к dune", "машина со стороны")]
    public void A_lifted_name_leaves_no_preposition_or_article_hanging(string sentence, string rest)
    {
        QuerySplit split = QueryWords.Split(sentence, [new("cam-drive", "Dune")], [], Now, Box);

        Assert.Equal(rest, split.Rest);
        Assert.Contains(split.Chips, chip => chip.Id == "cam-drive");
    }

    [Theory]
    [InlineData("the red one yesterday", "the red one")]
    [InlineData("person with her yesterday", "person with her")]
    [InlineData("that one today", "that one")]
    [InlineData("мой сегодня", "мой")]
    public void A_lift_takes_no_word_of_the_sentence_with_it(string sentence, string rest)
    {
        Assert.Equal(rest, QueryWords.Split(sentence, Cameras, Zones, Now, Box).Rest);
    }

    [Fact]
    public void This_goes_with_the_day_it_names()
    {
        QuerySplit split = QueryWords.Split("a red car this monday", Cameras, Zones, Now, Box);

        Assert.Equal("a red car", split.Rest);
        Assert.Equal(QueryChip.Day, Assert.Single(split.Chips).Kind);
    }

    [Fact]
    public void A_preposition_inside_the_sentence_away_from_a_lift_is_left_alone()
    {
        QuerySplit split = QueryWords.Split("a man in a red jacket at the Gate", Cameras, Zones, Now, Box);

        Assert.Equal("a man in a red jacket", split.Rest);
    }

    [Fact]
    public void A_phrase_taken_back_stays_in_the_sentence()
    {
        QuerySplit split = QueryWords.Split("a red car at the Gate today", Cameras, Zones, Now, Box, keep: ["gate"]);

        Assert.Equal("a red car at the Gate", split.Rest);
        Assert.Equal(QueryChip.Day, Assert.Single(split.Chips).Kind);
    }
}
