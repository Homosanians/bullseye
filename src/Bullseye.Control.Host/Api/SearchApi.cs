using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Search;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The answer to <c>GET search/events</c>, newest first. <paramref name="Next"/> is the id to give as <c>before</c>, left out at the end;
/// <paramref name="Total"/> is given on the first page only (no <c>before</c>).
/// </summary>
public sealed record EventSearchResponseModel(
    IReadOnlyList<EventHitModel> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SearchTotal? Total);

/// <summary>
/// Search (Phase 1c). Every route needs a session (<see cref="AccessAction.UseApp"/>); every row is filtered for the user
/// by the rule of the event list (<see cref="EventsApi.MaySee"/>), on the server. A camera the user may not see answers
/// as a camera that does not exist.
/// </summary>
public static class SearchApi
{
    private const int MaxBeforeLength = 64;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("search/events", SearchEventsAsync)
            .WithName("SearchEvents").WithTags("Search")
            .RequireAccess(AccessAction.UseApp)
            .Produces<EventSearchResponseModel>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("search/events/{id}", OneEventAsync)
            .WithName("SearchEvent").WithTags("Search")
            .WithDescription("One event as a search result, by its id: what a notice's link opens. 404 alike for an event that is no longer kept and one the caller may not see.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<EventHitModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> OneEventAsync(string id, HttpContext context, EventSearch search, EventStore events, SettingsStore settings)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        if (id.Length > MaxBeforeLength || events.Find(id) is not { } row
            || await search.OneAsync(viewer, row, context.RequestAborted).ConfigureAwait(false) is not { } hit)
        {
            return Problems.Missing("The event");
        }

