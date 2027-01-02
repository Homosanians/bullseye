using System.Net.WebSockets;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>How a program's socket is closed, whatever goes over it.</summary>
public sealed class ProgramLineTests
{
    [Fact]
    public async Task A_program_that_takes_each_step_at_the_last_moment_and_never_answers_does_not_hold_up_the_stop()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
        var socket = new BlockingSocket(sends: 0) { HoldsTheClose = true };
        using var stopping = new CancellationTokenSource();
        Task<(int, string)> serving = ProgramLine.ServeAsync(
            socket, line => line.SendAsync("{}"u8.ToArray()), () => null, _ => { }, time, CancellationToken.None, CancellationToken.None, stopping.Token);
        await socket.WaitingAsync();
        Assert.Equal(ProgramLine.SendWithin, await time.NextDelayAsync());
        long begun = time.GetTimestamp();

        await stopping.CancelAsync();
        Assert.Equal(TimeSpan.FromSeconds(2), await time.NextDelayAsync());
        time.Advance(TimeSpan.FromSeconds(1.9));
        socket.Allow(1);
        await socket.ClosingAsync();
        Assert.Equal(TimeSpan.FromSeconds(2), await time.NextDelayAsync());
        time.Advance(TimeSpan.FromSeconds(1.9));
        socket.TakeTheClose();
        time.Advance(await time.NextDelayAsync());

        Assert.Equal((1001, "going away"), await serving.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.InRange(time.GetElapsedTime(begun), TimeSpan.Zero, ControlApp.ShutdownTimeout - TimeSpan.FromSeconds(1));
    }
}
