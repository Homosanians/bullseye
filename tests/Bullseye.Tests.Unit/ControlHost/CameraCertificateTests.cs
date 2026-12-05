using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.ControlHost.AdoptionApiTests;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Certificate trust for cameras reached over HTTPS. The handshake is simulated: a
/// fake camera at 192.0.2.80:443 presents whichever certificate the test chose, and the box's own
/// decision (<see cref="CameraCertificates.Judge"/>) says whether the request goes through, as it
/// does in the product's TLS handshake. A refused handshake sends nothing to the camera.
/// </summary>
public sealed class CameraCertificateTests : IDisposable
{
    private const string Password = "sim-password";
    private const string Address = "192.0.2.80";

    private readonly X509Certificate2 _first = SelfSigned("CN=Sim camera one");
    private readonly X509Certificate2 _second = SelfSigned("CN=Sim camera two");

    public void Dispose()
    {
        _first.Dispose();
        _second.Dispose();
    }

    /// <summary>A camera over HTTPS whose certificate the box does not trust by itself (no chain, no name).</summary>
    private sealed class Camera
    {
        public X509Certificate2 Presented { get; set; } = null!;

        /// <summary>Requests that reached the camera: only after a handshake the box accepted.</summary>
        public int Reached;

        /// <summary>Of those, the ones the certificate check made (<see cref="CheckAsync"/>): the box's own work after an adoption reaches the camera too, at any time.</summary>
        public int ReachedByCheck;

        /// <summary>When set, the handshake fails before a certificate comes.</summary>
        public bool BrokenTls { get; set; }

        /// <summary>When set, the certificate chains to a root the box trusts, for the camera's name.</summary>
        public bool TrustedByBox { get; set; }
    }

    /// <summary>Runs the box's certificate decision as a handshake would, then the simulated camera.</summary>
    private sealed class HandshakeHandler(CameraCertificates certificates, Uri deviceService, Camera camera, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        // Read when the client is made, as the product's connector does: the handshake reads nothing.
        private readonly CameraCertificates.CameraStanding _standing = certificates.Standing(deviceService);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Scheme == Uri.UriSchemeHttps
                && (camera.BrokenTls || !certificates.Judge(_standing, deviceService, camera.Presented, camera.TrustedByBox ? SslPolicyErrors.None : SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch)))
            {
                throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established.");
            }

