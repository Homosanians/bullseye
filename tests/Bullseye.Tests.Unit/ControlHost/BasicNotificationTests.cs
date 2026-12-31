using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Delivery;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Camera events by ONVIF Basic Notification: the one route a camera's network reaches without a session. The id, the sender
/// check, the size limit and the identical refusals are each pinned here, against the real host with a fake camera, and once end to end
/// over real sockets with the simulator's camera that has no PullPoint.
/// </summary>
public sealed class BasicNotificationTests
{
    private const string CameraId = "gate";
    private const string MotionTopic = "tns1:RuleEngine/CellMotionDetector/Motion";
    private static readonly IPAddress CameraAddress = IPAddress.Parse("192.0.2.10");
    private static readonly IPAddress Box = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress Stranger = IPAddress.Parse("192.0.2.99");

    [Fact]
    public async Task A_notification_from_the_camera_it_was_made_for_becomes_an_event()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();

        using HttpResponseMessage answer = await rig.PostAsync(consumer.AbsolutePath, Motion(true), CameraAddress);
        await Rig.UntilAsync(() => rig.Host.Events.List(new EventQuery(null, null, null, null, null, null, 10)).Count == 1);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("application/soap+xml", answer.Content.Headers.ContentType?.MediaType);
        string body = await answer.Content.ReadAsStringAsync();
        Assert.Contains("Envelope", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Bullseye", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new Uri($"http://{Box}:8080/api/v1/camera-events/{consumer.Segments[^1]}"), consumer);
        BoxEvent motion = Assert.Single(rig.Host.Events.List(new EventQuery(null, null, null, null, null, null, 10)));
        Assert.Equal((CameraEventSources.ProfileT, CameraEventKinds.Motion, CameraId), (motion.Source, motion.Kind, motion.CameraId));
        Assert.Equal(("basic", "receiving"), (rig.Paths.Find(CameraId)!.Path, rig.Paths.Find(CameraId)!.State));
    }

    [Fact]
    public async Task A_notification_from_another_address_is_refused_with_the_same_answer_as_an_unknown_id()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();

        Answer stranger = await rig.AnswerAsync(consumer.AbsolutePath, Motion(true), Stranger);
        Answer unknown = await rig.AnswerAsync("/api/v1/camera-events/" + NewId(), Motion(true), CameraAddress);

