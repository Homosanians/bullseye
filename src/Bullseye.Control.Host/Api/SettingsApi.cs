using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The layered settings: the global layer, and one layer of overrides per camera. A read shows every
/// setting with the value in effect and the layer it comes from, and the layer's revision. A change is
/// read, checked and written by <see cref="SettingsStore"/> in one transaction, in this order: a stale
/// revision (409 <see cref="Problems.SettingsChanged"/>), a stored layer with unreadable parts (409
/// <see cref="Problems.SettingsUnreadable"/>), then the change on its own and in the whole
/// installation (422 <see cref="Problems.Validation"/>, a camera's id on an error about a camera the
/// request did not change). A save that changes what the recorder is told of takes a configuration
/// version and is pushed (<see cref="MediaLink.Changed"/>); one that does not is only stored.
/// <para>
/// No answer and no log line repeats a submitted value: free-text settings hold what people paste.
/// Bodies are never logged.
/// </para>
/// </summary>
public static class SettingsApi
{
    /// <summary>The largest body of a change: room for the list settings, nothing like a file.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("settings", (SettingsStore settings, EventStore events, SeenKindStore seen, HttpContext context) => Results.Ok(Model(settings.Snapshot(), null, TreeKinds(events, seen), ModulesOf(context))))
        .WithName("GetSettings").WithTags("Settings")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<SettingsModel>();

        api.MapPatch("settings", (HttpContext context, SettingsStore settings, CameraStore cameras, EventStore events, SeenKindStore seen, MediaLink link, ILoggerFactory loggers) =>
            UpdateAsync(context, null, settings, cameras, events, seen, link, loggers))
        .WithName("UpdateSettings").WithTags("Settings")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .TakesJson<UpdateSettingsModel>()
        .Produces<SettingsModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("devices/{id}/settings", (string id, SettingsStore settings, CameraStore cameras, EventStore events, SeenKindStore seen, HttpContext context) =>
            cameras.Find(id) is null ? Problems.Missing("The device") : Results.Ok(Model(settings.Snapshot(), id, TreeKinds(events, seen), ModulesOf(context))))
        .WithName("GetDeviceSettings").WithTags("Settings")
        .RequireAccess(AccessAction.EditCamera)
        .Produces<SettingsModel>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPatch("devices/{id}/settings", (string id, HttpContext context, SettingsStore settings, CameraStore cameras, EventStore events, SeenKindStore seen, MediaLink link, ILoggerFactory loggers) =>
            UpdateAsync(context, id, settings, cameras, events, seen, link, loggers))
        .WithName("UpdateDeviceSettings").WithTags("Settings")
        .RequireAccess(AccessAction.EditCamera)
        .TakesJson<UpdateSettingsModel>()
        .Produces<SettingsModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("settings/modes/{modeId}", (string modeId, ModeStore modes) =>
            BuiltInModes.All.Contains(modeId, StringComparer.Ordinal) ? Results.Ok(ModeModel(modeId, modes.Layer(modeId))) : Problems.Missing("The mode"))
        .WithName("GetModeSettings").WithTags("Settings")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<ModeSettingsModel>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("settings/modes/{modeId}", SaveModeAsync)
        .WithName("SaveModeSettings").WithTags("Settings")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .TakesJson<ModeSettingsRequest>()
        .Produces<ModeSettingsModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    /// <summary>
    /// The settings that vary by mode (modes spec 2026-11-23): <c>autotrack.enabled</c> alone, read by automatic follows. The catalog
    /// lets <c>recording.mode</c> take the mode level too, but nothing resolves recording with a mode ("recording as usual"), so a mode may not store it.
    /// </summary>
    public static IReadOnlyList<string> ModePaths { get; } = [SettingPaths.AutotrackEnabled];

    /// <summary>A mode's values, by path: only those the mode sets. None on the first run.</summary>
    public static ModeSettingsModel ModeModel(string modeId, SettingsLayer? layer)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (layer?.AutotrackEnabled is bool enabled)
        {
            values[SettingPaths.AutotrackEnabled] = enabled;
        }

