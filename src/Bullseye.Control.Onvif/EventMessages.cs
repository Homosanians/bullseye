using System.Globalization;
using System.Security;
using System.Xml;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>What a notification says about a property (a state that goes true and false), or <see cref="None"/> for a message that is no property.</summary>
public enum PropertyOperation
{
    /// <summary>The message has no <c>PropertyOperation</c>: it is a pulse, one for each occurrence.</summary>
    None,

    /// <summary>The state as it is now, sent when a subscription starts or after a synchronization point.</summary>
    Initialized,

    /// <summary>The state changed.</summary>
    Changed,

    /// <summary>The property ended and is no longer reported.</summary>
    Deleted,
}

/// <summary>
/// One notification of a camera. Everything in it is the camera's text: untrusted, bounded in size, and not for a log.
/// </summary>
/// <param name="Topic">The topic as written, prefixes and all.</param>
/// <param name="UtcTime">The camera's own stamp, in UTC; null when it sent none or one that cannot be read.</param>
/// <param name="Operation">Initialized, changed, deleted, or none.</param>
/// <param name="Source">The items that say what the event is about (a rule, an analytics configuration): name and value.</param>
/// <param name="Data">The items that say what happened (<c>IsMotion</c> and its value): name and value.</param>
public sealed record CameraNotification(
    string Topic,
    DateTimeOffset? UtcTime,
    PropertyOperation Operation,
    IReadOnlyList<KeyValuePair<string, string>> Source,
    IReadOnlyList<KeyValuePair<string, string>> Data)
{
    /// <summary>Not the text: a notification can hold anything.</summary>
    public override string ToString() => nameof(CameraNotification);
}

/// <summary>What one PullMessages returned: the notifications read, and how many could not be.</summary>
public sealed record PullMessagesResult(IReadOnlyList<CameraNotification> Notifications, int Unreadable);

/// <summary>An open PullPoint subscription: the address the camera gave to pull from. Not a record: the address is the camera's.</summary>
public sealed class EventSubscription(Uri address)
{
    public Uri Address { get; } = address ?? throw new ArgumentNullException(nameof(address));

    /// <summary>How long the camera said the subscription lives from its answer (<see cref="EventMessages.ParseLife"/>); null when it did not say.</summary>
    public TimeSpan? Life { get; init; }

    public override string ToString() => nameof(EventSubscription);
}

/// <summary>A topic a camera says it can send, from <c>GetEventProperties</c>, with the names of its items (never their values).</summary>
public sealed record AdvertisedTopic(string Path, bool IsProperty, IReadOnlyList<string> SourceNames, IReadOnlyList<string> DataNames);

/// <summary>
/// The ONVIF Events service's requests and the reading of its replies: PullPoint subscriptions (WS-BaseNotification and the
/// ONVIF event service). Pure text, tested against recorded replies. Replies are read by element name, ignoring namespaces and prefixes.
/// </summary>
public static class EventMessages
{
    public const string EventsWsdl = "http://www.onvif.org/ver10/events/wsdl";

    private const string Wsnt = "http://docs.oasis-open.org/wsn/b-2";
    private const string Addressing = "http://www.w3.org/2005/08/addressing";
    private const int MaxItems = 32;
    private const int MaxNameLength = 64;
    private const int MaxValueLength = 256;
    private const int MaxTopicLength = 256;

    public const string CreatePullPointAction = EventsWsdl + "/EventPortType/CreatePullPointSubscriptionRequest";
    public const string PullMessagesAction = EventsWsdl + "/PullPointSubscription/PullMessagesRequest";
    public const string SynchronizeAction = EventsWsdl + "/PullPointSubscription/SetSynchronizationPointRequest";
    public const string RenewAction = "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/RenewRequest";
    public const string UnsubscribeAction = "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/UnsubscribeRequest";
    public const string GetPropertiesAction = EventsWsdl + "/EventPortType/GetEventPropertiesRequest";
    public const string SubscribeAction = "http://docs.oasis-open.org/wsn/bw-2/NotificationProducer/SubscribeRequest";

    /// <summary>Asks the device service for the address of the events service, for a camera that has no <c>GetServices</c>.</summary>
    public static string GetEventsCapabilities =>
        "<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>Events</Category></GetCapabilities>";

    public static string CreatePullPointSubscription(TimeSpan initialTermination) =>
        $"<CreatePullPointSubscription xmlns=\"{EventsWsdl}\"><InitialTerminationTime>{Duration(initialTermination)}</InitialTerminationTime></CreatePullPointSubscription>";

