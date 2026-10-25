using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Media.Domain;
using Bullseye.Tools.AiSpike.Feed;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.AiSpike;

internal static class Clock
{
    public static long UnixUs() => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / 10;
}

internal static class KestrelLimit
{
    public static int Run()
    {
        WebApplicationBuilder b = WebApplication.CreateBuilder();
        long configured = 0;
        b.WebHost.ConfigureKestrel(o => configured = o.Limits.Http2.MaxStreamsPerConnection);
        b.WebHost.UseUrls("http://127.0.0.1:0");
        using WebApplication app = b.Build();
        _ = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<KestrelServerOptions>>().Value;
        Console.WriteLine($"## Kestrel limit\nHttp2Limits.MaxStreamsPerConnection as configured (default): {app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<KestrelServerOptions>>().Value.Limits.Http2.MaxStreamsPerConnection} (callback saw {configured})");
        return 0;
    }
}

/// <summary>SO_PEERCRED on an accepted Unix socket: the peer's pid, uid and gid as the kernel knows them.</summary>
internal static partial class PeerCred
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct UCred
    {
        public int Pid;
        public uint Uid;
        public uint Gid;
    }

    private const int SolSocket = 1;
    private const int SoPeerCred = 17;

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getsockopt(int fd, int level, int name, out UCred value, ref int length);

    [LibraryImport("libc")]
    private static partial uint geteuid();

    public static bool TryRead(Socket socket, out UCred cred)
    {
        int len = Marshal.SizeOf<UCred>();
        return getsockopt((int)socket.Handle, SolSocket, SoPeerCred, out cred, ref len) == 0;
    }

    public static bool SameUser(Socket socket) => TryRead(socket, out UCred c) && c.Uid == geteuid();
}

/// <summary>One camera's subscription: a bounded queue of hub units with the hub's slow-viewer rule (a full queue cuts it).</summary>
internal sealed class Subscription
{
    public const int Capacity = 128;

    public Subscription(string camera, UnitFile clip, int startIndex)
    {
        Camera = camera;
        Clip = clip;
        Index = startIndex;
    }

    public string Camera { get; }

    public UnitFile Clip { get; }

    public int Index { get; set; }

    public ulong Sequence { get; set; }

    public Channel<AccessUnit> Queue { get; } = Channel.CreateBounded<AccessUnit>(new BoundedChannelOptions(Capacity) { SingleReader = true, SingleWriter = true });

    public bool Cut { get; set; }

    public long NextDueTicks { get; set; }

    public DateTime PausedUntilUtc { get; set; }
}

internal sealed class FeedServerState
{
    public required UnitFile Clip { get; init; }

    public string? SlowCamera { get; init; }

    public double SlowPauseSeconds { get; init; }

    public long Bytes;
    public long Batches;
    public long Packets;
    public long Cuts;
    public readonly ConcurrentDictionary<string, string> EndedReasons = new();
    public volatile bool Stop;
}

internal sealed class SpikeFeedService(FeedServerState state) : SpikeFeed.SpikeFeedBase
{
    private const int FlushBytes = 256 * 1024;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(15);

