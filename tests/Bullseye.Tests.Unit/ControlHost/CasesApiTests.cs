using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class CasesApiTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The box with two cameras, a media core that keeps locked footage, and the admin signed in on <c>host.Client</c>.</summary>
    internal static async Task<ControlHostFixture> HostAsync(int revision = Wire.ContractRevision.LockedRanges, Action<IServiceCollection>? services = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services);
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Media.Status.ContractRevision = revision;
        await UsersApiTests.SignInAdminAsync(host);
        await host.SyncAsync();
        return host;
    }

    internal static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, "api/v1/" + path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await UsersApiTests.ReadAsync(await client.SendAsync(request));
    }

    internal static async Task<string> MakeCaseAsync(HttpClient client, string title = "Broken gate")
    {
        (HttpStatusCode status, JsonElement made) = await SendAsync(client, HttpMethod.Post, "cases", new { title });
        Assert.Equal(HttpStatusCode.Created, status);
        return made.GetProperty("id").GetString()!;
    }

    internal static object Clip(string camera, int startMinute, int endMinute, string? note = null) =>
        new { cameraId = camera, stream = "main", start = Noon.AddMinutes(startMinute), end = Noon.AddMinutes(endMinute), note };

    internal static async Task<(HttpClient Client, string Id)> UserAsync(ControlHostFixture host, ScopedUser user, byte octet)
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet}"));
        string id = await user.SignInAsync(host, client);
        return (client, id);
    }

    private static async Task<(HttpStatusCode, string?)> KindAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        (HttpStatusCode status, JsonElement problem) = await SendAsync(client, method, path, body);
        return (status, problem.GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_user_sees_and_changes_only_their_own_cases_and_an_admin_sees_all()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, _) = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);
        string mine = await MakeCaseAsync(vic, "Vic's case");
        string admins = await MakeCaseAsync(host.Client, "Admin's case");

        (HttpStatusCode listed, JsonElement vicList) = await SendAsync(vic, HttpMethod.Get, "cases");
        (_, JsonElement adminList) = await SendAsync(host.Client, HttpMethod.Get, "cases");

        Assert.Equal(HttpStatusCode.OK, listed);
        Assert.Equal([mine], vicList.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(new[] { admins, mine }.Order(), adminList.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Order());
        (HttpStatusCode renamed, JsonElement changed) = await SendAsync(vic, HttpMethod.Patch, $"cases/{mine}", new { title = "Renamed", summary = "Seen at night.", status = "closed" });
        Assert.Equal(HttpStatusCode.OK, renamed);
        Assert.Equal(("Renamed", "Seen at night.", "closed", "vic"), (changed.GetProperty("title").GetString(), changed.GetProperty("summary").GetString(), changed.GetProperty("status").GetString(), changed.GetProperty("ownerName").GetString()));
        Assert.Empty(changed.GetProperty("shares").EnumerateArray());

        // The admin reaches and changes another user's case.
        (HttpStatusCode adminGet, _) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{mine}");
        (HttpStatusCode adminPatch, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{mine}", new { status = "open" });
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (adminGet, adminPatch));
    }

    [Fact]
    public async Task Another_users_case_answers_not_found()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, _) = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);
        string admins = await MakeCaseAsync(host.Client, "Admin's case");
        (_, JsonElement clip) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{admins}/clips", Clip("gate", 0, 5));
        string clipId = clip.GetProperty("id").GetString()!;

        (HttpStatusCode, string?)[] answers =
        [
            await KindAsync(vic, HttpMethod.Get, $"cases/{admins}"),
            await KindAsync(vic, HttpMethod.Patch, $"cases/{admins}", new { title = "x" }),
            await KindAsync(vic, HttpMethod.Delete, $"cases/{admins}"),
            await KindAsync(vic, HttpMethod.Post, $"cases/{admins}/clips", Clip("gate", 0, 5)),
            await KindAsync(vic, HttpMethod.Patch, $"cases/{admins}/clips/{clipId}", new { note = "x" }),
            await KindAsync(vic, HttpMethod.Delete, $"cases/{admins}/clips/{clipId}"),
            await KindAsync(vic, HttpMethod.Get, $"cases/{admins}/download"),
            await KindAsync(vic, HttpMethod.Get, "cases/no-such-case"),
        ];

        Assert.All(answers, answer => Assert.Equal((HttpStatusCode.NotFound, Problems.NotFound), answer));
        Assert.Single(host.Services.GetRequiredService<CaseStore>().Clips(admins));
    }

    [Fact]
    public async Task A_clip_from_a_camera_the_user_may_not_play_back_is_refused()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, _) = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);
        string caseId = await MakeCaseAsync(vic);

        (HttpStatusCode refused, JsonElement problem) = await SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", Clip("yard", 0, 5));
        (HttpStatusCode missing, _) = await SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", Clip("nowhere", 0, 5));
        (HttpStatusCode allowed, JsonElement clip) = await SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5, "A note."));

        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (refused, problem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, missing);
        Assert.Equal(HttpStatusCode.Created, allowed);
        Assert.Equal(("gate", "gate", "main", "A note.", "vic"), (clip.GetProperty("cameraId").GetString(), clip.GetProperty("cameraName").GetString(), clip.GetProperty("stream").GetString(), clip.GetProperty("note").GetString(), clip.GetProperty("addedBy").GetString()));
        Assert.Equal(Noon, clip.GetProperty("start").GetDateTimeOffset());
        Assert.Single(host.Services.GetRequiredService<CaseStore>().Clips(caseId));

        // A user who may only watch live may not manage cases at all.
        (HttpClient ben, _) = await UserAsync(host, ScopedUser.LiveOnly("ben", "gate"), 42);
        (HttpStatusCode live, _) = await SendAsync(ben, HttpMethod.Get, "cases");
        Assert.Equal(HttpStatusCode.Forbidden, live);
    }

    [Fact]
    public async Task A_clip_longer_than_six_hours_is_refused()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);

        (HttpStatusCode tooLong, JsonElement problem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddHours(6).AddSeconds(1) });
        (HttpStatusCode tooShort, JsonElement shortProblem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddMilliseconds(999) });
        (HttpStatusCode exactly, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddHours(6) });
        (HttpStatusCode bad, JsonElement invalid) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "other" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.ClipTooLong), (tooLong, problem.GetProperty("type").GetString()));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.ClipTooLong), (tooShort, shortProblem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.Created, exactly);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.Validation), (bad, invalid.GetProperty("type").GetString()));
        Assert.Equal(["stream", "start", "end"], invalid.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        Assert.Single(host.Services.GetRequiredService<CaseStore>().Clips(caseId));

        // Moving a clip's end past the limit is refused the same way.
        string clipId = host.Services.GetRequiredService<CaseStore>().Clips(caseId)[0].Id;
        (HttpStatusCode moved, JsonElement movedProblem) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}/clips/{clipId}", new { end = Noon.AddHours(7) });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.ClipTooLong), (moved, movedProblem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_case_with_a_hundred_clips_takes_no_more()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        var store = host.Services.GetRequiredService<CaseStore>();
        for (int index = 0; index < CaseRules.MaxClipsPerCase - 1; index++)
        {
            store.AddClip(caseId, "gate", "main", Noon.AddMinutes(index), Noon.AddMinutes(index + 1), string.Empty, "admin");
        }

        (HttpStatusCode last, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 200, 201));
        (HttpStatusCode full, JsonElement problem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 300, 301));

        Assert.Equal(HttpStatusCode.Created, last);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.CaseFull), (full, problem.GetProperty("type").GetString()));
        Assert.Equal(CaseRules.MaxClipsPerCase, store.Clips(caseId).Count);
    }

    [Fact]
    public async Task Adding_a_clip_pushes_its_lock_to_the_media_core()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        long before = host.Media.Applied[^1].Version;
        Assert.Empty(host.Media.Applied[^1].LockedRanges);

        (HttpStatusCode added, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        Assert.Equal(HttpStatusCode.Created, added);
        await host.SyncAsync();

        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.LockedRanges.Count > 0);
        Wire.LockedRange range = Assert.Single(pushed.LockedRanges);
        Assert.Equal(("gate", Noon.ToUnixTimeMilliseconds(), Noon.AddMinutes(5).ToUnixTimeMilliseconds()), (range.CameraId, range.StartUnixMs, range.EndUnixMs));
        Assert.True(pushed.Version > before, "a change of the locks takes a version of its own, which the media core must see grow");

        // A second clip that touches the first is one lock; a clip of another camera is another.
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 5, 8));
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("yard", 5, 8));
        await host.SyncAsync();
        Wire.DesiredConfiguration merged = await host.Media.AppliedAsync(desired => desired.LockedRanges.Count == 2);
        Assert.Equal(
            [("gate", Noon.ToUnixTimeMilliseconds(), Noon.AddMinutes(8).ToUnixTimeMilliseconds()), ("yard", Noon.AddMinutes(5).ToUnixTimeMilliseconds(), Noon.AddMinutes(8).ToUnixTimeMilliseconds())],
            merged.LockedRanges.Select(locked => (locked.CameraId, locked.StartUnixMs, locked.EndUnixMs)));
    }

    [Fact]
    public async Task A_deleted_cameras_clips_stay_locked_while_their_case_is_open_and_closing_it_lifts_them_as_for_any_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("yard", 0, 5));
        await host.SyncAsync();
        Assert.Single(host.Media.Applied[^1].LockedRanges);

        (HttpStatusCode removed, _) = await SendAsync(host.Client, HttpMethod.Delete, "devices/yard");
        Assert.Equal(HttpStatusCode.NoContent, removed);
        await host.SyncAsync();

        Wire.DesiredConfiguration after = host.Media.Applied[^1];
        Assert.DoesNotContain(after.Cameras, camera => camera.Id == "yard");
        Wire.LockedRange range = Assert.Single(after.LockedRanges);
        Assert.Equal(("yard", Noon.ToUnixTimeMilliseconds(), Noon.AddMinutes(5).ToUnixTimeMilliseconds()), (range.CameraId, range.StartUnixMs, range.EndUnixMs));

        // A closed case keeps nothing, whichever camera its clips are of.
        long locked = after.Version;
        await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { status = "closed" });
        Wire.DesiredConfiguration released = await host.Media.AppliedAsync(desired => desired.Version > locked);
        Assert.Empty(released.LockedRanges);
    }

    [Fact]
    public async Task Deleting_a_case_lifts_its_locks()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        await host.SyncAsync();
        Assert.Single(host.Media.Applied[^1].LockedRanges);
        long locked = host.Media.Applied[^1].Version;

        (HttpStatusCode deleted, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}");
        await host.SyncAsync();

        Assert.Equal(HttpStatusCode.NoContent, deleted);
        Assert.Empty(host.Media.Applied[^1].LockedRanges);
        Assert.True(host.Media.Applied[^1].Version > locked);
        Assert.Empty(host.Services.GetRequiredService<CaseStore>().AllClipSpans());
        (HttpStatusCode gone, _) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");
        Assert.Equal(HttpStatusCode.NotFound, gone);
    }

    [Fact]
    public async Task Closing_a_case_lifts_its_locks_and_re_opening_it_sends_them_again()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        await host.SyncAsync();
        Assert.Single(host.Media.Applied[^1].LockedRanges);
        long locked = host.Media.Applied[^1].Version;

        (HttpStatusCode closed, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { status = "closed" });
        Wire.DesiredConfiguration released = await host.Media.AppliedAsync(desired => desired.Version > locked);

        Assert.Equal(HttpStatusCode.OK, closed);
        Assert.Empty(released.LockedRanges);

        (HttpStatusCode reopened, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { status = "open" });
        Wire.DesiredConfiguration relocked = await host.Media.AppliedAsync(desired => desired.Version > released.Version);

        Assert.Equal(HttpStatusCode.OK, reopened);
        Wire.LockedRange range = Assert.Single(relocked.LockedRanges);
        Assert.Equal(("gate", Noon.ToUnixTimeMilliseconds(), Noon.AddMinutes(5).ToUnixTimeMilliseconds()), (range.CameraId, range.StartUnixMs, range.EndUnixMs));
    }

    [Fact]
    public async Task Removing_a_clip_lifts_its_lock_and_the_case_lists_its_clips_oldest_first()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        (_, JsonElement late) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 30, 35));
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("yard", 0, 5));
        string lateId = late.GetProperty("id").GetString()!;
        (HttpStatusCode noted, JsonElement changed) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}/clips/{lateId}", new { note = "Moved here." });

        (_, JsonElement whole) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");
        (_, JsonElement summaries) = await SendAsync(host.Client, HttpMethod.Get, "cases");

        Assert.Equal((HttpStatusCode.OK, "Moved here."), (noted, changed.GetProperty("note").GetString()));
        Assert.Equal(["yard", "gate"], whole.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("cameraId").GetString()));
        Assert.True(whole.GetProperty("canShare").GetBoolean());
        JsonElement summary = summaries.GetProperty("items")[0];
        Assert.Equal(2, summary.GetProperty("clipCount").GetInt32());
        Assert.Equal(["gate", "yard"], summary.GetProperty("cameraIds").EnumerateArray().Select(id => id.GetString()));

        (HttpStatusCode removed, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}/clips/{lateId}");
        (HttpStatusCode again, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}/clips/{lateId}");
        await host.SyncAsync();

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (removed, again));
        Wire.LockedRange remaining = Assert.Single(host.Media.Applied[^1].LockedRanges);
        Assert.Equal("yard", remaining.CameraId);
    }

    [Fact]
    public async Task Download_needs_export_on_every_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        var accounts = host.Services.GetRequiredService<AccountStore>();

        // Playback without the right to download: the case can be kept, not exported, and the page is told.
        (HttpClient carl, _) = await UserAsync(host, ScopedUser.Custom("carl", Permissions.Live | Permissions.Playback, "gate"), 43);
        string carlsCase = await MakeCaseAsync(carl);
        await SendAsync(carl, HttpMethod.Post, $"cases/{carlsCase}/clips", Clip("gate", 0, 5));
        (_, JsonElement carlsView) = await SendAsync(carl, HttpMethod.Get, $"cases/{carlsCase}");
        (HttpStatusCode carlDownload, JsonElement carlProblem) = await SendAsync(carl, HttpMethod.Get, $"cases/{carlsCase}/download");
        Assert.False(carlsView.GetProperty("canShare").GetBoolean());
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (carlDownload, carlProblem.GetProperty("type").GetString()));

        // A user who may export two cameras and loses one: the case holds a clip of each, so the download is refused.
        (HttpClient vic, string vicId) = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 44);
        string vicsCase = await MakeCaseAsync(vic);
        await SendAsync(vic, HttpMethod.Post, $"cases/{vicsCase}/clips", Clip("gate", 0, 5));
        await SendAsync(vic, HttpMethod.Post, $"cases/{vicsCase}/clips", Clip("yard", 0, 5));
        using HttpResponseMessage both = await vic.GetAsync($"api/v1/cases/{vicsCase}/download");
        Assert.Equal(HttpStatusCode.OK, both.StatusCode);

        accounts.UpdateUser(vicId, new UserChange(ViewScope: CameraScope.NoneExcept("gate")));
        // A change to a user ends their sessions: they sign in again, with the password they chose.
        (await vic.PostAsJsonAsync("api/v1/session", new { username = "vic", password = "another-long-enough-password" })).EnsureSuccessStatusCode();
        (_, JsonElement narrowed) = await SendAsync(vic, HttpMethod.Get, $"cases/{vicsCase}");
        Assert.False(narrowed.GetProperty("canShare").GetBoolean());

        // What the user may still export is downloaded; the clip of the camera they lost is left out (see CaseArchiveTests).
        using HttpResponseMessage one = await vic.GetAsync($"api/v1/cases/{vicsCase}/download");
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
    }

    [Fact]
    public async Task A_clip_of_a_camera_the_user_lost_is_not_listed_changed_or_removed_but_an_admin_removes_it()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, string vicId) = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 44);
        string caseId = await MakeCaseAsync(vic);
        (_, JsonElement gate) = await SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        (_, JsonElement yard) = await SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", Clip("yard", 10, 15));
        string gateId = gate.GetProperty("id").GetString()!;
        string yardId = yard.GetProperty("id").GetString()!;

        host.Services.GetRequiredService<AccountStore>().UpdateUser(vicId, new UserChange(ViewScope: CameraScope.NoneExcept("gate")));
        (await vic.PostAsJsonAsync("api/v1/session", new { username = "vic", password = "another-long-enough-password" })).EnsureSuccessStatusCode();

        (_, JsonElement whole) = await SendAsync(vic, HttpMethod.Get, $"cases/{caseId}");
        (_, JsonElement list) = await SendAsync(vic, HttpMethod.Get, "cases");
        (HttpStatusCode changed, _) = await SendAsync(vic, HttpMethod.Patch, $"cases/{caseId}/clips/{yardId}", new { note = "x" });
        (HttpStatusCode own, _) = await SendAsync(vic, HttpMethod.Patch, $"cases/{caseId}/clips/{gateId}", new { note = "x" });
        (_, JsonElement adminView) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");

        Assert.Equal([gateId], whole.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("id").GetString()));
        JsonElement summary = list.GetProperty("items")[0];
        Assert.Equal(1, summary.GetProperty("clipCount").GetInt32());
        Assert.Equal(["gate"], summary.GetProperty("cameraIds").EnumerateArray().Select(id => id.GetString()));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK), (changed, own));
        Assert.Equal(2, adminView.GetProperty("clips").GetArrayLength());

        // Removing it needs the camera too (review, 2026-11-11); an admin removes it, which lifts its lock.
        (HttpStatusCode refused, _) = await SendAsync(vic, HttpMethod.Delete, $"cases/{caseId}/clips/{yardId}");
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Equal(2, host.Services.GetRequiredService<CaseStore>().Clips(caseId).Count);
        (HttpStatusCode removed, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}/clips/{yardId}");
        Assert.Equal(HttpStatusCode.NoContent, removed);
        Assert.Equal(["gate"], host.Services.GetRequiredService<CaseStore>().Clips(caseId).Select(clip => clip.CameraId));
    }

    [Fact]
    public async Task A_clip_starts_after_the_year_2000_and_not_more_than_a_day_ahead_and_a_note_has_its_limit()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        DateTimeOffset now = host.Time.GetUtcNow();

        (HttpStatusCode old, JsonElement oldProblem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "main", start = new DateTimeOffset(1999, 12, 31, 0, 0, 0, TimeSpan.Zero), end = new DateTimeOffset(1999, 12, 31, 0, 1, 0, TimeSpan.Zero) });
        (HttpStatusCode future, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "main", start = now.AddDays(2), end = now.AddDays(2).AddMinutes(1) });
        (HttpStatusCode longNote, JsonElement noteProblem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddMinutes(1), note = new string('x', CaseRules.MaxNote + 1) });
        (_, JsonElement ok) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        string clipId = ok.GetProperty("id").GetString()!;
        (HttpStatusCode patchNote, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}/clips/{clipId}", new { note = new string('x', CaseRules.MaxNote + 1) });
        (HttpStatusCode patchOld, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}/clips/{clipId}", new { start = new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.Zero) });
        (HttpStatusCode exact, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 20, 21, new string('x', CaseRules.MaxNote)));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.Validation, "start"), (old, oldProblem.GetProperty("type").GetString(), oldProblem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, future);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "note"), (longNote, noteProblem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal([HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.Created], [patchNote, patchOld, exact]);
    }

    [Fact]
    public async Task A_media_core_that_restarted_and_lost_its_configuration_receives_the_locks_again()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        await host.SyncAsync();
        Assert.Single(host.Media.Applied[^1].LockedRanges);
        int applies = host.Media.ApplyCalls;

        host.Media.Status.AppliedVersion = 0;
        await host.SyncAsync();

        Assert.True(host.Media.ApplyCalls > applies, "the configuration was pushed again");
        Wire.LockedRange range = Assert.Single(host.Media.Applied[^1].LockedRanges);
        Assert.Equal("gate", range.CameraId);
    }

    [Fact]
    public async Task A_recorder_that_cannot_keep_locked_footage_takes_no_clip_and_the_health_report_says_so()
    {
        await using ControlHostFixture host = await HostAsync(revision: 1);
        string caseId = await MakeCaseAsync(host.Client);

        (HttpStatusCode refused, JsonElement problem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable), (refused, problem.GetProperty("type").GetString()));
        Assert.Contains("too old", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Empty(host.Services.GetRequiredService<CaseStore>().Clips(caseId));

        // A clip that exists already (kept before the recorder was swapped for an old one) is sent no lock and is called out.
        host.Services.GetRequiredService<CaseStore>().AddClip(caseId, "gate", "main", Noon, Noon.AddMinutes(5), string.Empty, "admin");
        await host.SyncAsync();
        Assert.Empty(host.Media.Applied[^1].LockedRanges);
        (_, JsonElement health) = await SendAsync(host.Client, HttpMethod.Get, "health");
        JsonElement alert = health.GetProperty("alerts").EnumerateArray().Single(found => found.GetProperty("kind").GetString() == AlertKinds.CaseLocksUnsupported);
        Assert.Equal("warning", alert.GetProperty("severity").GetString());
        Assert.Equal("warning", health.GetProperty("status").GetString());

        // Once the recorder is current again the alert ends and the lock is sent.
        host.Media.Status.ContractRevision = Wire.ContractRevision.LockedRanges;
        await host.SyncAsync();
        host.Services.GetRequiredService<CaseStore>().AddClip(caseId, "yard", "main", Noon, Noon.AddMinutes(5), string.Empty, "admin");
        await host.SyncAsync();
        Assert.Equal(2, host.Media.Applied[^1].LockedRanges.Count);
        (_, JsonElement healed) = await SendAsync(host.Client, HttpMethod.Get, "health");
        Assert.DoesNotContain(healed.GetProperty("alerts").EnumerateArray(), found => found.GetProperty("kind").GetString() == AlertKinds.CaseLocksUnsupported);
    }

    [Fact]
    public async Task A_closed_case_takes_a_clip_on_any_recorder_and_the_health_report_counts_open_cases_only()
    {
        await using ControlHostFixture host = await HostAsync(revision: 1);
        string caseId = await MakeCaseAsync(host.Client);
        await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { status = "closed" });

        // A closed case locks nothing, so a recorder that would ignore a lock is no reason to refuse the clip.
        (HttpStatusCode added, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));
        await host.SyncAsync();

        Assert.Equal(HttpStatusCode.Created, added);
        (_, JsonElement health) = await SendAsync(host.Client, HttpMethod.Get, "health");
        Assert.DoesNotContain(health.GetProperty("alerts").EnumerateArray(), found => found.GetProperty("kind").GetString() == AlertKinds.CaseLocksUnsupported);

        // Re-opened, its clip asks for a lock the recorder would ignore: that is called out.
        await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { status = "open" });
        await host.SyncAsync();
        (_, JsonElement reopened) = await SendAsync(host.Client, HttpMethod.Get, "health");
        Assert.Contains(reopened.GetProperty("alerts").EnumerateArray(), found => found.GetProperty("kind").GetString() == AlertKinds.CaseLocksUnsupported);
    }

    [Fact]
    public async Task A_recorder_that_does_not_answer_takes_no_clip_either()
    {
        await using ControlHostFixture host = await HostAsync();
        string caseId = await MakeCaseAsync(host.Client);
        host.Media.Down = true;
        await host.SyncAsync();

        (HttpStatusCode refused, JsonElement problem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 0, 5));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable), (refused, problem.GetProperty("type").GetString()));
        Assert.DoesNotContain("too old", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_title_is_one_to_two_hundred_characters_and_a_status_is_open_or_closed()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode empty, _) = await SendAsync(host.Client, HttpMethod.Post, "cases", new { title = "   " });
        (HttpStatusCode tooLong, _) = await SendAsync(host.Client, HttpMethod.Post, "cases", new { title = new string('x', 201) });
        string caseId = await MakeCaseAsync(host.Client, "  Padded  ");
        (HttpStatusCode badStatus, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { status = "archived" });
        (HttpStatusCode bigSummary, _) = await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { summary = new string('x', CaseRules.MaxSummary + 1) });
        (_, JsonElement whole) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");

        Assert.Equal([HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity], [empty, tooLong, badStatus, bigSummary]);
        Assert.Equal("Padded", whole.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_clip_keeps_the_event_it_was_added_from_and_a_time_range_has_none()
    {
        await using ControlHostFixture host = await HostAsync();
        string eventId = EventIds.New(Noon, System.Security.Cryptography.RandomNumberGenerator.Create());
        host.Events.Insert(new BoxEvent(eventId, "camera", "motion", "gate", EventSeverity.Info, Noon, Noon.AddMinutes(1), "Motion", new Dictionary<string, string>()));
        string caseId = await MakeCaseAsync(host.Client);

        (HttpStatusCode fromEvent, JsonElement added) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips",
            new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddMinutes(2), eventId });
        (HttpStatusCode fromRange, JsonElement plain) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", Clip("gate", 10, 12));
        // An event not (yet) stored is kept as given: one still going on may not be written yet.
        (HttpStatusCode unknown, JsonElement ongoing) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips",
            new { cameraId = "gate", stream = "main", start = Noon.AddMinutes(20), end = Noon.AddMinutes(21), eventId = "not-stored-yet" });
        // A note changed keeps the event.
        await SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}/clips/{added.GetProperty("id").GetString()}", new { note = "Seen." });
        (_, JsonElement whole) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created), (fromEvent, fromRange, unknown));
        Assert.Equal(eventId, added.GetProperty("eventId").GetString());
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("eventId").ValueKind);
        Assert.Equal("not-stored-yet", ongoing.GetProperty("eventId").GetString());
        Assert.Equal(
            [eventId, null, "not-stored-yet"],
            whole.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("eventId").ValueKind == JsonValueKind.Null ? null : clip.GetProperty("eventId").GetString()));
    }

    [Fact]
    public async Task A_clip_refuses_an_event_of_another_camera_and_an_empty_or_overlong_id()
    {
        await using ControlHostFixture host = await HostAsync();
        string eventId = EventIds.New(Noon, System.Security.Cryptography.RandomNumberGenerator.Create());
        host.Events.Insert(new BoxEvent(eventId, "camera", "motion", "yard", EventSeverity.Info, Noon, Noon.AddMinutes(1), "Motion", new Dictionary<string, string>()));
        string caseId = await MakeCaseAsync(host.Client);

        (HttpStatusCode other, JsonElement problem) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips",
            new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddMinutes(2), eventId });
        (HttpStatusCode empty, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips",
            new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddMinutes(2), eventId = "" });
        (HttpStatusCode overlong, _) = await SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips",
            new { cameraId = "gate", stream = "main", start = Noon, end = Noon.AddMinutes(2), eventId = new string('e', 65) });
        (_, JsonElement whole) = await SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");

        Assert.Equal([HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity], [other, empty, overlong]);
        Assert.Contains("eventId", problem.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(whole.GetProperty("clips").EnumerateArray());
    }
}
