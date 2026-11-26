using System.Text.Json;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The talk check at adoption (Phase 1e, Task 16): the backchannel first (the media core's DESCRIBE-only probe, faked here), else the first
/// talk profile of the manufacturer whose read says there is an audio output (the simulator's Dahua-shaped API, in process), else not
/// supported; and what could not be checked is never taken for "not supported".
/// </summary>
public sealed class TalkCheckTests : IDisposable
{
    private static readonly Uri Main = new("rtsp://192.0.2.31/cam1/main");
    private static readonly Uri Sub = new("rtsp://192.0.2.31/cam1/sub");
    private static readonly Uri DeviceService = new("http://192.0.2.31/onvif/device_service");

    private readonly FakeMediaCore _media = new();
    private readonly TalkApiHandler _api = new(new HttpTalkResponder(SimulatedCamera.DahuaTalk));

    public void Dispose() => _api.Dispose();

    private TalkCheck Check() => new(_media.ProbeBackchannelAsync, _ => _api, TalkProfiles.Builtin(), TimeProvider.System, NullLoggerFactory.Instance);

    private static TalkTarget Target(string manufacturer) => new(manufacturer, DeviceService, "viewer", "sim-password", [Main, Sub]);

    [Fact]
    public async Task A_profile_whose_describe_has_a_sendonly_audio_track_is_talk_by_backchannel()
    {
        _media.Backchannels[Main.ToString()] = new Wire.BackchannelProbeReply { Answered = true, HasBackchannel = true, Codec = "PCMA", AudioSampleRate = 8000 };

        TalkFacts? facts = await Check().CheckAsync("gate", Target("Dahua"), CancellationToken.None);

        Assert.Equal(TalkFacts.Backchannel("PCMA", 8000), facts);
        Assert.Equal("Talk: supported (ONVIF backchannel)", facts!.Words(TalkProfiles.Builtin()));
        Assert.Equal([Main.ToString()], _media.Probed);
        Assert.Equal(0, _api.Requests);
    }

    [Fact]
    public async Task A_dahua_with_an_audio_output_and_no_backchannel_is_talk_by_its_audio_api()
    {
        TalkFacts? facts = await Check().CheckAsync("yard", Target("Dahua"), CancellationToken.None);

        Assert.Equal(new TalkFacts(true, "vendor", "dahua", "PCMA", 8000), facts);
        Assert.Equal("Talk: supported (Dahua audio API)", facts!.Words(TalkProfiles.Builtin()));
        Assert.Equal([Main.ToString(), Sub.ToString()], _media.Probed);
        Assert.Equal(1, _api.Requests);
    }

    [Fact]
    public async Task A_camera_with_neither_is_talk_not_supported()
    {
        TalkFacts? facts = await Check().CheckAsync("porch", Target("CameraSim"), CancellationToken.None);

        Assert.Equal(TalkFacts.NotSupported, facts);
        Assert.Equal("Talk: not supported", facts!.Words(TalkProfiles.Builtin()));
        Assert.Equal(0, _api.Requests);
    }

    [Fact]
    public async Task A_camera_whose_streams_could_not_be_probed_is_not_settled_rather_than_not_supported()
    {
        _media.Backchannels[Main.ToString()] = new Wire.BackchannelProbeReply { Answered = false, Problem = "The camera refused the login for this stream." };

        Assert.Null(await Check().CheckAsync("porch", Target("CameraSim"), CancellationToken.None));

        _media.Down = true;
        Assert.Null(await Check().CheckAsync("porch", Target("CameraSim"), CancellationToken.None));
    }

    [Fact]
    public async Task A_dahua_whose_api_refuses_the_login_is_not_settled_and_one_with_no_output_is_not_supported()
    {
        _api.Password = "not-the-password";
        Assert.Null(await Check().CheckAsync("yard", Target("Dahua"), CancellationToken.None));

        using var silent = new TalkApiHandler(new HttpTalkResponder(SimulatedCamera.DahuaTalk with { AudioOutputs = 0 }));
        var check = new TalkCheck(_media.ProbeBackchannelAsync, _ => silent, TalkProfiles.Builtin(), TimeProvider.System, NullLoggerFactory.Instance);
        Assert.Equal(TalkFacts.NotSupported, await check.CheckAsync("yard", Target("Dahua"), CancellationToken.None));
    }

    [Fact]
    public async Task A_hung_main_stream_probe_is_cut_at_its_limit_and_the_dahua_api_is_still_read()
    {
        var time = new Media.ManualTimeProvider(new DateTimeOffset(2026, 10, 30, 9, 0, 0, TimeSpan.Zero));
        _media.HungProbes.Add(Main.ToString());
        var check = new TalkCheck(_media.ProbeBackchannelAsync, _ => _api, TalkProfiles.Builtin(), time, NullLoggerFactory.Instance);

        Task<TalkFacts?> checking = check.CheckAsync("yard", Target("Dahua"), CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => _media.ProbeCount == 1, TimeSpan.FromSeconds(10)), "the main stream was never probed");
        time.Advance(TalkCheck.ProbeLimit);

        Assert.Equal(new TalkFacts(true, "vendor", "dahua", "PCMA", 8000), await checking.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, _api.Requests);
    }

    [Fact]
    public async Task A_hung_backchannel_probe_leaves_talk_unchecked_and_still_saves_the_audio_facts()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        ControlHostFixture host = rig.Host;
        host.Media.HungProbes.Add("rtsp://192.0.2.10/main");
        host.Media.HungProbes.Add("rtsp://192.0.2.10/sub");
        CameraRefresh audio = host.Services.GetRequiredService<CameraRefresh>();

        // The check is cut while the sub stream's probe hangs. Not by advancing past the adoption's limit: the probe's own limit falls due
        // first on the test clock, and whether the check had seen it before the adoption's limit fell was a race (other services' timers
        // on the same clock settle it). The read's token is cut instead, as the server stopping cuts it, through the same linked token.
        using var stopping = new CancellationTokenSource();
        Task adopted = audio.AdoptedAsync("gate", stopping.Token);
        Assert.True(SpinWait.SpinUntil(() => host.Media.ProbeCount == 1, TimeSpan.FromSeconds(10)), "the main stream was never probed");
        host.Time.Advance(TalkCheck.ProbeLimit);
        Assert.True(SpinWait.SpinUntil(() => host.Media.ProbeCount == 2, TimeSpan.FromSeconds(10)), "a hung main stream kept the sub stream from being probed");
        await stopping.CancelAsync();
        await adopted.WaitAsync(TimeSpan.FromSeconds(10));

        CameraAudioFacts facts = host.Services.GetRequiredService<CameraStore>().AudioFacts("gate")!;
        Assert.True(facts.HasInput);
        Assert.Equal("on", facts.For("main")!.State);
        Assert.Null(facts.Talk);
        Assert.DoesNotContain("could not be read", host.Logs.Text, StringComparison.Ordinal);
        Assert.Contains("talk check of camera gate was cut short", host.Logs.Text, StringComparison.Ordinal);
    }

    /// <summary>The camera's ONVIF answers, held from when <see cref="On"/> is set until the caller gives up.</summary>
    private sealed class Hold
    {
        public volatile bool On;

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HttpMessageHandler Wrap(HttpMessageHandler inner) => new Held(this, inner);

        private sealed class Held(Hold hold, HttpMessageHandler inner) : DelegatingHandler(inner)
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (hold.On)
                {
                    hold.Reached.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                return await base.SendAsync(request, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task The_read_after_an_adoption_is_given_up_at_the_adoption_limit_on_a_camera_that_stops_answering()
    {
        var hold = new Hold();
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1, wrap: hold.Wrap);
        ControlHostFixture host = rig.Host;
        CameraRefresh audio = host.Services.GetRequiredService<CameraRefresh>();
        hold.On = true;

        Task adopted = audio.AdoptedAsync("gate", CancellationToken.None);
        await hold.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        host.Time.Advance(CameraRefresh.AdoptionLimit - TimeSpan.FromTicks(1));
        Assert.False(adopted.IsCompleted, "the read was given up before the adoption's limit");
        host.Time.Advance(TimeSpan.FromTicks(1));
        await adopted.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("The audio of camera gate could not be read", host.Logs.Text, StringComparison.Ordinal);
        Assert.Null(host.Services.GetRequiredService<CameraStore>().AudioFacts("gate"));
    }

    [Fact]
    public void The_api_writes_talk_as_the_web_reads_it()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        Assert.Equal(
            """{"supported":true,"how":"onvif_backchannel","vendorApi":null,"codec":"PCMA","sampleRate":8000}""",
            JsonSerializer.Serialize(TalkFactsModel.Of(TalkFacts.Backchannel("PCMA", 8000)), options));
        Assert.Equal(
            """{"supported":true,"how":"vendor","vendorApi":"dahua","codec":"PCMA","sampleRate":8000}""",
            JsonSerializer.Serialize(TalkFactsModel.Of(TalkFacts.Vendor(TalkProfiles.Builtin().Named("dahua")!)), options));
        Assert.Equal("""{"supported":false}""", JsonSerializer.Serialize(TalkFactsModel.Of(TalkFacts.NotSupported), options));
        Assert.Contains(
            "\"talk\":null",
            JsonSerializer.Serialize(new CameraAudioModel("gate", true, [], null, null, TalkFactsModel.Of(null)), options),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Facts_stored_before_talk_was_checked_read_as_not_checked_and_checked_ones_read_back_whole()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        CameraAudioFacts old = JsonSerializer.Deserialize<CameraAudioFacts>("""{"HasInput":true,"Streams":[],"ReadAt":"2026-10-30T09:00:00+00:00"}""", options)!;
        CameraAudioFacts checkedFacts = old with { Talk = TalkFacts.Vendor(TalkProfiles.Builtin().Named("dahua")!), AudioOutputs = 1 };

        CameraAudioFacts back = JsonSerializer.Deserialize<CameraAudioFacts>(JsonSerializer.Serialize(checkedFacts, options), options)!;

        Assert.Null(old.Talk);
        Assert.Equal(checkedFacts.Talk, back.Talk);
        Assert.Equal(1, back.AudioOutputs);
    }
}
