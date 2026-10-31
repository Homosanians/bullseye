using Microsoft.AspNetCore.Http;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// The Dahua-shaped HTTP audio API of the simulator's <c>dahua-talk</c> camera (Phase 1e, talk; spike V10): on the camera's own port,
/// <c>GET /cgi-bin/devAudioOutput.cgi?action=getCollect</c> answers <c>result=</c> and the number of audio outputs, and
/// <c>POST /cgi-bin/audio.cgi?action=postAudio…</c> takes G.711 A-law in its body and plays it on <see cref="Speaker"/>. Both ask for the
/// simulator's login as HTTP digest (<c>qop=auth</c>). Test-only.
/// </summary>
public sealed class HttpTalkResponder(SimulatedCamera camera)
{
    /// <summary>The path of the output read.</summary>
    public const string OutputPath = "/cgi-bin/devAudioOutput.cgi";

    /// <summary>The path the voice is posted to.</summary>
    public const string TalkPath = "/cgi-bin/audio.cgi";

    /// <summary>The most one post may carry: a minute of G.711.</summary>
    public const int MaxBodyBytes = 60 * SimulatedSpeaker.SampleRate;

    /// <summary>What the posts sent the speaker.</summary>
    public SimulatedSpeaker Speaker { get; } = new();

    /// <summary>The camera it is the API of.</summary>
    public SimulatedCamera Camera => camera;

    /// <summary>Answers one request to the API: 404 for a path or action it does not have, 401 without the login.</summary>
    public async Task HandleAsync(HttpContext context, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        HttpRequest request = context.Request;
        string action = request.Query["action"].ToString();
        bool read = request.Path == OutputPath && HttpMethods.IsGet(request.Method) && action == "getCollect";
        bool talk = request.Path == TalkPath && HttpMethods.IsPost(request.Method) && action == "postAudio";
        if (!read && !talk)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!SimulatedDigest.Check(request.Headers.Authorization.ToString(), request.Method, camera.UserName, camera.Password))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = SimulatedDigest.Challenge(qop: true);
            return;
        }

        if (read)
        {
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync($"result={SimulatedDigest.Number(camera.AudioOutputs)}\r\n", cancellation);
            return;
        }

        byte[] buffer = new byte[4096];
        long total = 0;
        int count;
        while ((count = await request.Body.ReadAsync(buffer, cancellation)) > 0)
        {
            total += count;
            if (total > MaxBodyBytes)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            Speaker.PlayALaw(buffer.AsSpan(0, count));
        }

        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync("OK\r\n", cancellation);
    }
}
