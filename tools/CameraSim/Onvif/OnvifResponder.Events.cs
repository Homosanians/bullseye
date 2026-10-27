using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Bullseye.Tools.CameraSim.Onvif;

public sealed partial class OnvifResponder
{
    private const string EventsWsdl = "http://www.onvif.org/ver10/events/wsdl";
    private const string DevicePath = "/onvif/device_service";

    // Declared on the reply of an events call itself, so the replies of the other calls stay as they were.
    private const string EventNamespaces =
        $"xmlns:tev=\"{EventsWsdl}\" xmlns:wsnt=\"http://docs.oasis-open.org/wsn/b-2\""
        + " xmlns:wsa=\"http://www.w3.org/2005/08/addressing\" xmlns:tns1=\"http://www.onvif.org/ver10/topics\"";

    private static readonly HashSet<string> EventCalls = new(StringComparer.Ordinal)
    {
        "CreatePullPointSubscription", "PullMessages", "Renew", "Unsubscribe", "Subscribe", "SetSynchronizationPoint", "GetEventProperties",
    };

    private static readonly TimeSpan DefaultSubscription = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LongestSubscription = TimeSpan.FromHours(1);
    private static readonly TimeSpan LongestPull = TimeSpan.FromSeconds(60);

    private Lazy<SimulatedEvents>? _eventsState;

    /// <summary>Told to post a Basic Notification: the consumer's address and the SOAP envelope. Null: nothing is posted.</summary>
    public Func<Uri, string, CancellationToken, Task>? NotificationSender { get; init; }

    /// <summary>This camera's subscriptions, and where an event is raised. Its time is the camera's clock, right or wrong.</summary>
    public SimulatedEvents CameraEvents => LazyInitializer.EnsureInitialized(
        ref _eventsState,
        () => new Lazy<SimulatedEvents>(() => new SimulatedEvents(
            time,
            () => CameraClock.Now(time),
            NotificationSender,
            camera.MotionAlarmToo,
            camera.StatusProperties ? [SimEvent.Status(SimEvent.ProcessorUsageTopic, "12"), SimEvent.Status(SimEvent.LastResetTopic, "2026-10-01T00:00:00Z")] : null))).Value;

    private string EventsCapabilities(string services) =>
        $"<tt:Events><tt:XAddr>{Service(services, "events")}</tt:XAddr>"
        + $"<tt:WSSubscriptionPolicySupport>{(camera.HasBasicNotification ? "true" : "false")}</tt:WSSubscriptionPolicySupport>"
        + $"<tt:WSPullPointSupport>{(camera.HasPullPoint ? "true" : "false")}</tt:WSPullPointSupport>"
        + "<tt:WSPausableSubscriptionManagerInterfaceSupport>false</tt:WSPausableSubscriptionManagerInterfaceSupport></tt:Events>";

    private static bool IsEventsCall(string name) => EventCalls.Contains(name);