    public override async Task OpenAnalysisFeed(IAsyncStreamReader<FeedControl> requestStream, IServerStreamWriter<FeedBatch> responseStream, ServerCallContext context)
    {
        var subs = new ConcurrentDictionary<string, Subscription>();
        var pendingCodecs = new ConcurrentQueue<FeedCodec>();
        FeedCodec CodecFor(string camera) => new()
        {
            CameraId = camera,
            Codec = state.Clip.Codec == VideoCodec.H264 ? "h264" : "h265",
            Width = state.Clip.Width,
            Height = state.Clip.Height,
            ConfigurationRecord = UnsafeByteOperations.UnsafeWrap(state.Clip.ConfigurationRecord),
            AnnexbParameterSets = { UnsafeByteOperations.UnsafeWrap(DecodeBench.ExtraAnnexB(state.Clip)) },
        };

        // Reads the client's add and remove messages.
        _ = Task.Run(async () =>
        {
            try
            {
                int[] keys = [.. Enumerable.Range(0, state.Clip.Units.Count).Where(i => state.Clip.Units[i].IsKeyframe)];
                await foreach (FeedControl c in requestStream.ReadAllAsync(context.CancellationToken))
                {
                    foreach (string id in c.AddCameraIds)
                    {
                        // Each synthetic camera starts at another keyframe of the clip: the clip is time-shifted per camera.
                        int start = keys[subs.Count % keys.Length];
                        var s = new Subscription(id, state.Clip, start) { NextDueTicks = Stopwatch.GetTimestamp() + (subs.Count % 250 * Stopwatch.Frequency / 25 / 250) };
                        if (subs.TryAdd(id, s))
                        {
                            pendingCodecs.Enqueue(CodecFor(id));
                        }
                    }

                    foreach (string id in c.RemoveCameraIds)
                    {
                        if (subs.TryRemove(id, out Subscription? gone))
                        {
                            gone.Queue.Writer.TryComplete();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        // The hub: publishes each camera's units at 25 fps on one timer thread. A full queue cuts the subscription; the publisher never waits.
        var publisher = new Thread(() =>
        {
            long period = Stopwatch.Frequency / 25;
            while (!context.CancellationToken.IsCancellationRequested && !state.Stop)
            {
                long now = Stopwatch.GetTimestamp();
                foreach (Subscription s in subs.Values)
                {
                    while (!s.Cut && s.NextDueTicks <= now)
                    {
                        s.NextDueTicks += period;
                        AccessUnit u = s.Clip.Units[s.Index];
                        s.Index++;
                        bool broke = false;
                        if (s.Index >= s.Clip.Units.Count)
                        {
                            s.Index = s.Clip.Units.FindIndex(x => x.IsKeyframe);
                            broke = true;
                        }

                        AccessUnit stamped = u with { Time = MediaTime.FromUtc(DateTimeOffset.UtcNow), TimelineBroke = broke };
                        if (!s.Queue.Writer.TryWrite(stamped))
                        {
                            s.Cut = true;
                            Interlocked.Increment(ref state.Cuts);
                            state.EndedReasons[s.Camera] = "slow";
                            s.Queue.Writer.TryComplete();
                        }
                    }
                }

                Thread.Sleep(1);
            }
        })
        { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        publisher.Start();

        // The batch writer: takes from each camera in turn, a few units at a time, and flushes every 15 ms or at 256 KiB.
        using var timer = new PeriodicTimer(FlushInterval);
        DateTime slowFrom = DateTime.UtcNow;
        try
        {
            while (await timer.WaitForNextTickAsync(context.CancellationToken))
            {
                var batch = new FeedBatch();
                while (pendingCodecs.TryDequeue(out FeedCodec? codec))
                {
                    batch.Codecs.Add(codec);
                }

                int bytes = 0;
                bool more = true;
                while (more)
                {
                    more = false;
                    foreach (Subscription s in subs.Values)
                    {
                        if (state.SlowCamera == s.Camera && DateTime.UtcNow - slowFrom < TimeSpan.FromSeconds(3 + state.SlowPauseSeconds) && DateTime.UtcNow - slowFrom > TimeSpan.FromSeconds(3))
                        {
                            continue; // a copier that is stuck: its queue is not drained
                        }

                        for (int k = 0; k < 4 && s.Queue.Reader.TryRead(out AccessUnit? u); k++)
                        {
                            s.Sequence++;
                            batch.Packets.Add(new FeedPacket
                            {
                                CameraId = s.Camera,
                                Sequence = s.Sequence,
                                UnixUs = (long)((u.Time.ToUtc().UtcTicks - DateTime.UnixEpoch.Ticks) / 10),
                                Flags = (u.IsKeyframe ? 1u : 0u) | (u.TimelineBroke ? 2u : 0u),
                                Data = UnsafeByteOperations.UnsafeWrap(u.Data),
                            });
                            bytes += u.Data.Length;
                            more = true;
                        }

                        if (s.Cut && s.Queue.Reader.Count == 0 && state.EndedReasons.TryGetValue(s.Camera, out string? reason) && s.Queue.Reader.Completion.IsCompleted)
                        {
                            if (subs.TryRemove(s.Camera, out _))
                            {
                                batch.Ended.Add(new FeedEnded { CameraId = s.Camera, Reason = reason });
                            }
                        }
                    }

                    if (bytes >= FlushBytes)
                    {
                        break;
                    }
                }

                if (batch.Packets.Count == 0 && batch.Codecs.Count == 0 && batch.Ended.Count == 0)
                {
                    continue;
                }

                batch.SentUnixUs = Clock.UnixUs();
                Interlocked.Add(ref state.Bytes, batch.CalculateSize());
                Interlocked.Increment(ref state.Batches);
                Interlocked.Add(ref state.Packets, batch.Packets.Count);
                await responseStream.WriteAsync(batch, context.CancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            state.Stop = true;
        }
    }
}

internal static class FeedServerMain
{
    public static async Task<int> RunAsync(string[] args)
    {
        string transport = ModelBench.Arg(args, "--transport") ?? "uds";
        string unitsPath = ModelBench.Arg(args, "--units") ?? "/app/fixtures/units/cam2-sub.bhu";
        string? slow = ModelBench.Arg(args, "--slow-camera");
        double slowPause = double.Parse(ModelBench.Arg(args, "--slow-pause") ?? "8");
        int seconds = int.Parse(ModelBench.Arg(args, "--seconds") ?? "120");
        var state = new FeedServerState { Clip = UnitFile.Read(unitsPath), SlowCamera = slow, SlowPauseSeconds = slowPause };
        WebApplicationBuilder b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.Services.AddSingleton(state);
        b.Services.AddGrpc(o => o.MaxReceiveMessageSize = 1 << 20);
        b.WebHost.ConfigureKestrel(o =>
        {
            o.Limits.Http2.MaxStreamsPerConnection = 100;
            if (transport == "uds")
            {
                string sock = ModelBench.Arg(args, "--socket")!;
                if (File.Exists(sock))
                {
                    File.Delete(sock);
                }

                o.ListenUnixSocket(sock, l =>
                {
                    l.Protocols = HttpProtocols.Http2;
                    l.Use(next => ctx =>
                    {
                        Socket? s = ctx.Features.Get<IConnectionSocketFeature>()?.Socket;
                        if (s is null || !PeerCred.SameUser(s))
                        {
                            ctx.Abort();
                            return Task.CompletedTask;
                        }

                        return next(ctx);
                    });
                });
            }
            else
            {
                string dir = ModelBench.Arg(args, "--certs")!;
                var server = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(dir, "server.pfx"), null);
                var ca = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(dir, "ca.cer"));
                o.Listen(IPAddress.Loopback, int.Parse(ModelBench.Arg(args, "--port")!), l =>
                {
                    l.Protocols = HttpProtocols.Http2;
                    l.UseHttps(new HttpsConnectionAdapterOptions
                    {
                        ServerCertificate = server,
                        ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                        ClientCertificateValidation = (cert, _, _) => Certs.ChainsTo(cert, ca),
                    });
                });
            }
        });
        WebApplication app = b.Build();
        app.MapGrpcService<SpikeFeedService>();
        await app.StartAsync();
        Console.WriteLine("READY");
        Console.Out.Flush();
        TimeSpan cpu0 = Sys.CpuTime();
        var wall = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        state.Stop = true;
        double secs = wall.Elapsed.TotalSeconds;
        double cpu = (Sys.CpuTime() - cpu0).TotalSeconds;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            side = "server",
            seconds = secs,
            cpuCores = cpu / secs,
            bytes = Interlocked.Read(ref state.Bytes),
            batches = state.Batches,
            packets = state.Packets,
            cuts = state.Cuts,
            ended = state.EndedReasons.ToDictionary(k => k.Key, k => k.Value),
            rssMb = Sys.RssMb(),
        }));
        await app.StopAsync();
        return 0;
    }
}

/// <summary>A camera's packet buffer on the AI host's side: the newest packets from the last two keyframes, at most 4 MiB.</summary>
internal sealed class PacketBuffer
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private readonly LinkedList<(ByteString Data, bool Key)> _packets = new();
    private long _bytes;
    private int _keys;

    public long Dropped { get; private set; }

    public void Add(ByteString data, bool key)
    {
        if (key)
        {
            _keys++;
        }

        _packets.AddLast((data, key));
        _bytes += data.Length;
        while (_keys > 2 || _bytes > MaxBytes)
        {
            (ByteString d, bool k) = _packets.First!.Value;
            _packets.RemoveFirst();
            _bytes -= d.Length;
            if (k)
            {
                _keys--;
            }

            Dropped++;
            // Past the first dropped keyframe the oldest packets without a keyframe in front are useless: drop to the next keyframe.
            while (_packets.First is { } f && !f.Value.Key)
            {
                _bytes -= f.Value.Data.Length;
                _packets.RemoveFirst();
            }
        }
    }
}

internal static class FeedClientMain
{
    public static async Task<int> RunAsync(string[] args)
    {
        string transport = ModelBench.Arg(args, "--transport") ?? "uds";
        int cameras = int.Parse(ModelBench.Arg(args, "--cameras") ?? "250");
        int seconds = int.Parse(ModelBench.Arg(args, "--seconds") ?? "120");
        string? slowReader = ModelBench.Arg(args, "--slow-camera");
        GrpcChannel channel;
        if (transport == "uds")
        {
            string sock = ModelBench.Arg(args, "--socket")!;
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await s.ConnectAsync(new UnixDomainSocketEndPoint(sock), ct);
                    return new NetworkStream(s, ownsSocket: true);
                },
            };
            channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        }
        else
        {
            string dir = ModelBench.Arg(args, "--certs")!;
            var client = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(dir, "client.pfx"), null);
            var ca = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(dir, "ca.cer"));
            var handler = new SocketsHttpHandler
            {
                SslOptions = new SslClientAuthenticationOptions
                {
                    ClientCertificates = [client],
                    RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null && Certs.ChainsTo(new X509Certificate2(cert), ca),
                },
            };
            channel = GrpcChannel.ForAddress($"https://localhost:{ModelBench.Arg(args, "--port")}", new GrpcChannelOptions { HttpHandler = handler });
        }

