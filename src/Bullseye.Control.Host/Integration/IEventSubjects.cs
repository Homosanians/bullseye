using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// What a module tells of the events it makes about someone or something it recognised. The core knows the modules' only by this, and never
/// names one.
/// </summary>
public interface IEventSubjects
{
    /// <summary>The feature whose names these are: who may not see it is not told them.</summary>
    UserFeature Feature { get; }

    /// <summary>
    /// True for every event of the kind that may have a subject, whether this one has or not. It goes by what the event is, never by what was
    /// recognised: that a subject is withheld is said by it, and would tell otherwise that there is one.
    /// </summary>
    bool Concerns(BoxEvent e);

    /// <summary>The subject as it is called now; null when nothing was recognised.</summary>
#pragma warning disable CA1716 // "Of" is a word of another language of .NET; no module here is written in it.
    EventSubject? Of(BoxEvent e);
#pragma warning restore CA1716
}

/// <summary>A module's subjects, with whether the module is on now.</summary>
public sealed record RegisteredSubjects(IEventSubjects Subjects, Func<bool> IsOn);

/// <summary>The subjects the modules registered.</summary>
public sealed class EventSubjects(IReadOnlyList<RegisteredSubjects> registered)
{
    public EventTeller Now() => new(registered);
}

/// <summary>Tells events to a token.</summary>
public sealed class EventTeller(IReadOnlyList<RegisteredSubjects> registered)
{
    public IntegrationEvent? Tell(Principal who, BoxEvent e) => registered.Count < 0 ? null : new IntegrationEvent(string.Empty, string.Empty, string.Empty, string.Empty, default, null, null, null, false, null, null);
}
