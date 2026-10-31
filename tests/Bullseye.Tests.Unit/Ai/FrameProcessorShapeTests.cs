using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

public class FrameProcessorShapeTests
{
    [Fact]
    public async Task Every_stage_takes_a_frame_of_its_stage_without_blocking()
    {
        var rig = new PipelineRig();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        DecodedFrame frame = rig.Frame(1, PipelineRig.Walker(0.3));
        Detection[] detections = [new Detection(PipelineRig.Walker(0.3), 0.9f, "person", null)];

        Assert.Equal([Stage.Frames, Stage.Frames, Stage.Detections, Stage.TrackCrops], rig.Pipeline.Stages.Select(s => s.Consumes));
        foreach (IFrameProcessor stage in rig.Pipeline.Stages)
        {
            Assert.False(string.IsNullOrWhiteSpace(stage.Name));
            Detection[] given = stage.Consumes == Stage.Frames ? [] : detections;
            Task run = Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    stage.OnFrame(new AnalysisFrame("cam", frame, given));
                }
            });

            // A hundred frames of a 320 × 180 picture are milliseconds of work; a stage that waits on anything would not finish.
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
