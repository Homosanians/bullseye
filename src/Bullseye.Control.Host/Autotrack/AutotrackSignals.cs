using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>
/// What the AI host's one watch (the pusher's) tells autotrack: each box of a followed target, and the watch ending, which is the AI host gone (1k D9). The
/// pusher raises them and <see cref="AutotrackService"/> listens, so neither holds the other. A listener must be quick and must not throw: the watch waits.
/// </summary>
public sealed class AutotrackSignals
{
    public event Action<TargetBox>? Target;

    public event Action? AiGone;

    public void RaiseTarget(TargetBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        Target?.Invoke(box);
    }

    public void RaiseAiGone() => AiGone?.Invoke();
}
