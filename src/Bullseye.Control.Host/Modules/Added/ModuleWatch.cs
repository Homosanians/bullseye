using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Modules.Added;

internal sealed class ModuleWatch : IDisposable
{
    public const string KeyEnded = "key_ended", Removed = "removed";

    public ModuleWatch(AddedModuleStore modules, AccountStore accounts, long number, string key, TimeProvider time) =>
        (Number, _) = (number, (modules, accounts, key, time));

    public long Number { get; }

    public void Dispose()
    {
    }
}
