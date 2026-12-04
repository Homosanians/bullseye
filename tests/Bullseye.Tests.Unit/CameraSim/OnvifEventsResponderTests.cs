using System.Text.RegularExpressions;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>The simulated camera's Events service, driven with the SOAP a client sends.</summary>
public partial class OnvifEventsResponderTests
{
    private const string Authority = "192.0.2.10:8460";
    private const string Tev = "xmlns:tev=\"http://www.onvif.org/ver10/events/wsdl\" xmlns:wsnt=\"http://docs.oasis-open.org/wsn/b-2\" xmlns:wsa=\"http://www.w3.org/2005/08/addressing\"";
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly ManualTimeProvider _time = new(Now);
    private readonly List<(Uri Consumer, string Envelope)> _posted = [];

    [GeneratedRegex("<wsa:Address>([^<]+)</wsa:Address>")]
    private static partial Regex AddressPattern();

    private OnvifResponder Responder(SimulatedCamera camera) => new(camera, _time)
    {
        NotificationSender = (consumer, envelope, _) =>
        {
            lock (_posted)
            {
                _posted.Add((consumer, envelope));
            }

            return Task.CompletedTask;
        },
    };

    private string Signed(string body) =>
        OnvifMessages.Envelope(body, OnvifMessages.UsernameToken("viewer", "sim-password", [1, 2, 3, 4], _time.GetUtcNow()));

    private static string Create(string lifetime = "PT60S") =>
        $"<tev:CreatePullPointSubscription {Tev}><tev:InitialTerminationTime>{lifetime}</tev:InitialTerminationTime></tev:CreatePullPointSubscription>";

    private static string Pull(string timeout, int limit = 10) =>
        $"<tev:PullMessages {Tev}><tev:Timeout>{timeout}</tev:Timeout><tev:MessageLimit>{limit}</tev:MessageLimit></tev:PullMessages>";

    private Task<OnvifReply> SendAsync(OnvifResponder responder, string body, string path = "/onvif/events") =>
        responder.HandleAsync(Signed(body), Authority, path, None);

    /// <summary>Makes a pull point and returns the path of its address.</summary>
    private async Task<string> PullPointAsync(OnvifResponder responder, string lifetime = "PT60S")
    {
        OnvifReply reply = await SendAsync(responder, Create(lifetime));
        Assert.Equal(200, reply.Status);
        Match address = AddressPattern().Match(reply.Body);
        Assert.True(address.Success, reply.Body);
        Assert.StartsWith("http://192.0.2.10:8460/onvif/events/pull/", address.Groups[1].Value, StringComparison.Ordinal);
        return new Uri(address.Groups[1].Value).AbsolutePath;
    }

