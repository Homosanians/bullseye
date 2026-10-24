using System.Xml.Linq;
using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.Onvif;

public class OnvifClockMessagesTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 24, 9, 5, 7, TimeSpan.Zero);

    private static XElement Parse(string body) => XElement.Parse(OnvifMessages.Envelope(body)).Descendants().First(element => element.Name.LocalName is "SetSystemDateAndTime" or "SetNTP");

    private static string Text(XElement parent, params string[] path)
    {
        XElement current = parent;
        foreach (string name in path)
        {
            current = current.Elements().First(element => element.Name.LocalName == name);
        }

        return current.Value;
    }

    [Fact]
    public void The_manual_set_has_the_type_the_daylight_flag_the_zone_and_the_utc_date_and_time()
    {
        XElement call = Parse(OnvifMessages.SetSystemDateAndTime(At, "CET-1CEST,M3.5.0,M10.5.0/3", daylightSavings: true));

        Assert.Equal("Manual", Text(call, "DateTimeType"));
        Assert.Equal("true", Text(call, "DaylightSavings"));
        Assert.Equal("CET-1CEST,M3.5.0,M10.5.0/3", Text(call, "TimeZone", "TZ"));
        Assert.Equal(("9", "5", "7"), (Text(call, "UTCDateTime", "Time", "Hour"), Text(call, "UTCDateTime", "Time", "Minute"), Text(call, "UTCDateTime", "Time", "Second")));
        Assert.Equal(("2026", "10", "24"), (Text(call, "UTCDateTime", "Date", "Year"), Text(call, "UTCDateTime", "Date", "Month"), Text(call, "UTCDateTime", "Date", "Day")));
        Assert.Equal("http://www.onvif.org/ver10/device/wsdl", call.Name.NamespaceName);
    }

    [Fact]
    public void The_ntp_type_set_has_a_zone_and_no_time()
    {
        XElement call = Parse(OnvifMessages.SetSystemDateAndTime(null, "UTC-3", daylightSavings: false));

        Assert.Equal(("NTP", "false", "UTC-3"), (Text(call, "DateTimeType"), Text(call, "DaylightSavings"), Text(call, "TimeZone", "TZ")));
        Assert.DoesNotContain(call.Elements(), element => element.Name.LocalName == "UTCDateTime");
    }

    [Fact]
    public void A_time_zone_with_markup_in_it_stays_text()
    {
        XElement call = Parse(OnvifMessages.SetSystemDateAndTime(At, "<+0545>-5:45", daylightSavings: false));

        Assert.Equal("<+0545>-5:45", Text(call, "TimeZone", "TZ"));
    }

    [Theory]
    [InlineData("ntp.example.com", "DNS", "DNSname")]
    [InlineData("192.0.2.9", "IPv4", "IPv4Address")]
    [InlineData("2001:db8::9", "IPv6", "IPv6Address")]
    public void SetNTP_names_the_server_as_a_name_or_an_address_by_its_form_and_not_from_dhcp(string server, string type, string element)
    {
        XElement call = Parse(OnvifMessages.SetNtp(server));

        Assert.Equal("false", Text(call, "FromDHCP"));
        Assert.Equal((type, server), (Text(call, "NTPManual", "Type"), Text(call, "NTPManual", element)));
    }

    [Fact]
    public void GetNTP_is_read_with_its_servers()
    {
        const string reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetNTPResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
            <tds:NTPInformation><tt:FromDHCP>false</tt:FromDHCP>
            <tt:NTPManual><tt:Type>DNS</tt:Type><tt:DNSname>ntp.example.com</tt:DNSname></tt:NTPManual>
            <tt:NTPManual><tt:Type>IPv4</tt:Type><tt:IPv4Address>192.0.2.9</tt:IPv4Address></tt:NTPManual>
            </tds:NTPInformation></tds:GetNTPResponse></s:Body></s:Envelope>
            """;

        NtpSettings ntp = OnvifMessages.ParseNtp(reply);

        Assert.False(ntp.FromDhcp);
        Assert.Equal(["ntp.example.com", "192.0.2.9"], ntp.Servers);
    }

    [Fact]
    public void The_zone_the_type_and_the_time_are_read_from_the_clock_answer()
    {
        const string reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetSystemDateAndTimeResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
            <tds:SystemDateAndTime><tt:DateTimeType>Manual</tt:DateTimeType><tt:DaylightSavings>true</tt:DaylightSavings>
            <tt:TimeZone><tt:TZ>CET-1CEST,M3.5.0,M10.5.0/3</tt:TZ></tt:TimeZone>
            <tt:UTCDateTime><tt:Time><tt:Hour>9</tt:Hour><tt:Minute>5</tt:Minute><tt:Second>7</tt:Second></tt:Time><tt:Date><tt:Year>2026</tt:Year><tt:Month>10</tt:Month><tt:Day>24</tt:Day></tt:Date></tt:UTCDateTime>
            </tds:SystemDateAndTime></tds:GetSystemDateAndTimeResponse></s:Body></s:Envelope>
            """;

        SystemClock? clock = OnvifMessages.ParseSystemClock(reply);

        Assert.NotNull(clock);
        Assert.Equal((At, "CET-1CEST,M3.5.0,M10.5.0/3", true, "Manual"), (clock.UtcTime, clock.TimeZone, clock.DaylightSavings, clock.DateTimeType));
    }

    [Fact]
    public void A_clock_answer_with_no_time_or_no_xml_is_nothing()
    {
        Assert.Null(OnvifMessages.ParseSystemClock("<a/>"));
        Assert.Null(OnvifMessages.ParseSystemClock("not xml"));
    }
}
