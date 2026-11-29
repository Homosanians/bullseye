using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.FaceSightingsApiTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// How often each person was seen, and when last (the People tab's list and a person's "Seen N times"): only the faces that named them
/// on the cameras whose recordings the user may watch, and only the people the user is shown. Made-up people and faces only.
/// </summary>
public sealed class FaceSeenApiTests
{
    private const string Seen = "api/v1/faces/seen";
    private const string People = "api/v1/faces/identities";

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<Bullseye.Control.Host.Store.SettingsStore>()
            .SaveCamera("gate", new Bullseye.Control.Domain.Settings.SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();
        return host;
    }

    private static async Task<HttpClient> UserAsync(ControlHostFixture host, ScopedUser user, byte octet)
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet}"));
        await user.SignInAsync(host, client);
        return client;
    }

    private static async Task<string> PersonAsync(ControlHostFixture host, string name, string sightingId)
    {
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(People, new { name, sightingId });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static Dictionary<string, (int Count, DateTimeOffset LastAt)> Counts(JsonElement answer) =>
        answer.GetProperty("items").EnumerateArray().ToDictionary(
            item => item.GetProperty("identityId").GetString()!,
            item => (item.GetProperty("count").GetInt32(), item.GetProperty("lastAt").GetDateTimeOffset()));

    [Fact]
    public async Task Each_person_is_counted_on_the_cameras_the_user_may_watch_with_the_last_time()
    {
        await using ControlHostFixture host = await StartAsync();
        string first = Track(host, "gate", FaceOf(1), ago: TimeSpan.FromHours(3));
        string person = await PersonAsync(host, "Person A", first);
        string second = Track(host, "gate", FaceOf(1, 0.1), ago: TimeSpan.FromHours(2));
        string yard = Track(host, "yard", FaceOf(1, 0.05), ago: TimeSpan.FromMinutes(5));
        string unknown = Track(host, "gate", FaceOf(4), ago: TimeSpan.FromMinutes(1));
        foreach (string track in new[] { first, second, yard })
        {
            FaceEvent(host, track, Named(person));
        }

        FaceEvent(host, unknown, new Dictionary<string, string>());

        Dictionary<string, (int Count, DateTimeOffset LastAt)> all = Counts(await host.Client.GetFromJsonAsync<JsonElement>(Seen));
        Assert.Equal([person], all.Keys);
        Assert.Equal(3, all[person].Count);
        Assert.Equal(host.Services.GetRequiredService<ObjectStore>().Find(yard)!.Start.ToUnixTimeMilliseconds(), all[person].LastAt.ToUnixTimeMilliseconds());

        // A user who may watch only the gate counts only its faces, and its last one.
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 101);
        Dictionary<string, (int Count, DateTimeOffset LastAt)> mine = Counts(await gina.GetFromJsonAsync<JsonElement>(Seen));
        Assert.Equal(2, mine[person].Count);
        Assert.Equal(host.Services.GetRequiredService<ObjectStore>().Find(second)!.Start.ToUnixTimeMilliseconds(), mine[person].LastAt.ToUnixTimeMilliseconds());

        // A user who may watch only the yard counts its one face.
        HttpClient yan = await UserAsync(host, ScopedUser.ViewOnly("yan", "yard") with { Features = FaceAccessTests.Views }, 102);
        Dictionary<string, (int Count, DateTimeOffset LastAt)> theirs = Counts(await yan.GetFromJsonAsync<JsonElement>(Seen));
        Assert.Equal(1, theirs[person].Count);

        // Without the faces feature, nothing is read.
        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 103);
        Assert.Equal(HttpStatusCode.Forbidden, (await eve.GetAsync(Seen)).StatusCode);
    }

    [Fact]
    public async Task A_person_not_shown_to_the_user_is_left_out()
    {
        await using ControlHostFixture host = await StartAsync();
        string yard = Track(host, "yard", FaceOf(2), ago: TimeSpan.FromMinutes(30));
        string person = await PersonAsync(host, "Person B", yard);
        FaceEvent(host, yard, Named(person));

        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 104);
        Assert.Empty(Counts(await gina.GetFromJsonAsync<JsonElement>(Seen)));
        Assert.Single(Counts(await host.Client.GetFromJsonAsync<JsonElement>(Seen)));
    }
}
