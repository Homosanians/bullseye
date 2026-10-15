using System.Diagnostics.Metrics;
using System.Net;
using System.Net.WebSockets;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The pieces of the relay on their own: the ticket key, the media core client's video calls, the measurements.</summary>
public sealed class VideoRelayPartsTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly CapturedLogs _logs = new();

    private string Keys => Path.Combine(_directory.Path, "keys");

    private string KeyFile => Path.Combine(Keys, MediaTickets.FileName);

    public void Dispose()
    {
        _logs.Dispose();
        _directory.Dispose();
    }

    private MediaTickets Tickets() => new(KeyFile, _time, _logs.CreateLogger("test"));

    private GrpcMediaCore Client(Uri address) => new(new ControlOptions { DataDirectory = _directory.Path, KeyDirectory = Keys, MediaCoreAddress = address }, _time);

    [Fact]
    public void The_ticket_key_is_made_when_missing_and_signs_tickets_the_media_core_reads_with_the_same_file()
    {
        Directory.CreateDirectory(Keys);
        MediaTickets tickets = Tickets();

        string ticket = tickets.Issue("gate", "main", MediaTicket.UseLive);
        var core = new MediaTicketSigner(File.ReadAllBytes(KeyFile), _time);

        Assert.True(core.TryRead(ticket, "gate", "main", MediaTicket.UseLive, out MediaTicket? read));
        Assert.Equal(_time.GetUtcNow() + MediaTickets.Lifetime, read.ExpiresUtc);
        Assert.False(core.TryRead(ticket, "gate", "sub", MediaTicket.UseLive, out _));
    }

    [Fact]
    public void A_ticket_key_file_that_is_not_a_key_is_set_aside_and_replaced_instead_of_stopping_the_start()
    {
        Directory.CreateDirectory(Keys);
        File.WriteAllBytes(KeyFile, [1, 2, 3]);

        MediaTickets tickets = Tickets();

        string aside = Assert.Single(Directory.GetFiles(Keys, MediaTickets.FileName + ".unusable-*"));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(aside));
        Assert.Equal(32, File.ReadAllBytes(KeyFile).Length);
        Assert.True(new MediaTicketSigner(File.ReadAllBytes(KeyFile), _time).TryRead(tickets.Issue("gate", "sub", MediaTicket.UseRecordings), out _));
        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Error && line.Message.Contains("did not hold a media ticket key", StringComparison.Ordinal));
    }

    [Fact]
    public void After_a_refusal_the_key_is_read_again_at_most_once_a_minute_and_says_whether_it_changed()
    {
        Directory.CreateDirectory(Keys);
        MediaTickets tickets = Tickets();

        ReloadOutcome unchanged = tickets.ReloadAfterRefusal();
        File.WriteAllBytes(KeyFile, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        ReloadOutcome tooSoon = tickets.ReloadAfterRefusal();
        _time.Advance(MediaTickets.ReloadInterval);
        ReloadOutcome changed = tickets.ReloadAfterRefusal();

        Assert.Equal(new ReloadOutcome(true, false), unchanged);
        Assert.Equal(default, tooSoon);
        Assert.Equal(new ReloadOutcome(true, true), changed);
        Assert.Equal(2, tickets.Reloads);
        Assert.True(new MediaTicketSigner(File.ReadAllBytes(KeyFile), _time).TryRead(tickets.Issue("gate", "sub", MediaTicket.UseLive), out _));
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("deleted")]
    public void A_reload_only_reads_a_file_that_is_damaged_or_gone_is_left_as_it_is_and_the_key_in_use_kept(string how)
    {
        Directory.CreateDirectory(Keys);
        MediaTickets tickets = Tickets();
        string before = tickets.Issue("gate", "main", MediaTicket.UseLive);
        var inUse = new MediaTicketSigner(File.ReadAllBytes(KeyFile), _time);
        if (how == "damaged")
        {
            File.WriteAllBytes(KeyFile, [1, 2, 3]);
        }
        else
        {
            File.Delete(KeyFile);
        }

        ReloadOutcome outcome = tickets.ReloadAfterRefusal();

        Assert.Equal(default, outcome);
        Assert.Equal(0, tickets.Reloads);
        Assert.Empty(Directory.GetFiles(Keys, MediaTickets.FileName + ".unusable-*"));
        Assert.Equal(how == "damaged", File.Exists(KeyFile));
        if (how == "damaged")
        {
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(KeyFile));
        }

        Assert.True(inUse.TryRead(tickets.Issue("gate", "main", MediaTicket.UseLive), out _));
        Assert.True(inUse.TryRead(before, out _));
        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("could not be read again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_preview_is_opened_on_the_media_cores_preview_route_and_a_refused_upgrade_says_its_status()
    {
        Directory.CreateDirectory(Keys);
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(Path.Combine(Keys, GrpcMediaCore.IdentityFileName));
        using GrpcMediaCore media = Client(server.Address);
        server.Calls.Preview = async (context, id, stream) =>
        {
            if (context.Request.Headers.Authorization != "Bearer ticket-p")
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes($"{id}/{stream}"), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        };

        using WebSocket opened = await media.OpenPreviewAsync("p0a1b2", "main", "ticket-p", CancellationToken.None);
        byte[] buffer = new byte[64];
        WebSocketReceiveResult said = await opened.ReceiveAsync(buffer, CancellationToken.None);
        MediaStreamRefusedException refused = await Assert.ThrowsAsync<MediaStreamRefusedException>(() => media.OpenPreviewAsync("p0a1b2", "main", "another", CancellationToken.None));
        server.Calls.Preview = null;
        MediaStreamRefusedException missing = await Assert.ThrowsAsync<MediaStreamRefusedException>(() => media.OpenPreviewAsync("p0a1b2", "main", "ticket-p", CancellationToken.None));

        Assert.Equal("p0a1b2/main", System.Text.Encoding.UTF8.GetString(buffer, 0, said.Count));
        Assert.Equal(401, refused.Status);
        Assert.Equal("/preview/p0a1b2/main", server.Calls.Video.First().Path);
        Assert.Equal(404, missing.Status);
        await Assert.ThrowsAsync<ArgumentException>(() => media.OpenPreviewAsync("../gate", "main", "t", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.OpenPreviewAsync("p0a1b2", "third", "t", CancellationToken.None));
    }

    [Fact]
    public async Task A_segment_whose_headers_do_not_come_in_time_is_the_media_core_not_answering_but_a_slow_body_is_not_cut()
    {
        Directory.CreateDirectory(Keys);
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(Path.Combine(Keys, GrpcMediaCore.IdentityFileName));
        using GrpcMediaCore media = Client(server.Address);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var headers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Calls.Recordings = async (context, _, _, _) =>
        {
            reached.TrySetResult();
            await headers.Task.WaitAsync(context.RequestAborted);
            context.Response.ContentLength = 8;
            await context.Response.Body.WriteAsync(new byte[4], context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await rest.Task.WaitAsync(context.RequestAborted);
            await context.Response.Body.WriteAsync(new byte[4], context.RequestAborted);
        };

        Task<HttpResponseMessage> late = media.GetSegmentAsync("gate", "main", 1, "t", null, CancellationToken.None);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _time.Advance(GrpcMediaCore.CallTimeout);
        await Assert.ThrowsAsync<MediaUnavailableException>(() => late);

        reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        headers.SetResult();
        using HttpResponseMessage answer = await media.GetSegmentAsync("gate", "main", 1, "t", null, CancellationToken.None);
        _time.Advance(TimeSpan.FromHours(1));
        rest.SetResult();
        byte[] body = await answer.Content.ReadAsByteArrayAsync();

        Assert.Equal(8, body.Length);
    }

    [Fact]
    public async Task A_write_the_server_refuses_as_more_than_the_length_is_the_media_cores_fault_not_the_browser_leaving()
    {
        var aborted = new AbortCounter();
        var context = new DefaultHttpContext();
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature>(aborted);

        // What Kestrel throws when more is written than the Content-Length said.
        context.Response.Body = new RefusingBody();
        using var upstream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[16]) };

        CopyEnd end = await VideoRelay.CopyAsync(upstream, context.Response, CancellationToken.None);

        Assert.Equal((CopyEnd.CoreBroke, 1), (end, aborted.Aborts));
    }

    private sealed class AbortCounter : Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }

        public int Aborts { get; private set; }

        public void Abort() => Aborts++;
    }

    private sealed class RefusingBody : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Response Content-Length mismatch: too many bytes written.");

        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Response Content-Length mismatch: too many bytes written.");

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_relayed_socket_is_counted_while_open_and_when_it_ends_with_its_code_and_bytes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        using var measured = new MeterReadings(host.Services.GetRequiredService<Meter>());
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new MeterListener();
        Meter meter = host.Services.GetRequiredService<Meter>();
        listener.InstrumentPublished = (instrument, listening) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "bullseye.video.relay.bytes")
            {
                listening.EnableMeasurementEvents(instrument);
            }
        };

        // The last of what a relay that ends measures.
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => ended.TrySetResult());
        listener.Start();
        var pipe = new DuplexPipe();
        WebSocket forRelay = WebSocket.CreateFromStream(pipe.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero });
        using WebSocket core = WebSocket.CreateFromStream(pipe.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
        host.Media.Live = (_, _, _) => forRelay;
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = host.Cookies.GetCookieHeader(host.BaseAddress);
            request.Headers.Origin = "http://bullseye.test";
        };

        using WebSocket browser = await client.ConnectAsync(new Uri("ws://bullseye.test/api/v1/devices/gate/live/sub"), CancellationToken.None);
        await core.SendAsync(new byte[1000], WebSocketMessageType.Binary, true, CancellationToken.None);
        await browser.ReceiveAsync(new byte[2000], CancellationToken.None);
        long open = measured.Sum("bullseye.video.relay.sockets", "camera", "gate");
        await core.CloseOutputAsync((WebSocketCloseStatus)4002, null, CancellationToken.None);
        await browser.ReceiveAsync(new byte[16], CancellationToken.None);
        await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await core.ReceiveAsync(new byte[16], CancellationToken.None);
        core.Dispose();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, open);
        Assert.Equal(1, measured.Sum("bullseye.video.relay.sockets_ended", "end", "core"));
        Assert.Contains(new KeyValuePair<string, object?>("code", 4002), measured.Tags);
        Assert.Equal(0, measured.Sum("bullseye.video.relay.sockets", "camera", "gate"));
        Assert.Equal(1000, measured.Sum("bullseye.video.relay.bytes", "kind", "live"));
        Assert.DoesNotContain(measured.Tags, tag => tag.Value is string text && text.Contains(ControlHostFixture.AdminUser, StringComparison.Ordinal));
    }
}
