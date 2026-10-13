using System.Net;
using System.Text;
using Bullseye.Media.Ingest.Rtsp;
using Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>Basic is answered only when the whole offer is known to be Basic.</summary>
public class LoginOfferTests
{
    private const string Digest = "Digest realm=\"IP Camera\", nonce=\"abc123\"";
    private const string Basic = "Basic realm=\"IP Camera\"";

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    [Fact]
    public void Basic_is_answered_when_the_whole_offer_is_known_and_is_basic()
    {
        ChallengeChoice choice = LoginPolicy.Choose([Basic], fullOfferKnown: true);

        Assert.Equal(Basic, choice.Challenge);
        Assert.Null(choice.Refusal);
    }

    [Fact]
    public void Basic_is_refused_when_the_full_offer_is_unknown_and_the_reason_says_so()
    {
        // All that is known is what the library kept: the last header. A Digest offer may have come before it.
        ChallengeChoice choice = LoginPolicy.Choose([Basic], fullOfferKnown: false);

        Assert.Null(choice.Challenge);
        Assert.Contains("Basic was refused because the full offer is unknown", choice.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void Digest_is_answered_even_when_the_full_offer_is_unknown()
    {
        ChallengeChoice choice = LoginPolicy.Choose([Digest], fullOfferKnown: false);

        Assert.Equal(Digest, choice.Challenge);
        Assert.Null(choice.Refusal);
    }

    [Fact]
    public void Digest_wins_over_basic_when_the_full_offer_is_unknown_too()
    {
        Assert.Equal(Digest, LoginPolicy.Choose([Basic, Digest], fullOfferKnown: false).Challenge);
    }

    [Fact]
    public void An_offer_with_nothing_usable_has_no_refusal_of_basic_to_report()
    {
        ChallengeChoice choice = LoginPolicy.Choose(["Negotiate"], fullOfferKnown: false);

        Assert.Null(choice.Challenge);
        Assert.Null(choice.Refusal);
    }

    [Fact]
    public void A_refusal_becomes_the_reason_the_login_fails()
    {
        ChallengeChoice choice = LoginPolicy.Choose([Basic], fullOfferKnown: false);

        LoginDecision decision = LoginPolicy.Decide(true, choice.Challenge, loginAlreadySent: false, isKeepAlive: false, loginsInARow: 0, choice.Refusal);

        Assert.Equal(LoginAction.Fail, decision.Action);
        Assert.Contains("Basic was refused because the full offer is unknown", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rejected_login_is_reported_as_rejected_even_when_basic_would_be_refused_now()
    {
        ChallengeChoice choice = LoginPolicy.Choose([Basic], fullOfferKnown: false);

        LoginDecision decision = LoginPolicy.Decide(true, choice.Challenge, loginAlreadySent: true, isKeepAlive: false, loginsInARow: 1, choice.Refusal);

        Assert.Contains("rejected the user name or password", decision.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("md5", "MD5")]
    [InlineData("Md5", "MD5")]
    [InlineData("MD5", "MD5")]
    [InlineData("sha-256", "SHA-256")]
    [InlineData("Sha-256", "SHA-256")]
    [InlineData("\"md5\"", "MD5")]
    public void The_digest_algorithm_is_matched_whatever_its_case_and_handed_on_in_the_form_the_library_reads(string written, string canonical)
    {
        string? chosen = LoginPolicy.ChooseChallenge([$"Digest realm=\"x\", nonce=\"n\", algorithm={written}, qop=\"auth\""]);

        Assert.NotNull(chosen);
        Assert.Contains($"algorithm={canonical}", chosen, StringComparison.Ordinal);
        Assert.Contains("realm=\"x\", nonce=\"n\"", chosen, StringComparison.Ordinal);
        Assert.Contains("qop=\"auth\"", chosen, StringComparison.Ordinal);

        // The library compares the algorithm exactly and throws for any other spelling.
        Authentication login = Authentication.Create(new NetworkCredential("viewer", "secret"), chosen);
        Assert.StartsWith("Digest username=\"viewer\"", login.GetResponse(1, "rtsp://camera.test/stream", "DESCRIBE", []), StringComparison.Ordinal);
    }

    [Fact]
    public void A_digest_algorithm_nobody_can_answer_is_still_not_chosen()
    {
        Assert.Null(LoginPolicy.ChooseChallenge(["Digest realm=\"x\", nonce=\"n\", algorithm=md5-sess"]));
    }

    [Fact]
    public void A_complete_offer_is_reported_as_complete()
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes("RTSP/1.0 401 Unauthorized\r\nWWW-Authenticate: " + Digest + "\r\nWWW-Authenticate: " + Basic + "\r\n\r\n"));

        IReadOnlyList<string> offered = sniffer.Take(out bool complete);

        Assert.Equal([Digest, Basic], offered);
        Assert.True(complete);
    }

    [Fact]
    public void A_challenge_too_long_to_keep_makes_the_offer_incomplete()
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes("WWW-Authenticate: Digest realm=\"" + new string('a', 5000) + "\", nonce=\"n\"\r\nWWW-Authenticate: " + Basic + "\r\n"));

        IReadOnlyList<string> offered = sniffer.Take(out bool complete);

        Assert.Equal([Basic], offered);
        Assert.False(complete);
        Assert.Null(LoginPolicy.Choose(offered, complete).Challenge);
    }

    [Fact]
    public void More_challenges_than_are_kept_make_the_offer_incomplete()
    {
        var sniffer = new ChallengeSniffer();
        for (int i = 0; i < 16; i++)
        {
            sniffer.Feed(Bytes("WWW-Authenticate: " + Basic + "\r\n"));
        }

        sniffer.Feed(Bytes("WWW-Authenticate: " + Digest + "\r\n"));
        IReadOnlyList<string> offered = sniffer.Take(out bool complete);

        Assert.Equal(16, offered.Count);
        Assert.False(complete);
        Assert.Null(LoginPolicy.Choose(offered, complete).Challenge);
    }

    [Fact]
    public void A_challenge_with_no_value_makes_the_offer_incomplete()
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes("WWW-Authenticate:   \r\nWWW-Authenticate: " + Basic + "\r\n"));

