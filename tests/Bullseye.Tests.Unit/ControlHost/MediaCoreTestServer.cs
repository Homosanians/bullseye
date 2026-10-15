using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Security;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A stand-in for the media core's gRPC server (Task 23), in process, on a real loopback socket
/// with real TLS: it presents the identity in the file it is given, asks every client for a
/// certificate, and accepts only the same identity, as the media core is to. It remembers what it
/// was sent and the client certificate of every call, and answers what the test sets.
/// </summary>
internal sealed class MediaCoreTestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly X509Certificate2 _identity;

    private MediaCoreTestServer(WebApplication app, X509Certificate2 identity, Uri address, State state)
    {
        _app = app;
        _identity = identity;
        Address = address;
        Calls = state;
    }

    /// <summary><c>https://127.0.0.1:port/</c>.</summary>
    public Uri Address { get; }

    public State Calls { get; }

    /// <param name="identityFile">The identity the server presents and accepts; made when missing.</param>
    /// <param name="logs">Where the server's own lines go, every category at Trace.</param>
    public static async Task<MediaCoreTestServer> StartAsync(string identityFile, ILoggerProvider? logs = null)
    {
        X509Certificate2 identity = SharedIdentity.LoadOrCreate(identityFile, TimeProvider.System);
        var state = new State();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            listen.Protocols = HttpProtocols.Http1AndHttp2;
            listen.UseHttps(new HttpsConnectionAdapterOptions
            {
                ServerCertificate = identity,
                ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                ClientCertificateValidation = (presented, _, _) => SharedIdentity.IsSame(identity, presented),
            });
        }));
        builder.Services.AddGrpc(grpc => grpc.EnableDetailedErrors = false);
        builder.Services.AddSingleton(state);
        WebApplication app = builder.Build();
        app.UseWebSockets();
        app.MapGrpcService<Service>();
        app.MapGet("/recordings/{camera}/{stream}/{start}", async (HttpContext context, string camera, string stream, string start) =>
        {
            state.Seen(context);
            state.Video.Enqueue(VideoRequest.Of(context));
            if (state.Recordings is { } answer)
            {
                await answer(context, camera, stream, start);
                return Results.Empty;
            }

            state.Segments.Enqueue((camera, stream, start, context.Request.Headers.Authorization.ToString(), context.Request.Headers.Range.ToString()));
            return Results.Bytes([1, 2, 3, 4], "video/mp4");
        });
        app.Map("/preview/{id}/{stream}", async (HttpContext context, string id, string stream) =>
        {
            state.Seen(context);
            state.Video.Enqueue(VideoRequest.Of(context));
            if (state.Preview is { } answer)
            {
                await answer(context, id, stream);
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        });
        app.Map("/live/{camera}/{stream}", async (HttpContext context, string camera, string stream) =>
        {
            state.Seen(context);
            state.Video.Enqueue(VideoRequest.Of(context));
            if (state.Live is { } answer)
            {
                await answer(context, camera, stream);
                return Results.Empty;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                return Results.BadRequest();
            }

            string authorization = context.Request.Headers.Authorization.ToString();
            using System.Net.WebSockets.WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            byte[] said = System.Text.Encoding.UTF8.GetBytes($"{camera}/{stream} {authorization}");
            await socket.SendAsync(said, System.Net.WebSockets.WebSocketMessageType.Text, true, context.RequestAborted);
            await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, context.RequestAborted);
            return Results.Empty;
        });
        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            identity.Dispose();
            throw;
        }

        string bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var address = new Uri(bound.Replace("[::]", "127.0.0.1", StringComparison.Ordinal));
        return new MediaCoreTestServer(app, identity, address, state);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _identity.Dispose();
    }

    /// <summary>What the server was asked, and what it answers.</summary>
    internal sealed class State
    {
        public ConcurrentQueue<Wire.DesiredConfiguration> Applied { get; } = new();

        public ConcurrentQueue<(string Camera, string Stream, string Start, string Authorization, string Range)> Segments { get; } = new();

        /// <summary>The SHA-256 hash of the client certificate of every request, in order.</summary>
        public ConcurrentQueue<string> ClientCertificates { get; } = new();

        public Wire.StatusReply Status { get; set; } = new() { AppliedVersion = 3 };

        /// <summary>Set: Apply answers INVALID_ARGUMENT with this detail.</summary>
        public string? RefuseWith { get; set; }

        /// <summary>Set: every call waits for this before it answers.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public int Requests => ClientCertificates.Count;

        /// <summary>Every video request (live, preview, recordings), with its headers, in order.</summary>
        public ConcurrentQueue<VideoRequest> Video { get; } = new();

        /// <summary>Set: answers <c>/live/{camera}/{stream}</c> instead of the built-in answer.</summary>
        public Func<HttpContext, string, string, Task>? Live { get; set; }

        /// <summary>Set: answers <c>/preview/{id}/{stream}</c>; unset, it is 404.</summary>
        public Func<HttpContext, string, string, Task>? Preview { get; set; }

        /// <summary>Set: answers <c>/recordings/{camera}/{stream}/{start}</c> instead of the built-in four bytes.</summary>
        public Func<HttpContext, string, string, string, Task>? Recordings { get; set; }

        public void Seen(HttpContext context) =>
            ClientCertificates.Enqueue(context.Connection.ClientCertificate?.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256) ?? "none");
    }

    /// <summary>One video request as the media core saw it: its path, protocol, and every header but the ticket's value.</summary>
    internal sealed record VideoRequest(string Path, string Protocol, IReadOnlyDictionary<string, string> Headers, string Authorization)
    {
        public static VideoRequest Of(HttpContext context) => new(
            context.Request.Path.Value ?? string.Empty,
            context.Request.Protocol,
            context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            context.Request.Headers.Authorization.ToString());
    }

    private sealed class Service(State state) : Wire.MediaCoreControl.MediaCoreControlBase
    {
        public override async Task<Wire.StatusReply> GetStatus(Wire.StatusRequest request, ServerCallContext context)
        {
            state.Seen(context.GetHttpContext());
            await HeldAsync(context);
            return state.Status;
        }

        public override async Task<Wire.ApplyReply> Apply(Wire.DesiredConfiguration request, ServerCallContext context)
        {
            state.Seen(context.GetHttpContext());
            await HeldAsync(context);
            if (state.RefuseWith is { } reason)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, reason));
            }

            state.Applied.Enqueue(request);
            return new Wire.ApplyReply { AppliedVersion = request.Version, Outcome = Wire.ApplyOutcome.Applied, StreamsStarted = request.Cameras.Sum(camera => camera.Streams.Count) };
        }

        public override Task<Wire.SegmentsReply> ListSegments(Wire.SegmentsRequest request, ServerCallContext context)
        {
            state.Seen(context.GetHttpContext());
            return Task.FromResult(new Wire.SegmentsReply());
        }

        private async Task HeldAsync(ServerCallContext context)
        {
            if (state.Hold is { } hold)
            {
                await hold.Task.WaitAsync(context.CancellationToken);
            }
        }
    }
}
