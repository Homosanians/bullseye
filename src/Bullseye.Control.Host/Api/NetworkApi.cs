using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Network;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The network page: what the box sees of its network, and a check
/// that it reaches the push services and the mail server. Read-only: the one thing the page changes,
/// <c>network.public_url</c>, goes through the settings API. Only an admin may ask.
/// </summary>
public static class NetworkApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("network", (ControlOptions options, SettingsStore settings, IServiceProvider services) => Results.Ok(NetworkFacts.Read(options, settings, services.GetService<ServingCertificate>())))
        .WithName("GetNetwork").WithTags("Network")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<NetworkFactsModel>();

        api.MapPost("network/check", async (ConnectivityCheck check, ILoggerFactory loggers, CancellationToken cancellation) =>
        {
            IReadOnlyList<CheckModel> checks = await check.RunAsync(cancellation).ConfigureAwait(false);
            int failed = checks.Count(c => !c.Ok);
            int total = checks.Count;
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.NetworkChecked(logger, failed, total);
            return Results.Ok(new NetworkChecksModel(checks));
        })
        .WithName("CheckNetwork").WithTags("Network")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<NetworkChecksModel>();

        // The server's local CA as DER, for a phone to install: a phone opens it outside the app, with no session, and it is a
        // public certificate (its key never leaves the key directory). Plain HTTP is sent to HTTPS like every route but a camera's
        // notification. 404 when the server serves the user's own certificate, or none (behind a proxy).
        api.MapGet("network/ca.crt", (HttpContext context) =>
        {
            if (LocalCa(context) is not { } authority)
            {
                return NoLocalCa();
            }

            // Inline, not attachment: iOS Safari then offers the configuration profile instead of saving the file to Files.
            context.Response.Headers.ContentDisposition = $"inline; filename=\"{CaFileName}\"";
            return Results.Bytes(authority.RawData, CaContentType);
        })
        .WithName("DownloadLocalCa").WithTags("Network")
        .AllowWithoutSession()
        .Produces(StatusCodes.Status200OK, contentType: CaContentType)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // The same certificate as text, open for the same reason: curl and most programs read a CA only so.
        api.MapGet("network/ca.pem", (HttpContext context) => LocalCa(context) is { } authority
            ? Results.File(Encoding.ASCII.GetBytes(authority.ExportCertificatePem() + "\n"), CaTextContentType, CaTextFileName)
            : NoLocalCa())
        .WithName("DownloadLocalCaAsText").WithTags("Network")
        .AllowWithoutSession()
        .Produces(StatusCodes.Status200OK, contentType: CaTextContentType)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static X509Certificate2? LocalCa(HttpContext context) => context.RequestServices.GetService<ServingCertificate>()?.Authority;

    private static IResult NoLocalCa() => Problems.Missing("The server's own certificate authority");

    /// <summary>The media type phones open as a CA certificate to install.</summary>
    public const string CaContentType = "application/x-x509-ca-cert";

    /// <summary>The name the CA is saved under.</summary>
    public const string CaFileName = "bullseye-ca.crt";

    /// <summary>The media type of the CA as text: a browser saves it and does not offer to install it.</summary>
    public const string CaTextContentType = "application/x-pem-file";

    /// <summary>The name the CA is saved under as text.</summary>
    public const string CaTextFileName = "bullseye-ca.pem";
}
