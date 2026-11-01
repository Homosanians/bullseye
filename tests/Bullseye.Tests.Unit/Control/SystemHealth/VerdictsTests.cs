using Bullseye.Control.Domain.SystemHealth;

namespace Bullseye.Tests.Unit.Control.SystemHealth;

public class VerdictsTests
{
    private static readonly BoxWindow CalmBox = new(
        WriteQueueShare: 0.1, PressureCpu: 2, PressureIo: 3, PressureMemory: 0,
        GpuBusy: null, DetectionDevice: "openvino-gpu", MediaReachable: true, AiReachable: true);

    private static CameraWindow Camera(
        string id,
        double? slowDisk = 0, double? tooLarge = 0, double? writerStopped = 0,
        double? receivedFps = 15, double? usualFps = 15, long reconnects = 0,
        bool detecting = false, double? skipped = null, double? inferenceMs = null) =>
        new(id, $"Camera {id}", slowDisk, tooLarge, writerStopped, receivedFps, usualFps,
            reconnects, detecting, skipped, inferenceMs);

    // Recording

    [Fact]
    public void Every_camera_writing_every_frame_reads_as_all_recording()
    {
        Verdict verdict = Verdicts.Recording(CalmBox, [Camera("a"), Camera("b"), Camera("c")]);

        Assert.Equal(VerdictState.Ok, verdict.State);
        Assert.Equal("All 3 cameras recording every frame", verdict.Sentence);
        Assert.Null(verdict.Evidence);
        Assert.Empty(verdict.CameraIds);
    }

    [Fact]
    public void One_camera_recording_reads_in_the_singular()
    {
        Verdict verdict = Verdicts.Recording(CalmBox, [Camera("a")]);

        Assert.Equal(VerdictState.Ok, verdict.State);
        Assert.Equal("1 camera recording every frame", verdict.Sentence);
    }

    [Fact]
    public void No_cameras_reads_as_nothing_to_record()
    {
        Verdict verdict = Verdicts.Recording(CalmBox, []);

        Assert.Equal(VerdictState.Ok, verdict.State);
        Assert.Equal("No cameras to record", verdict.Sentence);
    }

    [Fact]
    public void A_write_queue_past_half_its_budget_warns_the_disk_is_near_its_limit()
    {
        Verdict verdict = Verdicts.Recording(CalmBox with { WriteQueueShare = 0.6 }, [Camera("a")]);

        Assert.Equal(VerdictState.Warning, verdict.State);
        Assert.Equal("Recording keeps up, but the disk is close to its limit", verdict.Sentence);
    }

    [Fact]
    public void High_io_pressure_without_drops_warns_and_quotes_the_disk_stall()
    {
        Verdict verdict = Verdicts.Recording(CalmBox with { PressureIo = 34.6 }, [Camera("a")]);

        Assert.Equal(VerdictState.Warning, verdict.State);
        Assert.Equal("Recording keeps up, but the disk is close to its limit", verdict.Sentence);
        Assert.Equal("Work waited for the disk 35% of the last 10 minutes.", verdict.Evidence);
    }

    [Fact]
    public void Dropped_frames_name_the_cameras_and_the_worst_cause()
    {
        CameraWindow[] cameras =
        [
            Camera("a", slowDisk: 40, tooLarge: 5),
            Camera("b"),
            Camera("c", slowDisk: 10, tooLarge: 20),
        ];

        Verdict verdict = Verdicts.Recording(CalmBox, cameras);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal("2 cameras dropped frames: disk too slow", verdict.Sentence);
        Assert.Equal(["a", "c"], verdict.CameraIds);
    }

    [Fact]
    public void One_camera_dropping_reads_in_the_singular_with_its_cause()
    {
        Verdict tooLarge = Verdicts.Recording(CalmBox, [Camera("a", tooLarge: 3), Camera("b")]);
        Verdict stopped = Verdicts.Recording(CalmBox, [Camera("a", writerStopped: 1)]);

        Assert.Equal("1 camera dropped frames: write queue too small", tooLarge.Sentence);
        Assert.Equal("1 camera dropped frames: writer stopped", stopped.Sentence);
    }

    [Fact]
    public void Lost_frames_never_read_as_all_well()
    {
        CameraWindow[] cameras = [Camera("a", slowDisk: null, tooLarge: null, writerStopped: 0.5), Camera("b")];

        Verdict verdict = Verdicts.Recording(CalmBox, cameras);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal(["a"], verdict.CameraIds);
    }

