using Bullseye.Control.Onvif;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The simulator's GOP-15 cameras over ONVIF and RTSP: gop15 sends a keyframe soon
/// after it is asked for one (SetSynchronizationPoint), deaf15 says it took the request on main
/// and sends none before its own next keyframe, and refuses it on sub.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class KeyframeRequestTests : IDisposable
{
    /// <summary>Their places after the first ONVIF port, as in tools/CameraSim/compose.yaml.</summary>
    private const int Gop15 = 8;
    private const int Deaf15 = 9;

    /// <summary>The simulator sends a keyframe within 0.6 s of the request; this is that and the way through ffmpeg and the RTSP server.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(1.5);

    private static readonly TimeSpan Gop = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http = new() { Timeout = StreamRun.Patient };

    public void Dispose() => _http.Dispose();

    private async Task<(OnvifClient Client, Uri Media)> LoggedInAsync(int camera, CancellationToken cancellation)
    {
        var client = new OnvifClient(_http, OnvifSim.DeviceService(camera), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(cancellation);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        return (client, await client.GetMediaServiceAsync(cancellation));
    }

    /// <summary>A stream of the camera, read until its first keyframe; then a request, and when the keyframes after it came.</summary>
    private async Task<(IReadOnlyList<MediaTime> Before, MediaTime Asked, IReadOnlyList<MediaTime> After)> AskAsync(int camera, string token, string path, TimeSpan watch)
    {
        // The default, as a real camera like this one gets: longer than the group, so the session lives to its first keyframe.
        await using StreamRun run = StreamRun.Start(CameraSim.Address(path), silenceTimeout: RtspStreamOptions.DefaultSilenceTimeout);
        await run.UntilAsync(stream => stream.Video.Any(frame => frame.Item.IsKeyframe), StreamRun.Patient, $"a first keyframe of {path}");

        // From here, so that the wait for the keyframe, which has its own limit, takes nothing from the request.
        using var patience = new CancellationTokenSource(StreamRun.Patient);

        // Not right after a keyframe of its own, so that one of its own is not taken for the answer.
        await Task.Delay(TimeSpan.FromSeconds(1), patience.Token);
        (OnvifClient client, Uri media) = await LoggedInAsync(camera, patience.Token);
        MediaTime asked = run.Clock.Now;
        Assert.True(await client.RequestKeyframeAsync(media, token, patience.Token));
        await Task.Delay(watch, patience.Token);

        // A keyframe sent while the receiver was between two sessions would be missing here, and nobody would know.
        Assert.True(run.EndCount == 0, $"{run.EndCount} session(s) of {path} ended while it was watched.\n{run.Log}");

        MediaTime[] keyframes = [.. run.Video.Where(frame => frame.Item.IsKeyframe).Select(frame => frame.At)];
        return ([.. keyframes.Where(at => at < asked)], asked, [.. keyframes.Where(at => at >= asked)]);
    }

    [OnvifSimulatorTheory]
    [InlineData("main", "gop15/main")]
    [InlineData("sub", "gop15/sub")]
    public async Task The_camera_that_honours_the_request_sends_a_keyframe_soon_after_it(string token, string path)
    {
        (IReadOnlyList<MediaTime> before, MediaTime asked, IReadOnlyList<MediaTime> after) = await AskAsync(Gop15, token, path, Soon + TimeSpan.FromSeconds(0.5));

        Assert.NotEmpty(before);
        MediaTime answer = Assert.Single(after);
        Assert.InRange(answer.Since(asked), TimeSpan.Zero, Soon);

        // And not one of its own: those are 15 s apart.
        Assert.True(answer.Since(before[^1]) < Gop - TimeSpan.FromSeconds(1), $"The keyframe {answer.Since(before[^1]).TotalSeconds:F2} s after the last one is its own.");
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_ignores_the_request_on_main_sends_no_keyframe_before_its_own_next_one()
    {
        (IReadOnlyList<MediaTime> before, _, IReadOnlyList<MediaTime> after) = await AskAsync(Deaf15, "main", "deaf15/main", TimeSpan.FromSeconds(2.5));

        // One of its own may fall in the watch: it is a whole group after the one before.
        Assert.All(after, at => Assert.InRange(at.Since(before[^1]), Gop - TimeSpan.FromSeconds(0.5), Gop + TimeSpan.FromSeconds(0.5)));
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_refuses_the_request_on_sub_answers_with_a_fault()
    {
        using var patience = new CancellationTokenSource(StreamRun.Patient);
        (OnvifClient client, Uri media) = await LoggedInAsync(Deaf15, patience.Token);

        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => client.SetSynchronizationPointAsync(media, "sub", media2: false, patience.Token));

        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.False(refused.IsLoginRefused);
    }
}
