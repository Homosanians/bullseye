using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;

namespace Bullseye.Tools.AudioSpike;

/// <summary>
/// The check page and what it needs: the segments, a place to POST its results, and a stand-in pair of sockets (video,
/// audio) that play a clip as if it were live (V3, V5). Same-origin only; the page fetches nothing from anywhere else.
/// </summary>
public static partial class CheckPage
{
    /// <summary>The codecs of V1, as the page names them. The page's own list (check.js) must hold each.</summary>
    public static readonly IReadOnlyList<string> V1Codecs = ["mp4a.40.2", "opus", "flac", "alaw", "ulaw", "mp4a.40.5"];

    public static async Task RunAsync(int port, bool lan, string media, string inputs, string results, TimeProvider time)
    {
        Directory.CreateDirectory(results);
        var clips = new Dictionary<string, LiveClip>(StringComparer.Ordinal);
        foreach ((string name, string video, string audio) in new[] { ("sync", "video.h264", "aac8.aac"), ("cam2", "cam2.h264", "cam2.aac") })
        {
            string v = Path.Combine(inputs, video), a = Path.Combine(inputs, audio);
            if (File.Exists(v) && File.Exists(a))
            {
                clips[name] = new LiveClip(Segments.H264(name, File.ReadAllBytes(v), 640, 360), Segments.Aac(name, File.ReadAllBytes(a)));
            }
        }

        long epoch = time.GetTimestamp();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
        using X509Certificate2 certificate = SelfSigned();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            IPAddress address = lan ? IPAddress.Any : IPAddress.Loopback;
            kestrel.Listen(address, port);
            kestrel.Listen(address, port + 1, listen => listen.UseHttps(certificate));
        });
        WebApplication app = builder.Build();
        app.UseWebSockets();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.GetFullPath(media)),
            RequestPath = "/media",
            ServeUnknownFileTypes = true,
        });
        app.MapGet("/", () => Results.Redirect("/check.html"));
        app.MapGet("/clips", () => Results.Json(clips.ToDictionary(c => c.Key, c => new { video = c.Value.VideoMime, audio = c.Value.AudioMime, loopSeconds = c.Value.LoopSeconds })));
        app.MapPost("/results", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            char[] buffer = new char[2_000_000];
            int read = await reader.ReadBlockAsync(buffer);
            string label = SafeLabel().Replace(request.Query["label"].ToString(), "_");
            string file = Path.Combine(results, $"{(label.Length == 0 ? "browser" : label)}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json");
            await File.WriteAllTextAsync(file, new string(buffer, 0, read));
            return Results.NoContent();
        });
        app.Map("/live/{track}", async (HttpContext context, string track) =>
        {
            if (!context.WebSockets.IsWebSocketRequest || !clips.TryGetValue(context.Request.Query["clip"].ToString(), out LiveClip? clip))
            {
                context.Response.StatusCode = 400;
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            double now = time.GetElapsedTime(epoch).TotalSeconds;
            try
            {
                Task send = track == "audio"
                    ? clip.SendAudioAsync(socket, now, epoch, time, context.RequestAborted)
                    : clip.SendVideoAsync(socket, now, epoch, time, context.RequestAborted);
                await send;
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
            }
        });
        Console.WriteLine($"audiospike: the check page on http://{(lan ? "<this machine>" : "localhost")}:{port}/check.html and https on {port + 1}; results go to {Path.GetFullPath(results)}");
        await app.RunAsync();
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=audiospike", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName("audiospike");
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    [GeneratedRegex("[^A-Za-z0-9_-]")]
    private static partial Regex SafeLabel();
}

/// <summary>
/// A clip played as if live: one clock since the tool started, the clip looped on it. The video socket starts at the last
/// keyframe and sends one frame per fragment; the audio socket starts at the present and sends two AAC frames per fragment.
/// </summary>
public sealed class LiveClip
{
    private readonly VideoTrack _video;
    private readonly AudioTrack _audio;
    private readonly int _loopFrames;

    public LiveClip(VideoTrack video, AudioTrack audio)
    {
        _video = video;
        _audio = audio;
        double audioSeconds = audio.Frames.Sum(f => (double)f.Duration) / audio.Info.Timescale;
        _loopFrames = Math.Min(video.Frames.Count, (int)(audioSeconds * Segments.Fps)) / Segments.Fps * Segments.Fps;
    }

    public double LoopSeconds => (double)_loopFrames / Segments.Fps;

    public string VideoMime => Segments.Mime(_video, null);

    public string AudioMime => Segments.Mime(null, _audio);

    public async Task SendVideoAsync(WebSocket socket, double now, long epoch, TimeProvider time, CancellationToken cancellation)
    {
        await SendAsync(socket, Fmp4.Init([_video.Info]), cancellation);
        long current = (long)Math.Floor(now * Segments.Fps);
        long frame = current - (current % Segments.Fps);
        uint sequence = 1;
        while (!cancellation.IsCancellationRequested)
        {
            await Until(frame / (double)Segments.Fps, epoch, time, cancellation);
            Sample sample = _video.Frames[(int)(frame % _loopFrames)];
            await SendAsync(socket, Fmp4.Fragment(sequence++, Segments.VideoTrackId, (ulong)frame * (90000 / Segments.Fps), [sample]), cancellation);
            frame++;
        }
    }

    public async Task SendAudioAsync(WebSocket socket, double now, long epoch, TimeProvider time, CancellationToken cancellation)
    {
        await SendAsync(socket, Fmp4.Init([_audio.Info]), cancellation);
        int rate = (int)_audio.Info.Timescale;
        int perLoop = (int)(LoopSeconds * rate / 1024);
        long index = (long)Math.Floor(now * rate / 1024);
        uint sequence = 1;
        while (!cancellation.IsCancellationRequested)
        {
            long loop = index / perLoop;
            int within = (int)(index % perLoop);
            int count = Math.Min(2, perLoop - within);
            ulong start = (ulong)Math.Round(loop * LoopSeconds * rate) + (ulong)within * 1024;
            await Until((start + (ulong)count * 1024) / (double)rate, epoch, time, cancellation);
            List<Sample> samples = _audio.Frames.Skip(within).Take(count).ToList();
            await SendAsync(socket, Fmp4.Fragment(sequence++, Segments.AudioTrackId, start, samples), cancellation);
            index += count;
        }
    }

    private static async Task Until(double seconds, long epoch, TimeProvider time, CancellationToken cancellation)
    {
        TimeSpan due = TimeSpan.FromSeconds(seconds) - time.GetElapsedTime(epoch);
        if (due > TimeSpan.Zero)
        {
            await Task.Delay(due, time, cancellation);
        }
    }

    private static Task SendAsync(WebSocket socket, byte[] bytes, CancellationToken cancellation) =>
        socket.SendAsync(bytes, WebSocketMessageType.Binary, endOfMessage: true, cancellation);
}
