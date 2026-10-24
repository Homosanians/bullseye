using System.Net;
using System.Text;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>Puts a simulated camera behind an <see cref="HttpClient"/>, with no socket in between.</summary>
internal sealed class SimulatedCameraHandler(OnvifResponder responder) : HttpMessageHandler
{
    private int _requests;

    public int Requests => Volatile.Read(ref _requests);

    /// <summary>When set, every request fails as it does when nothing listens at the address.</summary>
    public bool Unreachable { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        if (Unreachable)
        {
            throw new HttpRequestException("Connection refused");
        }

        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        OnvifReply reply = await responder.HandleAsync(body, request.RequestUri!.Authority, request.RequestUri.AbsolutePath, cancellationToken);
        return new HttpResponseMessage((HttpStatusCode)reply.Status)
        {
            Content = new StringContent(reply.Body, Encoding.UTF8, "application/soap+xml"),
        };
    }
}
