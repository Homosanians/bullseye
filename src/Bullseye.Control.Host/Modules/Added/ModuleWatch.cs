using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// Watches the key a module's channel was opened with. Only the key's end ends the channel, or the module's removal: that it is off, or not
/// allowed, is what the channel is there to tell, and ends the module's stream of events alone (<see cref="ModuleEventsWatch"/>).
/// It looks by itself at every <see cref="TokenWatch.Interval"/>; at a change the channel, which hears of it anyway, looks (<see cref="Look"/>).
/// </summary>
internal sealed class ModuleWatch : IDisposable
{
    /// <summary>The <see cref="Reason"/> of a key that is refused: another took its place, it ended, or its maker is no active administrator.</summary>
    public const string KeyEnded = "key_ended";

    /// <summary>The <see cref="Reason"/> of a module a person removed.</summary>
    public const string Removed = "removed";

    private readonly AddedModuleStore _modules;
    private readonly string _key;
    private readonly TimeProvider _time;
    private readonly ProgramWatch _watch;

    public ModuleWatch(AddedModuleStore modules, AccountStore accounts, long number, string key, TimeProvider time)
    {
        (_modules, Number, _key, _time) = (modules, number, key, time);
        _watch = new ProgramWatch(
            () => Find() is { } module && TokenGate.PrincipalOf(module, accounts) is { } who ? (who, null)
                : (null, modules.List().Any(each => each.Number == number && each.Stage == ModuleStage.Live) ? KeyEnded : Removed),
            time);
    }

    /// <summary>The module's number.</summary>
    public long Number { get; }

    /// <summary>Cancelled when the key is refused from now on.</summary>
    public CancellationToken Ended => _watch.Ended;

    /// <summary>Why it ended, in the word the channel is closed with; null while it has not.</summary>
    public string? Reason => _watch.Reason;

    /// <summary>Asks whether the key is still good; <see cref="Ended"/> is cancelled when it is not.</summary>
    public void Look() => _ = _watch.Look();

    /// <summary>Keeps when the module was last heard, unless a later moment is kept already or the key has ended.</summary>
    public void Keep(DateTimeOffset heard)
    {
        try
        {
            if (Find() is { } module && !(module.LastSeen >= heard))
            {
                _ = _modules.Use(module, _key, heard);
            }
        }
        catch (Exception error) when (error is SqliteException or InvalidOperationException or ObjectDisposedException)
        {
            // The database could not be asked just now, or is closing with the host. The moment of its last request is kept, which is older.
        }
    }

    public void Dispose() => _watch.Dispose();

    private ModuleCaller? Find() => _modules.FindByKey(_key, _time.GetUtcNow()) is { Stage: ModuleStage.Live } module ? module : null;
}
