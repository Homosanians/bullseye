using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class WriteQueueBudgetTests
{
    private const long Mi = 1024 * 1024;

    /// <summary>Reserves, and says whether it was taken.</summary>
    private static bool Take(WriteQueueBudget budget, StreamRole role, long bytes) => budget.TryReserve(role, bytes, out _);

    /// <summary>Reserves what must fit, and returns the reservation.</summary>
    private static WriteQueueReservation Hold(WriteQueueBudget budget, StreamRole role, long bytes)
    {
        Assert.True(budget.TryReserve(role, bytes, out WriteQueueReservation? reservation, out WriteQueueRefusal refusal));
        Assert.Equal(WriteQueueRefusal.None, refusal);
        Assert.Equal((role, bytes, false), (reservation!.Role, reservation.Bytes, reservation.IsReleased));
        return reservation;
    }

    /// <summary>Asks for what must be refused, and returns why it was.</summary>
    private static WriteQueueRefusal Why(WriteQueueBudget budget, StreamRole role, long bytes)
    {
        WriteQueueUsage before = budget.Snapshot();
        Assert.False(budget.TryReserve(role, bytes, out WriteQueueReservation? reservation, out WriteQueueRefusal refusal));
        Assert.Null(reservation);
        Assert.Equal(before, budget.Snapshot());
        return refusal;
    }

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

        Assert.True(Take(budget, StreamRole.Main, 75));
        Assert.False(Take(budget, StreamRole.Main, 1));
        Assert.True(Take(budget, StreamRole.Sub, 25));
        Assert.False(Take(budget, StreamRole.Sub, 1));
        Assert.Equal(100, budget.UsedBytes);
    }

    [Fact]
    public void Protecting_high_quality_turns_the_two_around()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectHighQuality);

        Assert.True(Take(budget, StreamRole.Sub, 75));
        Assert.False(Take(budget, StreamRole.Sub, 1));
        Assert.True(Take(budget, StreamRole.Main, 25));
    }

    [Fact]
    public void With_equal_priority_both_may_use_all_of_it()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);

        Assert.True(Take(budget, StreamRole.Main, 60));
        Assert.True(Take(budget, StreamRole.Sub, 40));
        Assert.False(Take(budget, StreamRole.Main, 1));
        Assert.False(Take(budget, StreamRole.Sub, 1));
    }

    [Theory]
    [InlineData(StreamRole.Main, StreamRole.Sub)]
    [InlineData(StreamRole.Sub, StreamRole.Main)]
    public void With_equal_priority_one_may_hold_all_of_it_and_whatever_it_gives_back_the_other_may_take(StreamRole holder, StreamRole other)
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        Hold(budget, holder, 99);
        WriteQueueReservation last = Hold(budget, holder, 1);
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, other, 1));

        last.Release();

        Assert.True(Take(budget, other, 1));
    }

    [Fact]
    public void The_protected_stream_can_fill_the_whole_budget_and_then_the_other_gets_nothing()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.True(Take(budget, StreamRole.Sub, 100));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Main, 1));
    }

    [Fact]
    public void The_three_quarters_are_of_the_bytes_the_stream_that_gives_way_holds_itself()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        WriteQueueReservation sub = Hold(budget, StreamRole.Sub, 60);

        // Sub's 60 are not main's: main may have all of the 40 that are free.
        Assert.True(Take(budget, StreamRole.Main, 40));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Main, 1));

        // With sub's bytes written, main goes on to its own three quarters and no further.
        sub.Release();
        Assert.True(Take(budget, StreamRole.Main, 35));
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(budget, StreamRole.Main, 1));
        Assert.True(Take(budget, StreamRole.Sub, 25));
    }

    [Fact]
    public void When_the_disk_stalls_the_main_stream_gets_six_keyframes_of_eight_and_the_sub_stream_is_never_refused()
    {
        // The order of frames Task 21's recording-feed test sends while nothing is written.
        const long Key = 1_000;
        var budget = new WriteQueueBudget(8 * Key, WriteQueuePriority.ProtectLowQuality);
        int mainRefused = 0;
        int subRefused = 0;

        for (int i = 0; i < 10; i++)
        {
            mainRefused += Take(budget, StreamRole.Main, Key) ? 0 : 1;
            if (i < 2)
            {
                subRefused += Take(budget, StreamRole.Sub, Key) ? 0 : 1;
            }
        }

        Assert.Equal((4, 0), (mainRefused, subRefused));
        Assert.Equal(new WriteQueueUsage(8 * Key, 8 * Key, 6 * Key, 2 * Key, WriteQueuePriority.ProtectLowQuality, 0), budget.Snapshot());
    }

    [Fact]
    public void However_hard_the_stream_that_gives_way_pushes_the_protected_quarter_stays_free()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        for (int i = 0; i < 1_000; i++)
        {
            Take(budget, StreamRole.Main, 1 + (i % 9));
        }

        Assert.Equal(75, budget.UsedBytes);
        Assert.True(Take(budget, StreamRole.Sub, 25));
    }

    [Fact]
    public void With_only_the_stream_that_gives_way_a_quarter_stays_unused_unless_the_priority_given_is_equal()
    {
        var asConfigured = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        Assert.True(Take(asConfigured, StreamRole.Main, 75));
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(asConfigured, StreamRole.Main, 1));

        // No sub stream is recorded, so there is nothing to protect: the host passes what PriorityFor says.
        var asTheHostPassesIt = new WriteQueueBudget(100, WriteQueueBudget.PriorityFor(WriteQueuePriority.ProtectLowQuality, mainRecorded: true, subRecorded: false));
        Assert.True(Take(asTheHostPassesIt, StreamRole.Main, 100));
    }

    [Theory]
    [InlineData(WriteQueuePriority.ProtectLowQuality, true, true, WriteQueuePriority.ProtectLowQuality)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, true, false, WriteQueuePriority.Equal)]   // main only: nothing to protect
    [InlineData(WriteQueuePriority.ProtectLowQuality, false, true, WriteQueuePriority.ProtectLowQuality)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, false, false, WriteQueuePriority.Equal)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, true, true, WriteQueuePriority.ProtectHighQuality)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, false, true, WriteQueuePriority.Equal)]  // sub only: nothing to protect
    [InlineData(WriteQueuePriority.ProtectHighQuality, true, false, WriteQueuePriority.ProtectHighQuality)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, false, false, WriteQueuePriority.Equal)]
    [InlineData(WriteQueuePriority.Equal, true, true, WriteQueuePriority.Equal)]
    [InlineData(WriteQueuePriority.Equal, true, false, WriteQueuePriority.Equal)]
    [InlineData(WriteQueuePriority.Equal, false, true, WriteQueuePriority.Equal)]
    public void With_no_recorded_stream_of_the_protected_class_the_priority_to_use_is_equal(WriteQueuePriority configured, bool mainRecorded, bool subRecorded, WriteQueuePriority expected)
    {
        Assert.Equal(expected, WriteQueueBudget.PriorityFor(configured, mainRecorded, subRecorded));
    }

    [Fact]
    public void A_camera_with_only_the_protected_stream_may_use_all_of_it()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        Assert.True(Take(budget, StreamRole.Sub, 100));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 1));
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
            Assert.True(Take(budget, StreamRole.Main, forTheOneThatGivesWay));
        }

        Assert.False(Take(budget, StreamRole.Main, 1));
        Assert.True(Take(budget, StreamRole.Sub, total - forTheOneThatGivesWay));
        Assert.Equal(total, budget.UsedBytes);
    }

    [Fact]
    public void What_is_released_can_be_reserved_again()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        Hold(budget, StreamRole.Main, 60);
        WriteQueueReservation written = Hold(budget, StreamRole.Main, 40);

        written.Release();

        Assert.True(written.IsReleased);
        Assert.Equal(60, budget.UsedBytes);
        Assert.True(Take(budget, StreamRole.Sub, 40));
    }

    [Fact]
    public void A_frame_larger_than_the_whole_budget_is_refused_and_nothing_is_counted()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);

        Assert.False(Take(budget, StreamRole.Sub, 101));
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
                Assert.Equal(WriteQueueRefusal.NeverFits, Why(budget, role, 101));
            }

            Assert.Equal(0, budget.UsedBytes);
            Hold(budget, role, 10).Release();
        }
    }

    [Fact]
    public void A_refusal_says_whether_the_disk_is_slow_or_the_frame_can_never_fit()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);

        // An empty budget and still no room: the setting is too small for this stream, not the disk too slow.
        Assert.Equal(WriteQueueRefusal.NeverFits, Why(budget, StreamRole.Main, 76));
        Assert.Equal(WriteQueueRefusal.NeverFits, Why(budget, StreamRole.Sub, 101));

        WriteQueueReservation sub = Hold(budget, StreamRole.Sub, 50);
        Assert.Equal(WriteQueueRefusal.NeverFits, Why(budget, StreamRole.Main, 76));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Main, 75));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 51));

        Hold(budget, StreamRole.Main, 40);
        sub.Release();
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(budget, StreamRole.Main, 36));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Main, 61));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 61));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 4)]
    [InlineData(6, 8)]
    [InlineData(75, 100)]
    [InlineData(76, 102)]
    [InlineData(2 * Mi, 2796203)]
    public void The_smallest_budget_for_a_frame_is_the_one_whose_three_quarters_hold_it(long frame, long smallest)
    {
        Assert.Equal(smallest, WriteQueueBudget.SmallestBytesFor(frame));

        foreach (WriteQueuePriority priority in new[] { WriteQueuePriority.ProtectLowQuality, WriteQueuePriority.ProtectHighQuality, WriteQueuePriority.Equal })
        {
            var enough = new WriteQueueBudget(smallest, priority);
            Hold(enough, StreamRole.Main, frame).Release();
            Hold(enough, StreamRole.Sub, frame).Release();
        }

        var tooSmall = new WriteQueueBudget(smallest - 1, WriteQueuePriority.ProtectLowQuality);
        Assert.Equal(WriteQueueRefusal.NeverFits, Why(tooSmall, StreamRole.Main, frame));
    }

    [Fact]
    public void The_smallest_budget_for_no_frame_or_for_one_no_budget_could_hold_is_a_bug()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteQueueBudget.SmallestBytesFor(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteQueueBudget.SmallestBytesFor(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteQueueBudget.SmallestBytesFor(6917529027641081856));
        Assert.Equal(long.MaxValue, WriteQueueBudget.SmallestBytesFor(6917529027641081855));
    }

    [Fact]
    public void A_size_that_would_overflow_the_count_is_refused()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        Hold(budget, StreamRole.Main, 1);

        Assert.Equal(WriteQueueRefusal.NeverFits, Why(budget, StreamRole.Main, long.MaxValue));
        Assert.Equal(WriteQueueRefusal.NeverFits, Why(budget, StreamRole.Sub, long.MaxValue - 1));
        Assert.Equal(1, budget.UsedBytes);

        var huge = new WriteQueueBudget(long.MaxValue, WriteQueuePriority.ProtectHighQuality);
        Hold(huge, StreamRole.Main, long.MaxValue - 5);
        Hold(huge, StreamRole.Sub, 3);
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(huge, StreamRole.Sub, long.MaxValue / 2));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(huge, StreamRole.Main, long.MaxValue));
        Assert.Equal(long.MaxValue - 2, huge.UsedBytes);
    }

    [Fact]
    public void Asking_for_nothing_or_less_is_a_bug()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);

        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryReserve(StreamRole.Main, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryReserve(StreamRole.Main, -5, out _, out _));
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_second_release_of_the_same_reservation_does_nothing_and_is_counted()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        WriteQueueReservation first = Hold(budget, StreamRole.Main, 30);
        Hold(budget, StreamRole.Main, 30);
        Hold(budget, StreamRole.Sub, 20);

        first.Release();
        Assert.Equal(0, budget.DoubleReleases);
        first.Release();
        first.Release();

        Assert.True(first.IsReleased);
        Assert.Equal(2, budget.DoubleReleases);
        Assert.Equal(new WriteQueueUsage(100, 50, 30, 20, WriteQueuePriority.ProtectLowQuality, 2), budget.Snapshot());

        // The count is still true: exactly what is free can be taken, and not a byte more.
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(budget, StreamRole.Main, 46));
        Assert.True(Take(budget, StreamRole.Main, 45));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 6));
        Assert.True(Take(budget, StreamRole.Sub, 5));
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
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryReserve((StreamRole)2, 1, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteQueueBudget.PriorityFor((WriteQueuePriority)3, mainRecorded: true, subRecorded: true));

        Assert.Equal(new WriteQueueUsage(100, 0, 0, 0, WriteQueuePriority.ProtectLowQuality, 0), budget.Snapshot());
    }

    [Fact]
    public void A_smaller_budget_applies_at_once_and_what_is_queued_stays_counted()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        WriteQueueReservation queued = Hold(budget, StreamRole.Main, 80);

        budget.Reconfigure(50, WriteQueuePriority.ProtectLowQuality);

        Assert.Equal(80, budget.UsedBytes);
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 1));
        queued.Release();
        Assert.True(Take(budget, StreamRole.Sub, 50));
    }

    [Fact]
    public void A_larger_budget_and_a_changed_priority_apply_to_the_next_frame()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        Hold(budget, StreamRole.Main, 75);
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(budget, StreamRole.Main, 1));

        budget.Reconfigure(100, WriteQueuePriority.ProtectHighQuality);
        Assert.True(Take(budget, StreamRole.Main, 25));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 1));

        budget.Reconfigure(400, WriteQueuePriority.ProtectHighQuality);
        Assert.Equal((400, WriteQueuePriority.ProtectHighQuality), (budget.TotalBytes, budget.Priority));
        Assert.True(Take(budget, StreamRole.Sub, 300));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Sub, 1));
        Assert.Equal(WriteQueueRefusal.BudgetFull, Why(budget, StreamRole.Main, 1));
    }

    [Fact]
    public void What_a_class_held_before_the_priority_turned_against_it_counts_against_its_new_share()
    {
        var budget = new WriteQueueBudget(100, WriteQueuePriority.Equal);
        WriteQueueReservation early = Hold(budget, StreamRole.Sub, 50);
        WriteQueueReservation late = Hold(budget, StreamRole.Sub, 40);

        budget.Reconfigure(100, WriteQueuePriority.ProtectHighQuality);

        // Sub now gives way and holds 90 where it may hold 75: nothing more for it, and main has what is free.
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(budget, StreamRole.Sub, 1));
        Assert.True(Take(budget, StreamRole.Main, 10));
        late.Release();
        Assert.True(Take(budget, StreamRole.Sub, 25));
        Assert.Equal(WriteQueueRefusal.ClassAtItsShare, Why(budget, StreamRole.Sub, 1));

        // A reservation made under the old setting gives its bytes back to its own class.
        early.Release();
        Assert.Equal(new WriteQueueUsage(100, 35, 10, 25, WriteQueuePriority.ProtectHighQuality, 0), budget.Snapshot());
    }

    [Fact]
    public void The_snapshot_shows_the_whole_state_at_one_instant()
    {
        var budget = new WriteQueueBudget(1_000, WriteQueuePriority.ProtectHighQuality);
        Hold(budget, StreamRole.Main, 300);
        WriteQueueReservation sub = Hold(budget, StreamRole.Sub, 120);
        Hold(budget, StreamRole.Sub, 5);
        sub.Release();
        sub.Release();

        WriteQueueUsage usage = budget.Snapshot();

        Assert.Equal(new WriteQueueUsage(TotalBytes: 1_000, UsedBytes: 305, MainBytes: 300, SubBytes: 5, WriteQueuePriority.ProtectHighQuality, DoubleReleases: 1), usage);
        Assert.Equal((usage.TotalBytes, usage.UsedBytes, usage.Priority, usage.DoubleReleases), (budget.TotalBytes, budget.UsedBytes, budget.Priority, budget.DoubleReleases));
    }

    [Fact]
    public void Many_threads_never_reserve_more_than_the_budget()
    {
        // Each thread wants twenty frames of seven bytes at once, 140 bytes against a budget of 100:
        // one thread alone fills the budget and is refused, so the bound below is reached, not just allowed.
        const long Total = 100;
        var budget = new WriteQueueBudget(Total, WriteQueuePriority.Equal);
        long peak = 0;
        long refused = 0;
        long heldAtOnce = 0;

        Parallel.For(0, 16, _ =>
        {
            var held = new List<WriteQueueReservation>();
            for (int i = 0; i < 2_000; i++)
            {
                for (int frame = 0; frame < 20; frame++)
                {
                    if (!budget.TryReserve(StreamRole.Main, 7, out WriteQueueReservation? reservation))
                    {
                        Interlocked.Increment(ref refused);
                        continue;
                    }

                    held.Add(reservation);
                    Raise(ref heldAtOnce, held.Count * 7L);
                    Raise(ref peak, budget.UsedBytes);
                }

                foreach (WriteQueueReservation reservation in held)
                {
                    reservation.Release();
                }

                held.Clear();
            }
        });

        // A thread's own frames are part of the count it reads, so the count was seen at least that high;
        // and every pass asks for 140 bytes, so every pass is refused some.
        Assert.InRange(heldAtOnce, 7, 98);
        Assert.InRange(peak, heldAtOnce, 98);
        Assert.True(refused >= 16 * 2_000 * 6);
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(0, budget.DoubleReleases);

        static void Raise(ref long highest, long value)
        {
            long seen;
            while (value > (seen = Interlocked.Read(ref highest)) && Interlocked.CompareExchange(ref highest, value, seen) != seen)
            {
            }
        }
    }
}
