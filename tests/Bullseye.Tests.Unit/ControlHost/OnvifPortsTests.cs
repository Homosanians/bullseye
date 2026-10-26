using System.Collections.Concurrent;
using System.Net;
using Bullseye.Control.Host.Adoption;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The search for a camera's ONVIF port when only its host is known, against fake checks keyed
/// on the port: the order of the known ports, the first ONVIF answer winning, the bound on checks
/// in flight, cancellation, and the words that say what was tried.
/// </summary>
public class OnvifPortsTests
{
    private static readonly Uri Typed = new("http://192.0.2.70/onvif/device_service");

    private static IReadOnlyList<Uri> Known => OnvifPorts.Candidates(Typed, null);

    private static PortAnswer Answer(Uri service, PortAnswerKind kind, int? status = null) => new(service, kind, status);

    [Fact]
    public void The_known_ports_are_asked_in_the_order_cameras_use_them_plain_http_first_then_https()
    {
        Assert.Equal([80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, 443, 8443], Known.Select(service => service.Port));
        Assert.Equal(["http", "http", "http", "http", "http", "http", "http", "http", "https", "https"], Known.Select(service => service.Scheme));
        Assert.All(Known, service => Assert.Equal(("192.0.2.70", "/onvif/device_service"), (service.Host, service.AbsolutePath)));
    }

    [Theory]
    [InlineData(8899, "http")]
    [InlineData(443, "https")]
    [InlineData(8443, "https")]
    [InlineData(80, "http")]
    public void A_port_given_by_hand_is_the_only_one_asked(int port, string scheme)
    {
        Uri only = Assert.Single(OnvifPorts.Candidates(Typed, port));
        Assert.Equal((port, scheme), (only.Port, only.Scheme));
    }

    [Theory]
    [InlineData("192.0.2.70", false)]
    [InlineData("192.0.2.70:80", true)]
    [InlineData("cam.lan:8899", true)]
    [InlineData("[fd00::1]", false)]
    [InlineData("[fd00::1]:80", true)]
    [InlineData(" 192.0.2.70 ", false)]
    public void Whether_a_typed_address_names_a_port_is_read_from_the_text_even_for_port_80(string typed, bool named)
    {
        Assert.Equal(named, DeviceServices.NamesPort(typed));
    }

    [Fact]
    public async Task With_nothing_answering_every_known_port_is_tried_in_order_and_none_is_found()
    {
        var asked = new ConcurrentQueue<int>();
        PortSearch search = await OnvifPorts.FindAsync(Known, (service, _) =>
        {
            asked.Enqueue(service.Port);
            return Task.FromResult(Answer(service, PortAnswerKind.Nothing));
        }, CancellationToken.None);

        Assert.Null(search.Found);
        Assert.Equal(Known.Select(service => service.Port), search.Tried.Select(answer => answer.Port));
        Assert.Equal(Known.Select(service => service.Port).Order(), asked.Order());
    }

