using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>
/// What a module that is not part of Bullseye says of itself in its <c>module.json</c>. It is not a <see cref="ModuleManifest"/>, most of
/// which names code inside Bullseye: this holds only what such a module may say. The form is
/// <c>src/Bullseye.Contracts/module-package.schema.json</c>. Equal when every word, right and event is, the events in their order.
/// </summary>
/// <param name="Id">The module's id, no built-in module's. Two added modules may share one, so nothing is kept under it (<see cref="ModuleSource"/>).</param>
/// <param name="Version">Its version, major.minor.patch.</param>
/// <param name="Name">What it calls itself.</param>
/// <param name="Author">Who made it, by its own word.</param>
/// <param name="Rights">What it asks for, a closed set (<see cref="ModuleRightRules.IsClosed"/>). It has what a person allowed, not this.</param>
/// <param name="Events">The kinds of events it sends, each kind once.</param>
public sealed record PackageManifest(string Id, string Version, ModuleWords Name, string Author, TokenRights Rights, IReadOnlyList<PackageEvent> Events)
{
    /// <summary>The text it was read from, to be stored as it came; null when it was not read. It has no part in whether two are equal.</summary>
    public string? Text { get; init; }

    public bool Equals(PackageManifest? other) =>
        other is not null
        && (Id, Version, Name, Author, Rights) == (other.Id, other.Version, other.Name, other.Author, other.Rights)
        && Events.SequenceEqual(other.Events);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add((Id, Version, Name, Author, Rights));
        foreach (PackageEvent each in Events)
        {
            hash.Add(each);
        }

        return hash.ToHashCode();
    }
}

/// <summary>One kind of event a module sends.</summary>
/// <param name="Kind">The kind as the module sends it.</param>
/// <param name="Name">What people call it.</param>
/// <param name="Icon">One of <see cref="PackageIcons.All"/>, or null for the picture of an unknown kind.</param>
public sealed record PackageEvent(string Kind, ModuleWords Name, string? Icon);

/// <summary>The names of the pictures a module may choose from. They are published: a name is never taken out or given another meaning.</summary>
public static class PackageIcons
{
    public static IReadOnlyList<string> All { get; } =
    [
        "alert", "animal", "battery", "bell", "button", "door", "face", "gate", "light", "lock", "motion", "network", "package", "person",
        "plate", "power", "smoke", "sound", "temperature", "vehicle", "water", "window",
    ];
}