    private async Task<OnvifReply> HandleEventsAsync(string name, XElement call, string services, string path, bool wait, CancellationToken cancellation)
    {
        SimulatedEvents events = CameraEvents;
        switch (name)
        {
            case "CreatePullPointSubscription":
            case "Subscribe":
                {
                    bool pull = name == "CreatePullPointSubscription";
                    if (pull ? !camera.HasPullPoint : !camera.HasBasicNotification)
                    {
                        return NotSupported(name);
                    }

                    Uri? consumer = null;
                    if (!pull)
                    {
                        string? address = call.Descendants().FirstOrDefault(element => element.Name.LocalName == "ConsumerReference")
                            ?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Address")?.Value.Trim();
                        if (!Uri.TryCreate(address, UriKind.Absolute, out consumer) || consumer.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(consumer.UserInfo))
                        {
                            return Fault("ter:InvalidArgVal", "The consumer reference is not an http address");
                        }
                    }

                    TimeSpan? lifetime = Lifetime(Direct(call, "InitialTerminationTime"), DefaultSubscription);
                    if (lifetime is null)
                    {
                        return Fault("ter:InvalidArgVal", "The initial termination time is not valid");
                    }

                    SimulatedSubscription? subscription = events.Create(pull, consumer, lifetime.Value);
                    if (subscription is null)
                    {
                        return Fault("ter:ResourceUnavailable", "The camera holds no more subscriptions");
                    }

                    if (camera.InitializedOnSubscribe)
                    {
                        await events.SynchronizeAsync(subscription, cancellation).ConfigureAwait(false);
                    }

                    string root = pull ? "tev:CreatePullPointSubscriptionResponse" : "wsnt:SubscribeResponse";
                    string reference = pull ? "tev:SubscriptionReference" : "wsnt:SubscriptionReference";
                    string where = Service(services, $"events/{(pull ? "pull" : "sub")}/{subscription.Id}");
                    return Ok($"<{root} {EventNamespaces}><{reference}><wsa:Address>{where}</wsa:Address></{reference}>"
                        + $"<wsnt:CurrentTime>{Stamp(CameraNow)}</wsnt:CurrentTime><wsnt:TerminationTime>{Termination(subscription)}</wsnt:TerminationTime></{root}>");
                }

            case "GetEventProperties":
                return Ok($"<tev:GetEventPropertiesResponse {EventNamespaces}><tev:TopicNamespaceLocation>http://www.onvif.org/onvif/ver10/topics/topicns.xml</tev:TopicNamespaceLocation>"
                    + "<wsnt:FixedTopicSet>true</wsnt:FixedTopicSet>" + TopicSet()
                    + "<wsnt:TopicExpressionDialect>http://www.onvif.org/ver10/tev/topicExpression/ConcreteSet</wsnt:TopicExpressionDialect>"
                    + "<wsnt:TopicExpressionDialect>http://docs.oasis-open.org/wsn/t-1/TopicExpression/Concrete</wsnt:TopicExpressionDialect>"
                    + "<tev:MessageContentFilterDialect>http://www.onvif.org/ver10/tev/messageContentFilter/ItemFilter</tev:MessageContentFilterDialect>"
                    + "<tev:MessageContentSchemaLocation>http://www.onvif.org/onvif/ver10/schema/onvif.xsd</tev:MessageContentSchemaLocation></tev:GetEventPropertiesResponse>");
        }

        SimulatedSubscription? target = SubscriptionAt(events, path);
        if (target is null)
        {
            return ResourceUnknown();
        }

        switch (name)
        {
            case "PullMessages":
                {
                    if (!target.Pull)
                    {
                        return NotSupported(name);
                    }

                    TimeSpan? timeout = Lifetime(Direct(call, "Timeout"), TimeSpan.Zero, allowZero: true);
                    bool limited = int.TryParse(Direct(call, "MessageLimit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int limit);
                    if (timeout is null || (Direct(call, "MessageLimit") is not null && (!limited || limit < 1)))
                    {
                        return Fault("ter:InvalidArgVal", "The timeout or the message limit is not valid");
                    }

                    // A camera that holds an empty pull for its own time does so whatever it was asked.
                    TimeSpan held = camera.HoldEmptyPull ?? timeout.Value;
                    IReadOnlyList<string>? messages = await target.PullAsync(
                        limited ? Math.Min(limit, 1024) : 100,
                        wait ? TimeSpan.FromTicks(Math.Min(held.Ticks, LongestPull.Ticks)) : TimeSpan.Zero,
                        time,
                        cancellation).ConfigureAwait(false);
                    if (messages is null)
                    {
                        return ResourceUnknown();
                    }

                    return Ok($"<tev:PullMessagesResponse {EventNamespaces}><tev:CurrentTime>{Stamp(CameraNow)}</tev:CurrentTime>"
                        + $"<tev:TerminationTime>{Termination(target)}</tev:TerminationTime>{string.Concat(messages)}</tev:PullMessagesResponse>");
                }

            case "Renew":
                {
                    TimeSpan? lifetime = Direct(call, "TerminationTime") is null ? null : Lifetime(Direct(call, "TerminationTime"), DefaultSubscription);
                    if (lifetime is null)
                    {
                        return Fault("ter:InvalidArgVal", "The termination time is not valid");
                    }

                    target.Expires = time.GetUtcNow() + lifetime.Value;
                    return Ok($"<wsnt:RenewResponse {EventNamespaces}><wsnt:TerminationTime>{Termination(target)}</wsnt:TerminationTime>"
                        + $"<wsnt:CurrentTime>{Stamp(CameraNow)}</wsnt:CurrentTime></wsnt:RenewResponse>");
                }

            case "Unsubscribe":
                events.Remove(target.Id);
                return Ok($"<wsnt:UnsubscribeResponse {EventNamespaces}/>");

            default:
                // SetSynchronizationPoint: the properties that are on now are sent again to this subscription.
                await events.SynchronizeAsync(target, cancellation).ConfigureAwait(false);
                return Ok($"<tev:SetSynchronizationPointResponse {EventNamespaces}/>");
        }
    }

    /// <summary>The subscription a request was posted to (the last segment of an address under /onvif/events/pull or /sub), if it is alive.</summary>
    private static SimulatedSubscription? SubscriptionAt(SimulatedEvents events, string path)
    {
        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is ["onvif", "events", "pull" or "sub", { Length: > 0 } id] && events.Find(id) is { } found && found.Pull == (parts[2] == "pull")
            ? found
            : null;
    }

    /// <summary>
    /// A duration ("PT30S") or a time as the camera's clock reads it, as a span from now. Null when it is not one, is
    /// not in the future (unless <paramref name="allowZero"/>), or is empty and has no default. Held to an hour.
    /// </summary>
    private TimeSpan? Lifetime(string? text, TimeSpan fallback, bool allowZero = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback > TimeSpan.Zero || allowZero ? fallback : null;
        }

        TimeSpan span;
        string trimmed = text.Trim();
        if (trimmed.StartsWith('P') || trimmed.StartsWith("-P", StringComparison.Ordinal))
        {
            try
            {
                span = XmlConvert.ToTimeSpan(trimmed);
            }
            catch (Exception error) when (error is FormatException or OverflowException)
            {
                return null;
            }
        }
        else if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset moment))
        {
            span = moment - CameraNow;
        }
        else
        {
            return null;
        }

