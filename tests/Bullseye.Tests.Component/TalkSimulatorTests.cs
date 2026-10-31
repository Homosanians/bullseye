using System.Buffers.Binary;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Bullseye.Control.Onvif;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Host.Talk;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The talk path (Phase 1e, Task 18) against the simulator's two talk cameras: the control host's talk target from the check's facts, the
/// media core's talk socket on a real connection, and the camera's speaker reached over its ONVIF backchannel (the talk camera) or its
/// maker's HTTP audio API (the Dahua-shaped camera). A browser's 1 kHz tone, 16 kHz PCM in 20 ms frames, is heard at 1 kHz.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class TalkSimulatorTests : IDisposable
{
    private const double Amplitude = 8000;
    private const double Power = Amplitude * Amplitude / 2;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    private readonly HttpClient _http = new() { Timeout = Patience };
    private readonly string _recordings = Directory.CreateTempSubdirectory("bullseye-talk-").FullName;

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_recordings, recursive: true);
    }

    /// <summary>What a simulated speaker says it was sent.</summary>
    private sealed record Heard(long Packets, long Samples, double Power1k);

    [OnvifSimulatorFact]
    public async Task A_tone_sent_on_the_talk_socket_reaches_the_simulator_backchannel_at_one_kilohertz()
    {
        using var patience = new CancellationTokenSource(Patience);
        Uri main = await MainStreamAsync(OnvifSim.TalkDeviceService, "main", patience.Token);
        var camera = new CameraRecord("talk", "Talk", "CameraSim", "Talk", OnvifSim.TalkDeviceService.Host, OnvifSim.TalkDeviceService, "main", null, DateTimeOffset.UnixEpoch);
        var secret = new CameraSecret(CameraSim.User, CameraSim.Password, main, null);

        Heard heard = await TalkAsync(OnvifSim.TalkDeviceService, DesiredConfigurationBuilder.TalkTarget(camera, secret, TalkFacts.Backchannel("PCMA", 8000), TalkProfiles.Builtin()), patience.Token);

        Assert.InRange(heard.Power1k, 0.8 * Power, 1.2 * Power);
    }

    [OnvifSimulatorFact]
    public async Task A_tone_reaches_the_simulator_dahua_endpoint_at_one_kilohertz()
    {
        using var patience = new CancellationTokenSource(Patience);
        TalkProfiles profiles = TalkProfiles.Builtin();
        Uri service = OnvifSim.DahuaTalkDeviceService;
        var camera = new CameraRecord("dahua-talk", "Dahua talk", "Dahua", "Talk", service.Host, service, "MediaProfile00000", null, DateTimeOffset.UnixEpoch);
        var secret = new CameraSecret(CameraSim.User, CameraSim.Password, new Uri($"rtsp://{service.Host}:{OnvifSim.RtspPort}/cam1/main"), null);

        Heard heard = await TalkAsync(service, DesiredConfigurationBuilder.TalkTarget(camera, secret, TalkFacts.Vendor(profiles.Named("dahua")!), profiles), patience.Token);

        Assert.InRange(heard.Power1k, 0.8 * Power, 1.2 * Power);
    }

    /// <summary>The main stream's address as the camera writes it.</summary>
    private async Task<Uri> MainStreamAsync(Uri deviceService, string profile, CancellationToken cancellation)
    {
        var client = new OnvifClient(_http, deviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(cancellation);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        Uri media = await client.GetMediaServiceAsync(cancellation);
        return await client.GetStreamUriAsCameraWroteItAsync(media, profile, cancellation);
    }

    /// <summary>
    /// Runs a media core whose one camera takes <paramref name="target"/>, talks a second of the tone to it as a browser does (the sample
    /// rate, then a frame every 20 ms), and says what the camera's speaker heard.
    /// </summary>
    private async Task<Heard> TalkAsync(Uri deviceService, Bullseye.Contracts.Media.TalkTarget? target, CancellationToken cancellation)
    {
        CoreTalk talk = WireMapping.TalkOf(target) ?? throw new InvalidOperationException("The facts gave no talk target.");
        var speaker = new Uri(deviceService.GetLeftPart(UriPartial.Authority));
        using (HttpResponseMessage reset = await _http.PostAsync(new Uri(speaker, "/camerasim/talk/reset"), null, cancellation))
        {
            reset.EnsureSuccessStatusCode();
        }

        var store = new FileSegmentStore(_recordings);
        var stream = new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.40/cam1/main"), TimeSpan.FromSeconds(20), Recorded: false);
        await using var core = new MediaCore(_recordings, CoreConfiguration.Empty with { Version = 1, Cameras = [new CoreCamera("porch", null, null, [stream], CoreConfiguration.DefaultRetention) { Talk = talk }] }, store, NullLoggerFactory.Instance, TimeProvider.System, static () => 0, new MediaCoreOptions());
        var tickets = new MediaTicketSigner(TicketKey, TimeProvider.System);
        await using var lines = new TalkLines(TalkLines.Senders(() => null, TimeProvider.System, NullLogger.Instance), TimeProvider.System, NullLogger.Instance);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(core).AddSingleton<ISegmentStore>(store).AddSingleton(tickets).AddSingleton(lines).AddSingleton(TimeProvider.System);
        await using WebApplication app = builder.Build();
        app.UseWebSockets();
        MediaEndpoints.Map(app);
        await app.StartAsync(cancellation);
        var listening = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

        using (var socket = new ClientWebSocket())
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + tickets.Issue("porch", MediaTicket.TalkStream, MediaTicket.UseTalk, TimeSpan.FromMinutes(5)));
            await socket.ConnectAsync(new Uri($"ws://{listening.Authority}/talk/porch"), cancellation);
            await socket.SendAsync("{\"sampleRate\":16000}"u8.ToArray(), WebSocketMessageType.Text, true, cancellation);
            for (int frame = 0; frame < 50; frame++)
            {
                await socket.SendAsync(Tone(frame), WebSocketMessageType.Binary, true, cancellation);
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellation);
            }

            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cancellation);
        }

        // The voice goes out as it comes; the speaker has the last of it a moment after the socket closed. A cold start may open the
        // camera's session slowly enough that the oldest frame waiting is dropped (by design): 8000 samples less two frames is enough.
        Heard? heard = null;
        while (heard is not { Samples: >= 8000 - (2 * 160) })
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellation);
            heard = await _http.GetFromJsonAsync<Heard>(new Uri(speaker, "/camerasim/talk/heard"), cancellation);
        }

        return heard;
    }

    /// <summary>The <paramref name="frame"/>-th 20 ms of a 1 kHz tone: 640 bytes of 16 kHz mono 16-bit little-endian PCM.</summary>
    private static byte[] Tone(int frame)
    {
        byte[] pcm = new byte[TalkEncoder.FrameBytes];
        for (int i = 0; i < TalkEncoder.FrameSamples; i++)
        {
            int sample = (frame * TalkEncoder.FrameSamples) + i;
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i), (short)Math.Round(Amplitude * Math.Sin(2 * Math.PI * 1000 * sample / TalkEncoder.InputRate)));
        }

        return pcm;
    }
}
