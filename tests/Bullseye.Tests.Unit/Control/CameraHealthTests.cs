using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Health;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Control;

/// <summary>One fault, one problem, the widest first: each row of the precedence.</summary>
public class CameraHealthTests
{
    private static StreamHealth MainStream(bool recorded = true, bool down = false, bool flapping = false) =>
        new(new StreamDuty(StreamRole.Main, recorded, false), down, flapping);

    private static StreamHealth SubStream(bool recorded = true, bool down = false, bool flapping = false) =>
        new(new StreamDuty(StreamRole.Sub, recorded, true), down, flapping);

    [Fact]
    public void AllDownIsOffline()
    {
        Assert.Equal(
            new CameraProblem(SystemEventKinds.CameraOffline, EventSeverity.Error, null),
            CameraHealth.Judge([MainStream(down: true), SubStream(down: true)]));
        Assert.Equal(
            new CameraProblem(SystemEventKinds.CameraOffline, EventSeverity.Error, null),
            CameraHealth.Judge([MainStream(down: true)]));
    }

    [Fact]
    public void RecordedMainDownWithLiveSubIsNotRecordingError()
    {
        Assert.Equal(
            new CameraProblem(SystemEventKinds.CameraStreamDown, EventSeverity.Error, StreamRole.Main),
            CameraHealth.Judge([MainStream(down: true), SubStream(recorded: false)]));
    }

    [Fact]
    public void MainDownSubRecordedIsDegraded()
    {
        Assert.Equal(
            new CameraProblem(SystemEventKinds.RecordingDegraded, EventSeverity.Warning, StreamRole.Main),
            CameraHealth.Judge([MainStream(down: true), SubStream()]));
    }

    [Fact]
    public void MainFlappingSubRecordedIsDegradedNotFlapping()
    {
        Assert.Equal(
            new CameraProblem(SystemEventKinds.RecordingDegraded, EventSeverity.Warning, StreamRole.Main),
            CameraHealth.Judge([MainStream(flapping: true), SubStream()]));
    }

    [Fact]
    public void UnrecordedSubDownIsStreamDownWarning()
    {
        Assert.Equal(
            new CameraProblem(SystemEventKinds.CameraStreamDown, EventSeverity.Warning, StreamRole.Sub),
            CameraHealth.Judge([MainStream(), SubStream(recorded: false, down: true)]));
    }

    [Fact]
    public void FlappingAloneIsFlapping()
    {
        Assert.Equal(
            new CameraProblem(SystemEventKinds.CameraStreamFlapping, EventSeverity.Warning, StreamRole.Sub),
            CameraHealth.Judge([MainStream(), SubStream(flapping: true)]));
    }

    [Fact]
    public void NoDutiesIsNothing()
    {
        Assert.Null(CameraHealth.Judge([]));
        Assert.Null(CameraHealth.Judge([MainStream(), SubStream()]));
    }
}
