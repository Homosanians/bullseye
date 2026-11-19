using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class InferenceWorkerTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeDetectorFactory _factory = new();
    private readonly InferenceWorker _worker;

    public InferenceWorkerTests()
    {
        _worker = new InferenceWorker(_factory, null, TimeProvider.System, NullLogger.Instance);
    }

    public void Dispose() => _worker.Dispose();

    private static DecodedFrame Frame(double seconds, byte fill = 0)
    {
        byte[] bgr = new byte[64 * 36 * 3];
        byte[] grey = new byte[160 * 90];
        bgr.AsSpan().Fill(fill);
        grey.AsSpan().Fill(fill);
        return new DecodedFrame(Start.AddSeconds(seconds), 64, 36, bgr, new GreyPlane(160, 90, grey));
    }

    [Fact]
    public async Task The_worker_takes_the_alert_zone_camera_first()
    {
        var served = new List<string>();
        var slots = new Dictionary<string, LatestFrameSlot>();
        foreach (string camera in (string[])["tier0", "confirmed", "alert", "tier0-later"])
        {
            var slot = new LatestFrameSlot(camera);
            slots[camera] = slot;
            _worker.Add(slot, (frame, _, _, _) =>
            {
                served.Add(slot.CameraId);
                slot.Return(frame);
            });
        }

        Task<string?> use = _worker.UseModelAsync("blob-a");
        slots["tier0"].Offer(Frame(1), DetectionPriority.TierZero, order: 1);
        slots["confirmed"].Offer(Frame(1), DetectionPriority.ConfirmedTrack, order: 2);
        slots["alert"].Offer(Frame(1), DetectionPriority.AlertZoneTrack, order: 3);
        slots["tier0-later"].Offer(Frame(1), DetectionPriority.TierZero, order: 4);

        while (_worker.Step())
        {
        }

        Assert.Equal(["alert", "confirmed", "tier0", "tier0-later"], served);
        Assert.True(use.IsCompleted);
        Assert.Null(await use);
        Assert.Equal(["blob-a"], _factory.Loads);
    }

    [Fact]
    public void DetectionPriority_TierZero_stays_zero()
    {
        // D3: the replay's priority sits below every live one by an explicit value; the live ones keep theirs.
        Assert.Equal(-1, (int)DetectionPriority.Replay);
        Assert.Equal(0, (int)DetectionPriority.TierZero);
        Assert.Equal(0, (int)default(DetectionPriority));
        // The second look's priority is below the replay's on purpose: every live one is above both.
        Assert.All(Enum.GetValues<DetectionPriority>().Where(p => p is not DetectionPriority.Replay and not DetectionPriority.Recheck), p => Assert.True(p > DetectionPriority.Replay));
        Assert.True(DetectionPriority.Recheck < DetectionPriority.Replay);
    }

    [Fact]
    public void A_newer_frame_replaces_one_not_yet_taken_and_the_older_is_counted_as_shed()
    {
        var slot = new LatestFrameSlot("cam");
        var delivered = new List<DateTimeOffset>();
        _worker.Add(slot, (frame, _, _, _) =>
        {
            delivered.Add(frame.Frame.At);
            slot.Return(frame);
        });
        _worker.UseModelAsync("blob-a");

        Assert.False(slot.Offer(Frame(1), DetectionPriority.TierZero, 1));
        Assert.True(slot.Offer(Frame(2), DetectionPriority.TierZero, 2));
        Assert.True(slot.Offer(Frame(3), DetectionPriority.TierZero, 3));
        while (_worker.Step())
        {
        }

        Assert.Equal([Start.AddSeconds(3)], delivered);
        Assert.Equal(2, slot.Shed);
        Assert.Equal(1, Assert.Single(_factory.Built).Calls);
    }

    [Fact]
    public void The_slot_swaps_pooled_buffers_and_copies_once()
    {
        var slot = new LatestFrameSlot("cam");
        var seen = new List<(byte Bgr, byte Grey, DateTimeOffset At)>();
        for (int i = 0; i < 100; i++)
        {
            DecodedFrame source = Frame(i, fill: (byte)i);
            slot.Offer(source, DetectionPriority.TierZero, i);

            // The decoder reuses its buffer for the next frame: the slot's copy must not change with it.
            MemoryMarshalArray(source.Bgr).AsSpan().Fill(0xEE);
            SlotFrame taken = slot.Take()!;
            seen.Add((taken.Frame.Bgr.Span[^1], taken.Frame.Grey.Pixels.Span[0], taken.Frame.At));
            Assert.False(source.Bgr.Span.Overlaps(taken.Frame.Bgr.Span));
            slot.Return(taken);
        }

        Assert.Equal(Enumerable.Range(0, 100).Select(i => ((byte)i, (byte)i, Start.AddSeconds(i))), seen);
        Assert.Equal(100, slot.Copies);
        Assert.Equal(1, slot.Buffers);

        // Waiting, being inferred and being used at once: never more than a handful of buffers, however long it runs.
        for (int i = 0; i < 100; i++)
        {
            slot.Offer(Frame(i), DetectionPriority.TierZero, i);
            SlotFrame inferring = slot.Take()!;
            slot.Offer(Frame(i + 0.5), DetectionPriority.TierZero, i);
            slot.Return(inferring);
            slot.Return(slot.Take()!);
        }

        Assert.InRange(slot.Buffers, 1, 3);
    }

    [Fact]
    public async Task A_switch_whose_load_throws_completes_as_refused_and_keeps_the_old_model()
    {
        var slot = new LatestFrameSlot("cam");
        _worker.Add(slot, (frame, _, _, _) => slot.Return(frame));
        _ = _worker.UseModelAsync("blob-a");
        slot.Offer(Frame(1), DetectionPriority.TierZero, 1);
        while (_worker.Step())
        {
        }

        _factory.Throws.Add("blob-b");
        Task<string?> switched = _worker.UseModelAsync("blob-b");
        _worker.Step();

        Assert.True(switched.IsCompleted, "the switch's answer never came");
        Assert.Contains("blob-b", await switched, StringComparison.Ordinal);
        Assert.Equal("blob-a", _worker.Status.Model);
        Assert.True(_worker.Status.Loaded);
    }

    [Fact]
    public async Task A_refused_name_is_tried_again_once_the_registry_is_read_again()
    {
        var slot = new LatestFrameSlot("cam");
        _worker.Add(slot, (frame, _, _, _) => slot.Return(frame));
        _ = _worker.UseModelAsync("blob-a");
        slot.Offer(Frame(1), DetectionPriority.TierZero, 1);
        while (_worker.Step())
        {
        }

        // Its file is not there yet: refused, and asked again it is not tried (every try ends the live tracks).
        _factory.Refused.Add("blob-b");
        Task<string?> first = _worker.UseModelAsync("blob-b");
        _worker.Step();
        Task<string?> again = _worker.UseModelAsync("blob-b");
        _worker.Step();
        Assert.NotNull(await first);
        Assert.NotNull(await again);
        Assert.Equal(1, _factory.Loads.Count(name => name == "blob-b"));

        // The file came: the registry is read again, and the next request for the name loads it.
        _factory.Refused.Remove("blob-b");
        _factory.Generation++;
        Task<string?> sent = _worker.UseModelAsync("blob-b");
        _worker.Step();

        Assert.Null(await sent);
        Assert.Equal("blob-b", _worker.Status.Model);
        Assert.True(_worker.Status.Loaded);
        Assert.Equal(string.Empty, _worker.Status.Refused);
    }

    private static byte[] MemoryMarshalArray(ReadOnlyMemory<byte> memory) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory, out ArraySegment<byte> segment) ? segment.Array! : throw new InvalidOperationException();
}
