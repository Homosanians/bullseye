using Bullseye.Control.Onvif;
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

    /// <summary>
    /// The simulator sends a keyframe within 0.6 s of the request; this is that and the way through ffmpeg and the RTSP
    /// server. Counted in the stream's own frames, like every distance here, so a machine that delivers them late does not
    /// stretch it. Only frames already on their way when the request is made count into it.
    /// </summary>
    private static readonly int Soon = Frames(1.5);

    /// <summary>From one keyframe of the camera's own to the next.</summary>
    private static readonly int Gop = Frames(15);

    private readonly HttpClient _http = new() { Timeout = StreamRun.Patient };

    public void Dispose() => _http.Dispose();

    /// <summary>How many frames of these cameras, 25 a second, are that long.</summary>
    private static int Frames(double seconds) => (int)(seconds * 25);

    private async Task<(OnvifClient Client, Uri Media)> LoggedInAsync(int camera, CancellationToken cancellation)
    {
        var client = new OnvifClient(_http, OnvifSim.DeviceService(camera), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(cancellation);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        return (client, await client.GetMediaServiceAsync(cancellation));
    }

    /// <summary>
    /// A stream of the camera, read until its first keyframe; then a request, and the stream again for
    /// <paramref name="watch"/> frames. Everything it returns is a place in the stream, in frames from its start: the
    /// last keyframe before the request, the request, and the keyframes after it.
    /// </summary>
    private async Task<(int Before, int Asked, IReadOnlyList<int> After)> AskAsync(int camera, string token, string path, int watch)
    {
        // The receiver must not give up before this test does. Its watchdog is not what is tested, and one that is shorter than
        // the group ends each session before its first keyframe: the receiver then connects again and again, and misses it for a minute.
        await using StreamRun run = StreamRun.Start(CameraSim.Address(path), silenceTimeout: StreamRun.Patient);
        await run.UntilAsync(stream => stream.Video.Any(frame => frame.Item.IsKeyframe), StreamRun.Patient, $"a first keyframe of {path}");
        int ended = run.EndCount;

        // From here, so that the wait for the keyframe, which has its own limit, takes nothing from the request.
        using var patience = new CancellationTokenSource(StreamRun.Patient);

        // Not right after a keyframe of its own, so that one of its own is not taken for the answer.
        await Task.Delay(TimeSpan.FromSeconds(1), patience.Token);
        (OnvifClient client, Uri media) = await LoggedInAsync(camera, patience.Token);
        int asked = run.VideoCount;
        Assert.True(await client.RequestKeyframeAsync(media, token, patience.Token));
        await run.UntilFramesAsync(asked + watch, $"{watch} of {path} after the request");

        // A keyframe sent while the receiver was between two sessions would be missing here, and nobody would know.
        Assert.True(run.EndCount == ended, $"The session of {path} ended while it was watched.\n{run.Log}");

        int[] keyframes = [.. run.Video.Take(asked + watch).Index().Where(frame => frame.Item.Item.IsKeyframe).Select(frame => frame.Index)];
        return (keyframes.Last(at => at < asked), asked, [.. keyframes.Where(at => at >= asked)]);
    }

    [OnvifSimulatorTheory]
    [InlineData("main", "gop15/main")]
    [InlineData("sub", "gop15/sub")]
    public async Task The_camera_that_honours_the_request_sends_a_keyframe_soon_after_it(string token, string path)
    {
        (int before, int asked, IReadOnlyList<int> after) = await AskAsync(Gop15, token, path, Soon + Frames(0.5));

        int answer = Assert.Single(after);
        Assert.InRange(answer - asked, 0, Soon);

        // And not one of its own: those are 15 s apart.
        Assert.True(answer - before < Gop - Frames(1), $"The keyframe {answer - before} frames after the last one is its own.");
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_ignores_the_request_on_main_sends_no_keyframe_before_its_own_next_one()
    {
        (int before, _, IReadOnlyList<int> after) = await AskAsync(Deaf15, "main", "deaf15/main", Gop);

        // Watched for a whole group, so its own next one is always seen: the only one, and a group after the one before.
        int next = Assert.Single(after);
        Assert.InRange(next - before, Gop - Frames(0.5), Gop + Frames(0.5));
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
