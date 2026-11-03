using System.Collections.Concurrent;
using Bullseye.Media.Host;
using Bullseye.Media.Host.Talk;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The vendor HTTP talk path (Phase 1e, Task 18; D16) against the simulator's Dahua-shaped audio API, served by Kestrel on the loopback
/// interface: a real connection, the camera's digest challenge and .NET's own digest answer, and the voice as one streamed post.
/// </summary>
public sealed class HttpTalkSenderTests : IAsyncLifetime
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(20);

    private readonly RecordedLog _log = new();
    private readonly ConcurrentQueue<string> _logins = new();
    private readonly HttpTalkResponder _camera = new(SimulatedCamera.DahuaTalk);
    private WebApplication _app = null!;
    private Uri _talk = null!;

    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        // The simulator's own request limit (CameraSim Program.cs), which a talk's declared length is far past.
        builder.WebHost.UseKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 1024 * 1024).UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.Run(async context =>
        {
            // Only the scheme is kept: what a test needs to know of how the sender signed in.
            string authorization = context.Request.Headers.Authorization.ToString();
            _logins.Enqueue(authorization.Length == 0 ? "none" : authorization.Split(' ', 2)[0]);
            await _camera.HandleAsync(context, context.RequestAborted);
        });
        await _app.StartAsync();
        string listening = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _talk = new Uri(new Uri(listening), "/cgi-bin/audio.cgi?action=postAudio&httptype=singlepart&channel=1");
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private CoreTalk Talk(string password) =>
        new(CoreTalkMethod.HttpPost, _talk, "PCMA", 8000, "Audio/G.711A", SimulatedCamera.DahuaTalk.UserName, password);

    private Task<HttpTalkSender> OpenAsync(CoreTalk talk) =>
        HttpTalkSender.OpenAsync(talk, HttpTalkSender.Handler(talk, mayConnectTo: null), TimeProvider.System, _log, "dahua-talk", CancellationToken.None);

    /// <summary>
    /// The speaker once it has played <paramref name="samples"/>, or after two seconds: a talk ends by closing the connection, so the camera
    /// may still be reading the last frames when the sender is done.
    /// </summary>
    private async Task<SpeakerReading> HeardAsync(long samples)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(2);
        SpeakerReading reading = _camera.Speaker.Read();
        while (reading.Samples < samples && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
            reading = _camera.Speaker.Read();
        }

        return reading;
    }

    [Fact]
    public async Task A_tone_posted_to_the_audio_api_reaches_its_speaker_at_one_kilohertz()
    {
        var encoder = new TalkEncoder("PCMA", 8000);
        long sent = 0;
        HttpTalkSender sender = await OpenAsync(Talk(SimulatedCamera.DahuaTalk.Password));
        await using (sender)
        {
            foreach (byte[] frame in TalkTone.Frames(50))
            {
                byte[] encoded = encoder.Encode(frame);
                sent += encoded.Length;
                await sender.SendAsync(encoded, CancellationToken.None);
                await Task.Delay(Frame);
            }
        }

        SpeakerReading heard = await HeardAsync(sent);
        Assert.Equal(sent, heard.Samples);
        Assert.InRange(heard.Power1k, 0.8 * TalkTone.Power, 1.2 * TalkTone.Power);
    }

    [Fact]
    public async Task The_vendor_path_signs_in_with_digest_and_logs_no_login()
    {
        string user = SimulatedCamera.DahuaTalk.UserName;
        string password = SimulatedCamera.DahuaTalk.Password;
        HttpTalkSender sender = await OpenAsync(Talk(password));
        await using (sender)
        {
            await sender.SendAsync(new byte[160], CancellationToken.None);

            // A talk hangs up by closing short of its declared length, which may cut what the camera has not read yet; a real line is
            // held open seconds past the last frame, so the frame is let arrive first.
            await HeardAsync(160);
        }

        IOException refused = await Assert.ThrowsAsync<IOException>(() => OpenAsync(Talk("not-the-password")));

        // The camera's challenge first, then .NET's digest answer: never a basic login, never a login before the challenge.
        Assert.Equal(["none", "Digest", "none", "Digest"], _logins.ToArray());
        Assert.Equal(160, (await HeardAsync(160)).Samples);
        Assert.DoesNotContain(password, refused.Message, StringComparison.Ordinal);
        Assert.Contains(_log.Lines, line => line.Message.Contains("refused the voice (401)", StringComparison.Ordinal));
        Assert.All(_log.Lines, line =>
        {
            string text = line.Message + string.Join('|', line.Properties.Values);
            Assert.DoesNotContain(user, text, StringComparison.Ordinal);
            Assert.DoesNotContain(password, text, StringComparison.Ordinal);
            Assert.DoesNotContain("not-the-password", text, StringComparison.Ordinal);
            Assert.DoesNotContain(_talk.Authority, text, StringComparison.Ordinal);
            Assert.DoesNotContain("audio.cgi", text, StringComparison.Ordinal);
        });
    }
}
