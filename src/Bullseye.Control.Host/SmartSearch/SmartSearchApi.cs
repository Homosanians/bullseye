using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// The ranked search's question (1g D15): a saved filter, or the query words of <c>search/events</c> (cameras, types), plus the sentence and
/// the time. <paramref name="Keep"/> are phrases the user took back from the answer's chips (D16): they stay in the sentence.
/// <paramref name="SimilarTo"/> is an object to find others like, in place of a sentence, among objects of its label unless
/// <paramref name="AnyLabel"/> (add-only).
/// </summary>
public sealed record SmartSearchRequest(
    string? Filter,
    string? Text,
    string? From,
    string? To,
    IReadOnlyList<string>? Cameras,
    IReadOnlyList<string>? Types,
    int? Limit,
    IReadOnlyList<string>? Keep,
    string? SimilarTo = null,
    bool? AnyLabel = null);

/// <summary>Why an item ranks where it does: an attribute's value (<c>&lt;attribute&gt;:&lt;value&gt;</c>) or the sentence, its score and its word.</summary>
public sealed record SmartSearchReasonModel(string Kind, string Label, double Score, string Word);

/// <summary>
/// One item: a tracked object, by its detection event (its read folded in, D4), or a scene. <paramref name="Score"/> is left out of an
/// unranked item: the answer of the other conditions alone (no sentence asked or read), which is newest first, not best first.
/// <paramref name="Label"/> is the object's label (<c>person</c>) and <paramref name="Type"/> its event's <c>source.kind</c>
/// (<c>server_analytics.person</c>), so a result reads as any other result of that event (add-only, Task 13); both null for a scene.
/// <paramref name="ObjectId"/> is the object's id, so the event's details can say what was read of it (add-only); null for a scene.
/// </summary>
public sealed record SmartSearchItemModel(
    string Kind, string Id, string CameraId, DateTimeOffset From, DateTimeOffset To,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] double? Score,
    IReadOnlyList<SmartSearchReasonModel> Reasons,
    string? Label = null,
    string? Type = null,
    string? ObjectId = null);

/// <summary>A camera's span that was not searched, and why: <c>module_off</c>, <c>worker_away</c>, <c>model_missing</c>, <c>not_indexed</c> or <c>too_many</c>.</summary>
public sealed record SmartSearchNotSearchedModel(string CameraId, DateTimeOffset From, DateTimeOffset To, string Why);

