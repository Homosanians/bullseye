using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Notifications;
using Bullseye.Security.WebPush;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class WebPushSenderTests : IDisposable
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/SECRET-DEVICE-PATH-123";
    private static readonly string[] None = [];

    private readonly PushTestDevice _device = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly CapturedLogs _logs = new();
    private readonly VapidSigner _signer;

    public WebPushSenderTests()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _signer = new VapidSigner(key.ExportPkcs8PrivateKey(), _time);
    }

    public void Dispose()
    {
        _signer.Dispose();
        _device.Dispose();
    }

    private WebPushSender Sender(HttpMessageHandler handler, string? contact = null, string[]? extraHosts = null) => new(
        new Factory(handler),
        _signer,
        () => contact,
        extraHosts ?? None,
        _time,
        LoggerFactory.Create(builder => builder.AddProvider(_logs)));

    private static byte[] Payload(string text = """{"v":1,"title":"Gate is offline"}""") => Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task A_push_carries_the_encrypted_payload_and_the_vapid_header()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Created));
        byte[] payload = Payload();

        PushOutcome outcome = await Sender(handler).SendAsync(_device.Subscription(Endpoint), payload, TimeSpan.FromHours(24), "high", CancellationToken.None);

        Assert.Equal(PushOutcome.Delivered, outcome);
        Handler.Seen request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Endpoint, request.Uri.AbsoluteUri);
        Assert.Equal(payload, _device.Decrypt(request.Body));
        Assert.Equal("aes128gcm", request.ContentEncoding);
        Assert.Equal("application/octet-stream", request.ContentType);
        Assert.Equal("86400", request.Header("TTL"));
        Assert.Equal("high", request.Header("Urgency"));

        string authorization = request.Header("Authorization")!;
        Assert.StartsWith("vapid t=", authorization, StringComparison.Ordinal);
        Assert.EndsWith($", k={_signer.PublicKey}", authorization, StringComparison.Ordinal);
        string[] jwt = authorization["vapid t=".Length..authorization.IndexOf(',', StringComparison.Ordinal)].Split('.');
        using JsonDocument claims = JsonDocument.Parse(FromBase64Url(jwt[1]));
        Assert.Equal("https://fcm.googleapis.com", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal("https://bullseye.invalid/", claims.RootElement.GetProperty("sub").GetString());
    }

    [Fact]
    public async Task The_vapid_subject_is_the_first_admins_address_when_there_is_one()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Created));

        await Sender(handler, contact: "admin@example.com").SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        string authorization = handler.Requests[0].Header("Authorization")!;
        string token = authorization["vapid t=".Length..authorization.IndexOf(',', StringComparison.Ordinal)];
        using JsonDocument claims = JsonDocument.Parse(FromBase64Url(token.Split('.')[1]));
        Assert.Equal("mailto:admin@example.com", claims.RootElement.GetProperty("sub").GetString());
    }

    [Theory]
    [InlineData("admin@example.com", "box@example.com", "admin@example.com")]
    [InlineData(null, "box@example.com", "box@example.com")]
    [InlineData("", " box@example.com ", "box@example.com")]
    [InlineData(null, null, null)]
    [InlineData(" ", "", null)]
    public void The_contact_is_the_admins_address_else_the_mail_servers_sender(string? admin, string? mailFrom, string? expected)
    {
        Assert.Equal(expected, WebPushSender.ContactOf(admin, mailFrom));
    }

    [Fact]
    public async Task A_refusal_logs_the_services_reason_code()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"reason":"BadJwtToken"}""") });

        PushOutcome outcome = await Sender(handler).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(PushOutcome.Failed, outcome);
        Assert.Contains("answered 403", _logs.Text, StringComparison.Ordinal);
        Assert.Contains("reason BadJwtToken", _logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"reason":"see https://192.0.2.7/x"}""")]
    [InlineData("""{"reason":"SECRETSECRETSECRETSECRETSECRETSECRETSECRET"}""")]
    [InlineData("<html>SECRET</html>")]
    public async Task A_reason_that_is_not_a_short_word_is_left_out_of_the_log(string body)
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(body) });

        await Sender(handler).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Contains("answered 403", _logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("reason", _logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", _logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.7", _logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(201, PushOutcome.Delivered)]
    [InlineData(202, PushOutcome.Delivered)]
    [InlineData(404, PushOutcome.Gone)]
    [InlineData(410, PushOutcome.Gone)]
    [InlineData(413, PushOutcome.Failed)]
    [InlineData(400, PushOutcome.Failed)]
    [InlineData(401, PushOutcome.Failed)]
    [InlineData(429, PushOutcome.Retry)]
    [InlineData(500, PushOutcome.Retry)]
    [InlineData(503, PushOutcome.Retry)]
    public async Task The_push_services_answer_is_told_as_an_outcome(int status, PushOutcome expected)
    {
        var handler = new Handler(_ => new HttpResponseMessage((HttpStatusCode)status));

        PushOutcome outcome = await Sender(handler).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(expected, outcome);
    }

    [Fact]
    public async Task A_redirect_is_a_failure_and_is_not_followed()
    {
        var handler = new Handler(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://192.0.2.9/elsewhere");
            return redirect;
        });

        PushOutcome outcome = await Sender(handler).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(PushOutcome.Failed, outcome);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_push_service_that_asks_to_wait_is_retried_after_that_wait()
    {
        var handler = new Handler(_ =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return busy;
        });

        PushSendResult result = await Sender(handler).SendDetailedAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(PushOutcome.Retry, result.Outcome);
        Assert.Equal(TimeSpan.FromMinutes(2), result.RetryAfter);
    }

    [Fact]
    public async Task A_retry_after_given_as_a_date_is_the_time_until_then()
    {
        var handler = new Handler(_ =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(_time.GetUtcNow().AddSeconds(90));
            return busy;
        });

        PushSendResult result = await Sender(handler).SendDetailedAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(90), result.RetryAfter);
    }

    [Fact]
    public async Task A_retry_after_date_in_the_past_asks_for_no_wait()
    {
        var handler = new Handler(_ =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(_time.GetUtcNow().AddMinutes(-5));
            return busy;
        });

        PushSendResult result = await Sender(handler).SendDetailedAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(PushOutcome.Retry, result.Outcome);
        Assert.Null(result.RetryAfter);
    }

    [Fact]
    public async Task A_send_that_hangs_is_a_retry_after_ten_seconds_on_the_clock()
    {
        using var hang = new Hanging();
        Task<PushOutcome> send = Sender(hang).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);
        await hang.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        _time.Advance(TimeSpan.FromSeconds(9));
        Assert.False(send.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(PushOutcome.Retry, await send.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void The_push_client_is_built_without_a_redirect_a_cookie_or_a_long_connect()
    {
        using SocketsHttpHandler handler = WebPushSender.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(TimeSpan.FromSeconds(5), handler.ConnectTimeout);
        Assert.NotNull(handler.ConnectCallback);
    }

    [Fact]
    public void Hosts_added_for_tests_are_called_out_in_a_warning_at_start()
    {
        _ = Sender(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Created)), extraHosts: ["push.test:8443"]);

        CapturedLogs.Line line = Assert.Single(_logs.Lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Contains("push.test:8443", line.ToString(), StringComparison.Ordinal);
        Assert.Contains("BULLSEYE_PUSH_EXTRA_HOSTS", line.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wait_longer_than_an_hour_is_cut_to_an_hour()
    {
        var handler = new Handler(_ =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromDays(3));
            return busy;
        });

        PushSendResult result = await Sender(handler).SendDetailedAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(TimeSpan.FromHours(1), result.RetryAfter);
    }

    [Fact]
    public async Task A_service_that_cannot_be_reached_is_a_retry()
    {
        var handler = new Handler(_ => throw new HttpRequestException("no route"));

        PushOutcome outcome = await Sender(handler).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(PushOutcome.Retry, outcome);
    }

    [Fact]
    public async Task A_caller_that_cancels_is_not_told_the_service_failed()
    {
        var handler = new Handler(_ => throw new TaskCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Sender(handler).SendAsync(_device.Subscription(Endpoint), Payload(), TimeSpan.FromHours(1), "normal", cancelled.Token));
    }

    [Theory]
    [InlineData("https://192.0.2.5/x")]
    [InlineData("http://fcm.googleapis.com/x")]
    [InlineData("https://fcm.googleapis.com.evil.example/x")]
    [InlineData("https://localhost/x")]
    [InlineData("not an address")]
    public async Task A_stored_address_that_is_not_a_push_service_is_never_sent_to(string endpoint)
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Created));

        PushOutcome outcome = await Sender(handler).SendAsync(_device.Subscription(endpoint), Payload(), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        Assert.Equal(PushOutcome.Failed, outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task The_endpoint_path_never_appears_in_a_log_line()
    {
        string payload = """{"v":1,"title":"SECRET-PAYLOAD-TEXT"}""";
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Gone, HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadRequest })
        {
            var answering = new Handler(_ => new HttpResponseMessage(status));
            await Sender(answering).SendAsync(_device.Subscription(Endpoint), Payload(payload), TimeSpan.FromHours(1), "normal", CancellationToken.None);
        }

        var failing = new Handler(_ => throw new HttpRequestException("could not reach https://fcm.googleapis.com/fcm/send/SECRET-DEVICE-PATH-123"));
        await Sender(failing).SendAsync(_device.Subscription(Endpoint), Payload(payload), TimeSpan.FromHours(1), "normal", CancellationToken.None);
        await Sender(failing).SendAsync(_device.Subscription("https://192.0.2.5/SECRET-DEVICE-PATH-123"), Payload(payload), TimeSpan.FromHours(1), "normal", CancellationToken.None);

        string log = _logs.Text;
        Assert.NotEmpty(_logs.Lines);
        Assert.DoesNotContain("SECRET-DEVICE-PATH-123", log, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-PAYLOAD-TEXT", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_device.P256dhText, log, StringComparison.Ordinal);
        Assert.DoesNotContain(_device.AuthText, log, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.5", log, StringComparison.Ordinal);
        Assert.Contains(".googleapis.com", log, StringComparison.Ordinal);
    }

    private static byte[] FromBase64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }

    private sealed class Hanging : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly List<Seen> _requests = [];

        public IReadOnlyList<Seen> Requests
        {
            get
            {
                lock (_requests)
                {
                    return [.. _requests];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var seen = new Seen(
                request.Method,
                request.RequestUri!,
                body,
                string.Join(',', request.Content?.Headers.ContentEncoding ?? []),
                request.Content?.Headers.ContentType?.MediaType,
                request.Headers.ToDictionary(header => header.Key, header => string.Join(',', header.Value), StringComparer.OrdinalIgnoreCase));
            lock (_requests)
            {
                _requests.Add(seen);
            }

            return answer(request);
        }

        internal sealed record Seen(HttpMethod Method, Uri Uri, byte[] Body, string ContentEncoding, string? ContentType, Dictionary<string, string> Headers)
        {
            public string? Header(string name) => Headers.GetValueOrDefault(name);
        }
    }
}
