using System.Text;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class LoginPolicyTests
{
    private const string Digest = "Digest realm=\"IP Camera\", nonce=\"abc123\"";
    private const string DigestSha256 = "Digest realm=\"IP Camera\", nonce=\"abc123\", algorithm=SHA-256";
    private const string Basic = "Basic realm=\"IP Camera\"";
    private const string Stale = "Digest realm=\"IP Camera\", nonce=\"def456\", stale=true";

    [Fact]
    public void Digest_alone_is_chosen()
    {
        Assert.Equal(Digest, LoginPolicy.ChooseChallenge([Digest]));
    }

    [Fact]
    public void Basic_alone_is_chosen_because_the_camera_offers_nothing_else()
    {
        Assert.Equal(Basic, LoginPolicy.ChooseChallenge([Basic]));
    }

    [Fact]
    public void Digest_wins_over_basic_in_either_order()
    {
        Assert.Equal(Digest, LoginPolicy.ChooseChallenge([Digest, Basic]));
        Assert.Equal(Digest, LoginPolicy.ChooseChallenge([Basic, Digest]));
        Assert.Equal(Digest, LoginPolicy.ChooseChallenge(["basic realm=\"x\"", Digest, Basic]));
    }

    [Fact]
    public void The_first_digest_challenge_the_library_can_answer_is_chosen()
    {
        Assert.Equal(DigestSha256, LoginPolicy.ChooseChallenge([DigestSha256, Digest, Basic]));
        Assert.Equal(Digest, LoginPolicy.ChooseChallenge(["Digest realm=\"x\", nonce=\"n\", algorithm=MD5-sess", Digest]));
    }

    [Theory]
    [InlineData("Negotiate")]
    [InlineData("Digest nonce=\"no-realm\"")]
    [InlineData("Digest realm=\"x\"")]
    [InlineData("Digest realm=\"x\", nonce=\"n\", algorithm=MD5-sess")]
    [InlineData("Basic")]
    [InlineData("")]
    public void A_challenge_that_cannot_be_answered_is_not_chosen(string challenge)
    {
        Assert.Null(LoginPolicy.ChooseChallenge([challenge]));
    }

    [Fact]
    public void Basic_is_not_chosen_when_the_camera_offered_anything_else_even_something_unusable()
    {
        Assert.Null(LoginPolicy.ChooseChallenge([Basic, "Digest realm=\"x\", nonce=\"n\", algorithm=MD5-sess"]));
        Assert.Null(LoginPolicy.ChooseChallenge(["Negotiate", Basic]));
    }

    [Fact]
    public void No_challenge_at_all_gives_nothing()
    {
        Assert.Null(LoginPolicy.ChooseChallenge([]));
    }

    [Theory]
    [InlineData("Digest realm=\"x\", nonce=\"n\", stale=true", true)]
    [InlineData("Digest realm=\"x\", nonce=\"n\", stale=\"TRUE\"", true)]
    [InlineData("Digest realm=\"x\", nonce=\"n\", stale = true", true)]
    [InlineData("Digest realm=\"x\", nonce=\"n\", stale=FALSE", false)]
    [InlineData("Digest realm=\"x\", nonce=\"n\"", false)]
    [InlineData("Digest realm=\"stale=true\", nonce=\"n\"", false)]
    [InlineData(null, false)]
    public void Stale_is_read_from_the_challenge(string? challenge, bool expected)
    {
        Assert.Equal(expected, LoginPolicy.IsStale(challenge));
    }

    [Fact]
    public void The_first_401_with_a_challenge_is_answered_with_a_login()
    {
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: true, Digest, loginAlreadySent: false, isKeepAlive: false, loginsInARow: 0);

        Assert.Equal(LoginAction.Login, decision.Action);
    }

    [Fact]
    public void A_401_without_credentials_fails_and_says_so()
    {
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: false, Digest, loginAlreadySent: false, isKeepAlive: false, loginsInARow: 0);

        Assert.Equal(LoginAction.Fail, decision.Action);
        Assert.Contains("none is configured", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_401_to_a_request_that_carried_a_login_is_a_rejection()
    {
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: true, Digest, loginAlreadySent: true, isKeepAlive: false, loginsInARow: 1);

        Assert.Equal(LoginAction.Fail, decision.Action);
        Assert.Contains("rejected the user name or password", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rejection_without_any_challenge_is_still_a_rejection()
    {
        // MediaMTX sends no challenge with its second 401.
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: true, null, loginAlreadySent: true, isKeepAlive: false, loginsInARow: 1);

        Assert.Equal(LoginAction.Fail, decision.Action);
        Assert.Contains("rejected the user name or password", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stale_nonce_is_answered_with_a_new_login_not_treated_as_a_wrong_password()
    {
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: true, Stale, loginAlreadySent: true, isKeepAlive: false, loginsInARow: 1);

        Assert.Equal(LoginAction.LoginAgain, decision.Action);
    }

    [Fact]
    public void A_401_on_a_keep_alive_is_answered_with_a_new_login()
    {
        // Cameras replace the nonce now and then; the keep-alive is the request that finds out.
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: true, Digest, loginAlreadySent: true, isKeepAlive: true, loginsInARow: 0);

        Assert.Equal(LoginAction.LoginAgain, decision.Action);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_logins_in_a_row_without_an_ok_between_them_is_the_limit(bool isKeepAlive)
    {
        string challenge = isKeepAlive ? Digest : Stale;

        Assert.Equal(LoginAction.LoginAgain, LoginPolicy.Decide(true, challenge, loginAlreadySent: true, isKeepAlive, loginsInARow: 1).Action);
        LoginDecision third = LoginPolicy.Decide(true, challenge, loginAlreadySent: true, isKeepAlive, loginsInARow: LoginPolicy.MaxLoginsInARow);

        Assert.Equal(LoginAction.Fail, third.Action);
        Assert.Contains("rejected", third.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_first_401_with_no_usable_challenge_fails_and_says_why()
    {
        LoginDecision decision = LoginPolicy.Decide(hasCredentials: true, null, loginAlreadySent: false, isKeepAlive: false, loginsInARow: 0);

        Assert.Equal(LoginAction.Fail, decision.Action);
        Assert.Contains("no way to log in", decision.Reason, StringComparison.Ordinal);
    }
}

public class ChallengeSnifferTests
{
    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    [Fact]
    public void Both_challenges_of_one_answer_are_kept_in_order()
    {
        var sniffer = new ChallengeSniffer();

        sniffer.Feed(Bytes(
            "RTSP/1.0 401 Unauthorized\r\nCSeq: 2\r\n" +
            "WWW-Authenticate: Digest realm=\"cam\", nonce=\"n1\"\r\n" +
            "WWW-Authenticate: Basic realm=\"cam\"\r\n\r\n"));

        Assert.Equal(["Digest realm=\"cam\", nonce=\"n1\"", "Basic realm=\"cam\""], sniffer.Take());
    }

    [Fact]
    public void Taking_empties_the_list()
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes("RTSP/1.0 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"cam\"\r\n\r\n"));
        sniffer.Take();

        Assert.Empty(sniffer.Take());
    }

    [Fact]
    public void The_header_name_is_matched_whatever_its_case_and_spacing()
    {
        var sniffer = new ChallengeSniffer();

        sniffer.Feed(Bytes("RTSP/1.0 401 Unauthorized\r\nwww-authenticate:Basic realm=\"a\"\r\nWWW-AUTHENTICATE:   Digest realm=\"b\", nonce=\"n\"  \r\n\r\n"));

        Assert.Equal(["Basic realm=\"a\"", "Digest realm=\"b\", nonce=\"n\""], sniffer.Take());
    }

    [Fact]
    public void A_header_cut_anywhere_between_two_reads_is_still_found()
    {
        byte[] answer = Bytes(
            "RTSP/1.0 401 Unauthorized\r\nCSeq: 2\r\n" +
            "WWW-Authenticate: Digest realm=\"cam\", nonce=\"n1\"\r\n" +
            "WWW-Authenticate: Basic realm=\"cam\"\r\n\r\n");

        for (int cut = 1; cut < answer.Length; cut++)
        {
            var sniffer = new ChallengeSniffer();
            sniffer.Feed(answer.AsSpan(0, cut));
            sniffer.Feed(answer.AsSpan(cut));

            Assert.Equal(["Digest realm=\"cam\", nonce=\"n1\"", "Basic realm=\"cam\""], sniffer.Take());
        }
    }

    [Fact]
    public void A_header_fed_one_byte_at_a_time_is_found()
    {
        var sniffer = new ChallengeSniffer();
        foreach (byte value in Bytes("RTSP/1.0 401 Unauthorized\nWWW-Authenticate: Basic realm=\"cam\"\n\n"))
        {
            sniffer.Feed([value]);
        }

        Assert.Equal(["Basic realm=\"cam\""], sniffer.Take());
    }

    [Fact]
    public void Media_bytes_and_other_headers_give_nothing()
    {
        var sniffer = new ChallengeSniffer();
        byte[] media = new byte[100_000];
        new Random(7).NextBytes(media);

        sniffer.Feed(media);
        sniffer.Feed(Bytes("RTSP/1.0 200 OK\r\nCSeq: 3\r\nX-WWW-Authenticate: Basic realm=\"no\"\r\nAuthenticate: no\r\n\r\n"));

        Assert.Empty(sniffer.Take());
    }

    [Fact]
    public void A_header_right_after_media_bytes_is_found()
    {
        var sniffer = new ChallengeSniffer();
        byte[] media = new byte[5_000];
        new Random(7).NextBytes(media);
        media[^1] = (byte)'x';

        sniffer.Feed(media);
        sniffer.Feed(Bytes("RTSP/1.0 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"cam\"\r\n\r\n"));

        Assert.Equal(["Basic realm=\"cam\""], sniffer.Take());
    }

    [Fact]
    public void An_endless_header_and_endless_headers_are_both_bounded()
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes("WWW-Authenticate: " + new string('a', 100_000) + "\r\n"));
        for (int i = 0; i < 1_000; i++)
        {
            sniffer.Feed(Bytes("WWW-Authenticate: Basic realm=\"cam\"\r\n"));
        }

        IReadOnlyList<string> taken = sniffer.Take();
        Assert.InRange(taken.Count, 1, 16);
        Assert.All(taken, challenge => Assert.InRange(challenge.Length, 1, 4096));
    }
}
