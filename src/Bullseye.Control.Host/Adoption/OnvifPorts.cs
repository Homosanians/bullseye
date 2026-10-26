using System.Globalization;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Adoption;

/// <summary>What one port of a host answered when it was asked for its clock as an ONVIF device service.</summary>
public enum PortAnswerKind
{
    /// <summary>A SOAP answer to GetSystemDateAndTime: an ONVIF device service.</summary>
    Onvif,

    /// <summary>A SOAP fault that refuses the request for want of a login: an ONVIF device service that wants one even for its clock.</summary>
    OnvifLoginRefused,

    /// <summary>HTTP 401 without a SOAP answer: it asks for a login before it says what it is. Not an ONVIF answer: the box logs in to ONVIF with WS-Security, which such a port does not take.</summary>
    LoginWall,

    /// <summary>Nothing answered: the connection was refused or nothing came in time.</summary>
    Nothing,

    /// <summary>An HTML page.</summary>
    WebPage,

    /// <summary>An HTTP error status without a SOAP answer.</summary>
    HttpStatus,

    /// <summary>A SOAP fault that is not about a login: something that speaks SOAP but not the ONVIF device service.</summary>
    SoapFault,

    /// <summary>An answer that is not HTTP, or HTTP that is neither SOAP nor a web page.</summary>
    NotOnvif,

    /// <summary>HTTPS that could not be opened: a certificate the box does not trust, or a TLS failure.</summary>
    UntrustedCertificate,

    /// <summary>The host is a name that does not resolve on this box.</summary>
    NoSuchName,
}

/// <summary>What <paramref name="DeviceService"/> answered. <paramref name="HttpStatus"/> is set for <see cref="PortAnswerKind.HttpStatus"/>.</summary>
public sealed record PortAnswer(Uri DeviceService, PortAnswerKind Kind, int? HttpStatus = null)
{
    public int Port => DeviceService.Port;

    /// <summary>True when the port is an ONVIF device service for certain.</summary>
    public bool IsOnvif => Kind is PortAnswerKind.Onvif or PortAnswerKind.OnvifLoginRefused;

    /// <summary>
    /// For <see cref="PortAnswerKind.UntrustedCertificate"/>: the certificate the port presented, which
    /// the box refused, and why. Null when TLS failed before a certificate came.
    /// </summary>
    public SeenCertificate? Certificate { get; init; }

    /// <summary>True when the port presented a certificate the user could trust: what may well be a camera's ONVIF over HTTPS.</summary>
    public bool OffersCertificate => Kind == PortAnswerKind.UntrustedCertificate && Certificate is not null;
}

/// <summary>Asks one device service address whether it is ONVIF. The product's is <see cref="OnvifCameraReader.CheckPortAsync"/>; a test's answers what the test set.</summary>
/// <remarks>Throws <see cref="CameraAddressRefusedException"/> when the host is not on a local network, and <see cref="OperationCanceledException"/> only for the caller's token.</remarks>
public delegate Task<PortAnswer> OnvifPortCheck(Uri deviceService, CancellationToken cancellation);

/// <summary>The ports tried, in order, and the first that answered as ONVIF, or null.</summary>
public sealed record PortSearch(PortAnswer? Found, IReadOnlyList<PortAnswer> Tried);

/// <summary>
/// Finds the port of a camera's ONVIF device service when only its host is known: the ports
/// cameras use, in the order they are most often found, a few at a time, each bounded by its
/// check. The first port (in that order) that answers as ONVIF wins: once one does, the ports
/// after it are no longer asked, and those before it are waited for.
/// </summary>
public static class OnvifPorts
{
    /// <summary>The known ONVIF ports, plain HTTP first, then HTTPS.</summary>
    public static IReadOnlyList<(int Port, string Scheme)> Known { get; } =
    [
        (80, "http"), (8080, "http"), (8000, "http"), (8899, "http"), (2020, "http"),
        (5000, "http"), (6688, "http"), (10080, "http"), (443, "https"), (8443, "https"),
    ];

    /// <summary>How many ports are asked at once.</summary>
    public const int Parallel = 4;