        Assert.Equal(HttpStatusCode.NotFound, stranger.Status);
        Assert.Equal(unknown, stranger);
        Assert.Empty(rig.Host.Events.List(new EventQuery(null, null, null, null, null, null, 10)));
        Assert.Equal("checking", rig.Paths.Find(CameraId)!.State);
    }

    [Fact]
    public async Task An_unknown_id_an_expired_id_and_a_wrong_sender_get_identical_answers()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();
        BasicNotificationSubscriptions registry = rig.Host.Services.GetRequiredService<BasicNotificationSubscriptions>();
        BasicNotificationSubscription ended = registry.Register("yard", CameraAddress);
        string endedPath = ended.ConsumerAt(Box, 8080).AbsolutePath;
        ended.Dispose();

        Answer unknown = await rig.AnswerAsync("/api/v1/camera-events/" + NewId(), Motion(true), CameraAddress);
        Answer expired = await rig.AnswerAsync(endedPath, Motion(true), CameraAddress);
        Answer wrongSender = await rig.AnswerAsync(consumer.AbsolutePath, Motion(true), Stranger);
        Answer shortId = await rig.AnswerAsync("/api/v1/camera-events/abc", Motion(true), CameraAddress);

        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Empty(unknown.Body);
        Assert.Equal(unknown, expired);
        Assert.Equal(unknown, wrongSender);
        Assert.Equal(unknown, shortId);
    }

    [Fact]
    public async Task A_body_over_64_KB_is_refused_before_it_is_read_in_full()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();
        const int Size = 4 * 1024 * 1024;

        // Said in Content-Length: refused before a byte is read.
        var declared = new CountingStream(Size);
        using var known = new StreamContent(declared);
        known.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/soap+xml");
        known.Headers.ContentLength = Size;
        using HttpResponseMessage byLength = await rig.SendAsync(consumer.AbsolutePath, known, CameraAddress);

        // Chunked, with no length: refused once it passes the limit, long before its end.
        var chunked = new CountingStream(Size);
        using var unknown = new StreamContent(chunked);
        unknown.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/soap+xml");
        using HttpResponseMessage byReading = await rig.SendAsync(consumer.AbsolutePath, unknown, CameraAddress);

        // Exactly the limit is taken; one byte over it is not.
        using HttpResponseMessage atLimit = await rig.PostAsync(consumer.AbsolutePath, Padded(Motion(true), BasicNotificationSubscriptions.MaxBody), CameraAddress);
        using HttpResponseMessage overLimit = await rig.PostAsync(consumer.AbsolutePath, Padded(Motion(true), BasicNotificationSubscriptions.MaxBody + 1), CameraAddress);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, byLength.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, byReading.StatusCode);
        Assert.InRange(chunked.Taken, 0, Size / 4);
        Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, overLimit.StatusCode);
    }

    [Fact]
    public async Task A_body_that_is_not_soap_or_xml_is_refused_with_415()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();

        using var json = new StringContent("{}", Encoding.UTF8, "application/json");
        using HttpResponseMessage asJson = await rig.SendAsync(consumer.AbsolutePath, json, CameraAddress);
        using var none = new ByteArrayContent(Encoding.UTF8.GetBytes(Motion(true)));
        using HttpResponseMessage untyped = await rig.SendAsync(consumer.AbsolutePath, none, CameraAddress);
        using var xml = new StringContent(Motion(true), Encoding.UTF8, "text/xml");
        using HttpResponseMessage asXml = await rig.SendAsync(consumer.AbsolutePath, xml, CameraAddress);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, asJson.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, untyped.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asXml.StatusCode);
    }

    [Fact]
    public async Task The_id_is_not_in_any_log_line_or_answer()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();
        string id = consumer.Segments[^1];

        List<string> answers = [];
        foreach ((string body, IPAddress from) in new[] { (Motion(true), CameraAddress), (Motion(true), Stranger), (Padded(Motion(false), BasicNotificationSubscriptions.MaxBody + 1), CameraAddress), ("<not xml", CameraAddress) })
        {
            using HttpResponseMessage answer = await rig.PostAsync(consumer.AbsolutePath, body, from);
            answers.Add(answer.StatusCode + " " + string.Join(";", answer.Headers.Concat(answer.Content.Headers).Select(header => header.Key + "=" + string.Join(",", header.Value))) + " " + await answer.Content.ReadAsStringAsync());
        }

        // A request that says it came from a page elsewhere is refused by the cross-site check, which names the path it was sent to.
        using var crossSite = new HttpRequestMessage(HttpMethod.Post, consumer.AbsolutePath) { Content = new StringContent(Motion(true), Encoding.UTF8, "application/soap+xml") };
        crossSite.Headers.Add("Origin", "http://198.51.100.20");
        using HttpResponseMessage refused = await rig.Host.NewBrowser(CameraAddress).SendAsync(crossSite);
        answers.Add(await refused.Content.ReadAsStringAsync());

        await Rig.UntilAsync(() => rig.Host.Events.List(new EventQuery(null, null, null, null, null, null, 10)).Count == 1);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        // Every line the box writes: its own at any level, and the framework's from Warning up (ControlApp holds "Microsoft" there, and nothing
        // changes it; the framework's request lines below it name the path). The test's logger takes every level of everything.
        Assert.DoesNotContain(
            rig.Host.Logs.Lines.Where(line => !line.Category.StartsWith("Microsoft", StringComparison.Ordinal) || line.Level >= Microsoft.Extensions.Logging.LogLevel.Warning),
            line => line.ToString().Contains(id, StringComparison.Ordinal));
        Assert.All(answers, answer => Assert.DoesNotContain(id, answer, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_route_is_the_only_open_route_that_takes_a_camera_and_AccessTests_lists_it_with_its_reason()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        RouteEndpoint[] open =
        [
            .. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.Metadata.GetMetadata<Access.OpenRouteMetadata>() is not null),
        ];

        // The other open routes are a person's: a sign-in, the first setup, an invite, a share link, the container's health check, the local CA a phone installs or a program is given,
        // the UI text catalogs the sign-in form reads.
        string[] people = ["api/v1/session", "api/v1/setup", "api/v1/health/", "api/v1/invites/", "api/v1/shared", "api/v1/network/ca.crt", "api/v1/network/ca.pem", "api/v1/i18n/"];
        RouteEndpoint camera = Assert.Single(open, endpoint => !people.Any(prefix => (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/').StartsWith(prefix, StringComparison.Ordinal)));
        Assert.Equal("api/v1/camera-events/{subscriptionId}", camera.RoutePattern.RawText!.TrimStart('/'));
        Assert.Equal(["POST"], camera.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);

        string accessTests = await File.ReadAllTextAsync(Path.Combine(RepoRoot(), "tests", "Bullseye.Tests.Unit", "ControlHost", "AccessTests.cs"));
        Assert.Contains("\"POST api/v1/camera-events/{subscriptionId}\",", accessTests, StringComparison.Ordinal);
        Assert.Contains("<c>POST camera-events/{subscriptionId}</c>", accessTests, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Basic_notification_is_unavailable_when_the_box_does_not_listen_on_http_and_the_path_says_why()
    {
        // The fixture binds nothing (Listen is off), as a box behind a proxy takes nothing from the LAN on its plain port.
        await using Rig rig = await Rig.StartAsync(listensOnHttp: false);

        rig.Watch.Pass();
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { Path: "none" });

        CameraEventPathModel path = rig.Paths.Find(CameraId)!;
        Assert.Equal(("none", "none"), (path.Path, path.State));
        Assert.Contains("needs the server to listen on HTTP", path.Reason, StringComparison.Ordinal);
        Assert.Equal(0, rig.Camera.BasicSubscribes);
    }

    [Fact]
    public async Task When_the_box_cannot_be_reached_from_the_camera_it_is_blocked_with_the_reason_never_none()
    {
        // No address of the box on the camera's network: nothing is asked of the camera.
        await using (Rig lost = await Rig.StartAsync(route: null))
        {
            lost.Watch.Pass();
            await Rig.UntilAsync(() => lost.Paths.Find(CameraId) is { Path: null, State: "blocked" });
            Assert.Contains("needs the server reachable from the camera", lost.Paths.Find(CameraId)!.Reason, StringComparison.Ordinal);
            Assert.Equal(0, lost.Camera.BasicSubscribes);
        }

        // A subscription the camera took, and no first notification within two minutes of the synchronization point: the camera cannot
        // reach the box (a bridged container's own address, say). The subscription is let go, and its id with it.
        await using Rig silent = await Rig.StartAsync();
        Uri consumer = await silent.SubscribedAsync();
        await silent.AdvanceUntilAsync(() => silent.Paths.Find(CameraId) is { Path: null, State: "blocked" }, TimeSpan.FromMinutes(3));

        Assert.Contains("needs the server reachable from the camera", silent.Paths.Find(CameraId)!.Reason, StringComparison.Ordinal);
        Assert.Equal(1, silent.Camera.Syncs);
        await Rig.UntilAsync(() => silent.Camera.Unsubscribes == 1);
        using HttpResponseMessage late = await silent.PostAsync(consumer.AbsolutePath, Motion(true), CameraAddress);
        Assert.Equal(HttpStatusCode.NotFound, late.StatusCode);
    }

    [Fact]
    public async Task A_basic_subscription_is_renewed_at_half_its_termination_time()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri consumer = await rig.SubscribedAsync();
        using HttpResponseMessage first = await rig.PostAsync(consumer.AbsolutePath, Motion(true), CameraAddress);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId)?.State == "receiving");
        TimeSpan termination = rig.Host.Services.GetRequiredService<CameraEventOptions>().Termination;

        await rig.AdvanceAsync(termination / 2 - TimeSpan.FromSeconds(5));
        Assert.Equal(0, rig.Camera.Renews);
        await rig.AdvanceUntilAsync(() => rig.Camera.Renews == 1, TimeSpan.FromSeconds(10));

        Assert.Equal(termination, rig.Camera.RenewedFor);
    }

    [Fact]
    public async Task A_camera_that_had_pull_point_working_and_is_refused_once_tries_pull_point_again_and_not_basic()
    {
        await using Rig rig = await Rig.StartAsync();
        rig.Camera.OffersPullPoint = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { Path: "pullpoint", State: "receiving" });

        // The subscription breaks, and the camera has no room for a new one for now.
        rig.Camera.OffersPullPoint = false;
        rig.Camera.BreakPull = true;
        await rig.AdvanceUntilAsync(() => rig.Paths.Find(CameraId)?.State == "failing", TimeSpan.FromSeconds(5));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("pullpoint", "failing"), (rig.Paths.Find(CameraId)!.Path, rig.Paths.Find(CameraId)!.State));
        Assert.Equal(0, rig.Camera.BasicSubscribes);

        rig.Camera.OffersPullPoint = true;
        await rig.AdvanceUntilAsync(() => rig.Paths.Find(CameraId)?.State == "receiving", TimeSpan.FromSeconds(60));
        Assert.Equal(2, rig.Camera.PullPointSubscribes);
        Assert.Equal(0, rig.Camera.BasicSubscribes);
    }

    [Fact]
    public async Task A_basic_subscription_whose_renewal_fails_is_made_again_with_a_new_id()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri old = await rig.SubscribedAsync();
        using HttpResponseMessage first = await rig.PostAsync(old.AbsolutePath, Motion(true), CameraAddress);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId)?.State == "receiving");

        rig.Camera.RenewFails = true;
        await rig.AdvanceUntilAsync(() => rig.Paths.Find(CameraId)?.State == "failing", TimeSpan.FromSeconds(90));
        rig.Camera.RenewFails = false;
        await rig.AdvanceUntilAsync(() => rig.Camera.BasicSubscribes == 2 && rig.Camera.Syncs == 2, TimeSpan.FromSeconds(60));
        Uri renewed = rig.Camera.Consumers[1];

        using HttpResponseMessage byOld = await rig.PostAsync(old.AbsolutePath, Motion(false), CameraAddress);
        using HttpResponseMessage byNew = await rig.PostAsync(renewed.AbsolutePath, Motion(false), CameraAddress);
        Assert.NotEqual(old, renewed);
        Assert.Equal(HttpStatusCode.NotFound, byOld.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byNew.StatusCode);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { Path: "basic", State: "receiving" });
    }

    [Fact]
    public async Task A_camera_that_has_worked_by_basic_notification_is_failing_and_retried_never_none()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri first = await rig.SubscribedAsync();
        using HttpResponseMessage posted = await rig.PostAsync(first.AbsolutePath, Motion(true), CameraAddress);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId)?.State == "receiving");

        // The box loses its route to the camera: found at the next renewal, and a failure, not "no events".
        rig.Camera.Route = null;
        await rig.AdvanceUntilAsync(() => rig.Paths.Find(CameraId)?.State == "failing", TimeSpan.FromSeconds(90));
        Assert.Equal(("basic", CameraEventPaths.BasicNeedsReachReason), (rig.Paths.Find(CameraId)!.Path, rig.Paths.Find(CameraId)!.Reason));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(("basic", "failing"), (rig.Paths.Find(CameraId)!.Path, rig.Paths.Find(CameraId)!.State));

        // The route is back, and the new subscription hears nothing in its first window: still failing and retried, never none.
        rig.Camera.Route = new CameraRoute(CameraAddress, Box);
        await rig.AdvanceUntilAsync(() => rig.Camera.BasicSubscribes == 2, TimeSpan.FromSeconds(60));
        await rig.AdvanceUntilAsync(() => rig.Camera.BasicSubscribes == 3, TimeSpan.FromMinutes(4));
        Assert.Equal(("basic", "failing"), (rig.Paths.Find(CameraId)!.Path, rig.Paths.Find(CameraId)!.State));

        // A post to the subscription in hand: receiving again.
        await Rig.UntilAsync(() => rig.Camera.Syncs >= 3);
        using HttpResponseMessage again = await rig.PostAsync(rig.Camera.Consumers[^1].AbsolutePath, Motion(false), CameraAddress);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { Path: "basic", State: "receiving" });
    }

    [Fact]
    public async Task When_the_boxs_address_for_the_camera_changes_the_next_renewal_subscribes_again_with_the_new_address_and_a_new_id()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri old = await rig.SubscribedAsync();
        using HttpResponseMessage posted = await rig.PostAsync(old.AbsolutePath, Motion(true), CameraAddress);
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId)?.State == "receiving");

        IPAddress moved = IPAddress.Parse("192.0.2.2");
        rig.Camera.Route = new CameraRoute(CameraAddress, moved);
        await rig.AdvanceUntilAsync(() => rig.Camera.BasicSubscribes == 2, TimeSpan.FromSeconds(90));
        Uri renewed = rig.Camera.Consumers[1];
        await Rig.UntilAsync(() => rig.Camera.Unsubscribes == 1);

        using HttpResponseMessage byOld = await rig.PostAsync(old.AbsolutePath, Motion(false), CameraAddress);
        using HttpResponseMessage byNew = await rig.PostAsync(renewed.AbsolutePath, Motion(false), CameraAddress);
        Assert.Equal(moved.ToString(), renewed.Host);
        Assert.NotEqual(old.Segments[^1], renewed.Segments[^1]);
        Assert.Equal(0, rig.Camera.Renews);
        Assert.Equal(HttpStatusCode.NotFound, byOld.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byNew.StatusCode);
    }

    [Fact]
    public async Task Behind_a_reverse_proxy_basic_notification_is_not_offered_and_the_path_says_so()
    {
        await using Rig rig = await Rig.StartAsync(listensOnHttp: false, behindProxy: true);

        rig.Watch.Pass();
        await Rig.UntilAsync(() => rig.Paths.Find(CameraId) is { Path: "none" });

        Assert.Equal(CameraEventPaths.BasicBehindProxyReason, rig.Paths.Find(CameraId)!.Reason);
        Assert.DoesNotContain("listen on HTTP", rig.Paths.Find(CameraId)!.Reason, StringComparison.Ordinal);
        Assert.Equal(0, rig.Camera.BasicSubscribes);
    }

    [Fact]
    public async Task A_new_subscription_gets_a_new_id_and_the_old_one_stops_working()
    {
        await using Rig rig = await Rig.StartAsync();
        Uri old = await rig.SubscribedAsync();

        // The loop ends (as when the camera's settings change) and the next pass subscribes again.
        await rig.Watch.StopLoopsAsync();
        await Rig.UntilAsync(() => rig.Camera.Unsubscribes == 1);
        rig.Watch.Pass();
        Uri renewed = await rig.SubscribedAsync(count: 2);

        using HttpResponseMessage byOld = await rig.PostAsync(old.AbsolutePath, Motion(true), CameraAddress);
        using HttpResponseMessage byNew = await rig.PostAsync(renewed.AbsolutePath, Motion(true), CameraAddress);

        Assert.NotEqual(old, renewed);
        Assert.Equal(43, renewed.Segments[^1].Length);
        Assert.Equal(HttpStatusCode.NotFound, byOld.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byNew.StatusCode);
    }

    /// <summary>
    /// End to end over real sockets, which run by themselves as the tests that measure time do. The simulator gives each post five seconds,
    /// as a camera does, and drops it after. Beside the parallel classes the thread pool was starved, the box had not read the body when
    /// five seconds of wall time ran out, and the one motion raised never became an event. Run by itself it still failed once, at the end of a long
    /// run on a machine that other work kept busy, where those five seconds were the one wall-clock deadline left on its path. The camera's five seconds now run on a clock of its own that this test never moves: what is tested is that
    /// the post becomes an event, not how fast a loaded machine reads it.
    /// </summary>
    [Collection(MeasuredAlone.Name)]
    public sealed class OverRealSockets
    {
        [Fact]
        public async Task A_camera_with_no_pull_point_gets_a_basic_subscription_and_events_arrive()
        {
            // The real host on Kestrel, plain HTTP and HTTPS on loopback, and the simulator's camera that has Basic Notification only behind the
            // real ONVIF client. The simulator posts with its own poster, which never follows a redirect, to the address it was given.
            using var directory = new TempDirectory();
            var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
            var logs = new CapturedLogs();
            using var poster = new NotificationPoster(new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)));
            var responder = new OnvifResponder(SimulatedCamera.EventsBasicOnly, TimeProvider.System) { NotificationSender = poster.PostAsync };
            WebApplication? started = null;
            ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true) with
            {
                Listen = true,
                BindAddress = IPAddress.Loopback,
                HttpPort = 0,
                HttpsPort = 0,
                PublicHttpsPort = 9443,
            };
            await using WebApplication app = ControlApp.Build(options, builder => ControlHostFixture.Configure(builder, time, logs, services =>
            {
                services.RemoveAll<OnvifConnector>();
                services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(responder));
                services.RemoveAll<CameraEventOptions>();
                services.AddSingleton(new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero });
                services.RemoveAll<BasicNotificationSubscriptions>();
                services.AddSingleton(_ => new BasicNotificationSubscriptions(
                    () => new Uri(Bound(started!, "http://")).Port,
                    (_, _) => Task.FromResult<CameraRoute?>(new CameraRoute(IPAddress.Loopback, IPAddress.Loopback))));
            }, testServer: false));
            started = app;
            await ListenSetup.StartAsync(app);
            var watch = app.Services.GetRequiredService<CameraEventWatch>();
            var paths = app.Services.GetRequiredService<CameraEventPaths>();
            var events = app.Services.GetRequiredService<EventStore>();
            AddCamera(app.Services.GetRequiredService<CameraStore>(), new Uri("http://127.0.0.1:8460/onvif/device_service"), SimulatedCamera.EventsBasicOnly.UserName, SimulatedCamera.EventsBasicOnly.Password);
            try
            {
                watch.Pass();
                // Until the first notification the camera is still checking, with no path: the live subscription is what is waited on.
                await Rig.UntilAsync(() => responder.CameraEvents.LiveSubscriptions > 0);

                await responder.CameraEvents.RaiseAsync(SimEvent.Motion(true));
                await Rig.UntilAsync(() => events.List(new EventQuery(null, null, null, null, null, null, 10)).Count == 1);
                await responder.CameraEvents.RaiseAsync(SimEvent.Motion(false));
                await Rig.UntilAsync(() => events.List(new EventQuery(null, null, null, null, null, null, 10)).Single().EndUtc is not null);

                BoxEvent motion = Assert.Single(events.List(new EventQuery(null, null, null, null, null, null, 10)));
                Assert.Equal((CameraEventSources.ProfileT, CameraEventKinds.Motion), (motion.Source, motion.Kind));
                Assert.Equal(("basic", "receiving"), (paths.Find(CameraId)!.Path, paths.Find(CameraId)!.State));

                // Every other plain-HTTP request still only redirects.
                using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
                Uri http = new(Bound(app, "http://"));
                using HttpResponseMessage page = await client.GetAsync(new Uri(http, "/"));
                using HttpResponseMessage session = await client.PostAsync(new Uri(http, "api/v1/session"), new StringContent("{}", Encoding.UTF8, "application/json"));
                using HttpResponseMessage listing = await client.GetAsync(new Uri(http, "api/v1/camera-events/" + NewId()));
                using HttpResponseMessage deeper = await client.PostAsync(new Uri(http, "api/v1/camera-events/" + NewId() + "/more"), new StringContent(Motion(true), Encoding.UTF8, "application/soap+xml"));
                Assert.Equal(HttpStatusCode.Found, page.StatusCode);
                Assert.Equal(HttpStatusCode.TemporaryRedirect, session.StatusCode);
                Assert.Equal(HttpStatusCode.Found, listing.StatusCode);
                Assert.Equal(HttpStatusCode.TemporaryRedirect, deeper.StatusCode);
                Assert.DoesNotContain(logs.Lines.Where(line => !line.Category.StartsWith("Microsoft", StringComparison.Ordinal) || line.Level >= Microsoft.Extensions.Logging.LogLevel.Warning), line => line.ToString().Contains("camera-events/", StringComparison.Ordinal) && !line.ToString().Contains("{subscriptionId}", StringComparison.Ordinal));
            }
            finally
            {
                await watch.StopLoopsAsync();
            }
        }
    }

    private static string Bound(WebApplication app, string scheme) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(address => address.StartsWith(scheme, StringComparison.Ordinal));

    private static string NewId() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void AddCamera(CameraStore cameras, Uri deviceService, string user = "installer", string password = "kettle-drum-81") =>
        cameras.Add(
            new CameraRecord(CameraId, "Gate", "Acme", "Dome", "192.0.2.10", deviceService, null, null, new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)),
            new CameraSecret(user, password, new Uri("rtsp://192.0.2.10/main"), null));

    private static string RepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository's root was not found.");
    }

    /// <summary>A Basic Notification envelope with one motion message, as a camera posts it.</summary>
    private static string Motion(bool on) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>"
        + "<wsnt:Notify xmlns:wsnt=\"http://docs.oasis-open.org/wsn/b-2\" xmlns:tt=\"http://www.onvif.org/ver10/schema\" xmlns:tns1=\"http://www.onvif.org/ver10/topics\">"
        + $"<wsnt:NotificationMessage><wsnt:Topic Dialect=\"http://www.onvif.org/ver10/tev/topicExpression/ConcreteSet\">{MotionTopic}</wsnt:Topic>"
        + "<wsnt:Message><tt:Message UtcTime=\"2026-10-13T08:00:00.000Z\" PropertyOperation=\"Changed\"><tt:Source><tt:SimpleItem Name=\"VideoSourceConfigurationToken\" Value=\"vsc\"/></tt:Source>"
        + $"<tt:Data><tt:SimpleItem Name=\"IsMotion\" Value=\"{(on ? "true" : "false")}\"/></tt:Data></tt:Message></wsnt:Message></wsnt:NotificationMessage>"
        + "</wsnt:Notify></s:Body></s:Envelope>";

    /// <summary>The envelope with an XML comment after it that makes it exactly <paramref name="bytes"/> long in UTF-8.</summary>
    private static string Padded(string envelope, int bytes)
    {
        int room = bytes - Encoding.UTF8.GetByteCount(envelope) - "<!---->".Length;
        return envelope + "<!--" + new string('x', room) + "-->";
    }

    private sealed record Answer(HttpStatusCode Status, string Headers, string Body);

    /// <summary>A body of the given size that counts how much of it was read.</summary>
    private sealed class CountingStream(long size) : Stream
    {
        private long _read;

        public long Taken => Interlocked.Read(ref _read);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, size - Taken);
            if (n <= 0)
            {
                return 0;
            }

            Array.Fill(buffer, (byte)' ', offset, n);
            Interlocked.Add(ref _read, n);
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A camera that refuses PullPoint and takes a Basic Notification subscription, and says what was asked of it.</summary>
    private sealed class FakeCamera
    {
        private readonly Lock _gate = new();
        private readonly List<Uri> _consumers = [];

        public int BasicSubscribes
        {
            get
            {
                lock (_gate)
                {
                    return _consumers.Count;
                }
            }
        }

        public IReadOnlyList<Uri> Consumers
        {
            get
            {
                lock (_gate)
                {
                    return [.. _consumers];
                }
            }
        }

        public int Renews { get; private set; }

        public TimeSpan? RenewedFor { get; private set; }

        public int Syncs { get; private set; }

        public int Unsubscribes { get; private set; }

        /// <summary>Where the box finds the camera, and its own address on the way to it; null when there is no route. A test may change it.</summary>
        public CameraRoute? Route { get; set; }

        /// <summary>The camera takes a PullPoint subscription, whose pulls come back empty at once.</summary>
        public bool OffersPullPoint { get; set; }

        /// <summary>The next pull of a PullPoint subscription fails, as one does when the camera has dropped it.</summary>
        public bool BreakPull { get; set; }

        /// <summary>Renewals of a Basic Notification subscription fail, as they do when the camera has dropped it.</summary>
        public bool RenewFails { get; set; }

        public int PullPointSubscribes { get; private set; }

        public Task<ICameraEventSession?> ConnectAsync(CameraEventTarget target, CancellationToken cancellation) =>
            Task.FromResult<ICameraEventSession?>(new Session(this));

        private sealed class Session(FakeCamera camera) : ICameraEventSession
        {
            public string Manufacturer => "Acme";

            public Task<IEventPullPoint?> SubscribeAsync(TimeSpan termination, CancellationToken cancellation)
            {
                if (!camera.OffersPullPoint)
                {
                    return Task.FromResult<IEventPullPoint?>(null);
                }

                camera.PullPointSubscribes++;
                return Task.FromResult<IEventPullPoint?>(new Point(camera));
            }

            public Task<IBasicSubscription?> SubscribeBasicAsync(Uri consumer, TimeSpan termination, CancellationToken cancellation)
            {
                lock (camera._gate)
                {
                    camera._consumers.Add(consumer);
                }

                return Task.FromResult<IBasicSubscription?>(new Subscription(camera));
            }

            public void Dispose()
            {
            }
        }

        private sealed class Point(FakeCamera camera) : IEventPullPoint
        {
            public Task<PullMessagesResult> PullAsync(TimeSpan timeout, int limit, CancellationToken cancellation)
            {
                if (camera.BreakPull)
                {
                    camera.BreakPull = false;
                    throw new OnvifException("The subscription is gone.") { Failure = OnvifFailure.Fault };
                }

                return Task.FromResult(new PullMessagesResult([], 0));
            }

            public Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation) => Task.FromResult<TimeSpan?>(null);

            public Task SynchronizeAsync(CancellationToken cancellation) => Task.CompletedTask;

            public Task UnsubscribeAsync(CancellationToken cancellation) => Task.CompletedTask;
        }

        private sealed class Subscription(FakeCamera camera) : IBasicSubscription
        {
            public Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation)
            {
                camera.Renews++;
                camera.RenewedFor = termination;
                if (camera.RenewFails)
                {
                    throw new OnvifException("The subscription is gone.") { Failure = OnvifFailure.Fault };
                }

                return Task.FromResult<TimeSpan?>(null);
            }

            public Task SynchronizeAsync(CancellationToken cancellation)
            {
                camera.Syncs++;
                return Task.CompletedTask;
            }

            public Task UnsubscribeAsync(CancellationToken cancellation)
            {
                camera.Unsubscribes++;
                return Task.CompletedTask;
            }
        }
    }

    /// <summary>The real host on the in-memory server, with one camera that is the fake above, and its own watch passes.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private Rig(ControlHostFixture host, FakeCamera camera)
        {
            Host = host;
            Camera = camera;
        }

        public ControlHostFixture Host { get; }

        public FakeCamera Camera { get; }

        public CameraEventWatch Watch => Host.Services.GetRequiredService<CameraEventWatch>();

        public CameraEventPaths Paths => Host.Services.GetRequiredService<CameraEventPaths>();

        public static async Task<Rig> StartAsync(bool listensOnHttp = true, bool routeFound = true, bool behindProxy = false) =>
            await StartAsync(listensOnHttp, routeFound ? new CameraRoute(CameraAddress, Box) : null, behindProxy);

        public static async Task<Rig> StartAsync(CameraRoute? route) => await StartAsync(true, route, false);

        private static async Task<Rig> StartAsync(bool listensOnHttp, CameraRoute? route, bool behindProxy)
        {
            var camera = new FakeCamera { Route = route };
            ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
            {
                services.RemoveAll<CameraEventsConnect>();
                services.AddSingleton<CameraEventsConnect>(camera.ConnectAsync);
                services.RemoveAll<CameraEventOptions>();
                services.AddSingleton(new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero });
                if (listensOnHttp || behindProxy)
                {
                    services.RemoveAll<BasicNotificationSubscriptions>();
                    services.AddSingleton(_ => new BasicNotificationSubscriptions(() => behindProxy ? null : 8080, (_, _) => Task.FromResult(camera.Route), behindProxy));
                }
            });
            AddCamera(host.Services.GetRequiredService<CameraStore>(), new Uri("http://192.0.2.10/onvif/device_service"));
            return new Rig(host, camera);
        }

        /// <summary>Starts the camera's loop if it is not running, and waits for subscription number <paramref name="count"/>.</summary>
        public async Task<Uri> SubscribedAsync(int count = 1)
        {
            Watch.Pass();
            // A camera that has not received yet is still checking with no path; one that worked shows basic again.
            await UntilAsync(() => Camera.BasicSubscribes >= count && Paths.Find(CameraId) is { Path: "basic" } or { Path: null, State: "checking" });
            await UntilAsync(() => Camera.Syncs >= count);
            return Camera.Consumers[count - 1];
        }

        public Task<HttpResponseMessage> PostAsync(string path, string body, IPAddress from) =>
            SendAsync(path, new StringContent(body, Encoding.UTF8, "application/soap+xml"), from);

        /// <summary>Sent as a camera sends it: no Origin, no cookie.</summary>
        public async Task<HttpResponseMessage> SendAsync(string path, HttpContent content, IPAddress from)
        {
            using var request = ControlHostFixture.Bare(new HttpRequestMessage(HttpMethod.Post, path) { Content = content });
            return await Host.NewBrowser(from).SendAsync(request);
        }

        public async Task<Answer> AnswerAsync(string path, string body, IPAddress from)
        {
            using HttpResponseMessage answer = await PostAsync(path, body, from);
            string headers = string.Join(";", answer.Headers.Concat(answer.Content.Headers).Where(header => header.Key != "Date").OrderBy(header => header.Key, StringComparer.Ordinal).Select(header => header.Key + "=" + string.Join(",", header.Value)));
            byte[] bytes = await answer.Content.ReadAsByteArrayAsync();
            return new Answer(answer.StatusCode, headers, Convert.ToBase64String(bytes));
        }

        /// <summary>Moves the test clock in one-second steps, letting the loop run between them.</summary>
        public async Task AdvanceAsync(TimeSpan total)
        {
            for (TimeSpan done = TimeSpan.Zero; done < total; done += TimeSpan.FromSeconds(1))
            {
                Host.Time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(10);
            }
        }

        public async Task AdvanceUntilAsync(Func<bool> condition, TimeSpan atMost)
        {
            for (TimeSpan done = TimeSpan.Zero; done < atMost && !condition(); done += TimeSpan.FromSeconds(1))
            {
                Host.Time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(10);
            }

            await UntilAsync(condition);
        }

        public static async Task UntilAsync(Func<bool> condition)
        {
            for (int waited = 0; waited < 3000; waited++)
            {
                if (condition())
                {
                    return;
                }

                await Task.Delay(10);
            }

            Assert.True(condition(), "What the test waited for did not happen.");
        }

        public async ValueTask DisposeAsync()
        {
            await Watch.StopLoopsAsync();
            await Host.DisposeAsync();
        }
    }
}
