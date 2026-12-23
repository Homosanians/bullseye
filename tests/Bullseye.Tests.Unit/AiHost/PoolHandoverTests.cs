using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>What a lowered thread does that may queue to the thread pool runs on a thread of normal priority.</summary>
public sealed class PoolHandoverTests
{
    // How long a test may hang before it fails.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public void On_a_thread_that_is_not_lowered_the_work_runs_in_place()
    {
        Assert.Same(Thread.CurrentThread, PoolHandover.Run(() => Thread.CurrentThread));
    }

    [Fact]
    public void A_lowered_threads_work_runs_on_a_thread_that_kept_its_priority_and_its_answer_comes_back()
    {
        int? normal = BackgroundPriority.NiceOfCurrentThread();
        (Thread Own, Thread Ran, int? Nice) seen = default;

        OnLoweredThread(() =>
        {
            (Thread ran, int? nice) = PoolHandover.Run(() => (Thread.CurrentThread, BackgroundPriority.NiceOfCurrentThread()));
            seen = (Thread.CurrentThread, ran, nice);
        });

        Assert.NotSame(seen.Own, seen.Ran);
        Assert.Equal(normal, seen.Nice);
    }

    [Fact]
    public void What_the_work_threw_comes_back_and_the_next_work_still_runs()
    {
        Exception? thrown = null;
        int next = 0;

        OnLoweredThread(() =>
        {
            thrown = Record.Exception(() => PoolHandover.Run(() => throw new InvalidDataException("bad")));
            next = PoolHandover.Run(() => 7);
        });

        Assert.IsType<InvalidDataException>(thrown);
        Assert.Equal(7, next);
    }

    private static void OnLoweredThread(Action work)
    {
        var thread = new Thread(() =>
        {
            BackgroundPriority.LowerCurrentThread();
            work();
        })
        {
            IsBackground = true,
        };
        thread.Start();
        Assert.True(thread.Join(Guard), "the lowered thread ended");
    }
}
