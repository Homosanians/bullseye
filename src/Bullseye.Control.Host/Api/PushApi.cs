using System.Buffers.Text;
using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Security.WebPush;

namespace Bullseye.Control.Host.Api;

/// <summary>The keys of a browser's push subscription, base64url as the browser gives them.</summary>
public sealed record PushKeysRequest(string? P256dh, string? Auth);

/// <summary>The body of <c>POST notifications/push/subscriptions</c>: what <c>PushSubscription.toJSON()</c> gives, and a label.</summary>
public sealed record PushSubscriptionRequest(string? Endpoint, PushKeysRequest? Keys, string? Label);

/// <summary>The body of <c>PATCH notifications/push/subscriptions/{id}</c>: the device's new name, kept when the browser subscribes again.</summary>
public sealed record PushDeviceRenameRequest(string? Label);

/// <summary>One device as the API shows it. Never the address or the keys: they let anyone send to the device.</summary>
public sealed record PushDeviceModel(string Id, string Label, DateTimeOffset CreatedAt, DateTimeOffset? LastDeliveredAt, bool Failing)
{
    public static PushDeviceModel Of(PushSubscriptionRecord device) => new(device.Id, device.Label, device.CreatedUtc, device.LastDeliveredUtc, device.IsFailing);
}

/// <summary>
/// The answer of <c>POST notifications/push/subscriptions/{id}/test</c>: whether the push service took the test, why not when it did not,
/// and the device as it is after it (null when the service said it is gone and it was removed).
/// </summary>
public sealed record PushDeviceTestModel(bool Sent, string? Problem, PushDeviceModel? Device);

/// <summary>The answer of <c>GET notifications/push/key</c>.</summary>
/// <param name="ContactSet">Whether the box has a contact for the push services; Apple refuses push without one.</param>
public sealed record PushKeyModel(string PublicKey, bool ContactSet);

/// <summary>
/// The devices a user is pushed to (Task 17). Every route is for the signed-in user's own devices; none takes a user id, and
/// another user's device answers 404 as one that does not exist.
/// </summary>
public static class PushApi
{
    public const int MaxBodyBytes = 8 * 1024;
    public const int MaxEndpointLength = 2048;
    public const int MaxLabelLength = 100;

    /// <summary>The most devices one user may have set up for push.</summary>
    public const int MaxDevicesPerUser = 10;

    private const int PublicKeyBytes = 65;
    private const int AuthBytes = 16;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Notifications");

        group.MapGet("notifications/push/key", GetKey)
            .RequireAccess(AccessAction.UseApp)
            .WithName("GetPushKey")
            .Produces<PushKeyModel>();

        group.MapGet("notifications/push/subscriptions", List)
            .RequireAccess(AccessAction.UseApp)
            .WithName("ListPushSubscriptions")
            .Produces<ListModel<PushDeviceModel>>();

