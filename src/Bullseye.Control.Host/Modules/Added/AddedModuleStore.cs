using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules.Added;

public sealed class TooManyModulesException() : Exception($"There are {AddedModuleStore.Most} added modules already.");

public sealed class NotAnAdministratorException() : Exception("Only an active administrator makes a module's key.");

#pragma warning disable CA1822, CA1823, CS0067, CS9113, IDE0051, IDE0052, IDE0060 // Nothing is here yet.
public sealed class AddedModuleStore(ControlDatabase database, TimeProvider time, IAuditLog audit, ILogger? logger = null)
{
    public const int Most = 20;

    public event Action? Changed;

    public bool DeveloperMode => throw new NotImplementedException();

    public (AddedModule Module, string Key) Add(UserRecord by) => throw new NotImplementedException();

    public string NewKey(long number, UserRecord by) => throw new NotImplementedException();

    public AddedModule? FindByKey(string key, DateTimeOffset now) => throw new NotImplementedException();

    public IReadOnlyList<AddedModule> List() => throw new NotImplementedException();

    public AddedModule? Change(long number, Func<AddedModule, AddedModule> change, Action<SqliteConnection, SqliteTransaction, AddedModule>? with = null) =>
        throw new NotImplementedException();

    public void SetDeveloperMode(bool on) => throw new NotImplementedException();
}
