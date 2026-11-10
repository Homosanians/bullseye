using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bullseye.Contracts.Media;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Host.StillFixtures;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The keyframe route of the media host (trick play): the recording's own keyframes and decoder configuration, for the browser
/// to decode, over a real segment written by the recorder's writer. Nothing is decoded on the box.
/// </summary>
public sealed class KeyframeEndpointTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    private readonly TempDirectory _directory = new();
    private readonly ReadCountingStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 30, 0, TimeSpan.Zero));
    private MediaTicketSigner _tickets = null!;
    private SegmentIndex _index = null!;
    private MediaCore _core = null!;
    private StillReads _reads = null!;
    private readonly KeyframeAnswers _answers = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _tickets = new MediaTicketSigner(TicketKey, _time);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _core = new MediaCore(
            "volume",
            CoreConfiguration.Empty with { Version = 1 },
            _store,
            new RecordedLogFactory(_log),
            _time,
            static () => 0,
            new MediaCoreOptions { Index = _index });
        _reads = new StillReads(_time);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        builder.Services.AddSingleton(_core).AddSingleton<ISegmentStore>(_store).AddSingleton(_tickets).AddSingleton(_reads).AddSingleton(_answers)
            .AddSingleton<TimeProvider>(_time).AddSingleton(new VideoMetrics(_core.Meter));
        _app = builder.Build();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        await _core.DisposeAsync();
        _reads.Dispose();
        _directory.Dispose();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    /// <summary>A segment the recorder's writer made: a fragment at each of <paramref name="seconds"/>, each a keyframe and four deltas.</summary>
    private static (StillFile File, byte[][] Keyframes, CodecConfiguration Configuration) Segment(VideoCodec codec, int[] seconds, int durationSeconds, int keyframeBytes = 40)
    {
        byte[] key = codec == VideoCodec.H264 ? TestStreams.Keyframe264() : TestStreams.Keyframe265();
        var configuration = CodecConfiguration.FromAnnexB(codec, key);
        var writer = new FragmentedMp4Writer(configuration);
        var bytes = new List<byte>(writer.CreateInitSegment().ToArray());
        var fragments = new List<long> { bytes.Count };
        var keyframes = new List<byte[]>();
        for (int i = 0; i < seconds.Length; i++)
        {
            long start = seconds[i] * Second;
            long end = (i + 1 < seconds.Length ? seconds[i + 1] : durationSeconds) * Second;
            // A keyframe of its own size each, so that one is told from another.
            byte[] idr = codec == VideoCodec.H264 ? TestStreams.Keyframe264(keyframeBytes + i) : TestStreams.Keyframe265(keyframeBytes + i);
            keyframes.Add(idr);
            var units = new List<AccessUnit> { new(new MediaTime(start), true, idr) };
            for (int frame = 1; frame < 5; frame++)
            {
                units.Add(new AccessUnit(new MediaTime(start + ((end - start) * frame / 5)), false, codec == VideoCodec.H264 ? TestStreams.Delta264(400) : TestStreams.Delta265(400)));
            }

            bytes.AddRange(writer.WriteFragment(units, new MediaTime(end)).ToArray());
            fragments.Add(bytes.Count);
        }

        return (new StillFile([.. bytes], fragments[0], [.. fragments], seconds), [.. keyframes], configuration);
    }

    /// <summary>The slice NAL of an Annex-B keyframe (its parameter sets are in the config), with a four-byte length.</summary>
    private static byte[] Sample(byte[] annexB)
    {
        byte[] slice = annexB[(annexB.AsSpan().LastIndexOf(new byte[] { 0, 0, 0, 1 }) + 4)..];
        byte[] sample = new byte[4 + slice.Length];
        BinaryPrimitives.WriteUInt32BigEndian(sample, (uint)slice.Length);
        slice.CopyTo(sample, 4);
        return sample;
    }

    private Task<HttpResponseMessage> AskAsync(string query, string use = MediaTicket.UseRecordings, string stream = "sub")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/keyframes/gate/{stream}?{query}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tickets.Issue("gate", stream, use, TimeSpan.FromSeconds(60)));
        return _http.SendAsync(request);
    }

    private static string At(params double[] seconds) =>
        "at=" + string.Join(',', seconds.Select(s => T0.AddSeconds(s).ToUnixTimeMilliseconds()));

    private static long Ms(double seconds) => T0.AddSeconds(seconds).ToUnixTimeMilliseconds();

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public async Task Each_moment_gets_its_keyframe_once_with_the_segments_decoder_configuration(VideoCodec codec)
    {
        (StillFile file, byte[][] keyframes, CodecConfiguration configuration) = Segment(codec, [0, 2, 4], durationSeconds: 6);
        Record(_index, _store, file);

        using HttpResponseMessage response = await AskAsync(At(2.5, 3.9, 0.1, 5));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(KeyframeWire.ContentType, response.Content.Headers.ContentType?.MediaType);
        List<Record> records = Parse(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(
            [KeyframeWire.Config, KeyframeWire.Keyframe, KeyframeWire.Same, KeyframeWire.Keyframe, KeyframeWire.Keyframe, KeyframeWire.End],
            records.Select(record => record.Type));

        Record config = records[0];
        Assert.Equal(configuration.CodecString, config.Codec);
        Assert.Equal((configuration.Width, configuration.Height), (config.Width, config.Height));
        Assert.Equal(configuration.ConfigurationRecord.ToArray(), config.Body);

        Assert.Equal((Ms(2.5), Ms(2), Ms(4)), records[1].Times);
        Assert.Equal(Sample(keyframes[1]), records[1].Body);
        Assert.Equal((Ms(3.9), Ms(2), Ms(4)), records[2].Times);
        Assert.Equal((Ms(0.1), Ms(0), Ms(2)), records[3].Times);
        Assert.Equal(Sample(keyframes[0]), records[3].Body);
        Assert.Equal((Ms(5), Ms(4), Ms(6)), records[4].Times);
        Assert.Equal(0, records[5].Body[0]);
    }

    [Fact]
    public async Task Of_a_fragment_only_its_moof_and_keyframe_are_read_not_the_rest_of_it()
    {
        (StillFile file, _, _) = Segment(VideoCodec.H264, [0, 2], durationSeconds: 4);
        Record(_index, _store, file);
        _store.ResetReads();

        using HttpResponseMessage response = await AskAsync(At(2.5));
        List<Record> records = Parse(await response.Content.ReadAsByteArrayAsync());

        Assert.Equal(KeyframeWire.Keyframe, records[1].Type);
        // One open of the file; the bytes read are the init, the moof and the keyframe, never the fragment's deltas.
        long fragment = file.Fragments[2] - file.Fragments[1];
        Assert.Equal(1, _store.Reads);
        Assert.True(_store.BytesRead < file.Init + fragment - (4 * 400), $"{_store.BytesRead} bytes read for a {fragment} byte fragment");
    }

    [Fact]
    public async Task A_gap_and_a_segment_being_written_are_said_per_moment()
    {
        (StillFile closed, _, _) = Segment(VideoCodec.H264, [0, 2], durationSeconds: 4);
        (StillFile open, _, _) = Segment(VideoCodec.H264, [0, 2], durationSeconds: 4);
        Record(_index, _store, closed);
        Record(_index, _store, open, open: true, start: T0.AddMinutes(1));

        using HttpResponseMessage response = await AskAsync(At(30, 61, 1));
        List<Record> records = Parse(await response.Content.ReadAsByteArrayAsync());

        Assert.Equal([KeyframeWire.None, KeyframeWire.None, KeyframeWire.Config, KeyframeWire.Keyframe, KeyframeWire.End], records.Select(record => record.Type));
        Assert.Equal((byte)KeyframeMiss.NoRecording, records[0].Body[8]);
        Assert.Equal((byte)KeyframeMiss.NotYet, records[1].Body[8]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("at=")]
    [InlineData("at=1,x")]
    [InlineData("at=-5")]
    [InlineData("at=1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17")]
    public async Task A_list_of_moments_that_is_not_one_is_refused(string query)
    {
        using HttpResponseMessage response = await AskAsync(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_live_ticket_is_refused()
    {
        using HttpResponseMessage response = await AskAsync(At(1), use: MediaTicket.UseLive);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>A keyframe of about 300 KB: an answer that fills what a connection takes before its reader reads.</summary>
    private const int LargeKeyframe = 300 * 1024;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>Asks for the keyframes of the moments and takes the headers only: the body is never read.</summary>
    private Task<HttpResponseMessage> AskWithoutReadingAsync(params double[] seconds)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/keyframes/gate/sub?{At(seconds)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tickets.Issue("gate", "sub", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)));
        return _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    [Fact(Timeout = 30_000)]
    public async Task Viewers_that_never_read_their_answers_hold_no_read_place()
    {
        (StillFile file, _, _) = Segment(VideoCodec.H264, [0, 2, 4], durationSeconds: 6, keyframeBytes: LargeKeyframe);
        Record(_index, _store, file);

        // More viewers than read places, none reading: each answer is far larger than a connection takes unread.
        HttpResponseMessage[] stalled = await Task.WhenAll(
            Enumerable.Range(0, StillReads.AtOnce + 2).Select(_ => AskWithoutReadingAsync(1, 3, 5))).WaitAsync(Patience);

        // Every read place is free: the answers were read before a byte of them was written.
        var places = new List<Task<IDisposable?>>();
        for (int i = 0; i < StillReads.AtOnce; i++)
        {
            places.Add(_reads.EnterAsync(CancellationToken.None));
        }

        Assert.All(places, place => Assert.True(place.IsCompletedSuccessfully));
        Assert.All(stalled, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.All(stalled, response => Assert.True(response.Content.Headers.ContentLength > 3 * LargeKeyframe));
        foreach (Task<IDisposable?> place in places)
        {
            IDisposable taken = Assert.IsAssignableFrom<IDisposable>(await place);
            taken.Dispose();
        }

        foreach (HttpResponseMessage response in stalled)
        {
            response.Dispose();
        }
    }

    [Fact(Timeout = 30_000)]
    public async Task A_write_no_one_reads_is_cut_at_the_deadline_and_frees_its_answer()
    {
        (StillFile file, _, _) = Segment(VideoCodec.H264, [0, 2, 4], durationSeconds: 6, keyframeBytes: LargeKeyframe);
        Record(_index, _store, file);

        using HttpResponseMessage stalled = await AskWithoutReadingAsync(1, 3, 5).WaitAsync(Patience);
        long promised = stalled.Content.Headers.ContentLength ?? 0;

        // Stalled in its write: it holds an answer's place, and none of the read places.
        Assert.Equal(1, _answers.Open);
        Task<IDisposable?>[] places = [.. Enumerable.Range(0, StillReads.AtOnce).Select(_ => _reads.EnterAsync(CancellationToken.None))];
        Assert.All(places, place => Assert.True(place.IsCompletedSuccessfully));
        foreach (Task<IDisposable?> place in places)
        {
            (await place)?.Dispose();
        }

        _time.Advance(KeyframeEndpoint.AnswerDeadline + TimeSpan.FromSeconds(1));
        DateTime giveUp = DateTime.UtcNow + Patience;
        while (_answers.Open > 0 && DateTime.UtcNow < giveUp)
        {
            await Task.Delay(10);
        }

        Assert.Equal(0, _answers.Open);
        // The body the viewer finally reads is cut short of what was promised, or broken off.
        long got = 0;
        try
        {
            await using Stream body = await stalled.Content.ReadAsStreamAsync();
            byte[] buffer = new byte[64 * 1024];
            int read;
            while ((read = await body.ReadAsync(buffer).AsTask().WaitAsync(Patience)) > 0)
            {
                got += read;
            }
        }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException)
        {
        }

        Assert.True(got < promised, $"{got} of {promised} bytes");
    }

    [Fact]
    public async Task Past_the_answers_under_way_at_once_another_is_turned_away()
    {
        (StillFile file, _, _) = Segment(VideoCodec.H264, [0, 2], durationSeconds: 4);
        Record(_index, _store, file);
        var held = new List<IDisposable>();
        for (int i = 0; i < KeyframeAnswers.AtOnce; i++)
        {
            held.Add(_answers.TryEnter()!);
        }

        using HttpResponseMessage response = await AskAsync(At(1));
        held.ForEach(answer => answer.Dispose());
        using HttpResponseMessage after = await AskAsync(At(1));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("1", response.Headers.RetryAfter?.ToString());
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task With_every_read_place_taken_the_answer_is_busy()
    {
        (StillFile file, _, _) = Segment(VideoCodec.H264, [0, 2], durationSeconds: 4);
        Record(_index, _store, file);
        var held = new List<IDisposable>();
        for (int i = 0; i < StillReads.AtOnce; i++)
        {
            held.Add((await _reads.EnterAsync(CancellationToken.None))!);
        }

        Task<HttpResponseMessage> asked = AskAsync(At(1));
        DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
        while (_reads.Queued == 0 && DateTime.UtcNow < giveUp)
        {
            await Task.Delay(5);
        }

        _time.Advance(StillReads.Wait + TimeSpan.FromSeconds(1));
        using HttpResponseMessage response = await asked;
        held.ForEach(place => place.Dispose());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("1", response.Headers.RetryAfter?.ToString());
    }

    /// <summary>A record of an answer: <see cref="Body"/> is what follows its fixed fields (a keyframe's sample, a config's description).</summary>
    internal sealed record Record(byte Type, byte[] Raw)
    {
        public byte[] Body => Type switch
        {
            KeyframeWire.Keyframe => Raw[24..],
            KeyframeWire.Config => Raw[(1 + Raw[0] + 4)..],
            _ => Raw,
        };

        public (long Asked, long Keyframe, long Next) Times =>
            (BinaryPrimitives.ReadInt64BigEndian(Raw), BinaryPrimitives.ReadInt64BigEndian(Raw.AsSpan(8)), BinaryPrimitives.ReadInt64BigEndian(Raw.AsSpan(16)));

        public string Codec => Encoding.ASCII.GetString(Raw.AsSpan(1, Raw[0]));

        public int Width => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(1 + Raw[0]));

        public int Height => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(3 + Raw[0]));
    }

    internal static List<Record> Parse(byte[] answer)
    {
        Assert.Equal("BKF1"u8.ToArray(), answer[..4]);
        var records = new List<Record>();
        int at = 4;
        while (at < answer.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(answer.AsSpan(at + 1));
            records.Add(new Record(answer[at], answer[(at + 5)..(at + 5 + length)]));
            at += 5 + length;
        }

        return records;
    }

    /// <summary>The store, counting the files opened and the bytes read of them.</summary>
    private sealed class ReadCountingStore : ISegmentStore
    {
        private readonly InMemorySegmentStore _inner = new();
        private int _reads;
        private long _bytes;

        public int Reads => Volatile.Read(ref _reads);

        public long BytesRead => Interlocked.Read(ref _bytes);

        public void ResetReads()
        {
            Volatile.Write(ref _reads, 0);
            Interlocked.Exchange(ref _bytes, 0);
        }

        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header) => _inner.Begin(id, header);

        public IEnumerable<SegmentEntry> List() => _inner.List();

        public Stream? OpenRead(SegmentId id)
        {
            Interlocked.Increment(ref _reads);
            return _inner.OpenRead(id) is { } stream ? new Counted(stream, this) : null;
        }

        public bool IsWriting(SegmentId id) => _inner.IsWriting(id);

        public void Delete(SegmentId id) => _inner.Delete(id);

        private sealed class Counted(Stream inner, ReadCountingStore store) : Stream
        {
            public override bool CanRead => true;

            public override bool CanSeek => true;

            public override bool CanWrite => false;

            public override long Length => inner.Length;

            public override long Position { get => inner.Position; set => inner.Position = value; }

            public override void Flush() => inner.Flush();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = inner.Read(buffer, offset, count);
                Interlocked.Add(ref store._bytes, read);
                return read;
            }

            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    inner.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
