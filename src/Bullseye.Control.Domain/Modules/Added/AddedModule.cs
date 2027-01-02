using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>A module a person added: what it says of itself, and what they allowed it. Never its key, never the key's hash.</summary>
/// <param name="Number">Its number, drawn at random so that it is never another module's (<see cref="ModuleSource"/>).</param>
/// <param name="Manifest">What it says of itself as it is in force; null until it has said so, or when what is stored no longer reads.</param>
/// <param name="Asked">What it says now and a person has still to allow; null when nothing waits.</param>
/// <param name="Revision">The number of the request, so that what is allowed is what was shown.</param>
/// <param name="RefusedRevision">The request a person answered with "Not now".</param>
/// <param name="OldKinds">The words of the kinds it no longer sends, for its old events.</param>
/// <param name="Rights">What a person allowed it, whatever its manifest asks for.</param>
/// <param name="Cameras">The cameras it reaches, or null for all of them, later ones too. An empty list is no camera.</param>
/// <param name="Allowed">True once a person allowed it.</param>
/// <param name="On">False while a person has switched it off.</param>
/// <param name="Ordinal">Which one it is of those with its name; null until it is allowed.</param>
/// <param name="LastSeen">When it last asked anything of Bullseye, to the minute; null before it ever did.</param>
/// <param name="CountedDay">The day <paramref name="CountedEvents"/> is of.</param>
public sealed record AddedModule(
    long Number,
    PackageManifest? Manifest,
    PackageManifest? Asked,
    int Revision,
    int? RefusedRevision,
    IReadOnlyDictionary<string, ModuleWords> OldKinds,
    TokenRights Rights,
    IReadOnlyList<string>? Cameras,
    bool Allowed,
    bool On,
    int? Ordinal,
    ModuleKeyFacts Key,
    DateTimeOffset CreatedAt,
    string CreatedByName,
    DateTimeOffset? LastSeen,
    DateOnly? CountedDay,
    int CountedEvents,
    ModuleStage Stage)
{
    /// <summary>The source its events carry, and its id wherever a module has one.</summary>
    public string Source { get; } = ModuleSource.Of(Number);

    /// <summary>The module as access control decides on it. Whether it is allowed, on and live is asked before.</summary>
    public ModuleActor ToActor() => ActorOf(Source, Rights, Cameras);

    /// <summary>Its name, with its number among those of that name from the second on: "Door contact 2". One that has said no name yet has its source.</summary>
    public string NameIn(string? language)
    {
        if (Manifest is null)
        {
            return Source;
        }

        return Numbered(Manifest.Name.In(language), Ordinal);
    }

    internal static ModuleActor ActorOf(string source, TokenRights rights, IReadOnlyList<string>? cameras) =>
        new(source, rights, cameras is null ? null : CameraScope.NoneExcept(cameras));

    internal static string Numbered(string name, int? ordinal) =>
        ordinal is > 1 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name} {ordinal}") : name;
}

/// <summary>
/// An added module as it comes with its key: what decides whether it is let in and what it may do, and its name for the audit log. It is read at
/// every request and every look of a stream, so what the module says of itself (<see cref="AddedModule"/>), which can be long, is not.
/// </summary>
/// <param name="EnglishName">Its name in English as its manifest has it; null until it has said one.</param>
/// <param name="Cameras">The cameras it reaches, or null for all of them, later ones too. An empty list is no camera.</param>
public sealed record ModuleCaller(
    long Number,
    string? EnglishName,
    int? Ordinal,
    TokenRights Rights,
    IReadOnlyList<string>? Cameras,
    bool Allowed,
    bool On,
    ModuleKeyFacts Key,
    DateTimeOffset? LastSeen,
    ModuleStage Stage)
{
    /// <summary>The source its events carry, and its id wherever a module has one.</summary>
    public string Source { get; } = ModuleSource.Of(Number);

    /// <summary>Its name as the logs have it, as <see cref="AddedModule.NameIn"/> says it without a language.</summary>
    public string Name => EnglishName is null ? Source : AddedModule.Numbered(EnglishName, Ordinal);

    /// <summary>The module as access control decides on it. Whether it is allowed, on and live is asked before.</summary>
    public ModuleActor ToActor() => AddedModule.ActorOf(Source, Rights, Cameras);
}

/// <summary>What is known of a module's key, which is stored as a hash alone.</summary>
/// <param name="MakerId">The administrator who made it, and with whom it goes.</param>
/// <param name="FirstUsed">When it was first used; null while it never was.</param>
/// <param name="EndedWhy">Why it ended, in one word; null while it has not.</param>
public sealed record ModuleKeyFacts(string MakerId, string MakerName, DateTimeOffset MadeAt, DateTimeOffset? FirstUsed, string? EndedWhy);

public enum ModuleStage
{
    Live,

    /// <summary>A person removed it and its things are going: no key of it is let in.</summary>
    Removing,

    /// <summary>It is gone but for its name and words, which the events that were kept still need.</summary>
    Remains,
}
