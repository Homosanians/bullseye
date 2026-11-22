using System.Text.Json;
using Bullseye.Control.Domain.Health;
using Bullseye.Control.Domain.Settings;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The seven health thresholds, the retired <c>events.offline_after</c>, and which streams a camera is judged on.</summary>
public class HealthSettingsTests
{
    private static EffectiveSettings Defaults => BuiltInDefaults.Settings;

    [Fact]
    public void DefaultsAreTheOwners()
    {
        EffectiveSettings s = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty).Settings;

        Assert.Equal(TimeSpan.FromSeconds(30), s.StreamDownAfter);
        Assert.Equal(3, s.FlapCount);
        Assert.Equal(TimeSpan.FromSeconds(600), s.FlapWindow);
        Assert.Equal(2, s.LostMinutesPerHour);
        Assert.Equal(2, s.GroupCount);
        Assert.Equal(TimeSpan.FromSeconds(60), s.GroupWindow);
        Assert.Equal(TimeSpan.FromSeconds(300), s.MergeWithin);
    }

    [Theory]
    [InlineData(SettingPaths.HealthGroupCount)]
    [InlineData(SettingPaths.HealthGroupWindow)]
    public void GroupSettingsAreGlobalOnly(string path)
    {
        SettingsLayer camera = path == SettingPaths.HealthGroupCount
            ? new SettingsLayer { GroupCount = 3 }
            : new SettingsLayer { GroupWindow = TimeSpan.FromSeconds(60) };

        Assert.Contains(SettingsValidator.Validate(camera, SettingLayer.Camera), problem => problem.Path == path);
        Assert.Empty(SettingsValidator.Validate(camera, SettingLayer.Global));
    }

    [Fact]
    public void CameraOverridesStreamDownAfter()
    {
        var global = new SettingsLayer { StreamDownAfter = TimeSpan.FromSeconds(30) };
        var camera = new SettingsLayer { StreamDownAfter = TimeSpan.FromSeconds(90) };

        Assert.Equal(TimeSpan.FromSeconds(90), SettingsResolver.Resolve(Defaults, global, camera).Settings.StreamDownAfter);
    }

    [Fact]
    public void OldOfflineAfterIsRead()
    {
        var problems = new List<SettingProblem>();

        SettingsLayer layer = SettingsCodec.Parse("{\"events.offline_after\":120}", problems);

        Assert.Equal(TimeSpan.FromSeconds(120), layer.StreamDownAfter);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("{\"events.offline_after\":120,\"health.stream_down_after\":45}")]
    [InlineData("{\"health.stream_down_after\":45,\"events.offline_after\":120}")]
    public void NewNameWinsOverOld(string json)
    {
        var problems = new List<SettingProblem>();

        SettingsLayer layer = SettingsCodec.Parse(json, problems);

        Assert.Equal(TimeSpan.FromSeconds(45), layer.StreamDownAfter);
        Assert.Empty(problems);
    }

    [Fact]
    public void SaveRefusesOldName()
    {
        var problems = new List<SettingProblem>();
        var changes = new Dictionary<string, JsonElement> { ["events.offline_after"] = JsonSerializer.SerializeToElement(120) };

        SettingsLayer layer = SettingsCodec.Apply(SettingsLayer.Empty, changes, problems);

        Assert.Same(SettingsLayer.Empty, layer);
        Assert.Contains(problems, problem => problem.Path == "events.offline_after");
    }

    [Fact]
    public void TheNextSaveWritesTheNewName()
    {
        string json = SettingsCodec.ToJson(SettingsCodec.Parse("{\"events.offline_after\":120}", new List<SettingProblem>()));

        Assert.Equal("{\"health.stream_down_after\":120}", json);
    }

    [Fact]
    public void GroupThresholdClampsToTwo()
    {
        Assert.Equal(2, HealthGroups.Threshold(2, 3));
        Assert.Equal(3, HealthGroups.Threshold(5, 6));
        Assert.Equal(int.MaxValue, HealthGroups.Threshold(2, 1));
    }

    [Fact]
    public void NeverModeJudgesNothing()
    {
        Assert.Empty(HealthRoles.Of(Defaults with { Mode = RecordingMode.Never }, hasSub: true));
    }

    [Fact]
    public void MainOnlyRecordsMain()
    {
        IReadOnlyList<StreamDuty> duties = HealthRoles.Of(Defaults with { Mode = RecordingMode.Always, Streams = RecordedStreams.Main }, hasSub: true);

        Assert.Equal([(StreamRole.Main, true), (StreamRole.Sub, false)], duties.Select(duty => (duty.Stream, duty.Recorded)));
    }

    [Fact]
    public void AnalysisReadsTheSubStreamOnly()
    {
        EffectiveSettings detecting = Defaults with { DetectionEnabled = true };

        Assert.Equal([false, true], HealthRoles.Of(detecting, hasSub: true).Select(duty => duty.FeedsAnalysis));
        Assert.Equal([false], HealthRoles.Of(detecting, hasSub: false).Select(duty => duty.FeedsAnalysis));
    }
}
