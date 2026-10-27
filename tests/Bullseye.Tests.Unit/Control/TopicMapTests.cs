using System.Text;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;

namespace Bullseye.Tests.Unit.Control;

public class TopicMapTests
{
    private static TopicMap Built { get; } = TopicMaps.Builtin();

    [Fact]
    public void A_standard_motion_topic_resolves_to_onvif_profile_t_motion_as_a_state()
    {
        TopicRule rule = Built.Resolve(TopicMap.Generic, "tns1:RuleEngine/CellMotionDetector/Motion");

        Assert.Equal((CameraEventSources.ProfileT, CameraEventKinds.Motion, TopicShape.State, "IsMotion"), (rule.Source, rule.Kind, rule.Shape, rule.StateProperty));
        Assert.Null(rule.EndAfter);
    }

    [Theory]
    [InlineData("tns1:RuleEngine/CellMotionDetector/Motion")]
    [InlineData("RuleEngine/CellMotionDetector/Motion")]
    [InlineData("ns:ruleengine/CELLMOTIONDETECTOR/motion")]
    [InlineData("tns1:RuleEngine/tnsx:CellMotionDetector/Motion")]
    [InlineData("  tns1:RuleEngine/CellMotionDetector/Motion/ ")]
    public void Namespace_prefixes_and_case_do_not_change_the_match(string topic)
    {
        TopicRule rule = Built.Resolve(TopicMap.Generic, topic);

        Assert.Equal((CameraEventSources.ProfileT, CameraEventKinds.Motion), (rule.Source, rule.Kind));
    }

    [Fact]
    public void A_vendor_entry_wins_over_the_generic_one()
    {
        TopicMap map = Load("""
            { "generic": [ { "topic": "RuleEngine/CellMotionDetector/Motion", "source": "onvif_profile_t", "kind": "motion", "shape": "state", "stateProperty": "IsMotion" } ],
              "vendors": [ { "name": "acme", "manufacturers": ["acme"], "rules": [ { "topic": "RuleEngine/CellMotionDetector/Motion", "source": "onvif_profile_t", "kind": "tamper", "shape": "pulse", "endAfterSeconds": 3 } ] } ] }
            """);

        TopicRule vendor = map.Resolve("acme", "tns1:RuleEngine/CellMotionDetector/Motion");
        TopicRule generic = map.Resolve(TopicMap.Generic, "tns1:RuleEngine/CellMotionDetector/Motion");
        TopicRule other = map.Resolve("someone-else", "tns1:RuleEngine/CellMotionDetector/Motion");

        Assert.Equal((CameraEventKinds.Tamper, TopicShape.Pulse, TimeSpan.FromSeconds(3)), (vendor.Kind, vendor.Shape, vendor.EndAfter));
        Assert.Equal(CameraEventKinds.Motion, generic.Kind);
        Assert.Equal(CameraEventKinds.Motion, other.Kind);
    }

    [Fact]
    public void A_topic_with_no_rule_becomes_a_vendor_kind_in_onvif_profile_t()
    {
        TopicRule rule = Built.Resolve(TopicMap.Generic, "tns1:RuleEngine/tnsx:CellMotion");

        Assert.Equal((CameraEventSources.ProfileT, "vendor.RuleEngine/CellMotion", TopicShape.Pulse, TimeSpan.FromSeconds(10)), (rule.Source, rule.Kind, rule.Shape, rule.EndAfter));
        Assert.False(rule.Mapped);
        Assert.Null(rule.Alternates);
    }

    [Fact]
    public void The_two_motion_topics_are_named_alternates_and_no_other_topics_that_share_a_kind_are()
    {
        TopicRule cell = Built.Resolve(TopicMap.Generic, "tns1:RuleEngine/CellMotionDetector/Motion");
        TopicRule alarm = Built.Resolve("hikvision", "tns1:VideoSource/MotionAlarm");

        Assert.True(cell.Mapped);
        Assert.Equal("motion", cell.Alternates);
        Assert.Equal("motion", alarm.Alternates);
        Assert.All(
            ["Device/Trigger/DigitalInput", "Device/IO/VirtualPort", "RuleEngine/TamperDetector/Tamper", "VideoSource/GlobalSceneChange/ImagingService"],
            topic => Assert.Null(Built.Resolve(TopicMap.Generic, topic).Alternates));
    }

