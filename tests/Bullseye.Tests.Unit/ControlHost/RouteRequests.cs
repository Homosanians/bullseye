using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Every route of the host, enumerated from its endpoints (never a hand list), and a request to send to each.</summary>
internal static partial class RouteRequests
{
    /// <summary>The start of a segment the requests ask for.</summary>
    public const string SegmentStart = "1791878400250";

    [GeneratedRegex(@"\{\*?(?<name>\w+)(:[^}]*)?\??\}")]
    private static partial Regex Parameter();

    public static string PathOf(RouteEndpoint endpoint) => (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');

    public static string MethodOf(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<HttpMethodMetadata>() is { HttpMethods.Count: > 0 } methods ? methods.HttpMethods[0] : "GET";

    public static string KeyOf(RouteEndpoint endpoint) => $"{MethodOf(endpoint)} {PathOf(endpoint)}";

    /// <summary>The routes under <c>api/</c> that are not the catch-all for unknown ones.</summary>
    public static RouteEndpoint[] ApiRoutes(ControlHostFixture host) =>
    [
        .. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => PathOf(endpoint).StartsWith("api/", StringComparison.OrdinalIgnoreCase))
            .Where(endpoint => endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null),
    ];

    /// <summary>The address of a route with its parameters filled: <c>id</c> is the camera, <c>stream</c> is main, <c>start</c> is a segment's start, any other is x.</summary>
    public static string AddressOf(RouteEndpoint endpoint, string camera) => Parameter().Replace(PathOf(endpoint), match => match.Groups["name"].Value switch
    {
        "id" => camera,
        "stream" => "main",
        "role" => "main",
        "start" => SegmentStart,
        _ => "x",
    });

    /// <summary>The request for a route; a change carries an empty JSON object so that a missing body cannot answer before the access decision.</summary>
    public static HttpRequestMessage RequestFor(RouteEndpoint endpoint, string camera)
    {
        var request = new HttpRequestMessage(new HttpMethod(MethodOf(endpoint)), AddressOf(endpoint, camera));
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Delete)
        {
            request.Content = JsonContent.Create(new { });
        }

        return request;
    }
}