        using (channel)
        {
            var feed = new SpikeFeed.SpikeFeedClient(channel);
            using AsyncDuplexStreamingCall<FeedControl, FeedBatch> call = feed.OpenAnalysisFeed();
            string[] ids = [.. Enumerable.Range(0, cameras).Select(i => $"cam-{i:0000}")];
            var add = new FeedControl();
            add.AddCameraIds.AddRange(ids);
            await call.RequestStream.WriteAsync(add);

            var buffers = ids.ToDictionary(i => i, _ => new PacketBuffer());
            var lastSeq = new Dictionary<string, ulong>();
            var gaps = new Dictionary<string, long>();
            var ended = new Dictionary<string, string>();
            var codecs = 0;
            long bytes = 0;
            long packets = 0;
            var batchLat = new List<double>(1 << 20);
            var packetLat = new List<double>(1 << 20);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            await Task.Delay(500);
            TimeSpan cpu0 = Sys.CpuTime();
            var wall = Stopwatch.StartNew();
            try
            {
                await foreach (FeedBatch batch in call.ResponseStream.ReadAllAsync(cts.Token))
                {
                    long nowUs = Clock.UnixUs();
                    batchLat.Add((nowUs - batch.SentUnixUs) / 1000.0);
                    bytes += batch.CalculateSize();
                    codecs += batch.Codecs.Count;
                    foreach (FeedPacket p in batch.Packets)
                    {
                        packets++;
                        buffers[p.CameraId].Add(p.Data, (p.Flags & 1) != 0);
                        packetLat.Add((nowUs - p.UnixUs) / 1000.0);
                        if (lastSeq.TryGetValue(p.CameraId, out ulong prev) && p.Sequence != prev + 1)
                        {
                            gaps[p.CameraId] = gaps.GetValueOrDefault(p.CameraId) + 1;
                        }

                        lastSeq[p.CameraId] = p.Sequence;
                        if (slowReader == p.CameraId)
                        {
                            // nothing: the slowness of that camera is made on the server (a stuck copier).
                        }
                    }

                    foreach (FeedEnded e in batch.Ended)
                    {
                        ended[e.CameraId] = e.Reason;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (RpcException)
            {
            }

            double secs = wall.Elapsed.TotalSeconds;
            double cpu = (Sys.CpuTime() - cpu0).TotalSeconds;
            batchLat.Sort();
            packetLat.Sort();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                side = "client",
                seconds = secs,
                cpuCores = cpu / secs,
                bytes,
                packets,
                codecs,
                batches = batchLat.Count,
                batchLatencyMsP50 = batchLat.Count == 0 ? 0 : Sys.Percentile(batchLat, 0.5),
                batchLatencyMsP99 = batchLat.Count == 0 ? 0 : Sys.Percentile(batchLat, 0.99),
                packetLatencyMsP50 = packetLat.Count == 0 ? 0 : Sys.Percentile(packetLat, 0.5),
                packetLatencyMsP99 = packetLat.Count == 0 ? 0 : Sys.Percentile(packetLat, 0.99),
                camerasWithGaps = gaps.Count,
                gapsTotal = gaps.Values.Sum(),
                ended,
                bufferDrops = buffers.Values.Sum(x => x.Dropped),
                rssMb = Sys.RssMb(),
            }));
        }