    [Theory]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    public void A_reset_counter_on_one_cause_does_not_hide_drops_on_another(double broken)
    {
        Verdict verdict = Verdicts.Recording(CalmBox, [Camera("a", slowDisk: broken, tooLarge: 3)]);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal("1 camera dropped frames: write queue too small", verdict.Sentence);
        Assert.Equal(["a"], verdict.CameraIds);
    }

    [Fact]
    public void An_unreachable_media_core_is_a_problem_for_every_camera()
    {
        BoxWindow box = CalmBox with { MediaReachable = false, PressureIo = 45 };

        Verdict verdict = Verdicts.Recording(box, [Camera("a"), Camera("b")]);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal("Recording is not running", verdict.Sentence);
        Assert.Equal(["a", "b"], verdict.CameraIds);
        Assert.Equal("Work waited for the disk 45% of the last 10 minutes.", verdict.Evidence);
    }

    [Fact]
    public void Recording_that_keeps_up_quotes_no_stall()
    {
        Verdict verdict = Verdicts.Recording(CalmBox with { PressureCpu = 60 }, [Camera("a"), Camera("b")]);

        Assert.Equal(VerdictState.Ok, verdict.State);
        Assert.Null(verdict.Evidence);
    }

    [Fact]
    public void Unknown_drop_counters_are_not_a_loss()
    {
        Verdict verdict = Verdicts.Recording(
            CalmBox, [Camera("a", slowDisk: null, tooLarge: null, writerStopped: null)]);

        Assert.Equal(VerdictState.Ok, verdict.State);
    }

    [Fact]
    public void Drops_quote_the_strongest_stall_as_evidence()
    {
        BoxWindow box = CalmBox with { PressureCpu = 25, PressureIo = 61.4, PressureMemory = 30 };

        Verdict verdict = Verdicts.Recording(box, [Camera("a", slowDisk: 9)]);

        Assert.Equal("Work waited for the disk 61% of the last 10 minutes.", verdict.Evidence);
    }

    [Fact]
    public void Memory_stall_reads_as_memory()
    {
        BoxWindow box = CalmBox with { PressureMemory = 22 };

        Verdict verdict = Verdicts.Recording(box, [Camera("a", slowDisk: 9)]);

        Assert.Equal("Work waited for the memory 22% of the last 10 minutes.", verdict.Evidence);
    }

    [Fact]
    public void Camera_link_alone_is_a_warning_not_a_loss()
    {
        CameraWindow[] cameras = [Camera("a", receivedFps: 9, usualFps: 15), Camera("b"), Camera("c", reconnects: 2)];

        Verdict verdict = Verdicts.Recording(CalmBox, cameras);

        Assert.Equal(VerdictState.Warning, verdict.State);
        Assert.Equal("2 cameras receive fewer frames than usual: camera link", verdict.Sentence);
        Assert.Equal(["a", "c"], verdict.CameraIds);
    }

    [Fact]
    public void One_camera_on_a_weak_link_reads_in_the_singular()
    {
        Verdict verdict = Verdicts.Recording(CalmBox, [Camera("a", receivedFps: 5, usualFps: 15), Camera("b")]);

        Assert.Equal("1 camera receives fewer frames than usual: camera link", verdict.Sentence);
    }

    [Fact]
    public void Drops_outrank_a_weak_camera_link()
    {
        CameraWindow[] cameras = [Camera("a", receivedFps: 5, usualFps: 15), Camera("b", slowDisk: 2)];

        Verdict verdict = Verdicts.Recording(CalmBox, cameras);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal(["b"], verdict.CameraIds);
    }

    [Fact]
    public void A_slightly_lower_frame_rate_is_not_a_link_problem()
    {
        Verdict verdict = Verdicts.Recording(CalmBox, [Camera("a", receivedFps: 13, usualFps: 15)]);

        Assert.Equal(VerdictState.Ok, verdict.State);
    }

    // Detection

    [Fact]
    public void No_camera_asking_for_detection_reads_as_off()
    {
        Verdict verdict = Verdicts.Detection(CalmBox with { AiReachable = false }, [Camera("a")]);

        Assert.Equal(VerdictState.Ok, verdict.State);
        Assert.Equal("Detection is off", verdict.Sentence);
        Assert.Empty(verdict.CameraIds);
    }

    [Fact]
    public void Every_camera_analysed_reads_as_all_well()
    {
        Verdict verdict = Verdicts.Detection(
            CalmBox, [Camera("a", detecting: true, skipped: 1), Camera("b", detecting: true, skipped: null)]);

        Assert.Equal(VerdictState.Ok, verdict.State);
        Assert.Equal("Every camera analysed as asked", verdict.Sentence);
        Assert.Null(verdict.Evidence);
    }

