using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>The channels each level uses: <c>push</c>, <c>email</c>.</summary>
public sealed record DeliveryChannelsModel(IReadOnlyList<string> Normal, IReadOnlyList<string> Important, IReadOnlyList<string> Critical);

/// <summary>A channel that cannot reach the user now, and why in plain words (no device, no mail server, no address).</summary>
public sealed record UnreachableChannelModel(string Channel, string Reason);

/// <summary>
/// A user's delivery settings: how notices reach them. <paramref name="QuietHours"/> is seven strings of 24 <c>0</c>/<c>1</c>, Monday first (an
/// hour <c>1</c> is quiet), on the wall clock of <paramref name="TimeZone"/> (null: the box's, <paramref name="BoxTimeZone"/>); null for none. In
/// quiet hours a normal notice is held back, an important one goes silent, a critical one goes. While <paramref name="PausedUntil"/> is ahead,
/// only critical notices go.
/// </summary>
/// <param name="Available">Every channel the box can send by, in the grid's order (<c>push</c>, <c>email</c>, then any added later): the grid's columns.</param>
/// <param name="Unreachable">Those of <paramref name="Available"/> that cannot reach this user now, whatever the levels say; a notice by these alone never comes.</param>
public sealed record DeliverySettingsModel(
    DeliveryChannelsModel Channels, IReadOnlyList<string>? QuietHours, string? TimeZone, string BoxTimeZone, DateTimeOffset? PausedUntil, IReadOnlyList<string> Available,
    IReadOnlyList<UnreachableChannelModel> Unreachable);

/// <summary>The channels each level uses, as sent. A level left out keeps what is stored.</summary>
public sealed record DeliveryChannelsRequest
{
    public IReadOnlyList<string?>? Normal { get; init; }

    public IReadOnlyList<string?>? Important { get; init; }

    public IReadOnlyList<string?>? Critical { get; init; }
}

/// <summary>
/// The body of <c>PUT notifications/delivery</c>, typed. What is left out keeps what is stored: a level left out of <see cref="Channels"/>,
/// and <see cref="QuietHours"/>, <see cref="TimeZone"/> or <see cref="PausedUntil"/> left out; <c>null</c> clears one. Each of the three
/// knows whether the body named it (its setter runs only then, a <c>null</c> included). A pause that has ended is none.
/// </summary>
public sealed class DeliverySettingsRequest
{
    private readonly IReadOnlyList<string?>? _quietHours;
    private readonly string? _timeZone;
    private readonly DateTimeOffset? _pausedUntil;

    public DeliveryChannelsRequest? Channels { get; init; }

    /// <summary>Seven strings of 24 <c>0</c>/<c>1</c>, Monday first (an hour <c>1</c> is quiet); null for none.</summary>
    public IReadOnlyList<string?>? QuietHours
    {
        get => _quietHours;
        init
        {
            _quietHours = value;
            QuietHoursSent = true;
        }
    }

    /// <summary>An IANA name; null for the server's.</summary>
    public string? TimeZone
    {
        get => _timeZone;
        init
        {
            _timeZone = value;
            TimeZoneSent = true;
        }
    }

    /// <summary>Until when every notice but critical is paused; null for no pause.</summary>
    public DateTimeOffset? PausedUntil
    {
        get => _pausedUntil;
        init
        {
            _pausedUntil = value;
            PausedUntilSent = true;
        }
    }

    [JsonIgnore]
    public bool QuietHoursSent { get; private init; }

    [JsonIgnore]
    public bool TimeZoneSent { get; private init; }

    [JsonIgnore]
    public bool PausedUntilSent { get; private init; }
}

/// <summary>The body of <c>PUT notifications/email</c>: the user's own address; null or empty removes it.</summary>
public sealed record MyEmailRequest(string? Email);

/// <summary>The signed-in user's own e-mail address, where e-mail notices go; null for none.</summary>
public sealed record MyEmailModel(string? Email);

/// <summary>An admin's read of another user's delivery: their settings, devices and address. Read only: the admin changes the address in Users.</summary>
public sealed record UserDeliveryModel(DeliverySettingsModel Delivery, IReadOnlyList<PushDeviceModel> Devices, string? Email);

/// <summary>
/// How notices reach a person, beside the Events page's subscriptions (what notifies). Every write is the signed-in user's
/// own: their delivery settings and their e-mail address (a device's name is in <see cref="PushApi"/>). None takes a user id; an admin reads
/// another user's at <c>users/{userId}/delivery</c> and changes their address in Users, as before. Every change is audited, never with the values.
/// </summary>
public static class DeliveryApi
{
    public const int MaxBodyBytes = 16 * 1024;

