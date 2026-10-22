using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The real ONVIF client against the simulator's tuning cameras, over HTTP (Task 58): a set and its read-back,
/// a camera that holds a frame rate down without saying so, and one that lists a resolution and refuses it.
/// The simulated RTSP stream itself does not change with the encoder (its clips are fixed), so what these
/// check is the ONVIF round trip; the media core is not asked to restart anything by the tests below.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class StreamTuneSimulatorTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http = new() { Timeout = Patience };

    public void Dispose() => _http.Dispose();

    private async Task<StreamConfig> ConfigAsync(Uri deviceService, CancellationToken cancellation)
    {
        var client = new OnvifClient(_http, deviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(cancellation);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        Uri? first = await client.FindMediaServiceAsync(cancellation);
        Uri? second = await client.GetMedia2ServiceAsync(cancellation);
        return new StreamConfig(client, first ?? second ?? deviceService, second);
    }

    [OnvifSimulatorFact]
    public async Task A_frame_rate_and_a_bitrate_are_set_and_read_back_as_asked()
    {
        using var patience = new CancellationTokenSource(Patience);
        StreamConfig config = await ConfigAsync(OnvifSim.ClampDeviceService, patience.Token);
        EncoderSettings before = await config.GetCurrentAsync("sub", patience.Token);
        var wanted = new EncoderSettings(FrameRate: 10, BitrateKbps: 1500);

        EncoderSettings after = (await config.ApplyAsync("sub", wanted, patience.Token))!;

        Assert.Empty(EncoderXml.Differences(wanted, after));
        Assert.Equal((10d, 1500), (after.FrameRate, after.BitrateKbps));
        Assert.Equal(await config.GetCurrentAsync("sub", patience.Token), after);
        // The picture size and the codec were not touched.
        Assert.Equal((before.Encoding, before.Width, before.Height), (after.Encoding, after.Width, after.Height));
    }

    [OnvifSimulatorFact]
    public async Task A_stream_restarts_for_a_change_of_frame_rate_and_not_for_a_change_of_bitrate()
    {
        using var patience = new CancellationTokenSource(Patience);
        StreamConfig config = await ConfigAsync(OnvifSim.ClampDeviceService, patience.Token);
        await config.ApplyAsync("sub", new EncoderSettings(FrameRate: 12, BitrateKbps: 1000), patience.Token);
        EncoderSettings before = await config.GetCurrentAsync("sub", patience.Token);

        EncoderSettings bitrateOnly = (await config.ApplyAsync("sub", new EncoderSettings(BitrateKbps: 1200), patience.Token))!;
        EncoderSettings frameRate = (await config.ApplyAsync("sub", new EncoderSettings(FrameRate: 8), patience.Token))!;

        Assert.False(EncoderXml.NeedsRestart(before, bitrateOnly));
        Assert.True(EncoderXml.NeedsRestart(bitrateOnly, frameRate));
    }

    [OnvifSimulatorFact]
    public async Task A_camera_that_holds_the_frame_rate_down_shows_it_in_the_read_back()
    {
        using var patience = new CancellationTokenSource(Patience);
        StreamConfig config = await ConfigAsync(OnvifSim.ClampDeviceService, patience.Token);
        EncoderCapabilities offered = await config.GetOptionsAsync("main", patience.Token);
        var wanted = new EncoderSettings(FrameRate: 25);

        EncoderSettings after = (await config.ApplyAsync("main", wanted, patience.Token))!;

        Assert.True(offered.Codecs[0].TakesFrameRate(25));
        Assert.Equal(15, after.FrameRate);
        Assert.Equal(new EncoderDifference("frameRate", "25", "15"), Assert.Single(EncoderXml.Differences(wanted, after)));
    }

    [OnvifSimulatorFact]
    public async Task A_resolution_the_camera_lists_and_refuses_is_a_fault_and_leaves_the_stream_as_it_was()
    {
        using var patience = new CancellationTokenSource(Patience);
        StreamConfig config = await ConfigAsync(OnvifSim.PickyDeviceService, patience.Token);
        EncoderCapabilities offered = await config.GetOptionsAsync("main", patience.Token);
        EncoderSettings before = await config.GetCurrentAsync("main", patience.Token);

        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(
            () => config.ApplyAsync("main", new EncoderSettings(Width: 2560, Height: 1440), patience.Token));

        Assert.Contains(new Resolution(2560, 1440), offered.Codecs[0].Resolutions);
        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.Equal(before, await config.GetCurrentAsync("main", patience.Token));
    }
}