    [Theory]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" } ], "alternates": [ { "name": "x", "topics": ["A", "B"] } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" }, { "topic": "B", "source": "onvif_profile_t", "kind": "y", "shape": "state", "stateProperty": "On" } ], "alternates": [ { "name": "x", "topics": ["A", "B"] } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" }, { "topic": "B", "source": "onvif_profile_t", "kind": "x", "shape": "pulse" } ], "alternates": [ { "name": "x", "topics": ["A", "B"] } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" } ], "alternates": [ { "name": "x", "topics": ["A"] } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" }, { "topic": "B", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" }, { "topic": "C", "source": "onvif_profile_t", "kind": "x", "shape": "state", "stateProperty": "On" } ], "alternates": [ { "name": "x", "topics": ["A", "B"] }, { "name": "y", "topics": ["B", "C"] } ] }""")]
    public void Alternates_that_are_not_state_topics_of_one_source_and_kind_are_refused(string json)
    {
        Assert.Throws<InvalidDataException>(() => Load(json));
    }

    [Fact]
    public void A_topic_with_odd_characters_gives_a_bounded_kind_without_them()
    {
        TopicRule rule = Built.Resolve(TopicMap.Generic, "tns1:A b@192.0.2.9:80/" + new string('x', 300));

        Assert.StartsWith("vendor.", rule.Kind, StringComparison.Ordinal);
        Assert.True(rule.Kind.Length <= "vendor.".Length + 80);
        Assert.DoesNotContain('@', rule.Kind);
        Assert.DoesNotContain(' ', rule.Kind);
    }

    [Fact]
    public void No_topic_maps_to_two_sources()
    {
        string json = """
            { "generic": [ { "topic": "A/B", "source": "onvif_profile_t", "kind": "motion", "shape": "pulse" } ],
              "vendors": [ { "name": "acme", "manufacturers": ["acme"], "rules": [ { "topic": "tns1:a/b", "source": "onvif_profile_m", "kind": "person", "shape": "pulse" } ] } ] }
            """;

        Assert.Throws<InvalidDataException>(() => Load(json));
        Assert.DoesNotContain(
            Built.Rules.GroupBy(pair => pair.Rule.Topic.ToLowerInvariant()),
            group => group.Select(pair => pair.Rule.Source).Distinct().Count() > 1);
    }

    [Fact]
    public void The_file_loads_and_every_rule_names_a_known_source()
    {
        Assert.NotEmpty(Built.Rules);
        Assert.All(Built.Rules, pair =>
        {
            Assert.True(CameraEventSources.IsKnown(pair.Rule.Source));
            Assert.Equal(pair.Rule.Shape == TopicShape.State, pair.Rule.StateProperty is not null);
        });
        Assert.Contains("dahua", Built.Vendors);
        Assert.Contains("hikvision", Built.Vendors);
        Assert.Contains("nvt", Built.Vendors);
    }

    [Fact]
    public void The_generic_entry_holds_the_standard_topics_and_the_vendor_entries_of_real_cameras_hold_none_yet()
    {
        string[] standard =
        [
            "RuleEngine/CellMotionDetector/Motion", "VideoSource/MotionAlarm", "RuleEngine/TamperDetector/Tamper", "VideoSource/GlobalSceneChange/ImagingService",
            "AudioAnalytics/Audio/DetectedSound", "Device/Trigger/DigitalInput", "Device/IO/VirtualPort", "RuleEngine/LineDetector/Crossed", "RuleEngine/FieldDetector/ObjectsInside",
        ];

        Assert.Equal(standard.Order(StringComparer.Ordinal), Built.Rules.Where(pair => pair.Entry == TopicMap.Generic).Select(pair => pair.Rule.Topic).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Built.Rules, pair => pair.Entry is "dahua" or "hikvision" or "nvt");
        Assert.Equal(CameraEventSources.ProfileM, Built.Resolve(TopicMap.Generic, "RuleEngine/LineDetector/Crossed").Source);
        Assert.Equal(CameraEventKinds.Intrusion, Built.Resolve(TopicMap.Generic, "RuleEngine/FieldDetector/ObjectsInside").Kind);
    }

    [Theory]
    [InlineData("Dahua Technology", "dahua")]
    [InlineData("HIKVISION", "hikvision")]
    [InlineData("NVT", "nvt")]
    [InlineData("CameraSim", "camerasim")]
    [InlineData("Somebody Else", "generic")]
    [InlineData("", "generic")]
    public void The_manufacturer_string_finds_the_vendor_entry(string manufacturer, string vendor)
    {
        Assert.Equal(vendor, Built.VendorOf(manufacturer));
    }

    [Theory]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "nonsense", "kind": "x", "shape": "pulse" } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "state" } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "wobble" } ] }""")]
    [InlineData("""{ "generic": [ { "topic": "A", "source": "onvif_profile_t", "kind": "x", "shape": "pulse" }, { "topic": "tns1:a", "source": "onvif_profile_t", "kind": "y", "shape": "pulse" } ] }""")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void A_file_that_cannot_be_used_is_refused(string json)
    {
        Assert.Throws<InvalidDataException>(() => Load(json));
    }

    private static TopicMap Load(string json) => TopicMap.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));
}