        // The clip window is its camera's pre-roll and post-roll, as a search result's.
        return Results.Ok(new CameraRolls(settings.Snapshot()).Of(hit.Event.CameraId) is { } own ? hit with { PreRollMs = own.Pre, PostRollMs = own.Post } : hit);
    }

    // The leave-out, label and zone parameters are the one filter, read from the query as one (FeedApi.QueryFilter); named here so
    // the document lists them.
    private static async Task<IResult> SearchEventsAsync(
        HttpContext context, EventSearch search, SettingsStore settings, CameraStore cameraStore, ZoneStore zones, FilterStore filters,
        string? from, string? to, string[]? camera, string[]? source, string[]? type, string? before, string? limit,
        string[]? notCamera, string[]? zone, string[]? notZone, string[]? label, string[]? notLabel, string[]? notSource, string? filter,
        string? timeOfDayFrom, string? timeOfDayTo, string? text, string[]? list, bool? near, string[]? person, bool? unknownFaces)
    {
        (FeedFilter feedFilter, List<FieldError> errors) = FeedApi.QueryFilter(context.Request, FeedApi.ListParameters);
        DateTimeOffset? start = EventsApi.Time(from, "from", errors);
        DateTimeOffset? end = EventsApi.Time(to, "to", errors);
        if (start is { } s && end is { } e && e <= s)
        {
            errors.Add(new FieldError("to", "Must be after from."));
        }

        int count = EventFilter.DefaultLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > EventFilter.MaxLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {EventFilter.MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        string[] cameras = [.. (camera ?? []).Distinct(StringComparer.Ordinal)];
        if (cameras.Any(c => !CameraIds.IsCanonical(c)))
        {
            errors.Add(new FieldError("camera", "Must be a camera id."));
        }

        if (cameras.Length > EventFilter.MaxCameras)
        {
            errors.Add(new FieldError("camera", $"At most {EventFilter.MaxCameras.ToString(CultureInfo.InvariantCulture)} cameras."));
        }

        List<EventType> types = [];
        bool badType = false;
        foreach (string written in (type ?? []).Distinct(StringComparer.Ordinal))
        {
            if (EventType.TryParse(written, out EventType parsed))
            {
                types.Add(parsed);
            }
            else
            {
                badType = true;
            }
        }

        if (badType)
        {
            errors.Add(new FieldError("type", "Must be a source and a kind, such as onvif_profile_m.person."));
        }

        if (types.Count > EventFilter.MaxTypes)
        {
            errors.Add(new FieldError("type", $"At most {EventFilter.MaxTypes.ToString(CultureInfo.InvariantCulture)} types."));
        }

        string[] sources = [.. (source ?? []).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal)];
        if (sources.Length > EventFilter.MaxSources)
        {
            errors.Add(new FieldError("source", $"At most {EventFilter.MaxSources.ToString(CultureInfo.InvariantCulture)} sources."));
        }

        TimeOfDayWindow? timeOfDay = TimeOfDayOf(timeOfDayFrom, timeOfDayTo, errors);
        Domain.Filters.FilterConditions? asked = ModuleConditions(text, list, errors, person, unknownFaces == true);

        // An event id is 28 characters; anything much longer is not one.
        if (before is { Length: > MaxBeforeLength })
        {
            errors.Add(new FieldError("before", "Must be an event id."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        // A module's conditions need its feature at view (permissions layer 1): a user without plates searches no plate text or list.
        if (Modules.ModuleGate.ConditionsFeatureRefusal(context, asked) is { } refused)
        {
            return refused;
        }

        if (asked is not null && Modules.ModuleGate.ConditionsRefusal(context.RequestServices, asked) is { } off)
        {
            return Problems.Invalid(new FieldError(text is not null ? "text" : list is { Length: > 0 } ? "list" : person is { Length: > 0 } ? "person" : "unknownFaces",
                off.Message));
        }

        (asked, FieldError? unshown) = WithFaceScope(asked, context.RequestServices, viewer, cameraStore);
        if (unshown is not null)
        {
            return Problems.Invalid(unshown);
        }

        (Domain.Filters.FilterClause? saved, IResult? unknown) = FiltersApi.Saved(filter, context, viewer, filters, cameraStore, zones, settings);
        if (unknown is not null)
        {
            return unknown;
        }

        // A read is taken while its event lasts: the window reaches back and on by the longest an event stays open (events.max_duration,
        // the largest of the box's and the cameras' own).
        TimeSpan longest = new[] { settings.ResolveGlobal().Settings.MaxEventDuration }
            .Concat(cameraStore.List().Select(device => settings.Resolve(device.Id).Settings.MaxEventDuration)).Max();
        asked = WithFound(asked, context.RequestServices, cameras, start, end, near == true, longest);
        saved = WithConditions(saved, asked, Notifications.FilterEvents.Box(cameraStore, zones, settings));

        var query = new EventFilter(start, end, cameras, sources, types, string.IsNullOrEmpty(before) ? null : before, count)
        {
            Narrow = feedFilter.Resolve(FeedApi.ZonesOf(cameraStore, zones)),
            Saved = saved,
            TimeOfDay = timeOfDay,
            Zone = settings.ResolveGlobal().Settings.TimeZone,
        };
        EventSearchResult result = await search.RunAsync(viewer, query, context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers["Server-Timing"] = string.Create(CultureInfo.InvariantCulture, $"search;dur={result.Took.TotalMilliseconds:0.#}");
        // The clip window of each result is its camera's pre-roll and post-roll, read once for the page.
        var rolls = new CameraRolls(settings.Snapshot());
        EventHitModel[] items =
        [
            .. result.Items.Select(hit => rolls.Of(hit.Event.CameraId) is { } own ? hit with { PreRollMs = own.Pre, PostRollMs = own.Post } : hit),
        ];
        return Results.Ok(new EventSearchResponseModel(items, result.Next, result.Total));
    }

    /// <summary>
    /// The conditions a module contributes, asked of Search as their own words (1f Task 18: they are the filter's conditions,
    /// <c>text_match</c> and <c>list_match</c>, so a saved filter holds the same): <c>text</c>, a read's text (<c>?</c> one character, <c>*</c>
    /// any run, similar characters alike, one character off without a wildcard, from three characters a part of the plate, and from four one
    /// edit off a part), and <c>list</c>, the ids of lists a read is on (any of
    /// them); 1h Task 13's <c>person</c>, people by id (a face that named one, <c>identity_match</c>), and <c>unknownFaces</c>, a face that named
    /// no one (<c>unknown_face</c>): both asked are either, as no face is both. Null when none is asked; refused (the error added) when one
    /// cannot be used.
    /// </summary>
    public static Domain.Filters.FilterConditions? ModuleConditions(string? text, string[]? list, List<FieldError> errors, string[]? person = null,
        bool unknownFaces = false)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var conditions = new List<Domain.Filters.FilterCondition>();
        if (text is not null)
        {
            // Search's own text finds a part of a plate too; a saved filter's text_match stays whole.
            conditions.Add(new Domain.Filters.TextMatchCondition(text.Trim()) { Parts = true });
        }

        string[] lists = [.. (list ?? []).Distinct(StringComparer.Ordinal)];
        if (lists.Length > 0)
        {
            conditions.Add(new Domain.Filters.ListMatchCondition(lists));
        }

        string[] people = [.. (person ?? []).Distinct(StringComparer.Ordinal)];
        Domain.Filters.FilterCondition? named = people.Length > 0 ? new Domain.Filters.IdentityMatchCondition(people) : null;
        Domain.Filters.FilterCondition? unknown = unknownFaces ? new Domain.Filters.UnknownFaceCondition() : null;
        if (named is not null && unknown is not null)
        {
            conditions.Add(new Domain.Filters.AnyOfCondition([[named], [unknown]]));
        }
        else if ((named ?? unknown) is { } face)
        {
            conditions.Add(face);
        }

        if (conditions.Count == 0)
        {
            return null;
        }

        var asked = new Domain.Filters.FilterConditions(conditions);
        int before = errors.Count;
        foreach (Domain.Alerts.RuleProblem problem in Domain.Filters.FilterConditions.Check(asked))
        {
            errors.Add(new FieldError(problem.Path.EndsWith(".text", StringComparison.Ordinal) ? "text"
                : problem.Path.EndsWith(".identities", StringComparison.Ordinal) ? "person" : "list", problem.Message));
        }

        return errors.Count == before ? asked : null;
    }

    /// <summary>
    /// Search's Person and Unknown faces (1h Task 13) in the scope of the modules that offer them, each by its own rule of who reads its faces
    /// (<see cref="Modules.IListReaders"/>, the faces module's <c>FaceReaders</c>): every person asked must be one the asker is shown, else
    /// the ask is refused at <c>person</c> exactly as for an id that is no one's, so it never tells who exists; and a face passes only on the
    /// cameras whose faces the asker may read (the recordings of the camera, not only its events). Unchanged without such a condition.
    /// </summary>
    private static (Domain.Filters.FilterConditions? Asked, FieldError? Unshown) WithFaceScope(Domain.Filters.FilterConditions? asked,
        IServiceProvider services, Principal viewer, CameraStore cameraStore)
    {
        if (asked is null || !Modules.ModuleGate.KindsOf(asked).Any(kind => kind is Domain.Filters.IdentityMatchCondition.Name or Domain.Filters.UnknownFaceCondition.Name))
        {
            return (asked, null);
        }

        Modules.ListReaders all = services.GetService<Modules.ListReaders>() ?? Modules.ListReaders.None;
        Modules.IListReaders[] readers = [.. (services.GetService<Modules.ModuleRegistry>()?.All ?? [])
            .Where(module => module.Contributes.FilterConditions.Contains(Domain.Filters.IdentityMatchCondition.Name, StringComparer.Ordinal))
            .Select(module => all.Of(module.Id)).OfType<Modules.IListReaders>()];
        HashSet<string> cameras = [.. cameraStore.List().Select(camera => camera.Id).Where(camera => readers.Any(reader => reader.MayRead(viewer, camera)))];
        bool unshown = false;

        Domain.Filters.FilterCondition Scoped(Domain.Filters.FilterCondition condition)
        {
            switch (condition)
            {
                case Domain.Filters.IdentityMatchCondition named:
                    unshown |= named.Identities.Any(id => !readers.Any(reader => reader.Shows(viewer, id)));
                    return named with { Cameras = cameras };
                case Domain.Filters.UnknownFaceCondition unknown:
                    return unknown with { Cameras = cameras };
                case Domain.Filters.AnyOfCondition anyOf:
                    return new Domain.Filters.AnyOfCondition([.. anyOf.Groups.Select(group => (IReadOnlyList<Domain.Filters.FilterCondition>)[.. group.Select(Scoped)])]);
                default:
                    return condition;
            }
        }

        var scoped = new Domain.Filters.FilterConditions([.. asked.All.Select(Scoped)]);
        return unshown ? (null, new FieldError("person", "A person was not found.")) : (scoped, null);
    }

    /// <summary>
    /// The asked text's reads as the trigram index of read keys finds them (a part of a plate, and with <paramref name="near"/>
    /// one edit off a part), so the query passes the events that show one (<see cref="Domain.Filters.TextMatchCondition.Found"/>). The look-up
    /// is scoped as the search is: the modules whose reads carry a text, the cameras asked, and the time widened each side by the longest an
    /// event stays open (<paramref name="longest"/>: a read is taken during its event). Unchanged without a ranked text, or while the index is still being filled (the condition then finds a part by
    /// the search key alone).
    /// </summary>
    private static Domain.Filters.FilterConditions? WithFound(Domain.Filters.FilterConditions? asked, IServiceProvider services, string[] cameras,
        DateTimeOffset? from, DateTimeOffset? to, bool near, TimeSpan longest)
    {
        if (asked is null || services.GetService<Modules.ModuleRegistry>() is not { } registry)
        {
            return asked;
        }

        var reads = services.GetRequiredService<TextReadStore>();
        string[] kinds = [.. registry.All.Select(module => module.Tier2).OfType<Domain.Modules.ModuleTier2>().Where(tier2 => tier2.Text)
            .Select(tier2 => tier2.Kind).Distinct(StringComparer.Ordinal)];
        var scope = new TextReadScope(kinds, null, cameras.Length == 0 ? null : cameras, from - longest, to + longest);
        return new Domain.Filters.FilterConditions([.. asked.All.Select(condition =>
            condition is Domain.Filters.TextMatchCondition { Parts: true } text && Domain.Tier2.EnrichmentText.PartQuery(text.Text) is not null
                && reads.Search(text.Text, scope, near) is { } found
                ? text with { Found = found.Select(one => one.Id).ToHashSet(StringComparer.Ordinal) }
                : condition)]);
    }

    /// <summary>
    /// A saved filter's clause with the asked conditions ANDed in, over its alias. With no saved filter the clause is the conditions alone, and
    /// keeps what the search reads without one: only what passed the camera's threshold (<c>weak = 0</c>).
    /// </summary>
    private static Domain.Filters.FilterClause? WithConditions(Domain.Filters.FilterClause? saved, Domain.Filters.FilterConditions? asked, Domain.Filters.FilterContext context)
    {
        if (asked is null)
        {
            return saved;
        }

        const string Alias = "sf";
        var sql = new Domain.Filters.FilterSqlWriter("$sq");
        string where = asked.Sql(sql, context, saved?.Alias ?? Alias);
        return saved is null
            ? new Domain.Filters.FilterClause(Alias, $"({where}) AND {Alias}.weak = 0", sql.Parameters)
            : new Domain.Filters.FilterClause(saved.Alias, $"({saved.Sql}) AND ({where})", [.. saved.Parameters, .. sql.Parameters]);
    }

    /// <summary>
    /// "Every day from 20:00 to 02:30": <c>timeOfDayFrom</c> and <c>timeOfDayTo</c> ("HH:mm", on the box's wall clock), both or neither;
    /// a "to" before the "from" crosses midnight. Null for none, and when refused (the error is added).
    /// </summary>
    public static TimeOfDayWindow? TimeOfDayOf(string? from, string? to, List<FieldError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (TimeOfDayWindow.TryParse(from, to, out TimeOfDayWindow? window, out string? refused))
        {
            return window;
        }

        errors.Add(new FieldError(refused!, "Give both timeOfDayFrom and timeOfDayTo as HH:mm (00:00 to 23:59), and not the same time."));
        return null;
    }
}
