using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Faces;

/// <summary>The latest face coverage measurement.</summary>
public sealed record FaceCoverageReport(
    DateTimeOffset Made,
    DateTimeOffset From,
    DateTimeOffset To,
    double HeadRatio,
    int FloorPx,
    bool Capped,
    IReadOnlyList<CoverageCamera> Cameras,
    int Sampled,
    int Jobs,
    int Pending,
    IReadOnlyList<RereadCamera> Reread);

/// <summary>Measures where good faces are lost.</summary>
public sealed class FaceCoverageRuns : ITier2Results
{
    public const int DefaultDays = 7, MostDays = 30, DefaultSample = 50, MostSample = 200, MostTracks = 20_000;

    public FaceCoverageRuns(ModuleManifest module, ObjectStore objects, EnrichmentStore enrichments, SettingsStore settings, Tier2JobStore jobs,
        TimeProvider time, Func<string, (int Width, int Height)?>? mainSize = null)
    {
        ModuleId = module?.Id ?? throw new ArgumentNullException(nameof(module));
    }

    public string ModuleId { get; }

    public FaceCoverageReport Start(int days, int sample) => throw new NotImplementedException();

    public FaceCoverageReport? Latest() => throw new NotImplementedException();

    public void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply) => throw new NotImplementedException();
}
