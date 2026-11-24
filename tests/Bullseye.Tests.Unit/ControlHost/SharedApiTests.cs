using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Sharing;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The shared case (Task 19): what a share link's devices reach, and nothing more.</summary>
public sealed class SharedApiTests
{
    private const string Gate = "frontgate1";
    private const string Yard = "bakery2";

    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A store that counts its reads of a link, for the test that a token with a wrong MAC reads none.</summary>
    private sealed class CountingLinks(ControlDatabase database) : ShareLinkStore(database)
    {
        private int _finds;

        public int Finds => _finds;

        public override ShareLinkRecord? Find(byte[] id)
        {
            Interlocked.Increment(ref _finds);
            return base.Find(id);
        }
    }

    /// <summary>The box with two cameras whose names are not their ids, a media core with a one-minute segment at every minute from noon, and the admin signed in.</summary>
    private static async Task<ControlHostFixture> HostAsync(Action<IServiceCollection>? services = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services);
        AddCamera(host, Gate, "Front gate", "192.0.2.51");
        AddCamera(host, Yard, "Back yard", "192.0.2.52");
        host.Media.Status.ContractRevision = Wire.ContractRevision.LockedRanges;
        host.Media.Segments = request =>
        {
            var reply = new Wire.SegmentsReply();
            for (int minute = 0; minute < 60; minute++)
            {
                long start = Ms(minute);
                if (start < request.ToUnixMs && start + 60_000 > request.FromUnixMs)
                {
                    reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = 60_000, SizeBytes = 1 });
                }
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ClipApiTests.Segment(start, seconds: 60)) };
        await UsersApiTests.SignInAdminAsync(host);
        await host.SyncAsync();
        return host;
    }

    private static void AddCamera(ControlHostFixture host, string id, string name, string address) =>
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord(id, name, "CameraSim", "H264 Dual", address, null, null, null, host.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://{address}/main"), new Uri($"rtsp://{address}/sub")));

    private static long Ms(int minute) => Noon.AddMinutes(minute).ToUnixTimeMilliseconds();

    private static object Clip(string camera, int startMinute, int endMinute, string? note = null) =>
        new { cameraId = camera, stream = "main", start = Noon.AddMinutes(startMinute), end = Noon.AddMinutes(endMinute), note };

    /// <summary>A case of <paramref name="client"/>'s user with clips; their ids, in the order given.</summary>
    private static async Task<(string CaseId, string[] Clips)> CaseAsync(HttpClient client, params object[] clips)
    {
        string caseId = await CasesApiTests.MakeCaseAsync(client, "Broken gate");
        var ids = new List<string>();
        foreach (object clip in clips)
        {
            (HttpStatusCode added, JsonElement made) = await CasesApiTests.SendAsync(client, HttpMethod.Post, $"cases/{caseId}/clips", clip);
            Assert.Equal(HttpStatusCode.Created, added);
            ids.Add(made.GetProperty("id").GetString()!);
        }

        return (caseId, [.. ids]);
    }

    /// <summary>Shares the case; the link's id and its token, read from the link as the page would.</summary>
    private static async Task<(string Id, string Token, string Link)> ShareAsync(HttpClient client, string caseId, string expiresIn = "1d", int maxViewers = 2)
    {
        (HttpStatusCode status, JsonElement made) = await CasesApiTests.SendAsync(client, HttpMethod.Post, $"cases/{caseId}/shares", new { expiresIn, maxViewers });
        Assert.Equal(HttpStatusCode.Created, status);
        string link = made.GetProperty("link").GetString()!;
        string token = link[(link.IndexOf("#/share/", StringComparison.Ordinal) + "#/share/".Length)..];
        return (made.GetProperty("share").GetProperty("id").GetString()!, token, link);
    }

    private static HttpRequestMessage Shared(HttpMethod method, string path, string? token)
    {
        var request = new HttpRequestMessage(method, "api/v1/" + path);
        if (token is not null)
        {
            request.Headers.Add(SharedApi.Header, token);
        }

        return request;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> SendAsync(HttpClient client, HttpMethod method, string path, string? token)
    {
        using HttpRequestMessage request = Shared(method, path, token);
        using HttpResponseMessage response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 || response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.Ordinal) != true ? default : JsonDocument.Parse(text).RootElement, text);
    }

    /// <summary>A problem's text without its trace id, which is every request's own.</summary>
    private static string WithoutTrace(string problem)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(problem)!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private static string? Type(JsonElement problem) => problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;

    [Fact]
    public async Task A_token_with_a_wrong_mac_is_refused_without_a_database_read()
    {
        await using ControlHostFixture host = await HostAsync(services =>
        {
            services.RemoveAll<ShareLinkStore>();
            services.AddSingleton<ShareLinkStore>(provider => new CountingLinks(provider.GetRequiredService<ControlDatabase>()));
        });
        var counted = (CountingLinks)host.Services.GetRequiredService<ShareLinkStore>();
        (string caseId, _) = await CaseAsync(host.Client, Clip(Gate, 0, 5));
        (_, string token, _) = await ShareAsync(host.Client, caseId);
        HttpClient stranger = host.NewBrowser(IPAddress.Parse("192.0.2.60"));

        // The id is right, the MAC is another's: the last MAC byte flipped.
        byte[] bytes = System.Buffers.Text.Base64Url.DecodeFromChars(token);
        bytes[^1] ^= 0x01;
        string forged = System.Buffers.Text.Base64Url.EncodeToString(bytes);
        int before = counted.Finds;
        (HttpStatusCode refused, JsonElement problem, _) = await SendAsync(stranger, HttpMethod.Get, "shared", forged);
        (HttpStatusCode none, _, _) = await SendAsync(stranger, HttpMethod.Get, "shared", null);

        Assert.Equal((HttpStatusCode.Forbidden, Problems.ShareNotValid), (refused, Type(problem)));
        Assert.Equal(HttpStatusCode.Forbidden, none);
        Assert.Equal(before, counted.Finds);

        (HttpStatusCode opened, _, _) = await SendAsync(stranger, HttpMethod.Get, "shared", token);
        Assert.Equal(HttpStatusCode.OK, opened);
        Assert.Equal(before + 1, counted.Finds);
    }

    [Fact]
    public async Task A_clip_of_a_camera_with_a_privacy_mask_is_not_played_to_a_share_only_listed_with_its_masks()
    {
        await using ControlHostFixture host = await HostAsync();
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace(Gate,
            [new Bullseye.Control.Domain.Analysis.Zone("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask,
                [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2")]));
        (string caseId, string[] clips) = await CaseAsync(host.Client, Clip(Gate, 0, 5), Clip(Yard, 0, 5));
        (_, string token, _) = await ShareAsync(host.Client, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.64"));

        (HttpStatusCode opened, JsonElement shared, _) = await SendAsync(viewer, HttpMethod.Get, "shared", token);
        (HttpStatusCode gateSegments, JsonElement refused, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/segments", token);
        (HttpStatusCode gateRecording, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/recordings/{Ms(0)}.mp4", token);
        (HttpStatusCode yardSegments, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[1]}/segments", token);

        Assert.Equal(HttpStatusCode.OK, opened);
        JsonElement[] listed = [.. shared.GetProperty("clips").EnumerateArray()];
        JsonElement gate = listed.Single(clip => clip.GetProperty("cameraName").GetString() == "Front gate");
        JsonElement yard = listed.Single(clip => clip.GetProperty("cameraName").GetString() == "Back yard");
        Assert.Single(gate.GetProperty("privacyMasks").EnumerateArray());
        Assert.True(!yard.TryGetProperty("privacyMasks", out JsonElement none) || none.ValueKind == JsonValueKind.Null);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (gateSegments, Type(refused)));
        Assert.Equal(HttpStatusCode.Forbidden, gateRecording);
        Assert.Equal(HttpStatusCode.OK, yardSegments);
    }

    [Fact]
    public async Task A_link_opens_on_at_most_its_number_of_devices()
    {
        await using ControlHostFixture host = await HostAsync();
        (string caseId, _) = await CaseAsync(host.Client, Clip(Gate, 0, 5));
        (string shareId, string token, _) = await ShareAsync(host.Client, caseId, "7d", maxViewers: 2);
        HttpClient first = host.NewBrowser(IPAddress.Parse("192.0.2.61"), out System.Net.CookieContainer firstJar);
        HttpClient second = host.NewBrowser(IPAddress.Parse("192.0.2.62"));
        HttpClient third = host.NewBrowser(IPAddress.Parse("192.0.2.63"));

        using HttpRequestMessage request = Shared(HttpMethod.Get, "shared", token);
        using HttpResponseMessage opened = await first.SendAsync(request);
        (HttpStatusCode secondOpened, _, _) = await SendAsync(second, HttpMethod.Get, "shared", token);
        (HttpStatusCode thirdRefused, JsonElement full, _) = await SendAsync(third, HttpMethod.Get, "shared", token);
        // Wall clock only: Advance would fire every timer of the running host (200 ms autotrack ticks) over the span and take minutes.
        host.Time.StepWallClock(TimeSpan.FromDays(1));
        (HttpStatusCode firstAgain, _, _) = await SendAsync(first, HttpMethod.Get, "shared", token);
        (HttpStatusCode thirdOnSegments, JsonElement fullAgain, _) = await SendAsync(third, HttpMethod.Get, "shared/clips/x/segments", token);

        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondOpened);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ShareViewersFull), (thirdRefused, Type(full)));
        Assert.Equal(HttpStatusCode.OK, firstAgain);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ShareViewersFull), (thirdOnSegments, Type(fullAgain)));

        // The viewer cookie: random, for the shared routes only, out of the page's reach, and gone when the link is.
        string cookie = Assert.Single(opened.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith(ShareViewers.CookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("path=/api/v1/shared", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"max-age={(int)TimeSpan.FromDays(7).TotalSeconds}", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(22, host.CookieValue(firstJar, ShareViewers.CookieName, "api/v1/shared")!.Length);
        Assert.Null(host.CookieValue(firstJar, ShareViewers.CookieName, "api/v1/cases"));

        // The owner sees how many devices the link has let in.
        (_, JsonElement whole) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");
        JsonElement share = Assert.Single(whole.GetProperty("shares").EnumerateArray());
        Assert.Equal((shareId, 2, 2, "active"), (share.GetProperty("id").GetString(), share.GetProperty("viewers").GetInt32(), share.GetProperty("maxViewers").GetInt32(), share.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task An_expired_or_revoked_link_is_refused_at_once()
    {
        await using ControlHostFixture host = await HostAsync();
        (string caseId, _) = await CaseAsync(host.Client, Clip(Gate, 0, 5));
        (string revokedId, string revoked, _) = await ShareAsync(host.Client, caseId, "30d");
        (_, string expiring, _) = await ShareAsync(host.Client, caseId, "1h");
        string unknown = host.Services.GetRequiredService<ShareTokens>().Issue(RandomNumberGenerator.GetBytes(16));
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.64"));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(viewer, HttpMethod.Get, "shared", revoked)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(viewer, HttpMethod.Get, "shared", expiring)).Status);

        (HttpStatusCode revokedStatus, _) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}/shares/{revokedId.ToUpperInvariant()}");
        (HttpStatusCode otherCase, _) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Delete, $"cases/no-such-case/shares/{revokedId}");
        (HttpStatusCode badId, _) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}/shares/not-an-id");
        (_, _, string afterRevoke) = await SendAsync(viewer, HttpMethod.Get, "shared", revoked);
        (_, _, string afterRevokeSegments) = await SendAsync(viewer, HttpMethod.Get, "shared/clips/x/segments", revoked);
        host.Time.Advance(TimeSpan.FromHours(1));
        (HttpStatusCode expiredStatus, JsonElement expiredProblem, string afterExpiry) = await SendAsync(viewer, HttpMethod.Get, "shared", expiring);
        (_, _, string unknownAnswer) = await SendAsync(viewer, HttpMethod.Get, "shared", unknown);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (revokedStatus, otherCase, badId));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ShareNotValid), (expiredStatus, Type(expiredProblem)));

        // One answer for unknown, expired and revoked.
        Assert.Equal(WithoutTrace(afterExpiry), WithoutTrace(afterRevoke));
        Assert.Equal(WithoutTrace(afterExpiry), WithoutTrace(unknownAnswer));
        Assert.Equal(WithoutTrace(afterExpiry), WithoutTrace(afterRevokeSegments));
        (_, JsonElement whole) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");
        Assert.Equal(["expired", "revoked"], whole.GetProperty("shares").EnumerateArray().Select(share => share.GetProperty("state").GetString()).Order());
    }

    [Fact]
    public async Task A_shared_clip_reaches_only_segments_that_overlap_its_window()
    {
        await using ControlHostFixture host = await HostAsync();
        (string caseId, string[] clips) = await CaseAsync(host.Client, Clip(Gate, 0, 5), new { cameraId = Gate, stream = "main", start = Noon.AddMinutes(10).AddSeconds(30), end = Noon.AddMinutes(13) });
        (_, string[] otherClips) = await CaseAsync(host.Client, Clip(Gate, 20, 30));
        (_, string token, _) = await ShareAsync(host.Client, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.65"));

        (HttpStatusCode listed, JsonElement segments, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/segments", token);
        using HttpRequestMessage inside = Shared(HttpMethod.Get, $"shared/clips/{clips[0]}/recordings/{Ms(2)}.mp4", token);
        using HttpResponseMessage served = await viewer.SendAsync(inside);
        (HttpStatusCode after, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/recordings/{Ms(6)}.mp4", token);
        (HttpStatusCode between, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/recordings/{Ms(2) + 1}.mp4", token);
        (HttpStatusCode otherCase, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{otherClips[0]}/recordings/{Ms(22)}.mp4", token);
        (HttpStatusCode otherSegments, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{otherClips[0]}/segments", token);

        // The edges: a segment that starts at the clip's end is outside it; one that starts before the clip and runs into it is inside.
        (HttpStatusCode atEnd, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/recordings/{Ms(5)}.mp4", token);
        (HttpStatusCode atLaterEnd, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[1]}/recordings/{Ms(13)}.mp4", token);
        (HttpStatusCode overlapping, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[1]}/recordings/{Ms(10)}.mp4", token);
        (_, JsonElement edgeSegments, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[1]}/segments", token);
        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.OK], [atEnd, atLaterEnd, overlapping]);
        Assert.Equal([Noon.AddMinutes(10), Noon.AddMinutes(11), Noon.AddMinutes(12)], edgeSegments.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("start").GetDateTimeOffset()));

        Assert.Equal(HttpStatusCode.OK, listed);
        Assert.Equal(Enumerable.Range(0, 5).Select(minute => Noon.AddMinutes(minute)), segments.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("start").GetDateTimeOffset()));
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.NotEmpty(await served.Content.ReadAsByteArrayAsync());
        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound], [after, between, otherCase, otherSegments]);
    }

    [Fact]
    public async Task A_shared_case_answers_no_camera_id_user_name_or_address()
    {
        await using ControlHostFixture host = await HostAsync();
        (string caseId, string[] clips) = await CaseAsync(host.Client, Clip(Gate, 0, 5, "The van."), Clip(Yard, 10, 12));
        await CasesApiTests.SendAsync(host.Client, HttpMethod.Patch, $"cases/{caseId}", new { summary = "Seen at night." });
        (_, string token, _) = await ShareAsync(host.Client, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.66"));

        (HttpStatusCode opened, JsonElement shared, string text) = await SendAsync(viewer, HttpMethod.Get, "shared", token);
        (_, _, string segments) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/segments", token);
        (_, _, string ticket) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);

        Assert.Equal(HttpStatusCode.OK, opened);
        Assert.Equal(("Broken gate", "Seen at night."), (shared.GetProperty("title").GetString(), shared.GetProperty("summary").GetString()));
        Assert.Equal(["Front gate", "Back yard"], shared.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("cameraName").GetString()));
        Assert.Equal(clips, shared.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("id").GetString()));
        Assert.Equal("The van.", shared.GetProperty("clips")[0].GetProperty("note").GetString());
        foreach (string answer in new[] { text, segments, ticket })
        {
            foreach (string secret in new[] { Gate, Yard, ControlHostFixture.AdminUser, "192.0.2.", "ownerName", "cameraId", "addedBy" })
            {
                Assert.DoesNotContain(secret, answer, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task A_download_ticket_works_once_and_for_sixty_seconds()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        (string caseId, _) = await CaseAsync(host.Client, Clip(Gate, 0, 2));
        (string shareId, string token, _) = await ShareAsync(host.Client, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.67"));

        (HttpStatusCode issued, JsonElement first, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);
        string url = first.GetProperty("url").GetString()!;

        // The download is a plain link: no header, and here no cookie either.
        HttpClient plain = host.NewBrowser(IPAddress.Parse("192.0.2.68"));
        using HttpResponseMessage archive = await plain.GetAsync(url);
        using HttpResponseMessage again = await plain.GetAsync(url);
        (_, JsonElement second, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);
        host.Time.Advance(DownloadTickets.Lifetime);
        using HttpResponseMessage late = await plain.GetAsync(second.GetProperty("url").GetString()!);

        Assert.Equal(HttpStatusCode.OK, issued);
        Assert.StartsWith("api/v1/shared/download?ticket=", url, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.Equal("application/zip", archive.Content.Headers.ContentType?.MediaType);
        Assert.Equal("case-broken-gate.zip", archive.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        using (var zip = new ZipArchive(new MemoryStream(await archive.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read))
        {
            Assert.Equal(["README.txt", "case.json", "clips/01-Front gate/20261013-120000Z-main.mp4"], zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        }

        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, late.StatusCode);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, found => found.Action == AuditActions.CaseDownloaded);
        Assert.Equal(("share", shareId, null), (row.ActorKind, row.ActorId, row.ActorName));
        Assert.Contains("Broken gate", row.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_archive_holds_no_camera_id_user_name_or_address()
    {
        await using ControlHostFixture host = await HostAsync();
        const string Side = "sidedoor3";
        AddCamera(host, Side, "Front gate", "192.0.2.53");
        (HttpClient owner, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("ownerzed", Gate, Yard, Side), 44);
        (string caseId, _) = await CaseAsync(owner, Clip(Gate, 0, 1, "The van."), Clip(Yard, 10, 11), Clip(Side, 20, 21));
        (_, string token, _) = await ShareAsync(owner, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.73"));
        (_, JsonElement ticket, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);

        using HttpResponseMessage response = await viewer.GetAsync(ticket.GetProperty("url").GetString()!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var zip = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        string[] names = [.. zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal)];

        // Folders by camera label and clip number: two cameras of one label stay apart.
        Assert.Equal(["README.txt", "case.json", "clips/01-Front gate/20261013-120000Z-main.mp4", "clips/02-Back yard/20261013-121000Z-main.mp4", "clips/03-Front gate/20261013-122000Z-main.mp4"], names);
        var texts = new List<string>(names);
        foreach (string name in new[] { "README.txt", "case.json" })
        {
            using var reader = new StreamReader(zip.GetEntry(name)!.Open());
            texts.Add(await reader.ReadToEndAsync());
        }

        foreach (string text in texts)
        {
            foreach (string secret in new[] { Gate, Yard, Side, "ownerzed", "192.0.2.", "cameraId", "ownerName", "addedBy" })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        using JsonDocument manifest = JsonDocument.Parse(texts[^1]);
        Assert.Equal(["Front gate", "Back yard", "Front gate"], manifest.RootElement.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("cameraName").GetString()));
        Assert.Equal("The van.", manifest.RootElement.GetProperty("clips")[0].GetProperty("note").GetString());

        // The owner's own download is the archive it always was: camera ids in its folders and manifest.
        using HttpResponseMessage own = await owner.GetAsync($"api/v1/cases/{caseId}/download");
        using var ownZip = new ZipArchive(new MemoryStream(await own.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        Assert.Contains(ownZip.Entries, entry => entry.FullName == $"clips/01-{Gate}/20261013-120000Z-main.mp4");
        using var ownManifest = new StreamReader(ownZip.GetEntry("case.json")!.Open());
        Assert.Contains($"\"cameraId\": \"{Side}\"", await ownManifest.ReadToEndAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_download_says_plainly_what_is_left_out_and_is_refused_when_nothing_is_left()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient owner, string ownerId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("ownerzed", Gate, Yard), 45);
        (string mixedCase, _) = await CaseAsync(owner, Clip(Gate, 0, 1), Clip(Yard, 10, 11));
        (string yardCase, _) = await CaseAsync(owner, Clip(Yard, 20, 21));
        (_, string mixed, _) = await ShareAsync(owner, mixedCase);
        (_, string yardOnly, _) = await ShareAsync(owner, yardCase);
        host.Services.GetRequiredService<AccountStore>().UpdateUser(ownerId, new UserChange(ViewScope: CameraScope.NoneExcept(Gate)));
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.74"));

        (_, JsonElement mixedTicket, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", mixed);
        using HttpResponseMessage partial = await viewer.GetAsync(mixedTicket.GetProperty("url").GetString()!);
        (_, JsonElement yardTicket, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", yardOnly);
        using HttpResponseMessage empty = await viewer.GetAsync(yardTicket.GetProperty("url").GetString()!);

        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
        using (var zip = new ZipArchive(new MemoryStream(await partial.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read))
        using (var reader = new StreamReader(zip.GetEntry("README.txt")!.Open()))
        {
            string readme = await reader.ReadToEndAsync();
            Assert.Contains("1 clips of this case are left out of this share.", readme, StringComparison.Ordinal);
            Assert.DoesNotContain("you may not", readme, StringComparison.OrdinalIgnoreCase);
        }

        // Nothing the maker may still export: refused as the owner's own download is, with no empty archive.
        (HttpStatusCode refused, JsonElement problem) = await UsersApiTests.ReadAsync(empty);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (refused, Type(problem)));
        (await owner.PostAsJsonAsync("api/v1/session", new { username = "ownerzed", password = "another-long-enough-password" })).EnsureSuccessStatusCode();
        (HttpStatusCode ownRefused, JsonElement ownProblem) = await CasesApiTests.SendAsync(owner, HttpMethod.Get, $"cases/{yardCase}/download");
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (ownRefused, Type(ownProblem)));
    }

    [Fact]
    public async Task A_share_stops_opening_when_its_maker_no_longer_has_the_cases_feature()
    {
        // Permissions layer 1: a share never reaches further than its maker can, and a maker without cases reaches none.
        await using ControlHostFixture host = await HostAsync();
        (HttpClient owner, string ownerId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("ownerzed", Gate), 46);
        (string caseId, _) = await CaseAsync(owner, Clip(Gate, 0, 1));
        (_, string token, _) = await ShareAsync(owner, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.75"));
        (HttpStatusCode before, _, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);

        host.Services.GetRequiredService<AccountStore>().UpdateUser(ownerId, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["cases"] = FeatureLevel.None }));
        (HttpStatusCode after, _, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);

        Assert.Equal(HttpStatusCode.OK, before);
        Assert.NotEqual(HttpStatusCode.OK, after);
    }

    [Fact]
    public async Task A_share_stops_opening_when_its_maker_no_longer_reaches_the_case()
    {
        // Re-review, 2026-11-11: a cases manager shares Vic's case and is demoted to view; the case is Vic's, so the link stops.
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", Gate), 47);
        (HttpClient max, string maxId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("max", Gate).ManagingCases(), 48);
        (string caseId, _) = await CaseAsync(vic, Clip(Gate, 0, 1));
        (_, string token, _) = await ShareAsync(max, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.76"));
        (HttpStatusCode before, _, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);

        host.Services.GetRequiredService<AccountStore>().UpdateUser(maxId, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["cases"] = FeatureLevel.View }));
        (HttpStatusCode after, _, _) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);

        Assert.Equal(HttpStatusCode.OK, before);
        Assert.NotEqual(HttpStatusCode.OK, after);
    }

    [Fact]
    public async Task A_share_token_never_appears_in_a_log_line_or_an_answer_after_creation()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        (string caseId, string[] clips) = await CaseAsync(host.Client, Clip(Gate, 0, 2));
        (string shareId, string token, string link) = await ShareAsync(host.Client, caseId);
        Assert.StartsWith("http://bullseye.test/#/share/", link, StringComparison.Ordinal);
        Assert.Equal(ShareTokens.Length, token.Length);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.69"));

        var answers = new List<string>
        {
            (await SendAsync(viewer, HttpMethod.Get, "shared", token)).Text,
            (await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/segments", token)).Text,
            (await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[0]}/recordings/{Ms(0)}.mp4", token)).Text,
        };
        (_, JsonElement ticket, string ticketText) = await SendAsync(viewer, HttpMethod.Post, "shared/download", token);
        answers.Add(ticketText);
        using (HttpResponseMessage archive = await viewer.GetAsync(ticket.GetProperty("url").GetString()!))
        {
            answers.Add(System.Text.Encoding.Latin1.GetString(await archive.Content.ReadAsByteArrayAsync()));
        }

        (_, JsonElement whole) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Get, $"cases/{caseId}");
        answers.Add(whole.GetRawText());
        answers.Add((await CasesApiTests.SendAsync(host.Client, HttpMethod.Get, "cases")).Body.GetRawText());
        Assert.Equal(HttpStatusCode.NoContent, (await CasesApiTests.SendAsync(host.Client, HttpMethod.Delete, $"cases/{caseId}/shares/{shareId}")).Status);
        answers.Add((await SendAsync(viewer, HttpMethod.Get, "shared", token)).Text);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.All(answers, answer => Assert.DoesNotContain(token, answer, StringComparison.Ordinal));
        Assert.NotEmpty(host.Logs.Lines);
        Assert.Contains(host.Logs.Lines, line => line.ToString().Contains("api/v1/shared", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, line => line.ToString().Contains(token, StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, line => line.ToString().Contains(token[..20], StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => string.Join('|', row.Description, row.Target, row.ActorId, row.ActorName).Contains(token[..20], StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Action == AuditActions.ShareCreated);
        Assert.Contains(rows, row => row.Action == AuditActions.ShareOpened && row.ActorKind == "share");
        Assert.Contains(rows, row => row.Action == AuditActions.PlaybackViewed && row.ActorKind == "share");
        Assert.Contains(rows, row => row.Action == AuditActions.ShareRevoked);
        Assert.Contains(rows, row => row.Action == AuditActions.ShareRefused);
    }

    [Fact]
    public async Task Only_a_user_who_may_export_every_camera_of_the_case_may_share_it()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", Gate), 41);
        (HttpClient cora, _) = await CasesApiTests.UserAsync(host, ScopedUser.Custom("cora", Permissions.Live | Permissions.Playback, Gate), 42);
        (string vicCase, _) = await CaseAsync(vic, Clip(Gate, 0, 5));
        (string coraCase, _) = await CaseAsync(cora, Clip(Gate, 0, 5));
        (string adminCase, _) = await CaseAsync(host.Client, Clip(Gate, 0, 5));

        (HttpStatusCode vicShares, _) = await CasesApiTests.SendAsync(vic, HttpMethod.Post, $"cases/{vicCase}/shares", new { expiresIn = "1h", maxViewers = 1 });
        (HttpStatusCode coraShares, JsonElement coraProblem) = await CasesApiTests.SendAsync(cora, HttpMethod.Post, $"cases/{coraCase}/shares", new { expiresIn = "1h", maxViewers = 1 });
        (HttpStatusCode others, _) = await CasesApiTests.SendAsync(vic, HttpMethod.Post, $"cases/{adminCase}/shares", new { expiresIn = "1h", maxViewers = 1 });
        (_, JsonElement coraView) = await CasesApiTests.SendAsync(cora, HttpMethod.Get, $"cases/{coraCase}");

        Assert.Equal(HttpStatusCode.Created, vicShares);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (coraShares, Type(coraProblem)));
        Assert.False(coraView.GetProperty("canShare").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, others);

        // A clip of a camera vic may not export (put there by other means) stops him sharing the case.
        host.Services.GetRequiredService<CaseStore>().AddClip(vicCase, Yard, "main", Noon, Noon.AddMinutes(1), string.Empty, "admin");
        (HttpStatusCode mixed, _) = await CasesApiTests.SendAsync(vic, HttpMethod.Post, $"cases/{vicCase}/shares", new { expiresIn = "1h", maxViewers = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, mixed);

        // The choices are the plan's: 1h, 1d, 7d or 30d, and 1 to 6 devices.
        (HttpStatusCode badDuration, JsonElement durationProblem) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{adminCase}/shares", new { expiresIn = "2d", maxViewers = 7 });
        (HttpStatusCode none, _) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{adminCase}/shares", new { expiresIn = "30d", maxViewers = 0 });
        (HttpStatusCode most, JsonElement made) = await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{adminCase}/shares", new { expiresIn = "30d", maxViewers = 6 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badDuration);
        Assert.Equal(["expiresIn", "maxViewers"], durationProblem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none);
        Assert.Equal(HttpStatusCode.Created, most);
        Assert.Equal(host.Time.GetUtcNow().AddDays(30).ToUnixTimeMilliseconds(), made.GetProperty("share").GetProperty("expiresAt").GetDateTimeOffset().ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task A_share_serves_only_the_clips_its_maker_may_still_export()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", Gate, Yard), 43);
        (string caseId, string[] clips) = await CaseAsync(vic, Clip(Gate, 0, 5), Clip(Yard, 10, 12));
        (_, string token, _) = await ShareAsync(vic, caseId);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.70"));
        Assert.Equal(2, (await SendAsync(viewer, HttpMethod.Get, "shared", token)).Body.GetProperty("clips").GetArrayLength());

        host.Services.GetRequiredService<AccountStore>().UpdateUser(vicId, new UserChange(ViewScope: CameraScope.NoneExcept(Gate)));

        (_, JsonElement shared, _) = await SendAsync(viewer, HttpMethod.Get, "shared", token);
        (HttpStatusCode yardSegments, _, _) = await SendAsync(viewer, HttpMethod.Get, $"shared/clips/{clips[1]}/segments", token);
        Assert.Equal([clips[0]], shared.GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("id").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, yardSegments);

        // A link whose maker is disabled, or gone, serves nothing.
        host.Services.GetRequiredService<AccountStore>().UpdateUser(vicId, new UserChange(Disabled: true));
        (HttpStatusCode disabled, JsonElement disabledProblem, _) = await SendAsync(viewer, HttpMethod.Get, "shared", token);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ShareNotValid), (disabled, Type(disabledProblem)));
        host.Services.GetRequiredService<AccountStore>().DeleteUser(vicId);
        (HttpStatusCode gone, JsonElement problem, _) = await SendAsync(viewer, HttpMethod.Get, "shared", token);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ShareNotValid), (gone, Type(problem)));
    }

    [Fact]
    public async Task Guessing_tokens_from_one_address_is_slowed_to_a_stop()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        (string caseId, _) = await CaseAsync(host.Client, Clip(Gate, 0, 5));
        (_, string token, _) = await ShareAsync(host.Client, caseId);
        var tokens = host.Services.GetRequiredService<ShareTokens>();
        HttpClient guesser = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.72"));

        var answers = new List<HttpStatusCode>();
        for (int guess = 0; guess < SharedApi.RefusalsBeforeStop; guess++)
        {
            string guessed = guess % 2 == 0 ? tokens.Issue(RandomNumberGenerator.GetBytes(16)) : new string('A', ShareTokens.Length);
            answers.Add((await SendAsync(guesser, HttpMethod.Get, "shared", guessed)).Status);
        }

        using HttpRequestMessage stopped = Shared(HttpMethod.Get, "shared", token);
        using HttpResponseMessage refused = await guesser.SendAsync(stopped);
        using HttpResponseMessage ticket = await guesser.GetAsync("api/v1/shared/download?ticket=x");
        (HttpStatusCode elsewhere, _, _) = await SendAsync(other, HttpMethod.Get, "shared", token);
        host.Time.Advance(SharedApi.StoppedFor);
        (HttpStatusCode later, _, _) = await SendAsync(guesser, HttpMethod.Get, "shared", token);

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.Forbidden, answer));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(10), refused.Headers.RetryAfter?.Delta);
        Assert.Equal(HttpStatusCode.TooManyRequests, ticket.StatusCode);
        Assert.Equal(HttpStatusCode.OK, elsewhere);
        Assert.Equal(HttpStatusCode.OK, later);

        // Every refusal is audited, folded per address and minute: one row whose count is all of them.
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, found => found.Action == AuditActions.ShareRefused);
        Assert.Equal(("refused", "share", "192.0.2.71", SharedApi.RefusalsBeforeStop + 2), (row.Outcome, row.ActorKind, row.SourceAddress, row.Count));
    }

    [Fact]
    public void Tickets_are_redeemed_once_and_run_out_after_sixty_seconds()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.Zero));
        var tickets = new DownloadTickets(time);
        byte[] id = RandomNumberGenerator.GetBytes(16);

        string once = tickets.Issue(id);
        string late = tickets.Issue(id);
        string inTime = tickets.Issue(id);

        Assert.Equal(id, tickets.Redeem(once));
        Assert.Null(tickets.Redeem(once));
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(id, tickets.Redeem(inTime));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(tickets.Redeem(late));
        Assert.Null(tickets.Redeem(null));
        Assert.Null(tickets.Redeem("not-a-ticket"));

        // Issuing sweeps those that ran out unused.
        tickets.Issue(id);
        tickets.Issue(id);
        time.Advance(DownloadTickets.Lifetime);
        tickets.Issue(id);
        Assert.Equal(1, tickets.Count);
    }
}
