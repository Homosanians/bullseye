using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;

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

    /// <summary>The subject as it is called now; null when nothing was recognised, and for an event the module did not make.</summary>
#pragma warning disable CA1716 // "Of" is a word of another language of .NET; no module here is written in it.
    EventSubject? Of(BoxEvent e);
#pragma warning restore CA1716
}

/// <summary>A module's subjects, with whether the module is on now.</summary>
public sealed record RegisteredSubjects(IEventSubjects Subjects, Func<bool> IsOn);

/// <summary>The subjects the modules registered.</summary>
public sealed class EventSubjects(IReadOnlyList<RegisteredSubjects> registered)
{
    /// <summary>What tells the events of one answer.</summary>
    public EventTeller Now() => new(registered);
}

/// <summary>
/// Tells events to a token, in one answer or one pass of a stream. The one place where it is decided what a token learns of an event: the list,
/// the changes, one event by id and the stream all come here. Whether a module is on is asked once, when it first matters. One thread.
/// </summary>
public sealed class EventTeller(IReadOnlyList<RegisteredSubjects> registered)
{
    private readonly Dictionary<RegisteredSubjects, bool> _on = [];

    /// <summary>
    /// The event as <paramref name="who"/> may know it; null when it is not theirs to know of: of no camera, of a camera out of the token's
    /// reach, or of a kind no screen shows any more. Weak detections are the caller's to leave out, by the store: the event does not
    /// always say that it is one.
    /// </summary>
    public IntegrationEvent? Tell(Principal who, BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.CameraId is not { } camera || RetiredEventKinds.Has(e.Source, e.Kind) || !AccessControl.Decide(who, AccessAction.ViewEvents, camera).Allowed)
        {
            return null;
        }

        RegisteredSubjects? owner = registered.FirstOrDefault(each => each.Subjects.Concerns(e));
        bool withheld = owner is not null && !AccessControl.DecideName(who, owner.Subjects.Feature, camera).Allowed;
        return new IntegrationEvent(
            e.Id,
            camera,
            e.Source,
            e.Kind,
            e.StartUtc,
            EventsApi.EndOf(e),
            owner is null ? LabelOf(e) : null,

            // A face is given a confidence when it is named, and none otherwise: told, it would say that somebody was recognised.
            withheld ? null : ConfidenceOf(e),
            FoundLater.Of(e.Data),
            owner is not null && !withheld && IsOn(owner) ? owner.Subjects.Of(e) : null,
            withheld ? true : null);
    }

    private bool IsOn(RegisteredSubjects module)
    {
        if (!_on.TryGetValue(module, out bool on))
        {
            _on[module] = on = module.IsOn();
        }

        return on;
    }

    /// <summary>What kind of object the event is about: the class its camera gave, or the detector's label, which is the event's kind.</summary>
    private static string? LabelOf(BoxEvent e) =>
        e.Data.TryGetValue(CameraEventData.ObjectClass, out string? named) && named.Length > 0 ? named
        : DetectorLabels.IsKnown(e.Kind) ? e.Kind
        : null;

    private static double? ConfidenceOf(BoxEvent e) =>
        e.Data.TryGetValue(CameraEventData.Confidence, out string? text)
        && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && value is >= 0 and <= 1
            ? value
            : null;
}