        sniffer.Take(out bool complete);

        Assert.False(complete);
    }

    [Fact]
    public void Taking_makes_the_next_offer_complete_again()
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes("WWW-Authenticate: " + new string('a', 5000) + "\r\n"));
        sniffer.Take(out _);
        sniffer.Feed(Bytes("WWW-Authenticate: " + Basic + "\r\n"));

        IReadOnlyList<string> offered = sniffer.Take(out bool complete);

        Assert.Equal([Basic], offered);
        Assert.True(complete);
    }

    [Theory]
    [InlineData("WWW-Authenticate : ")]
    [InlineData("WWW-Authenticate\t:\t")]
    [InlineData("  WWW-Authenticate   :")]
    [InlineData("\twww-authenticate :   ")]
    public void Whitespace_around_the_header_name_is_accepted(string name)
    {
        var sniffer = new ChallengeSniffer();
        byte[] answer = Bytes("RTSP/1.0 401 Unauthorized\r\n" + name + Digest + "\r\n" + name + Basic + "\r\n\r\n");

        for (int cut = 1; cut < answer.Length; cut++)
        {
            sniffer.Feed(answer.AsSpan(0, cut));
            sniffer.Feed(answer.AsSpan(cut));

            Assert.Equal([Digest, Basic], sniffer.Take(out bool complete));
            Assert.True(complete);
        }
    }

    [Theory]
    [InlineData("WWW-Authenticate-Extra: x\r\n")]
    [InlineData("WWW-Authenticate x\r\n")]
    [InlineData("WWW-Authenticate\r\n")]
    [InlineData("WWW-Authenticate \t-\r\n")]
    public void A_line_that_has_the_whole_name_and_then_no_colon_does_not_upset_the_lines_after_it(string lookAlike)
    {
        var sniffer = new ChallengeSniffer();
        byte[] answer = Bytes(
            "RTSP/1.0 401 Unauthorized\r\n" + lookAlike + "CSeq: 2\r\nWeird\r\n" +
            lookAlike + "WWW-Authenticate: " + Digest + "\r\n" +
            lookAlike + "Wide: yes\r\nWWW-Authenticate: " + Basic + "\r\n\r\n");

        for (int cut = 1; cut < answer.Length; cut++)
        {
            sniffer.Feed(answer.AsSpan(0, cut));
            sniffer.Feed(answer.AsSpan(cut));

            Assert.Equal([Digest, Basic], sniffer.Take(out bool complete));
            Assert.True(complete);
        }
    }

    [Theory]
    [InlineData("WWW-Authenticate-Extra: Basic realm=\"no\"\r\n")]
    [InlineData("WWW-Authenticate x: Basic realm=\"no\"\r\n")]
    [InlineData("WWW -Authenticate: Basic realm=\"no\"\r\n")]
    public void A_header_that_only_starts_like_the_name_is_not_a_challenge(string line)
    {
        var sniffer = new ChallengeSniffer();
        sniffer.Feed(Bytes(line));

        Assert.Empty(sniffer.Take(out bool complete));
        Assert.True(complete);
    }
}
