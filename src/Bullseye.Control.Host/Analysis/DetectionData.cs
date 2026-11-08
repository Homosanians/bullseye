using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// What the detection module made (1f Task 4), for "Delete this module's data": the events and objects of our source
/// (<see cref="AnalysisSources.ServerAnalytics"/>) with their best frames, their links, the rules' matches and marks of them, and the
/// wrong-detection marks with their copies, all in one transaction. Other modules' rows that hang from our objects (plates' reads in
/// <c>enrichments</c>, their <c>tier2_jobs</c>) go with them: <see cref="Dependents"/> names them before, and the deletion counts them by
/// module. A camera's own events and objects stay (sources never merge), and so do server motion's events and the zones: zones are
/// the camera's settings, kept like the module's settings.
/// </summary>
public sealed class DetectionData(EventStore events, WrongDetectionStore marks) : IModuleDataOwner
{
    /// <summary>The detection module's id, as its manifest names it.</summary>
    public const string Id = "detection";

    private const string Logs = "logs";

    public string ModuleId => Id;

    public IReadOnlyList<ModuleTable> Tables { get; } =
    [
        new(Logs, "events", Shared: true),
        new(Logs, "objects", Shared: true),
        new(Logs, "object_links", Shared: true),
        new(Logs, "wrong_detections", Shared: false),
    ];

    public IReadOnlyList<ModuleDataDependent> Dependents() =>
        [.. events.DependentsOf(AnalysisSources.ServerAnalytics).Select(dependent => new ModuleDataDependent(dependent.Module, dependent.Table, dependent.Count))];

    public IReadOnlyDictionary<string, int> Delete()
    {
        SourceDeletion deletion = events.DeleteSource(AnalysisSources.ServerAnalytics, (connection, transaction) =>
            new Dictionary<string, int>(StringComparer.Ordinal) { ["logs.wrong_detections"] = WrongDetectionStore.DeleteRows(connection, transaction) });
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

        // Another module's rows, by module: "logs.enrichments (plates)".
        foreach (SourceDependent dependent in deletion.Dependents)
        {
            deleted[$"{Logs}.{dependent.Table} ({dependent.Module})"] = dependent.Count;
        }

        return deleted;
    }
}
