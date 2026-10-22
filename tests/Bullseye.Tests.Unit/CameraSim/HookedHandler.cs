namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>
/// Stands in front of another handler and may answer a request itself: <paramref name="before"/> is given the request's body and
/// returns the reply to send instead, or null to pass the request on.
/// </summary>
internal sealed class HookedHandler(HttpMessageHandler inner, Func<string, CancellationToken, Task<HttpResponseMessage?>> before) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        return await before(body, cancellationToken) ?? await base.SendAsync(request, cancellationToken);
    }
}
