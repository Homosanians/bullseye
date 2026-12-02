using System.Text.RegularExpressions;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>What to do about a 401 answer.</summary>
public enum LoginAction
{
    /// <summary>The camera asks for a login for the first time: send the request again with one.</summary>
    Login,

    /// <summary>The login that was sent is out of date, not wrong: send the request again with a fresh one.</summary>
    LoginAgain,

    /// <summary>End the session with <see cref="RtspEndReason.AuthenticationFailed"/>.</summary>
    Fail,
}

/// <summary>The decision and, for a failure, the reason as it goes into the log. Never holds a credential.</summary>
public readonly record struct LoginDecision(LoginAction Action, string Reason);

/// <summary>
/// The challenge to answer, or none. <paramref name="Refusal"/> is set when a challenge
/// could have been answered and was refused on purpose; it is the reason for the log.
/// </summary>
public readonly record struct ChallengeChoice(string? Challenge, string? Refusal);

/// <summary>
/// The rules for logging in to a camera, kept apart from the sockets so every branch
/// can be tested: which of the offered schemes to answer, and whether a 401 is a
/// request to log in, a login gone stale, or a rejection. A rejection must end the
/// session at once, because repeating a wrong password locks accounts.
/// </summary>
public static partial class LoginPolicy
{
    private const string BasicRefused =
        "Basic was refused because the full offer is unknown: the camera may also have offered Digest, and Basic sends the password in the clear";

    private const string BasicRefusedAfterDigest =
        "Basic was refused because this camera offered Digest before: an offer of Basic alone now may come from someone between, and Basic sends the password in the clear";

    /// <summary>A camera that answers 401 to this many logins in a row is not going to accept one.</summary>
    public const int MaxLoginsInARow = 2;

    private const string Rejected = "the camera rejected the user name or password";

    /// <summary>
    /// Picks the challenge to answer from every <c>WWW-Authenticate</c> value the camera
    /// sent. Digest is chosen whenever one that can be answered is offered. Basic sends the
    /// password in the clear, so it is chosen only when the camera offered nothing but
    /// Basic. Returns null when nothing offered can be answered.
    /// </summary>
    public static string? ChooseChallenge(IEnumerable<string> offered)
    {
        ArgumentNullException.ThrowIfNull(offered);
        return Choose([.. offered], fullOfferKnown: true).Challenge;
    }