        group.MapPost("notifications/push/subscriptions", AddAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("AddPushSubscription")
            .TakesJson<PushSubscriptionRequest>()
            .Produces<PushDeviceModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPatch("notifications/push/subscriptions/{subscriptionId}", RenameAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("RenamePushSubscription")
            .TakesJson<PushDeviceRenameRequest>()
            .Produces<PushDeviceModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("notifications/push/subscriptions/{subscriptionId}/test", TestAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("TestPushSubscription")
            .WithDescription("Sends one push, marked as a test, to one of the signed-in user's own devices only. Audited; one test per user every 10 s.")
            .Produces<PushDeviceTestModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapDelete("notifications/push/subscriptions/{subscriptionId}", Remove)
            .RequireAccess(AccessAction.UseApp)
            .WithName("RemovePushSubscription")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static IResult GetKey(VapidSigner signer, PushContact contact) => Results.Ok(new PushKeyModel(signer.PublicKey, contact.Current is not null));

    private static IResult List(HttpContext context, PushSubscriptionStore store) =>
        Results.Ok(new ListModel<PushDeviceModel>([.. store.ForUser(context.SignedInUser()!.Id).Select(PushDeviceModel.Of)]));

    private static async Task<IResult> AddAsync(HttpContext context, PushSubscriptionStore store, PushHosts hosts, ILoggerFactory loggers)
    {
        JsonBody.Read<PushSubscriptionRequest> body = await JsonBody.ReadAsync<PushSubscriptionRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PushSubscriptionRequest request = body.Value!;
        UserRecord user = context.SignedInUser()!;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);

        // The address first: a refused one says so with its own problem type and is not looked at any further.
        if (request.Endpoint is not { Length: > 0 and <= MaxEndpointLength } text
            || !Uri.TryCreate(text, UriKind.Absolute, out Uri? endpoint)
            || !PushEndpoints.IsAllowed(endpoint, hosts.Extra))
        {
            ControlLog.PushEndpointRefused(logger, user.Id);
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.PushEndpointRefused, "This push service is not one Bullseye sends to.");
        }

        // A device that is already the user's (the same address) is a refresh, not one more.
        IReadOnlyList<PushSubscriptionRecord> own = store.ForUser(user.Id);
        if (own.Count >= MaxDevicesPerUser && !own.Any(device => device.Endpoint == endpoint.AbsoluteUri))
        {
            return Problems.Invalid(new FieldError("endpoint", $"You have {MaxDevicesPerUser} devices with notifications. Remove one first."));
        }

        var errors = new List<FieldError>();
        byte[]? p256dh = Decode(request.Keys?.P256dh, PublicKeyBytes);
        if (p256dh is null || p256dh[0] != 4 || !IsPointOnCurve(p256dh))
        {
            errors.Add(new FieldError("keys.p256dh", "The device's public key is not one Bullseye can send to."));
        }

        byte[]? auth = Decode(request.Keys?.Auth, AuthBytes);
        if (auth is null)
        {
            errors.Add(new FieldError("keys.auth", "The device's authentication secret is not one Bullseye can send to."));
        }

        string label = request.Label?.Trim() ?? string.Empty;
        if (label.Length is < 1 or > MaxLabelLength)
        {
            errors.Add(new FieldError("label", $"Name the device in 1 to {MaxLabelLength} characters."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        PushSubscriptionRecord device = store.Add(user.Id, endpoint.AbsoluteUri, p256dh!, auth!, label);
        string service = PushEndpoints.ForLog(device.Endpoint);
        ControlLog.PushDeviceAdded(logger, user.Id, device.Id, service);
        return Results.Created($"/api/v1/notifications/push/subscriptions/{device.Id}", PushDeviceModel.Of(device));
    }

    private static async Task<IResult> RenameAsync(HttpContext context, string subscriptionId, PushSubscriptionStore store, ILoggerFactory loggers)
    {
        JsonBody.Read<PushDeviceRenameRequest> body = await JsonBody.ReadAsync<PushDeviceRenameRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        string label = body.Value!.Label?.Trim() ?? string.Empty;
        if (label.Length is < 1 or > MaxLabelLength)
        {
            return Problems.Invalid(new FieldError("label", $"Name the device in 1 to {MaxLabelLength} characters."));
        }

        UserRecord user = context.SignedInUser()!;
        PushSubscriptionRecord? before = store.Find(subscriptionId);
        if (before?.UserId != user.Id || store.Rename(user.Id, subscriptionId, label) is not { } device)
        {
            return Problems.Missing("The device");
        }

        if (!string.Equals(before.Label, device.Label, StringComparison.Ordinal))
        {
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.PushDeviceRenamed(logger, user.Id, device.Id);
            context.Record(context.Audit(AuditActions.DeliveryChanged, $"{user.Name} renamed a push device.", target: user.Name));
        }

        return Results.Ok(PushDeviceModel.Of(device));
    }

    private static IResult Remove(HttpContext context, string subscriptionId, PushSubscriptionStore store, ILoggerFactory loggers)
    {
        UserRecord user = context.SignedInUser()!;
        if (!store.Remove(user.Id, subscriptionId))
        {
            return Problems.Missing("The device");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.PushDeviceRemoved(logger, user.Id, subscriptionId);
        return Results.NoContent();
    }

    private static async Task<IResult> TestAsync(
        HttpContext context, string subscriptionId, PushSubscriptionStore store, SubscriptionTestGate gate, PushContact contact, TimeProvider time,
        ILoggerFactory loggers)
    {
        UserRecord user = context.SignedInUser()!;
        // Only the caller's own device: anyone else's, an admin's call included, is as missing as one that is not there.
        PushChannel? channel = context.RequestServices.GetServices<INotificationChannel>().OfType<PushChannel>().FirstOrDefault();
        if (store.Find(subscriptionId) is not { } device || device.UserId != user.Id || channel is null)
        {
            return Problems.Missing("The device");
        }

        // The same gate as a subscription's test: one test per user every few seconds, so a test is never a way to flood a device.
        if (gate.Wait(user.Id, time.GetUtcNow(), SubscriptionNoticesApi.TestEvery) is { } wait)
        {
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyTests, "A test was sent a moment ago", "Ask again in a few seconds.");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        PushOutcome outcome;
        try
        {
            using var limit = new CancellationTokenSource(NotificationDispatcher.SendLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, limit.Token);
            // Marked as a test (trigger, event id and phase "test"): it belongs to no event and is never in the notice log.
            outcome = (await channel.DeliverToDeviceAsync(device, NoticeTexts.Test(time.GetUtcNow()), linked.Token).ConfigureAwait(false)).Outcome;
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            outcome = PushOutcome.Retry;
        }

        bool sent = outcome == PushOutcome.Delivered;
        ControlLog.NotificationTested(logger, user.Id, PushChannel.ChannelName, sent ? "sent" : "failed");
        context.Record(context.Audit(AuditActions.NoticeTested, $"{user.Name} sent a test push to their device {device.Label}.", outcome: sent ? "done" : "failed", target: device.Id));
        PushSubscriptionRecord? after = store.Find(device.Id);
        string? problem = outcome switch
        {
            PushOutcome.Delivered => null,
            PushOutcome.Gone => "The device is no longer set up for push, so it was removed.",
            PushOutcome.Retry => "The push service did not take the test. Try again in a moment.",
            _ => "The push service refused the test.",
        };
        if (outcome == PushOutcome.Failed && contact.Current is null && PushContact.IsApple(device.Endpoint))
        {
            problem += " " + PushContact.MissingHint;
        }

        return Results.Ok(new PushDeviceTestModel(sent, problem, after is null ? null : PushDeviceModel.Of(after)));
    }

    /// <summary>True when the point is on P-256: the encryption refuses one that is not, so a device with such a key could never be sent to.</summary>
    private static bool IsPointOnCurve(byte[] point)
    {
        try
        {
            _ = WebPushCrypto.Encrypt([], point, new byte[AuthBytes]);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The bytes of a base64url value (no padding) of exactly <paramref name="length"/> bytes, else null.</summary>
    private static byte[]? Decode(string? value, int length)
    {
        if (value is not { Length: > 0 and <= 128 })
        {
            return null;
        }

        byte[] bytes = new byte[length + 1];
        try
        {
            return Base64Url.TryDecodeFromChars(value, bytes, out int written) && written == length ? bytes[..length] : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>The host names added to the push allow-list (<see cref="PushEndpoints.ExtraHostsVariable"/>); empty outside tests.</summary>
public sealed record PushHosts(IReadOnlyList<string> Extra);
