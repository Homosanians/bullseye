using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Who may read one module's lists and the identities on them, beyond its feature level (PR 458 review): a module whose identities are
/// every camera's (a face gallery) says so here, and the same rule decides its screen, its pictures and its list notices.
/// </summary>
public interface IListReaders
{
    /// <summary>The module whose lists this rule is for.</summary>
    string ModuleId { get; }

    /// <summary>Whether <paramref name="who"/> may read the module's lists and the identities named on them.</summary>
    bool MayRead(Principal? who);
}

/// <summary>Every module's own rule of who reads its lists; a module with none is read as its feature allows.</summary>
public sealed class ListReaders(IEnumerable<IListReaders> readers)
{
    private readonly IListReaders[] _readers = [.. readers ?? throw new ArgumentNullException(nameof(readers))];

    /// <summary>No module has a rule of its own.</summary>
    public static ListReaders None { get; } = new([]);

    /// <summary>True when <paramref name="module"/> has a rule and <paramref name="who"/> fails it.</summary>
    public bool Refuses(Principal? who, string module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return _readers.Any(reader => string.Equals(reader.ModuleId, module, StringComparison.Ordinal) && !reader.MayRead(who));
    }
}
