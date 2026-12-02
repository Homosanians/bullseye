using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>What the API writes to the audit log: the right rows, one for a playback and not one a segment, and never a secret.</summary>
public sealed class AuditHooksTests
{
    private const string Password = "a-long-enough-password";

    private static Task<ControlHostFixture> StartAsync() => ControlHostFixture.StartAsync(services => services.AddHostedService<LogServices>());

    private static void AddCamera(ControlHostFixture host, string address = "192.0.2.10")
    {
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", address, null, null, null, host.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
    }

    /// <summary>Stops the host, which writes what waits, and reads the whole log, oldest first.</summary>
    private static async Task<IReadOnlyList<StoredAudit>> RowsAsync(ControlHostFixture host)
    {
        await host.StopAsync();
        return [.. host.Services.GetRequiredService<AuditStore>().List(new AuditQuery(null, null, null, null, null, null, null, 1000)).Reverse()];
    }

    /// <summary>Starts the audit writer in a host that was started without it, for a test in another class.</summary>
    internal static Task StartAuditAsync(ControlHostFixture host) => host.Services.GetRequiredService<AuditLog>().StartAsync(CancellationToken.None);

    /// <summary>Writes what the audit writer holds and reads the whole log, oldest first.</summary>
    internal static async Task<IReadOnlyList<StoredAudit>> FlushAuditAsync(ControlHostFixture host)
    {
        await host.Services.GetRequiredService<AuditLog>().StopAsync(CancellationToken.None);
        return [.. host.Services.GetRequiredService<AuditStore>().List(new AuditQuery(null, null, null, null, null, null, null, 1000)).Reverse()];
    }

    private static string Everything(IEnumerable<StoredAudit> rows) =>
        string.Join('\n', rows.Select(row => string.Join('|', row.Description, row.Target, row.ActorName, row.ActorId, row.CameraId, row.Action)));

    [Fact]
    public async Task Signing_in_out_and_a_refused_sign_in_are_audited_without_the_typed_name()
    {
        await using ControlHostFixture host = await StartAsync();
        using HttpResponseMessage refused = await host.NewBrowser().PostAsJsonAsync("api/v1/session", new { username = "typed-by-mistake-secret", password = "wrong-password-here" });
        await host.SignInAsync();
        using HttpResponseMessage signedOut = await host.Client.DeleteAsync("api/v1/session");
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);

        // The start's own system rows (a one-time migration) are not what this test is about.
        IReadOnlyList<StoredAudit> rows = [.. (await RowsAsync(host)).Where(row => row.ActorKind != "system")];

