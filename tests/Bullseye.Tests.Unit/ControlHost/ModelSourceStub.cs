using System.Collections.Concurrent;
using System.Net;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The model library's download source in a test (1d Task 18b): nothing reaches the network. It counts every request and answers the
/// bytes a test gave for an address, or 404.
/// </summary>
internal sealed class ModelSourceStub : HttpMessageHandler
{
    private readonly ConcurrentQueue<Uri> _asked = new();

    /// <summary>The bytes each address answers.</summary>
    public ConcurrentDictionary<Uri, byte[]> Files { get; } = new();

    /// <summary>Every address asked for, in order.</summary>
    public IReadOnlyList<Uri> Asked => [.. _asked];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _asked.Enqueue(request.RequestUri!);
        HttpResponseMessage response = Files.TryGetValue(request.RequestUri!, out byte[]? bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}