        return 0;
    }
}

internal static class Certs
{
    public static bool ChainsTo(X509Certificate2 leaf, X509Certificate2 ca)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(leaf);
    }

    /// <summary>A private CA with a server and a client certificate (ECDSA P-256), written to <paramref name="dir"/>. Test keys, never kept.</summary>
    public static void Make(string dir)
    {
        Directory.CreateDirectory(dir);
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caReq = new CertificateRequest("CN=spike-ca", caKey, HashAlgorithmName.SHA256);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using X509Certificate2 ca = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllBytes(Path.Combine(dir, "ca.cer"), ca.Export(X509ContentType.Cert));
        foreach ((string name, string oid) in new[] { ("server", "1.3.6.1.5.5.7.3.1"), ("client", "1.3.6.1.5.5.7.3.2") })
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req = new CertificateRequest($"CN=spike-{name}", key, HashAlgorithmName.SHA256);
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(oid)], false));
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            req.CertificateExtensions.Add(san.Build());
            using X509Certificate2 cert = req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(8));
            using X509Certificate2 withKey = cert.CopyWithPrivateKey(key);
            File.WriteAllBytes(Path.Combine(dir, name + ".pfx"), withKey.Export(X509ContentType.Pfx));
        }
    }
}

/// <summary>Step 2.6: the parent that starts the feed server and the client as two processes and prints the figures.</summary>
internal static class FeedTest
{
    public static async Task<int> RunAsync(string[] args)
    {
        int seconds = int.Parse(ModelBench.Arg(args, "--seconds") ?? "120");
        int cameras = int.Parse(ModelBench.Arg(args, "--cameras") ?? "250");
        string units = ModelBench.Arg(args, "--units") ?? "/app/fixtures/units/cam2-sub.bhu";
        string work = Path.Combine(Path.GetTempPath(), "feedtest");
        Directory.CreateDirectory(work);
        Certs.Make(Path.Combine(work, "certs"));
        string self = Environment.ProcessPath!;
        string dll = Path.ChangeExtension(typeof(Program).Assembly.Location, ".dll");
        Console.WriteLine($"## feed load test ({cameras} cameras at 25 fps from {Path.GetFileName(units)}, {seconds} s, flush 15 ms)");
        foreach ((string label, string transport, string? slow, int secs) in new[]
        {
            ("Unix socket with peer-credential check", "uds", null, seconds),
            ("loopback TCP with mutual TLS", "tcp", null, seconds),
            ("Unix socket, camera cam-0007 made slow (its copier stalls for 8 s)", "uds", "cam-0007", Math.Min(seconds, 40)),
        })
        {
            string sock = Path.Combine(work, "feed.sock");
            int port = 18443 + (transport == "tcp" ? 1 : 0);
            var common = new List<string> { "--transport", transport, "--seconds", secs.ToString(), "--units", units };
            if (transport == "uds")
            {
                common.AddRange(["--socket", sock]);
            }
            else
            {
                common.AddRange(["--port", port.ToString(), "--certs", Path.Combine(work, "certs")]);
            }

            List<string> serverArgs = [dll, "--feed-server", .. common, .. (slow is null ? [] : new[] { "--slow-camera", slow, "--slow-pause", "8" })];
            List<string> clientArgs = [dll, "--feed-client", .. common, "--cameras", cameras.ToString(), .. (slow is null ? [] : new[] { "--slow-camera", slow })];
            using Process server = Start(self, serverArgs);
            string? line;
            while ((line = await server.StandardOutput.ReadLineAsync()) is not null && line != "READY")
            {
            }

            using Process client = Start(self, clientArgs);
            Task<string> clientOut = client.StandardOutput.ReadToEndAsync();
            Task<string> serverOut = server.StandardOutput.ReadToEndAsync();
            await client.WaitForExitAsync();
            await server.WaitForExitAsync();
            string c = (await clientOut).Trim().Split('\n').Last();
            string s = (await serverOut).Trim().Split('\n').Last();
            Report(label, s, c);
        }

        return 0;
    }

