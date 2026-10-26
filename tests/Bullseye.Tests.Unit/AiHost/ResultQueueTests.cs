using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Google.Protobuf;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class ResultQueueTests
{
    private static AnalysisResult Motion(long at) => new() { Motion = new MotionChange { CameraId = "gate", Started = true, AtUnixMs = at } };

    private static AnalysisResult TrackWithFrame(string track, int frameBytes) => new()
    {
        Track = new TrackChange { CameraId = "gate", TrackId = track, Phase = "updated", BestFrameJpeg = ByteString.CopyFrom(new byte[frameBytes]) },
    };

    private static async Task<List<AnalysisResult>> ReadAsync(ResultQueue queue, int count)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var read = new List<AnalysisResult>();
        await foreach (AnalysisResult result in queue.ReadAllAsync(stop.Token))
        {
            read.Add(result);
            if (read.Count == count)
            {
                break;
            }
        }

        return read;
    }

    [Fact]
    public async Task Offer_never_blocks_and_drops_the_oldest_past_capacity()
    {
        using var queue = new ResultQueue();

        // Nobody reads: 10,001 offers return at once, and the first result is the one pushed out.
        for (int at = 0; at <= ResultQueue.Capacity; at++)
        {
            queue.Offer(Motion(at));
        }

        Assert.Equal(ResultQueue.Capacity, queue.Count);
        List<AnalysisResult> first = await ReadAsync(queue, 1);
        Assert.Equal(1, first[0].Motion.AtUnixMs);
    }

    [Fact]
    public void Dropped_counts_every_dropped_result()
    {
        using var queue = new ResultQueue(capacity: 3, maxBytes: long.MaxValue);

        for (int at = 0; at < 10; at++)
        {
            queue.Offer(Motion(at));
        }

        Assert.Equal(7, queue.Dropped);
        Assert.Equal(3, queue.Count);
    }

    [Fact]
    public async Task Past_the_byte_bound_best_frame_bytes_are_dropped_first()
    {
        // Room for about two frames of 1,000 bytes; the third stripped the oldest frame's bytes and dropped no result.
        using var queue = new ResultQueue(capacity: 100, maxBytes: 2_500);

        queue.Offer(TrackWithFrame("t1", 1_000));
        queue.Offer(TrackWithFrame("t2", 1_000));
        queue.Offer(TrackWithFrame("t3", 1_000));

        Assert.Equal(0, queue.Dropped);
        Assert.Equal(3, queue.Count);
        Assert.True(queue.Bytes <= 2_500);
        List<AnalysisResult> all = await ReadAsync(queue, 3);
        Assert.Empty(all[0].Track.BestFrameJpeg);
        Assert.Equal("t1", all[0].Track.TrackId);
        Assert.Equal(1_000, all[2].Track.BestFrameJpeg.Length);
    }

    [Fact]
    public void With_no_best_frame_left_to_strip_the_oldest_results_go_past_the_byte_bound()
    {
        using var queue = new ResultQueue(capacity: 100, maxBytes: 100);

        for (int at = 0; at < 50; at++)
        {
            queue.Offer(Motion(at));
        }

        Assert.True(queue.Bytes <= 100);
        Assert.True(queue.Dropped > 0);
        Assert.True(queue.Count >= 1);
    }

    [Fact]
    public async Task A_reader_waiting_on_an_empty_queue_gets_the_next_result_and_ends_when_cancelled()
    {
        using var queue = new ResultQueue();
        using var stop = new CancellationTokenSource();
        Task<List<AnalysisResult>> reading = ReadAsync(queue, 1);

        queue.Offer(Motion(5));

        Assert.Equal(5, (await reading)[0].Motion.AtUnixMs);
        Task<List<AnalysisResult>> waiting = Task.Run(async () =>
        {
            var read = new List<AnalysisResult>();
            await foreach (AnalysisResult result in queue.ReadAllAsync(stop.Token))
            {
                read.Add(result);
            }

            return read;
        });
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task A_result_read_after_a_cancelled_reader_is_not_lost()
    {
        using var queue = new ResultQueue();
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        queue.Offer(Motion(9));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (AnalysisResult unused in queue.ReadAllAsync(stop.Token))
            {
                Assert.Fail("A cancelled reader must not read.");
            }
        });

        Assert.Equal(9, (await ReadAsync(queue, 1))[0].Motion.AtUnixMs);
    }
}
