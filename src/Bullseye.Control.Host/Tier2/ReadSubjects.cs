using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Integration;

namespace Bullseye.Control.Host.Tier2;

/// <summary>What a module that reads text (a number plate) read, for programs: the text of its events, by the kind of thing it reads.</summary>
public sealed class ReadSubjects(ModuleManifest module, UserFeature feature) : IEventSubjects
{
    private readonly ModuleTier2 _tier2 = module.Tier2!;
    private readonly (string Source, string Kind) _event = module.Tier2!.EventParts;

    public UserFeature Feature { get; } = feature;

    public bool Concerns(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Whoever made it, a camera that recognises by itself too: what may not be told is the same.
        return string.Equals(e.Kind, _event.Kind, StringComparison.Ordinal);
    }

    public EventSubject? Of(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return (e.Source, e.Kind) == _event && e.Data.TryGetValue(EnrichmentIngest.TextData, out string? text) && text.Length > 0
            ? new EventSubject(_tier2.Kind, text)
            : null;
    }
}
