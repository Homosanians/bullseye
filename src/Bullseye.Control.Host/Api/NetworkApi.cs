using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Network;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The network page (decision D22, owner question Q14): what the box sees of its network, and a check
/// that it reaches the push services and the mail server. Read-only: the one thing the page changes,
/// <c>network.public_url</c>, goes through the settings API. Only an admin may ask.
/// </summary>
public static class NetworkApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("network", (ControlOptions options, SettingsStore settings) => Results.Ok(NetworkFacts.Read(options, settings)))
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
    }
}