    public static string PullMessages(TimeSpan timeout, int limit) =>
        $"<PullMessages xmlns=\"{EventsWsdl}\"><Timeout>{Duration(timeout)}</Timeout><MessageLimit>{limit.ToString(CultureInfo.InvariantCulture)}</MessageLimit></PullMessages>";

    /// <summary>A Basic Notification subscription: the camera posts its notifications to <paramref name="consumer"/>.</summary>
    public static string Subscribe(Uri consumer, TimeSpan initialTermination)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        return $"<Subscribe xmlns=\"{Wsnt}\"><ConsumerReference><Address xmlns=\"{Addressing}\">{SecurityElement.Escape(consumer.AbsoluteUri)}</Address></ConsumerReference>"
            + $"<InitialTerminationTime>{Duration(initialTermination)}</InitialTerminationTime></Subscribe>";
    }

    public static string Renew(TimeSpan termination) =>
        $"<Renew xmlns=\"{Wsnt}\"><TerminationTime>{Duration(termination)}</TerminationTime></Renew>";

    public static string Unsubscribe => $"<Unsubscribe xmlns=\"{Wsnt}\"/>";

    /// <summary>The events service's synchronization point, which sends the state of every property again. Not the media service's, which asks for a keyframe.</summary>
    public static string SetSynchronizationPoint => $"<SetSynchronizationPoint xmlns=\"{EventsWsdl}\"/>";

    public static string GetEventProperties => $"<GetEventProperties xmlns=\"{EventsWsdl}\"/>";

    /// <summary>
    /// The WS-Addressing header ONVIF asks of a call to the events service or to a subscription: what is called, and where. Strict
    /// firmware answers a call without it with a fault.
    /// </summary>
    public static string AddressingHeader(string action, Uri to)
    {
        ArgumentException.ThrowIfNullOrEmpty(action);
        ArgumentNullException.ThrowIfNull(to);
        return $"<Action xmlns=\"{Addressing}\">{SecurityElement.Escape(action)}</Action><To xmlns=\"{Addressing}\">{SecurityElement.Escape(to.AbsoluteUri)}</To>";
    }

    /// <summary>The address of the events service from a <c>GetCapabilities</c> reply (category Events).</summary>
    public static Uri? ParseCapabilityAddress(string xml)
    {
        XElement? events = OnvifMessages.TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Events");
        string? address = events?.Elements().FirstOrDefault(element => element.Name.LocalName == "XAddr")?.Value.Trim();
        return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    /// <summary>The address to pull from, in the reply to <c>CreatePullPointSubscription</c>. Untrusted: the caller keeps it on the camera's own host.</summary>
    public static Uri? ParseSubscriptionAddress(string xml)
    {
        XElement? reference = OnvifMessages.TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "SubscriptionReference");
        string? address = reference?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Address")?.Value.Trim();
        return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" ? uri : null;
    }

    /// <summary>
    /// The notifications of a <c>PullMessagesResponse</c>. A message that cannot be read (no topic, no message, a broken element) is
    /// counted and left out; so is a whole reply that is not XML. Nothing of a dropped message is kept.
    /// </summary>
    public static PullMessagesResult ParsePullMessages(string xml)
    {
        XDocument? document = OnvifMessages.TryParse(xml);
        if (document is null)
        {
            return new PullMessagesResult([], 1);
        }

        var notifications = new List<CameraNotification>();
        int unreadable = 0;
        foreach (XElement message in document.Descendants().Where(element => element.Name.LocalName == "NotificationMessage"))
        {
            if (ParseNotification(message) is { } notification)
            {
                notifications.Add(notification);
            }
            else
            {
                unreadable++;
            }
        }

        return new PullMessagesResult(notifications, unreadable);
    }

    /// <summary>The topics of a <c>GetEventPropertiesResponse</c>, each with the names of its source and data items.</summary>
    public static IReadOnlyList<AdvertisedTopic> ParseTopicSet(string xml)
    {
        XElement? set = OnvifMessages.TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "TopicSet");
        if (set is null)
        {
            return [];
        }

        var topics = new List<AdvertisedTopic>();
        Walk(set, [], topics);
        return topics;
    }

    /// <summary>
    /// How long the camera says a subscription lives, from its answer to <c>CreatePullPointSubscription</c>, <c>Subscribe</c> or <c>Renew</c>:
    /// its <c>TerminationTime</c> less its <c>CurrentTime</c>, both by the camera's own clock, so a camera whose clock is off is still read
    /// right. Zero when the termination is not after the current time (the subscription ends now). Null when either is missing or
    /// unreadable: the answer does not say.
    /// </summary>
    public static TimeSpan? ParseLife(string xml)
    {
        XDocument? document = OnvifMessages.TryParse(xml);
        if (document is null)
        {
            return null;
        }

        DateTimeOffset? Read(string name) => ParseUtcTime(document.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value);
        if (Read("TerminationTime") is not { } ends || Read("CurrentTime") is not { } now)
        {
            return null;
        }

        return ends > now ? ends - now : TimeSpan.Zero;
    }

    /// <summary>A UTC stamp with or without a trailing <c>Z</c> or offset; one with no zone is taken as UTC. Null when it cannot be read.</summary>
    public static DateTimeOffset? ParseUtcTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
            ? at
            : null;
    }

    private static CameraNotification? ParseNotification(XElement notification)
    {
        string? topic = notification.Elements().FirstOrDefault(element => element.Name.LocalName == "Topic")?.Value.Trim();
        if (string.IsNullOrEmpty(topic) || topic.Length > MaxTopicLength)
        {
            return null;
        }

        XElement? wrapper = notification.Elements().FirstOrDefault(element => element.Name.LocalName == "Message");
        XElement? message = wrapper?.Elements().FirstOrDefault(element => element.Name.LocalName == "Message") ?? wrapper;
        if (message is null)
        {
            return null;
        }

        PropertyOperation operation = message.Attribute("PropertyOperation")?.Value.Trim() switch
        {
            null or "" => PropertyOperation.None,
            { } text when text.Equals("Initialized", StringComparison.OrdinalIgnoreCase) => PropertyOperation.Initialized,
            { } text when text.Equals("Changed", StringComparison.OrdinalIgnoreCase) => PropertyOperation.Changed,
            { } text when text.Equals("Deleted", StringComparison.OrdinalIgnoreCase) => PropertyOperation.Deleted,
            _ => PropertyOperation.None,
        };
        return new CameraNotification(
            topic,
            ParseUtcTime(message.Attribute("UtcTime")?.Value),
            operation,
            Items(message, "Source"),
            Items(message, "Data"));
    }

    private static List<KeyValuePair<string, string>> Items(XElement message, string section)
    {
        var items = new List<KeyValuePair<string, string>>();
        XElement? container = message.Elements().FirstOrDefault(element => element.Name.LocalName == section);
        foreach (XElement item in container?.Elements().Where(element => element.Name.LocalName == "SimpleItem") ?? [])
        {
            string? name = item.Attribute("Name")?.Value;
            if (string.IsNullOrEmpty(name) || items.Count >= MaxItems)
            {
                continue;
            }

            string value = item.Attribute("Value")?.Value ?? string.Empty;
            items.Add(new KeyValuePair<string, string>(Cut(name, MaxNameLength), Cut(value, MaxValueLength)));
        }

        return items;
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];

    private static void Walk(XElement element, List<string> path, List<AdvertisedTopic> topics)
    {
        foreach (XElement child in element.Elements())
        {
            if (child.Name.LocalName == "MessageDescription")
            {
                continue;
            }

            path.Add(child.Name.LocalName);
            XElement? description = child.Elements().FirstOrDefault(item => item.Name.LocalName == "MessageDescription");
            bool isTopic = child.Attributes().Any(attribute => attribute.Name.LocalName == "topic" && attribute.Value.Equals("true", StringComparison.OrdinalIgnoreCase));
            if (isTopic && description is not null)
            {
                topics.Add(new AdvertisedTopic(
                    string.Join('/', path),
                    description.Attribute("IsProperty")?.Value.Equals("true", StringComparison.OrdinalIgnoreCase) == true,
                    Names(description, "Source"),
                    Names(description, "Data")));
            }

            Walk(child, path, topics);
            path.RemoveAt(path.Count - 1);
        }
    }

    private static List<string> Names(XElement description, string section) =>
    [
        .. description.Elements().Where(element => element.Name.LocalName == section)
            .SelectMany(container => container.Elements())
            .Select(item => item.Attribute("Name")?.Value)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => Cut(name!, MaxNameLength))
            .Take(MaxItems),
    ];

    // Whole seconds, rounded down: a camera (Hikvision) that is asked to hold a pull for PT9.9876543S never answers it.
    private static string Duration(TimeSpan span) =>
        XmlConvert.ToString(span < TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Floor(span.TotalSeconds)));
}
