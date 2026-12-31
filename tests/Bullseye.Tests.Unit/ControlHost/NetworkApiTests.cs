using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Network;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class NetworkApiTests
{
    private const string Api = "api/v1/network";

    [Fact]
    public async Task The_network_facts_name_interfaces_addresses_and_how_the_box_is_reached()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: started => started with
        {
            HttpsPort = 9443,
            HttpPort = 9080,
            PlainHttp = true,
            Hostnames = ["bullseye.test", "bullseye.example.com"],
            CertificateAddresses = [IPAddress.Parse("192.0.2.10")],
        });
        await host.SignInAsync();
        using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, string> { ["network.public_url"] = "https://nvr.example.com/box/" } });
        saved.EnsureSuccessStatusCode();

        using HttpResponseMessage response = await host.Client.GetAsync(Api);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement facts = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(Environment.MachineName, facts.GetProperty("hostname").GetString());
        Assert.Equal(9443, facts.GetProperty("httpsPort").GetInt32());
        Assert.Equal(9080, facts.GetProperty("httpPort").GetInt32());
        Assert.False(facts.GetProperty("proxyMode").GetBoolean());
        Assert.True(facts.GetProperty("plainHttp").GetBoolean());
        Assert.Equal("bullseye.example.com", facts.GetProperty("hostnames")[1].GetString());
        Assert.Equal("192.0.2.10", facts.GetProperty("certificateAddresses")[0].GetString());
        Assert.Equal("https://nvr.example.com/box", facts.GetProperty("publicUrl").GetString());
        JsonElement[] interfaces = [.. facts.GetProperty("interfaces").EnumerateArray()];
        Assert.NotEmpty(interfaces);
        foreach (JsonElement adapter in interfaces)
        {
            Assert.False(string.IsNullOrEmpty(adapter.GetProperty("name").GetString()));
            if (adapter.GetProperty("mac").GetString() is { } mac)
            {
                Assert.Matches("^([0-9a-f]{2}:){5}[0-9a-f]{2}$", mac);
            }

            foreach (JsonElement address in adapter.GetProperty("addresses").EnumerateArray())
            {
                Assert.True(IPAddress.TryParse(address.GetString(), out _));
            }
        }
    }

    [Fact]
    public async Task The_local_ca_downloads_without_a_session_and_the_page_shows_its_fingerprint()
    {
        using var keys = new TempDirectory();
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 28, 8, 0, 0, TimeSpan.Zero));
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(_ => ServingCertificate.Load(new ControlOptions { DataDirectory = keys.Path }, time)),
            withAdmin: true,
            https: true);

        using HttpResponseMessage download = await host.Client.GetAsync(Api + "/ca.crt");
        byte[] body = await download.Content.ReadAsByteArrayAsync();
        await host.SignInAsync();
        JsonElement facts = JsonDocument.Parse(await host.Client.GetStringAsync(Api)).RootElement;

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/x-x509-ca-cert", download.Content.Headers.ContentType!.ToString());
        Assert.Equal("inline; filename=\"bullseye-ca.crt\"", download.Content.Headers.ContentDisposition!.ToString());
        using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(body);
        using X509Certificate2 stored = LocalAuthority.LoadPublic(new ControlOptions { DataDirectory = keys.Path }.Keys)!;
        Assert.Equal(stored.Thumbprint, authority.Thumbprint);
        Assert.Equal("local", facts.GetProperty("certificate").GetString());
        JsonElement localCa = facts.GetProperty("localCa");
        Assert.Equal(authority.GetCertHashString(HashAlgorithmName.SHA256), localCa.GetProperty("sha256").GetString());
        Assert.StartsWith("CN=Bullseye local CA ", localCa.GetProperty("subject").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_local_ca_is_given_as_text_too_without_a_session_and_is_the_same_certificate()
    {
        using var keys = new TempDirectory();
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 28, 8, 0, 0, TimeSpan.Zero));
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(_ => ServingCertificate.Load(new ControlOptions { DataDirectory = keys.Path }, time)),
            withAdmin: true,
            https: true);

        byte[] binary = await host.Client.GetByteArrayAsync(Api + "/ca.crt");
        using HttpResponseMessage download = await host.Client.GetAsync(Api + "/ca.pem");
        string text = await download.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/x-pem-file", download.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("bullseye-ca.pem", download.Content.Headers.ContentDisposition.FileName);

        // One certificate and nothing after it: never the key that the authority signs with.
        Assert.Matches("^-----BEGIN CERTIFICATE-----\n[A-Za-z0-9+/=\n]+\n-----END CERTIFICATE-----\n$", text);
        using X509Certificate2 authority = X509Certificate2.CreateFromPem(text);
        Assert.Equal(binary, authority.RawData);
    }

    [Fact]
    public async Task With_the_users_own_certificate_no_ca_is_made_and_the_download_answers_404()
    {
        using var files = new TempDirectory();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 own = new CertificateRequest("CN=nvr.example.com", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UnixEpoch.AddYears(56), DateTimeOffset.UnixEpoch.AddYears(57));
        string certificateFile = Path.Combine(files.Path, "own.crt");
        await File.WriteAllTextAsync(certificateFile, own.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem() + "\n");
        var options = new ControlOptions { DataDirectory = files.Path, TlsCertificateFile = certificateFile };
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(_ => ServingCertificate.Load(options, new ManualTimeProvider(DateTimeOffset.UnixEpoch.AddYears(56)))),
            withAdmin: true,
            https: true,
            options: started => started with { TlsCertificateFile = certificateFile });

        using HttpResponseMessage download = await host.Client.GetAsync(Api + "/ca.crt");
        using HttpResponseMessage text = await host.Client.GetAsync(Api + "/ca.pem");
        await host.SignInAsync();
        JsonElement facts = JsonDocument.Parse(await host.Client.GetStringAsync(Api)).RootElement;

        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, text.StatusCode);
        Assert.False(File.Exists(Path.Combine(options.Keys, LocalAuthority.FileName)));
        Assert.Equal("own", facts.GetProperty("certificate").GetString());
        Assert.Equal(JsonValueKind.Null, facts.GetProperty("localCa").ValueKind);
    }

    [Fact]
    public async Task Behind_a_proxy_the_page_names_no_https_port_and_the_trusted_proxies()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        ControlOptions proxied = host.Services.GetRequiredService<ControlOptions>() with
        {
            ProxyMode = true,
            TrustedProxies = ["192.0.2.0/24"],
            BasePath = "/bullseye",
        };

        NetworkFactsModel facts = NetworkFacts.Read(proxied, host.Services.GetRequiredService<Bullseye.Control.Host.Store.SettingsStore>());

        Assert.True(facts.ProxyMode);
        Assert.Null(facts.HttpsPort);
        Assert.Equal("/bullseye", facts.BasePath);
        Assert.Equal(["192.0.2.0/24"], facts.TrustedProxies);
        Assert.Null(facts.PublicUrl);
        Assert.Equal("proxy", facts.Certificate);
        Assert.Null(facts.LocalCa);
    }

    [Fact]
    public async Task Only_admins_reach_the_network_routes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.PostAsync(Api + "/check", null)).StatusCode);
        await host.SignInAsync();
        using (Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<Bullseye.Control.Host.Store.ControlDatabase>().Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE users SET role = 'Viewer';";
            command.ExecuteNonQuery();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PostAsync(Api + "/check", null)).StatusCode);
    }

    [Fact]
    public async Task The_check_route_answers_a_check_per_target_and_logs_no_address()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
            services.AddHttpClient(ConnectivityCheck.ClientName).ConfigurePrimaryHttpMessageHandler(() => new Answering(HttpStatusCode.MethodNotAllowed)));
        await host.SignInAsync();

        using HttpResponseMessage response = await host.Client.PostAsync(Api + "/check", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement[] checks = [.. JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("checks").EnumerateArray()];

        Assert.Equal(["pushGoogle", "pushMozilla", "pushApple", "pushMicrosoft"], checks.Select(c => c.GetProperty("target").GetString()));
        Assert.All(checks, c => Assert.True(c.GetProperty("ok").GetBoolean()));
        Assert.All(checks, c => Assert.Equal("Reachable.", c.GetProperty("detail").GetString()));
        Assert.DoesNotContain("googleapis", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_check_answers_a_fixed_detail_and_takes_at_most_five_seconds()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 8, 0, 0, TimeSpan.Zero));
        var silent = new Silent();
        var check = new ConnectivityCheck(new Factory(silent), time, () => new MailEndpoint("mail.example.com", 587), silent.ProbeAsync);

        Task<IReadOnlyList<CheckModel>> run = check.RunAsync(CancellationToken.None);
        for (int target = 0; target < 5; target++)
        {
            await silent.Arrivals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            time.Advance(TimeSpan.FromSeconds(5));
        }

        IReadOnlyList<CheckModel> checks = await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(["pushGoogle", "pushMozilla", "pushApple", "pushMicrosoft", "mailServer"], checks.Select(c => c.Target));
        Assert.All(checks, c => Assert.False(c.Ok));
        Assert.All(checks, c => Assert.Equal("No answer within 5 s.", c.Detail));
    }

    [Fact]
    public async Task A_failure_is_told_in_one_of_the_fixed_sentences_and_any_http_answer_counts_as_reachable()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 8, 0, 0, TimeSpan.Zero));
        var handler = new ByHost(new Dictionary<string, Func<HttpResponseMessage>>
        {
            ["fcm.googleapis.com"] = () => new HttpResponseMessage(HttpStatusCode.MethodNotAllowed),
            ["updates.push.services.mozilla.com"] = () => throw new HttpRequestException(HttpRequestError.NameResolutionError, "https://updates.push.services.mozilla.com/ could not be found"),
            ["web.push.apple.com"] = () => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused", new SocketException((int)SocketError.ConnectionRefused)),
            ["wns2-par02p.notify.windows.com"] = () => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "tls", new AuthenticationException("untrusted")),
        });
        var check = new ConnectivityCheck(new Factory(handler), time, () => new MailEndpoint("mail.example.com", 25), (_, _, _) => throw new SocketException((int)SocketError.HostNotFound));

        IReadOnlyList<CheckModel> checks = await check.RunAsync(CancellationToken.None);

        Assert.Equal(
            [
                ("pushGoogle", true, "Reachable."),
                ("pushMozilla", false, "The name does not resolve."),
                ("pushApple", false, "The connection was refused."),
                ("pushMicrosoft", false, "The certificate is not trusted."),
                ("mailServer", false, "The name does not resolve."),
            ],
            checks.Select(c => (c.Target, c.Ok, c.Detail)));
        Assert.DoesNotContain(checks, c => c.Detail.Contains("example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_fits_no_named_case_is_told_as_a_failure_and_never_as_a_refusal_or_a_server_error()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 8, 0, 0, TimeSpan.Zero));
        var handler = new ByHost(new Dictionary<string, Func<HttpResponseMessage>>
        {
            ["fcm.googleapis.com"] = () => throw new HttpRequestException(HttpRequestError.ConnectionError, "x", new SocketException((int)SocketError.NetworkUnreachable)),
            ["updates.push.services.mozilla.com"] = () => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "tls without a cause"),
            ["web.push.apple.com"] = () => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused", new SocketException((int)SocketError.ConnectionRefused)),
            ["wns2-par02p.notify.windows.com"] = () => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://elsewhere.example.com/") } },
        });
        var check = new ConnectivityCheck(new Factory(handler), time, () => new MailEndpoint("mail.example.com", 70000), (_, _, _) => throw new ArgumentOutOfRangeException("port"));

        IReadOnlyList<CheckModel> checks = await check.RunAsync(CancellationToken.None);

        Assert.Equal(
            [
                ("pushGoogle", false, "The connection failed."),
                ("pushMozilla", false, "The connection failed."),
                ("pushApple", false, "The connection was refused."),
                ("pushMicrosoft", true, "Reachable."),
                ("mailServer", false, "The connection failed."),
            ],
            checks.Select(c => (c.Target, c.Ok, c.Detail)));
    }

    [Fact]
    public async Task Without_a_mail_server_there_is_no_mail_check_and_the_named_client_allows_sixty_seconds_a_request()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 8, 0, 0, TimeSpan.Zero));
        var check = new ConnectivityCheck(new Factory(new Answering(HttpStatusCode.OK)), time, () => null);

        IReadOnlyList<CheckModel> checks = await check.RunAsync(CancellationToken.None);

        Assert.DoesNotContain(checks, c => c.Target == "mailServer");
        Assert.Equal(4, checks.Count);
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var factory = host.Services.GetRequiredService<IHttpClientFactory>();
        using HttpClient client = factory.CreateClient(ConnectivityCheck.ClientName);
        Assert.Equal(TimeSpan.FromSeconds(60), client.Timeout);
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Answering(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class ByHost(Dictionary<string, Func<HttpResponseMessage>> answers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answers[request.RequestUri!.Host]());
    }

    /// <summary>Never answers: it tells the test it was asked, then waits for the check to give up.</summary>
    private sealed class Silent : HttpMessageHandler
    {
        public Channel<bool> Arrivals { get; } = Channel.CreateUnbounded<bool>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Arrivals.Writer.WriteAsync(true, CancellationToken.None);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }

        public async Task ProbeAsync(string host, int port, CancellationToken cancellation)
        {
            await Arrivals.Writer.WriteAsync(true, CancellationToken.None);
            await Task.Delay(Timeout.Infinite, cancellation);
        }
    }
}