    private static Process Start(string exe, List<string> args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = false, UseShellExecute = false };
        foreach (string a in args)
        {
            psi.ArgumentList.Add(a);
        }

        return Process.Start(psi)!;
    }

    private static void Report(string label, string serverJson, string clientJson)
    {
        using JsonDocument s = JsonDocument.Parse(serverJson);
        using JsonDocument c = JsonDocument.Parse(clientJson);
        JsonElement se = s.RootElement;
        JsonElement ce = c.RootElement;
        double bytes = se.GetProperty("bytes").GetInt64();
        double secs = se.GetProperty("seconds").GetDouble();
        double mb = bytes / 1048576.0;
        double sc = se.GetProperty("cpuCores").GetDouble();
        double cc = ce.GetProperty("cpuCores").GetDouble();
        Console.WriteLine($"[{label}]");
        Console.WriteLine($"   carried {mb:0.0} MB in {secs:0} s = {mb / secs:0.00} MB/s ({bytes * 8 / secs / 1e6:0.0} Mbit/s); {se.GetProperty("packets").GetInt64()} packets in {se.GetProperty("batches").GetInt64()} batches (server) / {ce.GetProperty("packets").GetInt64()} packets (client)");
        Console.WriteLine($"   CPU server {sc:0.000} cores ({sc * secs * 1000 / mb:0.0} ms per MB), client {cc:0.000} cores ({cc * secs * 1000 / mb:0.0} ms per MB), both {sc + cc:0.000} cores ({(sc + cc) * secs * 1000 / mb:0.0} ms per MB); RSS server {se.GetProperty("rssMb").GetDouble():0} MB, client {ce.GetProperty("rssMb").GetDouble():0} MB");
        Console.WriteLine($"   latency sent_unix_us to arrival: p50 {ce.GetProperty("batchLatencyMsP50").GetDouble():0.0} ms, p99 {ce.GetProperty("batchLatencyMsP99").GetDouble():0.0} ms; hub stamp to arrival (includes batching): p50 {ce.GetProperty("packetLatencyMsP50").GetDouble():0.0} ms, p99 {ce.GetProperty("packetLatencyMsP99").GetDouble():0.0} ms");
        Console.WriteLine($"   cameras cut by the slow-consumer rule: {se.GetProperty("cuts").GetInt64()}; ended on the client: {ce.GetProperty("ended").GetRawText()}; cameras with a sequence gap: {ce.GetProperty("camerasWithGaps").GetInt32()}; client packet-buffer drops: {ce.GetProperty("bufferDrops").GetInt64()}");
    }
}

/// <summary>Entry point names used by <see cref="Program"/>.</summary>
internal static class FeedLog
{
    public static ILogger None => Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
}