    private static readonly string[] KnownOrder = ["push", "email"];

    /// <summary>
    /// The channels a level can use, in the grid's order: the box's registered channels (<see cref="INotificationChannel"/>), push and e-mail first,
    /// then any added later by name. A channel added later starts on (the settings keep the channels turned off).
    /// </summary>
    public static IReadOnlyList<string> ChannelsOf(IEnumerable<INotificationChannel> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        return [.. channels.Select(channel => channel.Name).Distinct(StringComparer.Ordinal)
            .OrderBy(name => Array.IndexOf(KnownOrder, name) is var at and >= 0 ? at : KnownOrder.Length)
            .ThenBy(name => name, StringComparer.Ordinal)];
    }

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Notifications");

        group.MapGet("notifications/delivery", GetMine)
            .RequireAccess(AccessAction.UseApp)
            .WithName("GetMyDelivery")
            .Produces<DeliverySettingsModel>();

        group.MapPut("notifications/delivery", PutMineAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("SaveMyDelivery")
            .TakesJson<DeliverySettingsRequest>()
            .Produces<DeliverySettingsModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("notifications/email", PutEmailAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("SaveMyEmail")
            .TakesJson<MyEmailRequest>()
            .Produces<MyEmailModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("users/{userId}/delivery", GetOf)
            .WithTags("Users")
            .RequireAccess(AccessAction.ManageUsers)
            .WithName("GetUserDelivery")
            .Produces<UserDeliveryModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>The settings as the API gives them, with which of the channels cannot reach the user.</summary>
    public static DeliverySettingsModel Describe(
        DeliverySettings settings, UserRecord user, IEnumerable<INotificationChannel> registered, TimeZoneInfo boxZone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(registered);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(boxZone);
        INotificationChannel[] known = [.. registered];
        IReadOnlyList<string> channels = ChannelsOf(known);
        string[] On(NoticeLevel level) => [.. channels.Where(channel => settings.Delivers(level, channel))];
        return new DeliverySettingsModel(
            new DeliveryChannelsModel(On(NoticeLevel.Normal), On(NoticeLevel.Important), On(NoticeLevel.Critical)),
            settings.QuietHours?.Days,
            settings.TimeZone,
            SettingTimeZones.NameOf(boxZone),
            settings.Paused(now) ? settings.PausedUntil : null,
            channels,
            [.. from name in channels
                let reason = known.First(channel => channel.Name == name).UnavailableReason(user)
                where reason is not null
                select new UnreachableChannelModel(name, reason)]);
    }

    private static IResult GetMine(HttpContext context, DeliverySettingsStore store, SettingsStore settings, IEnumerable<INotificationChannel> channels, TimeProvider time) =>
        Results.Ok(Describe(store.Of(context.SignedInUser()!.Id), context.SignedInUser()!, channels, settings.ResolveGlobal().Settings.TimeZone, time.GetUtcNow()));

    private static IResult GetOf(string userId, AccountStore accounts, DeliverySettingsStore store, PushSubscriptionStore devices, SettingsStore settings,
        IEnumerable<INotificationChannel> channels, TimeProvider time)
    {
        if (accounts.FindUser(userId) is not { } user)
        {
            return Problems.Missing("The user");
        }

        return Results.Ok(new UserDeliveryModel(
            Describe(store.Of(user.Id), user, channels, settings.ResolveGlobal().Settings.TimeZone, time.GetUtcNow()),
            [.. devices.ForUser(user.Id).Select(PushDeviceModel.Of)],
            user.Email));
    }

    private static async Task<IResult> PutMineAsync(
        HttpContext context, DeliverySettingsStore store, SettingsStore settings, IEnumerable<INotificationChannel> registered, TimeProvider time, ILoggerFactory loggers)
    {
        IReadOnlyList<string> channels = ChannelsOf(registered);
        JsonBody.Read<DeliverySettingsRequest> body = await JsonBody.ReadAsync<DeliverySettingsRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        DeliverySettingsRequest request = body.Value!;
        DateTimeOffset now = time.GetUtcNow();
        var errors = new List<FieldError>();
        UserRecord user = context.SignedInUser()!;
        DeliverySettings before = store.Of(user.Id);
        var off = before.Off.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach ((NoticeLevel level, IReadOnlyList<string?>? on) in new[]
        {
            (NoticeLevel.Normal, request.Channels?.Normal),
            (NoticeLevel.Important, request.Channels?.Important),
            (NoticeLevel.Critical, request.Channels?.Critical),
        })
        {
            if (on is null)
            {
                continue;
            }

            string field = $"channels.{NoticeLevels.Name(level)}";
            if (on.Any(channel => channel is null || !channels.Contains(channel, StringComparer.Ordinal)))
            {
                errors.Add(new FieldError(field, $"Each channel must be one of {string.Join(", ", channels)}."));
                continue;
            }

            // Critical always reaches the user: it keeps at least one channel.
            if (level == NoticeLevel.Critical && on.Count == 0)
            {
                errors.Add(new FieldError(field, "Critical notices keep at least one channel."));
                continue;
            }

            off[level] = new HashSet<string>(channels.Where(channel => !on.Contains(channel, StringComparer.Ordinal)), StringComparer.Ordinal);
        }

        WeekSchedule? quiet = before.QuietHours;
        if (request.QuietHoursSent)
        {
            quiet = null;
            if (request.QuietHours is not null && !WeekSchedule.TryParse(request.QuietHours, out quiet))
            {
                errors.Add(new FieldError("quietHours", "Must be seven days of 24 hours, each 0 or 1, Monday first."));
            }
        }

        string? zone = before.TimeZone;
        if (request.TimeZoneSent)
        {
            zone = string.IsNullOrWhiteSpace(request.TimeZone) ? null : request.TimeZone.Trim();
            if (zone is not null && SettingTimeZones.Find(zone) is null)
            {
                errors.Add(new FieldError("timeZone", "Must be a time zone's IANA name, such as Europe/Berlin, or null for the server's."));
            }
        }

        DateTimeOffset? paused = before.Paused(now) ? before.PausedUntil : null;
        if (request.PausedUntilSent)
        {
            paused = request.PausedUntil is { } until && until > now ? until : null;
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        DeliverySettings saved = store.Save(user.Id, new DeliverySettings(off, quiet, zone, paused));

        // Which parts changed, never what they changed to.
        List<string> fields = [];
        if (DeliverySettings.Levels.Any(level => channels.Any(channel => before.Delivers(level, channel) != saved.Delivers(level, channel))))
        {
            fields.Add("channels");
        }

        if (!(before.QuietHours?.Days ?? []).SequenceEqual(saved.QuietHours?.Days ?? [], StringComparer.Ordinal) || before.TimeZone != saved.TimeZone)
        {
            fields.Add("quiet hours");
        }

        if (before.Paused(now) != saved.Paused(now) || (saved.Paused(now) && before.PausedUntil != saved.PausedUntil))
        {
            fields.Add("pause");
        }

        if (fields.Count > 0)
        {
            string what = string.Join(", ", fields);
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.DeliverySettingsChanged(logger, user.Id, what);
            context.Record(context.Audit(AuditActions.DeliveryChanged, $"{user.Name} changed how notices reach them: {what}.", target: user.Name));
        }

        return Results.Ok(Describe(saved, user, registered, settings.ResolveGlobal().Settings.TimeZone, now));
    }

    private static async Task<IResult> PutEmailAsync(HttpContext context, AccountStore accounts)
    {
        JsonBody.Read<MyEmailRequest> body = await JsonBody.ReadAsync<MyEmailRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        // The rules an admin's change in Users follows: the same check, and an address no other user has. There is no verification step.
        string? email = string.IsNullOrWhiteSpace(body.Value!.Email) ? null : body.Value.Email.Trim();
        if (email is not null && AccountRules.CheckEmail(email) is { } problem)
        {
            return Problems.Invalid(new FieldError("email", problem.Message));
        }

        UserRecord user = context.SignedInUser()!;
        UserRecord updated;
        try
        {
            updated = accounts.UpdateUser(user.Id, email is null ? new UserChange(ClearEmail: true) : new UserChange(Email: email));
        }
        catch (AccountConflictException)
        {
            return Problems.Invalid(new FieldError("email", "This e-mail address is used by another user."));
        }
        catch (KeyNotFoundException)
        {
            return Problems.Missing("The user");
        }

        if (!string.Equals(updated.Email, user.Email, StringComparison.Ordinal))
        {
            // As Users audits it (UsersApi): which field changed, never what to.
            context.Record(context.Audit(AuditActions.UserChanged, $"{user.Name} changed {updated.Name}: email.", target: updated.Name));
        }

        return Results.Ok(new MyEmailModel(updated.Email));
    }
}
