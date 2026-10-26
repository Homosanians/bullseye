using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Testing;

/// <summary>The <c>colorblob</c> family (D19): registered like any family, with no model file. E2e builds only.</summary>
public sealed class ColorBlobFamily : IDetectorFamily
{
    public const string FamilyName = "colorblob";

    public IReadOnlyList<string> Families { get; } = [FamilyName];

    public bool UsesModelFile => false;

    public IDetector Create(ModelEntry entry, string modelsDirectory, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Family == FamilyName
            ? new ColorBlobDetector(entry)
            : throw new DetectorLoadException($"The colorblob family cannot build the {entry.Family} entry {entry.Name}.");
    }
}
