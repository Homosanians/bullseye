using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>
/// What of a module's manifest is in force and what a person has still to allow. A module sends its manifest at every start, and may say
/// another thing each time. What lets it do more, and what it and its maker are called, waits for a person, as "Door contact" could otherwise
/// become "Bullseye security" one day; the rest acts at once.
/// </summary>
public static class ManifestChange
{
    /// <summary>
    /// How many kinds that a module no longer sends keep their words, the newest of them: two manifests full of kinds, so that one which replaces
    /// them all takes no words from the events of the one before. A module that names its kinds anew at each start would otherwise make its row
    /// longer each time. An event of a kind older than these is shown by the kind itself.
    /// </summary>
    public const int MostOldKinds = 40;

    /// <summary>
    /// The module once it has sent <paramref name="sent"/>, or as it was with the reason why that is refused. The same manifest again makes no
    /// difference at all.
    /// </summary>
    public static (AddedModule After, string? Refusal) Apply(AddedModule held, PackageManifest sent)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(sent);
        if ((held.Manifest ?? held.Asked)?.Id is { } id && !string.Equals(id, sent.Id, StringComparison.Ordinal))
        {
            return (held, $"This key is for the module {id}, and {sent.Id} is another one. Add it as another module, with a key of its own.");
        }

        held = AskAgain(held);
        if (!held.Allowed || held.Manifest is not { } inForce)
        {
            return (Requested(held, sent), null);
        }

        // What was allowed, not what the manifest in force names: a right is given by a person alone.
        TokenRights rights = held.Rights & sent.Rights;
        if (rights == TokenRights.None && sent.Rights != TokenRights.None)
        {
            return (Requested(held with { Allowed = false, Rights = rights, Asked = null, RefusedRevision = null }, sent), null);
        }

        AddedModule after = held with
        {
            Manifest = sent with { Name = inForce.Name, Author = inForce.Author, Rights = rights },
            Rights = rights,
            OldKinds = Retired(held.OldKinds, inForce.Events, sent.Events),
        };
        (ModuleWords, string, TokenRights) asked = (sent.Name, sent.Author, sent.Rights);
        if (asked == (inForce.Name, inForce.Author, rights))
        {
            return (after with { Asked = null, RefusedRevision = null }, null);
        }

        // The same request goes on though its kinds or its version changed: those are in force already, and what was answered with "Not now" stays so.
        return held.Asked is { } before && asked == (before.Name, before.Author, before.Rights)
            ? (after with { Asked = sent }, null)
            : (Requested(after, sent), null);
    }

    /// <summary>
    /// The module as it is when what a person allowed it is lost: its rights are none though it was given some, or its words no longer read, so
    /// that no one can say who it was that was allowed. It has to be allowed again, as for the first time, rather than stand there as allowed and
    /// do nothing. Any other module is answered as it is.
    /// </summary>
    public static AddedModule AskAgain(AddedModule held)
    {
        ArgumentNullException.ThrowIfNull(held);
        bool isWhole = held.Manifest is { } inForce && (held.Rights != TokenRights.None || inForce.Rights == TokenRights.None);
        return !held.Allowed || isWhole
            ? held
            : held with { Allowed = false, Rights = TokenRights.None, Asked = held.Asked ?? held.Manifest, Revision = held.Revision + 1, RefusedRevision = null };
    }

    /// <summary>
    /// The module once a person allowed what it asks for. <paramref name="cameras"/> (null: all, later ones too) are for one that was not allowed
    /// before; another one keeps its own, which are changed apart from any request.
    /// </summary>
    /// <param name="others">The other modules, those being removed and what remains of removed ones too: each has a name that is shown.</param>
    public static AddedModule Allow(AddedModule held, IEnumerable<AddedModule> others, IReadOnlyList<string>? cameras)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(others);
        PackageManifest asked = held.Asked ?? throw new ArgumentException("This module asks for nothing.", nameof(held));
        return held with
        {
            Manifest = asked,
            Asked = null,
            RefusedRevision = null,
            Rights = asked.Rights,
            Cameras = held.Allowed ? held.Cameras : cameras,
            Allowed = true,
            OldKinds = Retired(held.OldKinds, held.Manifest?.Events ?? [], asked.Events),
            Ordinal = OrdinalOf(held, asked.Name, [.. others.Where(other => other.Ordinal is not null && other.Manifest is not null)]),
        };
    }

    private static AddedModule Requested(AddedModule module, PackageManifest sent) =>
        sent.Equals(module.Asked) ? module : module with { Asked = sent, Revision = module.Revision + 1 };

    /// <summary>The words of the kinds that are sent no more, the ones taken out last at the end; the same object when nothing changes in them.</summary>
    private static IReadOnlyDictionary<string, ModuleWords> Retired(
        IReadOnlyDictionary<string, ModuleWords> old, IReadOnlyList<PackageEvent> were, IReadOnlyList<PackageEvent> are)
    {
        HashSet<string> sent = [.. are.Select(each => each.Kind)];
        Dictionary<string, ModuleWords> gone = were.Where(each => !sent.Contains(each.Kind)).ToDictionary(each => each.Kind, each => each.Name);
        if (gone.Count == 0 && !old.Keys.Any(sent.Contains))
        {
            return old;
        }

        KeyValuePair<string, ModuleWords>[] all =
        [
            .. old.Where(each => !sent.Contains(each.Key) && !gone.ContainsKey(each.Key)),
            .. were.Where(each => gone.ContainsKey(each.Kind)).Select(each => KeyValuePair.Create(each.Kind, each.Name)),
        ];
        return new OrderedDictionary<string, ModuleWords>(all.TakeLast(MostOldKinds));
    }

    /// <summary>
    /// Which one it is of those with its name. It keeps its number while it keeps its name, whoever goes, unless another is called that by now;
    /// else it takes the first with which it is called what no other is, in any language.
    /// </summary>
    private static int OrdinalOf(AddedModule held, ModuleWords name, IReadOnlyList<AddedModule> others)
    {
        bool IsFree(int ordinal) => !others.Any(other => name.ByLanguage.Keys.Concat(other.Manifest!.Name.ByLanguage.Keys).Any(language =>
            string.Equals(AddedModule.Numbered(name.In(language), ordinal), other.NameIn(language), StringComparison.OrdinalIgnoreCase)));

        if (held.Ordinal is { } own && (held.Manifest is null || held.Manifest.Name.In(null) == name.In(null)) && IsFree(own))
        {
            return own;
        }

        return Enumerable.Range(1, int.MaxValue).First(IsFree);
    }
}
