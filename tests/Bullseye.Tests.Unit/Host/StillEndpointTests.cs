using System.Net;
using System.Net.Http.Headers;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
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
/// The still route of the media host over the test server: the bytes a picture is made from, and what is refused. The store is
/// one whose reads are counted and can be held, so that "reads no file" and the four-at-once limit are seen, not assumed.
/// </summary>
public sealed class StillEndpointTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly CountingStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 30, 0, TimeSpan.Zero));
    private MediaTicketSigner _tickets = null!;
    private SegmentIndex _index = null!;
    private MediaCore _core = null!;
    private StillReads _reads = null!;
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
        builder.Services.AddSingleton(_core).AddSingleton<ISegmentStore>(_store).AddSingleton(_tickets).AddSingleton(_reads)
            .AddSingleton<TimeProvider>(_time).AddSingleton(new VideoMetrics(_core.Meter));
        _app = builder.Build();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _store.Release();
        _http.Dispose();
        await _app.DisposeAsync();
        await _core.DisposeAsync();
        _reads.Dispose();
        _store.Dispose();
        _directory.Dispose();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private string Ticket(string camera = "gate", string stream = "sub", string use = MediaTicket.UseRecordings) =>
        _tickets.Issue(camera, stream, use, TimeSpan.FromSeconds(60));

    private static HttpRequestMessage Still(string? ticket, DateTimeOffset at, HttpMethod? method = null, string camera = "gate", string stream = "sub", string? query = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, $"/stills/{camera}/{stream}?{query ?? "at=" + at.ToUnixTimeMilliseconds()}");
        if (ticket is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
        }

        return request;
    }

    private Task<HttpResponseMessage> AskAsync(DateTimeOffset at, HttpMethod? method = null) => _http.SendAsync(Still(Ticket(), at, method));

    [Fact]
    public async Task The_still_names_the_time_of_its_keyframe()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        Record(_index, _store, file);
        _store.ResetReads();

        using HttpResponseMessage response = await AskAsync(T0.AddSeconds(3.9));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(T0.AddSeconds(2).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues(StillEndpoint.AtHeader)));
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        byte[] expected = [.. file.Bytes.AsSpan(0, (int)file.Init), .. file.Bytes.AsSpan((int)file.Fragments[1], (int)(file.Fragments[2] - file.Fragments[1]))];
        Assert.Equal(expected, body);
        Assert.Equal(expected.Length, response.Content.Headers.ContentLength);
        Assert.Equal(1, _store.Reads);
    }

    [Fact]
    public async Task A_moment_in_a_gap_has_no_still()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));

        using HttpResponseMessage before = await AskAsync(T0.AddSeconds(-5));
        using HttpResponseMessage after = await AskAsync(T0.AddSeconds(30));

        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
        Assert.Equal(0, _store.Reads);
    }

    [Fact]
    public async Task A_moment_in_an_open_segment_answers_not_yet_and_reads_no_file()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4), open: true);
        _store.ResetReads();

        using HttpResponseMessage get = await AskAsync(T0.AddSeconds(1));
        using HttpResponseMessage head = await AskAsync(T0.AddSeconds(1), HttpMethod.Head);

        Assert.Equal(HttpStatusCode.Conflict, get.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, head.StatusCode);
        Assert.Equal(0, _store.Reads);
    }

    [Fact]
    public async Task A_moment_past_the_newest_fragment_of_the_open_segment_answers_not_yet_and_not_not_found()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4), open: true);
        _store.ResetReads();

        using HttpResponseMessage live = await AskAsync(T0.AddSeconds(40));

        Assert.Equal(HttpStatusCode.Conflict, live.StatusCode);
        Assert.Equal(0, _store.Reads);
    }

    [Fact]
    public async Task Head_answers_the_place_and_reads_no_file()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        Record(_index, _store, file);
        _store.ResetReads();

        using HttpResponseMessage response = await AskAsync(T0.AddSeconds(2.5), HttpMethod.Head);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(T0.AddSeconds(2).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues(StillEndpoint.AtHeader)));
        Assert.Equal(file.Init + (file.Fragments[2] - file.Fragments[1]), response.Content.Headers.ContentLength);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, _store.Reads);
    }

    [Fact]
    public async Task Head_of_a_row_made_from_the_file_walks_its_headers_and_answers_the_place()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        Store(_store, new SegmentId("gate", StreamRole.Sub, T0), file);
        _index.AddMissing(_store);

        using HttpResponseMessage response = await AskAsync(T0.AddSeconds(4.5), HttpMethod.Head);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(T0.AddSeconds(4).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues(StillEndpoint.AtHeader)));
    }

    [Theory]
    [InlineData(MediaTicket.UseLive)]
    [InlineData(MediaTicket.UsePreview)]
    public async Task A_ticket_of_another_use_is_refused_on_the_still(string use)
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));

        using HttpResponseMessage response = await _http.SendAsync(Still(Ticket(use: use), T0.AddSeconds(1)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_ticket_for_another_camera_or_none_is_refused_on_the_still()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));

        using HttpResponseMessage other = await _http.SendAsync(Still(Ticket(camera: "yard"), T0.AddSeconds(1)));
        using HttpResponseMessage none = await _http.SendAsync(Still(null, T0.AddSeconds(1)));

        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal(0, _store.Reads);
    }

    [Theory]
    [InlineData("")]
    [InlineData("at=soon")]
    [InlineData("at=-5")]
    public async Task A_moment_that_is_not_a_whole_number_is_refused(string query)
    {
        using HttpResponseMessage response = await _http.SendAsync(Still(Ticket(), T0, query: query));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_stream_that_is_neither_main_nor_sub_is_not_found()
    {
        using HttpResponseMessage response = await _http.SendAsync(Still(Ticket(stream: "third"), T0, stream: "third"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_file_that_is_gone_answers_not_found()
    {
        StillFile file = File([0, 2], durationSeconds: 4);
        Record(_index, _store, file);
        _store.Vanish = true;

        using HttpResponseMessage response = await AskAsync(T0.AddSeconds(1));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_answers_unavailable()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));
        _store.Fail = true;

        using HttpResponseMessage response = await AskAsync(T0.AddSeconds(1));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_file_shorter_than_the_index_said_answers_unavailable()
    {
        StillFile file = File([0, 2], durationSeconds: 4);
        Record(_index, _store, file);
        _store.CutTo = (int)file.Fragments[1] + 4;

        using HttpResponseMessage response = await AskAsync(T0.AddSeconds(3));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_slice_over_four_mebibytes_answers_unprocessable_by_get_and_by_head()
    {
        StillFile file = File([0, 2], durationSeconds: 4, mdatBytes: (4 * 1024 * 1024) + 100);
        Record(_index, _store, file);

        using HttpResponseMessage get = await AskAsync(T0.AddSeconds(1));
        using HttpResponseMessage head = await AskAsync(T0.AddSeconds(1), HttpMethod.Head);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, get.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, head.StatusCode);
    }

    [Fact]
    public async Task At_most_four_stills_are_read_at_once_and_the_next_waits_or_is_refused()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));
        _store.Hold();
        var running = new List<Task<HttpResponseMessage>>();

        // Four read (held in the store); eight more wait for a place.
        for (int i = 0; i < StillReads.AtOnce; i++)
        {
            running.Add(AskAsync(T0.AddSeconds(1)));
        }

        Assert.True(SpinWait.SpinUntil(() => _store.Reading == StillReads.AtOnce, Soon), "four reads never began");
        for (int i = 0; i < StillReads.Waiting; i++)
        {
            running.Add(AskAsync(T0.AddSeconds(1)));
        }

        Assert.True(SpinWait.SpinUntil(() => _reads.Queued == StillReads.Waiting, Soon), "eight requests never waited");
        Assert.Equal(StillReads.AtOnce, _store.Reading);

        // The thirteenth is turned away at once, with a hint to ask again soon.
        using HttpResponseMessage refused = await AskAsync(T0.AddSeconds(1));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("1", Assert.Single(refused.Headers.GetValues("Retry-After")));

        // Releasing the reads lets the waiting ones through.
        _store.Release();
        HttpResponseMessage[] answers = await Task.WhenAll(running).WaitAsync(Soon);
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        Assert.Equal(StillReads.AtOnce + StillReads.Waiting, _store.Reads);
        foreach (HttpResponseMessage answer in answers)
        {
            answer.Dispose();
        }
    }

    [Fact]
    public async Task A_request_that_waits_two_seconds_for_a_place_is_refused()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));
        _store.Hold();
        var running = new List<Task<HttpResponseMessage>>();
        for (int i = 0; i < StillReads.AtOnce; i++)
        {
            running.Add(AskAsync(T0.AddSeconds(1)));
        }

        Assert.True(SpinWait.SpinUntil(() => _store.Reading == StillReads.AtOnce, Soon), "four reads never began");
        Task<HttpResponseMessage> waiting = AskAsync(T0.AddSeconds(1));
        Assert.True(SpinWait.SpinUntil(() => _reads.Queued == 1, Soon), "the request never waited");

        _time.Advance(StillReads.Wait + TimeSpan.FromMilliseconds(1));
        using HttpResponseMessage answer = await waiting.WaitAsync(Soon);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        _store.Release();
        foreach (HttpResponseMessage response in await Task.WhenAll(running).WaitAsync(Soon))
        {
            response.Dispose();
        }
    }

    /// <summary>A store whose reads are counted, can be held, and can be made to fail, vanish or come up short.</summary>
    private sealed class CountingStore : ISegmentStore, IDisposable
    {
        private readonly InMemorySegmentStore _inner = new();
        private readonly ManualResetEventSlim _gate = new(initialState: true);
        private int _reading;
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public void ResetReads() => Volatile.Write(ref _reads, 0);

        public int Reading => Volatile.Read(ref _reading);

        public bool Vanish { get; set; }

        public bool Fail { get; set; }

        public int? CutTo { get; set; }

        public void Dispose() => _gate.Dispose();

        public void Hold() => _gate.Reset();

        public void Release() => _gate.Set();

        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header) => _inner.Begin(id, header);

        public IEnumerable<SegmentEntry> List() => _inner.List();

        public Stream? OpenRead(SegmentId id)
        {
            Interlocked.Increment(ref _reads);
            Interlocked.Increment(ref _reading);
            try
            {
                if (!_gate.Wait(TimeSpan.FromSeconds(30)))
                {
                    throw new TimeoutException("the test never released the read");
                }

                if (Fail)
                {
                    throw new SegmentStoreException(SegmentStoreFailure.Io, "The disk did not answer.");
                }

                if (Vanish)
                {
                    return null;
                }

                Stream? stream = _inner.OpenRead(id);
                return stream is not null && CutTo is { } cut ? new MemoryStream(((MemoryStream)stream).ToArray()[..cut]) : stream;
            }
            finally
            {
                Interlocked.Decrement(ref _reading);
            }
        }

        public bool IsWriting(SegmentId id) => _inner.IsWriting(id);

        public void Delete(SegmentId id) => _inner.Delete(id);
    }
}