        return new ModeSettingsModel(modeId, values);
    }

    /// <summary>
    /// Replaces a mode's values with the body's: a path left out is no longer set in the mode, so the setting is as without a mode. Checked at the mode
    /// level; a path that does not vary by mode is refused. A save of the active mode's values checks running automatic follows again.
    /// </summary>
    private static async Task<IResult> SaveModeAsync(string modeId, HttpContext context, ModeStore modes, SettingsStore settings, HomeAway.ModeClock clock)
    {
        if (!BuiltInModes.All.Contains(modeId, StringComparer.Ordinal))
        {
            return Problems.Missing("The mode");
        }

        JsonBody.Read<ModeSettingsRequest> body = await JsonBody.ReadAsync<ModeSettingsRequest>(context, MaxBodyBytes, StrictOptions(context)).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        Dictionary<string, JsonElement> values = body.Value!.Values ?? [];
        FieldError[] others = [.. values.Keys
            .Where(path => !ModePaths.Contains(path, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => Shortened(new FieldError(path, $"Only {string.Join(", ", ModePaths)} varies by mode.")))];
        if (others.Length > 0)
        {
            return Problems.Invalid(others);
        }

        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Apply(SettingsLayer.Empty, values, problems);
        if (problems.Count == 0)
        {
            problems.AddRange(SettingsValidator.Validate(layer, SettingLayer.Mode));
        }

        if (problems.Count > 0)
        {
            return Problems.Invalid([.. problems.Select(problem => Shortened(new FieldError(problem.Path, problem.Message)))]);
        }

        modes.SaveLayer(modeId, layer);
        string user = context.SignedInUser()?.Name ?? "-";
        string changed = values.Count == 0 ? "none set" : string.Join(", ", values.Keys.Order(StringComparer.Ordinal));
        context.Record(AuditActions.SettingsChanged, $"{user} changed the settings of {HomeAway.ModeClock.NameOf(modeId)}: {changed}.", null);
        if (string.Equals(clock.Current.Mode, modeId, StringComparison.Ordinal))
        {
            settings.NoteActiveModeChanged();
        }

        return Results.Ok(ModeModel(modeId, modes.Layer(modeId)));
    }

    // The app's options with a key twice refused, made once per app.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> Strict = [];

    /// <summary>
    /// The app's JSON options, refusing a key that appears twice in any object of the body, the
    /// <c>values</c> and the entries of a list setting included (a 400): the serializer would otherwise
    /// keep the last one without a word.
    /// </summary>
    private static JsonSerializerOptions StrictOptions(HttpContext context) =>
        Strict.GetValue(JsonBody.AppOptions(context), shared => new JsonSerializerOptions(shared) { AllowDuplicateProperties = false });

    /// <summary>
    /// Every setting the layer of <paramref name="cameraId"/> (null: the global layer) can set, as it resolves, from one snapshot. The
    /// event-recording family (<see cref="EventRecordPaths"/>) is listed for the kinds that matter here: each kind of a camera source the
    /// event log holds (the camera's own, for a camera; any camera's, globally), each kind a layer in effect here switches on or off, and
    /// our own kinds (<see cref="OurKinds"/>), whether or not the detector has made one yet.
    /// </summary>
    /// <param name="kinds">The (source, kind, camera) triples of the event log (<see cref="EventStore.Kinds"/>).</param>
    public static SettingsModel Model(StoredSettings stored, string? cameraId, IEnumerable<(string Source, string Kind, string? CameraId)> kinds, IEnumerable<ModuleManifest>? modules = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(kinds);
        ResolvedSettings resolved = cameraId is null ? stored.ResolveGlobal() : stored.Resolve(cameraId);

        // Only what this layer can set: a mode's settings in neither, the global-only ones not on a camera.
        SettingLayer level = cameraId is null ? SettingLayer.Global : SettingLayer.Camera;
        IEnumerable<string> recorded = kinds
            .Where(item => cameraId is null ? item.CameraId is not null : item.CameraId == cameraId)
            .Select(item => EventRecordPaths.Of(item.Source, item.Kind))
            .Concat(resolved.Settings.EventRecording.Keys)
            .Concat(OurKinds(resolved.Settings, modules))
            .Where(EventRecordPaths.IsValid)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        return new SettingsModel(
            [
                .. SettingCatalog.All.Where(info => info.AllowedAt(level)).Select(info => new SettingValueModel(
                    info.Path,
                    SettingsCodec.ValueOf(resolved.Settings, info.Path),
                    SourceOf(resolved, info.Path),
                    info.Unit,
                    info.Description)),
                .. recorded.Select(path => new SettingValueModel(
                    path,
                    SettingsCodec.ValueOf(resolved.Settings, path),
                    SourceOf(resolved, path),
                    SettingCatalog.EventRecord.Unit,
                    SettingCatalog.EventRecord.Description)),
            ],
            stored.RevisionOf(cameraId),
            stored.Unreadable.Any(problem => problem.CameraId == cameraId));
    }

    /// <summary>The box's modules, for the switches of their events; none where the host has no registry.</summary>
    private static IEnumerable<ModuleManifest>? ModulesOf(HttpContext context) => context.RequestServices.GetService<Modules.ModuleRegistry>()?.All;

    /// <summary>
    /// Our own kinds, each a switch of its own: our motion, one per label the scope's detector looks for (<c>detection.labels</c>), and the
    /// event of each module with tier-2 work that is on in the scope (1f D11).
    /// </summary>
    private static IEnumerable<string> OurKinds(EffectiveSettings settings, IEnumerable<ModuleManifest>? modules) =>
        settings.DetectionLabels
            .Select(label => EventRecordPaths.Of(AnalysisSources.ServerAnalytics, label))
            .Prepend(EventRecordPaths.ServerMotion)
            .Concat((modules ?? [])
                .Where(module => module.Tier2?.Event is not null && ModuleState.IsOnIn(module, settings))
                .Select(module => EventRecordPaths.Of(module.Tier2!.EventParts.Source, module.Tier2.EventParts.Kind)));

    /// <summary>
    /// The kinds the Event types tree lists: those the event log holds an event of, and those a camera sent that made no event, their
    /// Detect being off (<see cref="SeenKindStore"/>), so a type that starts off has a row to switch it on.
    /// </summary>
    internal static IEnumerable<(string Source, string Kind, string? CameraId)> TreeKinds(EventStore events, SeenKindStore seen) =>
        events.Kinds().Concat(seen.Kinds());

    private static string SourceOf(ResolvedSettings resolved, string path) =>
        (resolved.Sources.TryGetValue(path, out SettingSource source) ? source.Layer : SettingLayer.Default) switch
        {
            SettingLayer.Global => "global",
            SettingLayer.Camera => "camera",
            _ => "default",
        };

    private static async Task<IResult> UpdateAsync(HttpContext context, string? cameraId, SettingsStore settings, CameraStore cameras, EventStore events, SeenKindStore seen, MediaLink link, ILoggerFactory loggers)
    {
        JsonBody.Read<UpdateSettingsModel> body = await JsonBody.ReadAsync<UpdateSettingsModel>(context, MaxBodyBytes, StrictOptions(context)).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (cameraId is not null && cameras.Find(cameraId) is null)
        {
            return Problems.Missing("The device");
        }

        UpdateSettingsModel request = body.Value!;
        Dictionary<string, JsonElement> values = request.Values ?? [];
        bool discard = request.DiscardUnreadable == true;
        if (cameraId is null && OverTheDisk(values, link) is { } over)
        {
            return Problems.Invalid(over);
        }

        if (NotInstalled(values, context.RequestServices.GetService<Library.ModelLibrary>()) is { } missing)
        {
            return Problems.Invalid(missing);
        }

        if (cameraId is not null && Autotrack.AutotrackApi.ContinuousUnmeasured(values, context.RequestServices.GetService<PtzStore>()?.Capabilities(cameraId)) is { } unmeasured)
        {
            return Problems.Invalid(unmeasured);
        }

        if (cameraId is not null && PtzOnBesideMask(values, request.Inherit, cameraId, settings, context.RequestServices.GetService<Stills.PrivacyMasks>()) is { } masked)
        {
            return Problems.Invalid(masked);
        }

        // Everything switched on: checked against the camera's filter rule and written under the follow choice's gate, so a rule made meanwhile cannot stand
        // beside it.
        bool gated = cameraId is not null && values.ContainsKey(SettingPaths.AutotrackFollowEverything);
        if (gated)
        {
            await Autotrack.AutotrackApi.FollowChoice.WaitAsync(context.RequestAborted).ConfigureAwait(false);
        }

        try
        {
            return await SaveAsync(context, cameraId, settings, cameras, events, seen, link, loggers, values, request, discard).ConfigureAwait(false);
        }
        finally
        {
            if (gated)
            {
                Autotrack.AutotrackApi.FollowChoice.Release();
            }
        }
    }

    /// <summary>
    /// PTZ controls switched on again (<c>ptz.enabled</c> on, or reset to its default, on) on a camera that has a privacy mask, as the field's error: a camera
    /// with a privacy mask does not turn, so its controls would fail at every press. The mask goes first, on the camera's Zones tab.
    /// </summary>
    internal static FieldError? PtzOnBesideMask(Dictionary<string, JsonElement> values, IReadOnlyList<string>? inherit, string cameraId, SettingsStore settings, Stills.PrivacyMasks? masks)
    {
        bool on = values.TryGetValue(SettingPaths.PtzEnabled, out JsonElement value)
            ? value.ValueKind == JsonValueKind.True
            : inherit?.Contains(SettingPaths.PtzEnabled) == true;
        if (!on || masks is null || masks.Revision(cameraId).Length == 0 || settings.Resolve(cameraId).Settings.PtzEnabled)
        {
            return null;
        }

        return new FieldError(SettingPaths.PtzEnabled, "This camera has a privacy mask, and a camera with one does not turn. Remove the mask on its Zones tab first, then switch PTZ controls on.");
    }

    private static async Task<IResult> SaveAsync(
        HttpContext context, string? cameraId, SettingsStore settings, CameraStore cameras, EventStore events, SeenKindStore seen, MediaLink link, ILoggerFactory loggers,
        Dictionary<string, JsonElement> values, UpdateSettingsModel request, bool discard)
    {
        if (cameraId is not null && Autotrack.AutotrackApi.EverythingBesideFilter(values, cameraId, cameras, context.RequestServices.GetService<FilterRuleStore>(), context.RequestServices.GetService<FilterStore>()) is { } beside)
        {
            return Problems.Invalid(beside);
        }

        if (Modules.ModulesApi.UnavailableSwitch(values, context.RequestServices.GetService<Modules.ModuleRegistry>(),
            context.RequestServices.GetService<Library.ModelLibrary>()) is { } unavailable)
        {
            return Problems.Invalid(unavailable);
        }

        // The jurisdiction preset (1h D12), worked out on what is stored now: a preset chosen adds its starting values, and a value taken beyond
        // the preset waits for a confirmation. Either is saved only onto the layer it was worked out on, so a save meanwhile makes it stale.
        StoredSettings snapshot = settings.Snapshot();
        PresetPlan plan = PrivacyPresetsApi.Plan(snapshot, cameraId, values, request.Inherit);
        if (plan.Beyond.Count > 0 && request.ConfirmBeyondPreset != true)
        {
            return PrivacyPresetsApi.Refusal(plan);
        }

        values = plan.Values;
        long? revision = request.Revision ?? (plan.Chooses || plan.Beyond.Count > 0 ? snapshot.RevisionOf(cameraId) : null);
        SettingsSaveResult result = cameraId is null
            ? settings.UpdateGlobal(values, request.Inherit, discard, revision, Holds(link))
            : settings.UpdateCamera(cameraId, values, request.Inherit, discard, revision);

        if (result.IsStale)
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.SettingsChanged,
                "The settings were changed meanwhile",
                "Nothing was saved. Read the settings again and make the change on what they are now.");
        }

        if (result.IsUnreadable)
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.SettingsUnreadable,
                "Some stored settings cannot be read",
                "Nothing was saved. Saving would drop the parts that cannot be read; send the change again with discardUnreadable to save it and drop them.",
                errors: [.. result.Problems.Select(problem => new FieldError(problem.Problem.Path, "This part of the stored settings cannot be read."))]);
        }

        if (result.Problems.Count > 0)
        {
            // The camera was deleted between the look-up and the save.
            if (cameraId is not null && cameras.Find(cameraId) is null)
            {
                return Problems.Missing("The device");
            }

            return Problems.Invalid([.. Errors(result.Problems, cameraId)]);
        }

        if (result.ConfigVersion is not null)
        {
            link.Changed();
        }
        else
        {
            // Settings the media core's configuration does not carry (what counts, the rolls) still decide the event footage it keeps.
            link.EventFootageChanged();
        }

        LogChange(context, loggers, cameraId, result);
        if (plan.Chooses || plan.Beyond.Count > 0)
        {
            PrivacyPresetsApi.Audit(context, cameraId, plan, result.Stored ?? settings.Snapshot());
        }

        // What this save did, from its own transaction: a later save by someone else is not shown as this one.
        return Results.Ok(Model(result.Stored ?? settings.Snapshot(), cameraId, TreeKinds(events, seen), ModulesOf(context)));
    }

    /// <summary>
    /// <c>detection.model</c> names only a model the library offers (1d Task 18b): a detector whose file is here and verified, or the image's
    /// own, and a custom one only after its confirmation. Nothing waits for the AI host, which may be away: the library is this host's.
    /// </summary>
    internal static FieldError? NotInstalled(Dictionary<string, JsonElement> values, Library.ModelLibrary? library) =>
        library is not null
        && values.TryGetValue(SettingPaths.DetectionModel, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { } name
        && !library.Offers(name)
            ? new FieldError(SettingPaths.DetectionModel, "This model is not installed. Install it in the model library first.")
            : null;

    /// <summary>
    /// A fixed space limit bigger than the recordings location can hold beside its other data and the reserve, as the media core
    /// last measured it, as the field's error; null when it fits, is not being set, or the figure is not known
    /// (the spec: the configured number is then used alone). The media core caps a limit over its figure (<c>limit_capped</c>), so
    /// a size at most that figure is never capped. The most is said rounded down to a whole GB, so the figure said is taken.
    /// </summary>
    private static FieldError? OverTheDisk(Dictionary<string, JsonElement> values, MediaLink link)
    {
        if (!values.TryGetValue(SettingPaths.SpaceLimitBytes, out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out long bytes)
            || Holds(link) is not long holds
            || bytes <= holds)
        {
            return null;
        }

        long most = Math.Max(0, holds);
        string said = most >= 1_000_000_000
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{most / 1_000_000_000} GB")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{most / 1_000_000} MB");
        return new FieldError(SettingPaths.SpaceLimitBytes, $"This disk holds at most {said} of recordings.");
    }

    /// <summary>What the recordings location holds, as the media core last measured it; null when not known.</summary>
    private static long? Holds(MediaLink link) =>
        link.Reachable && link.LastStatus?.Storage is { HasFilesystemBytes: true } storage ? storage.FilesystemBytes : null;

    /// <summary>
    /// The refusals as field errors. A problem of the layer being saved has no camera id: it is about
    /// the request's own fields. A problem the save causes for a camera it did not change has that
    /// camera's id, unless it is the same contradiction the global layer already has on its own and the
    /// camera only inherits it, which would say the same thing once per camera.
    /// </summary>
    private static IEnumerable<FieldError> Errors(IReadOnlyList<InstallationProblem> problems, string? cameraId)
    {
        HashSet<string> ownPaths = [.. problems.Where(problem => problem.CameraId == cameraId).Select(problem => problem.Problem.Path)];
        return problems
            .Where(problem => problem.CameraId == cameraId
                || !(cameraId is null && ownPaths.Contains(problem.Problem.Path) && !(problem.Problem.Sources ?? []).Any(source => source.Layer == SettingLayer.Camera)))
            .Select(problem => Shortened(new FieldError(problem.Problem.Path, problem.Problem.Message, problem.CameraId == cameraId ? null : problem.CameraId)))
            .Distinct();
    }

    /// <summary>The longest path an error shows. An unknown key comes back as its path, and a key can be anything a user pasted.</summary>
    public const int MaxShownPathLength = 64;

    /// <summary>The error with a path longer than <see cref="MaxShownPathLength"/> cut short, there and in the message.</summary>
    private static FieldError Shortened(FieldError error)
    {
        if (error.Path.Length <= MaxShownPathLength)
        {
            return error;
        }

        string shown = string.Concat(error.Path.AsSpan(0, MaxShownPathLength), "…");
        return error with { Path = shown, Message = error.Message.Replace(error.Path, shown, StringComparison.Ordinal) };
    }

    private static void LogChange(HttpContext context, ILoggerFactory loggers, string? cameraId, SettingsSaveResult result)
    {
        // A save that changed nothing in effect (the same values, or a value equal to the inherited one) is not worth a line.
        if (result.Changes.Count == 0)
        {
            return;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string user = context.SignedInUser()?.Name ?? "-";
        string changed = string.Join(", ", result.Changes.Select(change => change.Change.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        bool pushed = result.ConfigVersion is not null;

        // The paths only, never the values: free-text settings hold what people paste.
        string where = cameraId is null ? string.Empty : " for " + (context.RequestServices.GetService<CameraStore>()?.Find(cameraId)?.Name ?? cameraId);
        context.Record(AuditActions.SettingsChanged, $"{user} changed settings{where}: {changed}.", cameraId);
        if (cameraId is null)
        {
            ControlLog.GlobalSettingsChanged(logger, user, result.Revision, changed, pushed);
        }
        else
        {
            ControlLog.CameraSettingsChanged(logger, cameraId, user, result.Revision, changed, pushed);
        }
    }
}
