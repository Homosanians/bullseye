using System.Text;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Keyframe requests to cameras when a picture hands over to a stream (Task 49), against the
/// simulated cameras: how often a stream is asked, and when a camera is not asked again.
/// </summary>
public sealed class KeyframeRequestsTests : IAsyncDisposable
{
    private readonly List<string> _asked = [];
    private ControlHostFixture? _host;
    private KeyframeRequests? _requests;
    private SimulatedCameraHandler? _last;

    public async ValueTask DisposeAsync()
    {
        _requests?.Dispose();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    /// <summary>A control host with one camera, "gate", that is <paramref name="camera"/> of the simulator.</summary>
    private async Task<KeyframeRequests> StartAsync(SimulatedCamera camera, string password = "sim-password", bool onvif = true, bool unreachable = false, Func<string, string, double?>? gop = null, HttpMessageHandler? handler = null, Uri? deviceService = null, List<Uri>? seen = null)
    {
        _host = await ControlHostFixture.StartAsync();
        CameraStore cameras = _host.Services.GetRequiredService<CameraStore>();
        cameras.Add(
            new CameraRecord("gate", "Gate", "CameraSim", camera.Model, "192.0.2.10", onvif ? deviceService ?? new Uri("http://192.0.2.10:8589/onvif/device_service") : null, onvif ? "main" : null, onvif ? "sub" : null, _host.Time.GetUtcNow()),
            new CameraSecret("viewer", password, new Uri("rtsp://192.0.2.10:8554/gop15/main"), new Uri("rtsp://192.0.2.10:8554/gop15/sub")));
        var responder = new OnvifResponder(camera, TimeProvider.System) { KeyframeAsked = profile => _asked.Add(profile.RtspPath) };
        _requests = new KeyframeRequests(
            cameras,
            _ => handler ?? Recorded(_last = new SimulatedCameraHandler(responder) { Unreachable = unreachable }, seen),
            _host.Time,
            NullLoggerFactory.Instance,
            gopSeconds: gop);
        return _requests;
    }

    private void Advance(double seconds) => _host!.Time.Advance(TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task A_stream_is_asked_at_most_every_two_seconds_and_a_viewer_within_a_second_waits_for_the_same_keyframe()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15);

        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        Assert.True(requests.Ask("gate", "main"));
        Advance(1.5);
        Assert.False(requests.Ask("gate", "main"));
        Assert.True(requests.Ask("gate", "sub"));
        await requests.Pending;
        Advance(1);
        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;

        Assert.Equal(["gop15/main", "gop15/sub", "gop15/main"], _asked);
    }

