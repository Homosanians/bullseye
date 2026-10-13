using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class WriteQueueBudgetTests
{
    private const long Mi = 1024 * 1024;

    [Theory]
    [InlineData(4L * 1024 * Mi, 256 * Mi)]   // the 4 GB recorder box
    [InlineData(16L * 1024 * Mi, 1024 * Mi)]
    [InlineData(512 * Mi, 64 * Mi)]          // 1/16 would be 32 MiB: the floor applies
    [InlineData(0, 64 * Mi)]                 // memory could not be read
    [InlineData(-1, 64 * Mi)]                // a nonsense reading is treated the same
    public void The_default_is_a_sixteenth_of_memory_and_at_least_64_MiB(long memory, long expected)
    {
        Assert.Equal(expected, WriteQueueBudget.DefaultBytes(memory));
    }

    [Fact]
    public void By_default_the_main_stream_gives_way_first_and_the_sub_stream_keeps_a_quarter()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.True(budget.TryReserve(StreamRole.Main, 75));
        Assert.False(budget.TryReserve(StreamRole.Main, 1));
        Assert.True(budget.TryReserve(StreamRole.Sub, 25));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
        Assert.Equal(100, budget.UsedBytes);
    }

    [Fact]
    public void Protecting_high_quality_turns_the_two_around()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectHighQuality);

        Assert.True(budget.TryReserve(StreamRole.Sub, 75));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
        Assert.True(budget.TryReserve(StreamRole.Main, 25));
    }

    [Fact]
    public void With_equal_priority_both_may_use_all_of_it()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);

        Assert.True(budget.TryReserve(StreamRole.Main, 60));
        Assert.True(budget.TryReserve(StreamRole.Sub, 40));
        Assert.False(budget.TryReserve(StreamRole.Main, 1));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
    }

    [Theory]
    [InlineData(StreamRole.Main, StreamRole.Sub)]
    [InlineData(StreamRole.Sub, StreamRole.Main)]
    public void With_equal_priority_whatever_one_gives_back_the_other_may_take(StreamRole holder, StreamRole other)
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        Assert.True(budget.TryReserve(holder, 100));
        Assert.False(budget.TryReserve(other, 1));

        budget.Release(1);

        Assert.True(budget.TryReserve(other, 1));
    }

    [Fact]
    public void The_protected_stream_can_fill_the_whole_budget_and_then_the_other_gets_nothing()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.True(budget.TryReserve(StreamRole.Sub, 100));
        Assert.False(budget.TryReserve(StreamRole.Main, 1));
    }

    [Fact]
    public void The_stream_that_gives_way_gets_nothing_until_the_queues_are_below_three_quarters()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        budget.TryReserve(StreamRole.Sub, 100);

        budget.Release(25);
        Assert.False(budget.TryReserve(StreamRole.Main, 1));

        budget.Release(1);
        Assert.True(budget.TryReserve(StreamRole.Main, 1));
        Assert.False(budget.TryReserve(StreamRole.Main, 1));
    }

    [Fact]
    public void However_hard_the_stream_that_gives_way_pushes_the_protected_quarter_stays_free()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        for (int i = 0; i < 1_000; i++)
        {
            budget.TryReserve(StreamRole.Main, 1 + (i % 9));
        }

        Assert.InRange(budget.UsedBytes, 67, 75);
        Assert.True(budget.TryReserve(StreamRole.Sub, 25));
    }

    [Fact]
    public void A_camera_with_only_the_stream_that_gives_way_still_stops_at_three_quarters()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.True(budget.TryReserve(StreamRole.Main, 75));
        Assert.False(budget.TryReserve(StreamRole.Main, 1));
        Assert.Equal(75, budget.UsedBytes);
    }

    [Fact]
    public void A_camera_with_only_the_protected_stream_may_use_all_of_it()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.True(budget.TryReserve(StreamRole.Sub, 100));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(5, 3)]
    [InlineData(7, 5)]
    [InlineData(8, 6)]
    [InlineData(long.MaxValue, 6917529027641081855)]   // exact where floating point would not be
    public void Three_quarters_of_the_budget_is_rounded_down(long total, long forTheOneThatGivesWay)
    {
        var budget = new WriteQueueBudget(total, WriteQueuePriority.ProtectLowQuality);

        if (forTheOneThatGivesWay > 0)
        {
            Assert.True(budget.TryReserve(StreamRole.Main, forTheOneThatGivesWay));
        }

        Assert.False(budget.TryReserve(StreamRole.Main, 1));
        Assert.True(budget.TryReserve(StreamRole.Sub, total - forTheOneThatGivesWay));
        Assert.Equal(total, budget.UsedBytes);
    }

    [Fact]
    public void What_is_released_can_be_reserved_again()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        budget.TryReserve(StreamRole.Main, 100);

        budget.Release(40);

        Assert.Equal(60, budget.UsedBytes);
        Assert.True(budget.TryReserve(StreamRole.Sub, 40));
    }

    [Fact]
    public void A_frame_larger_than_the_whole_budget_is_refused_and_nothing_is_counted()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);

        Assert.False(budget.TryReserve(StreamRole.Sub, 101));
        Assert.Equal(0, budget.UsedBytes);
    }

    [Theory]
    [InlineData(WriteQueuePriority.ProtectLowQuality)]
    [InlineData(WriteQueuePriority.ProtectHighQuality)]
    [InlineData(WriteQueuePriority.Equal)]
    public void A_frame_larger_than_the_whole_budget_is_refused_every_time_and_the_next_one_that_fits_is_taken(WriteQueuePriority priority)
    {
        var budget = new WriteQueueBudget(100, priority);

        foreach (StreamRole role in new[] { StreamRole.Main, StreamRole.Sub })
        {
            for (int i = 0; i < 3; i++)
            {
                Assert.False(budget.TryReserve(role, 101));
            }

            Assert.Equal(0, budget.UsedBytes);
            Assert.True(budget.TryReserve(role, 10));
            budget.Release(10);
        }
    }

    [Fact]
    public void A_size_that_would_overflow_the_count_is_refused()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        budget.TryReserve(StreamRole.Main, 1);

        Assert.False(budget.TryReserve(StreamRole.Main, long.MaxValue));
        Assert.False(budget.TryReserve(StreamRole.Sub, long.MaxValue - 1));
        Assert.Equal(1, budget.UsedBytes);
    }

    [Fact]
    public void Releasing_more_than_is_used_and_asking_for_nothing_or_less_are_bugs()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);

        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryReserve(StreamRole.Main, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.Release(-1));
        Assert.Throws<InvalidOperationException>(() => budget.Release(1));
    }

    [Fact]
    public void A_release_that_is_refused_changes_nothing()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        budget.TryReserve(StreamRole.Main, 30);

        Assert.Throws<InvalidOperationException>(() => budget.Release(31));
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.Release(-30));
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryReserve(StreamRole.Main, -5));

        Assert.Equal(30, budget.UsedBytes);
        budget.Release(30);
        Assert.Equal(0, budget.UsedBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void A_budget_of_nothing_or_less_is_refused(long total)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WriteQueueBudget(total, WriteQueuePriority.Equal));

        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectHighQuality);
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.Reconfigure(total, WriteQueuePriority.Equal));
        Assert.Equal(100, budget.TotalBytes);
        Assert.Equal(WriteQueuePriority.ProtectHighQuality, budget.Priority);
    }

    [Fact]
    public void A_priority_or_a_stream_that_does_not_exist_is_refused()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.Throws<ArgumentOutOfRangeException>(() => new WriteQueueBudget(100, (WriteQueuePriority)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.Reconfigure(50, (WriteQueuePriority)(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryReserve((StreamRole)2, 1));

        Assert.Equal(100, budget.TotalBytes);
        Assert.Equal(WriteQueuePriority.ProtectLowQuality, budget.Priority);
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_smaller_budget_applies_at_once_and_what_is_queued_stays_counted()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        budget.TryReserve(StreamRole.Main, 80);

        budget.Reconfigure(50, WriteQueuePriority.ProtectLowQuality);

        Assert.Equal(80, budget.UsedBytes);
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
        budget.Release(80);
        Assert.True(budget.TryReserve(StreamRole.Sub, 50));
    }

    [Fact]
    public void A_larger_budget_and_a_changed_priority_apply_to_the_next_frame()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        budget.TryReserve(StreamRole.Main, 75);
        Assert.False(budget.TryReserve(StreamRole.Main, 1));

        budget.Reconfigure(100, WriteQueuePriority.ProtectHighQuality);
        Assert.True(budget.TryReserve(StreamRole.Main, 25));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));

        budget.Reconfigure(200, WriteQueuePriority.ProtectHighQuality);
        Assert.Equal((200, WriteQueuePriority.ProtectHighQuality), (budget.TotalBytes, budget.Priority));
        Assert.True(budget.TryReserve(StreamRole.Sub, 50));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
        Assert.True(budget.TryReserve(StreamRole.Main, 50));
    }

    [Fact]
    public void Many_threads_never_reserve_more_than_the_budget()
    {
        var budget = new WriteQueueBudget(10_000, WriteQueuePriority.Equal);
        long peak = 0;

        Parallel.For(0, 16, _ =>
        {
            for (int i = 0; i < 20_000; i++)
            {
                if (budget.TryReserve(StreamRole.Main, 7))
                {
                    long used = budget.UsedBytes;
                    long seen;
                    while (used > (seen = Interlocked.Read(ref peak)) && Interlocked.CompareExchange(ref peak, used, seen) != seen)
                    {
                    }

                    budget.Release(7);
                }
            }
        });

        Assert.InRange(peak, 1, 10_000);
        Assert.Equal(0, budget.UsedBytes);
    }
}