        Assert.Equal([AuditActions.SignInRefused, AuditActions.SignIn, AuditActions.SignOut], rows.Select(row => row.Action));
        Assert.Equal("A sign-in was refused.", rows[0].Description);
        Assert.Equal(("refused", null), (rows[0].Outcome, rows[0].ActorName));
        Assert.Equal($"{ControlHostFixture.AdminUser} signed in.", rows[1].Description);
        Assert.Equal($"{ControlHostFixture.AdminUser} signed out.", rows[2].Description);
        Assert.DoesNotContain("typed-by-mistake-secret", Everything(rows), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Opening_a_live_socket_is_audited_once()
    {
        await using ControlHostFixture host = await StartAsync();
        AddCamera(host);
        await host.SignInAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        host.Media.Live = (_, _, _) => forRelay;

        using WebSocket browser = await BrowserAsync(host, "devices/gate/live/main");
        await core.SendAsync(new byte[] { 1 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        await browser.ReceiveAsync(new byte[8], CancellationToken.None);

        IReadOnlyList<StoredAudit> live = [.. (await RowsAsync(host)).Where(row => row.Action == AuditActions.LiveViewed)];

        StoredAudit row = Assert.Single(live);
        Assert.Equal(($"{ControlHostFixture.AdminUser} watched Gate, main stream, live.", "gate"), (row.Description, row.CameraId));
    }

    [Fact]
    public async Task Watching_a_recording_writes_one_audit_row_per_ten_minutes_not_one_per_segment()
    {
        await using ControlHostFixture host = await StartAsync();
        AddCamera(host);
        await host.SignInAsync();
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };

        for (int segment = 0; segment < 50; segment++)
        {
            using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/recordings/main/{1_791_878_400_000 + (segment * 1000)}.mp4");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            host.Time.Advance(TimeSpan.FromSeconds(10));
        }

        // 500 s have passed. Another stream is a key of its own.
        using HttpResponseMessage other = await host.Client.GetAsync("api/v1/devices/gate/recordings/sub/1791878400000.mp4");
        host.Time.Advance(TimeSpan.FromSeconds(101));
        using HttpResponseMessage later = await host.Client.GetAsync("api/v1/devices/gate/recordings/main/1791878460000.mp4");

        IReadOnlyList<StoredAudit> played = [.. (await RowsAsync(host)).Where(row => row.Action == AuditActions.PlaybackViewed)];

        Assert.Equal(
            [("main", "gate"), ("sub", "gate"), ("main", "gate")],
            played.Select(row => (row.Description.Contains("main stream", StringComparison.Ordinal) ? "main" : "sub", row.CameraId)));
        Assert.All(played, row => Assert.Equal($"{ControlHostFixture.AdminUser} played back Gate, {(row.Description.Contains("main", StringComparison.Ordinal) ? "main" : "sub")} stream.", row.Description));
    }

    [Fact]
    public void The_playback_throttle_lets_one_view_through_in_ten_minutes_for_each_user_camera_and_stream()
    {
        var throttle = new ViewAuditThrottle();
        DateTimeOffset start = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

        Assert.True(throttle.ShouldWrite("u1", "gate", "main", start));
        Assert.False(throttle.ShouldWrite("u1", "gate", "main", start.AddMinutes(9)));
        Assert.True(throttle.ShouldWrite("u2", "gate", "main", start.AddMinutes(9)));
        Assert.True(throttle.ShouldWrite("u1", "yard", "main", start.AddMinutes(9)));
        Assert.True(throttle.ShouldWrite("u1", "gate", "sub", start.AddMinutes(9)));
        Assert.True(throttle.ShouldWrite("u1", "gate", "main", start.AddSeconds(601)));
    }

    [Fact]
    public async Task A_burst_of_refusals_is_one_row_with_a_count()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");

        for (int attempt = 0; attempt < 20; attempt++)
        {
            using HttpResponseMessage response = await userf.GetAsync("api/v1/logs/audit");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            host.Time.Advance(TimeSpan.FromMilliseconds(1500));
        }

        IReadOnlyList<StoredAudit> refused = [.. (await RowsAsync(host)).Where(row => row.Action == AuditActions.AccessRefused)];

        StoredAudit row = Assert.Single(refused);
        Assert.Equal((20, "refused", "Userf"), (row.Count, row.Outcome, row.ActorName));
        Assert.Equal("Userf was refused ViewAudit.", row.Description);
    }

    [Fact]
    public async Task A_settings_change_names_the_paths_and_never_the_values()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage response = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { ["network.public_url"] = "https://marker-value.example.test" } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IReadOnlyList<StoredAudit> rows = await RowsAsync(host);

        StoredAudit changed = Assert.Single(rows, row => row.Action == AuditActions.SettingsChanged);
        Assert.Equal($"{ControlHostFixture.AdminUser} changed settings: network.public_url.", changed.Description);
        Assert.DoesNotContain("marker-value", Everything(rows), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_user_change_is_audited_with_who_did_it()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        JsonElement created = await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password });
        string id = created.GetProperty("user").GetProperty("id").GetString()!;

