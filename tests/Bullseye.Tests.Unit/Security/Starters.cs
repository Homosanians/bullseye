namespace Bullseye.Tests.Unit.Security;

/// <summary>Runs the same action on several threads that are let go at the same moment, as processes that start together are.</summary>
internal static class Starters
{
    /// <summary>Completes when every thread is done, and fails when any of them failed.</summary>
    public static async Task AtOnceAsync(int count, Action<int> action)
    {
        // Threads of their own: the pool hands out new ones too slowly to have them all at the line together.
        using var line = new Barrier(count);
        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Factory.StartNew(
            () =>
            {
                line.SignalAndWait();
                action(i);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));
    }
}
