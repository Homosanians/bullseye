using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Security;

namespace Bullseye.Tests.Unit.Security;

public sealed class GlobalIdsTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Global_ids_sort_by_time_and_carry_eighty_random_bits()
    {
        using var random = RandomNumberGenerator.Create();
        string[] ids = [.. Enumerable.Range(0, 200).Select(step => GlobalIds.New(Start.AddMilliseconds(step * 7), random))];

        // Later ids sort after earlier ones, whatever the random part says.
        Assert.Equal(ids, ids.Order(StringComparer.Ordinal));
        Assert.All(ids, id => Assert.Equal(GlobalIds.Length, id.Length));
        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{32}$", id));

        // 80 bits: all twenty hex digits vary, and the top digit reaches the high half of its range.
        string[] sameMillisecond = [.. Enumerable.Range(0, 2_000).Select(_ => GlobalIds.New(Start, random))];
        for (int digit = 12; digit < 32; digit++)
        {
            Assert.True(sameMillisecond.Select(id => id[digit]).Distinct().Count() >= 14, $"Hex digit {digit} hardly varies.");
        }

        Assert.Contains(sameMillisecond, id => id[12] >= '8');
        Assert.Contains(sameMillisecond, id => id[31] is '1' or '3' or '5' or '7' or '9' or 'b' or 'd' or 'f');
    }

    [Fact]
    public void The_time_part_is_the_one_an_event_id_begins_with()
    {
        using var random = RandomNumberGenerator.Create();

        string id = GlobalIds.New(Start, random);

        Assert.StartsWith(EventIds.Prefix(Start), id, StringComparison.Ordinal);
        Assert.Equal(EventIds.Prefix(Start), GlobalIds.Prefix(Start));
    }

    [Fact]
    public void A_million_ids_of_one_millisecond_never_collide()
    {
        using var random = RandomNumberGenerator.Create();
        var seen = new HashSet<string>(1_000_000, StringComparer.Ordinal);

        for (int count = 0; count < 1_000_000; count++)
        {
            Assert.True(seen.Add(GlobalIds.New(Start, random)), "Two ids of one millisecond were the same.");
        }
    }

    [Fact]
    public void A_start_before_the_epoch_is_made_to_zero()
    {
        using var random = RandomNumberGenerator.Create();

        Assert.StartsWith("000000000000", GlobalIds.New(DateTimeOffset.UnixEpoch.AddDays(-1), random), StringComparison.Ordinal);
    }
}
