using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>What a camera says its clock is, with the time zone it holds (a POSIX TZ string, as the camera wrote it).</summary>
/// <param name="UtcTime">The camera's UTC time; whole seconds.</param>
/// <param name="TimeZone">The time zone string; null when the camera names none.</param>
/// <param name="DaylightSavings">The camera's own daylight saving flag.</param>
/// <param name="DateTimeType"><c>Manual</c> or <c>NTP</c>; null when the camera does not say.</param>
public sealed record SystemClock(DateTimeOffset UtcTime, string? TimeZone, bool DaylightSavings, string? DateTimeType);

/// <summary>A camera's NTP settings: whether it takes a server from DHCP, and the servers it was given by hand.</summary>
public sealed record NtpSettings(bool FromDhcp, IReadOnlyList<string> Servers);

public static partial class OnvifMessages
{
    /// <summary>
    /// Sets the camera's clock. With <paramref name="utc"/> the type is <c>Manual</c> and the camera is given that time; without it
    /// the type is <c>NTP</c> and the camera takes its time from its NTP server. The zone is a POSIX TZ string.
    /// </summary>
    public static string SetSystemDateAndTime(DateTimeOffset? utc, string timeZone, bool daylightSavings)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        string body = $"<SetSystemDateAndTime xmlns=\"{DeviceWsdl}\">"
            + $"<DateTimeType>{(utc is null ? "NTP" : "Manual")}</DateTimeType>"
            + $"<DaylightSavings>{(daylightSavings ? "true" : "false")}</DaylightSavings>"
            + $"<TimeZone><TZ xmlns=\"{Schema}\">{SecurityElement.Escape(timeZone)}</TZ></TimeZone>";
        if (utc is { } moment)
        {
            DateTime at = moment.UtcDateTime;
            body += $"<UTCDateTime><Time xmlns=\"{Schema}\"><Hour>{at.Hour}</Hour><Minute>{at.Minute}</Minute><Second>{at.Second}</Second></Time>"
                + $"<Date xmlns=\"{Schema}\"><Year>{at.Year}</Year><Month>{at.Month}</Month><Day>{at.Day}</Day></Date></UTCDateTime>";
        }

        return body + "</SetSystemDateAndTime>";
    }

    public static string GetNtp => $"<GetNTP xmlns=\"{DeviceWsdl}\"/>";

    /// <summary>Points the camera at one NTP server by hand, as a name or as an IPv4 or IPv6 address, and not at DHCP's.</summary>
    public static string SetNtp(string server)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        string text = server.Trim();
        (string type, string element) = IPAddress.TryParse(text, out IPAddress? address)
            ? address.AddressFamily == AddressFamily.InterNetworkV6 ? ("IPv6", "IPv6Address") : ("IPv4", "IPv4Address")
            : ("DNS", "DNSname");
        return $"<SetNTP xmlns=\"{DeviceWsdl}\"><FromDHCP>false</FromDHCP>"
            + $"<NTPManual><Type xmlns=\"{Schema}\">{type}</Type><{element} xmlns=\"{Schema}\">{SecurityElement.Escape(text)}</{element}></NTPManual></SetNTP>";
    }

    /// <summary>The camera's clock, zone and type from the answer to GetSystemDateAndTime; null when the answer holds no time.</summary>
    public static SystemClock? ParseSystemClock(string xml)
    {
        if (ParseSystemDateAndTime(xml) is not { } utc)
        {
            return null;
        }

        XDocument document = TryParse(xml)!;
        string? zone = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "TZ")?.Value.Trim();
        string? daylight = Descendant(document, "DaylightSavings")?.Trim();
        return new SystemClock(
            utc,
            string.IsNullOrEmpty(zone) ? null : zone,
            string.Equals(daylight, "true", StringComparison.OrdinalIgnoreCase) || daylight == "1",
            Descendant(document, "DateTimeType")?.Trim());
    }

    /// <summary>The answer to GetNTP.</summary>
    public static NtpSettings ParseNtp(string xml)
    {
        XDocument document = ParseOrThrow(xml);
        XElement? information = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "NTPInformation");
        string? fromDhcp = information is null ? null : Child(information, "FromDHCP")?.Trim();
        var servers = new List<string>();
        foreach (XElement manual in document.Descendants().Where(element => element.Name.LocalName == "NTPManual"))
        {
            string? address = Child(manual, "DNSname") ?? Child(manual, "IPv4Address") ?? Child(manual, "IPv6Address");
            if (!string.IsNullOrWhiteSpace(address))
            {
                servers.Add(address.Trim());
            }
        }

        return new NtpSettings(string.Equals(fromDhcp, "true", StringComparison.OrdinalIgnoreCase) || fromDhcp == "1", servers);
    }
}
