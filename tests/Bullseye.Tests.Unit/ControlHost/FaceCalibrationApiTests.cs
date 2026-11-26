using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 9 (D10): an admin marks face matches right or wrong, and once enough are reviewed the box proposes a match threshold the admin
/// accepts, audited with both values. The face events are as <see cref="FaceIngest"/> writes them; scores are made up, no real face.
/// </summary>
public sealed class FaceCalibrationApiTests
{
    private const string Calibration = "api/v1/faces/calibration";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();
        return host;
    }

    private static async Task<string> PersonAsync(ControlHostFixture host)
    {
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/faces/identities", new { name = "Person A" });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    /// <summary>A track's face event naming <paramref name="identity"/> at <paramref name="score"/> (none: an unknown face); returns the sighting's id.</summary>
    private static string Sighting(ControlHostFixture host, string? identity, double score, bool suggested = false)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow.AddMinutes(-5);
        string objectId = GlobalIds.New(now, Random);
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = objectId,
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
            [EnrichmentIngest.ModelData] = "arcface",
            [EnrichmentIngest.ModelVersionData] = "1",
            [EnrichmentIngest.ListsData] = "[]",
        };
        if (identity is not null && suggested)
        {
            // A middle-tier near miss, as FaceIngest writes it: the suggestion only, never a name.
            data[FaceIngest.SuggestionData] = string.Create(CultureInfo.InvariantCulture,
                $$"""{"identityId":"{{identity}}","name":"Person A","confidence":{{score:0.000}},"method":"face"}""");
        }
        else if (identity is not null)
        {
            data[FaceIngest.IdentityData] = identity;
            data[FaceIngest.NameData] = "Person A";
            data[FaceIngest.MethodData] = "face";
            data[EnrichmentIngest.ConfidenceData] = score.ToString("0.000", CultureInfo.InvariantCulture);
            data[FaceIngest.WordData] = "likely";
        }

        host.Services.GetRequiredService<EventStore>().Insert(new BoxEvent(EnrichmentIngest.EventIdOf("faces", objectId), AnalysisSources.ServerAnalytics, "face", "gate",
            EventSeverity.Info, now, now.AddSeconds(5), "Face recognition: face", data));
        return objectId;
    }

    private static async Task<HttpStatusCode> VerdictAsync(HttpClient client, string sighting, string verdict)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync($"api/v1/faces/sightings/{sighting}/verdict", new { verdict });
        return response.StatusCode;
    }

    /// <summary>25 right matches from 0.5 to 0.9 and 5 wrong ones from 0.30 to 0.34, each reviewed.</summary>
    private static async Task ReviewThirtyAsync(ControlHostFixture host, string person)
    {
        for (int n = 0; n < 25; n++)
        {
            Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, Sighting(host, person, 0.5 + (n * 0.4 / 24)), "right"));
        }

        for (int n = 0; n < 5; n++)
        {
            Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, Sighting(host, person, 0.30 + (n * 0.01)), "wrong"));
        }
    }

    [Fact]
    public async Task Accepting_the_proposal_is_audited_with_both_values()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string person = await PersonAsync(host);
        await ReviewThirtyAsync(host, person);

        JsonElement before = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(30, before.GetProperty("reviewed").GetInt32());
        Assert.Equal(5, before.GetProperty("wrong").GetInt32());
        Assert.Equal(0.35, before.GetProperty("proposed").GetDouble(), 6);
        // Wrong matches above today's 28%: a raise, which needs only the point estimate under 1 in 100.
        Assert.Equal("raise", before.GetProperty("rule").GetString());
        Assert.Equal(0.28, before.GetProperty("current").GetDouble(), 6);
        Assert.False(before.GetProperty("calibrated").GetBoolean());

        using HttpResponseMessage accepted = await host.Client.PostAsync($"{Calibration}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        JsonElement after = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(after.GetProperty("calibrated").GetBoolean());
        Assert.Equal(0.35, after.GetProperty("current").GetDouble(), 6);
        Assert.Equal(0.35, host.Services.GetRequiredService<SettingsStore>().ResolveGlobal().Settings.FaceMatchThreshold, 6);
        Assert.True(host.Services.GetRequiredService<FaceCalibrationStore>().IsCalibrated());

        // Who, the setting and both values, as whole percents; no name of a person.
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(audit, entry => entry.Action == "settings_changed");
        Assert.Contains(SettingPaths.FaceMatchThreshold, row.Description, StringComparison.Ordinal);
        Assert.Contains("from 28% to 35%", row.Description, StringComparison.Ordinal);
        Assert.Contains("30 reviewed matches, 5 of them wrong", row.Description, StringComparison.Ordinal);
        Assert.Contains("Cameras with their own threshold keep it", row.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("Person A", row.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_calibration_says_when_the_threshold_in_force_was_accepted()
    {
        await using ControlHostFixture host = await StartAsync();
        await ReviewThirtyAsync(host, await PersonAsync(host));

        // A new box: never calibrated, so no time.
        JsonElement before = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(JsonValueKind.Null, before.GetProperty("calibratedAt").ValueKind);

        using HttpResponseMessage accepted = await host.Client.PostAsync($"{Calibration}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        DateTimeOffset answered = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("calibratedAt").GetDateTimeOffset();
        // The box's clock (the fixture's own time) at the accept.
        Assert.Equal(host.Time.GetUtcNow().ToUnixTimeMilliseconds(), answered.ToUnixTimeMilliseconds());

        JsonElement after = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(answered, after.GetProperty("calibratedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task An_accept_of_another_value_than_the_proposal_is_refused_and_the_one_proposed_is_kept_as_calibrated()
    {
        await using ControlHostFixture host = await StartAsync();
        await ReviewThirtyAsync(host, await PersonAsync(host));

        // The button said 33%; the proposal is 35% now: nothing is written.
        using HttpResponseMessage moved = await host.Client.PostAsJsonAsync($"{Calibration}/accept", new { threshold = 0.33 });
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
        Assert.Equal("urn:bullseye:problem:calibration-changed",
            (await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Equal(0.28, host.Services.GetRequiredService<SettingsStore>().ResolveGlobal().Settings.FaceMatchThreshold, 6);
        Assert.False(host.Services.GetRequiredService<FaceCalibrationStore>().IsCalibrated());

        using HttpResponseMessage accepted = await host.Client.PostAsJsonAsync($"{Calibration}/accept", new { threshold = 0.35 });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        JsonElement after = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0.35, after.GetProperty("calibratedThreshold").GetDouble(), 6);

        // A threshold set by hand afterwards: the calibration still says which value it accepted.
        Assert.True(host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [SettingPaths.FaceMatchThreshold] = JsonSerializer.SerializeToElement(0.4),
        }).IsSaved);
        JsonElement later = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(0.4, later.GetProperty("current").GetDouble(), 6);
        Assert.Equal(0.35, later.GetProperty("calibratedThreshold").GetDouble(), 6);
    }

    [Fact]
    public async Task Accepting_sets_only_the_global_threshold_and_a_cameras_own_stays()
    {
        await using ControlHostFixture host = await StartAsync();
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { FaceRecognition = true, FaceMatchThreshold = 0.5 }).IsSaved);
        await ReviewThirtyAsync(host, await PersonAsync(host));

        using HttpResponseMessage accepted = await host.Client.PostAsync($"{Calibration}/accept", null);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(0.35, settings.ResolveGlobal().Settings.FaceMatchThreshold, 6);
        Assert.Equal(0.5, settings.Resolve("gate").Settings.FaceMatchThreshold, 6);
    }

    [Fact]
    public async Task Suggestions_are_reviewed_too_so_a_proposal_can_go_below_todays_threshold()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string person = await PersonAsync(host);
        // Near misses under today's 28%, reviewed through the route: 5 wrong suggestions at 0.20 to 0.22 and 5 right ones at 0.24 up.
        foreach (double score in new[] { 0.20, 0.205, 0.21, 0.215, 0.22 })
        {
            Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, Sighting(host, person, score, suggested: true), "wrong"));
        }

        for (int n = 0; n < 5; n++)
        {
            Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, Sighting(host, person, 0.24 + (n * 0.01), suggested: true), "right"));
        }

        // 25 more right: 30 kept above 23%, none wrong, is no reason to lower (95% upper bound 9.5%), and nothing to raise. Lowering to
        // 27% would need 299 kept with none wrong; 27 are kept there now.
        FaceCalibrationStore store = host.Services.GetRequiredService<FaceCalibrationStore>();
        for (int n = 0; n < 25; n++)
        {
            store.SetVerdict($"right-{n}", person, "admin", FaceCalibrationStore.Right, 0.3 + (n * 0.02));
        }

        JsonElement few = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(35, few.GetProperty("reviewed").GetInt32());
        Assert.Equal(JsonValueKind.Null, few.GetProperty("proposed").ValueKind);
        Assert.Equal(JsonValueKind.Null, few.GetProperty("rule").ValueKind);
        Assert.Equal(299 - 27, few.GetProperty("lowerNeeds").GetInt32());

        // 270 more right, 300 kept above 23% with none wrong: the bound is under 1 in 100, so it may lower.
        for (int n = 25; n < 295; n++)
        {
            store.SetVerdict($"right-{n}", person, "admin", FaceCalibrationStore.Right, 0.3 + ((n % 30) * 0.02));
        }

        JsonElement calibration = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(0.23, calibration.GetProperty("proposed").GetDouble(), 6);
        Assert.Equal("lower", calibration.GetProperty("rule").GetString());
        Assert.Equal(JsonValueKind.Null, calibration.GetProperty("lowerNeeds").ValueKind);

        using HttpResponseMessage accepted = await host.Client.PostAsync($"{Calibration}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(0.23, host.Services.GetRequiredService<SettingsStore>().ResolveGlobal().Settings.FaceMatchThreshold, 6);
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "settings_changed" && entry.Description.Contains("from 28% to 23%", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fewer_than_30_reviewed_matches_proposes_nothing_and_accept_answers_409()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host);
        Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, Sighting(host, person, 0.6), "right"));
        Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, Sighting(host, person, 0.3), "wrong"));

        JsonElement calibration = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(2, calibration.GetProperty("reviewed").GetInt32());
        Assert.Equal(JsonValueKind.Null, calibration.GetProperty("proposed").ValueKind);
        Assert.Equal(JsonValueKind.Null, calibration.GetProperty("rule").ValueKind);
        Assert.Equal(JsonValueKind.Null, calibration.GetProperty("lowerNeeds").ValueKind);

        using HttpResponseMessage accepted = await host.Client.PostAsync($"{Calibration}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, accepted.StatusCode);
        Assert.Equal(0.28, host.Services.GetRequiredService<SettingsStore>().ResolveGlobal().Settings.FaceMatchThreshold, 6);
        Assert.False(host.Services.GetRequiredService<FaceCalibrationStore>().IsCalibrated());
    }

    [Fact]
    public async Task Only_a_named_sighting_is_reviewed_and_a_second_verdict_replaces_the_first()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host);
        string named = Sighting(host, person, 0.6);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, await VerdictAsync(host.Client, Sighting(host, null, 0), "right"));
        Assert.Equal(HttpStatusCode.NotFound, await VerdictAsync(host.Client, GlobalIds.New(DateTimeOffset.UtcNow, Random), "right"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await VerdictAsync(host.Client, named, "maybe"));
        // A face naming a person who is no longer there keeps no review.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await VerdictAsync(host.Client, Sighting(host, "no-such-person", 0.7), "right"));

        Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, named, "right"));
        Assert.Equal(HttpStatusCode.NoContent, await VerdictAsync(host.Client, named, "wrong"));

        JsonElement calibration = await host.Client.GetFromJsonAsync<JsonElement>(Calibration);
        Assert.Equal(1, calibration.GetProperty("reviewed").GetInt32());
        Assert.Equal(1, calibration.GetProperty("wrong").GetInt32());
    }

    [Fact]
    public async Task While_face_recognition_is_off_reviews_and_accepts_answer_409_but_the_calibration_reads()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host);
        string named = Sighting(host, person, 0.6);
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = false }).IsSaved);

        using HttpResponseMessage verdict = await host.Client.PostAsJsonAsync($"api/v1/faces/sightings/{named}/verdict", new { verdict = "right" });
        using HttpResponseMessage accept = await host.Client.PostAsync($"{Calibration}/accept", null);

        foreach (HttpResponseMessage response in new[] { verdict, accept })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("urn:bullseye:problem:module-off", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        }

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(Calibration)).StatusCode);
        Assert.Empty(host.Services.GetRequiredService<FaceCalibrationStore>().Reviewed());
    }

    [Fact]
    public async Task A_viewer_cannot_review_or_calibrate()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host);
        string named = Sighting(host, person, 0.6);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.72"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);

        Assert.Equal(HttpStatusCode.Forbidden, await VerdictAsync(viewer, named, "wrong"));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(Calibration)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"{Calibration}/accept", null)).StatusCode);
    }
}
