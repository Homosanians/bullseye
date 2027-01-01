using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// Watches the added module a stream of events was opened by: the stream ends when the module may not read them, now or for good. It goes by the key the stream was opened with, so a stream ends with its key though the module
/// goes on with another. What a person changes is told at once (<see cref="AddedModuleStore.Changed"/>); a maker who is disabled is found at the
/// next look.
/// </summary>
internal sealed class ModuleEventsWatch : IProgramWatch
{
    private readonly AddedModuleStore _modules;
    private readonly ProgramWatch _watch;

    public ModuleEventsWatch(AddedModuleStore modules, AccountStore accounts, string key, TimeProvider time)
    {
        _modules = modules;
        _watch = new ProgramWatch(
            () =>
            {
                if (modules.FindByKey(key, time.GetUtcNow()) is not { Stage: ModuleStage.Live } module || TokenGate.PrincipalOf(module, accounts) is not { } who)
                {
                    return (null, TokenWatch.Revoked);
                }

                return ModuleRefusals.StandingOf(module, modules) is { } standing ? (null, standing)
                    : ModuleRightRules.Allows(module.Rights, AccessAction.ViewEvents) ? (who, null)
                    : (null, ModuleRefusals.RightMissing);
            },
            time);
        _modules.Changed += _watch.Told;
    }

    public CancellationToken Ended => _watch.Ended;

    public string? Reason => _watch.Reason;

    public Principal? Current => _watch.Current;

    public Principal? Look() => _watch.Look();

    public void Dispose()
    {
        _modules.Changed -= _watch.Told;
        _watch.Dispose();
    }
}
