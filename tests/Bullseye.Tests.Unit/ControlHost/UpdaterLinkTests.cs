using System.Globalization;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Updates;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// What Bullseye and the updater share in the <c>updates</c> volume (release plumbing, Tasks 7 and 8; docs/src/content/docs/updating.md, "Its
/// files"): the updater's heartbeat (<c>updater.json</c>) and status (<c>status.json</c>), read here, and the request
/// (<c>request.json</c>), written here whole: a new file under another name, then renamed, never over a request still waiting.
/// </summary>
public sealed partial class UpdaterLinkTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);

    public void Dispose() => _directory.Dispose();

    // deploy/updater/updater.sh, take_request: the request it accepts, word for word (bash ERE, [[:space:]] as \s). A request this does
    // not match is refused by the updater, so a change on either side fails here.
    [GeneratedRegex("""^\s*\{\s*"id"\s*:\s*"([0-9A-HJKMNP-TV-Z]{26})"\s*,\s*"target"\s*:\s*"((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?)"\s*,\s*"requestedBy"\s*:\s*"(schedule|[0-9a-f]{32})"\s*,\s*"at"\s*:\s*"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,9})?(Z|[+-][0-9]{2}:[0-9]{2})"\s*\}\s*$""")]
    private static partial Regex UpdaterRequest();

    [GeneratedRegex("^[0-9A-HJKMNP-TV-Z]{26}$")]
    private static partial Regex Ulid();

    private UpdaterLink Link() => new(_directory.Path, _time);

    private string PathOf(string name) => Path.Combine(_directory.Path, name);

    private void Heartbeat(TimeSpan age) =>
        File.WriteAllText(PathOf("updater.json"), $$"""{"version":"0.1.0","at":"{{(Now - age).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}}"}""" + "\n");

    private void Status(string state, string step, string? error = null, TimeSpan? age = null)
    {
        string at = (Now - (age ?? TimeSpan.FromSeconds(5))).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string errorJson = error is null ? "null" : System.Text.Json.JsonSerializer.Serialize(error);
        File.WriteAllText(PathOf("status.json"), $$"""{"id":"01JDA2B3C4D5E6F7G8H9JKMNPQ","state":"{{state}}","step":"{{step}}","from":"0.1.0","to":"0.2.0","error":{{errorJson}},"at":"{{at}}"}""" + "\n");
    }

    [Fact]
    public void AbsentWhenHeartbeatStale()
    {
        Assert.Equal("absent", Link().Read().Presence);

        Heartbeat(TimeSpan.FromSeconds(61));
        Assert.Equal("absent", Link().Read().Presence);

        Heartbeat(TimeSpan.FromSeconds(10));
        Assert.Equal("idle", Link().Read().Presence);

        File.WriteAllText(PathOf("updater.json"), "not json");
        Assert.Equal("absent", Link().Read().Presence);
    }

    [Fact]
    public void AMissingVolumeIsAnAbsentUpdater()
    {
        UpdaterLink link = new(Path.Combine(_directory.Path, "no-such-folder"), _time);

        Assert.Equal("absent", link.Read().Presence);
        Assert.Equal(UpdateRequestRefusal.Absent, link.Request("0.2.0", "schedule").Refusal);
    }

    [Fact]
    public void RequestWrittenAtomically()
    {
        Heartbeat(TimeSpan.FromSeconds(5));
        const string requester = "0123456789abcdef0123456789abcdef";

        UpdateRequestResult result = Link().Request("0.2.0-rc.1", requester);

        Assert.Equal(UpdateRequestRefusal.None, result.Refusal);
        Assert.Matches(Ulid(), result.Id);
        string written = File.ReadAllText(PathOf("request.json"));
        Match match = UpdaterRequest().Match(written);
        Assert.True(match.Success, written);
        Assert.Equal((result.Id, "0.2.0-rc.1", requester), (match.Groups[1].Value, match.Groups[2].Value, match.Groups[8].Value));
        Assert.Contains("\"at\":\"2026-12-01T08:00:00Z\"", written, StringComparison.Ordinal);

        // Only the request is left: the file it was written as first is gone, renamed into place.
        Assert.Equal(["request.json", "updater.json"], Directory.GetFiles(_directory.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AUserIdIsWrittenAsItIsAndNothingElseIsTaken()
    {
        Heartbeat(TimeSpan.FromSeconds(5));

        // The owner (PR 468): the user's own id, 32 lower-case hex digits, as the account store keeps it; no other shape.
        Assert.Equal(UpdateRequestRefusal.BadRequest, Link().Request("0.2.0", "01JD3M5X0A7Q8R9S0T1V2W3X51").Refusal);
        Assert.Equal(UpdateRequestRefusal.BadRequest, Link().Request("0.2.0", "0123456789ABCDEF0123456789ABCDEF").Refusal);
        Assert.Equal(UpdateRequestRefusal.BadRequest, Link().Request("0.2.0", "0123456789abcdef0123456789abcde").Refusal);
        Assert.False(File.Exists(PathOf("request.json")));

        UpdateRequestResult result = Link().Request("0.2.0", "fedcba9876543210fedcba9876543210");
        Assert.Equal(UpdateRequestRefusal.None, result.Refusal);
        Assert.Contains("\"requestedBy\":\"fedcba9876543210fedcba9876543210\"", File.ReadAllText(PathOf("request.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void SecondRequestWhileBusyRefused()
    {
        Heartbeat(TimeSpan.FromSeconds(5));
        UpdaterLink link = Link();
        UpdateRequestResult first = link.Request("0.2.0", "schedule");
        string waiting = File.ReadAllText(PathOf("request.json"));

        UpdateRequestResult second = link.Request("0.3.0", "schedule");

        Assert.Equal((UpdateRequestRefusal.Pending, (string?)null), (second.Refusal, second.Id));
        Assert.Equal(waiting, File.ReadAllText(PathOf("request.json")));
        Assert.Equal("busy", link.Read().Presence);

        // The updater took it and works on it: busy until it ends, even while a long step keeps its heartbeat from being written.
        File.Delete(PathOf("request.json"));
        Status("backing-up", "backing-up");
        Heartbeat(TimeSpan.FromMinutes(5));
        UpdaterView view = link.Read();
        Assert.Equal(("busy", "backing-up"), (view.Presence, view.Step));
        Assert.Equal(UpdateRequestRefusal.Busy, link.Request("0.3.0", "schedule").Refusal);
        Assert.False(File.Exists(PathOf("request.json")));
        Assert.NotNull(first.Id);
    }

    [Fact]
    public void AnAbsentUpdaterIsNeverAsked()
    {
        UpdateRequestResult result = Link().Request("0.2.0", "schedule");

        Assert.Equal(UpdateRequestRefusal.Absent, result.Refusal);
        Assert.Empty(Directory.GetFiles(_directory.Path));
    }

    [Fact]
    public void OnlyAVersionIsEverAskedFor()
    {
        Heartbeat(TimeSpan.FromSeconds(5));

        Assert.Equal(UpdateRequestRefusal.BadRequest, Link().Request("0.2.0+abc", "schedule").Refusal);
        Assert.Equal(UpdateRequestRefusal.BadRequest, Link().Request("latest", "schedule").Refusal);
        Assert.Equal(UpdateRequestRefusal.BadRequest, Link().Request("0.2.0", "admin").Refusal);
        Assert.False(File.Exists(PathOf("request.json")));
    }

    [Theory]
    [InlineData("done", "updated")]
    [InlineData("rolled-back", "rolled-back")]
    [InlineData("interrupted", "interrupted")]
    [InlineData("failed", "failed")]
    [InlineData("refused", "refused")]
    public void TheLastOutcomeIsOneOfTheEndStates(string written, string reported)
    {
        Heartbeat(TimeSpan.FromSeconds(5));
        Status(written, "gating", written == "done" ? null : "the new release did not record again");

        UpdaterView view = Link().Read();

        Assert.Equal((reported, "0.1.0", "0.2.0"), (view.LastResult?.State, view.LastResult?.From, view.LastResult?.To));
        Assert.Equal(written == "failed" ? "failed" : "idle", view.Presence);
        Assert.Null(view.Step);
    }

    [Fact]
    public void LastResultHasNoPaths()
    {
        Heartbeat(TimeSpan.FromSeconds(5));
        Status("refused", "resolving", "could not write /updates/status.json; /srv/bullseye has no docker-compose.yml and .env");

        string? error = Link().Read().LastResult?.Error;

        Assert.NotNull(error);
        Assert.DoesNotContain("/updates", error, StringComparison.Ordinal);
        Assert.DoesNotContain("/srv", error, StringComparison.Ordinal);
        Assert.Contains("could not write", error, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUpdateInHandWithNoHeartbeatForAnHourIsAbsent()
    {
        Status("gating", "gating", age: TimeSpan.FromHours(2));
        Heartbeat(TimeSpan.FromHours(2));

        UpdaterView view = Link().Read();

        Assert.Equal("absent", view.Presence);
        Assert.Null(view.LastResult);
    }

    // Release plumbing, Task 10: the updater keeps how each update ended, and who asked, in updates/history (one line each, the newest
    // last), so the schedule can tell a version rolled back here and the card the last automatic attempt.
    [Fact]
    public void HistoryReadsEachOutcomeAndWhoAsked()
    {
        Assert.Empty(Link().History()!);

        File.WriteAllText(
            PathOf("history"),
            """
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNPQ","state":"done","from":"0.1.0","to":"0.2.0","requestedBy":"0123456789abcdef0123456789abcdef","at":"2026-11-30T03:20:00Z"}
            not a line of the updater's
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNPR","state":"rolled-back","from":"0.2.0","to":"0.3.0","requestedBy":"schedule","at":"2026-12-01T03:25:00Z"}

            """);

        IReadOnlyList<UpdateOutcome> history = Link().History()!;

        Assert.Equal(2, history.Count);
        Assert.Equal(
            new UpdateOutcome("01JDA2B3C4D5E6F7G8H9JKMNPQ", "updated", "0.1.0", "0.2.0", false, new DateTimeOffset(2026, 11, 30, 3, 20, 0, TimeSpan.Zero)),
            history[0]);
        Assert.Equal(
            new UpdateOutcome("01JDA2B3C4D5E6F7G8H9JKMNPR", "rolled-back", "0.2.0", "0.3.0", true, new DateTimeOffset(2026, 12, 1, 3, 25, 0, TimeSpan.Zero)),
            history[1]);
    }

    [Fact]
    public void AHistoryThatCannotBeReadIsNullNotEmpty()
    {
        Directory.CreateDirectory(PathOf("history"));
        Assert.Null(Link().History());

        Directory.Delete(PathOf("history"));
        File.WriteAllText(PathOf("history"), new string('x', 2 * 1024 * 1024));
        Assert.Null(Link().History());
    }

    [Fact]
    public void AnOutcomeAskedForByTheScheduleIsAutomatic()
    {
        Heartbeat(TimeSpan.FromSeconds(5));
        File.WriteAllText(PathOf("status.json"), """{"id":"01JDA2B3C4D5E6F7G8H9JKMNPQ","state":"refused","step":"preflight","from":"0.1.0","to":"0.2.0","error":"space","requestedBy":"schedule","at":"2026-12-01T07:59:00Z"}""");
        Assert.True(Link().Read().LastResult!.Automatic);

        Status("done", "done");
        Assert.False(Link().Read().LastResult!.Automatic);
    }
}
