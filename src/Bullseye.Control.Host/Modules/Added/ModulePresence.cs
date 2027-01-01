namespace Bullseye.Control.Host.Modules.Added;

/// <summary>One opening of a module's channel: the next one has another, also of the same module.</summary>
public readonly record struct ChannelId(long Value);

/// <summary>Which modules have their channel open now, and when each was last heard over it. In memory. Threads: any.</summary>
public sealed class ModulePresence(TimeProvider time)
{
    private readonly TimeProvider _time = time;

    public bool IsConnected(long number) => false;

    public DateTimeOffset? LastSeen(long number) => null;

    public IDisposable Enter(long number, out ChannelId channel, out CancellationToken replaced) => throw new NotImplementedException();

    public void Heard(long number) => _ = _time;
}
