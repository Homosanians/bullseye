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
    public void A_weekday_is_its_latest_day_today_included()
    {
        QueryChip monday = Assert.Single(QueryWords.Split("on Monday", Cameras, Zones, Now, Box).Chips);
        QueryChip wednesday = Assert.Single(QueryWords.Split("в среду", Cameras, Zones, Now, Box).Chips);

        Assert.Equal(new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.FromHours(3)), monday.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 18, 0, 0, 0, TimeSpan.FromHours(3)), wednesday.From);
        Assert.Equal(string.Empty, QueryWords.Split("в среду", Cameras, Zones, Now, Box).Rest);
    }

    [Fact]
    public void A_phrase_taken_back_stays_in_the_sentence()
    {
        QuerySplit split = QueryWords.Split("a red car at the Gate today", Cameras, Zones, Now, Box, keep: ["gate"]);

        Assert.Equal("a red car at the Gate", split.Rest);
        Assert.Equal(QueryChip.Day, Assert.Single(split.Chips).Kind);
    }
}