    [Fact]
    public async Task The_search_stops_at_the_first_onvif_answer_and_the_ports_after_it_are_given_up()
    {
        var finishedAfter = new ConcurrentBag<int>();
        PortSearch search = await OnvifPorts.FindAsync(Known, async (service, cancellation) =>
        {
            switch (service.Port)
            {
                case 80:
                    return Answer(service, PortAnswerKind.WebPage);
                case 8080 or 8000:
                    return Answer(service, PortAnswerKind.Nothing);
                case 8899:
                    return Answer(service, PortAnswerKind.Onvif);
                default:
                    // A port after the camera's: it never answers, so only giving up ends it.
                    await Task.Delay(Timeout.Infinite, cancellation);
                    finishedAfter.Add(service.Port);
                    return Answer(service, PortAnswerKind.Nothing);
            }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(8899, search.Found?.Port);
        Assert.Equal([80, 8080, 8000, 8899], search.Tried.Select(answer => answer.Port));
        Assert.Empty(finishedAfter);
    }

    [Fact]
    public async Task An_earlier_port_that_answers_onvif_later_wins_over_a_later_port_that_answered_first()
    {
        var laterAnswered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PortSearch search = await OnvifPorts.FindAsync(Known, async (service, cancellation) =>
        {
            switch (service.Port)
            {
                case 8080:
                    await laterAnswered.Task.WaitAsync(cancellation);
                    return Answer(service, PortAnswerKind.Onvif);
                case 8899:
                    laterAnswered.TrySetResult();
                    return Answer(service, PortAnswerKind.OnvifLoginRefused);
                default:
                    return Answer(service, PortAnswerKind.Nothing);
            }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal((8080, PortAnswerKind.Onvif), (search.Found?.Port, search.Found?.Kind));
    }

    [Fact]
    public async Task A_port_that_asks_for_a_login_before_it_says_what_it_is_is_not_taken_for_onvif_and_says_so()
    {
        PortSearch wall = await OnvifPorts.FindAsync(Known, (service, _) =>
            Task.FromResult(Answer(service, service.Port is 8000 or 5000 ? PortAnswerKind.LoginWall : PortAnswerKind.Nothing)), CancellationToken.None);
        Assert.Null(wall.Found);
        Assert.Contains("Port 8000 answers, but asks for a login before it says whether it is ONVIF.", OnvifPorts.Explain(wall.Tried), StringComparison.Ordinal);

        PortSearch onvif = await OnvifPorts.FindAsync(Known, (service, _) =>
            Task.FromResult(Answer(service, service.Port switch
            {
                80 => PortAnswerKind.LoginWall,
                2020 => PortAnswerKind.Onvif,
                _ => PortAnswerKind.Nothing,
            })), CancellationToken.None);
        Assert.Equal((2020, PortAnswerKind.Onvif), (onvif.Found?.Port, onvif.Found?.Kind));
    }

    [Fact]
    public async Task No_more_than_a_few_ports_are_asked_at_once()
    {
        int inFlight = 0;
        int most = 0;
        await OnvifPorts.FindAsync(Known, async (service, _) =>
        {
            int now = Interlocked.Increment(ref inFlight);
            int seen;
            while ((seen = Volatile.Read(ref most)) < now && Interlocked.CompareExchange(ref most, now, seen) != seen)
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(30), CancellationToken.None);
            Interlocked.Decrement(ref inFlight);
            return Answer(service, PortAnswerKind.Nothing);
        }, CancellationToken.None);

        Assert.InRange(most, 1, OnvifPorts.Parallel);
    }

    [Fact]
    public async Task Cancelling_the_search_ends_it_with_a_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<PortSearch> search = OnvifPorts.FindAsync(Known, async (service, cancellation) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellation);
            return Answer(service, PortAnswerKind.Nothing);
        }, cancel.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task An_address_off_the_local_network_ends_the_search_with_the_refusal()
    {
        await Assert.ThrowsAsync<CameraAddressRefusedException>(() => OnvifPorts.FindAsync(Known, (_, _) => throw new CameraAddressRefusedException(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Theory]
    [InlineData(200, "application/soap+xml", "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><tds:GetSystemDateAndTimeResponse xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\"/></s:Body></s:Envelope>", PortAnswerKind.Onvif, null)]
    [InlineData(400, "application/soap+xml", "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>ter:NotAuthorized</s:Value></s:Subcode></s:Code><s:Reason><s:Text>Sender not authorized</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>", PortAnswerKind.OnvifLoginRefused, null)]
    [InlineData(500, "application/soap+xml", "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><s:Fault><s:Code><s:Value>s:Receiver</s:Value><s:Subcode><s:Value>ter:ActionNotSupported</s:Value></s:Subcode></s:Code><s:Reason><s:Text>No such action</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>", PortAnswerKind.SoapFault, null)]
    [InlineData(200, "text/html", "<!DOCTYPE html><html><body>Router</body></html>", PortAnswerKind.WebPage, null)]
    [InlineData(200, null, "<html><body>Login</body></html>", PortAnswerKind.WebPage, null)]
    [InlineData(404, "text/plain", "Not found", PortAnswerKind.HttpStatus, 404)]
    [InlineData(401, null, "", PortAnswerKind.LoginWall, null)]
    [InlineData(200, "application/json", "{\"ok\":true}", PortAnswerKind.NotOnvif, null)]
    [InlineData(200, "application/xml", "<root/>", PortAnswerKind.NotOnvif, null)]
    [InlineData(200, "application/soap+xml", "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><tds:GetDeviceInformationResponse xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\"/></s:Body></s:Envelope>", PortAnswerKind.NotOnvif, null)]
    [InlineData(200, "text/xml", "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body/></s:Envelope>", PortAnswerKind.NotOnvif, null)]
    public void A_reply_is_onvif_only_when_it_is_a_soap_answer_to_the_clock_request(int status, string? mediaType, string body, PortAnswerKind kind, int? httpStatus)
    {
        Assert.Equal((kind, httpStatus), OnvifPorts.Classify(status, mediaType, body));
    }

    [Fact]
    public void The_words_say_what_was_tried_and_what_happened_naming_ports_only()
    {
        Uri On(int port) => OnvifPorts.On(Typed, port, OnvifPorts.SchemeFor(port));

        string nothing = OnvifPorts.Explain([.. Known.Select(service => Answer(service, PortAnswerKind.Nothing))]);
        Assert.Equal("Nothing answered on 80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, 443 and 8443 (10 ports).", nothing);

        string mixed = OnvifPorts.Explain(
        [
            Answer(On(80), PortAnswerKind.WebPage),
            Answer(On(8080), PortAnswerKind.Nothing),
            Answer(On(8000), PortAnswerKind.HttpStatus, 404),
            Answer(On(8899), PortAnswerKind.OnvifLoginRefused),
            Answer(On(2020), PortAnswerKind.Nothing),
            Answer(On(443), PortAnswerKind.UntrustedCertificate),
        ]);
        Assert.Equal(
            "Nothing answered on 8080 and 2020 (2 ports). Port 80 answers, but not as ONVIF (a web page). Port 8000 answers, but not as ONVIF (HTTP 404). Port 8899 answers ONVIF but refused the login. Port 443 answers, but its HTTPS could not be opened.",
            mixed);
        Assert.Equal("Nothing answered on port 8899.", OnvifPorts.Explain([Answer(On(8899), PortAnswerKind.Nothing)]));
        Assert.Equal("The name does not resolve on this server. Check it, or give the camera's IP address.", OnvifPorts.Explain([.. Known.Select(service => Answer(service, PortAnswerKind.NoSuchName))]));
        Assert.DoesNotContain("192.0.2.70", mixed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.0/24", 254)]
    [InlineData("192.168.1.77/24", "192.168.1.0/24", 254)]
    [InlineData("192.168.1.77", "192.168.1.0/24", 254)]
    [InlineData("10.20.0.0/22", "10.20.0.0/22", 1022)]
    [InlineData("192.168.0.0/16", "192.168.0.0/16", 65534)]
    [InlineData("172.16.5.9/32", "172.16.5.9/32", 1)]
    [InlineData("192.0.2.0/24", "192.0.2.0/24", 254)]
    public void A_private_network_up_to_a_16_can_be_scanned(string typed, string range, int hosts)
    {
        ScanRange? parsed = ScanRange.Parse(typed);
        Assert.NotNull(parsed);
        Assert.Equal((range, hosts), (parsed.ToString(), parsed.Hosts().Count()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0.0.0/15")]
    [InlineData("192.168.0.0/15")]
    [InlineData("8.8.8.0/24")]
    [InlineData("100.64.0.0/24")]
    [InlineData("127.0.0.0/24")]
    [InlineData("169.254.169.0/24")]
    [InlineData("fd00::/120")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/24/1")]
    [InlineData("192.168.1")]
    [InlineData("cam.lan/24")]
    [InlineData("192.168.1.0/+24")]
    public void A_range_that_is_public_too_wide_or_not_ipv4_is_refused(string typed)
    {
        Assert.Null(ScanRange.Parse(typed));
    }

    [Fact]
    public void The_networks_offered_are_the_certificate_addresses_first_then_the_box_own_private_ones_as_24s()
    {
        IReadOnlyList<ScanRange> offered = ScanRange.Suggestions(
            [IPAddress.Parse("192.168.10.5"), IPAddress.Parse("2001:db8::5")],
            [IPAddress.Parse("172.17.0.2"), IPAddress.Parse("8.8.8.8"), IPAddress.Parse("192.168.10.200")]);

        Assert.Equal(["192.168.10.0/24", "172.17.0.0/24"], offered.Select(range => range.ToString()));
    }
}
