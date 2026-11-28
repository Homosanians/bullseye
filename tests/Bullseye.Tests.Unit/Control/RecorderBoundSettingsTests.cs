using Bullseye.Contracts.Media;
using Bullseye.Control.Domain.Settings;
using Google.Protobuf.Reflection;

namespace Bullseye.Tests.Unit.Control;

public class RecorderBoundSettingsTests
{
    private static readonly HashSet<string> NotSettings =
    [
        "DesiredConfiguration.version",
        "DesiredConfiguration.contract_revision",
        "DesiredConfiguration.cameras",

        // The cameras whose login cannot be opened: from the camera store, not from a setting.
        "DesiredConfiguration.kept_cameras",
        "DesiredConfiguration.global_retention",

        // The clips of cases: from the case store, not from a setting.
        "DesiredConfiguration.locked_ranges",
        "CameraSettings.id",
        "CameraSettings.user_name",
        "CameraSettings.password",
        "CameraSettings.streams",
        "CameraSettings.retention",

        // How a talk reaches the camera: from the camera store and what the camera offers, not from a setting.
        "CameraSettings.talk",
        "StreamSettings.role",

        // Raised by the camera store when a camera's encoder was set (Task 58), not by a setting.
        "StreamSettings.restart_generation",
        "StreamSettings.address",

        // Read only from a sender older than a project decision, or no longer read: no setting of this release feeds them.
        "RetentionSettings.event_days",
        "RetentionSettings.alert_hq_days",
        "RetentionSettings.event_percent",
    ];

    private static MessageDescriptor Message(string name) =>
        MediaCoreReflection.Descriptor.MessageTypes.Single(message => message.Name == name);

    [Fact]
    public void Every_recorder_bound_setting_is_a_setting_of_the_catalog_and_feeds_a_field_the_contract_has()
    {
        Assert.All(RecorderBoundSettings.All, binding =>
        {
            Assert.Contains(SettingCatalog.All, info => info.Path == binding.Path);
            string[] parts = binding.ContractField.Split('.');
            Assert.Contains(Message(parts[0]).Fields.InDeclarationOrder(), field => field.Name == parts[1]);
        });
        Assert.Equal(RecorderBoundSettings.All.Count, RecorderBoundSettings.All.Select(binding => binding.Path).Distinct().Count());
    }

    [Fact]
    public void Every_field_of_the_pushed_configuration_is_fed_by_a_setting_or_is_known_not_to_be_one()
    {
        string[] bound = [.. RecorderBoundSettings.All.Select(binding => binding.ContractField)];
        foreach (string name in new[] { "DesiredConfiguration", "CameraSettings", "StreamSettings", "RetentionSettings" })
        {
            foreach (FieldDescriptor field in Message(name).Fields.InDeclarationOrder())
            {
                string full = $"{name}.{field.Name}";
                Assert.True(
                    bound.Contains(full) || NotSettings.Contains(full),
                    $"{full} is new in the contract: say which setting feeds it in RecorderBoundSettings, or that none does in this test.");
            }
        }
    }

    [Theory]
    [InlineData(SettingPaths.RetentionTotalDays, "RetentionSettings.total_days")]
    [InlineData(SettingPaths.SegmentLength, "DesiredConfiguration.segment_seconds")]
    [InlineData(SettingPaths.MainSilenceTimeout, "StreamSettings.silence_seconds")]
    [InlineData(SettingPaths.Mode, "StreamSettings.recorded")]
    [InlineData(SettingPaths.HoldWindow, "RetentionSettings.hold_seconds")]
    [InlineData(SettingPaths.RetentionCapRegularHq, "RetentionSettings.cap_regular_hq_hours")]
    [InlineData(SettingPaths.RetentionCapEventLq, "RetentionSettings.cap_event_lq_hours")]
    [InlineData(SettingPaths.PreRoll, "RetentionSettings.hold_seconds")]
    [InlineData(SettingPaths.Plates, "CameraSettings.tier2_reads")]
    public void A_setting_lists_the_field_it_feeds(string path, string field)
    {
        Assert.Contains(RecorderBoundSettings.All, binding => binding.Path == path && binding.ContractField == field);
    }

    [Theory]
    [InlineData(SettingPaths.Jurisdiction)]
    [InlineData(SettingPaths.LogRules)]
    [InlineData(SettingPaths.CountedEvents)]
    public void A_control_plane_only_setting_is_not_bound(string path)
    {
        Assert.False(RecorderBoundSettings.IsBound(path));
    }
}