        using HttpResponseMessage changed = await host.Client.PatchAsJsonAsync($"api/v1/users/{id}", new { name = "Userf Q" });
        using HttpResponseMessage password = await host.Client.PutAsJsonAsync($"api/v1/users/{id}/password", new { newPassword = "another-long-enough-password" });
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"api/v1/users/{id}");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (changed.StatusCode, password.StatusCode, deleted.StatusCode));

        IReadOnlyList<StoredAudit> rows = [.. (await RowsAsync(host)).Where(row => row.Action != AuditActions.SignIn && row.ActorKind != "system")];

        Assert.Equal([AuditActions.UserCreated, AuditActions.UserChanged, AuditActions.PasswordChanged, AuditActions.UserDeleted], rows.Select(row => row.Action));
        Assert.All(rows, row => Assert.Equal(ControlHostFixture.AdminUser, row.ActorName));
        Assert.Equal("admin created Userf (viewOnly).", rows[0].Description);
        Assert.Equal("admin changed Userf Q: name.", rows[1].Description);
        Assert.Equal("admin set a new password for Userf Q.", rows[2].Description);
        Assert.Equal("admin deleted Userf Q.", rows[3].Description);
    }

    [Fact]
    public async Task Device_changes_are_audited_with_the_camera()
    {
        await using ControlHostFixture host = await StartAsync();
        AddCamera(host);
        await host.SignInAsync();

        using HttpResponseMessage renamed = await host.Client.PatchAsJsonAsync("api/v1/devices/gate", new { name = "Front Gate" });
        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/devices/gate");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent), (renamed.StatusCode, deleted.StatusCode));

        IReadOnlyList<StoredAudit> rows = [.. (await RowsAsync(host)).Where(row => row.CameraId == "gate")];

        Assert.Equal([AuditActions.DeviceChanged, AuditActions.DeviceDeleted], rows.Select(row => row.Action));
        Assert.Equal("admin renamed Front Gate.", rows[0].Description);
        Assert.Equal("admin deleted Front Gate.", rows[1].Description);
    }

    [Fact]
    public async Task No_audit_row_holds_a_password_token_or_stream_address()
    {
        await using ControlHostFixture host = await StartAsync();
        AddCamera(host);
        await host.SignInAsync();

        // A sign-in with a password typed into the name field, a password change, an invite opened, a login replaced.
        using HttpResponseMessage typed = await host.NewBrowser().PostAsJsonAsync("api/v1/session", new { username = "marker-typed-password", password = "marker-wrong-password" });
        using HttpResponseMessage changed = await host.Client.PutAsJsonAsync("api/v1/session/password", new { currentPassword = ControlHostFixture.AdminPassword, newPassword = "marker-new-admin-password" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        JsonElement created = await UsersApiTests.CreateAsync(host.Client, new { name = "Ines", email = "marker-mail@example.test", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } });
        string link = created.GetProperty("invite").GetProperty("link").GetString()!;
        string token = link[(link.IndexOf("/#/invite/", StringComparison.Ordinal) + "/#/invite/".Length)..];
        using HttpResponseMessage accepted = await host.NewBrowser(IPAddress.Parse("192.0.2.30")).PostAsJsonAsync("api/v1/invites/accept", new { token, password = "marker-invite-password" });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        using HttpResponseMessage login = await host.Client.PutAsJsonAsync("api/v1/devices/gate/login", new { username = "marker-camera-user", password = "marker-camera-password", mainAddress = "rtsp://192.0.2.77/marker-stream-path", subAddress = (string?)null });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        IReadOnlyList<StoredAudit> rows = await RowsAsync(host);

        Assert.Contains(rows, row => row.Action == AuditActions.InviteAccepted);
        Assert.Contains(rows, row => row.Description == "admin replaced the login of Gate.");
        string all = string.Join('\n', rows.Select(row => string.Join('|', row.Description, row.Target, row.ActorName, row.ActorId, row.CameraId, row.SourceAddress)));
        foreach (string marker in (string[])["marker-", token, "192.0.2.77", "stream-path", "@"])
        {
            Assert.DoesNotContain(marker, all, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Reopening_a_live_socket_within_ten_minutes_is_one_row()
    {
        await using ControlHostFixture host = await StartAsync();
        AddCamera(host);
        await host.SignInAsync();
        host.Media.Live = (_, _, _) => Pair().ForRelay;

        using WebSocket first = await BrowserAsync(host, "devices/gate/live/main");
        using WebSocket second = await BrowserAsync(host, "devices/gate/live/main");

        Assert.Single((await RowsAsync(host)), row => row.Action == AuditActions.LiveViewed);
    }

    [Fact]
    public async Task A_refusal_on_a_camera_route_names_the_camera()
    {
        await using ControlHostFixture host = await StartAsync();
        AddCamera(host);
        await host.SignInAsync();
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");

        using HttpResponseMessage response = await userf.GetAsync("api/v1/devices/gate/settings");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        StoredAudit row = Assert.Single((await RowsAsync(host)), row => row.Action == AuditActions.AccessRefused);
        Assert.Equal(("Userf was refused EditCamera on Gate.", "gate"), (row.Description, row.CameraId));
    }

    [Fact]
    public async Task An_invite_is_audited_by_the_name_only()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        JsonElement created = await UsersApiTests.CreateAsync(host.Client, new { name = "Ines", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } });
        string id = created.GetProperty("user").GetProperty("id").GetString()!;
        using HttpResponseMessage sent = await host.Client.PostAsync($"api/v1/users/{id}/invite", null);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);

        IReadOnlyList<StoredAudit> rows = await RowsAsync(host);

        Assert.Contains(rows, row => row.Action == AuditActions.UserCreated && row.Description == "admin created Ines (viewOnly, invited).");
        Assert.Contains(rows, row => row.Action == AuditActions.InviteSent && row.Description == "admin sent an invite to Ines.");
        Assert.DoesNotContain("#/invite", Everything(rows), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_sign_ins_from_one_address_are_one_row_with_a_count()
    {
        await using ControlHostFixture host = await StartAsync();
        HttpClient guesser = host.NewBrowser(IPAddress.Parse("192.0.2.50"));
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage response = await guesser.PostAsJsonAsync("api/v1/session", new { username = "someone", password = "wrong-password-" + attempt });
        }

        StoredAudit row = Assert.Single((await RowsAsync(host)), row => row.Action == AuditActions.SignInRefused);
        Assert.Equal((5, "192.0.2.50"), (row.Count, row.SourceAddress));
    }

    [Fact]
    public async Task A_flood_of_refused_sign_ins_from_many_addresses_ends_in_one_row_for_the_rest()
    {
        await using ControlHostFixture host = await StartAsync();
        for (int last = 1; last <= 30; last++)
        {
            using HttpResponseMessage response = await host.NewBrowser(IPAddress.Parse("192.0.2." + last)).PostAsJsonAsync("api/v1/session", new { username = "someone", password = "wrong-password" });
        }

        IReadOnlyList<StoredAudit> refused = [.. (await RowsAsync(host)).Where(row => row.Action == AuditActions.SignInRefused)];

        Assert.Equal(21, refused.Count);
        StoredAudit rest = Assert.Single(refused, row => row.Description.Contains("more than 20 addresses", StringComparison.Ordinal));
        Assert.Equal(10, rest.Count);
        Assert.NotNull(rest.SourceAddress);
    }

    [Fact]
    public void An_audit_write_that_fails_does_not_fail_the_request()
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<IAuditLog>(new ThrowingAudit()).BuildServiceProvider(),
        };

        context.Record(AuditActions.SignOut, "Ann signed out.");
        context.Record(new AuditEntry(AuditActions.SignOut, "done", "user", null, null, null, null, "Ann signed out.", null));
    }

    private sealed class ThrowingAudit : IAuditLog
    {
        public void Write(AuditEntry entry) => throw new InvalidOperationException("the audit is broken");
    }

    private static (WebSocket ForRelay, WebSocket Core) Pair()
    {
        var pipe = new DuplexPipe();
        return (WebSocket.CreateFromStream(pipe.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero }), WebSocket.CreateFromStream(pipe.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero }));
    }

    private static Task<WebSocket> BrowserAsync(ControlHostFixture host, string path)
    {
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = host.Cookies.GetCookieHeader(host.BaseAddress);
            request.Headers.Origin = "http://bullseye.test";
        };
        return client.ConnectAsync(new Uri("ws://bullseye.test/api/v1/" + path), CancellationToken.None);
    }
}
