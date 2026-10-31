using System.Reflection;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Which PTZ commands move a camera, so that the AI host is never left thinking a camera at home that the box moved (1d D26).</summary>
public class PtzCommandKindsTests
{
    private static IEnumerable<MethodInfo> Commands() => typeof(IPtz).GetMethods().Where(method => !method.IsSpecialName);

    [Fact]
    public void Every_ptz_command_is_classified_as_a_move_or_not_a_move()
    {
        foreach (MethodInfo command in Commands())
        {
            bool move = PtzCommandKinds.Moves.Contains(command.Name);
            bool notMove = PtzCommandKinds.NotMoves.Contains(command.Name);
            Assert.True(move ^ notMove, $"{command.Name} must be in exactly one of PtzCommandKinds.Moves and PtzCommandKinds.NotMoves");
        }
    }

    [Fact]
    public async Task The_sessions_handed_out_report_each_move_and_nothing_else()
    {
        foreach (MethodInfo command in Commands())
        {
            int moves = 0;
            using var ptz = new ReportingPtz(DispatchProxy.Create<IPtz, IdlePtz>(), () => moves++);
            object?[] arguments = [.. command.GetParameters().Select(parameter => parameter.ParameterType == typeof(double) ? 0.5 : Default(parameter.ParameterType))];

            await (Task)command.Invoke(ptz, arguments)!;

            Assert.True(moves == (PtzCommandKinds.Moves.Contains(command.Name) ? 1 : 0), $"{command.Name} reported {moves} moves");
        }
    }

    [Fact]
    public async Task A_continuous_move_of_all_zeros_is_a_stop_and_no_move()
    {
        int moves = 0;
        using var ptz = new ReportingPtz(DispatchProxy.Create<IPtz, IdlePtz>(), () => moves++);

        await ptz.ContinuousMoveAsync(0, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        await ptz.ContinuousMoveAsync(0, 0, 0.3, TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Equal(1, moves);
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