    /// <summary>
    /// As <see cref="ChooseChallenge"/>, for an offer that may not be all the camera sent.
    /// <paramref name="fullOfferKnown"/> is false when the challenges come from the library's
    /// single remembered header, or when the sniffer saw one it could not keep. Digest is
    /// answered all the same. Basic is refused then, because the missing challenge may have
    /// been the Digest one. Basic is refused too when <paramref name="digestOfferedBefore"/>: the same camera offered Digest
    /// before (<see cref="DigestOffers"/>), so an offer of Basic alone is more likely someone on the path than a changed camera.
    /// </summary>
    public static ChallengeChoice Choose(IReadOnlyList<string> offered, bool fullOfferKnown, bool digestOfferedBefore = false)
    {
        ArgumentNullException.ThrowIfNull(offered);
        string? basic = null;
        string? digest = null;
        bool onlyBasic = true;
        foreach (string challenge in offered)
        {
            (string scheme, Dictionary<string, string> parameters) = Parse(challenge);
            if (scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase))
            {
                if (parameters.ContainsKey("realm"))
                {
                    basic ??= challenge;
                }

                continue;
            }

            onlyBasic = false;
            if (digest is null && scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase) && IsAnswerableDigest(parameters))
            {
                digest = WithCanonicalAlgorithm(challenge);
            }
        }

        if (digest is not null)
        {
            return new ChallengeChoice(digest, null);
        }

        if (!onlyBasic || basic is null)
        {
            return new ChallengeChoice(null, null);
        }

        if (digestOfferedBefore)
        {
            return new ChallengeChoice(null, BasicRefusedAfterDigest);
        }

        return fullOfferKnown ? new ChallengeChoice(basic, null) : new ChallengeChoice(null, BasicRefused);
    }

    /// <summary>True when the challenge is a Digest one, answerable or not: the camera speaks Digest.</summary>
    public static bool IsDigest(string challenge) =>
        challenge is not null && Parse(challenge).Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the challenge says the nonce of the login just sent had expired.</summary>
    public static bool IsStale(string? challenge) =>
        challenge is not null
        && Parse(challenge).Parameters.TryGetValue("stale", out string? stale)
        && stale.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <param name="hasCredentials">A user name is configured for the stream.</param>
    /// <param name="challenge">The challenge chosen by <see cref="ChooseChallenge"/>, or null when there is none to answer.</param>
    /// <param name="loginAlreadySent">The request that was answered 401 carried a login.</param>
    /// <param name="isKeepAlive">That request was a keep-alive.</param>
    /// <param name="loginsInARow">How many logins have been sent since the camera last answered anything but 401.</param>
    /// <param name="whyNoChallenge">The <see cref="ChallengeChoice.Refusal"/>, when a challenge was refused on purpose.</param>
    public static LoginDecision Decide(bool hasCredentials, string? challenge, bool loginAlreadySent, bool isKeepAlive, int loginsInARow, string? whyNoChallenge = null)
    {
        if (!hasCredentials)
        {
            return new LoginDecision(LoginAction.Fail, "the camera asks for a login and none is configured");
        }

        // Cameras replace the nonce now and then. The login then fails once with "stale", or on the
        // next keep-alive, and a fresh login succeeds: that is not a wrong password.
        bool outOfDate = isKeepAlive || IsStale(challenge);
        if (loginAlreadySent && !outOfDate)
        {
            return new LoginDecision(LoginAction.Fail, Rejected);
        }

        if (loginsInARow >= MaxLoginsInARow)
        {
            return new LoginDecision(LoginAction.Fail, Rejected + ": it answered 401 to every login");
        }

        if (challenge is null)
        {
            return new LoginDecision(LoginAction.Fail, whyNoChallenge ?? "the camera answered 401 and offered no way to log in that can be used");
        }

        return new LoginDecision(loginAlreadySent ? LoginAction.LoginAgain : LoginAction.Login, string.Empty);
    }

    /// <summary>The library answers MD5 and SHA-256 and throws for anything else. Cameras write the name in any case.</summary>
    private static bool IsAnswerableDigest(Dictionary<string, string> parameters) =>
        parameters.ContainsKey("realm")
        && parameters.ContainsKey("nonce")
        && (!parameters.TryGetValue("algorithm", out string? algorithm)
            || algorithm.Equals("MD5", StringComparison.OrdinalIgnoreCase)
            || algorithm.Equals("SHA-256", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The library compares the algorithm exactly and throws for <c>md5</c>, so the challenge
    /// is handed on with the name in upper case and without quotes. Nothing else is touched.
    /// </summary>
    private static string WithCanonicalAlgorithm(string challenge) =>
        AlgorithmParameter().Replace(challenge, match => "algorithm=" + match.Groups[1].Value.ToUpperInvariant(), 1);

    [GeneratedRegex("""(?<![A-Za-z0-9_-])algorithm\s*=\s*"?(md5|sha-256)"?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlgorithmParameter();

    /// <summary>Splits <c>Scheme name=value, name="value"</c>. A comma or an equals sign inside quotes is part of the value.</summary>
    private static (string Scheme, Dictionary<string, string> Parameters) Parse(string challenge)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string text = challenge.Trim();
        int space = text.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0)
        {
            return (text, parameters);
        }

        string rest = text[(space + 1)..];
        int position = 0;
        while (position < rest.Length)
        {
            int equals = rest.IndexOf('=', position);
            if (equals < 0)
            {
                break;
            }

            string name = rest[position..equals].Trim();
            int valueStart = equals + 1;
            while (valueStart < rest.Length && rest[valueStart] == ' ')
            {
                valueStart++;
            }

            int valueEnd;
            string value;
            if (valueStart < rest.Length && rest[valueStart] == '"')
            {
                int closing = rest.IndexOf('"', valueStart + 1);
                if (closing < 0)
                {
                    break;
                }

                value = rest[(valueStart + 1)..closing];
                valueEnd = rest.IndexOf(',', closing);
            }
            else
            {
                valueEnd = rest.IndexOf(',', valueStart);
                value = (valueEnd < 0 ? rest[valueStart..] : rest[valueStart..valueEnd]).Trim();
            }

            if (name.Length > 0)
            {
                parameters[name] = value;
            }

            if (valueEnd < 0)
            {
                break;
            }

            position = valueEnd + 1;
        }

        return (text[..space], parameters);
    }
}
