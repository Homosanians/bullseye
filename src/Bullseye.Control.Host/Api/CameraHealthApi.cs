using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Health;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>One stretch of a camera's health strip.</summary>
/// <param name="State"><c>recording</c>, <c>low_quality</c>, <c>down</c>, <c>flapping</c> or <c>gap</c>.</param>
public sealed record HealthSpanModel(DateTimeOffset From, DateTimeOffset To, string State);

/// <summary>
/// A camera's health over the last day, week or month: its spans oldest first, from <paramref name="From"/> (the range's start, or the
/// camera's creation when later) to <paramref name="To"/> (now).
/// </summary>
/// <param name="AvailabilityPercent">0 to 100; null for a camera set to record nothing.</param>
/// <param name="Mode">The camera's recording mode now: <c>always</c>, <c>events</c> or <c>never</c>.</param>
public sealed record CameraHealthModel(DateTimeOffset From, DateTimeOffset To, string Mode, IReadOnlyList<HealthSpanModel> Spans, double? AvailabilityPercent, int Drops, int MinutesLost);

/// <summary>
/// A camera's health strip (<c>GET devices/{id}/health?range=24h|7d|30d</c>): what it recorded, where it was down, flapping or recorded in
/// low quality only, and its availability, drops and minutes lost, for anyone who may see the camera's events.
/// </summary>
public static class CameraHealthApi
{
    /// <summary>The most events a strip reads: a month of a camera that drops every few minutes is far fewer, since episodes merge.</summary>
    private const int MostEvents = 5000;

    /// <summary>How long before the range a closed problem is still looked for: one that started earlier and ended inside the range.</summary>
    private static readonly TimeSpan LookBack = TimeSpan.FromDays(90);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        // The route value is {id}: the access filter reads that name as the camera.
        api.MapGet("devices/{id}/health", GetAsync)
            .WithName("GetCameraHealth").WithTags("Health")
            .RequireAccess(AccessAction.ViewEvents)
            .Produces<CameraHealthModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>The length of a range the strip offers; null for any other.</summary>
    internal static TimeSpan? RangeOf(string? range) => range switch
    {
        null or "" or "24h" => TimeSpan.FromHours(24),
        "7d" => TimeSpan.FromDays(7),
        "30d" => TimeSpan.FromDays(30),
        _ => null,
    };

    private static async Task<IResult> GetAsync(string id, string? range, CameraStore cameras, SettingsStore settings, IMediaCore media, EventStore events, OpenEvents open, TimeProvider time, CancellationToken cancellation)
    {
        if (!VideoApi.IsDevice(id, cameras) || cameras.Find(id) is not { } camera)
        {
            return Problems.Missing("The device");
        }

        if (RangeOf(range) is not { } length)
        {
            return Problems.Invalid(new FieldError("range", "Must be 24h, 7d or 30d."));
        }

        DateTimeOffset to = time.GetUtcNow();
        DateTimeOffset from = to - length;
        if (camera.CreatedUtc > from)
        {
            from = camera.CreatedUtc < to ? camera.CreatedUtc : to;
        }

        EffectiveSettings effective = settings.Resolve(id).Settings;
        List<(StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges)> coverage = [];
        Dictionary<StreamRole, DateTimeOffset>? keptSince = null;
        if (effective.Mode != RecordingMode.Never && to > from)
        {
            try
            {
                coverage = await CoverageAsync(media, id, from, to, cancellation).ConfigureAwait(false);
                if (effective.Mode == RecordingMode.Always)
                {
                    keptSince = await KeptSinceAsync(media, id, cancellation).ConfigureAwait(false);
                }
            }
            catch (MediaUnavailableException)
            {
                return AdoptionApi.MediaDown();
            }
            catch (MediaRefusedException)
            {
                return Problems.Invalid(new FieldError("range", "The recorder cannot answer for this range."));
            }
        }

        IReadOnlyList<BoxEvent> health = HealthEventsOf(events, open, camera, from, to);
        CameraHealthSummary summary = HealthSpans.Build(from, to, effective.Mode, effective.Streams, coverage, health, keptSince: keptSince);
        return Results.Ok(new CameraHealthModel(
            // Where the strip starts: later than asked when retention removed the oldest footage.
            summary.Spans.Count > 0 ? summary.Spans[0].From : from,
            to,
            effective.Mode switch { RecordingMode.Never => "never", RecordingMode.EventsOnly => "events", _ => "always" },
            [.. summary.Spans.Select(span => new HealthSpanModel(span.From, span.To, span.State))],
            summary.AvailabilityPercent is { } percent ? Math.Round(percent, 1) : null,
            summary.Drops,
            summary.MinutesLost));
    }

