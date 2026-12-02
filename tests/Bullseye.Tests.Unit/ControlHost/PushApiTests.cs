using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PushApiTests
{
    private const string Subscriptions = "api/v1/notifications/push/subscriptions";

    private static object Body(PushTestDevice device, string endpoint = "https://fcm.googleapis.com/fcm/send/abc", string label = "Chrome on Android") =>
        new { endpoint, keys = new { p256dh = device.P256dhText, auth = device.AuthText }, label };

    private static async Task<HttpClient> VeraAsync(ControlHostFixture host)
    {
        await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "Userf",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");
        return userf;
    }

    [Fact]
    public async Task A_user_sees_and_removes_only_their_own_devices()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient userf = await VeraAsync(host);
        using var adminsPhone = new PushTestDevice();
        using var verasPhone = new PushTestDevice();

        (HttpStatusCode added, JsonElement adminDevice) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, Body(adminsPhone, "https://fcm.googleapis.com/fcm/send/admin")));
        (_, JsonElement veraDevice) = await UsersApiTests.ReadAsync(await userf.PostAsJsonAsync(Subscriptions, Body(verasPhone, "https://web.push.apple.com/userf", "Safari on iPhone")));

        Assert.Equal(HttpStatusCode.Created, added);
        Assert.Equal("Chrome on Android", adminDevice.GetProperty("label").GetString());
        Assert.False(adminDevice.GetProperty("failing").GetBoolean());
        Assert.Equal(JsonValueKind.Null, adminDevice.GetProperty("lastDeliveredAt").ValueKind);

        // Each lists their own device alone; the answer never holds the address or the keys.
        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Subscriptions));
        (_, JsonElement veras) = await UsersApiTests.ReadAsync(await userf.GetAsync(Subscriptions));
        Assert.Equal([adminDevice.GetProperty("id").GetString()], admins.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        Assert.Equal([veraDevice.GetProperty("id").GetString()], veras.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        string text = admins.GetRawText() + veras.GetRawText() + adminDevice.GetRawText();
        Assert.DoesNotContain("googleapis", text, StringComparison.Ordinal);
        Assert.DoesNotContain(adminsPhone.P256dhText, text, StringComparison.Ordinal);
        Assert.DoesNotContain(adminsPhone.AuthText, text, StringComparison.Ordinal);

        // Userf cannot remove the admin's device: it answers as one that does not exist.
        string adminId = adminDevice.GetProperty("id").GetString()!;
        using HttpResponseMessage refused = await userf.DeleteAsync($"{Subscriptions}/{adminId}");
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        (_, JsonElement stillThere) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Subscriptions));
        Assert.Single(stillThere.GetProperty("items").EnumerateArray());

        // Each removes their own.
        using HttpResponseMessage removed = await host.Client.DeleteAsync($"{Subscriptions}/{adminId}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        (_, JsonElement none) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Subscriptions));
        Assert.Empty(none.GetProperty("items").EnumerateArray());
        using HttpResponseMessage removedAgain = await host.Client.DeleteAsync($"{Subscriptions}/{adminId}");
        Assert.Equal(HttpStatusCode.NotFound, removedAgain.StatusCode);
    }

    [Theory]
    [InlineData("https://192.0.2.5/x")]
    [InlineData("http://fcm.googleapis.com/x")]
    [InlineData("https://fcm.googleapis.com.evil.example/x")]
    [InlineData("https://user:pw@fcm.googleapis.com/x")]
    [InlineData("https://localhost/x")]
    [InlineData("not an address")]
    [InlineData("")]
    public async Task A_subscription_endpoint_outside_the_push_services_is_refused(string endpoint)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        using var device = new PushTestDevice();

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, Body(device, endpoint)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("urn:bullseye:problem:push-endpoint-refused", problem.GetProperty("type").GetString());
        Assert.Equal("This push service is not one Bullseye sends to.", problem.GetProperty("title").GetString());
        if (endpoint.Length > 0)
        {
            Assert.DoesNotContain(endpoint, problem.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(endpoint, host.Logs.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_device_with_keys_or_a_label_that_cannot_be_used_is_refused_field_by_field()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        using var device = new PushTestDevice();
        string shortKey = PushTestDevice.Base64Url(new byte[64]);
        string notStartingWith4 = PushTestDevice.Base64Url([.. new byte[] { 3 }, .. device.P256dh[1..]]);
        string offCurve = PushTestDevice.Base64Url([.. new byte[] { 4 }, .. new byte[64]]);
        string shortAuth = PushTestDevice.Base64Url(new byte[15]);

        async Task<(HttpStatusCode, JsonElement)> Post(string p256dh, string auth, string label) =>
            await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, new { endpoint = "https://fcm.googleapis.com/fcm/send/abc", keys = new { p256dh, auth }, label }));

        static string[] Paths(JsonElement problem) => [.. problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()!)];

        foreach (string bad in new[] { shortKey, notStartingWith4, offCurve, "not base64!" })
        {
            (HttpStatusCode status, JsonElement problem) = await Post(bad, device.AuthText, "Phone");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
            Assert.Equal(["keys.p256dh"], Paths(problem));
        }

        (_, JsonElement authProblem) = await Post(device.P256dhText, shortAuth, "Phone");
        Assert.Equal(["keys.auth"], Paths(authProblem));
        (_, JsonElement emptyLabel) = await Post(device.P256dhText, device.AuthText, "  ");
        Assert.Equal(["label"], Paths(emptyLabel));
        (_, JsonElement longLabel) = await Post(device.P256dhText, device.AuthText, new string('x', 101));
        Assert.Equal(["label"], Paths(longLabel));

        (HttpStatusCode ok, _) = await Post(device.P256dhText, device.AuthText, new string('x', 100));
        Assert.Equal(HttpStatusCode.Created, ok);
    }

    [Fact]
    public async Task An_eleventh_device_is_refused_until_one_is_removed()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        using var device = new PushTestDevice();
        string? first = null;
        for (int number = 1; number <= 10; number++)
        {
            (HttpStatusCode status, JsonElement added) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, Body(device, $"https://fcm.googleapis.com/fcm/send/d{number}")));
            Assert.Equal(HttpStatusCode.Created, status);
            first ??= added.GetProperty("id").GetString();
        }

        (HttpStatusCode refused, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, Body(device, "https://fcm.googleapis.com/fcm/send/d11")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused);
        Assert.Equal("urn:bullseye:problem:validation", problem.GetProperty("type").GetString());
        Assert.Equal("You have 10 devices with notifications. Remove one first.", problem.GetProperty("errors")[0].GetProperty("message").GetString());

        // A device that is one of the ten already is a refresh, not an eleventh.
        (HttpStatusCode again, _) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, Body(device, "https://fcm.googleapis.com/fcm/send/d3", "Renamed")));
        Assert.Equal(HttpStatusCode.Created, again);

        using HttpResponseMessage removed = await host.Client.DeleteAsync($"{Subscriptions}/{first}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        (HttpStatusCode fits, _) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Subscriptions, Body(device, "https://fcm.googleapis.com/fcm/send/d11")));
        Assert.Equal(HttpStatusCode.Created, fits);
    }

    [Fact]
    public async Task The_box_gives_its_public_key_to_a_signed_in_user_only()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using HttpResponseMessage signedOut = await host.Client.GetAsync("api/v1/notifications/push/key");
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement key) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/push/key"));

        Assert.Equal(HttpStatusCode.OK, status);
        byte[] point = Convert.FromBase64String(key.GetProperty("publicKey").GetString()!.Replace('-', '+').Replace('_', '/') + "=");
        Assert.Equal(65, point.Length);
        Assert.Equal(4, point[0]);
    }

    [Fact]
    public async Task The_vapid_key_is_made_once_and_kept_across_restarts()
    {
        using var keys = new TempDirectory();
        string first;
        await using (ControlHostFixture host = await ControlHostFixture.StartAsync(options: o => o with { KeyDirectory = keys.Path }))
        {
            await UsersApiTests.SignInAdminAsync(host);
            first = (await host.Client.GetFromJsonAsync<JsonElement>("api/v1/notifications/push/key")).GetProperty("publicKey").GetString()!;
        }

        string file = Path.Combine(keys.Path, "push-vapid.key");
        byte[] stored = await File.ReadAllBytesAsync(file);

        await using (ControlHostFixture again = await ControlHostFixture.StartAsync(options: o => o with { KeyDirectory = keys.Path }))
        {
            await UsersApiTests.SignInAdminAsync(again);
            string second = (await again.Client.GetFromJsonAsync<JsonElement>("api/v1/notifications/push/key")).GetProperty("publicKey").GetString()!;
            Assert.Equal(first, second);
        }

        Assert.Equal(stored, await File.ReadAllBytesAsync(file));
    }
}