    [Fact]
    public void An_unreachable_ai_host_while_cameras_ask_is_a_problem()
    {
        CameraWindow[] cameras = [Camera("a", detecting: true), Camera("b"), Camera("c", detecting: true)];

        Verdict verdict = Verdicts.Detection(CalmBox with { AiReachable = false }, cameras);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal("Detection is not running", verdict.Sentence);
        Assert.Equal(["a", "c"], verdict.CameraIds);
    }

    [Fact]
    public void Skipping_a_small_share_warns_the_detector_is_at_capacity()
    {
        CameraWindow[] cameras =
        [
            Camera("a", detecting: true, skipped: 12, inferenceMs: 48.4),
            Camera("b", detecting: true, skipped: 2),
            Camera("c", detecting: true, skipped: 6),
        ];

        Verdict verdict = Verdicts.Detection(CalmBox, cameras);

        Assert.Equal(VerdictState.Warning, verdict.State);
        Assert.Equal("Detector is at capacity: 2 cameras skip frames", verdict.Sentence);
        Assert.Equal(["a", "c"], verdict.CameraIds);
        Assert.Equal("Detection takes 48 ms a frame.", verdict.Evidence);
    }

    [Fact]
    public void Skipping_most_frames_is_a_problem()
    {
        CameraWindow[] cameras =
        [
            Camera("a", detecting: true, skipped: 70),
            Camera("b", detecting: true, skipped: 10),
        ];

        Verdict verdict = Verdicts.Detection(CalmBox, cameras);

        Assert.Equal(VerdictState.Problem, verdict.State);
        Assert.Equal("1 camera skips most of its frames", verdict.Sentence);
        Assert.Equal(["a"], verdict.CameraIds);
    }

    [Fact]
    public void Several_cameras_skipping_most_frames_read_in_the_plural()
    {
        CameraWindow[] cameras =
        [
            Camera("a", detecting: true, skipped: 70),
            Camera("b", detecting: true, skipped: 55),
        ];

        Verdict verdict = Verdicts.Detection(CalmBox, cameras);

        Assert.Equal("2 cameras skip most of their frames", verdict.Sentence);
    }

    [Fact]
    public void Detection_on_a_stalled_cpu_says_so_with_the_inference_time()
    {
        BoxWindow box = CalmBox with { DetectionDevice = "OpenVINO-CPU", PressureCpu = 41.2 };
        CameraWindow[] cameras =
        [
            Camera("a", detecting: true, skipped: 20, inferenceMs: 80),
            Camera("b", detecting: true, skipped: 30, inferenceMs: 95.6),
        ];

        Verdict verdict = Verdicts.Detection(box, cameras);

        Assert.Equal(
            "Detection runs on the CPU and takes 96 ms a frame. Work waited for the CPU 41% of the last 10 minutes.",
            verdict.Evidence);
    }

    [Fact]
    public void Detection_on_a_stalled_cpu_without_an_inference_time_still_names_the_cpu()
    {
        BoxWindow box = CalmBox with { DetectionDevice = "cpu", PressureCpu = 30 };

        Verdict verdict = Verdicts.Detection(box, [Camera("a", detecting: true, skipped: 20)]);

        Assert.Equal(
            "Detection runs on the CPU. Work waited for the CPU 30% of the last 10 minutes.",
            verdict.Evidence);
    }

    [Fact]
    public void The_detector_time_quoted_is_the_slowest_known_among_skipping_cameras()
    {
        CameraWindow[] cameras =
        [
            Camera("a", detecting: true, skipped: 30, inferenceMs: null),
            Camera("b", detecting: true, skipped: 10, inferenceMs: 72.2),
            Camera("c", detecting: true, skipped: 20, inferenceMs: 40),
            Camera("d", detecting: true, skipped: 1, inferenceMs: 200),
        ];

        Verdict verdict = Verdicts.Detection(CalmBox, cameras);

        Assert.Equal("Detection takes 72 ms a frame.", verdict.Evidence);
    }

    [Fact]
    public void A_nearly_full_gpu_is_the_detection_evidence()
    {
        BoxWindow box = CalmBox with { GpuBusy = 0.934 };

        Verdict verdict = Verdicts.Detection(box, [Camera("a", detecting: true, skipped: 20, inferenceMs: 30)]);

        Assert.Equal("The GPU was 93% busy.", verdict.Evidence);
    }

    [Fact]
    public void A_skipping_detector_without_a_known_time_falls_back_to_the_box_stall()
    {
        BoxWindow box = CalmBox with { PressureMemory = 27 };

        Verdict verdict = Verdicts.Detection(box, [Camera("a", detecting: true, skipped: 20)]);

        Assert.Equal("Work waited for the memory 27% of the last 10 minutes.", verdict.Evidence);
    }
}
