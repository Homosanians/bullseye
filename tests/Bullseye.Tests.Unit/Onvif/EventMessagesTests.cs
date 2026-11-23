using System.Xml.Linq;
using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.Onvif;

public class EventMessagesTests
{
    private const string Wrapper = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body>
        <tev:PullMessagesResponse xmlns:tev="http://www.onvif.org/ver10/events/wsdl" xmlns:wsnt="http://docs.oasis-open.org/wsn/b-2" xmlns:tt="http://www.onvif.org/ver10/schema" xmlns:tns1="http://www.onvif.org/ver10/topics">
        <tev:CurrentTime>2026-10-24T08:00:00Z</tev:CurrentTime><tev:TerminationTime>2026-10-24T08:01:00Z</tev:TerminationTime>
        @@MESSAGES@@
        </tev:PullMessagesResponse></s:Body></s:Envelope>
        """;

    private static string Reply(params string[] messages) => Wrapper.Replace("@@MESSAGES@@", string.Concat(messages), StringComparison.Ordinal);

    private static string Message(string topic, string time, string? operation, string source, string data) =>
        $"""
        <wsnt:NotificationMessage><wsnt:Topic Dialect="http://www.onvif.org/ver10/tev/topicExpression/ConcreteSet">{topic}</wsnt:Topic>
        <wsnt:Message><tt:Message UtcTime="{time}"{(operation is null ? string.Empty : $" PropertyOperation=\"{operation}\"")}>
        <tt:Source>{source}</tt:Source><tt:Data>{data}</tt:Data></tt:Message></wsnt:Message></wsnt:NotificationMessage>
        """;

    private const string MotionSource = "<tt:SimpleItem Name=\"VideoSourceConfigurationToken\" Value=\"source\"/>";

    [Theory]
    [InlineData(9.9876543, "PT9S")]
    [InlineData(20, "PT20S")]
    [InlineData(1.5, "PT1S")]
    public void A_pull_asks_its_hold_in_whole_seconds_rounded_down(double seconds, string expected)
    {
        // A camera (Hikvision) that reads PT9.9876543S as no hold it knows never answers an empty pull.
        XElement body = XElement.Parse(EventMessages.PullMessages(TimeSpan.FromSeconds(seconds), 50));

        Assert.Equal(expected, body.Elements().Single(element => element.Name.LocalName == "Timeout").Value);
    }

    [Fact]
    public void The_create_body_asks_for_a_pull_point_that_lasts_the_given_time()
    {
        XElement body = XElement.Parse(EventMessages.CreatePullPointSubscription(TimeSpan.FromSeconds(60)));

        Assert.Equal((XNamespace)EventMessages.EventsWsdl + "CreatePullPointSubscription", body.Name);
        Assert.Equal("PT1M", body.Elements().Single().Value);
    }

    [Fact]
    public void The_pull_body_carries_the_timeout_and_the_limit()
    {
        XElement body = XElement.Parse(EventMessages.PullMessages(TimeSpan.FromSeconds(20), 50));

        Assert.Equal("PullMessages", body.Name.LocalName);
        Assert.Equal(["PT20S", "50"], body.Elements().Select(element => element.Value));
    }

    [Fact]
    public void The_renew_and_unsubscribe_bodies_are_in_the_base_notification_namespace()
    {
        XElement renew = XElement.Parse(EventMessages.Renew(TimeSpan.FromSeconds(60)));
        XElement unsubscribe = XElement.Parse(EventMessages.Unsubscribe);

        Assert.Equal("http://docs.oasis-open.org/wsn/b-2", renew.Name.NamespaceName);
        Assert.Equal("PT1M", renew.Elements().Single().Value);
        Assert.Equal(("Unsubscribe", "http://docs.oasis-open.org/wsn/b-2"), (unsubscribe.Name.LocalName, unsubscribe.Name.NamespaceName));
    }

    [Fact]
    public void The_synchronization_point_of_events_is_not_the_one_of_media()
    {
        XElement body = XElement.Parse(EventMessages.SetSynchronizationPoint);

        Assert.Equal(EventMessages.EventsWsdl, body.Name.NamespaceName);
        Assert.Empty(body.Elements());
    }

    [Fact]
    public void The_addressing_header_names_the_action_and_where_it_goes()
    {
        string header = EventMessages.AddressingHeader(EventMessages.PullMessagesAction, new Uri("http://192.0.2.10/onvif/events/pull/1"));

        XElement wrapped = XElement.Parse($"<h>{header}</h>");
        Assert.Equal([EventMessages.PullMessagesAction, "http://192.0.2.10/onvif/events/pull/1"], wrapped.Elements().Select(element => element.Value));
        Assert.All(wrapped.Elements(), element => Assert.Equal("http://www.w3.org/2005/08/addressing", element.Name.NamespaceName));
    }

    [Fact]
    public void A_pull_reply_gives_a_changed_property_with_its_time_source_and_data()
    {
        string reply = Reply(Message("tns1:RuleEngine/CellMotionDetector/Motion", "2026-10-24T08:00:12.250Z", "Changed", MotionSource, "<tt:SimpleItem Name=\"IsMotion\" Value=\"true\"/>"));

        PullMessagesResult result = EventMessages.ParsePullMessages(reply);

        CameraNotification note = Assert.Single(result.Notifications);
        Assert.Equal(0, result.Unreadable);
        Assert.Equal("tns1:RuleEngine/CellMotionDetector/Motion", note.Topic);
        Assert.Equal(PropertyOperation.Changed, note.Operation);
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 8, 0, 12, 250, TimeSpan.Zero), note.UtcTime);
        Assert.Equal([new KeyValuePair<string, string>("VideoSourceConfigurationToken", "source")], note.Source);
        Assert.Equal([new KeyValuePair<string, string>("IsMotion", "true")], note.Data);
    }

    [Fact]
    public void A_pull_reply_gives_an_initialized_property()
    {
        string reply = Reply(Message("tns1:RuleEngine/CellMotionDetector/Motion", "2026-10-24T08:00:00Z", "Initialized", MotionSource, "<tt:SimpleItem Name=\"IsMotion\" Value=\"false\"/>"));

        CameraNotification note = Assert.Single(EventMessages.ParsePullMessages(reply).Notifications);

        Assert.Equal(PropertyOperation.Initialized, note.Operation);
    }

    [Fact]
    public void A_message_with_no_property_operation_is_a_pulse()
    {
        string reply = Reply(Message("tns1:RuleEngine/ObjectDetector/Person", "2026-10-24T08:00:00Z", null, MotionSource, "<tt:SimpleItem Name=\"ObjectId\" Value=\"7\"/><tt:ElementItem Name=\"BoundingBox\"><tt:BoundingBox left=\"0\"/></tt:ElementItem>"));

        CameraNotification note = Assert.Single(EventMessages.ParsePullMessages(reply).Notifications);

        Assert.Equal(PropertyOperation.None, note.Operation);
        Assert.Equal([new KeyValuePair<string, string>("ObjectId", "7")], note.Data);
    }

    [Fact]
    public void A_message_that_cannot_be_read_is_counted_and_the_others_are_kept()
    {
        string broken = "<wsnt:NotificationMessage><wsnt:Message><tt:Message UtcTime=\"2026-10-24T08:00:00Z\"/></wsnt:Message></wsnt:NotificationMessage>";
        string reply = Reply(
            broken,
            Message("tns1:Device/Trigger/DigitalInput", "2026-10-24T08:00:01Z", "Changed", MotionSource, "<tt:SimpleItem Name=\"LogicalState\" Value=\"true\"/>"),
            "<wsnt:NotificationMessage><wsnt:Topic>tns1:A/B</wsnt:Topic></wsnt:NotificationMessage>");

        PullMessagesResult result = EventMessages.ParsePullMessages(reply);

        Assert.Single(result.Notifications);
        Assert.Equal(2, result.Unreadable);
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("")]
    [InlineData("<a><b></a>")]
    public void A_reply_that_is_not_xml_gives_nothing_and_counts_as_one_unreadable(string reply)
    {
        PullMessagesResult result = EventMessages.ParsePullMessages(reply);

        Assert.Empty(result.Notifications);
        Assert.Equal(1, result.Unreadable);
    }

    [Theory]
    [InlineData("2026-10-24T08:00:12Z")]
    [InlineData("2026-10-24T08:00:12")]
    [InlineData("2026-10-24T08:00:12.000Z")]
    [InlineData("2026-10-24T10:00:12+02:00")]
    public void The_utc_time_is_read_with_and_without_a_trailing_z(string text)
    {
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 8, 0, 12, TimeSpan.Zero), EventMessages.ParseUtcTime(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    public void A_time_that_cannot_be_read_is_none(string? text)
    {
        Assert.Null(EventMessages.ParseUtcTime(text));
    }

    [Fact]
    public void A_huge_message_is_cut_down()
    {
        string source = string.Concat(Enumerable.Range(0, 100).Select(i => $"<tt:SimpleItem Name=\"n{i}\" Value=\"{new string('v', 1000)}\"/>"));
        CameraNotification note = Assert.Single(EventMessages.ParsePullMessages(Reply(Message("tns1:A/B", "2026-10-24T08:00:00Z", null, source, string.Empty))).Notifications);

        Assert.Equal(32, note.Source.Count);
        Assert.All(note.Source, item => Assert.Equal(256, item.Value.Length));
    }

    [Fact]
    public void The_subscription_address_is_read_from_the_reference()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tev:CreatePullPointSubscriptionResponse xmlns:tev="http://www.onvif.org/ver10/events/wsdl" xmlns:wsa="http://www.w3.org/2005/08/addressing">
            <tev:SubscriptionReference><wsa:Address>http://192.0.2.10:8460/onvif/events/pull/abc</wsa:Address></tev:SubscriptionReference></tev:CreatePullPointSubscriptionResponse></s:Body></s:Envelope>
            """;

