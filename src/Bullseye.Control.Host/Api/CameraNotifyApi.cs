using System.Buffers;
using System.Net;
using System.Text;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Onvif;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// <c>POST camera-events/{subscriptionId}</c> (Task 36): where a camera with no PullPoint posts its Basic Notifications. It is open (a camera
/// has no session) and it is the only route plain HTTP lets through (<see cref="IsNotification"/>): cameras cannot be expected to trust the
/// box's certificate. What keeps it shut to anyone else:
/// <list type="bullet">
/// <item>the id is 32 random bytes made for one subscription, held in memory only, and ended with it (<see cref="BasicNotificationSubscriptions"/>);</item>
/// <item>the sender must be the address of the camera the id was made for;</item>
/// <item>the body is SOAP or XML (else 415) of at most 64 KB (else 413), refused before it is read in full;</item>
/// <item>an unknown id, an ended one and a wrong sender get one answer, a 404 with nothing in it, and the size and type are judged before
/// the id, so no answer tells a live id from a dead one;</item>
/// <item>the answer to a notification taken is an empty SOAP envelope, with nothing about the box.</item>
/// </list>
/// The id is not written to a log line: the lines that name a request's path name this one by <see cref="LoggedPath"/>.
/// </summary>
public static class CameraNotifyApi
{
    private const string Route = "camera-events/{subscriptionId}";

    private static readonly byte[] Taken = Encoding.UTF8.GetBytes(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body/></s:Envelope>");

    private static readonly string[] MediaTypes = ["application/soap+xml", "application/xml", "text/xml"];

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost(Route, ReceiveAsync)
            .WithName("PostCameraNotification").WithTags("Events")
            .AllowWithoutSession()
            .Produces(StatusCodes.Status200OK, contentType: "application/soap+xml")
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status415UnsupportedMediaType);
    }

    /// <summary>
    /// True for a request that is a camera's notification by its shape: <c>POST /api/v1/camera-events/{one segment}</c>. Plain HTTP lets
    /// this one through to the routes and redirects every other request (<see cref="ListenSetup"/>).
    /// </summary>
    public static bool IsNotification(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return HttpMethods.IsPost(request.Method)
            && request.Path.StartsWithSegments(BasicNotificationSubscriptions.RoutePath, StringComparison.Ordinal, out PathString rest)
            && rest.Value is { Length: > 1 } segment
            && segment.IndexOf('/', 1) < 0;
    }

    /// <summary>The path as a log line may name it: a notification's id is left out.</summary>
    public static string LoggedPath(PathString path) =>
        path.StartsWithSegments(BasicNotificationSubscriptions.RoutePath, StringComparison.OrdinalIgnoreCase, out PathString rest) && rest.HasValue
            ? BasicNotificationSubscriptions.RoutePath + "/{subscriptionId}"
            : path.Value ?? string.Empty;

    private static async Task ReceiveAsync(HttpContext context, string subscriptionId, BasicNotificationSubscriptions subscriptions, ILoggerFactory loggers)
    {
        HttpRequest request = context.Request;
        IPAddress? source = ClientAddress.Of(context);
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);

        // The size and the type first: they say nothing about the id, so no answer tells a live id from a dead one.
        if (!IsXml(request.ContentType))
        {
            Refuse(context, logger, source, StatusCodes.Status415UnsupportedMediaType, "not_xml");
            return;
        }

        if (request.ContentLength > BasicNotificationSubscriptions.MaxBody)
        {
            Refuse(context, logger, source, StatusCodes.Status413PayloadTooLarge, "too_large");
            return;
        }

        if (subscriptions.Find(subscriptionId, source) is not { } subscription)
        {
            Refuse(context, logger, source, StatusCodes.Status404NotFound, "unknown");
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BasicNotificationSubscriptions.MaxBody + 1);
        try
        {
            int length = 0;
            while (length <= BasicNotificationSubscriptions.MaxBody)
            {
                int read = await request.Body.ReadAsync(buffer.AsMemory(length, BasicNotificationSubscriptions.MaxBody + 1 - length), context.RequestAborted).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            if (length > BasicNotificationSubscriptions.MaxBody)
            {
                Refuse(context, logger, source, StatusCodes.Status413PayloadTooLarge, "too_large");
                return;
            }

            // A body that is not a notification is counted as unreadable by the loop, and answered as one taken: the camera has nothing to fix.
            subscription.Deliver(EventMessages.ParsePullMessages(Encoding.UTF8.GetString(buffer, 0, length)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/soap+xml; charset=utf-8";
        context.Response.ContentLength = Taken.Length;
        await context.Response.Body.WriteAsync(Taken, context.RequestAborted).ConfigureAwait(false);
    }

    private static bool IsXml(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed)
        && MediaTypes.Any(type => parsed.MediaType.Equals(type, StringComparison.OrdinalIgnoreCase));

    // Every refusal is its status and nothing else: no body (the status-code pages are off for it), no problem document with a trace id.
    private static void Refuse(HttpContext context, ILogger logger, IPAddress? source, int status, string reason)
    {
        ControlLog.CameraNotificationRefused(logger, source, status, reason);
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }

        context.Response.StatusCode = status;
        context.Response.ContentLength = 0;
    }
}
