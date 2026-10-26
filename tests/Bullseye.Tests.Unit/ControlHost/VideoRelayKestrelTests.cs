using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The relay end to end over real sockets: a browser on HTTPS, over HTTP/1.1 and over HTTP/2 (where
/// a WebSocket is an extended CONNECT), the control host on Kestrel with its real
/// <see cref="GrpcMediaCore"/>, and a stand-in media core on the loopback with mutual TLS on the
/// shared identity that checks every ticket with the key file both read. Clocks are the test's.
/// </summary>
public sealed class VideoRelayKestrelTests : IAsyncLifetime, IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly CapturedLogs _logs = new();
    private MediaCoreTestServer _core = null!;
    private WebApplication _app = null!;
    private Uri _https = null!;
    private X509Certificate2 _served = null!;
    private string _cookie = string.Empty;

    private string Keys => Path.Combine(_directory.Path, "keys");

    private string TicketKeyFile => Path.Combine(Keys, MediaTickets.FileName);

    private string Origin => _https.GetLeftPart(UriPartial.Authority);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Keys);
        _core = await MediaCoreTestServer.StartAsync(Path.Combine(Keys, GrpcMediaCore.IdentityFileName));
        ControlOptions options = ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true) with
        {
            Listen = true,
            BindAddress = IPAddress.Loopback,
            HttpPort = 0,
            HttpsPort = 0,
            PublicHttpsPort = 9443,
            MediaCoreAddress = _core.Address,
        };
        _app = ControlApp.Build(options, builder => ControlHostFixture.Configure(builder, _time, _logs, services =>
        {
            // The real client of the media core, not the fake the in-memory tests use.
            services.RemoveAll<IMediaCore>();
            services.AddSingleton<IMediaCore>(provider => new GrpcMediaCore(options, _time));
        }, testServer: false));
        await ListenSetup.StartAsync(_app);
        ICollection<string> bound = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        _https = new Uri(bound.Single(address => address.StartsWith("https://", StringComparison.Ordinal)));
        _served = _app.Services.GetRequiredService<ServingCertificate>().Certificate;
        _app.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, _time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        _cookie = await SignInAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _core.DisposeAsync();
    }

    /// <summary>After <see cref="DisposeAsync"/>, which xUnit calls first.</summary>
    public void Dispose()
    {
        _logs.Dispose();
        _directory.Dispose();
    }

    /// <summary>A handler that trusts the box's own certificate only, as a browser told to does.</summary>
    private SocketsHttpHandler Handler() => new()
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && certificate.GetCertHashString() == _served.Thumbprint,
        },
    };

    private HttpClient Browser(Version version)
    {
        var client = new HttpClient(Handler()) { BaseAddress = _https, DefaultRequestVersion = version, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact };
        client.DefaultRequestHeaders.Add("Cookie", _cookie);
        return client;
    }

    private async Task<string> SignInAsync()
    {
        using var client = new HttpClient(Handler()) { BaseAddress = _https };
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/session") { Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }) };
        request.Headers.Add("Origin", Origin);
        using HttpResponseMessage response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        SetCookie session = SetCookie.Named(response, SessionMiddleware.CookieName)!;
        return $"{SessionMiddleware.CookieName}={session.Value}";
    }

    /// <summary>A browser's socket, over the HTTP version given, with the session cookie and the page's Origin.</summary>
    private async Task<ClientWebSocket> SocketAsync(string path, Version version, bool withCookie = true, string? origin = null)
    {
        var socket = new ClientWebSocket();
        socket.Options.HttpVersion = version;
        socket.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        socket.Options.CollectHttpResponseDetails = true;
        if (withCookie)
        {
            socket.Options.SetRequestHeader("Cookie", _cookie);
        }

        socket.Options.SetRequestHeader("Origin", origin ?? Origin);
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        using var invoker = new HttpMessageInvoker(Handler());
        try
        {
            await socket.ConnectAsync(new Uri(_https.ToString().Replace("https://", "wss://", StringComparison.Ordinal) + "api/v1/" + path), invoker, CancellationToken.None);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return socket;
    }

    /// <summary>A stand-in for the media core's ticket check: the key file as it is now, the bound check of Task 24.</summary>
    private bool Admitted(HttpContext context, string id, string stream, string use)
    {
        var signer = new MediaTicketSigner(File.ReadAllBytes(TicketKeyFile), _time);
        string header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.Ordinal) && signer.TryRead(header["Bearer ".Length..], id, stream, use, out _);
    }

    private static async Task<(WebSocketMessageType Type, byte[] Bytes)> ReceiveMessageAsync(WebSocket socket)
    {
        using var message = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                return (WebSocketMessageType.Close, []);
            }

            message.Write(buffer, 0, received.Count);
            if (received.EndOfMessage)
            {
                return (received.MessageType, message.ToArray());
            }
        }
    }

    public static TheoryData<string> Versions => ["1.1", "2.0"];

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Live_video_goes_through_byte_for_byte_with_the_close_code_and_the_core_hears_nothing_of_the_browser(string version)
    {
        byte[] keyframe = RandomNumberGenerator.GetBytes(700_000);
        var answered = new TaskCompletionSource<WebSocketCloseStatus?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _core.Calls.Live = async (context, camera, stream) =>
        {
            if (!Admitted(context, camera, stream, MediaTicket.UseLive))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            await socket.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"init\",\"codec\":\"avc1.64001F\",\"width\":640,\"height\":360}"), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.SendAsync(keyframe, WebSocketMessageType.Binary, true, CancellationToken.None);
            await socket.CloseOutputAsync((WebSocketCloseStatus)4001, null, CancellationToken.None);
            WebSocketReceiveResult answer = await socket.ReceiveAsync(new byte[16], CancellationToken.None);
            answered.TrySetResult(answer.CloseStatus);
        };

        using ClientWebSocket browser = await SocketAsync("devices/gate/live/sub", Version.Parse(version));
        (WebSocketMessageType Type, byte[] Bytes) init = await ReceiveMessageAsync(browser);
        (WebSocketMessageType Type, byte[] Bytes) frame = await ReceiveMessageAsync(browser);
        WebSocketReceiveResult close = await browser.ReceiveAsync(new byte[16], CancellationToken.None);
        await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

        Assert.Equal(WebSocketMessageType.Text, init.Type);
        Assert.Equal("{\"type\":\"init\",\"codec\":\"avc1.64001F\",\"width\":640,\"height\":360}", Encoding.UTF8.GetString(init.Bytes));
        Assert.Equal(keyframe, frame.Bytes);
        Assert.Equal((WebSocketCloseStatus)4001, close.CloseStatus);
        Assert.Equal((WebSocketCloseStatus)4001, await answered.Task.WaitAsync(TimeSpan.FromSeconds(30)));

        // The media core was asked over HTTP/1.1 with a ticket and nothing of the browser's.
        MediaCoreTestServer.VideoRequest asked = Assert.Single(_core.Calls.Video);
        Assert.Equal(("/live/gate/sub", "HTTP/1.1"), (asked.Path, asked.Protocol));
        Assert.StartsWith("Bearer ", asked.Authorization, StringComparison.Ordinal);
        Assert.DoesNotContain(asked.Headers.Keys, header => header.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || header.Equals("Origin", StringComparison.OrdinalIgnoreCase) || header.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_cookie.Split('=')[1], string.Join("\n", asked.Headers.Values), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.1", false, null, 401)]
    [InlineData("2.0", false, null, 401)]
    [InlineData("1.1", true, "https://evil.example", 403)]
    [InlineData("2.0", true, "https://evil.example", 403)]
    public async Task An_upgrade_without_a_session_or_from_another_site_is_refused_before_the_media_core_hears_of_it(string version, bool withCookie, string? origin, int status)
    {
        _core.Calls.Live = (_, _, _) => throw new InvalidOperationException("the relay must not get this far");

        foreach (string path in (string[])["devices/gate/live/sub", "adoptions/0123456789abcdef01234567/preview/main"])
        {
            WebSocketException refused = await Assert.ThrowsAsync<WebSocketException>(() => SocketAsync(path, Version.Parse(version), withCookie, origin));
            Assert.Contains(status.ToString(System.Globalization.CultureInfo.InvariantCulture), refused.Message, StringComparison.Ordinal);
        }

        Assert.Empty(_core.Calls.Video);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task A_browser_that_goes_away_has_the_media_cores_connection_dropped_at_once(string version)
    {
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _core.Calls.Live = async (context, _, _) =>
        {
            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            await socket.SendAsync(new byte[] { 1 }, WebSocketMessageType.Binary, true, CancellationToken.None);
            try
            {
                // The media core reads only to learn that its viewer left.
                await socket.ReceiveAsync(new byte[16], CancellationToken.None);
            }
            catch (WebSocketException)
            {
            }

            gone.TrySetResult();
        };

        ClientWebSocket browser = await SocketAsync("devices/gate/live/main", Version.Parse(version));
        await browser.ReceiveAsync(new byte[16], CancellationToken.None);
        browser.Abort();
        browser.Dispose();

        await gone.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_preview_is_opened_on_the_media_cores_preview_route_with_a_preview_ticket()
    {
        using HttpClient client = Browser(HttpVersion.Version11);
        using var adopt = new HttpRequestMessage(HttpMethod.Post, "api/v1/adoptions/manual") { Content = JsonContent.Create(new { name = "Porch", mainAddress = "rtsp://192.0.2.80/main", subAddress = "rtsp://192.0.2.80/sub", username = "someone", password = "made-up" }) };
        adopt.Headers.Add("Origin", Origin);
        using HttpResponseMessage adopted = await client.SendAsync(adopt);
        string id = System.Text.Json.JsonDocument.Parse(await adopted.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        _core.Calls.Preview = async (context, preview, stream) =>
        {
            if (!Admitted(context, preview, stream, MediaTicket.UsePreview))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            await socket.CloseOutputAsync((WebSocketCloseStatus)4004, null, CancellationToken.None);
            await socket.ReceiveAsync(new byte[16], CancellationToken.None);
        };

        using ClientWebSocket browser = await SocketAsync($"adoptions/{id}/preview/main", HttpVersion.Version20);
        WebSocketReceiveResult close = await browser.ReceiveAsync(new byte[16], CancellationToken.None);

        Assert.Equal((WebSocketCloseStatus)4004, close.CloseStatus);
        Assert.Equal($"/preview/p{id}/main", Assert.Single(_core.Calls.Video).Path);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task A_ticket_the_media_core_refuses_after_it_replaced_the_key_works_once_the_key_is_read_again(string version)
    {
        _core.Calls.Live = async (context, camera, stream) =>
        {
            if (!Admitted(context, camera, stream, MediaTicket.UseLive))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            await socket.SendAsync(new byte[] { 7 }, WebSocketMessageType.Binary, true, CancellationToken.None);
            await socket.ReceiveAsync(new byte[16], CancellationToken.None);
        };

        // The media core found the key damaged at its start and made a new one; this host still signs with the old.
        File.WriteAllBytes(TicketKeyFile, RandomNumberGenerator.GetBytes(32));
        using ClientWebSocket browser = await SocketAsync("devices/gate/live/sub", Version.Parse(version));
        WebSocketReceiveResult frame = await browser.ReceiveAsync(new byte[16], CancellationToken.None);

        Assert.Equal(1, frame.Count);
        Assert.Equal(2, _core.Calls.Video.Count);
        Assert.Equal(1, _app.Services.GetRequiredService<MediaTickets>().Reloads);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task While_the_media_core_is_away_the_upgrade_is_refused_with_503(string version)
    {
        await _core.DisposeAsync();

        WebSocketException refused = await Assert.ThrowsAsync<WebSocketException>(() => SocketAsync("devices/gate/live/sub", Version.Parse(version)));

        Assert.Contains("503", refused.Message, StringComparison.Ordinal);
        _core = await MediaCoreTestServer.StartAsync(Path.Combine(Keys, GrpcMediaCore.IdentityFileName));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task A_large_recording_is_streamed_unchanged_with_its_range_and_headers(string version)
    {
        const int Length = 32 * 1024 * 1024;
        byte[] file = RandomNumberGenerator.GetBytes(Length);
        _core.Calls.Recordings = async (context, camera, stream, start) =>
        {
            if (!Admitted(context, camera, stream, MediaTicket.UseRecordings))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            int from = context.Request.Headers.Range.ToString() is { Length: > 0 } range ? int.Parse(range["bytes=".Length..^1], System.Globalization.CultureInfo.InvariantCulture) : 0;
            context.Response.StatusCode = from == 0 ? StatusCodes.Status200OK : StatusCodes.Status206PartialContent;
            context.Response.ContentType = "video/mp4";
            context.Response.ContentLength = Length - from;
            context.Response.Headers.AcceptRanges = "bytes";
            context.Response.Headers.CacheControl = "private, max-age=3600";
            if (from > 0)
            {
                context.Response.Headers.ContentRange = $"bytes {from}-{Length - 1}/{Length}";
            }

            for (int at = from; at < Length; at += 256 * 1024)
            {
                await context.Response.Body.WriteAsync(file.AsMemory(at, Math.Min(256 * 1024, Length - at)), context.RequestAborted);
            }
        };
        using HttpClient client = Browser(Version.Parse(version));
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices/gate/recordings/main/1791878400250.mp4") { Version = Version.Parse(version), VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1_000_000, null);

        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(Version.Parse(version), response.Version);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal($"bytes 1000000-{Length - 1}/{Length}", response.Content.Headers.NonValidated["Content-Range"].ToString());
        Assert.Equal(("bytes", "private, max-age=3600", (long)(Length - 1_000_000)), (response.Headers.NonValidated["Accept-Ranges"].ToString(), response.Headers.NonValidated["Cache-Control"].ToString(), response.Content.Headers.ContentLength!.Value));
        Assert.True(file.AsSpan(1_000_000).SequenceEqual(body));
        MediaCoreTestServer.VideoRequest asked = Assert.Single(_core.Calls.Video);
        Assert.Equal("bytes=1000000-", asked.Headers["Range"]);
        Assert.DoesNotContain(asked.Headers.Keys, header => header.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || header.Equals("Origin", StringComparison.OrdinalIgnoreCase) || header.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(asked.Authorization["Bearer ".Length..], response.Headers.ToString(), StringComparison.Ordinal);
    }

    // Only a guard against a hang, for the runner: the test waits for the media core's connection to be dropped, not for a time.
    private const int HangGuardMilliseconds = 120_000;

    [Theory(Timeout = HangGuardMilliseconds)]
    [MemberData(nameof(Versions))]
    public async Task A_browser_that_stops_reading_a_recording_has_the_media_cores_answer_given_up(string version)
    {
        // Far more than the relay can pull before it hears that the browser has gone. Were the whole answer within reach, the relay
        // would read it to its end, the connection to the media core would go back to its pool alive, and nothing would be given up.
        const long Length = 1L << 50;
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _core.Calls.Recordings = async (context, _, _, _) =>
        {
            // What is waited for: the relay let go of the answer, which drops the media core's connection.
            using CancellationTokenRegistration dropped = context.RequestAborted.Register(() => gone.TrySetResult());
            context.Response.ContentType = "video/mp4";
            context.Response.ContentLength = Length;
            byte[] chunk = new byte[256 * 1024];
            try
            {
                // Never more than the Content-Length, as the media core. Once the connection has gone, a write
                // finishes at once without a word, and RequestAborted is set a moment later from the thread
                // pool: on a loaded machine the loop can reach the end of the gigabyte first, and one write more
                // would throw for the length instead of ending as a dropped connection.
                for (long written = 0; written < Length && !context.RequestAborted.IsCancellationRequested; written += chunk.Length)
                {
                    await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                }

                // Held open until the relay lets go: an answer that ended by itself would not show that it did.
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException)
            {
                // Dropped, as waited for.
            }
        };
        using HttpClient client = Browser(Version.Parse(version));

        HttpResponseMessage response = await client.GetAsync("api/v1/devices/gate/recordings/main/1791878400250.mp4", HttpCompletionOption.ResponseHeadersRead);
        Stream body = await response.Content.ReadAsStreamAsync();
        await body.ReadExactlyAsync(new byte[1024 * 1024]);
        response.Dispose();

        // Waits for the media core's request to be aborted, which is the relay letting go of its answer, however long that takes.
        await gone.Task;
        Assert.DoesNotContain(_logs.Lines, line => line.Level >= Microsoft.Extensions.Logging.LogLevel.Error);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Relaying_a_recording_stops_reading_from_the_media_core_within_a_bounded_number_of_bytes_of_the_browser_going_away(string version)
    {
        // What is counted is what the relay itself handed to the browser's connection, which it reports when its response ends. It is
        // not what the media core wrote: that goes on, into a connection the relay has already let go of, for as long as the media
        // core takes to hear of it, and on a loaded machine, with a loopback that never fills, that is a hundred megabytes and more.
        const long Length = 1L << 30;
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Meter meter = _app.Services.GetRequiredService<Meter>();
        using var relayed = new MeterReadings(meter);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, listening) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "bullseye.video.relay.recording_responses")
            {
                listening.EnableMeasurementEvents(instrument);
            }
        };

        // Counted after the bytes of the recording, in the same request.
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => answered.TrySetResult());
        listener.Start();
        _core.Calls.Recordings = async (context, _, _, _) =>
        {
            using CancellationTokenRegistration dropped = context.RequestAborted.Register(() => gone.TrySetResult());
            context.Response.ContentType = "video/mp4";
            context.Response.ContentLength = Length;
            byte[] chunk = new byte[64 * 1024];
            try
            {
                for (long written = 0; written < Length && !context.RequestAborted.IsCancellationRequested; written += chunk.Length)
                {
                    System.IO.Pipelines.FlushResult flushed = await context.Response.BodyWriter.WriteAsync(chunk, context.RequestAborted);
                    if (flushed.IsCompleted || flushed.IsCanceled)
                    {
                        break;
                    }
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException)
            {
                // Dropped, as waited for.
            }
        };
        using HttpClient client = Browser(Version.Parse(version));

        HttpResponseMessage response = await client.GetAsync("api/v1/devices/gate/recordings/main/1791878400250.mp4", HttpCompletionOption.ResponseHeadersRead);
        Stream body = await response.Content.ReadAsStreamAsync();
        await body.ReadExactlyAsync(new byte[64 * 1024]);
        response.Dispose();

        Assert.True(await Task.WhenAny(gone.Task, Task.Delay(TimeSpan.FromSeconds(30))) == gone.Task, "the media core's connection was not dropped");
        Assert.True(await Task.WhenAny(answered.Task, Task.Delay(TimeSpan.FromSeconds(30))) == answered.Task, "the relay did not end");

        // The browser took 64 KiB. What the relay handed on before it noticed is what the browser's connection takes without the
        // browser reading: its HTTP/2 stream window (a client grows it to 16 MiB at most) or the sockets' buffers over HTTP/1.1,
        // and a few buffers of the relay's own. Never the file, and never a number that depends on how fast the machine is.
        const long ClientStreamWindowCeiling = 16L * 1024 * 1024;
        const long SocketsAndBuffersAllowance = 8L * 1024 * 1024;
        long handedOn = relayed.Sum("bullseye.video.relay.bytes", "kind", "recording");
        Assert.True(handedOn <= ClientStreamWindowCeiling + SocketsAndBuffersAllowance, $"{handedOn} bytes were relayed to a browser that took 64 KiB (HTTP/{version})");
    }
}
