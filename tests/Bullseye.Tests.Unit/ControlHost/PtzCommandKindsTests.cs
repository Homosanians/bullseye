using System.Reflection;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Which PTZ commands move a camera and which end a move, so that the AI host is never told a moved camera is at home or a held one is still (1d D26).</summary>
public class PtzCommandKindsTests
{
    private static IEnumerable<MethodInfo> Commands() => typeof(IPtz).GetMethods().Where(method => !method.IsSpecialName);

    [Fact]
    public void Every_ptz_command_is_classified_as_a_move_a_stop_or_neither()
    {
        foreach (MethodInfo command in Commands())
        {
            int sets = new[] { PtzCommandKinds.Moves, PtzCommandKinds.Stops, PtzCommandKinds.NotMoves }.Count(set => set.Contains(command.Name));
            Assert.True(sets == 1, $"{command.Name} must be in exactly one of PtzCommandKinds.Moves, Stops and NotMoves");
        }
    }

    [Fact]
    public async Task The_sessions_handed_out_report_each_move_and_stop_and_nothing_else()
    {
        foreach (MethodInfo command in Commands())
        {
            var reported = new List<PtzCommandKind>();
            using var ptz = new ReportingPtz(DispatchProxy.Create<IPtz, IdlePtz>(), (kind, _) => reported.Add(kind));
            object?[] arguments = [.. command.GetParameters().Select(parameter => parameter.ParameterType == typeof(double) ? 0.5 : Default(parameter.ParameterType))];

            await (Task)command.Invoke(ptz, arguments)!;

            PtzCommandKind[] expected = PtzCommandKinds.Moves.Contains(command.Name) ? [PtzCommandKind.Move] : PtzCommandKinds.Stops.Contains(command.Name) ? [PtzCommandKind.Stop] : [];
            Assert.True(expected.SequenceEqual(reported), $"{command.Name} reported [{string.Join(", ", reported)}]");
        }
    }

    [Fact]
    public async Task A_continuous_move_of_all_zeros_is_a_stop_and_a_continuous_move_carries_how_long_the_camera_keeps_it()
    {
        var reported = new List<(PtzCommandKind Kind, TimeSpan? Holds)>();
        using var ptz = new ReportingPtz(DispatchProxy.Create<IPtz, IdlePtz>(), (kind, holds) => reported.Add((kind, holds)));

        await ptz.ContinuousMoveAsync(0, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        await ptz.ContinuousMoveAsync(0, 0, 0.3, TimeSpan.FromSeconds(4.2), CancellationToken.None);
        await ptz.RelativeMoveAsync(new PtzRelativeMove(0.1, 0, null, false), CancellationToken.None);

        // The camera's own timeout is whole seconds, rounded up (PtzMessages.CameraTimeout).
        Assert.Equal([(PtzCommandKind.Stop, null), (PtzCommandKind.Move, TimeSpan.FromSeconds(5)), (PtzCommandKind.Move, null)], reported);
    }

    [Fact]
    public async Task A_stop_is_reported_only_after_the_camera_took_it()
    {
        var reported = new List<PtzCommandKind>();
        using var ptz = new ReportingPtz(DispatchProxy.Create<IPtz, RefusingPtz>(), (kind, _) => reported.Add(kind));

        await Assert.ThrowsAsync<TimeoutException>(() => ptz.StopAsync(true, true, CancellationToken.None));
        await Assert.ThrowsAsync<TimeoutException>(() => ptz.ContinuousMoveAsync(0, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.Empty(reported);

        // A move that fails may still have moved the camera: away is the safe side, so it is reported before it goes.
        await Assert.ThrowsAsync<TimeoutException>(() => ptz.RelativeMoveAsync(new PtzRelativeMove(0.1, 0, null, false), CancellationToken.None));
        Assert.Equal([PtzCommandKind.Move], reported);
    }

    [Fact]
    public void The_report_failure_warning_of_one_camera_does_not_hide_another_cameras()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero));
        var warnings = new PerCameraWarnings(time, TimeSpan.FromMinutes(1));

        Assert.True(warnings.Due("gate"));
        Assert.False(warnings.Due("gate"));
        Assert.True(warnings.Due("yard"));
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(warnings.Due("gate"));
        Assert.False(warnings.Due("yard"));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(warnings.Due("gate"));
        Assert.True(warnings.Due("yard"));
    }

    /// <summary>A camera that answers no command: every one times out.</summary>
    public class RefusingPtz : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.ReturnType == typeof(Task) ? Task.FromException(new TimeoutException("The camera did not answer.")) : null;
    }

    private static object? Default(Type type) => type.IsValueType ? Activator.CreateInstance(type) : null;

    /// <summary>A camera that takes every command and does nothing.</summary>
    public class IdlePtz : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Type returns = targetMethod!.ReturnType;
            if (returns == typeof(void))
            {
                return null;
            }

            if (returns == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>))
            {
                Type result = returns.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [Default(result)]);
            }

            return Default(returns);
        }
    }
}