    /// <summary>The scheme a port given by hand is asked with: HTTPS on the HTTPS ports of <see cref="Known"/>, plain HTTP on any other.</summary>
    public static string SchemeFor(int port) => port is 443 or 8443 ? "https" : "http";

    /// <summary>The device service address of <paramref name="typed"/>'s host on another port and scheme.</summary>
    public static Uri On(Uri typed, int port, string scheme)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return new UriBuilder(typed) { Scheme = scheme, Port = port }.Uri;
    }

    /// <summary>
    /// Asks <paramref name="candidates"/> in order, <see cref="Parallel"/> at a time, and stops at
    /// the first ONVIF answer. Cancelling <paramref name="cancellation"/> throws; a refused address
    /// (<see cref="CameraAddressRefusedException"/>) is thrown as it comes.
    /// </summary>
    public static async Task<PortSearch> FindAsync(IReadOnlyList<Uri> candidates, OnvifPortCheck check, CancellationToken cancellation, int parallel = Parallel)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentOutOfRangeException.ThrowIfLessThan(parallel, 1);
        var answers = new PortAnswer?[candidates.Count];
        var stops = new CancellationTokenSource[candidates.Count];
        using var all = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        for (int index = 0; index < stops.Length; index++)
        {
            stops[index] = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
        }

        int next = -1;
        int found = int.MaxValue;
        var gate = new Lock();

        async Task WorkAsync()
        {
            while (true)
            {
                int index = Interlocked.Increment(ref next);
                if (index >= candidates.Count || index > Volatile.Read(ref found))
                {
                    return;
                }

                PortAnswer answer;
                try
                {
                    answer = await check(candidates[index], stops[index].Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && stops[index].IsCancellationRequested)
                {
                    if (all.IsCancellationRequested)
                    {
                        // Another port's check failed; its error is the one thrown.
                        return;
                    }

                    // A port after the one that answered: no longer wanted.
                    continue;
                }
                catch
                {
                    await all.CancelAsync().ConfigureAwait(false);
                    throw;
                }

                answers[index] = answer;
                if (answer.IsOnvif)
                {
                    lock (gate)
                    {
                        if (index < found)
                        {
                            found = index;
                            for (int later = index + 1; later < stops.Length; later++)
                            {
                                stops[later].Cancel();
                            }
                        }
                    }
                }
            }
        }

        try
        {
            Task[] workers = [.. Enumerable.Range(0, Math.Min(parallel, Math.Max(candidates.Count, 1))).Select(_ => Task.Run(WorkAsync, CancellationToken.None))];
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            foreach (CancellationTokenSource stop in stops)
            {
                stop.Dispose();
            }
        }

        cancellation.ThrowIfCancellationRequested();
        PortAnswer[] tried = [.. answers.OfType<PortAnswer>()];
        PortAnswer? onvif = tried.FirstOrDefault(answer => answer.IsOnvif);
        return new PortSearch(onvif, tried);
    }

    /// <summary>The candidates for a typed device service: the port given, or the <see cref="Known"/> ports.</summary>
    public static IReadOnlyList<Uri> Candidates(Uri typed, int? port) =>
        port is { } given ? [On(typed, given, SchemeFor(given))] : [.. Known.Select(known => On(typed, known.Port, known.Scheme))];

    /// <summary>
    /// What a reply says about the port: <see cref="PortAnswerKind.Onvif"/> for a SOAP envelope
    /// that is not a fault (a camera's clock answer), a login refusal for a SOAP fault about the
    /// login, and otherwise what it looks like.
    /// </summary>
    public static (PortAnswerKind Kind, int? Status) Classify(int status, string? mediaType, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (OnvifMessages.ParseFaultParts(body) is (var reason, var code))
        {
            return OnvifMessages.IsAuthorizationFault(reason, code) ? (PortAnswerKind.OnvifLoginRefused, null) : (PortAnswerKind.SoapFault, null);
        }

        if (status is >= 200 and < 300 && OnvifMessages.IsClockAnswer(body))
        {
            return (PortAnswerKind.Onvif, null);
        }

        if (status == 401)
        {
            return (PortAnswerKind.LoginWall, null);
        }

        if (IsWebPage(mediaType, body))
        {
            return (PortAnswerKind.WebPage, null);
        }

        return status is >= 200 and < 300 ? (PortAnswerKind.NotOnvif, null) : (PortAnswerKind.HttpStatus, status);
    }

    private static bool IsWebPage(string? mediaType, string body)
    {
        if (mediaType is not null && (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        string start = body.TrimStart();
        return start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Says, in plain words, what each port answered: the ports that answered nothing together,
    /// then each port that answered something else, in the order tried. Names ports only, never the host.
    /// </summary>
    public static string Explain(IReadOnlyList<PortAnswer> tried)
    {
        ArgumentNullException.ThrowIfNull(tried);
        if (tried.Count == 0)
        {
            return "No port was tried.";
        }

        if (tried.All(answer => answer.Kind == PortAnswerKind.NoSuchName))
        {
            return "The name does not resolve on this server. Check it, or give the camera's IP address.";
        }

        var sentences = new List<string>();
        int[] silent = [.. tried.Where(answer => answer.Kind == PortAnswerKind.Nothing).Select(answer => answer.Port)];
        if (silent.Length > 0)
        {
            sentences.Add(silent.Length == 1
                ? $"Nothing answered on port {silent[0]}."
                : $"Nothing answered on {List(silent)} ({silent.Length} ports).");
        }

        foreach (PortAnswer answer in tried.Where(answer => answer.Kind != PortAnswerKind.Nothing))
        {
            sentences.Add(Words(answer));
        }

        return string.Join(" ", sentences);
    }

    /// <summary>One sentence about one port.</summary>
    public static string Words(PortAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        int port = answer.Port;
        return answer.Kind switch
        {
            PortAnswerKind.Onvif => $"Port {port} answers ONVIF.",
            PortAnswerKind.OnvifLoginRefused => $"Port {port} answers ONVIF but refused the login.",
            PortAnswerKind.LoginWall => $"Port {port} answers, but asks for a login before it says whether it is ONVIF.",
            PortAnswerKind.Nothing => $"Nothing answered on port {port}.",
            PortAnswerKind.WebPage => $"Port {port} answers, but not as ONVIF (a web page).",
            PortAnswerKind.HttpStatus => $"Port {port} answers, but not as ONVIF (HTTP {answer.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "error"}).",
            PortAnswerKind.SoapFault => $"Port {port} answers SOAP, but refused the ONVIF clock request.",
            PortAnswerKind.NotOnvif => $"Port {port} answers, but not as ONVIF.",
            PortAnswerKind.UntrustedCertificate when answer.Certificate is not null => $"Port {port} answers HTTPS with a certificate this server does not trust yet.",
            PortAnswerKind.UntrustedCertificate => $"Port {port} answers, but its HTTPS could not be opened.",
            PortAnswerKind.NoSuchName => "The name does not resolve on this server.",
            _ => $"Port {port} answers, but not as ONVIF.",
        };
    }

    /// <summary>"80, 8080 and 8000".</summary>
    private static string List(int[] ports)
    {
        string[] words = [.. ports.Select(port => port.ToString(CultureInfo.InvariantCulture))];
        return words.Length == 1 ? words[0] : $"{string.Join(", ", words[..^1])} and {words[^1]}";
    }

    /// <summary>The wire name of a kind, as the API and the web app spell it.</summary>
    public static string WireName(PortAnswerKind kind) => kind switch
    {
        PortAnswerKind.Onvif => "onvif",
        PortAnswerKind.OnvifLoginRefused => "onvifLoginRefused",
        PortAnswerKind.LoginWall => "loginWall",
        PortAnswerKind.Nothing => "nothing",
        PortAnswerKind.WebPage => "webPage",
        PortAnswerKind.HttpStatus => "httpStatus",
        PortAnswerKind.SoapFault => "soapFault",
        PortAnswerKind.UntrustedCertificate => "untrustedCertificate",
        PortAnswerKind.NoSuchName => "noSuchName",
        _ => "notOnvif",
    };
}
