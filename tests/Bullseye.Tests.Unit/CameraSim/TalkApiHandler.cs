using System.Net;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Http;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>
/// Puts a simulated camera's HTTP audio API (<see cref="HttpTalkResponder"/>) behind an <see cref="HttpClient"/>, with no socket in between.
/// It logs in as a client does after the camera's challenge: with the camera's own login as HTTP digest, unless <see cref="Password"/> is
/// changed.
/// </summary>
internal sealed class TalkApiHandler(HttpTalkResponder responder) : HttpMessageHandler
{
    private int _requests;

    public int Requests => Volatile.Read(ref _requests);

    /// <summary>The password it logs in with.</summary>
    public string Password { get; set; } = responder.Camera.Password;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        Uri uri = request.RequestUri!;
        var context = new DefaultHttpContext();
        context.Request.Method = request.Method.Method;
        context.Request.Path = uri.AbsolutePath;
        context.Request.QueryString = new QueryString(uri.Query);
        context.Request.Body = request.Content is null ? Stream.Null : await request.Content.ReadAsStreamAsync(cancellationToken);
        context.Request.ContentLength = request.Content?.Headers.ContentLength;
        context.Request.Headers.Authorization = Digest(request.Method.Method, uri.PathAndQuery, responder.Camera.UserName, Password);
        using var answer = new MemoryStream();
        context.Response.Body = answer;

        await responder.HandleAsync(context, cancellationToken);

        return new HttpResponseMessage((HttpStatusCode)context.Response.StatusCode) { Content = new ByteArrayContent(answer.ToArray()) };
    }

    /// <summary>An HTTP digest answer (RFC 2069 form) for the simulator's realm.</summary>
    public static string Digest(string method, string uri, string user, string password)
    {
        const string Nonce = "test-nonce";
        string first = Md5($"{user}:{SimulatedDigest.Realm}:{password}");
        string second = Md5($"{method}:{uri}");
        return $"Digest username=\"{user}\", realm=\"{SimulatedDigest.Realm}\", nonce=\"{Nonce}\", uri=\"{uri}\", response=\"{Md5($"{first}:{Nonce}:{second}")}\"";
    }

#pragma warning disable CA5351 // HTTP digest is MD5 by its standard; the login is a test fixture.
    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
#pragma warning restore CA5351
}
