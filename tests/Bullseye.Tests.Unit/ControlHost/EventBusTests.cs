using System.Diagnostics;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventBusTests
{
    private static EventChange Change(int n) => new(
        new BoxEvent(n.ToString("d6", System.Globalization.CultureInfo.InvariantCulture), EventSources.System, SystemEventKinds.CameraOffline, null, EventSeverity.Info, LogsHarness.Start, null, "m", new Dictionary<string, string>()),
        EventPhase.Started);

    [Fact]
    public async Task A_slow_subscriber_loses_its_oldest_changes_and_never_blocks_the_publisher()
    {
        using var harness = new LogsHarness();
        var release = new TaskCompletionSource();
        var first = new TaskCompletionSource();
        List<string> seen = [];
        using IDisposable slow = harness.Bus.Subscribe("slow", async (change, _) =>
        {
            first.TrySetResult();
            await release.Task;
            lock (seen)
            {
                seen.Add(change.Event.Id);
            }
        });
        harness.Bus.Publish(Change(0));
        await first.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var clock = Stopwatch.StartNew();
        for (int n = 1; n <= 1500; n++)
        {
            harness.Bus.Publish(Change(n));
        }

        clock.Stop();
        release.SetResult();
        await Until(() =>
        {
            lock (seen)
            {
                return seen.Contains("001500");
            }
        });

        // The publisher did not wait for the listener (it was held the whole time).
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        string[] got;
        lock (seen)
        {
            got = [.. seen];
        }

        // The one it was handling, then the newest thousand; the 500 before them were dropped, oldest first.
        Assert.Equal(1001, got.Length);
        Assert.Equal("000000", got[0]);
        Assert.Equal("000501", got[1]);
        Assert.Equal("001500", got[^1]);
        Assert.Equal(500, harness.Bus.Dropped);
        Assert.Contains(harness.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("slow", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_subscriber_gets_every_change_in_order_and_a_disposed_one_gets_no_more()
    {
        using var harness = new LogsHarness();
        List<string> a = [];
        List<string> b = [];
        var enough = new TaskCompletionSource();
        using IDisposable one = harness.Bus.Subscribe("a", (change, _) =>
        {
            lock (a)
            {
                a.Add(change.Event.Id);
                if (a.Count == 5)
                {
                    enough.TrySetResult();
                }
            }

            return ValueTask.CompletedTask;
        });
        IDisposable two = harness.Bus.Subscribe("b", (change, _) =>
        {
            lock (b)
            {
                b.Add(change.Event.Id);
            }

            return ValueTask.CompletedTask;
        });

        for (int n = 0; n < 2; n++)
        {
            harness.Bus.Publish(Change(n));
        }

        await Until(() =>
        {
            lock (b)
            {
                return b.Count == 2;
            }
        });
        two.Dispose();
        for (int n = 2; n < 5; n++)
        {
            harness.Bus.Publish(Change(n));
        }

        await enough.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(["000000", "000001", "000002", "000003", "000004"], a);
        lock (b)
        {
            Assert.Equal(["000000", "000001"], b);
        }
    }

    [Fact]
    public async Task A_subscriber_that_throws_loses_that_change_and_gets_the_next()
    {
        using var harness = new LogsHarness();
        var second = new TaskCompletionSource<string>();
        using IDisposable subscription = harness.Bus.Subscribe("fragile", (change, _) =>
        {
            if (change.Event.Id == "000000")
            {
                throw new InvalidOperationException("boom");
            }

            second.TrySetResult(change.Event.Id);
            return ValueTask.CompletedTask;
        });

        harness.Bus.Publish(Change(0));
        harness.Bus.Publish(Change(1));

        Assert.Equal("000001", await second.Task.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private static async Task Until(Func<bool> condition)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "The condition did not come true in time.");
            await Task.Delay(5);
        }
    }
}
