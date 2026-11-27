using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>Deleting one person of the faces module end to end (1h D11, Task 16). Red: not built yet.</summary>
public sealed class IdentityDeletion(string module, string moduleName, (string Source, string Kind) eventParts, ControlDatabase control,
    IdentityStore identities, FaceSampleStore samples, FaceSightingStore sightings, EventStore events, OpenEvents? open, IAuditLog audit, TimeProvider time)
{
    /// <summary>The key a face event of a deleted person's sighting carries instead of its claim.</summary>
    public const string DeletedData = "deletedIdentity";

    /// <summary>The name the audit log gives a delete finished at start.</summary>
    public const string SystemActor = "Bullseye";

    private readonly object _unused = (module, moduleName, eventParts, control, identities, samples, sightings, events, open!, audit, time);

    public bool HasData(string identityId) => throw new NotImplementedException();

    public IReadOnlyList<string?> Cameras(string identityId) => throw new NotImplementedException();

    public bool Delete(string identityId, Func<string, string, AuditEntry> entry) => throw new NotImplementedException();

    public IReadOnlyList<string> Pending() => throw new NotImplementedException();

    public int Resume() => throw new NotImplementedException();
}

/// <summary>Finishes at start every person's delete a stop left unfinished. Red: not built yet.</summary>
public sealed class IdentityDeletionResume(IdentityDeletion deletion, ILoggerFactory loggers) : IHostedService
{
    private readonly object _unused = (deletion, loggers);

    public Task StartAsync(CancellationToken cancellationToken) => throw new NotImplementedException();

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
