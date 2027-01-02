using System.Buffers;
using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;
using Microsoft.Extensions.Options;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Reads a small JSON body under a limit of the route's own, whatever the server's limits are,
/// and turns everything that is not the model into a problem, never into a 500.
/// <list type="bullet">
/// <item>Not JSON by its content type: 415.</item>
/// <item>More than the limit, announced or sent: 413, read no further than the limit.</item>
/// <item>Not well-formed JSON, the wrong shape, <c>null</c>, or a string with a lone surrogate
/// escape (<c>"\ud800"</c>, which the serializer refuses with an exception of its own): 400
/// <see cref="Problems.Validation"/>.</item>
/// </list>
/// No problem repeats any part of the body, and the body is never logged.
/// </summary>
public static class JsonBody
{
    /// <summary>
    /// Says in the OpenAPI document that the route takes a JSON body of <typeparamref name="T"/>.
    /// Not <c>Accepts</c>: that metadata also makes routing pick the endpoint by content type,
    /// so a body of another type would fall through to the API's 404 instead of getting its 415.
    /// </summary>
    public static RouteHandlerBuilder TakesJson<T>(this RouteHandlerBuilder route)
        where T : class =>
        route.WithMetadata(new BodyMetadata(typeof(T)));

    /// <summary>
    /// Says in the OpenAPI document that the route may take a JSON body of <typeparamref name="T"/>, and may be sent with none (<see cref="HasBody"/>).
    /// </summary>
    public static RouteHandlerBuilder TakesOptionalJson<T>(this RouteHandlerBuilder route)
        where T : class =>
        route.WithMetadata(new BodyMetadata(typeof(T), Required: false));

    /// <summary>True when the request carries a body to read: a JSON content type, or any length. A request with neither is a route's optional body left out.</summary>
    public static bool HasBody(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.HasJsonContentType() || request.ContentLength is > 0 || request.Headers.TransferEncoding.Count > 0;
    }

    /// <summary>The type of the JSON body a route reads with <see cref="ReadAsync{T}"/>, and whether the route needs one.</summary>
    public sealed record BodyMetadata(Type Type, bool Required = true);

    /// <summary>The model, or the problem to answer with instead.</summary>
    public readonly record struct Read<T>(T? Value, IResult? Problem)
        where T : class;

    /// <param name="context">The request.</param>
    /// <param name="maxBytes">The route's limit.</param>
    /// <param name="options">The route's own JSON options, made from the app's (<see cref="AppOptions"/>); the app's when null.</param>
    public static async Task<Read<T>> ReadAsync<T>(HttpContext context, int maxBytes, JsonSerializerOptions? options = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(maxBytes + 1);
        try
        {
            (int length, IResult? problem) = await FillAsync(context, buffer, maxBytes).ConfigureAwait(false);
            if (problem is not null)
            {
                return new Read<T>(null, problem);
            }

            options ??= AppOptions(context);
            T? value;
            try
            {
                value = JsonSerializer.Deserialize<T>(buffer.AsSpan(0, length), options);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                // The message of a JsonException can quote the body: it goes nowhere.
                value = null;
            }

            return value is null
                ? new Read<T>(null, Refuse(context, "body_unreadable", StatusCodes.Status400BadRequest, "The request body is not what this route takes"))
                : new Read<T>(value, null);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>The body as it came, for a route that reads the JSON itself and says more of what is wrong with it; held to its type and limit as in <see cref="ReadAsync{T}"/>.</summary>
    public static async Task<Read<byte[]>> ReadBytesAsync(HttpContext context, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(maxBytes + 1);
        try
        {
            (int length, IResult? problem) = await FillAsync(context, buffer, maxBytes).ConfigureAwait(false);
            return problem is null ? new Read<byte[]>(buffer[..length], null) : new Read<byte[]>(null, problem);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>Reads the body into <paramref name="buffer"/>, which has room for one byte more than the limit: how long it is, or the problem.</summary>
    private static async Task<(int Length, IResult? Problem)> FillAsync(HttpContext context, byte[] buffer, int maxBytes)
    {
        HttpRequest request = context.Request;
        if (!request.HasJsonContentType())
        {
            return (0, Refuse(context, "body_not_json", StatusCodes.Status415UnsupportedMediaType, "The request body must be JSON"));
        }

        int length = 0;
        while (!(request.ContentLength > maxBytes) && length <= maxBytes)
        {
            int read = await request.Body.ReadAsync(buffer.AsMemory(length, maxBytes + 1 - length), context.RequestAborted).ConfigureAwait(false);
            if (read == 0)
            {
                return (length, null);
            }

            length += read;
        }

        return (0, Refuse(context, "body_too_large", StatusCodes.Status413PayloadTooLarge, "The request body is too large"));
    }

    /// <summary>The app's JSON options, which a route's own options start from.</summary>
    public static JsonSerializerOptions AppOptions(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
    }

    private static IResult Refuse(HttpContext context, string reason, int status, string title)
    {
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        PathString path = context.Request.Path;
        IPAddress? source = ClientAddress.Of(context);
        if (!context.LogRefusedBody(logger, path, reason))
        {
            ControlLog.BodyRefused(logger, path, source, reason);
        }

        context.RequestServices.GetRequiredService<ApiMeasurements>().Refused(reason);
        return Problems.Of(status, Problems.Validation, title);
    }
}