    [Fact]
    public async Task A_stream_whose_camera_refuses_the_request_is_not_asked_again_and_its_other_stream_still_is()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Deaf15);

        Assert.True(requests.Ask("gate", "sub"));
        await requests.Pending;
        Advance(3);

        Assert.False(requests.Ask("gate", "sub"));
        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        int sent = _last!.Requests;
        Advance(3);
        Assert.False(requests.Ask("gate", "sub"));
        Assert.Equal(sent, _last.Requests);
    }

    [Fact]
    public async Task A_stream_found_twice_in_a_row_without_its_keyframe_after_the_camera_took_the_request_is_not_asked_again()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Deaf15);

        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        requests.Heard("gate", "main", KeyframeHeard.Missed);
        Advance(3);
        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        requests.Heard("gate", "main", KeyframeHeard.Missed);
        Advance(3);

        Assert.False(requests.Ask("gate", "main"));
    }

    [Fact]
    public async Task A_keyframe_that_came_forgives_a_miss_before_it()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15);

        foreach (KeyframeHeard heard in (KeyframeHeard[])[KeyframeHeard.Missed, KeyframeHeard.Fresh, KeyframeHeard.Missed])
        {
            Assert.True(requests.Ask("gate", "main"));
            await requests.Pending;
            requests.Heard("gate", "main", heard);
            Advance(3);
        }

        Assert.True(requests.Ask("gate", "main"));
    }

    [Fact]
    public async Task A_camera_that_does_not_answer_is_given_up_after_three_requests_and_its_misses_are_not_held_against_it()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15, unreachable: true);

        for (int i = 0; i < KeyframeRequests.UnreachableBeforeOff; i++)
        {
            Assert.True(requests.Ask("gate", "main"));
            await requests.Pending;
            requests.Heard("gate", "main", KeyframeHeard.Missed);
            Advance(3);
        }

        Assert.False(requests.Ask("gate", "main"));
    }

    [Fact]
    public async Task A_camera_that_refuses_the_login_is_not_asked_again_on_any_stream()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15, password: "not-the-password");

        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        Advance(3);

        Assert.False(requests.Ask("gate", "main"));
        Assert.False(requests.Ask("gate", "sub"));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_camera_added_by_its_stream_addresses_is_never_asked()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15, onvif: false);

        Assert.False(requests.Ask("gate", "main"));
        Assert.False(requests.Ask("nobody", "main"));
        Assert.Null(_last);
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(2.9, false)]
    [InlineData(3.0, true)]
    [InlineData(15.0, true)]
    public async Task A_stream_is_asked_only_when_its_measured_group_of_pictures_is_worth_a_wait(double gop, bool asked)
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15, gop: (_, _) => gop);

        Assert.Equal(asked, requests.Ask("gate", "main"));
        await requests.Pending;

        Assert.Equal(asked ? 1 : 0, _asked.Count);
    }

    [Fact]
    public async Task A_stream_whose_group_of_pictures_is_not_measured_yet_is_asked()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15, gop: (_, _) => null);

        Assert.True(requests.Ask("gate", "main"));
    }

    [Fact]
    public async Task Two_viewers_that_wait_for_one_request_are_one_miss()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Deaf15);

        Assert.True(requests.Ask("gate", "main", out long first));
        Assert.True(requests.Ask("gate", "main", out long second));
        await requests.Pending;
        requests.Heard("gate", "main", KeyframeHeard.Missed, first);
        requests.Heard("gate", "main", KeyframeHeard.Missed, second);
        Advance(3);

        Assert.Equal(first, second);
        Assert.True(requests.Ask("gate", "main", out long third));
        await requests.Pending;
        requests.Heard("gate", "main", KeyframeHeard.Missed, third);
        Advance(3);
        Assert.False(requests.Ask("gate", "main"));
    }

    [Fact]
    public async Task A_stream_that_was_turned_off_is_asked_again_after_half_an_hour()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Deaf15);
        Assert.True(requests.Ask("gate", "sub"));
        await requests.Pending;

        Advance(60);
        Assert.False(requests.Ask("gate", "sub"));
        Advance(KeyframeRequests.OffFor.TotalSeconds);

        Assert.True(requests.Ask("gate", "sub"));
    }

    [Fact]
    public async Task A_camera_turned_off_for_its_login_is_asked_again_once_its_login_is_replaced()
    {
        KeyframeRequests requests = await StartAsync(SimulatedCamera.Gop15, password: "not-the-password");
        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        Advance(3);
        Assert.False(requests.Ask("gate", "main"));

        _host!.Services.GetRequiredService<CameraStore>().ReplaceSecret("gate", new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10:8554/gop15/main"), new Uri("rtsp://192.0.2.10:8554/gop15/sub")));

        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;
        Assert.Equal(["gop15/main"], _asked);
    }

    [Fact]
    public async Task A_certificate_that_is_refused_is_never_counted_as_unsupported()
    {
        KeyframeRequests requests = await StartAsync(
            SimulatedCamera.Gop15,
            handler: new FailingHandler(() => new HttpRequestException(HttpRequestError.SecureConnectionError, "refused")));

        for (int i = 0; i < KeyframeRequests.UnreachableBeforeOff + 3; i++)
        {
            Assert.True(requests.Ask("gate", "main"));
            await requests.Pending;
            Advance(3);
        }

        Assert.True(requests.Ask("gate", "main"));
    }

    [Fact]
    public async Task A_pinned_https_camera_that_names_plain_http_is_asked_only_over_https_on_its_own_host_and_port()
    {
        var seen = new List<Uri>();
        KeyframeRequests requests = await StartAsync(
            SimulatedCamera.Elsewhere,
            deviceService: new Uri("https://192.0.2.10:8443/onvif/device_service"),
            seen: seen);

        Assert.True(requests.Ask("gate", "main"));
        await requests.Pending;

        Assert.NotEmpty(seen);
        Assert.All(seen, uri => Assert.Equal(("https", "192.0.2.10", 8443), (uri.Scheme, uri.Host, uri.Port)));
        Assert.NotEmpty(_asked);
    }
    [Fact]
    public async Task A_request_that_fails_in_a_way_nobody_foresaw_leaves_the_state_free_and_counts_as_no_answer()
    {
        KeyframeRequests requests = await StartAsync(
            SimulatedCamera.Gop15,
            handler: new FailingHandler(() => new ObjectDisposedException("client")));

        for (int i = 0; i < KeyframeRequests.UnreachableBeforeOff; i++)
        {
            Assert.True(requests.Ask("gate", "main"));
            await requests.Pending;
            Advance(3);
        }

        Assert.False(requests.Ask("gate", "main"));
    }

    private static HttpMessageHandler Recorded(SimulatedCameraHandler inner, List<Uri>? seen) =>
        seen is null ? inner : new RecordingHandler(seen) { InnerHandler = inner };

    private sealed class RecordingHandler(List<Uri> seen) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add(request.RequestUri!);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class FailingHandler(Func<Exception> fail) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw fail();
    }


    [Theory]
    [InlineData("{\"type\":\"init\",\"codec\":\"avc1.64001F\",\"keyframe\":\"fresh\"}", KeyframeHeard.Fresh)]
    [InlineData("{\"type\":\"init\",\"keyframe\":\"missed\"}", KeyframeHeard.Missed)]
    [InlineData("{\"type\":\"init\",\"backlogMs\":1200}", null)]
    [InlineData("{\"keyframe\":7}", null)]
    [InlineData("not json", null)]
    [InlineData("[]", null)]
    public void The_media_cores_description_says_whether_the_keyframe_came(string description, KeyframeHeard? heard)
    {
        Assert.Equal(heard, KeyframeRequests.ReadDescription(Encoding.UTF8.GetBytes(description)));
    }
}
