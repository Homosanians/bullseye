using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The people of the faces module's events, for programs. The name is the person's now, not the one the event was written with: a person who
/// was renamed since is told by the new one, and one who was deleted not at all. A suggestion names nobody.
/// </summary>
public sealed class FaceSubjects(ModuleManifest module, IdentityStore identities) : IEventSubjects
{
    /// <summary>What a program is told the subject is.</summary>
    private const string Person = "person";

    private readonly (string Source, string Kind) _event = module.Tier2!.EventParts;

    public UserFeature Feature { get; } = FaceReaders.FeatureOf(module);

    public bool Concerns(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Whoever made it, a camera that recognises by itself too: what may not be told is the same.
        return string.Equals(e.Kind, _event.Kind, StringComparison.Ordinal);
    }

    public EventSubject? Of(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return (e.Source, e.Kind) == _event
            && e.Data.TryGetValue(FaceIngest.IdentityData, out string? id)
            && identities.Get(id) is { Name: { Length: > 0 } name } who
            && string.Equals(who.Module, module.Id, StringComparison.Ordinal)
                ? new EventSubject(Person, name)
                : null;
    }
}