            Interlocked.Increment(ref camera.Reached);
            if (Checking.Value)
            {
                Interlocked.Increment(ref camera.ReachedByCheck);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    private async Task<(ControlHostFixture Host, Camera Camera)> HostAsync()
    {
        var camera = new Camera { Presented = _first };
        ControlHostFixture? host = null;
        host = await ControlHostFixture.StartAsync(services =>
            services.AddSingleton<OnvifConnector>(provider => service => service.Host == Address
                ? new HandshakeHandler(provider.GetRequiredService<CameraCertificates>(), service, camera, new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Https, host!.Time) { Secure = true }))
                : new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)) { Unreachable = true }));
        await host.SignInAsync();
        host.Media.Preview = request => new Wire.PreviewReply
        {
            Streams =
            {
                request.Streams.Select(stream => new Wire.PreviewStream
                {
                    Role = stream.Role,
                    Connected = true,
                    Codec = "avc1.64001F",
                    Width = 1280,
                    Height = 720,
                    FramesPerSecond = 25,
                    GopSeconds = 1,
                    BitsPerSecond = 1_000_000,
                }),
            },
        };
        return (host, camera);
    }

    /// <summary>Set in the flow of <see cref="CheckAsync"/> only, which its requests carry into the handler.</summary>
    private static readonly AsyncLocal<bool> Checking = new();

    /// <summary>Runs the certificate check: how many requests it made that reached the camera.</summary>
    private static async Task<int> CheckAsync(ControlHostFixture host, Camera camera)
    {
        int before = camera.ReachedByCheck;
        Checking.Value = true;
        await host.Services.GetRequiredService<CameraCertificateWatch>().CheckAsync(CancellationToken.None);
        return camera.ReachedByCheck - before;
    }

    private static X509Certificate2 SelfSigned(string subject)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    private static string Sha256(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> ProbeAsync(ControlHostFixture host) =>
        SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = Address, port = 443 });

    /// <summary>Probes the camera, trusts the certificate it shows, starts the adoption, tests and confirms it: the camera's id.</summary>
    private static async Task<string> AdoptAsync(ControlHostFixture host)
    {
        (_, JsonElement problem, _) = await ProbeAsync(host);
        string cameraId = problem.GetProperty("cameraId").GetString()!;
        (HttpStatusCode trusted, _, _) = await SendAsync(host.Client, HttpMethod.Post, $"discovery/cameras/{cameraId}/certificate", new { sha256 = problem.GetProperty("certificate").GetProperty("sha256").GetString() });
        Assert.Equal(HttpStatusCode.OK, trusted);
        (HttpStatusCode started, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.Created, started);
        string id = adoption.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Status);
        (HttpStatusCode confirmed, JsonElement device, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.Equal(HttpStatusCode.Created, confirmed);
        return device.GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement> HealthAsync(ControlHostFixture host) =>
        JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/health")).RootElement.Clone();

    private static IEnumerable<JsonElement> CertificateAlerts(JsonElement health) => AlertsOf(health, "camera-certificate-changed");

    private static IEnumerable<JsonElement> AlertsOf(JsonElement health, string kind) =>
        health.GetProperty("alerts").EnumerateArray().Where(alert => alert.GetProperty("kind").GetString() == kind);

    [Theory]
    [InlineData(CameraTlsTrust.TrustOnFirstUse, null, "A", false, CertificateVerdict.Untrusted)]
    [InlineData(CameraTlsTrust.TrustOnFirstUse, null, "A", true, CertificateVerdict.Accepted)]
    [InlineData(CameraTlsTrust.TrustOnFirstUse, "A", "A", false, CertificateVerdict.Accepted)]
    [InlineData(CameraTlsTrust.TrustOnFirstUse, "A", "B", false, CertificateVerdict.Changed)]
    [InlineData(CameraTlsTrust.TrustOnFirstUse, "A", "B", true, CertificateVerdict.Changed)]
    [InlineData(CameraTlsTrust.RequireTrusted, null, "A", false, CertificateVerdict.Untrusted)]
    [InlineData(CameraTlsTrust.RequireTrusted, null, "A", true, CertificateVerdict.Accepted)]
    [InlineData(CameraTlsTrust.RequireTrusted, "A", "A", false, CertificateVerdict.Untrusted)]
    [InlineData(CameraTlsTrust.RequireTrusted, "A", "A", true, CertificateVerdict.Accepted)]
    [InlineData(CameraTlsTrust.RequireTrusted, "A", "B", true, CertificateVerdict.Changed)]
    public void A_pinned_certificate_is_the_only_one_accepted_and_require_trusted_is_never_loosened_by_a_pin(CameraTlsTrust trust, string? pinned, string presented, bool trustedByBox, CertificateVerdict expected)
    {
        Assert.Equal(expected, CertificatePolicy.Judge(trust, pinned, presented, trustedByBox));
    }

    [Fact]
    public void What_is_kept_of_a_certificate_is_its_fingerprint_subject_and_dates_and_never_its_key()
    {
        CameraCertificate kept = CameraCertificate.Of(_first);

        Assert.Equal(Sha256(_first), kept.Sha256);
        Assert.Equal(64, kept.Sha256.Length);
        Assert.Equal("CN=Sim camera one", kept.Subject);
        Assert.Equal((new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero)), (kept.NotBefore, kept.NotAfter));
        Assert.Equal(95, kept.Grouped.Length);
        Assert.Equal(kept.Sha256[..2] + ":" + kept.Sha256[2..4], kept.Grouped[..5]);
        Assert.Equal(kept, CameraCertificate.FromJson(kept.ToJson()));
        Assert.DoesNotContain("PRIVATE", kept.ToJson(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CN=a b", CameraCertificate.CleanSubject("CN=a‮\n  b\u0000"));
        Assert.Equal(CameraCertificate.MaxSubjectLength, CameraCertificate.CleanSubject(new string('x', 1000)).Length);
        Assert.Null(CameraCertificate.FromJson("""{"Sha256":"not hex","Subject":"x"}"""));
    }

    [Fact]
    public async Task On_first_use_the_wizard_is_shown_the_certificate_and_nothing_is_sent_to_the_camera_until_it_is_trusted()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement problem, _) = await ProbeAsync(host);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-certificate-untrusted"), (status, problem.GetProperty("type").GetString()));
        Assert.True(problem.GetProperty("canTrust").GetBoolean());
        Assert.False(problem.GetProperty("changed").GetBoolean());
        JsonElement shown = problem.GetProperty("certificate");
        Assert.Equal((Sha256(_first), "CN=Sim camera one"), (shown.GetProperty("sha256").GetString(), shown.GetProperty("subject").GetString()));
        Assert.Equal(new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero), shown.GetProperty("notAfter").GetDateTimeOffset());
        Assert.Equal(0, camera.Reached);

        // A login sent before the certificate is trusted goes nowhere: the handshake is refused first.
        string cameraId = problem.GetProperty("cameraId").GetString()!;
        (status, JsonElement refused, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = Password });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-certificate-untrusted"), (status, refused.GetProperty("type").GetString()));
        Assert.Equal(0, camera.Reached);

        (status, JsonElement found, _) = await SendAsync(host.Client, HttpMethod.Post, $"discovery/cameras/{cameraId}/certificate", new { sha256 = shown.GetProperty("sha256").GetString() });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((Sha256(_first), Address, true), (found.GetProperty("certificate").GetProperty("sha256").GetString(), found.GetProperty("name").GetString(), found.GetProperty("secure").GetBoolean()));
        Assert.True(camera.Reached > 0);

        (status, _, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Contains(Sha256(_first), host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_certificate_trusted_comes_from_what_the_box_saw_never_from_the_request()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        (_, JsonElement problem, _) = await ProbeAsync(host);
        string cameraId = problem.GetProperty("cameraId").GetString()!;

        // Another fingerprint than the one the camera presents: nothing is trusted, and what the box saw is shown again.
        (HttpStatusCode status, JsonElement refused, _) = await SendAsync(host.Client, HttpMethod.Post, $"discovery/cameras/{cameraId}/certificate", new { sha256 = Sha256(_second) });
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:certificate-not-shown"), (status, refused.GetProperty("type").GetString()));
        Assert.Equal(Sha256(_first), refused.GetProperty("certificate").GetProperty("sha256").GetString());
        (status, _, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId, username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);

        // No fingerprint, or a camera that presented none: nothing is trusted either.
        (status, _, _) = await SendAsync(host.Client, HttpMethod.Post, $"discovery/cameras/{cameraId}/certificate", new { });
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Null(host.Services.GetRequiredService<CameraCertificates>().TrustedForNew(new Uri($"https://{Address}:443/onvif/device_service")));
        Assert.Equal(0, camera.Reached);

        // The camera changes its certificate between the showing and the click: the one shown is no longer what it presents.
        camera.Presented = _second;
        (status, problem, _) = await ProbeAsync(host);
        Assert.Equal(Sha256(_second), problem.GetProperty("certificate").GetProperty("sha256").GetString());
        (status, refused, _) = await SendAsync(host.Client, HttpMethod.Post, $"discovery/cameras/{cameraId}/certificate", new { sha256 = Sha256(_first) });
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(Sha256(_second), refused.GetProperty("certificate").GetProperty("sha256").GetString());
    }

    [Fact]
    public async Task Trusting_a_found_camera_and_adding_it_are_audited_without_its_address()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        await AuditHooksTests.StartAuditAsync(host);
        string id = await AdoptAsync(host);

        IReadOnlyList<Bullseye.Control.Host.Store.StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.Contains(rows, row => row.Action == "device_added" && row.CameraId == id);
        Assert.Contains(rows, row => row.Action == "device_changed" && row.CameraId is null && row.Description.Contains("trusted a new certificate for", StringComparison.Ordinal));
        Assert.DoesNotContain(Address, string.Join(' ', rows.Select(row => row.Description)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adopted_camera_keeps_its_pin_and_every_later_call_accepts_exactly_that_certificate()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);

        CameraRecord stored = host.Services.GetRequiredService<CameraStore>().Find(id)!;
        Assert.Equal((Sha256(_first), null), (stored.Certificate?.Sha256, stored.OfferedCertificate));
        (HttpStatusCode status, JsonElement devices, _) = await SendAsync(host.Client, HttpMethod.Get, "devices");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(Sha256(_first), devices.GetProperty("items")[0].GetProperty("certificate").GetProperty("sha256").GetString());

        // A matching certificate: the check reaches the camera and changes nothing.
        Assert.Equal(1, await CheckAsync(host, camera));
        Assert.Empty(CertificateAlerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_changed_certificate_is_refused_with_an_alert_shown_beside_the_old_one_and_trusted_again_only_when_confirmed()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);
        // The read after the adoption runs in the background and saves the camera's audio facts with a new configuration version: the
        // version the check must not move is the one after it, not one it may still overtake.
        Assert.True(SpinWait.SpinUntil(() => host.Services.GetRequiredService<CameraStore>().AudioFacts(id) is not null, TimeSpan.FromSeconds(10)),
            "the read after the adoption never saved the camera's audio facts");
        long version = host.Services.GetRequiredService<ControlDatabase>().ConfigVersion;

        camera.Presented = _second;
        int before = camera.Reached;
        CameraCertificateWatch watch = host.Services.GetRequiredService<CameraCertificateWatch>();
        await watch.CheckAsync(CancellationToken.None);

        // Refused before anything was sent, with a warning naming the camera.
        Assert.Equal(before, camera.Reached);
        JsonElement alert = Assert.Single(CertificateAlerts(await HealthAsync(host)));
        Assert.Equal(("warning", id), (alert.GetProperty("severity").GetString(), alert.GetProperty("cameraId").GetString()));
        Assert.Contains(Sha256(_second), host.Logs.Text, StringComparison.Ordinal);

        // The panel shows both, and recording is not touched: no new configuration, nothing pushed.
        (_, JsonElement devices, _) = await SendAsync(host.Client, HttpMethod.Get, "devices");
        JsonElement device = devices.GetProperty("items")[0];
        Assert.Equal((Sha256(_first), Sha256(_second)), (device.GetProperty("certificate").GetProperty("sha256").GetString(), device.GetProperty("offeredCertificate").GetProperty("sha256").GetString()));
        Assert.Equal(version, host.Services.GetRequiredService<ControlDatabase>().ConfigVersion);
        Assert.All(host.Media.Applied.ToArray(), applied => Assert.True(applied.Version <= version));

        // Checked again it stays refused, and is said once.
        await watch.CheckAsync(CancellationToken.None);
        Assert.Equal(before, camera.Reached);
        Assert.Single(host.Logs.Lines, line => line.Message.Contains(Sha256(_second), StringComparison.Ordinal) && line.Message.Contains("not the trusted", StringComparison.Ordinal));

        // Trusting a fingerprint the camera does not present trusts nothing.
        (HttpStatusCode status, JsonElement refused, _) = await SendAsync(host.Client, HttpMethod.Post, $"devices/{id}/certificate", new { sha256 = Sha256(_first) });
        Assert.Equal((HttpStatusCode.Conflict, Sha256(_second)), (status, refused.GetProperty("certificate").GetProperty("sha256").GetString()));

        (status, JsonElement retrusted, _) = await SendAsync(host.Client, HttpMethod.Post, $"devices/{id}/certificate", new { sha256 = Sha256(_second) });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((Sha256(_second), JsonValueKind.Null), (retrusted.GetProperty("certificate").GetProperty("sha256").GetString(), retrusted.GetProperty("offeredCertificate").ValueKind));
        Assert.Empty(CertificateAlerts(await HealthAsync(host)));
        Assert.Equal(1, await CheckAsync(host, camera));

        // The old certificate is now the changed one.
        camera.Presented = _first;
        await watch.CheckAsync(CancellationToken.None);
        Assert.Single(CertificateAlerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task The_trusted_certificate_coming_back_clears_the_alert()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);
        CameraCertificateWatch watch = host.Services.GetRequiredService<CameraCertificateWatch>();

        camera.Presented = _second;
        await watch.CheckAsync(CancellationToken.None);
        Assert.Single(CertificateAlerts(await HealthAsync(host)));

        camera.Presented = _first;
        await watch.CheckAsync(CancellationToken.None);
        Assert.Empty(CertificateAlerts(await HealthAsync(host)));
        Assert.Null(host.Services.GetRequiredService<CameraStore>().Find(id)!.OfferedCertificate);
    }

    [Fact]
    public async Task Require_trusted_refuses_a_self_signed_camera_and_says_what_can_be_changed()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        (HttpStatusCode saved, _, _) = await SendAsync(host.Client, HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["cameras.tls_trust"] = "require_trusted" } });
        Assert.Equal(HttpStatusCode.OK, saved);

        (HttpStatusCode status, JsonElement problem, _) = await ProbeAsync(host);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-certificate-untrusted"), (status, problem.GetProperty("type").GetString()));
        Assert.False(problem.GetProperty("canTrust").GetBoolean());
        Assert.Contains(problem.GetProperty("hints").EnumerateArray(), hint => hint.GetString()!.Contains("Trust on first use", StringComparison.Ordinal));
        (status, JsonElement refused, _) = await SendAsync(host.Client, HttpMethod.Post, $"discovery/cameras/{problem.GetProperty("cameraId").GetString()}/certificate", new { sha256 = Sha256(_first) });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, false), (status, refused.GetProperty("canTrust").GetBoolean()));
        Assert.Equal(0, camera.Reached);
    }

    [Fact]
    public async Task A_camera_switched_to_require_trusted_is_refused_with_its_pin_and_cannot_be_trusted_again_by_fingerprint()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);
        (HttpStatusCode saved, _, _) = await SendAsync(host.Client, HttpMethod.Patch, $"devices/{id}/settings", new { values = new Dictionary<string, object> { ["cameras.tls_trust"] = "require_trusted" } });
        Assert.Equal(HttpStatusCode.OK, saved);

        // The check does not reach the camera; the box's own work after the adoption may, at any time, so only the check's requests are counted.
        Assert.Equal(0, await CheckAsync(host, camera));

        // The refusal comes from the setting, not from a change: another alert, with its own words,
        // and the camera "offers" the very certificate it has pinned, which nothing can trust again.
        JsonElement health = await HealthAsync(host);
        Assert.Empty(CertificateAlerts(health));
        JsonElement alert = Assert.Single(AlertsOf(health, "camera-certificate-untrusted"));
        Assert.Equal(id, alert.GetProperty("cameraId").GetString());
        Assert.Contains("setting requires a certificate from an authority this server trusts", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("another HTTPS certificate", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
        (_, JsonElement devices, _) = await SendAsync(host.Client, HttpMethod.Get, "devices");
        JsonElement device = devices.GetProperty("items")[0];
        Assert.Equal(device.GetProperty("certificate").GetProperty("sha256").GetString(), device.GetProperty("offeredCertificate").GetProperty("sha256").GetString());

        (HttpStatusCode status, JsonElement refused, _) = await SendAsync(host.Client, HttpMethod.Post, $"devices/{id}/certificate", new { sha256 = Sha256(_first) });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-certificate-untrusted"), (status, refused.GetProperty("type").GetString()));

        // Switched back to trust on first use, the pinned certificate is accepted again and the alert goes.
        (saved, _, _) = await SendAsync(host.Client, HttpMethod.Patch, $"devices/{id}/settings", new { values = new Dictionary<string, object> { ["cameras.tls_trust"] = "trust_on_first_use" } });
        Assert.Equal(HttpStatusCode.OK, saved);
        await host.Services.GetRequiredService<CameraCertificateWatch>().CheckAsync(CancellationToken.None);
        health = await HealthAsync(host);
        Assert.Empty(AlertsOf(health, "camera-certificate-untrusted"));
        Assert.Empty(CertificateAlerts(health));
    }

    [Fact]
    public async Task A_changed_certificate_under_require_trusted_is_still_a_change_and_an_untrusted_one_of_an_unpinned_camera_is_the_settings_refusal()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);
        CameraCertificateWatch watch = host.Services.GetRequiredService<CameraCertificateWatch>();
        (HttpStatusCode saved, _, _) = await SendAsync(host.Client, HttpMethod.Patch, $"devices/{id}/settings", new { values = new Dictionary<string, object> { ["cameras.tls_trust"] = "require_trusted" } });
        Assert.Equal(HttpStatusCode.OK, saved);

        // Another certificate than the pinned one is a change, whatever the setting.
        camera.Presented = _second;
        await watch.CheckAsync(CancellationToken.None);
        JsonElement health = await HealthAsync(host);
        Assert.Single(CertificateAlerts(health));
        Assert.Empty(AlertsOf(health, "camera-certificate-untrusted"));

        // A camera without a pin that presents a certificate the box does not trust: the setting refuses it.
        using (Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand unpin = connection.CreateCommand())
        {
            unpin.CommandText = "UPDATE cameras SET certificate = NULL, offered_certificate = NULL WHERE id = $id;";
            unpin.Parameters.AddWithValue("$id", id);
            unpin.ExecuteNonQuery();
        }

        await watch.CheckAsync(CancellationToken.None);
        health = await HealthAsync(host);
        Assert.Empty(CertificateAlerts(health));
        Assert.Single(AlertsOf(health, "camera-certificate-untrusted"));
    }

    [Fact]
    public async Task The_alert_of_an_unpinned_camera_clears_when_the_certificate_it_presents_is_one_the_box_trusts()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);
        CameraCertificateWatch watch = host.Services.GetRequiredService<CameraCertificateWatch>();
        using (Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand unpin = connection.CreateCommand())
        {
            unpin.CommandText = "UPDATE cameras SET certificate = NULL WHERE id = $id;";
            unpin.Parameters.AddWithValue("$id", id);
            unpin.ExecuteNonQuery();
        }

        await watch.CheckAsync(CancellationToken.None);
        Assert.Single(CertificateAlerts(await HealthAsync(host)));

        camera.TrustedByBox = true;
        await watch.CheckAsync(CancellationToken.None);

        Assert.Empty(CertificateAlerts(await HealthAsync(host)));
        Assert.Null(host.Services.GetRequiredService<CameraStore>().Find(id)!.OfferedCertificate);
    }

    [Fact]
    public async Task A_certificate_refused_while_a_camera_is_being_added_is_logged_once_however_often_it_is_asked_for()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            await ProbeAsync(host);
        }

        Assert.Single(host.Logs.Lines, line => line.Message.Contains("does not trust yet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Https_that_fails_before_a_certificate_comes_offers_nothing_to_trust()
    {
        (ControlHostFixture host, Camera camera) = await HostAsync();
        await using ControlHostFixture owned = host;
        camera.BrokenTls = true;

        (HttpStatusCode status, JsonElement problem, _) = await ProbeAsync(host);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-unreachable"), (status, problem.GetProperty("type").GetString()));
        Assert.Contains("HTTPS could not be opened", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_of_the_release_before_pins_comes_forward_with_none_and_a_damaged_pin_is_named_not_used()
    {
        using var directory = new Storage.TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        var box = new Bullseye.Security.SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], Bullseye.Security.SecretPurposes.CameraCredential);
        using (ControlDatabase old = ControlDatabase.Open(path, [ControlDatabase.Migrations[0]]))
        {
            using Microsoft.Data.Sqlite.SqliteConnection connection = old.Connect();
            using Microsoft.Data.Sqlite.SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO cameras (id, name, manufacturer, model, host, device_service, secret, created_ms) VALUES ('gate', 'Gate', 'Sim', 'H264', '192.0.2.80', 'https://192.0.2.80/onvif/device_service', x'00', 0);";
            insert.ExecuteNonQuery();
        }

        using ControlDatabase database = ControlDatabase.Open(path);
        var cameras = new CameraStore(database, box);
        CameraRecord gate = cameras.Find("gate")!;
        Assert.Equal((null, null, null), (gate.Certificate, gate.OfferedCertificate, gate.Problem));

        using (Microsoft.Data.Sqlite.SqliteConnection connection = database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand damage = connection.CreateCommand())
        {
            damage.CommandText = "UPDATE cameras SET certificate = 'not json' WHERE id = 'gate';";
            damage.ExecuteNonQuery();
        }

        gate = cameras.Find("gate")!;
        Assert.Null(gate.Certificate);
        Assert.Contains("trusted HTTPS certificate cannot be read", gate.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_reached_over_https_is_asked_everything_over_the_same_https()
    {
        var time = new Media.ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var device = new Uri($"https://{Address}:443/onvif/device_service");
        using var http = new HttpClient(new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Https, time)));
        var client = new OnvifClient(http, device, time, Microsoft.Extensions.Logging.Abstractions.NullLogger<OnvifClient>.Instance);
        client.SetCredentials("viewer", Password);

        // The responder names its media service on plain HTTP, as some cameras do.
        Uri media = await client.GetMediaServiceAsync(CancellationToken.None);

        Assert.Equal((Uri.UriSchemeHttps, Address, 443), (media.Scheme, media.Host, media.Port));
    }

    /// <summary>The box's decision on a certificate it does not trust (no chain, no name), made with an older standing than the camera has now.</summary>
    private static void Refuse(CameraCertificates certificates, CameraCertificates.CameraStanding standing, X509Certificate2 presented) =>
        Assert.False(certificates.Judge(standing, new Uri($"https://{Address}:443/onvif/device_service"), presented, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));

    [Fact]
    public async Task Under_trust_on_first_use_an_offer_equal_to_the_pin_is_not_stored()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;
        string id = await AdoptAsync(host);
        var store = host.Services.GetRequiredService<CameraStore>();
        Assert.Equal(Sha256(_first), store.Find(id)!.Certificate?.Sha256);
        using var meter = new System.Diagnostics.Metrics.Meter("test");
        var certificates = new CameraCertificates(store, host.Services.GetRequiredService<SettingsStore>(), host.Time, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("test"), meter, work => { });

        // A handshake that began before the user trusted the certificate: it knew no pin, so it offers the certificate that is the pin now.
        Refuse(certificates, new CameraCertificates.CameraStanding(id, null, CameraTlsTrust.TrustOnFirstUse, false), _first);
        certificates.Flush();

        Assert.Null(store.Find(id)!.OfferedCertificate);
    }

    /// <summary>A logger that fails on the line that says an untrusted certificate was written, as a sink that is broken would.</summary>
    private sealed class FailingLogger : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            string line = formatter(state, exception);
            if (line.Contains("does not trust", StringComparison.Ordinal))
            {
                throw new NotSupportedException("the sink is broken");
            }

            Lines.Add(line);
        }
    }

    [Fact]
    public async Task An_offered_certificate_is_written_even_when_the_flush_throws()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        var store = host.Services.GetRequiredService<CameraStore>();
        var logger = new FailingLogger();
        using var meter = new System.Diagnostics.Metrics.Meter("test");
        // Nothing runs until Flush is called here: both offers are waiting when it does.
        var certificates = new CameraCertificates(store, host.Services.GetRequiredService<SettingsStore>(), host.Time, logger, meter, work => { });

        foreach (string camera in (string[])["gate", "yard"])
        {
            Refuse(certificates, new CameraCertificates.CameraStanding(camera, null, CameraTlsTrust.TrustOnFirstUse, false), _first);
        }

        certificates.Flush();

        Assert.Equal((Sha256(_first), Sha256(_first)), (store.Find("gate")!.OfferedCertificate?.Sha256, store.Find("yard")!.OfferedCertificate?.Sha256));
        Assert.Equal(2, logger.Lines.Count(line => line.Contains("could not be written", StringComparison.Ordinal)));
    }
}
