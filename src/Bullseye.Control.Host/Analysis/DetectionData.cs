using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// What the detection module made (1f Task 4), for "Delete this module's data": the events and objects of our source
/// (<see cref="AnalysisSources.ServerAnalytics"/>) with their best frames, their links, the rules' matches and marks of them, and the
/// wrong-detection marks with their copies, all in one transaction. Other modules' rows that hang from our objects (plates' and faces' rows in
/// <c>enrichments</c>, <c>tier2_jobs</c> and <c>embeddings</c>, with their crops) go with them: <see cref="Dependents"/> names them before, and the deletion counts them by
/// module. A camera's own events and objects stay (sources never merge), and so do server motion's events and the zones: zones are
/// the camera's settings, kept like the module's settings.
/// </summary>
public sealed class DetectionData(EventStore events, WrongDetectionStore marks) : IModuleDataOwner
{
    /// <summary>The detection module's id, as its manifest names it.</summary>
    public const string Id = "detection";

    private const string Logs = "logs";

    public string ModuleId => Id;

    /// <summary>
    /// The kinds of our source that are other modules' events (their manifests' <c>tier2.event</c>, 1f D11), with the module whose they
    /// are: they go with our events, counted as that module's dependents.
    /// </summary>
    public IReadOnlyDictionary<string, string> ModuleKinds { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public IReadOnlyList<ModuleTable> Tables { get; } =
    [
        new(Logs, "events", Shared: true),
        new(Logs, "objects", Shared: true),
        new(Logs, "object_links", Shared: true),
        new(Logs, "wrong_detections", Shared: false),
    ];

    public IReadOnlyList<ModuleDataDependent> Dependents() =>
        [.. events.DependentsOf(AnalysisSources.ServerAnalytics, ModuleKinds).Select(dependent => new ModuleDataDependent(dependent.Module, dependent.Table, dependent.Count))];

    public ModuleDataOwnerDeletion Delete(int expectedDependents)
    {
        SourceDeletion deletion = events.DeleteSource(
            AnalysisSources.ServerAnalytics,
            (connection, transaction) =>
                new Dictionary<string, int>(StringComparer.Ordinal) { ["logs.wrong_detections"] = WrongDetectionStore.DeleteRows(connection, transaction) },
            expectedDependents,
            ModuleKinds);
        IReadOnlyList<ModuleDataDependent> dependents =
            [.. deletion.Dependents.Where(dependent => dependent.Count > 0).Select(dependent => new ModuleDataDependent(dependent.Module, dependent.Table, dependent.Count))];
        if (deletion.Refused)
        {
            return new ModuleDataOwnerDeletion(new Dictionary<string, int>(), dependents, Refused: true);
        }

        marks.DeleteCopies();
        var deleted = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["logs.events"] = deletion.Events,
            ["logs.objects"] = deletion.Objects,
            ["logs.object_links"] = deletion.Links,
        };
        foreach ((string name, int count) in deletion.Also)
        {
            deleted[name] = count;
        }

        return new ModuleDataOwnerDeletion(deleted, dependents, Refused: false);
    }
}
