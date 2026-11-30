using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Every face the web lists says whether it may become a sample, by the add endpoint's own rule, so the screen never offers an add the
/// server refuses: at least 80 px whatever <c>faces.min_size</c> says, not marked small, quality at least the floor.
/// Synthetic faces only: placeholder JPEG bytes and made-up unit vectors.
/// </summary>
public sealed class FaceSampleEligibilityTests
{
    private const string Sightings = "api/v1/faces/sightings";
    private const string People = "api/v1/faces/identities";

    private static async Task<ControlHostFixture> StartAsync(int minSize)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true, FaceMinSize = minSize });
        await host.SignInAsync();
        return host;
    }

    private static string Unknown(ControlHostFixture host, int size, double quality = 0.8, bool small = false)
    {
        string track = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), quality: quality, small: small, size: size);
        FaceSightingsApiTests.FaceEvent(host, track, new Dictionary<string, string>());
        return track;
    }

    private static async Task<Dictionary<string, JsonElement>> SamplesAsync(ControlHostFixture host) =>
        (await host.Client.GetFromJsonAsync<JsonElement>(Sightings)).GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, item => item.GetProperty("sample"));

    private static async Task<string> PersonAsync(ControlHostFixture host)
    {
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(People, new { name = "Person A" });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task The_listed_eligibility_matches_the_add_endpoint_on_size_quality_and_the_small_mark()
    {
        // The owner's setup: recognition lowered to 64 px; the sample floor stays 80.
        await using ControlHostFixture host = await StartAsync(minSize: 64);
        string under = Unknown(host, 79);
        string floor = Unknown(host, 80);
        string blurred = Unknown(host, 120, quality: 0.29);
        string marked = Unknown(host, 120, small: true);
        string person = await PersonAsync(host);

        Dictionary<string, JsonElement> listed = await SamplesAsync(host);

        Assert.False(listed[under].GetProperty("eligible").GetBoolean());
        Assert.Equal("too_small", listed[under].GetProperty("reason").GetString());
        Assert.Equal(79, listed[under].GetProperty("sizePx").GetInt32());
        Assert.Equal(80, listed[under].GetProperty("neededPx").GetInt32());
        Assert.True(listed[floor].GetProperty("eligible").GetBoolean());
        Assert.Equal(JsonValueKind.Null, listed[floor].GetProperty("reason").ValueKind);
        Assert.Equal("low_quality", listed[blurred].GetProperty("reason").GetString());
        Assert.Equal("marked_small", listed[marked].GetProperty("reason").GetString());

        foreach ((string track, JsonElement sample) in listed)
        {
            using HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = track });
            Assert.Equal(sample.GetProperty("eligible").GetBoolean() ? HttpStatusCode.Created : HttpStatusCode.UnprocessableEntity, added.StatusCode);
        }
    }

    [Fact]
    public async Task A_camera_asking_more_than_80_px_needs_its_own_height()
    {
        await using ControlHostFixture host = await StartAsync(minSize: 100);
        string track = Unknown(host, 90);

        JsonElement sample = (await SamplesAsync(host))[track];

        Assert.Equal("too_small", sample.GetProperty("reason").GetString());
        Assert.Equal(100, sample.GetProperty("neededPx").GetInt32());
    }

    [Fact]
    public async Task A_refused_add_says_why_in_plain_words()
    {
        await using ControlHostFixture host = await StartAsync(minSize: 64);
        string person = await PersonAsync(host);
        string small = Unknown(host, 70);
        string blurred = Unknown(host, 120, quality: 0.1);

        using HttpResponseMessage tooSmall = await host.Client.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = small });
        using HttpResponseMessage unsharp = await host.Client.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = blurred });

        Assert.Contains("70 pixels high; a sample needs at least 80", await tooSmall.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("not sharp or frontal enough", await unsharp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
