using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Search;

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
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("search/events", SearchEventsAsync)
            .WithName("SearchEvents").WithTags("Search")
            .RequireAccess(AccessAction.UseApp)
            .Produces<EventSearchResponseModel>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> SearchEventsAsync(HttpContext context, EventSearch search, string? from, string? to, string[]? camera, string[]? source, string[]? type, string? before, string? limit)
    {
        List<FieldError> errors = [];
        DateTimeOffset? start = Time(from, "from", errors);
        DateTimeOffset? end = Time(to, "to", errors);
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
        foreach (string text in (type ?? []).Distinct(StringComparer.Ordinal))
        {
            if (EventType.TryParse(text, out EventType parsed))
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

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        string[] sources = [.. (source ?? []).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal)];
        var filter = new EventFilter(start, end, cameras, sources, types, string.IsNullOrEmpty(before) ? null : before, count);
        EventSearchResult result = await search.RunAsync(viewer, filter, context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers["Server-Timing"] = string.Create(CultureInfo.InvariantCulture, $"search;dur={result.Took.TotalMilliseconds:0.#}");
        return Results.Ok(new EventSearchResponseModel(result.Items, result.Next, result.Total));
    }

    private static DateTimeOffset? Time(string? value, string field, List<FieldError> errors)
    {
        if (value is null)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at))
        {
            return at;
        }

        errors.Add(new FieldError(field, $"{field} must be a time such as 2026-10-13T08:00:00Z."));
        return null;
    }
}