/// <summary>A word lifted out of the sentence (D16): a camera or zone by its id, or a day as its span; <paramref name="Phrase"/> as written.</summary>
public sealed record SmartSearchChipModel(string Kind, string Phrase, string? Id, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>
/// The ranked answer, best first. <paramref name="TextNotRead"/> is null when the sentence was read or none was asked; otherwise the items are
/// the other conditions' alone, newest first. <paramref name="Chips"/> are the words lifted out of the sentence (add-only, Task 10).
/// <paramref name="Similar"/> is the object searched by, when one was asked (add-only). <paramref name="Reindexing"/>: older hours are being
/// read again with the model in use (a set switch's reindex), so some may be missing; for every user, with no admin route (add-only).
/// <paramref name="MissingFamily"/>: with <c>textNotRead</c> <c>model_missing</c>, the family of the text model to install, as the model library
/// lists it (<c>embed-text</c>); null otherwise (add-only).
/// </summary>
public sealed record SmartSearchAnswerModel(
    IReadOnlyList<SmartSearchItemModel> Items,
    IReadOnlyList<SmartSearchNotSearchedModel> NotSearched,
    string? TextNotRead,
    IReadOnlyList<SmartSearchChipModel> Chips,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SmartSearchSimilarModel? Similar = null,
    bool Reindexing = false,
    string? MissingFamily = null);

/// <summary>An object's attribute value: its probability, its word (null below the camera's least confidence, so it passes nothing) and its model.</summary>
public sealed record SmartSearchAttributeModel(string Attribute, string Value, double Confidence, string? Word, string Model, string ModelVersion);

/// <summary>The model and version of an object's vectors.</summary>
public sealed record SmartSearchVectorModel(string Model, string ModelVersion);

/// <summary>
/// An object as smart search read it: its attributes, surest first, and its vectors' model (null while it has none).
/// <paramref name="CanFindSimilar"/>: it can be searched by, having a vector of the model in use (add-only).
/// </summary>
public sealed record SmartSearchObjectModel(IReadOnlyList<SmartSearchAttributeModel> Attributes, SmartSearchVectorModel? Vector, bool CanFindSimilar = false);

/// <summary>A scene: its camera, span, what made it, and the still at its start.</summary>
public sealed record SmartSearchSceneModel(string CameraId, DateTimeOffset From, DateTimeOffset To, string Trigger, string StillUrl);

/// <summary>A value of an attribute with its word.</summary>
public sealed record SmartSearchValueModel(string Value, string Word);

/// <summary>An attribute of the vocabulary: its word, the labels it is said of, and its values.</summary>
public sealed record SmartSearchVocabularyEntryModel(string Attribute, string Word, IReadOnlyList<string> Labels, IReadOnlyList<SmartSearchValueModel> Values);

/// <summary>
/// The vocabulary (1g D5) and <c>AttributeStrong</c>, the probability from which an attribute's value reads "strong" (D13): what a filter's
/// "strong only" appearance asks as its least confidence. Add-only.
/// </summary>
public sealed record SmartSearchVocabularyModel(int Version, IReadOnlyList<SmartSearchVocabularyEntryModel> Items, double AttributeStrong);

/// <summary>The search's caps, when a host sets its own (tests); <see cref="SmartSearchApi.MaxAdmitted"/> otherwise.</summary>
public sealed record SmartSearchCaps(int Admitted);

/// <summary>
/// The ranked search (1g D15), under the API prefix of the module whose sentences are read (<see cref="SentenceReader"/>), so the core names
/// no module. <c>POST search</c> answers best first: camera scope, then time, then the filter's other conditions, then the top k by vector.
/// <list type="bullet">
/// <item><b>Who:</b> a signed-in user with the module's feature at view; every camera is one whose recordings they may see, so a camera-scoped
/// user's page is full of their own cameras. Admin is not needed.</item>
/// <item><b>The sentence:</b> its camera, zone and day words are lifted into chips (D16, <see cref="QueryWords"/>) and narrow the search; the
/// rest is read once per embedding model (<see cref="SentenceReader"/>), and each result's word is its model's band for the rest's language.
/// A sentence the worker could not read leaves the other conditions alone, and says so (<c>textNotRead</c>).</item>
/// <item><b>What is answered:</b> what passes the floor read from the scores the sentence got in the scope (<see cref="RelativeFloor"/>), at
/// most the page's limit of each kind; a result under good reads <see cref="StrengthWords.Possible"/>. Saved conditions, notices and rules keep the fixed bands.</item>
/// <item><b>One item per object:</b> an object is its detection event, its read event folded in (D4); scenes join only a sentence with no other
/// condition (they have no attributes).</item>
/// <item>Answers while the module is off, as reads of its kept data do: the cameras it is off for are named not searched.</item>
/// </list>
/// A read: not audited. Its time goes to the module's <see cref="QueryMetric"/> figure.
/// </summary>
public static partial class SmartSearchApi
{
    /// <summary>The most items one answer holds (D15).</summary>
    public const int MaxLimit = 100;

    /// <summary>The items of an answer when none is asked: as many as a page of the feed.</summary>
    public const int DefaultLimit = FeedApi.DefaultLimit;

    /// <summary>The module figure a search's time goes to, when its manifest declares it (D15's metrics).</summary>
    public const string QueryMetric = "query_ms";

    /// <summary>The reason kinds.</summary>
    public const string AttributeReason = AttributeCondition.Name, DescribesReason = DescribesCondition.Name;

    /// <summary>The item kinds.</summary>
    public const string EventItem = "event", SceneItem = "scene";

    /// <summary>Why a camera's older hours were not searched: more objects passed the other conditions than one search ranks (<see cref="MaxAdmitted"/>).</summary>
    public const string TooMany = "too_many";

    /// <summary>Why a camera was not searched: its module is off there.</summary>
    public const string ModuleOff = "module_off";

    /// <summary>
    /// The most objects the other conditions admit to one search, newest first (a constant: no setting holds it); past it the older ones are
    /// not ranked. Task 18 measures what a long span costs.
    /// </summary>
    public const int MaxAdmitted = 10_000;

    private const int MaxBodyBytes = 16 * 1024;
    private const int MaxKeep = 16;
    private const string ApiRoot = "/api/v1/";

    public static void Map(RouteGroupBuilder api, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(services);
        ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
        foreach (SentenceReader reader in services.GetRequiredService<IReadOnlyList<SentenceReader>>())
        {
            if (registry.Find(reader.Module) is not { } module || !module.ApiPrefix.StartsWith(ApiRoot, StringComparison.Ordinal))
            {
                continue;
            }

            string name = string.Concat(module.Id.Split('_').Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
            RouteHandlerBuilder search = api.MapGroup(module.ApiPrefix[ApiRoot.Length..]).WithTags(module.Name)
                .MapPost("search", Handler(module, reader))
                .WithName($"{name}Search")
                .WithDescription("The ranked search (D15): best first, each item with its reasons; the cameras and hours not searched are named.")
                .RequireAccess(AccessAction.UseApp)
                .AnswersWhileModuleOff()
                .TakesJson<SmartSearchRequest>()
                .Produces<SmartSearchAnswerModel>()
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
                .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
                .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
            RouteGroupBuilder group = api.MapGroup(module.ApiPrefix[ApiRoot.Length..]).WithTags(module.Name);
            RouteHandlerBuilder objects = group.MapGet("objects/{id}", (string id, HttpContext context) => ObjectOf(context, module, id))
                .WithName($"{name}Object")
                .WithDescription("An object's attributes, each with its probability, word and model, and the model of its vectors; 404 for a camera the user may not see.")
                .RequireAccess(AccessAction.UseApp)
                .Produces<SmartSearchObjectModel>()
                .ProducesProblem(StatusCodes.Status404NotFound);
            RouteHandlerBuilder scenes = group.MapGet("scenes/{id}", (string id, HttpContext context) => SceneOf(context, id))
                .WithName($"{name}Scene")
                .WithDescription("A scene: its camera, span, trigger and the still at its start; 404 for a camera the user may not see.")
                .RequireAccess(AccessAction.UseApp)
                .Produces<SmartSearchSceneModel>()
                .ProducesProblem(StatusCodes.Status404NotFound);
            RouteHandlerBuilder vocabulary = group.MapGet("vocabulary", () => Results.Ok(VocabularyOf(module)))
                .WithName($"{name}Vocabulary")
                .WithDescription("The attributes and their values, with words (D5).")
                .RequireAccess(AccessAction.UseApp)
                .Produces<SmartSearchVocabularyModel>();
            if (module.UserAccess?.ToFeature() is { } feature)
            {
                search.RequireFeature(feature, FeatureLevel.View);
                objects.RequireFeature(feature, FeatureLevel.View);
                scenes.RequireFeature(feature, FeatureLevel.View);
                vocabulary.RequireFeature(feature, FeatureLevel.View);
            }
        }
    }

    /// <summary>The words of the attributes (the web's own words, from the module's namespace, take their place).</summary>
    private static readonly Dictionary<string, string> AttributeWords = new(StringComparer.Ordinal)
    {
        ["upper_color"] = "Top colour",
        ["lower_color"] = "Bottom colour",
        ["color"] = "Colour",
        [Vocabulary.Direction] = "Direction",
    };

    private static SmartSearchVocabularyModel VocabularyOf(ModuleManifest module) => new(
        Vocabulary.Version,
        [
            .. Vocabulary.All.Select(entry => new SmartSearchVocabularyEntryModel(
                entry.Attribute,
                AttributeWords.GetValueOrDefault(entry.Attribute) ?? Plain(entry.Attribute),
                entry.Labels.Contains(Vocabulary.EveryLabel) ? module.Tier2?.Labels ?? [] : entry.Labels,
                [.. entry.Values.Select(value => new SmartSearchValueModel(value, Plain(value)))])),
        ],
        StrengthWords.AttributeStrong);

    private static string Plain(string key) => key.Replace('_', ' ');

    private static IResult ObjectOf(HttpContext context, ModuleManifest module, string id)
    {
        IServiceProvider services = context.RequestServices;
        if (context.Principal() is not { } viewer || id.Length > 64 || services.GetRequiredService<ObjectStore>().Find(id) is not { } row
            || !AccessControl.Decide(viewer, AccessAction.ViewRecordings, row.CameraId).Allowed)
        {
            return Problems.Missing("The object");
        }

        double least = module.Tier2 is { } tier2
            ? Tier2.Tier2Enqueuer.LeastConfidence(tier2, services.GetRequiredService<SettingsStore>().Resolve(row.CameraId).Settings)
            : StrengthWords.AttributeStrong;
        var attributes = new List<SmartSearchAttributeModel>();
        SmartSearchVectorModel? vector = null;
        using SqliteConnection connection = services.GetRequiredService<LogDatabase>().Connect();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT search_key, confidence, model, model_version FROM enrichments INDEXED BY enrichments_by_object
                WHERE object_id = $id AND module = $module AND kind = $kind AND search_key IS NOT NULL ORDER BY confidence DESC, search_key;
                """;
            command.Parameters.AddWithValue("$id", row.Id);
            command.Parameters.AddWithValue("$module", module.Id);
            command.Parameters.AddWithValue("$kind", AttributeCondition.RowKind);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string[] parts = reader.GetString(0).Split(':', 2);
                double confidence = reader.IsDBNull(1) ? 0 : reader.GetDouble(1);
                if (parts.Length == 2)
                {
                    attributes.Add(new SmartSearchAttributeModel(parts[0], parts[1], Math.Round(confidence, 4),
                        confidence >= least ? AttributeCondition.WordOf(confidence) : null, reader.GetString(2), reader.GetString(3)));
                }
            }
        }

        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT model, model_version FROM embeddings INDEXED BY embeddings_by_owner
                WHERE owner_kind = 'object' AND owner_id = $id AND kind = $kind AND module = $module ORDER BY created_ms DESC LIMIT 1;
                """;
            command.Parameters.AddWithValue("$id", row.Id);
            command.Parameters.AddWithValue("$kind", SceneStore.VectorKind);
            command.Parameters.AddWithValue("$module", module.Id);
            using SqliteDataReader reader = command.ExecuteReader();
            if (reader.Read())
            {
                vector = new SmartSearchVectorModel(reader.GetString(0), reader.GetString(1));
            }
        }

        return Results.Ok(new SmartSearchObjectModel(attributes, vector, Compare(services, module, row.Id).NotComparable is null));
    }

    private static IResult SceneOf(HttpContext context, string id)
    {
        if (context.Principal() is not { } viewer || id.Length > 64
            || context.RequestServices.GetRequiredService<IReadOnlyList<SceneStore>>() is not [{ } store, ..] || store.Find(id) is not { } scene
            || !AccessControl.Decide(viewer, AccessAction.ViewRecordings, scene.CameraId).Allowed)
        {
            return Problems.Missing("The scene");
        }

        string still = string.Create(CultureInfo.InvariantCulture,
            $"api/v1/devices/{Uri.EscapeDataString(scene.CameraId)}/footage/still?at={scene.From.ToUnixTimeMilliseconds()}&stream=sub");
        return Results.Ok(new SmartSearchSceneModel(scene.CameraId, scene.From, scene.To, scene.Trigger, still));
    }

    private static Func<HttpContext, Task<IResult>> Handler(ModuleManifest module, SentenceReader reader) => context => SearchAsync(context, module, reader);

    private static async Task<IResult> SearchAsync(HttpContext context, ModuleManifest module, SentenceReader reader)
    {
        JsonBody.Read<SmartSearchRequest> body = await JsonBody.ReadAsync<SmartSearchRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        SmartSearchRequest request = body.Value!;
        var errors = new List<FieldError>();
        DateTimeOffset? askedFrom = EventsApi.Time(request.From, "from", errors);
        DateTimeOffset? askedTo = EventsApi.Time(request.To, "to", errors);
        if (askedFrom is { } f && askedTo is { } t && t <= f)
        {
            errors.Add(new FieldError("to", "Must be after from."));
        }

        int limit = request.Limit ?? DefaultLimit;
        if (limit is < 1 or > MaxLimit)
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        string[] askedCameras = [.. (request.Cameras ?? []).Distinct(StringComparer.Ordinal)];
        if (askedCameras.Any(camera => !CameraIds.IsCanonical(camera)) || askedCameras.Length > EventFilter.MaxCameras)
        {
            errors.Add(new FieldError("cameras", $"Give at most {EventFilter.MaxCameras.ToString(CultureInfo.InvariantCulture)} camera ids."));
        }

        var types = new List<EventType>();
        foreach (string written in (request.Types ?? []).Distinct(StringComparer.Ordinal))
        {
            if (EventType.TryParse(written, out EventType parsed))
            {
                types.Add(parsed);
            }
            else
            {
                errors.Add(new FieldError("types", "Must be a source and a kind, such as onvif_profile_m.person."));
                break;
            }
        }

        if (types.Count > EventFilter.MaxTypes)
        {
            errors.Add(new FieldError("types", $"At most {EventFilter.MaxTypes.ToString(CultureInfo.InvariantCulture)} types."));
        }

        if (request.Keep is { Count: > MaxKeep } || request.Keep?.Any(phrase => phrase is null || phrase.Length > DescribesCondition.MaxLength) == true)
        {
            errors.Add(new FieldError("keep", $"Give at most {MaxKeep.ToString(CultureInfo.InvariantCulture)} phrases, each of at most {DescribesCondition.MaxLength.ToString(CultureInfo.InvariantCulture)} characters."));
        }

        string text = request.Text?.Trim() ?? string.Empty;
        if (text.Length > DescribesCondition.MaxLength)
        {
            errors.Add(new FieldError("text", $"At most {DescribesCondition.MaxLength.ToString(CultureInfo.InvariantCulture)} characters."));
        }

        CheckSimilar(request, text, errors);
        if (text.Length == 0 && request.SimilarTo is null && string.IsNullOrEmpty(request.Filter) && askedCameras.Length == 0 && types.Count == 0)
        {
            errors.Add(new FieldError("text", "Describe what to find, or pick a filter."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        IServiceProvider services = context.RequestServices;
        // Before anything else is read, the module's being off included: an object not the viewer's to see is as one that does not exist.
        SimilarSource? example = null;
        if (request.SimilarTo is { } similarTo)
        {
            example = FindSimilar(services, module, viewer, similarTo);
            if (example is null)
            {
                return Problems.Missing("The object");
            }
        }

        CameraStore cameraStore = services.GetRequiredService<CameraStore>();
        ZoneStore zones = services.GetRequiredService<ZoneStore>();
        SettingsStore settings = services.GetRequiredService<SettingsStore>();
        FilterStore filters = services.GetRequiredService<FilterStore>();
        TimeProvider time = services.GetRequiredService<TimeProvider>();
        long started = time.GetTimestamp();
        DateTimeOffset now = time.GetUtcNow();

        (FilterClause? saved, IResult? unknown) = FiltersApi.Saved(request.Filter, context, viewer, filters, cameraStore, zones, settings);
        if (unknown is not null)
        {
            return unknown;
        }

        // Camera scope: the cameras whose recordings the user may see, of those asked; a camera they may not see is as one that does not exist.
        CameraRecord[] visible = [.. cameraStore.List().Where(camera => AccessControl.Decide(viewer, AccessAction.ViewRecordings, camera.Id).Allowed)];
        HashSet<string> scope = askedCameras.Length > 0
            ? [.. visible.Select(camera => camera.Id).Where(askedCameras.Contains)]
            : [.. visible.Select(camera => camera.Id)];

        // The sentence's place and day words (D16), from the cameras and zones the user may see.
        QueryPlace[] zonePlaces = [.. visible.SelectMany(camera => zones.List(camera.Id).Select(zone => new QueryPlace(zone.Id, zone.Name, camera.Id)))];
        QuerySplit split;
        try
        {
            split = QueryWords.Split(text, [.. visible.Select(camera => new QueryPlace(camera.Id, camera.Name))], zonePlaces, now,
                settings.ResolveGlobal().Settings.TimeZone, request.Keep);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // A name too costly to look for: nothing is lifted, and the sentence is read as written.
            split = new QuerySplit(text, []);
        }
        string[] chipCameras = [.. split.Chips.Where(chip => chip.Kind == QueryChip.Camera).Select(chip => chip.Id!)];
        string[] chipZones = [.. split.Chips.Where(chip => chip.Kind == QueryChip.Zone).Select(chip => chip.Id!).Distinct(StringComparer.Ordinal)];
        if (chipCameras.Length > 0)
        {
            scope.IntersectWith(chipCameras);
        }

        if (chipZones.Length > 0)
        {
            scope.IntersectWith(zonePlaces.Where(zone => chipZones.Contains(zone.Id)).Select(zone => zone.CameraId!));
        }

        // Time: as asked, narrowed to the days the sentence names.
        DateTimeOffset from = askedFrom ?? DateTimeOffset.UnixEpoch, to = askedTo ?? now;
        QueryChip[] days = [.. split.Chips.Where(chip => chip.Kind == QueryChip.Day)];
        if (days.Length > 0)
        {
            from = Max(from, days.Min(day => day.From!.Value));
            to = Min(to, days.Max(day => day.To!.Value));
        }

        // The cameras the module is off for are not searched; with no from asked, each such span starts at the camera's oldest object kept.
        var notSearched = new List<SmartSearchNotSearchedModel>();
        IReadOnlyList<string> on = ModuleState.OnCameras(module, new StoredSettingsView(settings.Snapshot()), scope);
        string[] offCameras = [.. scope.Where(camera => !on.Contains(camera)).Order(StringComparer.Ordinal)];
        Dictionary<string, DateTimeOffset> oldest = askedFrom is null && offCameras.Length > 0 ? OldestKept(services, offCameras) : [];
        foreach (string off in offCameras)
        {
            DateTimeOffset start = askedFrom is null ? Min(Max(from, oldest.GetValueOrDefault(off, to)), to) : from;
            notSearched.Add(new SmartSearchNotSearchedModel(off, start, Max(start, to), ModuleOff));
        }

        scope.IntersectWith(on);
        if (scope.Count == 0)
        {
            // Off costs nothing: no camera is left to search, so the sentence is not read and nothing else is asked.
            return Answer(context, module, time, started, [], notSearched, null, split, example?.Model);
        }

        Filter? savedFilter = string.IsNullOrEmpty(request.Filter) ? null : filters.Find(request.Filter);
        AttributeCondition[] attributes = [.. Attributes(savedFilter?.Conditions?.All ?? [])];
        bool others = saved is not null || types.Count > 0 || chipZones.Length > 0;
        var cutOff = new List<(string Camera, DateTimeOffset Before)>();
        Dictionary<string, Owner>? admitted = others
            ? Admitted(services, module, scope, from, to, chipZones, types, saved, services.GetService<SmartSearchCaps>()?.Admitted ?? MaxAdmitted, cutOff)
            : null;
        Dictionary<string, DateTimeOffset> oldestOn = askedFrom is null && cutOff.Count > 0 ? OldestKept(services, cutOff.Select(cut => cut.Camera)) : [];
        foreach ((string camera, DateTimeOffset before) in cutOff.OrderBy(cut => cut.Camera, StringComparer.Ordinal))
        {
            // The older matches past the cap: not searched, from the camera's oldest object (or the asked from) to the oldest one kept.
            DateTimeOffset start = askedFrom is null ? Min(Max(from, oldestOn.GetValueOrDefault(camera, before)), before) : Min(from, before);
            notSearched.Add(new SmartSearchNotSearchedModel(camera, start, before, TooMany));
        }

        var search = new Search(services, module, scope, from, to, admitted, attributes);

        List<SmartSearchItemModel> items;
        string? notRead = null;
        string? missingFamily = null;
        if (example is not null)
        {
            items = to < from ? [] : search.Similar(example, limit, request.AnyLabel == true);
            notSearched.AddRange(NotDescribedSpans(services, module, example.Comparison, scope, from, to));
        }
        else if (text.Length == 0)
        {
            items = to < from ? [] : search.Newest(limit);
        }
        else
        {
            // A sentence of chips alone leaves nothing to read: no failure, the chips narrow the other conditions.
            SentenceRead read = split.Rest.Length == 0
                ? new SentenceRead([], [], null)
                : await reader.ReadForSearchAsync(split.Rest, context.RequestAborted).ConfigureAwait(false);
            notRead = read.NotRead;
            missingFamily = read.MissingFamily;
            bool fallback = others || askedCameras.Length > 0 || !string.IsNullOrEmpty(request.Filter) || split.Chips.Count > 0;
            items = to < from ? []
                : split.Rest.Length > 0 && notRead is null ? search.Ranked(read, split.Rest, limit, scenes: !others)
                : fallback ? search.Newest(limit)
                : [];
            // A pair the worker could read and did not is named only beside a read one: when none was read, textNotRead already says so.
            foreach ((string model, string version, string why) in read.Unread.Where(pair => notRead is null && pair.Why != SentenceRead.NotIndexed))
            {
                notSearched.AddRange(Spans(Hours(services, module.Id, model, version, scope, from, to), from, to, why));
            }

            // What the model in use has really not described, from the stored rows, whichever sentences happen to be kept.
            if (to >= from && (read.Vectors is [{ } reading, ..] ? (reading.Model, reading.ModelVersion) : reader.ModelInUse()) is { } answering)
            {
                notSearched.AddRange(Spans(services.GetRequiredService<Tier2.CatchUpStore>().NotDescribed(module.Id, answering.Item1, answering.Item2, scope, from, to), from, to, SentenceRead.NotIndexed));
            }
        }

        return Answer(context, module, time, started, items, notSearched, notRead, split, example?.Model, missingFamily);
    }

    private static IResult Answer(HttpContext context, ModuleManifest module, TimeProvider time, long started, List<SmartSearchItemModel> items,
        List<SmartSearchNotSearchedModel> notSearched, string? notRead, QuerySplit split, SmartSearchSimilarModel? similar = null, string? missingFamily = null)
    {
        IServiceProvider services = context.RequestServices;
        double took = time.GetElapsedTime(started).TotalMilliseconds;
        context.Response.Headers["Server-Timing"] = string.Create(CultureInfo.InvariantCulture, $"search;dur={took:0.#}");
        if (module.Metrics.Any(metric => metric.Id == QueryMetric))
        {
            services.GetService<AiLoad.ModuleFigureIntake>()?.Take(module.Id, [new Contracts.Ai.ModuleFigure { Id = QueryMetric, Value = took }]);
        }

        return Results.Ok(new SmartSearchAnswerModel(
            items,
            notSearched,
            notRead,
            [.. split.Chips.Select(chip => new SmartSearchChipModel(chip.Kind, chip.Phrase, chip.Id, chip.From, chip.To))],
            similar,
            services.GetService<Tier2.ReindexJobs>()?.Going(module.Id) == true,
            missingFamily));
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    /// <summary>The <c>attribute</c> conditions of a filter, those inside an any-of too: what an item's attribute reasons are read for.</summary>
    private static IEnumerable<AttributeCondition> Attributes(IEnumerable<FilterCondition> conditions) =>
        conditions.SelectMany(condition => condition switch
        {
            AttributeCondition attribute => [attribute],
            AnyOfCondition anyOf => anyOf.Groups.SelectMany(Attributes),
            _ => [],
        });

    /// <summary>
    /// The objects that pass the other conditions (D15, before the top k): those that started in the scope and time, that entered a zone the
    /// sentence names, and whose detection event is of a type asked and passes the saved filter; the newest
    /// <paramref name="cap"/> of them, by object id. The events are asked of each object in its statement, never loaded. A camera whose older
    /// matches the cap cut off is added to <paramref name="cutOff"/>, with the start of its oldest object kept.
    /// </summary>
    private static Dictionary<string, Owner> Admitted(
        IServiceProvider services, ModuleManifest module, HashSet<string> scope, DateTimeOffset from, DateTimeOffset to,
        string[] zones, List<EventType> types, FilterClause? saved, int cap, List<(string Camera, DateTimeOffset Before)>? cutOff = null)
    {
        var objects = new Dictionary<string, Owner>(StringComparer.Ordinal);
        if (scope.Count == 0 || to < from)
        {
            return objects;
        }

        using SqliteConnection connection = services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        string zoned = zones.Length == 0 ? string.Empty
            : " AND EXISTS (SELECT 1 FROM json_each(o.zones_entered) z WHERE z.value IN (SELECT value FROM json_each($zones)))";
        string events = string.Empty;
        if (types.Count > 0 || saved is not null)
        {
            var where = new List<string>();
            if (types.Count > 0)
            {
                where.Add("(" + string.Join(" OR ", types.Select((type, n) =>
                {
                    command.Parameters.AddWithValue($"$ts{n}", type.Source);
                    command.Parameters.AddWithValue($"$tk{n}", type.Kind);
                    return $"(ev.source = $ts{n} AND ev.kind = $tk{n})";
                })) + ")");
            }

            if (saved is not null)
            {
                where.Add(FeedStore.SavedFilter(command, saved, "ev.id"));
            }

            events = $" AND EXISTS (SELECT 1 FROM events ev WHERE ev.id = o.event_id AND {string.Join(" AND ", where)})";
        }

        command.CommandText = ObjectsSql(zoned + events);
        command.Parameters.AddWithValue("$zones", JsonSerializer.Serialize(zones));
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$low", GlobalIds.Prefix(from));
        command.Parameters.AddWithValue("$high", GlobalIds.Prefix(to.AddMilliseconds(1)));
        command.Parameters.AddWithValue("$cap", cap + 1);
        SqliteParameter camera = command.Parameters.Add("$camera", SqliteType.Text);

        // One camera at a time, through objects_by_camera: its id range is the time, its order newest first, and at most cap + 1 are read.
        var found = new List<Owner>();
        var full = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in scope.Order(StringComparer.Ordinal))
        {
            camera.Value = id;
            int read = 0;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (++read > cap)
                {
                    full.Add(id);
                    break;
                }

                found.Add(new Owner(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), id,
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3))));
            }
        }

        List<Owner> kept = [.. found.OrderByDescending(owner => owner.Id, StringComparer.Ordinal).Take(cap)];
        foreach (Owner owner in kept)
        {
            objects[owner.Id] = owner;
        }

        // A camera that had more than were kept (its own read was full, or the newest of all took the page): its older matches are cut off.
        foreach (string id in found.Where(owner => !objects.ContainsKey(owner.Id)).Select(owner => owner.CameraId).Distinct(StringComparer.Ordinal))
        {
            full.Add(id);
        }

        foreach (string id in full)
        {
            // Up to the oldest kept of the camera, or of all when none of its own was kept.
            Owner? oldest = kept.LastOrDefault(owner => owner.CameraId == id) ?? kept.LastOrDefault();
            cutOff?.Add((id, oldest?.From ?? to));
        }

        return objects;
    }

    /// <summary>
    /// The objects of one camera (<c>$camera</c>) that started in the time, by the id range of their start (an object's id begins with its
    /// start, <see cref="GlobalIds.Prefix"/>), newest first, read through <c>objects_by_camera</c> for both the range and the order.
    /// </summary>
    internal static string ObjectsSql(string and) => $"""
        SELECT o.id, o.event_id, o.start_ms, coalesce(o.end_ms, o.start_ms) FROM objects o INDEXED BY objects_by_camera
        WHERE o.camera_id = $camera AND o.id >= $low AND o.id < $high AND o.start_ms >= $from AND o.start_ms <= $to{and}
        ORDER BY o.id DESC LIMIT $cap;
        """;

    /// <summary>The oldest moment an object was kept on each of these cameras; a camera with none has no entry.</summary>
    private static Dictionary<string, DateTimeOffset> OldestKept(IServiceProvider services, IEnumerable<string> cameras)
    {
        var oldest = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        using SqliteConnection connection = services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        // Object ids begin with their start's time prefix, so the first id of a camera (objects_by_camera) is its oldest object.
        command.CommandText = "SELECT start_ms FROM objects INDEXED BY objects_by_camera WHERE camera_id = $camera ORDER BY id LIMIT 1;";
        SqliteParameter camera = command.Parameters.Add("$camera", SqliteType.Text);
        foreach (string id in cameras)
        {
            camera.Value = id;
            if (command.ExecuteScalar() is long ms)
            {
                oldest[id] = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            }
        }

        return oldest;
    }
    /// <summary>The camera hours of one model and version's vectors in the scope and time.</summary>
    private static IEnumerable<(string Camera, long Hour)> Hours(
        IServiceProvider services, string module, string model, string version, HashSet<string> scope, DateTimeOffset from, DateTimeOffset to) =>
        scope.Count > 0 && to >= from && services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == module) is { } index
            ? index.Hours(model, version, scope, from, to).Select(hour => (hour.Camera, hour.HourMs))
            : [];

    /// <summary>Camera hours as spans: per camera, adjacent hours merged into one, so the list stays short.</summary>
    private static IEnumerable<SmartSearchNotSearchedModel> Spans(IEnumerable<(string Camera, long Hour)> found, DateTimeOffset from, DateTimeOffset to, string why)
    {
        const long Hour = 3_600_000;
        foreach (IGrouping<string, long> camera in found.GroupBy(hour => hour.Camera, hour => hour.Hour).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            long[] hours = [.. camera.Order()];
            long start = hours[0], end = hours[0];
            foreach (long hour in hours.Skip(1))
            {
                if (hour != end + Hour)
                {
                    yield return Span(camera.Key, start, end);
                    start = hour;
                }

                end = hour;
            }

            yield return Span(camera.Key, start, end);
        }

        SmartSearchNotSearchedModel Span(string camera, long first, long last) => new(
            camera, Max(from, DateTimeOffset.FromUnixTimeMilliseconds(first)), Min(to, DateTimeOffset.FromUnixTimeMilliseconds(last + Hour)), why);
    }

    /// <summary>An object of the answer: its detection event (null for one with none), camera and span.</summary>
    private sealed record Owner(string Id, string? EventId, string CameraId, DateTimeOffset From, DateTimeOffset To);

    /// <summary>One search's scope, time and other conditions, and how its items are made.</summary>
    /// <param name="admitted">The objects that pass the other conditions; null when there are none, so every object in the scope and time counts.</param>
    private sealed partial class Search(
        IServiceProvider services, ModuleManifest module, HashSet<string> scope, DateTimeOffset from, DateTimeOffset to,
        Dictionary<string, Owner>? admitted, AttributeCondition[] attributes)
    {
        private readonly ObjectStore _objects = services.GetRequiredService<ObjectStore>();
        private readonly EventStore _events = services.GetRequiredService<EventStore>();

        /// <summary>
        /// The sentence's best, by the one model that read it (<see cref="SentenceReader.ReadForSearchAsync"/>): objects and scenes each ranked
        /// and held to their own floor (<see cref="RelativeFloor"/>), then one list, surer words first and by score within a word.
        /// </summary>
        public List<SmartSearchItemModel> Ranked(SentenceRead read, string sentence, int limit, bool scenes)
        {
            if (scope.Count == 0 || read.Vectors is not [{ } vector, ..]
                || services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == module.Id) is not { } index
                || services.GetRequiredService<Library.ModelLibrary>().Catalogue.ScoreBands(vector.Model, vector.ModelVersion) is not { } bands)
            {
                return [];
            }

            var query = new VectorQuery(EmbeddingVectors.Decode(vector.Vector), vector.Model, vector.ModelVersion, scope, from, to, limit)
            {
                Owners = admitted is null && scenes ? null
                    : (kind, id) => kind == QuantizedVectorIndex.SceneOwner ? scenes : admitted is null || admitted.ContainsKey(id),
            };
            ScoreBand band = bands.For(sentence);
            FloorScores floors = RelativeFloor.Scores(bands);
            var items = new List<SmartSearchItemModel>();
            foreach (WordedOwner one in RelativeFloor.Merge(
                [.. index.QueryByKind(query).Select(kind => RelativeFloor.Keep(kind, band, floors, classes: kind.Kind == QuantizedVectorIndex.ObjectOwner))], band))
            {
                var describes = new SmartSearchReasonModel(DescribesReason, sentence, Math.Round(one.Owner.Score, 4), one.Word);
                if (Item(one.Owner, describes) is { } item)
                {
                    items.Add(item);
                }

                if (items.Count == limit)
                {
                    break;
                }
            }

            return items;
        }

        /// <summary>The objects that pass the other conditions alone, newest first: the answer when the sentence was not read, or none was asked.</summary>
        public List<SmartSearchItemModel> Newest(int limit)
        {
            IEnumerable<Owner> owners = admitted is not null ? admitted.Values : Admitted(services, module, scope, from, to, [], [], null, limit).Values;
            return [.. owners.OrderByDescending(owner => owner.From).ThenByDescending(owner => owner.Id, StringComparer.Ordinal).Take(limit)
                .Select(owner => ObjectItem(owner, null))];
        }

        private SmartSearchItemModel? Item(RankedOwner ranked, SmartSearchReasonModel describes)
        {
            if (ranked.OwnerKind == QuantizedVectorIndex.SceneOwner)
            {
                return services.GetRequiredService<IReadOnlyList<SceneStore>>() is [{ } store, ..] && store.Find(ranked.OwnerId) is { } scene
                    ? new SmartSearchItemModel(SceneItem, scene.Id, scene.CameraId, scene.From, scene.To, describes.Score, [describes])
                    : null;
            }

            Owner? owner = admitted?.GetValueOrDefault(ranked.OwnerId);
            if (owner is null && _objects.Find(ranked.OwnerId) is { } row)
            {
                owner = new Owner(row.Id, row.EventId, row.CameraId, row.Start, row.End ?? row.Start);
            }

            return owner is null ? null : ObjectItem(owner, describes);
        }

        /// <summary>
        /// An object as its detection event (the object itself when it has none), with the sentence's reason and those of the filter's attributes
        /// it has: read from its stored rows, so an object described before results were kept on its event gives them too.
        /// </summary>
        private SmartSearchItemModel ObjectItem(Owner owner, SmartSearchReasonModel? describes)
        {
            var reasons = new List<SmartSearchReasonModel>();
            if (describes is not null)
            {
                reasons.Add(describes);
            }

            if (attributes.Length > 0)
            {
                double least = module.Tier2 is { } tier2
                    ? Tier2.Tier2Enqueuer.LeastConfidence(tier2, services.GetRequiredService<SettingsStore>().Resolve(owner.CameraId).Settings)
                    : StrengthWords.AttributeStrong;
                SortedDictionary<string, (string Value, Enrichment Row)> chosen =
                    AppearanceAttributes.Best(services.GetRequiredService<EnrichmentStore>().ForObject(owner.Id, module.Id), least, Vocabulary.Direction);
                foreach (AttributeCondition attribute in attributes.DistinctBy(attribute => attribute.Attribute))
                {
                    if (chosen.TryGetValue(attribute.Attribute, out var held) && held.Row.Confidence is { } confidence
                        && attributes.Any(each => each.Attribute == attribute.Attribute && each.Values.Contains(held.Value, StringComparer.Ordinal)))
                    {
                        reasons.Add(new SmartSearchReasonModel(AttributeReason, Vocabulary.KeyOf(attribute.Attribute, held.Value), Math.Round(confidence, 4), AttributeCondition.WordOf(confidence)));
                    }
                }
            }

            // The result is the object's own event: its label and its event's source and kind, as any result of that event reads.
            string id = owner.EventId ?? owner.Id;
            string? label = _objects.Find(owner.Id)?.Label;
            string? type = _events.Find(id) is { } detection ? $"{detection.Source}.{detection.Kind}" : null;
            return new SmartSearchItemModel(EventItem, id, owner.CameraId, owner.From, owner.To, describes?.Score, reasons, label, type, owner.Id);
        }
    }
}
