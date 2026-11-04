using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Api;

/// <summary>A model of the AI host's registry (D2). <paramref name="Refused"/> says why it was not loaded; null when it was not refused.</summary>
public sealed record IntelligenceModelEntry(string Name, string Version, string Family, string Licence, string TrainingData, string? Refused);

/// <summary>The detections marked wrong and kept for training (D29): the dataset "False alarm" fills (1d Task 15d), its marks and the bytes of their copies.</summary>
public sealed record WrongDetectionsModel(long Count, long Bytes);

/// <summary>
/// One camera on the Intelligence page: its own settings, and what the AI host reports of it while it runs (null otherwise).
/// <paramref name="Note"/> says what the admin should know: the box is under the Analysis tier, or the AI host refused the camera.
/// <paramref name="LowerSubFpsAdvised"/> is the AI host's advice, passed on as it came: the camera's decoding costs a large share of the box.
/// </summary>
public sealed record IntelligenceCameraModel(
    string Camera,
    bool Enabled,
    IReadOnlyList<string> Wake,
    double? DecodeMsPerFrame,
    double? InferenceMs,
    double? DecodedFps,
    int? RateInForce,
    long? ShedFramesHour,
    string? Feed,
    bool PtzAway,
    string? Note,
    bool LowerSubFpsAdvised);

/// <summary>The AI host as the admin sees it (1d Task 12b; the page is Task 18). <paramref name="Running"/> is false while it is not reached.</summary>
public sealed record IntelligenceModel(
    bool Running,
    string SiteId,
    string? Device,
    string? Model,
    string? ModelVersion,
    bool ModelLoaded,
    IReadOnlyList<IntelligenceModelEntry> Models,
    double? GpuBusy,
    long? GpuMemoryBytes,
    int? CapacityEstimate,
    WrongDetectionsModel WrongDetections,
    IReadOnlyList<IntelligenceCameraModel> Cameras);

/// <summary>
/// <c>GET intelligence</c>: the AI host's status passed through, beside each camera's own settings. For admins only. A model the AI host
/// refused, or did not load in time, is named with its reason so the admin sees it.
/// </summary>
public static class IntelligenceApi
{
    /// <summary>The reason given for a model the AI host refused at the last push when its status names none (a load that did not finish in time).</summary>
    public const string RefusedAtPush = "The AI host refused this model at the last change, or did not load it in time; it keeps the model it had.";

    public const string CameraRefused = "The AI host refused this camera's analysis settings.";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("intelligence", async (IAiHost ai, AnalysisConfigurationPusher pusher, SettingsStore settings, CameraStore cameras, ControlDatabase database, BoxMemory memory, WrongDetectionStore wrong, CancellationToken cancellation) =>
        {
            Wire.AiStatusReply? status = await ai.StatusAsync(cancellation).ConfigureAwait(false);
            (int count, long bytes) = wrong.Size();
            return Results.Ok(Build(status, pusher.Last, settings.Snapshot(), cameras.List(), database.SiteId(), memory.Note(), new WrongDetectionsModel(count, bytes)));
        })
        .WithName("GetIntelligence").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<IntelligenceModel>();

        // D29: "Clear the dataset", the admin's; every user's marks and their copies go.
        api.MapDelete("intelligence/wrong-detections", (WrongDetectionStore wrong) =>
        {
            wrong.Clear();
            return Results.NoContent();
        })
        .WithName("ClearWrongDetections").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent);
    }

    internal static IntelligenceModel Build(Wire.AiStatusReply? status, ApplyOutcome? last, StoredSettings stored, IReadOnlyList<CameraRecord> cameras, string siteId, string? memoryNote, WrongDetectionsModel? wrong = null)
    {
        var reported = new Dictionary<string, Wire.CameraAnalysisStatus>(StringComparer.Ordinal);
        foreach (Wire.CameraAnalysisStatus camera in status?.Cameras ?? [])
        {
            reported[camera.CameraId] = camera;
        }

        var models = new List<IntelligenceModelEntry>();
        foreach (Wire.ModelInfo model in status?.Models ?? [])
        {
            string? refused = model.Refused.Length > 0 ? model.Refused : model.Name == last?.RefusedModel ? RefusedAtPush : null;
            models.Add(new IntelligenceModelEntry(model.Name, model.Version, model.Family, model.Licence, model.TrainingData, refused));
        }

        // A refused name the status does not list (the AI host is away, or its registry has no such entry) is still named for the admin.
        if (last?.RefusedModel is { } refusedName && !models.Exists(model => model.Name == refusedName))
        {
            models.Add(new IntelligenceModelEntry(refusedName, string.Empty, string.Empty, string.Empty, string.Empty, RefusedAtPush));
        }

        var rows = new List<IntelligenceCameraModel>(cameras.Count);
        foreach (CameraRecord camera in cameras)
        {
            EffectiveSettings settings = stored.Resolve(camera.Id).Settings;
            Wire.CameraAnalysisStatus? seen = reported.GetValueOrDefault(camera.Id);
            bool refused = last?.RefusedCameras.Contains(camera.Id, StringComparer.Ordinal) == true;
            string? note = (refused, memoryNote) switch
            {
                (true, not null) => CameraRefused + " " + memoryNote,
                (true, null) => CameraRefused,
                _ => memoryNote,
            };
            rows.Add(new IntelligenceCameraModel(
                camera.Id,
                settings.DetectionEnabled,
                settings.DetectionWake,
                seen?.DecodeMsPerFrame,
                seen?.InferenceMs,
                seen?.DecodedFps,
                seen?.RateInForce,
                seen?.ShedFramesHour,
                seen is { Feed.Length: > 0 } ? seen.Feed : null,
                seen?.PtzAway == true,
                note,
                seen?.LowerSubFpsAdvised == true));
        }

        return new IntelligenceModel(
            status is not null,
            siteId,
            Text(status?.Device),
            Text(status?.Model),
            Text(status?.ModelVersion),
            status?.ModelLoaded == true,
            models,
            status is { GpuBusy: >= 0 } ? status.GpuBusy : null,
            status is { GpuMemoryBytes: >= 0 } ? status.GpuMemoryBytes : null,
            status is { CapacityEstimate: > 0 } ? status.CapacityEstimate : null,
            wrong ?? new WrongDetectionsModel(0, 0),
            rows);
    }

    private static string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
