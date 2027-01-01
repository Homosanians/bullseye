namespace Bullseye.Control.Host.Modules.Added;

/// <summary>What is known of a module's key, which is stored as a hash alone.</summary>
/// <param name="MakerId">The administrator who made it, and with whom it goes.</param>
/// <param name="EndedWhy">One of <see cref="ModuleKeys"/>'s reasons; null while it has not ended.</param>
public sealed record ModuleKeyFacts(string MakerId, string MakerName, DateTimeOffset MadeAt, DateTimeOffset? FirstUsed, string? EndedWhy);

/// <summary>Why a module's key ended, other than by a new one taking its place.</summary>
public static class ModuleKeys
{
    public const string MakerDeleted = "maker_deleted";
    public const string MakerDemoted = "maker_demoted";
    public const string Unused = "unused";
}
