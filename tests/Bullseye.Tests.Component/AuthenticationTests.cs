using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Component;

/// <summary>
/// Logging in to the simulator's protected path, which asks for digest authentication on
/// one port and basic on the other. A wrong password must end the stream for good, with
/// its own reason and after a single try: cameras lock an account that is hammered.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class AuthenticationTests
{
    private const string ProtectedPath = "secure/main";
    private const string WrongPassword = "not-the-password";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    public static TheoryData<string> Schemes => ["digest", "basic"];

    private static Uri Protected(string scheme) =>
        scheme == "digest" ? CameraSim.Address(ProtectedPath) : CameraSim.BasicAddress(ProtectedPath);

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task The_right_password_gets_video(string scheme)
    {
        await using StreamRun run = StreamRun.Start(Protected(scheme), CameraSim.User, CameraSim.Password);

        await run.UntilAsync(r => r.VideoCount >= 25, Soon, "a second of video");

        Assert.Empty(run.Ends);
        Assert.Contains("asked for a login", run.Log, StringComparison.Ordinal);
        Assert.Contains(scheme, run.Log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CameraSim.Password, run.Log, StringComparison.Ordinal);
    }

    [SimulatorFact]
    public async Task A_login_given_inside_the_address_works_and_stays_out_of_the_log()
    {
        var address = new UriBuilder(CameraSim.Address(ProtectedPath)) { UserName = CameraSim.User, Password = CameraSim.Password }.Uri;
        await using StreamRun run = StreamRun.Start(address);

        await run.UntilAsync(r => r.VideoCount >= 25, Soon, "a second of video");

        Assert.DoesNotContain(CameraSim.Password, run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraSim.User + ":", run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraSim.User + "@", run.Log, StringComparison.Ordinal);
    }

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task A_wrong_password_ends_with_the_authentication_reason_after_one_try(string scheme)
    {
        await using StreamRun run = StreamRun.Start(Protected(scheme), CameraSim.User, WrongPassword);

        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Equal(RtspEndReason.AuthenticationFailed, Assert.Single(run.Ends).Item.Reason);
        Assert.Equal(0, run.VideoCount);

        // One connection, and on it one request without a login and one with: no retry storm.
        string log = run.Log;
        Assert.True(Count(log, "Connecting to") == 1, log);
        Assert.True(Count(log, "DESCRIBE answered 401") == 2, log);
        Assert.Contains("rejected the user name or password", log, StringComparison.Ordinal);
        Assert.Contains("will not retry", log, StringComparison.Ordinal);
        Assert.DoesNotContain(WrongPassword, log, StringComparison.Ordinal);
    }

    [SimulatorFact]
    public async Task A_protected_stream_without_any_login_ends_with_the_authentication_reason()
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address(ProtectedPath));

        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Equal(1, Count(run.Log, "Connecting to"));
        Assert.Equal(1, Count(run.Log, "DESCRIBE answered 401"));
    }

    [SimulatorFact]
    public async Task A_wrong_user_name_is_an_authentication_failure_too()
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address(ProtectedPath), "nobody", CameraSim.Password);

        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
    }
}
