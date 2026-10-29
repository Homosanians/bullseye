using System.Net;
using System.Threading.Channels;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// A media core that serves only <c>OpenAnalysisFeed</c>, and only as the test says: each call is handed to the test, which reads
/// the AI host's controls and writes the batches. Real gRPC over HTTP/2 on a loopback port, in this process.
/// </summary>
internal sealed class ScriptedFeedServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Service _service;
    private readonly List<GrpcChannel> _channels = [];

    private ScriptedFeedServer(WebApplication app, Service service)
    {
        _app = app;
        _service = service;
    }

    /// <summary>Calls as they are opened.</summary>
    public ChannelReader<ScriptedCall> Calls => _service.Calls.Reader;

    public static async Task<ScriptedFeedServer> StartAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));
        builder.Logging.ClearProviders();
        builder.Services.AddGrpc();
        var service = new Service();
        builder.Services.AddSingleton(service);
        WebApplication app = builder.Build();
        app.MapGrpcService<Service>();
        var server = new ScriptedFeedServer(app, service);
        await app.StartAsync();
        return server;
    }

    /// <summary>A client of this server, as the feed client's <c>connect</c> makes one.</summary>
    public Wire.MediaCoreControl.MediaCoreControlClient Client()
    {
        string address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var channel = GrpcChannel.ForAddress(address);
        lock (_channels)
        {
            _channels.Add(channel);
        }

        return new Wire.MediaCoreControl.MediaCoreControlClient(channel);
    }

    public async Task<ScriptedCall> NextCallAsync(TimeSpan? within = null)
    {
        using var limit = new CancellationTokenSource(within ?? TimeSpan.FromSeconds(10));
        return await Calls.ReadAsync(limit.Token);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_channels)
        {
            foreach (GrpcChannel channel in _channels)
            {
                channel.Dispose();
            }
        }

        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class Service : Wire.MediaCoreControl.MediaCoreControlBase
    {
        public Channel<ScriptedCall> Calls { get; } = Channel.CreateUnbounded<ScriptedCall>();

        public override async Task OpenAnalysisFeed(IAsyncStreamReader<Wire.FeedControl> requestStream, IServerStreamWriter<Wire.FeedBatch> responseStream, ServerCallContext context)
        {
            var call = new ScriptedCall(responseStream, context);
            Calls.Writer.TryWrite(call);
            Task reading = call.PumpAsync(requestStream);
            try
            {
                await call.Ended.WaitAsync(context.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                // The client ended it.
            }
            finally
            {
                // The client never ends its side, so the pump is stopped here and waited for: a read still pending on the request
                // stream when the handler returns can meet the next call on the same pooled stream ("Reading is already in progress").
                call.StopReading();
                await reading;
                call.Closed.TrySetResult();
                call.Dispose();
            }
        }
    }
}

/// <summary>One feed call on the scripted server.</summary>
internal sealed class ScriptedCall(IServerStreamWriter<Wire.FeedBatch> responses, ServerCallContext context) : IDisposable
{
    private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stopReading = new();

    /// <summary>The AI host's controls, as they come.</summary>
    public Channel<Wire.FeedControl> Controls { get; } = Channel.CreateUnbounded<Wire.FeedControl>();

    /// <summary>The bearer token the call presented.</summary>
    public string? Authorization { get; } = context.RequestHeaders.GetValue("authorization");

    /// <summary>Done when the call is over, whichever side ended it.</summary>
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ended => _end.Task;

    /// <summary>Ends the call from the server's side.</summary>
    public void End() => _end.TrySetResult();

    /// <summary>Writes one batch. The test sends from one place at a time, as the media core's one writer does.</summary>
    public Task SendAsync(Wire.FeedBatch batch) => responses.WriteAsync(batch);

    /// <summary>The next control, within ten seconds.</summary>
    public async Task<Wire.FeedControl> NextControlAsync(TimeSpan? within = null)
    {
        using var limit = new CancellationTokenSource(within ?? TimeSpan.FromSeconds(10));
        return await Controls.Reader.ReadAsync(limit.Token);
    }

    /// <summary>Reads controls until every one of <paramref name="cameras"/> was added.</summary>
    public async Task<HashSet<string>> AddedAsync(params string[] cameras)
    {
        var added = new HashSet<string>(StringComparer.Ordinal);
        while (!cameras.All(added.Contains))
        {
            added.UnionWith((await NextControlAsync()).AddCameraIds);
        }

        return added;
    }

    /// <summary>Stops the pump's pending read.</summary>
    internal void StopReading() => _stopReading.Cancel();

    public void Dispose() => _stopReading.Dispose();

    internal async Task PumpAsync(IAsyncStreamReader<Wire.FeedControl> requests)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _stopReading.Token);
        try
        {
            while (await requests.MoveNext(stop.Token))
            {
                Controls.Writer.TryWrite(requests.Current);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or ObjectDisposedException)
        {
            // The call ended.
        }
    }

    public static Wire.FeedCodec Codec(string camera, string codec = "h264") => new()
    {
        CameraId = camera,
        Codec = codec,
        Width = 640,
        Height = 360,
        ConfigurationRecord = ByteString.CopyFrom(1, 2, 3),
        AnnexbParameterSets = { ByteString.CopyFrom(0, 0, 0, 1, 0x67, 1), ByteString.CopyFrom(0, 0, 0, 1, 0x68, 2) },
        FromSequence = 1,
    };

    /// <summary>A packet whose bytes are its sequence number; a keyframe every <paramref name="group"/>, from 1.</summary>
    public static Wire.FeedPacket Packet(string camera, ulong sequence, int group = 25, int size = 200) => new()
    {
        CameraId = camera,
        Sequence = sequence,
        UnixUs = 1_790_000_000_000_000 + ((long)sequence * 40_000),
        Flags = (sequence - 1) % (ulong)group == 0 ? 1u : 0u,
        Data = ByteString.CopyFrom(Enumerable.Repeat((byte)sequence, size).ToArray()),
    };
}
