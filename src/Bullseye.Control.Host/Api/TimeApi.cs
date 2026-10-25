using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Time;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The box's clock against its NTP server. <paramref name="OffsetMs"/> is the server's clock minus the box's, in whole milliseconds;
/// null until the server has answered. <paramref name="State"/> is <c>ok</c>, <c>no-answer</c> or <c>unchecked</c>.
/// </summary>
public sealed record NtpStatusModel(string Server, string State, long? OffsetMs, DateTimeOffset? AnsweredAt);

/// <summary>The box's time: its time zone (IANA name), how times are shown, the time now, and the NTP status.</summary>
public sealed record BoxTimeModel(string Zone, string ClockFormat, string DateFormat, DateTimeOffset Now, NtpStatusModel Ntp);

/// <summary>
/// A camera's clock. <paramref name="OffsetMs"/> is the camera's clock minus the box's, to 100 ms, with the round trip taken off.
/// <paramref name="Mode"/> is <c>box</c>, <c>ntp</c> or <c>off</c>; <paramref name="State"/> is <c>in-sync</c>, <c>drifting</c> (more than 5 s
/// either way), <c>refused</c>, <c>unknown</c> or <c>unmanaged</c>; <paramref name="ZoneTakenAs"/> is <c>posix-rule</c> or <c>fixed-offset</c>.
/// <paramref name="Problem"/> is a sentence of the box's own words.
/// </summary>
public sealed record CameraClockModel(
    string CameraId,
    string Mode,
    string State,
    long? OffsetMs,
    DateTimeOffset? MeasuredAt,
    string? ZoneTakenAs,
    DateTimeOffset? LastSetAt,
    string? Problem);

/// <summary>
/// The box's time and the camera clocks: <c>GET time</c> for any signed-in user, <c>GET devices/{id}/clock</c> for whoever may watch
/// the camera live, and <c>POST devices/{id}/clock/sync</c> for whoever may edit it, which sets the camera's clock now in its mode (409
/// <c>clock-sync-off</c> in mode off, where the box writes nothing). A camera's own words never reach an answer.
/// </summary>
public static class TimeApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("time", (BoxTimeService time) => Results.Ok(Model(time.Snapshot())))
            .WithName("GetBoxTime").WithTags("Time")
            .RequireAccess(AccessAction.UseApp)
            .Produces<BoxTimeModel>();

        api.MapGet("devices/{id}/clock", (string id, CameraStore cameras, CameraClockWatch clocks) =>
                cameras.Find(id) is null || clocks.StatusOf(id) is not { } status ? Problems.Missing("The device") : Results.Ok(Model(status)))
            .WithName("GetDeviceClock").WithTags("Devices")
            .RequireAccess(AccessAction.ViewLive)
            .Produces<CameraClockModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("devices/{id}/clock/sync", SyncAsync)
            .WithName("SyncDeviceClock").WithTags("Devices")
            .RequireAccess(AccessAction.EditCamera)
            .Produces<CameraClockModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> SyncAsync(string id, HttpContext context, CameraStore cameras, CameraClockWatch clocks)
    {
        if (cameras.Find(id) is not { } camera || clocks.StatusOf(id) is not { } current)
        {
            return Problems.Missing("The device");
        }

        if (current.Mode == ClockSyncMode.Off)
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.ClockSyncOff,
                "The clock of this camera is not managed",
                "The server does not set this camera's clock while its clock setting is Off. Choose Sync from the server or Use NTP server first.");
        }

        CameraClockStatus? after = await clocks.SyncNowAsync(id, context.RequestAborted).ConfigureAwait(false);
        if (after is null)
        {
            return Problems.Missing("The device");
        }

        string who = context.SignedInUser()?.Name ?? "Someone";
        context.RequestServices.GetRequiredService<IAuditLog>().Write(
            context.Audit(AuditActions.DeviceChanged, $"{who} synced the clock of {camera.Name}.", id, outcome: after.State == ClockState.Refused ? "refused" : "done"));
        return Results.Ok(Model(after));
    }

    internal static BoxTimeModel Model(BoxTimeFacts facts) => new(
        facts.Zone,
        facts.ClockFormat == ClockFormat.H12 ? "12h" : "24h",
        facts.DateFormat switch
        {
            DateFormat.Mdy => "mdy",
            DateFormat.Ymd => "ymd",
            _ => "dmy",
        },
        facts.Now,
        new NtpStatusModel(
            facts.NtpServer,
            facts.NtpState switch
            {
                NtpCheckState.Ok => "ok",
                NtpCheckState.NoAnswer => "no-answer",
                _ => "unchecked",
            },
            facts.NtpOffset is { } offset ? Milliseconds(offset) : null,
            facts.NtpAnsweredAt));

    internal static CameraClockModel Model(CameraClockStatus status) => new(
        status.CameraId,
        status.Mode switch
        {
            ClockSyncMode.Ntp => "ntp",
            ClockSyncMode.Off => "off",
            _ => "box",
        },
        status.State switch
        {
            ClockState.InSync => "in-sync",
            ClockState.Drifting => "drifting",
            ClockState.Refused => "refused",
            ClockState.Unmanaged => "unmanaged",
            _ => "unknown",
        },
        status.Offset is { } offset ? Milliseconds(offset) : null,
        status.MeasuredAt,
        status.ZoneTakenAs,
        status.LastSetAt,
        status.Problem);

    private static long Milliseconds(TimeSpan span) => (long)Math.Round(span.TotalMilliseconds, MidpointRounding.AwayFromZero);

    /// <summary>The offset as a sentence for an alert: "12 seconds ahead of" or "3 seconds behind".</summary>
    internal static string Describe(TimeSpan offset)
    {
        double seconds = Math.Round(Math.Abs(offset.TotalSeconds), MidpointRounding.AwayFromZero);
        string unit = seconds == 1 ? "second" : "seconds";
        return string.Create(CultureInfo.InvariantCulture, $"{seconds:0} {unit} {(offset >= TimeSpan.Zero ? "ahead of" : "behind")}");
    }
}
