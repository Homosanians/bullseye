using System.Net;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

// The update gate (spec D2-c), run by the updater inside the container with `--update-check`. Before anything stops, `preflight`
// refuses a release that would break the install, each reason with its own exit code; after the switch, `verify` passes only when
// the new release runs and every camera that recorded before records again. Neither writes anything.
public sealed class UpdateGateTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static GateFacts Healthy(string version = "0.2.0+abc", params string[] recording) =>
        new(version, true, true, true, new HashSet<string>(recording, StringComparer.Ordinal));

    private static HashSet<string> Set(params string[] ids) => new(ids, StringComparer.Ordinal);

    // ---- verify: the readiness gate after the switch ----

    [Fact]
    public void PassesWhenAllHold()
    {
        GateResult result = UpdateGate.Evaluate("0.2.0", Set("a", "b"), Healthy("0.2.0+abc", "a", "b"));

        Assert.True(result.Pass);
        Assert.Empty(result.Failed);
    }

    [Fact]
    public void VersionMismatchFails()
    {
        // The commit is build metadata: 0.2.0+abc is 0.2.0.
        Assert.True(UpdateGate.Evaluate("0.2.0", None, Healthy("0.2.0+abc")).Pass);
        Assert.True(UpdateGate.Evaluate("0.2.0+def", None, Healthy("0.2.0+abc")).Pass);

        GateResult result = UpdateGate.Evaluate("0.2.0", None, Healthy("0.1.0+abc"));
        Assert.False(result.Pass);
        Assert.Equal(["version"], result.Failed);

        Assert.Equal(["version"], UpdateGate.Evaluate("0.2.0", None, Healthy("0.2.0-rc.1")).Failed);
        Assert.Equal(["version"], UpdateGate.Evaluate("0.2.0", None, Healthy("not a version")).Failed);
    }

    [Fact]
    public void MediaCoreAwayFails()
    {
        // Docker calls this healthy (the image's health check lets the media core be away); the gate does not.
        GateResult result = UpdateGate.Evaluate("0.2.0", None, Healthy() with { MediaCoreAnswers = false });

        Assert.False(result.Pass);
        Assert.Equal(["media-core"], result.Failed);
    }

    [Fact]
    public void ConfigNotAppliedFails()
    {
        GateResult result = UpdateGate.Evaluate("0.2.0", None, Healthy() with { ConfigApplied = false });

        Assert.False(result.Pass);
        Assert.Equal(["config"], result.Failed);
    }

    [Fact]
    public void ControlNotAnsweringFails()
    {
        GateResult result = UpdateGate.Evaluate("0.2.0", Set("a"), GateFacts.Unanswered);

        Assert.False(result.Pass);
        Assert.Equal(["version", "control", "media-core", "config", "camera:a"], result.Failed);
    }

    [Fact]
    public void CameraRecordingBeforeButNotNowFails()
    {
        GateResult result = UpdateGate.Evaluate("0.2.0", Set("b", "a", "c"), Healthy("0.2.0", "a"));

        Assert.False(result.Pass);
        Assert.Equal(["camera:b", "camera:c"], result.Failed);
    }

    [Fact]
    public void CameraOfflineBeforeAndAfterPasses()
    {
        // "off" recorded neither before nor after: it is not the update's doing.
        Assert.True(UpdateGate.Evaluate("0.2.0", Set("a"), Healthy("0.2.0", "a")).Pass);
    }

    [Fact]
    public void NewCameraAfterIsIgnored()
    {
        Assert.True(UpdateGate.Evaluate("0.2.0", Set("a"), Healthy("0.2.0", "a", "new")).Pass);
    }

    [Fact]
    public void EmptySnapshotNeedsOnlyCoreChecks()
    {
        Assert.True(UpdateGate.Evaluate("0.2.0", None, Healthy("0.2.0")).Pass);
        Assert.Equal(["media-core", "config"], UpdateGate.Evaluate("0.2.0", None, Healthy("0.2.0") with { MediaCoreAnswers = false, ConfigApplied = false }).Failed);
    }

    // ---- the loopback route the gate reads ----

    [Fact]
    public async Task HealthUpdateRouteRefusesWithoutToken()
    {
        // 404, also from 127.0.0.1: a reverse proxy on the same machine makes outside callers look like the loopback.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using HttpClient loopback = host.NewBrowser(IPAddress.Loopback);

        using HttpResponseMessage response = await loopback.GetAsync("api/v1/health/update");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task HealthUpdateRouteRefusesWrongToken()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using HttpClient loopback = host.NewBrowser(IPAddress.Loopback);

        using HttpResponseMessage response = await loopback.SendAsync(WithToken("not-the-token"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task HealthUpdateRouteRefusesTheRightTokenFromOutside()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(WithToken(TokenOf(host)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task HealthUpdateRouteAnswersTheLoopbackWithTheToken()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Status = new Wire.StatusReply
        {
            AppliedVersion = host.Services.GetRequiredService<ControlDatabase>().ConfigVersion,
            Streams =
            {
                new Wire.StreamStatus { CameraId = "rec", Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Receiving },
                new Wire.StreamStatus { CameraId = "rec", Role = Wire.StreamRole.Sub, State = Wire.StreamStatusState.Receiving },
                new Wire.StreamStatus { CameraId = "subonly", Role = Wire.StreamRole.Sub, State = Wire.StreamStatusState.Receiving },
                new Wire.StreamStatus { CameraId = "lost", Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Reconnecting },
            },
        };
        await host.SyncAsync();
        using HttpClient loopback = host.NewBrowser(IPAddress.Loopback);

        using HttpResponseMessage response = await loopback.SendAsync(WithToken(TokenOf(host)));
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        JsonElement root = body.RootElement;
        Assert.Equal(ProductVersion.Current.ToString(), root.GetProperty("version").GetString());
        Assert.Equal(ControlDatabase.Migrations.Count, root.GetProperty("controlSchema").GetInt32());
        Assert.Equal("answers", root.GetProperty("mediaCore").GetString());
        Assert.True(root.GetProperty("configApplied").GetBoolean());
        Assert.Equal(["rec"], root.GetProperty("recording").EnumerateArray().Select(id => id.GetString()));

        // What the probe reads back: a route the probe cannot read would roll every update back.
        GateFacts read = JsonSerializer.Deserialize<UpdateFacts>(root.GetRawText(), Web)!.ToGate();
        Assert.True(read.MediaCoreAnswers && read.ConfigApplied && read.ControlAnswers);
        Assert.Equal(["rec"], read.Recording);

        // The AI host in the image: nothing to check, it is updated with it.
        Assert.Equal(JsonValueKind.Null, root.GetProperty("ai").ValueKind);
    }

    [Fact]
    public async Task HealthUpdateRouteNamesAnExternalAiHostAndTheContractItReports()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: o => o with { AiAddress = new Uri("https://ai.example:7443/") });
        var ai = (FakeAiHost)host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.IAiHost>();
        using HttpClient loopback = host.NewBrowser(IPAddress.Loopback);

        ai.Contract = 3;
        UpdateFacts? answering = await ReadAsync(loopback, host);
        ai.Contract = null;
        UpdateFacts? away = await ReadAsync(loopback, host);

        Assert.Equal(new UpdateAiFacts("https://ai.example:7443", 3), answering!.Ai);
        Assert.Equal(new UpdateAiFacts("https://ai.example:7443", null), away!.Ai);

        // Asked within the gate's own limit, shorter than the probe's, so a host that hangs is a refusal (6) and not a silent probe (1).
        Assert.Equal(UpdateGate.AiProbeTimeout, ai.ContractLimit);
    }

    [Fact]
    public async Task AnIdleExternalAiHostIsAskedAnywayAndItsMatchingContractPasses()
    {
        // No camera uses the detector, so the link does not dial and its status is null; the gate's own question is still answered.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: o => o with { AiAddress = new Uri("https://ai.example:7443/") });
        var ai = (FakeAiHost)host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.IAiHost>();
        ai.Status = null;
        ai.Contract = AiContractRevision.Current;
        using HttpClient loopback = host.NewBrowser(IPAddress.Loopback);

        UpdateFacts facts = (await ReadAsync(loopback, host))!;
        PreflightResult result = UpdatePreflight.Evaluate(
            TargetManifest with { AiHost = AiContractRevision.Current },
            Running with { ExternalAi = new ExternalAiFacts(facts.Ai!.Address, facts.Ai.Contract) });

        Assert.True(result.Pass);
    }

    [Fact]
    public void TheAiHostIsGivenUpOnWellBeforeTheProbeGivesUpOnTheControlPlane()
    {
        Assert.True(UpdateGate.AiProbeTimeout <= TimeSpan.FromSeconds(3));
        Assert.True(UpdateGate.AiProbeTimeout < HealthProbe.Timeout - TimeSpan.FromSeconds(1));
    }

    private static async Task<UpdateFacts?> ReadAsync(HttpClient loopback, ControlHostFixture host)
    {
        using HttpResponseMessage response = await loopback.SendAsync(WithToken(TokenOf(host)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<UpdateFacts>(await response.Content.ReadAsStringAsync(), Web);
    }

    [Fact]
    public async Task TheTokenIsNewAtEachStartAndReadableByTheOwnerOnly()
    {
        string first;
        await using (ControlHostFixture host = await ControlHostFixture.StartAsync())
        {
            first = TokenOf(host);
            Assert.True(first.Length >= 32);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(UpdateToken.PathIn(host.DataDirectory)));
            }
        }

        await using ControlHostFixture again = await ControlHostFixture.StartAsync();
        Assert.NotEqual(first, TokenOf(again));
    }

    private static string TokenOf(ControlHostFixture host) => File.ReadAllText(UpdateToken.PathIn(host.DataDirectory)).Trim();

    private static HttpRequestMessage WithToken(string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/health/update");
        request.Headers.Add(UpdateToken.Header, token);
        return request;
    }

    // ---- preflight: refusals before anything stops ----

    private const string Target = """
        {
          "version": "0.3.0", "channel": "stable", "published": "2026-12-01T00:00:00Z",
          "image": "ghcr.io/example/bullseye", "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000",
          "updaterDigest": null,
          "minUpgradeFrom": "0.2.0",
          "compose": 1,
          "schemas": { "control": 40, "index": 1 },
          "contracts": { "api": "v1", "mediaControl": 1, "aiHost": 1 },
          "breaking": false,
          "notes": "https://github.com/example/bullseye/releases/tag/v0.3.0"
        }
        """;

    private static ReleaseManifest TargetManifest => ReleaseManifest.Parse(Target);

    private static PreflightFacts Running => new("0.2.1+abc", ControlSchema: 38, ComposeContract: 1, ExternalAi: null, BackupBytes: 100, FreeBytes: 1_000);

    [Fact]
    public void ReleaseJsonParsesWithANullUpdaterDigest()
    {
        ReleaseManifest manifest = TargetManifest;

        Assert.Equal("0.3.0", manifest.Version);
        Assert.Equal("0.2.0", manifest.MinUpgradeFrom);
        Assert.Equal(1, manifest.Compose);
        Assert.Equal(40, manifest.ControlSchema);
        Assert.Equal(1, manifest.AiHost);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"version":"0.3.0","minUpgradeFrom":"0.2.0","compose":1,"schemas":{"control":40},"contracts":{}}""")]
    [InlineData("""{"version":"latest","minUpgradeFrom":"0.2.0","compose":1,"schemas":{"control":40},"contracts":{"aiHost":1}}""")]
    public void AnIncompleteReleaseJsonIsRefusedAsUnreadable(string json)
    {
        Assert.Throws<FormatException>(() => ReleaseManifest.Parse(json));
    }

    [Fact]
    public void PreflightPassesWhenAllHold()
    {
        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running);

        Assert.True(result.Pass);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Refused);
    }

    [Fact]
    public void SchemaNewerThanTargetRefuses()
    {
        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running with { ControlSchema = 41 });

        Assert.Equal([PreflightRefusal.Schema], result.Refused.Select(r => r.Reason));
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("41", result.Refused[0].Message, StringComparison.Ordinal);
        Assert.Contains("40", result.Refused[0].Message, StringComparison.Ordinal);

        // The same schema is no refusal.
        Assert.True(UpdatePreflight.Evaluate(TargetManifest, Running with { ControlSchema = 40 }).Pass);
    }

    [Fact]
    public void MinUpgradeFromNotMetRefuses()
    {
        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running with { RunningVersion = "0.1.9+abc" });

        Assert.Equal([PreflightRefusal.MinUpgradeFrom], result.Refused.Select(r => r.Reason));
        Assert.Equal(4, result.ExitCode);
        Assert.Contains("0.2.0", result.Refused[0].Message, StringComparison.Ordinal);

        // Exactly the minimum is enough; a prerelease of it is not.
        Assert.True(UpdatePreflight.Evaluate(TargetManifest, Running with { RunningVersion = "0.2.0" }).Pass);
        Assert.Equal(4, UpdatePreflight.Evaluate(TargetManifest, Running with { RunningVersion = "0.2.0-rc.1" }).ExitCode);
    }

    [Fact]
    public void ComposeContractMismatchRefuses()
    {
        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running with { ComposeContract = 2 });

        Assert.Equal([PreflightRefusal.Compose], result.Refused.Select(r => r.Reason));
        Assert.Equal(5, result.ExitCode);

        // A container not told its contract (a compose file older than the contract) cannot be matched either.
        Assert.Equal(5, UpdatePreflight.Evaluate(TargetManifest, Running with { ComposeContract = null }).ExitCode);
    }

    [Fact]
    public void ABundledAiHostNeverBlocksAnUpdate()
    {
        // The AI host in the image is updated with it: a contract bump in the target is no refusal.
        ReleaseManifest bump = TargetManifest with { AiHost = AiContractRevision.Current + 1 };

        Assert.True(UpdatePreflight.Evaluate(bump, Running with { ExternalAi = null }).Pass);
    }

    [Fact]
    public void AnExternalAiHostWithAnOldContractRefusesAndNamesTheHostToUpdateFirst()
    {
        ReleaseManifest bump = TargetManifest with { AiHost = 2 };

        PreflightResult result = UpdatePreflight.Evaluate(bump, Running with { ExternalAi = new ExternalAiFacts("https://ai.example:7443", Contract: 1) });

        Refusal refusal = Assert.Single(result.Refused);
        Assert.Equal(PreflightRefusal.AiContract, refusal.Reason);
        Assert.Equal(6, result.ExitCode);
        Assert.Contains("https://ai.example:7443", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("first", refusal.Message, StringComparison.Ordinal);

        // The same host, once it speaks the target's contract, passes.
        Assert.True(UpdatePreflight.Evaluate(bump, Running with { ExternalAi = new ExternalAiFacts("https://ai.example:7443", Contract: 2) }).Pass);
    }

    [Fact]
    public void AnExternalAiHostThatDoesNotAnswerRefusesRatherThanPassSilently()
    {
        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running with { ExternalAi = new ExternalAiFacts("https://ai.example:7443", Contract: null) });

        Refusal refusal = Assert.Single(result.Refused);
        Assert.Equal(PreflightRefusal.AiContract, refusal.Reason);
        Assert.Equal(6, result.ExitCode);
        Assert.Contains("https://ai.example:7443", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("does not answer", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("reachable", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("first", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DowngradeRefuses()
    {
        ReleaseManifest older = ReleaseManifest.Parse(Target.Replace("\"0.3.0\"", "\"0.2.0\"", StringComparison.Ordinal).Replace("\"minUpgradeFrom\": \"0.2.0\"", "\"minUpgradeFrom\": \"0.1.0\"", StringComparison.Ordinal));

        PreflightResult result = UpdatePreflight.Evaluate(older, Running);

        Assert.Equal([PreflightRefusal.Downgrade], result.Refused.Select(r => r.Reason));
        Assert.Equal(7, result.ExitCode);

        // The same release again is no downgrade; the commit does not count.
        Assert.True(UpdatePreflight.Evaluate(older, Running with { RunningVersion = "0.2.0+zzz" }).Pass);
    }

    [Fact]
    public void NotEnoughSpaceForTheBackupRefuses()
    {
        // The spec asks for twice the backup's size free.
        Assert.True(UpdatePreflight.Evaluate(TargetManifest, Running with { BackupBytes = 500, FreeBytes = 1_000 }).Pass);

        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running with { BackupBytes = 501, FreeBytes = 1_000 });

        Assert.Equal([PreflightRefusal.Space], result.Refused.Select(r => r.Reason));
        Assert.Equal(8, result.ExitCode);
    }

    [Fact]
    public void EveryRefusalHasItsOwnExitCodeAboveTheGatesOwn()
    {
        int[] codes = [.. Enum.GetValues<PreflightRefusal>().Select(reason => (int)reason)];

        Assert.Equal(codes.Length, codes.Distinct().Count());
        Assert.All(codes, code => Assert.InRange(code, 3, 125));
    }

    [Fact]
    public void SeveralRefusalsAreAllListedAndTheFirstInOrderNamesTheExitCode()
    {
        PreflightResult result = UpdatePreflight.Evaluate(TargetManifest, Running with { ComposeContract = 9, FreeBytes = 0, ControlSchema = 99 });

        Assert.Equal([PreflightRefusal.Schema, PreflightRefusal.Compose, PreflightRefusal.Space], result.Refused.Select(r => r.Reason));
        Assert.Equal(3, result.ExitCode);
        Assert.All(result.Refused, refusal => Assert.False(string.IsNullOrWhiteSpace(refusal.Message)));
    }

    [Fact]
    public void TheBackupSizeLeavesOutModelsBackupsAndRun()
    {
        using var data = new TempDirectory();
        Write(data.Path, "control.sqlite", 100);
        Write(data.Path, "keys/a.key", 10);
        Write(data.Path, "models/detector.onnx", 5_000);
        Write(data.Path, "backups/update-x/control.sqlite", 7_000);
        Write(data.Path, "run/update-token", 64);
        Write(data.Path, ".hidden", 1);
        File.SetAttributes(Path.Combine(data.Path, ".hidden"), FileAttributes.Hidden);

        // The recordings index is never copied (spec D2-b): a rollback makes it again from the files.
        Write(data.Path, "index.sqlite", 3_000);
        Write(data.Path, "index.sqlite-wal", 300);

        Assert.Equal(111, new DataSpace().BackupBytes(data.Path));
        Assert.True(new DataSpace().FreeBytes(data.Path) > 0);
    }

    // ---- the command line ----

    [Fact]
    public async Task SnapshotPrintsTheVersionAndTheCamerasRecording()
    {
        var facts = new FakeFacts(new UpdateFacts("0.2.1+abc", 38, "answers", true, ["b", "a"]));

        (int code, string output) = await RunAsync(facts, "snapshot");

        Assert.Equal(0, code);
        Assert.Equal("""{"version":"0.2.1+abc","recording":["a","b"]}""", output);
    }

    [Fact]
    public async Task SnapshotFailsWhenTheControlPlaneDoesNotAnswer()
    {
        (int code, _) = await RunAsync(new FakeFacts(null), "snapshot");

        Assert.Equal(1, code);
    }

    [Fact]
    public async Task VerifyExitsZeroOnAPassAndOneOnAFail()
    {
        using var directory = new TempDirectory();
        string snapshot = Path.Combine(directory.Path, "snapshot.json");
        await File.WriteAllTextAsync(snapshot, """{"version":"0.2.1+abc","recording":["a","b"]}""");

        (int pass, string passed) = await RunAsync(new FakeFacts(new UpdateFacts("0.3.0+def", 40, "answers", true, ["a", "b"])), "verify", "0.3.0", snapshot);
        (int fail, string failed) = await RunAsync(new FakeFacts(new UpdateFacts("0.3.0+def", 40, "away", true, ["a"])), "verify", "0.3.0", snapshot);
        (int noSnapshot, _) = await RunAsync(new FakeFacts(new UpdateFacts("0.3.0+def", 40, "answers", true, [])), "verify", "0.3.0");

        Assert.Equal(0, pass);
        Assert.Equal("""{"pass":true,"failed":[]}""", passed);
        Assert.Equal(1, fail);
        Assert.Equal("""{"pass":false,"failed":["media-core","camera:b"]}""", failed);
        Assert.Equal(0, noSnapshot);
    }

    [Theory]
    [InlineData()]
    [InlineData("nonsense")]
    [InlineData("verify")]
    [InlineData("verify", "latest")]
    [InlineData("verify", "0.3.0", "missing-snapshot.json")]
    [InlineData("snapshot", "extra")]
    [InlineData("preflight")]
    [InlineData("preflight", "missing-release.json")]
    public async Task AUsageErrorExitsTwo(params string[] args)
    {
        (int code, _) = await RunAsync(new FakeFacts(new UpdateFacts("0.2.1", 38, "answers", true, [])), args);

        Assert.Equal(2, code);
    }

    [Fact]
    public async Task PreflightExitsWithTheRefusalsCodeAndSaysWhy()
    {
        using var directory = new TempDirectory();
        string release = Path.Combine(directory.Path, "release.json");
        await File.WriteAllTextAsync(release, Target);
        var facts = new FakeFacts(new UpdateFacts("0.2.1+abc", 38, "answers", true, []));

        (int pass, string passed) = await RunAsync(facts, ["preflight", release], compose: "1");
        (int compose, string refused) = await RunAsync(facts, ["preflight", release], compose: "2");
        (int unanswered, _) = await RunAsync(new FakeFacts(null), ["preflight", release], compose: "1");

        Assert.Equal(0, pass);
        Assert.Equal("""{"pass":true,"refused":[]}""", passed);
        Assert.Equal(5, compose);
        using JsonDocument line = JsonDocument.Parse(refused);
        JsonElement only = Assert.Single(line.RootElement.GetProperty("refused").EnumerateArray());
        Assert.Equal("compose", only.GetProperty("reason").GetString());
        Assert.Equal(5, only.GetProperty("exit").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(only.GetProperty("message").GetString()));
        Assert.Equal(1, unanswered);
    }

    [Fact]
    public async Task PreflightChecksTheAiContractOfAnExternalAiHostOnly()
    {
        using var directory = new TempDirectory();
        string release = Path.Combine(directory.Path, "release.json");
        await File.WriteAllTextAsync(release, Target.Replace("\"aiHost\": 1", $"\"aiHost\": {AiContractRevision.Current + 1}", StringComparison.Ordinal));

        (int bundled, _) = await RunAsync(new FakeFacts(new UpdateFacts("0.2.1", 38, "answers", true, [])), ["preflight", release], compose: "1");
        (int old, _) = await RunAsync(new FakeFacts(new UpdateFacts("0.2.1", 38, "answers", true, [], new UpdateAiFacts("https://ai.example:7443", AiContractRevision.Current))), ["preflight", release], compose: "1");
        (int away, _) = await RunAsync(new FakeFacts(new UpdateFacts("0.2.1", 38, "answers", true, [], new UpdateAiFacts("https://ai.example:7443", null))), ["preflight", release], compose: "1");

        Assert.Equal(0, bundled);
        Assert.Equal(6, old);
        Assert.Equal(6, away);
    }

    [Fact]
    public async Task TheGateChangesNoFileInTheDataDirectory()
    {
        // Each mode reads the running control plane over HTTP (faked here), a release.json and a snapshot, and measures the volume:
        // what is checked is that no file in the data directory is made, changed or removed.
        using var data = new TempDirectory();
        Write(data.Path, "settings.bin", 100);
        string release = Path.Combine(data.Path, "release.json");
        await File.WriteAllTextAsync(release, Target);
        string snapshot = Path.Combine(data.Path, "snapshot.json");
        await File.WriteAllTextAsync(snapshot, """{"version":"0.2.1","recording":["a"]}""");
        string before = Listing(data.Path);
        var facts = new FakeFacts(new UpdateFacts("0.2.1", 38, "answers", true, ["a"]));

        await RunAsync(facts, ["snapshot"], compose: "1", data: data.Path);
        await RunAsync(facts, ["verify", "0.2.1", snapshot], compose: "1", data: data.Path);
        await RunAsync(facts, ["preflight", release], compose: "1", data: data.Path);

        Assert.Equal(before, Listing(data.Path));
    }

    private static Task<(int Code, string Output)> RunAsync(FakeFacts facts, params string[] args) => RunAsync(facts, args, compose: "1");

    private static async Task<(int Code, string Output)> RunAsync(FakeFacts facts, string[] args, string? compose, string? data = null)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        using var temp = new TempDirectory();
        string? Environment(string name) => name == UpdateCheckCommand.ComposeContractVariable ? compose : null;
        int code = await UpdateCheckCommand.RunAsync(args, Environment, data ?? temp.Path, facts, new DataSpace(), output, errors);
        return (code, output.ToString().Trim());
    }

    private static void Write(string root, string relative, int bytes)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    private static string Listing(string root) => string.Join('\n', Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => $"{path} {(File.Exists(path) ? new FileInfo(path).Length : -1)} {File.GetLastWriteTimeUtc(path):O}"));

    private sealed class FakeFacts(UpdateFacts? facts) : IUpdateFactsSource
    {
        public Task<UpdateFacts?> ReadAsync(CancellationToken cancellation) => Task.FromResult(facts);
    }
}