    /// <summary>
    /// Each stream's footage from <paramref name="from"/> to <paramref name="to"/>, the newest reaching <paramref name="to"/> while it is
    /// being written (<see cref="RecordingWatch.StillFor"/>, the web's live edge).
    /// </summary>
    internal static async Task<List<(StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges)>> CoverageAsync(
        IMediaCore media, string cameraId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        Wire.CoverageReply reply = await media.GetCoverageAsync(
            new Wire.CoverageRequest { CameraId = cameraId, FromUnixMs = from.ToUnixTimeMilliseconds(), ToUnixMs = to.ToUnixTimeMilliseconds() }, cancellation).ConfigureAwait(false);
        List<(StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges)> coverage = [];
        foreach (Wire.StreamCoverage stream in reply.Streams)
        {
            StreamRole? role = stream.Role switch
            {
                Wire.StreamRole.Main => StreamRole.Main,
                Wire.StreamRole.Sub => StreamRole.Sub,
                _ => null,
            };
            if (role is { } known)
            {
                IReadOnlyList<(DateTimeOffset, DateTimeOffset)> ranges =
                    [.. stream.Ranges.Select(range => (DateTimeOffset.FromUnixTimeMilliseconds(range.StartUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(range.EndUnixMs)))];
                coverage.Add((known, HealthSpans.ReachNow(ranges, to, RecordingWatch.StillFor)));
            }
        }

        return coverage;
    }

    /// <summary>Each stream's oldest footage still kept: what is older was removed by retention, never lost.</summary>
    private static async Task<Dictionary<StreamRole, DateTimeOffset>> KeptSinceAsync(IMediaCore media, string cameraId, CancellationToken cancellation)
    {
        Wire.ExtentReply reply = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = cameraId }, cancellation).ConfigureAwait(false);
        var kept = new Dictionary<StreamRole, DateTimeOffset>();
        foreach (Wire.StreamExtent extent in reply.Streams)
        {
            StreamRole? role = extent.Role switch
            {
                Wire.StreamRole.Main => StreamRole.Main,
                Wire.StreamRole.Sub => StreamRole.Sub,
                _ => null,
            };
            if (role is { } known && extent.Range is { } range)
            {
                kept[known] = DateTimeOffset.FromUnixTimeMilliseconds(range.StartUnixMs);
            }
        }

        return kept;
    }

    /// <summary>
    /// The camera's health events that overlap the range: each kind read on its own, from <see cref="LookBack"/> before the range (or the
    /// camera's creation), so no other kind and nothing older crowds it out; and every one still open, however long ago it started, so a
    /// problem open for months is in today's strip.
    /// </summary>
    private static List<BoxEvent> HealthEventsOf(EventStore events, OpenEvents open, CameraRecord camera, DateTimeOffset from, DateTimeOffset to)
    {
        DateTimeOffset since = from - LookBack > camera.CreatedUtc ? from - LookBack : camera.CreatedUtc;
        var found = new Dictionary<string, BoxEvent>(StringComparer.Ordinal);
        foreach (string kind in SystemEventKinds.Health)
        {
            foreach (BoxEvent e in events.List(new EventQuery(since, to, EventSources.System, kind, camera.Id, null, MostEvents)))
            {
                found[e.Id] = e;
            }

            foreach ((string _, BoxEvent e) in open.OpenOf(EventSources.System, kind))
            {
                if (e.CameraId == camera.Id && e.StartUtc < to)
                {
                    found[e.Id] = e;
                }
            }
        }

        return [.. found.Values.Where(e => e.EndUtc is not { } end || end > from)];
    }
}
