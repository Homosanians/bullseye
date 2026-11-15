using System.Globalization;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A zone the migration simplified: its camera, its name, and how many corners it had.</summary>
public sealed record SimplifiedZone(string CameraId, string ZoneId, string Name, int Corners);

/// <summary>
/// The  limit of 24 points a zone or mask (was 32), for the zones drawn before it: at each start, any zone of more than 24
/// points is simplified to 24, keeping its shape as closely as it can (<see cref="ZoneRules.Simplify"/>), all in one transaction, and
/// each is written to the audit log, so the admins are told which. It finds nothing to do once every zone is within the limit, so it
/// needs no mark that it ran. A failure leaves every zone as it was, read as before, for the next start to try again.
/// </summary>
public sealed class ZonePointsMigration(ControlDatabase database, ZoneStore zones, CameraStore cameras, TimeProvider time, ILogger logger, IAuditLog? audit = null)
    : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SimplifiedZone> simplified;
        try
        {
            simplified = Run();
        }
        catch (SqliteException error)
        {
            ControlLog.ZonePointsFailed(logger, error.GetType().Name);
            return Task.CompletedTask;
        }

        foreach (SimplifiedZone zone in simplified)
        {
            string camera = cameras.Find(zone.CameraId)?.Name ?? zone.CameraId;
            ControlLog.ZonePointsSimplified(logger, zone.CameraId, zone.ZoneId, zone.Corners);
            audit?.Write(new AuditEntry(AuditActions.SettingsChanged, "done", "system", null, null, zone.CameraId, zone.Name,
                string.Create(CultureInfo.InvariantCulture,
                    $"The zone {zone.Name} of {camera} had {zone.Corners} corners, more than a zone may have now; it was simplified to {ZoneRules.MaxPoints}, keeping its shape as closely as it could."),
                null));
        }

        foreach (string camera in simplified.Select(zone => zone.CameraId).Distinct(StringComparer.Ordinal))
        {
            zones.Announce(camera);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Simplifies every zone of more than 24 points; the zones it simplified, none when there were none.</summary>
    /// <exception cref="SqliteException">Nothing was written.</exception>
    public IReadOnlyList<SimplifiedZone> Run()
    {
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        return database.Write((connection, transaction) =>
        {
            var simplified = new List<SimplifiedZone>();
            foreach ((string camera, Zone zone) in ZoneStore.All(connection, transaction))
            {
                if (zone.Points.Count > ZoneRules.MaxPoints)
                {
                    ZoneStore.SetPoints(connection, transaction, zone.Id, ZoneRules.Simplify(zone.Points), now);
                    simplified.Add(new SimplifiedZone(camera, zone.Id, zone.Name, zone.Points.Count));
                }
            }

            return (IReadOnlyList<SimplifiedZone>)simplified;
        });
    }
}
