using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>
/// Opening a camera's PTZ (PTZ round 2 review: on a camera that takes a second and a half a request, the first press waited for five requests in a row).
/// What does not depend on another answer is asked at once.
/// </summary>
public class PtzOpeningTests
{
    /// <summary>A simulated camera behind a handler that counts the requests in flight together and in all.</summary>
    private sealed class Counting(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int _inFlight;
        private int _most;
        private int _all;

        public int Most => Volatile.Read(ref _most);

        public int All => Volatile.Read(ref _all);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int now = Interlocked.Increment(ref _inFlight);
            Interlocked.Increment(ref _all);
            int most;
            while ((most = Volatile.Read(ref _most)) < now && Interlocked.CompareExchange(ref _most, now, most) != most)
            {
            }

            try
            {
                // Long enough for the requests asked together to overlap.
                await Task.Delay(100, cancellationToken);
                return await base.SendAsync(request, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    [Fact]
    public async Task The_services_and_then_the_profiles_and_nodes_are_asked_together_and_the_same_ptz_is_found()
    {
        var counting = new Counting(new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.PtzFull, TimeProvider.System)));
        var client = new OnvifClient(new HttpClient(counting), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");
        int beforeOpening = counting.All;

        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;

        Assert.Equal("main", ptz.ProfileToken);
        Assert.NotNull(ptz.Node.ContinuousPan);
        Assert.Equal(4, counting.All - beforeOpening);
        Assert.Equal(2, counting.Most);
    }

    [Fact]
    public async Task A_camera_without_a_ptz_service_has_no_ptz_whatever_its_media_service_says()
    {
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, TimeProvider.System))), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");

        Assert.Null(await client.OpenPtzAsync("main", CancellationToken.None));
    }
}
