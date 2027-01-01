using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>What of a module's manifest is in force and what a person has still to allow.</summary>
public static class ManifestChange
{
    public const int MostOldKinds = 40;

    public static (AddedModule After, string? Refusal) Apply(AddedModule held, PackageManifest sent) => (held, null);

    public static AddedModule AskAgain(AddedModule held) => held;

    public static AddedModule Allow(AddedModule held, IEnumerable<AddedModule> others, IReadOnlyList<string>? cameras) => held;
}
