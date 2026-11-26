using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Who may read one module's lists and the identities on them, beyond its feature level (PR 458 review): a module that decides it in one
/// place of its own (the faces module's <c>FaceReaders</c>) says so here, and the same rule decides its screen, its pictures and its list
/// notices.
/// </summary>
public interface IListReaders
{
    /// <summary>The module whose lists this rule is for.</summary>
    string ModuleId { get; }

    /// <summary>
    /// Whether <paramref name="who"/> may read the module's lists and the identities named on them, as seen on <paramref name="cameraId"/>
    /// (null for none).
    /// </summary>
    bool MayRead(Principal? who, string? cameraId);

    /// <summary>
    /// Whether <paramref name="who"/> is shown the module's identity <paramref name="identityId"/> (1h Task 13: Search's Person names only
    /// people the asker may see); false for an id that is no identity of the module.
    /// </summary>
    bool Shows(Principal? who, string identityId);
}

/// <summary>Every module's own rule of who reads its lists; a module with none is read as its feature allows.</summary>
public sealed class ListReaders(IEnumerable<IListReaders> readers)
{
    private readonly IListReaders[] _readers = [.. readers ?? throw new ArgumentNullException(nameof(readers))];

    /// <summary>No module has a rule of its own.</summary>
    public static ListReaders None { get; } = new([]);

    /// <summary>The rule of <paramref name="module"/>, built once at start; null for a module with none.</summary>
    public IListReaders? Of(string module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return _readers.FirstOrDefault(reader => string.Equals(reader.ModuleId, module, StringComparison.Ordinal));
    }

    /// <summary>True when <paramref name="module"/> has a rule and <paramref name="who"/> fails it for a match on <paramref name="cameraId"/>.</summary>
    public bool Refuses(Principal? who, string module, string? cameraId)
    {
        ArgumentNullException.ThrowIfNull(module);
        return _readers.Any(reader => string.Equals(reader.ModuleId, module, StringComparison.Ordinal) && !reader.MayRead(who, cameraId));
    }
}