    [Fact]
    public async Task A_pull_point_subscription_delivers_a_motion_start_and_a_motion_stop_in_order()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);

        await responder.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        await responder.CameraEvents.RaiseAsync(SimEvent.Motion(false));
        OnvifReply reply = await SendAsync(responder, Pull("PT0S"), path);

        Assert.Equal(200, reply.Status);
        Assert.Equal(2, Regex.Count(reply.Body, "<wsnt:NotificationMessage>"));
        int start = reply.Body.IndexOf("Name=\"IsMotion\" Value=\"true\"", StringComparison.Ordinal);
        int stop = reply.Body.IndexOf("Name=\"IsMotion\" Value=\"false\"", StringComparison.Ordinal);
        Assert.InRange(start, 1, stop - 1);
        Assert.Contains(">tns1:RuleEngine/CellMotionDetector/Motion<", reply.Body, StringComparison.Ordinal);
        Assert.Contains("PropertyOperation=\"Changed\"", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PullMessages_waits_up_to_its_timeout_and_returns_nothing_when_nothing_was_raised()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);

        Task<OnvifReply> pending = SendAsync(responder, Pull("PT5S"), path);
        TimeSpan waited = await _time.NextDelayAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), waited);
        Assert.False(pending.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(5));
        OnvifReply reply = await pending;

        Assert.Equal(200, reply.Status);
        Assert.DoesNotContain("NotificationMessage", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PullMessages_returns_as_soon_as_an_event_is_raised()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);
        Task<OnvifReply> pending = SendAsync(responder, Pull("PT30S"), path);
        await _time.NextDelayAsync();

        await responder.CameraEvents.RaiseAsync(SimEvent.Pulse());
        OnvifReply reply = await pending;

        Assert.Contains(">tns1:VideoSource/MotionAlarm<", reply.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("PropertyOperation", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PullMessages_returns_at_most_its_message_limit_and_keeps_the_rest()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);
        await responder.CameraEvents.RaiseAsync(SimEvent.Person(1));
        await responder.CameraEvents.RaiseAsync(SimEvent.Vehicle(2));

        OnvifReply first = await SendAsync(responder, Pull("PT0S", 1), path);
        OnvifReply second = await SendAsync(responder, Pull("PT0S", 1), path);

        Assert.Contains("ObjectDetector/Person", first.Body, StringComparison.Ordinal);
        Assert.Contains("Name=\"ObjectId\" Value=\"1\"", first.Body, StringComparison.Ordinal);
        Assert.Contains("<tt:BoundingBox", first.Body, StringComparison.Ordinal);
        Assert.Contains("ObjectDetector/Vehicle", second.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("ObjectDetector/Person", second.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_that_is_not_renewed_ends_at_its_termination_time_and_pulls_fail_after()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder, "PT30S");

        _time.Advance(TimeSpan.FromSeconds(29));
        OnvifReply before = await SendAsync(responder, Pull("PT0S"), path);
        _time.Advance(TimeSpan.FromSeconds(2));
        OnvifReply after = await SendAsync(responder, Pull("PT0S"), path);

        Assert.Equal(200, before.Status);
        Assert.Equal(400, after.Status);
        Assert.Contains("ResourceUnknownFault", after.Body, StringComparison.Ordinal);
        Assert.Equal(0, responder.CameraEvents.LiveSubscriptions);
    }

    [Fact]
    public async Task Renew_moves_the_termination_time()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder, "PT30S");
        _time.Advance(TimeSpan.FromSeconds(20));

        OnvifReply renewed = await SendAsync(responder, $"<wsnt:Renew {Tev}><wsnt:TerminationTime>PT60S</wsnt:TerminationTime></wsnt:Renew>", path);
        _time.Advance(TimeSpan.FromSeconds(40));
        OnvifReply stillThere = await SendAsync(responder, Pull("PT0S"), path);
        _time.Advance(TimeSpan.FromSeconds(21));
        OnvifReply gone = await SendAsync(responder, Pull("PT0S"), path);

        Assert.Equal(200, renewed.Status);
        Assert.Contains("<wsnt:TerminationTime>2026-10-13T08:01:20.000Z</wsnt:TerminationTime>", renewed.Body, StringComparison.Ordinal);
        Assert.Equal(200, stillThere.Status);
        Assert.Equal(400, gone.Status);
    }

    [Fact]
    public async Task Unsubscribe_ends_the_subscription()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);

        OnvifReply ended = await SendAsync(responder, $"<wsnt:Unsubscribe {Tev}/>", path);
        OnvifReply pull = await SendAsync(responder, Pull("PT0S"), path);

        Assert.Equal(200, ended.Status);
        Assert.Equal(400, pull.Status);
    }

    [Fact]
    public async Task Reset_drops_every_subscription_so_the_next_pull_is_a_fault()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string first = await PullPointAsync(responder);
        string second = await PullPointAsync(responder);

        responder.CameraEvents.Reset();

        Assert.Equal(400, (await SendAsync(responder, Pull("PT0S"), first)).Status);
        Assert.Equal(400, (await SendAsync(responder, Pull("PT0S"), second)).Status);
        Assert.Equal(200, (await SendAsync(responder, Create())).Status);
    }

    [Fact]
    public async Task A_camera_without_pull_point_faults_on_CreatePullPointSubscription_and_takes_Subscribe()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBasicOnly);

        OnvifReply pull = await SendAsync(responder, Create());
        OnvifReply subscribe = await SendAsync(responder, Subscribe("http://192.0.2.50:9000/notify"));

        Assert.Equal(400, pull.Status);
        Assert.Contains("ActionNotSupported", pull.Body, StringComparison.Ordinal);
        Assert.Equal(200, subscribe.Status);
        Assert.Contains("/onvif/events/sub/", subscribe.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ftp://192.0.2.50/notify")]
    [InlineData("not an address")]
    [InlineData("http://someone:secret@192.0.2.50/notify")]
    public async Task A_consumer_reference_that_is_not_a_plain_http_address_is_refused(string consumer)
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);

        OnvifReply reply = await SendAsync(responder, Subscribe(consumer));

        Assert.Equal(400, reply.Status);
        Assert.Empty(_posted);
    }

    [Fact]
    public async Task A_basic_notification_is_posted_to_the_consumer_address_on_each_raise()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        Assert.Equal(200, (await SendAsync(responder, Subscribe("http://192.0.2.50:9000/notify/abc"))).Status);

        await responder.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        await responder.CameraEvents.RaiseAsync(SimEvent.Tamper());

        Assert.Equal(2, _posted.Count);
        Assert.All(_posted, post => Assert.Equal(new Uri("http://192.0.2.50:9000/notify/abc"), post.Consumer));
        Assert.Contains("<wsnt:Notify", _posted[0].Envelope, StringComparison.Ordinal);
        Assert.Contains("Name=\"IsMotion\" Value=\"true\"", _posted[0].Envelope, StringComparison.Ordinal);
        Assert.Contains("Name=\"IsTamper\" Value=\"true\"", _posted[1].Envelope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_synchronization_point_sends_the_properties_that_are_on_again_as_initialized()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        await responder.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        await responder.CameraEvents.RaiseAsync(SimEvent.Tamper(true));
        await responder.CameraEvents.RaiseAsync(SimEvent.Tamper(false));
        await responder.CameraEvents.RaiseAsync(SimEvent.Person());
        string path = await PullPointAsync(responder);

        OnvifReply sync = await SendAsync(responder, $"<tev:SetSynchronizationPoint {Tev}/>", path);
        OnvifReply pulled = await SendAsync(responder, Pull("PT0S", 50), path);

        Assert.Equal(200, sync.Status);
        Assert.Equal(2, Regex.Count(pulled.Body, "PropertyOperation=\"Initialized\""));
        Assert.Contains("Name=\"IsMotion\" Value=\"true\"", pulled.Body, StringComparison.Ordinal);
        Assert.Contains("Name=\"IsTamper\" Value=\"false\"", pulled.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("ObjectDetector", pulled.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetEventProperties_lists_the_profile_m_topics_only_for_a_camera_with_analytics()
    {
        string both = (await SendAsync(Responder(SimulatedCamera.EventsBoth), $"<tev:GetEventProperties {Tev}/>")).Body;
        string basic = (await SendAsync(Responder(SimulatedCamera.EventsDrifting), $"<tev:GetEventProperties {Tev}/>")).Body;

        Assert.Contains("<Motion ", both, StringComparison.Ordinal);
        Assert.Contains("<Person ", both, StringComparison.Ordinal);
        Assert.Contains("<Vehicle ", both, StringComparison.Ordinal);
        Assert.Contains("<Motion ", basic, StringComparison.Ordinal);
        Assert.DoesNotContain("<Person ", basic, StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_without_the_events_service_does_not_list_it_in_capabilities()
    {
        string capabilities(SimulatedCamera camera) => Responder(camera).Handle(Signed("<tds:GetCapabilities xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\"/>"), Authority).Body;
        string services(SimulatedCamera camera) => Responder(camera).Handle(Signed("<tds:GetServices xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\"/>"), Authority).Body;

        Assert.DoesNotContain("Events", capabilities(SimulatedCamera.EventsNone), StringComparison.Ordinal);
        Assert.DoesNotContain("events", services(SimulatedCamera.EventsNone), StringComparison.Ordinal);
        Assert.DoesNotContain("Events", capabilities(SimulatedCamera.Cam1), StringComparison.Ordinal);
        Assert.Contains("<tt:Events><tt:XAddr>http://192.0.2.10:8460/onvif/events</tt:XAddr>", capabilities(SimulatedCamera.EventsBoth), StringComparison.Ordinal);
        Assert.Contains("<tt:WSPullPointSupport>true</tt:WSPullPointSupport>", capabilities(SimulatedCamera.EventsBoth), StringComparison.Ordinal);
        Assert.Contains("<tt:WSPullPointSupport>false</tt:WSPullPointSupport>", capabilities(SimulatedCamera.EventsBasicOnly), StringComparison.Ordinal);
        Assert.Contains("http://www.onvif.org/ver10/events/wsdl", services(SimulatedCamera.EventsBoth), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_without_the_events_service_refuses_the_events_calls()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsNone);

        OnvifReply reply = await SendAsync(responder, Create());

        Assert.Equal(400, reply.Status);
        Assert.Contains("ActionNotSupported", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_media_keyframe_request_still_goes_to_the_media_service_on_an_event_camera()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);

        OnvifReply reply = await SendAsync(responder, "<trt:SetSynchronizationPoint xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\"><trt:ProfileToken>main</trt:ProfileToken></trt:SetSynchronizationPoint>", "/onvif/media");

        Assert.Equal(200, reply.Status);
        Assert.Contains("trt:SetSynchronizationPointResponse", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_event_carries_the_cameras_time_not_real_time_when_the_clock_is_wrong()
    {
        OnvifResponder right = Responder(SimulatedCamera.EventsBoth);
        OnvifResponder wrong = Responder(SimulatedCamera.EventsDrifting);
        string rightPath = await PullPointAsync(right);
        string wrongPath = await PullPointAsync(wrong);

        await right.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        await wrong.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        string rightBody = (await SendAsync(right, Pull("PT0S"), rightPath)).Body;
        string wrongBody = (await SendAsync(wrong, Pull("PT0S"), wrongPath)).Body;

        Assert.Contains("UtcTime=\"2026-10-13T08:00:00.000Z\"", rightBody, StringComparison.Ordinal);
        Assert.Contains("UtcTime=\"2026-10-13T08:00:12.000Z\"", wrongBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clock_changed_while_the_camera_runs_shows_in_the_next_event()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);

        responder.CameraClock.Offset = TimeSpan.FromSeconds(-20);
        await responder.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        string body = (await SendAsync(responder, Pull("PT0S"), path)).Body;

        Assert.Contains("UtcTime=\"2026-10-13T07:59:40.000Z\"", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_login_is_required_for_the_events_calls_when_the_camera_requires_one(bool withLogin)
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);

        OnvifReply create = await responder.HandleAsync(withLogin ? Signed(Create()) : OnvifMessages.Envelope(Create()), Authority, "/onvif/events", None);
        OnvifReply pull = await responder.HandleAsync(withLogin ? Signed(Pull("PT0S")) : OnvifMessages.Envelope(Pull("PT0S")), Authority, path, None);
        OnvifReply properties = await responder.HandleAsync(withLogin ? Signed($"<tev:GetEventProperties {Tev}/>") : OnvifMessages.Envelope($"<tev:GetEventProperties {Tev}/>"), Authority, "/onvif/events", None);

        Assert.All([create, pull, properties], reply => Assert.Equal(withLogin ? 200 : 400, reply.Status));
        Assert.All([create, pull, properties], reply => Assert.Equal(withLogin, !reply.Body.Contains("NotAuthorized", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_camera_holds_sixteen_subscriptions_and_refuses_the_next_until_one_ends()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        List<string> paths = [];
        for (int i = 0; i < 16; i++)
        {
            paths.Add(await PullPointAsync(responder));
        }

        OnvifReply seventeenth = await SendAsync(responder, Create());
        await SendAsync(responder, $"<wsnt:Unsubscribe {Tev}/>", paths[0]);
        OnvifReply afterEnding = await SendAsync(responder, Create());

        Assert.Equal(400, seventeenth.Status);
        Assert.Contains("ResourceUnavailable", seventeenth.Body, StringComparison.Ordinal);
        Assert.Equal(200, afterEnding.Status);
    }

    [Fact]
    public async Task Unsubscribing_during_a_poll_answers_the_poll_with_a_fault_at_once()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);
        Task<OnvifReply> pending = SendAsync(responder, Pull("PT30S"), path);
        await _time.NextDelayAsync();

        await SendAsync(responder, $"<wsnt:Unsubscribe {Tev}/>", path);
        OnvifReply reply = await pending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(400, reply.Status);
        Assert.Contains("ResourceUnknownFault", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reset_during_a_poll_answers_the_poll_with_a_fault_at_once()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);
        Task<OnvifReply> pending = SendAsync(responder, Pull("PT30S"), path);
        await _time.NextDelayAsync();

        responder.CameraEvents.Reset();
        OnvifReply reply = await pending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(400, reply.Status);
        Assert.Contains("ResourceUnknownFault", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tamper_and_tamper_stop_are_delivered_as_a_property_that_goes_on_and_off()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsBoth);
        string path = await PullPointAsync(responder);

        await responder.CameraEvents.RaiseAsync(SimEvent.Tamper(true));
        await responder.CameraEvents.RaiseAsync(SimEvent.Tamper(false));
        string body = (await SendAsync(responder, Pull("PT0S"), path)).Body;

        int on = body.IndexOf("Name=\"IsTamper\" Value=\"true\"", StringComparison.Ordinal);
        int off = body.IndexOf("Name=\"IsTamper\" Value=\"false\"", StringComparison.Ordinal);
        Assert.InRange(on, 1, off - 1);
        Assert.Equal(2, Regex.Count(body, ">tns1:RuleEngine/TamperDetector/Tamper<"));
        Assert.Equal(2, Regex.Count(body, "PropertyOperation=\"Changed\""));
    }

    [Fact]
    public async Task A_camera_that_sends_initialized_on_subscribe_sends_the_properties_that_are_on_and_the_default_sends_nothing()
    {
        OnvifResponder eager = Responder(SimulatedCamera.EventsBoth with { InitializedOnSubscribe = true });
        OnvifResponder plain = Responder(SimulatedCamera.EventsBoth);
        await eager.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        await plain.CameraEvents.RaiseAsync(SimEvent.Motion(true));

        string eagerPath = await PullPointAsync(eager);
        string plainPath = await PullPointAsync(plain);
        string eagerBody = (await SendAsync(eager, Pull("PT0S"), eagerPath)).Body;
        string plainBody = (await SendAsync(plain, Pull("PT0S"), plainPath)).Body;

        Assert.Contains("PropertyOperation=\"Initialized\"", eagerBody, StringComparison.Ordinal);
        Assert.Contains("Name=\"IsMotion\" Value=\"true\"", eagerBody, StringComparison.Ordinal);
        Assert.DoesNotContain("NotificationMessage", plainBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_held_pulls_camera_holds_an_empty_pull_for_its_own_time_whatever_it_was_asked()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsHeldPulls);
        string path = await PullPointAsync(responder);
        await SendAsync(responder, Pull("PT0S"), path);

        Task<OnvifReply> pending = SendAsync(responder, Pull("PT1S"), path);
        Assert.Equal(TimeSpan.FromSeconds(25), await _time.NextDelayAsync());
        _time.Advance(TimeSpan.FromSeconds(24));
        Assert.False(pending.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));
        OnvifReply reply = await pending;

        Assert.Equal(200, reply.Status);
        Assert.DoesNotContain("NotificationMessage", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pull_held_past_the_termination_time_answers_that_the_subscription_is_gone()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsHeldPulls);
        string path = await PullPointAsync(responder, "PT20S");
        await SendAsync(responder, Pull("PT0S"), path);

        Task<OnvifReply> pending = SendAsync(responder, Pull("PT20S"), path);
        await _time.NextDelayAsync();
        _time.Advance(TimeSpan.FromSeconds(25));
        OnvifReply reply = await pending;

        Assert.Equal(400, reply.Status);
        Assert.Contains("ResourceUnknownFault", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_held_pulls_camera_says_motion_on_the_motion_alarm_first_and_on_the_rule_engine_topic_after()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsHeldPulls);
        string path = await PullPointAsync(responder);
        await SendAsync(responder, Pull("PT0S"), path);

        await responder.CameraEvents.RaiseAsync(SimEvent.Motion(true));
        string body = (await SendAsync(responder, Pull("PT0S"), path)).Body;

        Assert.Equal(2, Regex.Count(body, "<wsnt:NotificationMessage>"));
        int alarm = body.IndexOf(">tns1:VideoSource/MotionAlarm<", StringComparison.Ordinal);
        int rule = body.IndexOf(">tns1:RuleEngine/CellMotionDetector/Motion<", StringComparison.Ordinal);
        Assert.InRange(alarm, 1, rule - 1);
        Assert.Contains("Name=\"State\" Value=\"true\"", body, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(body, "PropertyOperation=\"Changed\""));
    }

    [Fact]
    public async Task The_held_pulls_camera_sends_its_status_properties_in_the_burst_of_a_new_subscription()
    {
        OnvifResponder responder = Responder(SimulatedCamera.EventsHeldPulls);
        string path = await PullPointAsync(responder);

        string body = (await SendAsync(responder, Pull("PT0S"), path)).Body;

        Assert.Contains(">tns1:Monitoring/ProcessorUsage<", body, StringComparison.Ordinal);
        Assert.Contains(">tns1:Monitoring/OperatingTime/LastReset<", body, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(body, "PropertyOperation=\"Initialized\""));
    }

    [Fact]
    public async Task A_basic_notification_does_not_follow_a_redirect_from_the_consumer()
    {
        using var listener = new System.Net.HttpListener();
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }

        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        List<string> hits = [];
        Task serve = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception error) when (error is System.Net.HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                lock (hits)
                {
                    hits.Add(context.Request.Url!.AbsolutePath);
                }

                if (context.Request.Url!.AbsolutePath == "/notify")
                {
                    context.Response.StatusCode = 302;
                    context.Response.RedirectLocation = $"http://127.0.0.1:{port}/camerasim/events/reset";
                }

                context.Response.Close();
            }
        });
        using var poster = new NotificationPoster();

        await poster.PostAsync(new Uri($"http://127.0.0.1:{port}/notify"), "<x/>", None);
        listener.Stop();
        await serve;

        Assert.Equal(["/notify"], hits);
    }

    /// <summary>
    /// A consumer that never answers: the post is given up after the camera's five seconds on the poster's own clock, so a test that hands it
    /// a clock of its own decides when, however busy the machine is.
    /// </summary>
    [Fact]
    public async Task A_basic_notification_that_gets_no_answer_is_given_up_after_five_seconds_of_the_posters_clock()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
        using var poster = new NotificationPoster(clock);

        Task post = poster.PostAsync(new Uri($"http://127.0.0.1:{port}/notify"), "<x/>", None);
        using System.Net.Sockets.TcpClient accepted = await listener.AcceptTcpClientAsync();
        clock.Advance(NotificationPoster.Timeout);

        // Given up because the clock passed the five seconds, not by the client's own count of wall time (which says so with a TimeoutException).
        OperationCanceledException given = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => post);
        Assert.IsNotType<TimeoutException>(given.InnerException);
    }

    private static string Subscribe(string consumer) =>
        $"<wsnt:Subscribe {Tev}><wsnt:ConsumerReference><wsa:Address>{consumer}</wsa:Address></wsnt:ConsumerReference>"
        + "<wsnt:InitialTerminationTime>PT60S</wsnt:InitialTerminationTime></wsnt:Subscribe>";
}
