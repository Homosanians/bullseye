using System.Globalization;
using System.Xml.Linq;

namespace Bullseye.Tools.CameraSim.Onvif;

public sealed partial class OnvifResponder
{
    private Lazy<SimulatedClock>? _clockState;

    /// <summary>
    /// This camera's clock and its settings. Starts at the camera's <see cref="SimulatedCamera.ClockOffset"/>
    /// plus <see cref="ClockOffset"/>; a set changes it, and so does the simulator's control path.
    /// </summary>
    public SimulatedClock CameraClock => LazyInitializer.EnsureInitialized(
        ref _clockState,
        () => new Lazy<SimulatedClock>(() => new SimulatedClock(camera.ClockOffset + ClockOffset, camera.RefuseClockSet, camera.ZoneRules))).Value;

    private OnvifReply SystemDateAndTime()
    {
        SimulatedClock state = CameraClock;
        DateTimeOffset now = state.Now(time);
        return Ok(string.Create(
            CultureInfo.InvariantCulture,
            $"<tds:GetSystemDateAndTimeResponse><tds:SystemDateAndTime><tt:DateTimeType>{state.DateTimeType}</tt:DateTimeType><tt:DaylightSavings>{(state.DaylightSavings ? "true" : "false")}</tt:DaylightSavings><tt:TimeZone><tt:TZ>{Escape(state.TimeZone)}</tt:TZ></tt:TimeZone><tt:UTCDateTime><tt:Time><tt:Hour>{now.Hour}</tt:Hour><tt:Minute>{now.Minute}</tt:Minute><tt:Second>{now.Second}</tt:Second></tt:Time><tt:Date><tt:Year>{now.Year}</tt:Year><tt:Month>{now.Month}</tt:Month><tt:Day>{now.Day}</tt:Day></tt:Date></tt:UTCDateTime></tds:SystemDateAndTime></tds:GetSystemDateAndTimeResponse>"));
    }

    private OnvifReply SetSystemDateAndTime(XElement call)
    {
        SimulatedClock state = CameraClock;
        if (state.RefuseSet)
        {
            return Fault("ter:NotAuthorized", "The camera does not take a new time");
        }

        string type = Direct(call, "DateTimeType") ?? string.Empty;
        bool manual = type.Equals("Manual", StringComparison.OrdinalIgnoreCase);
        if (!manual && !type.Equals("NTP", StringComparison.OrdinalIgnoreCase))
        {
            return Fault("ter:InvalidArgVal", "DateTimeType is Manual or NTP");
        }

        string zone = call.Descendants().FirstOrDefault(element => element.Name.LocalName == "TZ")?.Value.Trim() ?? state.TimeZone;
        if (zone.Length is 0 or > 128)
        {
            return Fault("ter:InvalidTimeZone", "The time zone is not valid");
        }

        if (!state.Accepts(zone))
        {
            return Fault("ter:InvalidTimeZone", "This camera takes a fixed offset only, not a daylight saving rule");
        }

        DateTimeOffset? utc = null;
        if (manual)
        {
            XElement? stamp = call.Elements().FirstOrDefault(element => element.Name.LocalName == "UTCDateTime");
            XElement? date = stamp?.Elements().FirstOrDefault(element => element.Name.LocalName == "Date");
            XElement? clock = stamp?.Elements().FirstOrDefault(element => element.Name.LocalName == "Time");
            static int? Part(XElement? parent, string name) =>
                parent is not null && int.TryParse(Direct(parent, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
            int? year = Part(date, "Year"), month = Part(date, "Month"), day = Part(date, "Day");
            int? hour = Part(clock, "Hour"), minute = Part(clock, "Minute"), second = Part(clock, "Second");
            if (year is null || month is null || day is null || hour is null || minute is null || second is null)
            {
                return Fault("ter:InvalidDateTime", "A manual time needs a date and a time");
            }

            try
            {
                utc = new DateTimeOffset(year.Value, month.Value, day.Value, hour.Value, minute.Value, second.Value, TimeSpan.Zero);
            }
            catch (ArgumentOutOfRangeException)
            {
                return Fault("ter:InvalidDateTime", "The date or the time is not valid");
            }
        }

        state.Set(manual ? "Manual" : "NTP", zone, Direct(call, "DaylightSavings") is "true" or "1", utc, time);
        return Ok("<tds:SetSystemDateAndTimeResponse/>");
    }

    private OnvifReply GetNtp()
    {
        (bool fromDhcp, IReadOnlyList<(string Type, string Address)> servers) = CameraClock.Ntp;
        string manual = string.Concat(servers.Select(server => server.Type == "DNS"
            ? $"<tt:NTPManual><tt:Type>DNS</tt:Type><tt:DNSname>{Escape(server.Address)}</tt:DNSname></tt:NTPManual>"
            : $"<tt:NTPManual><tt:Type>IPv4</tt:Type><tt:IPv4Address>{Escape(server.Address)}</tt:IPv4Address></tt:NTPManual>"));
        return Ok($"<tds:GetNTPResponse><tds:NTPInformation><tt:FromDHCP>{(fromDhcp ? "true" : "false")}</tt:FromDHCP>{manual}</tds:NTPInformation></tds:GetNTPResponse>");
    }

    private OnvifReply SetNtp(XElement call)
    {
        SimulatedClock state = CameraClock;
        if (state.RefuseSet)
        {
            return Fault("ter:NotAuthorized", "The camera does not take NTP settings");
        }

        var servers = new List<(string Type, string Address)>();
        foreach (XElement entry in call.Elements().Where(element => element.Name.LocalName == "NTPManual").Take(4))
        {
            string? dns = Direct(entry, "DNSname");
            string address = !string.IsNullOrEmpty(dns) ? dns : Direct(entry, "IPv4Address") ?? string.Empty;
            if (address.Length is 0 or > 253)
            {
                return Fault("ter:InvalidArgVal", "An NTP server needs an address");
            }

            servers.Add((string.IsNullOrEmpty(dns) ? "IPv4" : "DNS", address));
        }

        state.SetNtp(Direct(call, "FromDHCP") is "true" or "1", servers);
        return Ok("<tds:SetNTPResponse/>");
    }
}
