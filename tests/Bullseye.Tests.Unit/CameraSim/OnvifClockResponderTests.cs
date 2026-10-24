using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>The simulated camera's clock: wrong, set, refusing a set, refusing a zone rule.</summary>
public class OnvifClockResponderTests
{
    private const string Authority = "192.0.2.10:8581";
    private const string Tds = "xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\" xmlns:tt=\"http://www.onvif.org/ver10/schema\"";
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Now);

    private string Signed(string body) =>
        OnvifMessages.Envelope(body, OnvifMessages.UsernameToken("viewer", "sim-password", [1, 2, 3, 4], _time.GetUtcNow()));

    private string Ask(OnvifResponder responder, string body) => responder.Handle(Signed(body), Authority).Body;

    private static string Clock(OnvifResponder responder)
    {
        string reply = responder.Handle(OnvifMessages.Envelope($"<tds:GetSystemDateAndTime {Tds}/>"), Authority).Body;
        string Part(string name) => reply[(reply.IndexOf($"<tt:{name}>", StringComparison.Ordinal) + name.Length + 5)..reply.IndexOf($"</tt:{name}>", StringComparison.Ordinal)];
        return $"{Part("Year")}-{Part("Month")}-{Part("Day")} {Part("Hour")}:{Part("Minute")}:{Part("Second")} {Part("TZ")}";
    }

    private static string Set(string type, string zone, string? time = null) =>
        $"<tds:SetSystemDateAndTime {Tds}><tds:DateTimeType>{type}</tds:DateTimeType><tds:DaylightSavings>false</tds:DaylightSavings>"
        + $"<tds:TimeZone><tt:TZ>{zone}</tt:TZ></tds:TimeZone>{time}</tds:SetSystemDateAndTime>";

    private const string NineThirty =
        "<tds:UTCDateTime><tt:Time><tt:Hour>9</tt:Hour><tt:Minute>30</tt:Minute><tt:Second>0</tt:Second></tt:Time>"
        + "<tt:Date><tt:Year>2026</tt:Year><tt:Month>10</tt:Month><tt:Day>13</tt:Day></tt:Date></tds:UTCDateTime>";

    [Fact]
    public void GetSystemDateAndTime_reports_utc_plus_the_offset_and_the_zone_that_was_set()
    {
        var wrong = new OnvifResponder(SimulatedCamera.EventsDrifting, _time);
        var right = new OnvifResponder(SimulatedCamera.Cam1, _time);

        string before = Clock(wrong);
        string set = Ask(wrong, Set("NTP", "UTC-3"));

        Assert.Equal("2026-10-13 8:0:12 UTC0", before);
        Assert.DoesNotContain("Fault", set, StringComparison.Ordinal);
        Assert.Equal("2026-10-13 8:0:12 UTC-3", Clock(wrong));
        Assert.Equal("2026-10-13 8:0:0 UTC0", Clock(right));
    }

    [Fact]
    public void SetSystemDateAndTime_moves_the_clock_and_a_second_read_agrees()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        string reply = Ask(responder, Set("Manual", "UTC0", NineThirty));
        string first = Clock(responder);
        _time.Advance(TimeSpan.FromSeconds(5));
        string second = Clock(responder);

        Assert.DoesNotContain("Fault", reply, StringComparison.Ordinal);
        Assert.Equal("2026-10-13 9:30:0 UTC0", first);
        Assert.Equal("2026-10-13 9:30:5 UTC0", second);
        Assert.Equal(TimeSpan.FromMinutes(90), responder.CameraClock.Offset);
    }

    [Fact]
    public void A_set_needs_a_login_when_the_camera_asks_for_one()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        OnvifReply reply = responder.Handle(OnvifMessages.Envelope(Set("Manual", "UTC0", NineThirty)), Authority);

        Assert.Equal(400, reply.Status);
        Assert.Contains("NotAuthorized", reply.Body, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.Zero, responder.CameraClock.Offset);
    }

    [Fact]
    public void A_camera_that_refuses_the_set_answers_a_fault_and_keeps_its_clock()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1 with { RefuseClockSet = true }, _time);

        OnvifReply reply = responder.Handle(Signed(Set("Manual", "UTC0", NineThirty)), Authority);
        OnvifReply ntp = responder.Handle(Signed($"<tds:SetNTP {Tds}><tds:FromDHCP>false</tds:FromDHCP><tds:NTPManual><tt:Type>DNS</tt:Type><tt:DNSname>ntp.example.com</tt:DNSname></tds:NTPManual></tds:SetNTP>"), Authority);

        Assert.Equal(400, reply.Status);
        Assert.Contains("Fault", reply.Body, StringComparison.Ordinal);
        Assert.Equal(400, ntp.Status);
        Assert.Equal("2026-10-13 8:0:0 UTC0", Clock(responder));
        Assert.Empty(responder.CameraClock.Ntp.Servers);
    }

    [Fact]
    public void A_clock_that_is_made_to_refuse_while_the_camera_runs_refuses_the_next_set()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);
        Assert.Equal(200, responder.Handle(Signed(Set("NTP", "UTC0")), Authority).Status);

        responder.CameraClock.RefuseSet = true;

        Assert.Equal(400, responder.Handle(Signed(Set("NTP", "UTC0")), Authority).Status);
    }

    [Fact]
    public void A_fixed_offset_only_camera_refuses_a_zone_with_a_rule_and_takes_a_fixed_offset()
    {
        var fixedOnly = new OnvifResponder(SimulatedCamera.EventsDrifting, _time);
        var posix = new OnvifResponder(SimulatedCamera.Cam1, _time);
        const string Rule = "CET-1CEST,M3.5.0,M10.5.0/3";

        OnvifReply refused = fixedOnly.Handle(Signed(Set("NTP", Rule)), Authority);
        OnvifReply taken = fixedOnly.Handle(Signed(Set("NTP", "CET-1")), Authority);
        OnvifReply posixTakes = posix.Handle(Signed(Set("NTP", Rule)), Authority);

        Assert.Equal(400, refused.Status);
        Assert.Contains("InvalidTimeZone", refused.Body, StringComparison.Ordinal);
        Assert.Equal(200, taken.Status);
        Assert.EndsWith("CET-1", Clock(fixedOnly), StringComparison.Ordinal);
        Assert.Equal(200, posixTakes.Status);
        Assert.EndsWith(Rule, Clock(posix), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sometimes")]
    [InlineData("")]
    public void A_set_with_a_type_that_is_neither_manual_nor_ntp_is_refused(string type)
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        Assert.Equal(400, responder.Handle(Signed(Set(type, "UTC0")), Authority).Status);
    }

    [Fact]
    public void A_manual_set_with_a_date_that_does_not_exist_is_refused_and_the_clock_stays()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        OnvifReply reply = responder.Handle(Signed(Set("Manual", "UTC0", NineThirty.Replace("<tt:Month>10", "<tt:Month>13", StringComparison.Ordinal))), Authority);

        Assert.Equal(400, reply.Status);
        Assert.Contains("InvalidDateTime", reply.Body, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.Zero, responder.CameraClock.Offset);
    }

    [Fact]
    public void SetNTP_is_stored_and_GetNTP_returns_it()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        string empty = Ask(responder, $"<tds:GetNTP {Tds}/>");
        string set = Ask(responder, $"<tds:SetNTP {Tds}><tds:FromDHCP>false</tds:FromDHCP><tds:NTPManual><tt:Type>DNS</tt:Type><tt:DNSname>ntp.example.com</tt:DNSname></tds:NTPManual>"
            + "<tds:NTPManual><tt:Type>IPv4</tt:Type><tt:IPv4Address>192.0.2.123</tt:IPv4Address></tds:NTPManual></tds:SetNTP>");
        string read = Ask(responder, $"<tds:GetNTP {Tds}/>");

        Assert.Contains("<tt:FromDHCP>false</tt:FromDHCP></tds:NTPInformation>", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Fault", set, StringComparison.Ordinal);
        Assert.Contains("<tt:NTPManual><tt:Type>DNS</tt:Type><tt:DNSname>ntp.example.com</tt:DNSname></tt:NTPManual>", read, StringComparison.Ordinal);
        Assert.Contains("<tt:NTPManual><tt:Type>IPv4</tt:Type><tt:IPv4Address>192.0.2.123</tt:IPv4Address></tt:NTPManual>", read, StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_that_never_sets_a_clock_answers_exactly_as_before()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        string reply = responder.Handle(OnvifMessages.Envelope($"<tds:GetSystemDateAndTime {Tds}/>"), Authority).Body;

        Assert.Contains("<tt:DateTimeType>NTP</tt:DateTimeType><tt:DaylightSavings>false</tt:DaylightSavings><tt:TimeZone><tt:TZ>UTC0</tt:TZ></tt:TimeZone>", reply, StringComparison.Ordinal);
        Assert.Contains("<tt:Hour>8</tt:Hour><tt:Minute>0</tt:Minute><tt:Second>0</tt:Second>", reply, StringComparison.Ordinal);
    }
}