        Assert.Equal(new Uri("http://192.0.2.10:8460/onvif/events/pull/abc"), EventMessages.ParseSubscriptionAddress(Reply));
        Assert.Null(EventMessages.ParseSubscriptionAddress("<a/>"));
        Assert.Null(EventMessages.ParseSubscriptionAddress(Reply.Replace("http://192.0.2.10:8460", "ftp://192.0.2.10", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_life_a_camera_gives_a_subscription_is_its_termination_less_its_own_current_time()
    {
        // The camera's clock is an hour off the server's: only the difference of its two times counts.
        const string Created = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tev:CreatePullPointSubscriptionResponse xmlns:tev="http://www.onvif.org/ver10/events/wsdl" xmlns:wsnt="http://docs.oasis-open.org/wsn/b-2" xmlns:wsa="http://www.w3.org/2005/08/addressing">
            <tev:SubscriptionReference><wsa:Address>http://192.0.2.10/onvif/events/pull/abc</wsa:Address></tev:SubscriptionReference>
            <wsnt:CurrentTime>2026-11-23T04:00:00Z</wsnt:CurrentTime><wsnt:TerminationTime>2026-11-23T04:01:30Z</wsnt:TerminationTime></tev:CreatePullPointSubscriptionResponse></s:Body></s:Envelope>
            """;
        const string Renewed = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><wsnt:RenewResponse xmlns:wsnt="http://docs.oasis-open.org/wsn/b-2">
            <wsnt:TerminationTime>2026-11-23T04:02:00Z</wsnt:TerminationTime><wsnt:CurrentTime>2026-11-23T04:00:00Z</wsnt:CurrentTime></wsnt:RenewResponse></s:Body></s:Envelope>
            """;

        Assert.Equal(TimeSpan.FromSeconds(90), EventMessages.ParseLife(Created));
        Assert.Equal(TimeSpan.FromSeconds(120), EventMessages.ParseLife(Renewed));
    }

    [Fact]
    public void A_reply_without_both_times_gives_no_life_and_one_already_over_a_life_of_zero()
    {
        const string NoCurrent = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><wsnt:RenewResponse xmlns:wsnt="http://docs.oasis-open.org/wsn/b-2">
            <wsnt:TerminationTime>2026-11-23T04:02:00Z</wsnt:TerminationTime></wsnt:RenewResponse></s:Body></s:Envelope>
            """;
        const string Over = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><wsnt:RenewResponse xmlns:wsnt="http://docs.oasis-open.org/wsn/b-2">
            <wsnt:TerminationTime>2026-11-23T04:00:00Z</wsnt:TerminationTime><wsnt:CurrentTime>2026-11-23T04:00:00Z</wsnt:CurrentTime></wsnt:RenewResponse></s:Body></s:Envelope>
            """;

        Assert.Null(EventMessages.ParseLife(NoCurrent));
        Assert.Equal(TimeSpan.Zero, EventMessages.ParseLife(Over));
        Assert.Null(EventMessages.ParseLife("not xml"));
        Assert.Null(EventMessages.ParseLife("<RenewResponse><TerminationTime>soon</TerminationTime><CurrentTime>now</CurrentTime></RenewResponse>"));
    }

    [Fact]
    public void The_events_address_is_read_from_the_capabilities()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetCapabilitiesResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><tds:Capabilities>
            <tt:Device><tt:XAddr>http://192.0.2.10/onvif/device_service</tt:XAddr></tt:Device><tt:Events><tt:XAddr>http://192.0.2.10/onvif/events</tt:XAddr></tt:Events>
            </tds:Capabilities></tds:GetCapabilitiesResponse></s:Body></s:Envelope>
            """;

        Assert.Equal(new Uri("http://192.0.2.10/onvif/events"), EventMessages.ParseCapabilityAddress(Reply));
        Assert.Null(EventMessages.ParseCapabilityAddress(Reply.Replace("tt:Events", "tt:Other", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_topic_set_lists_each_topic_with_the_names_of_its_items_and_no_values()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tev:GetEventPropertiesResponse xmlns:tev="http://www.onvif.org/ver10/events/wsdl">
            <wstop:TopicSet xmlns:wstop="http://docs.oasis-open.org/wsn/t-1" xmlns:tns1="http://www.onvif.org/ver10/topics" xmlns:tt="http://www.onvif.org/ver10/schema">
              <tns1:RuleEngine><CellMotionDetector><Motion wstop:topic="true"><tt:MessageDescription IsProperty="true">
                <tt:Source><tt:SimpleItemDescription Name="VideoSourceConfigurationToken" Type="tt:ReferenceToken"/></tt:Source>
                <tt:Data><tt:SimpleItemDescription Name="IsMotion" Type="xs:boolean"/></tt:Data></tt:MessageDescription></Motion></CellMotionDetector></tns1:RuleEngine>
              <tns1:VideoSource><MotionAlarm wstop:topic="true"><tt:MessageDescription IsProperty="false"><tt:Data><tt:SimpleItemDescription Name="State" Type="xs:boolean"/></tt:Data></tt:MessageDescription></MotionAlarm></tns1:VideoSource>
            </wstop:TopicSet></tev:GetEventPropertiesResponse></s:Body></s:Envelope>
            """;

        IReadOnlyList<AdvertisedTopic> topics = EventMessages.ParseTopicSet(Reply);

        Assert.Equal(2, topics.Count);
        Assert.Equal(("RuleEngine/CellMotionDetector/Motion", true, "VideoSourceConfigurationToken", "IsMotion"), (topics[0].Path, topics[0].IsProperty, topics[0].SourceNames.Single(), topics[0].DataNames.Single()));
        Assert.Equal(("VideoSource/MotionAlarm", false), (topics[1].Path, topics[1].IsProperty));
        Assert.Empty(EventMessages.ParseTopicSet("<a/>"));
    }
}