        return span < TimeSpan.Zero || (span == TimeSpan.Zero && !allowZero) ? null : TimeSpan.FromTicks(Math.Min(span.Ticks, LongestSubscription.Ticks));
    }

    private string Termination(SimulatedSubscription subscription) => Stamp(CameraNow + (subscription.Expires - time.GetUtcNow()));

    private static string Stamp(DateTimeOffset moment) => moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static OnvifReply ResourceUnknown()
    {
        OnvifReply fault = Fault("wsrf-rw:ResourceUnknownFault", "The subscription does not exist or has ended");
        return fault with { Body = fault.Body.Replace("<s:Envelope ", "<s:Envelope xmlns:wsrf-rw=\"http://docs.oasis-open.org/wsrf/rw-2\" ", StringComparison.Ordinal) };
    }

    /// <summary>The topics this camera can raise: Profile T alarms always, Profile M objects when it has analytics.</summary>
    private string TopicSet()
    {
        XNamespace tns1 = "http://www.onvif.org/ver10/topics";
        XNamespace wstop = "http://docs.oasis-open.org/wsn/t-1";
        XNamespace tt = "http://www.onvif.org/ver10/schema";
        var set = new XElement(
            wstop + "TopicSet",
            new XAttribute(XNamespace.Xmlns + "tns1", tns1),
            new XAttribute(XNamespace.Xmlns + "wstop", wstop),
            new XAttribute(XNamespace.Xmlns + "tt", tt),
            new XAttribute(XNamespace.Xmlns + "xs", "http://www.w3.org/2001/XMLSchema"));
        var topics = new List<(string Path, bool Property, string[] Source, string[] Data)>
        {
            ("RuleEngine/CellMotionDetector/Motion", true, ["VideoSourceConfigurationToken"], ["IsMotion"]),
            ("RuleEngine/TamperDetector/Tamper", true, ["VideoSourceConfigurationToken"], ["IsTamper"]),
            ("VideoSource/MotionAlarm", camera.MotionAlarmToo, camera.MotionAlarmToo ? ["Source"] : ["VideoSourceConfigurationToken"], ["State"]),
        };
        if (camera.StatusProperties)
        {
            topics.Add(("Monitoring/ProcessorUsage", true, [], ["Value"]));
            topics.Add(("Monitoring/OperatingTime/LastReset", true, [], ["Value"]));
        }
        if (camera.HasAnalyticsEvents)
        {
            topics.Add(("RuleEngine/ObjectDetector/Person", false, ["VideoSourceConfigurationToken", "VideoAnalyticsConfigurationToken"], ["ObjectId"]));
            topics.Add(("RuleEngine/ObjectDetector/Vehicle", false, ["VideoSourceConfigurationToken", "VideoAnalyticsConfigurationToken"], ["ObjectId"]));
        }

        foreach ((string path, bool property, string[] source, string[] data) in topics)
        {
            XElement parent = set;
            string[] parts = path.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                XName child = i == 0 ? tns1 + parts[i] : XNamespace.None + parts[i];
                XElement? existing = parent.Element(child);
                if (existing is null)
                {
                    existing = new XElement(child);
                    parent.Add(existing);
                }

                parent = existing;
            }

            parent.SetAttributeValue(wstop + "topic", "true");
            parent.Add(new XElement(
                tt + "MessageDescription",
                new XAttribute("IsProperty", property ? "true" : "false"),
                new XElement(tt + "Source", source.Select(item => new XElement(tt + "SimpleItemDescription", new XAttribute("Name", item), new XAttribute("Type", "tt:ReferenceToken")))),
                new XElement(
                    tt + "Data",
                    data.Select(item => new XElement(tt + "SimpleItemDescription", new XAttribute("Name", item), new XAttribute("Type", item switch { "ObjectId" => "tt:ObjectRefType", "Value" => "xs:string", _ => "xs:boolean" }))))));
        }

        return set.ToString(SaveOptions.DisableFormatting);
    }
}
