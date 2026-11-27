using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// Deleting one person of the faces module, end to end (1h D11, Task 16). It spans both databases, so it goes in steps, each idempotent,
/// recorded in <c>faces_identity_deletions</c> so a stop between them is finished at start (<see cref="IdentityDeletionResume"/>):
/// <list type="number">
/// <item>The row is written and <c>identity_delete_started</c> audited, once, before anything goes.</item>
/// <item><b>Sightings</b> (<c>logs.sqlite</c>): every face row, vector and crop file of this module on the tracks a face named them on
/// (the search key), the tracks whose face event names or suggests them (a suggestion has no search key), and the tracks a sample of
/// theirs came from while no face there named anyone (so the person is never grouped again among unknown faces or matched from old
/// vectors).</item>
/// <item><b>Events</b>: those tracks' face events are rewritten to <see cref="DeletedData"/> with no claim and no crop, quietly (nothing
/// notifies). The events stay: that a face was seen is recorded.</item>
/// <item><b>Person</b> (<c>control.sqlite</c>): their samples with their files and gallery folder, then the identity with its members,
/// list rows, cooldowns and reviewed matches (<see cref="FaceSampleStore.DeleteIdentity"/>). The person goes last, so they stay findable
/// by id until the end.</item>
/// <item>Under the gate face decisions share (<see cref="FaceDecisionGate"/>), the person goes, then one more pass over what a decision
/// named or claimed meanwhile from a gallery read before; a decision after it finds the person gone and names no one.</item>
/// <item>The logs are emptied, so no replaced page keeps a name or a vector. While a reader keeps one busy the delete stays pending with
/// no end row; on a request it is tried once, never waited on, and <see cref="IdentityDeletionResume"/> tries again every minute.</item>
/// <item><c>identity_deleted</c> is audited, once (the step moves to done in one write), then the row goes.</item>
/// </list>
/// Everything is found by the person's id, exactly: never by a pattern, a path or a time. Never deleted: another person's samples, faces,
/// reviews and list rows (a track named by someone else keeps its faces even when this person has a sample from it); the objects and
/// every event; footage and case clips; another module's rows on the same tracks; the audit log.
/// </summary>
/// <param name="module">The faces module's id.</param>
/// <param name="moduleName">Its name, as the audit rows say it.</param>
/// <param name="eventParts">The source and kind of its face events.</param>
/// <param name="bus">Where a rewritten event is told, quietly, so open screens drop the name (no notice, e-mail or rule acts on it).</param>
public sealed class IdentityDeletion(string module, string moduleName, (string Source, string Kind) eventParts, ControlDatabase control,
    IdentityStore identities, FaceSampleStore samples, FaceSightingStore sightings, EventStore events, IEventBus? bus, IAuditLog audit, TimeProvider time,
    FaceDecisionGate? gate = null)
{
    /// <summary>The key a face event of a deleted person's sighting carries instead of its claim.</summary>
    public const string DeletedData = "deletedIdentity";

    /// <summary>The name the audit log gives a delete finished at start.</summary>
    public const string SystemActor = "Bullseye";

    /// <summary>The face event's keys that claim someone or point at a face: none survives a person's delete.</summary>
    private static readonly string[] ClaimKeys =
    [
        FaceIngest.IdentityData, FaceIngest.NameData, FaceIngest.MethodData, FaceIngest.WordData, FaceIngest.SuggestionData, FaceIngest.UnknownData,
        EnrichmentIngest.ConfidenceData, EnrichmentIngest.EnrichmentData, EnrichmentIngest.ListIdentitiesData, EnrichmentIngest.ListsQuietData,
        EnrichmentIngest.UncalibratedData,
    ];

    private const string SightingsStep = "sightings", EventsStep = "events", PersonStep = "person", DoneStep = "done";

    private readonly Lock _gate = new();
    private readonly FaceDecisionGate _decisions = gate ?? new FaceDecisionGate();
    private volatile bool _controlLogBusy;

    /// <summary>
    /// Whether anything of a person of this module is left: the person, an unfinished delete of theirs, or what a stop left of one (a face
    /// still naming the id, an event still claiming them). Never for another module's identity or kind.
    /// </summary>
    public bool HasData(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        if (identities.Get(identityId) is { } identity)
        {
            return IsPerson(identity);
        }

        return Pending().Contains(identityId, StringComparer.Ordinal)
            || sightings.NamingObjects(identityId, module).Count > 0
            || Claims(identityId).Count > 0;
    }

    /// <summary>
    /// Every camera the person's data is on: their samples' (null for a sample of no known camera, such as an upload) and their
    /// sightings'. Deleting the person needs faces manage on each (a null one: every camera).
    /// </summary>
    public IReadOnlyList<string?> Cameras(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        IReadOnlyList<FaceSightingStore.ClaimRow> claims = Claims(identityId);
        var cameras = new List<string?>();
        foreach (string? camera in samples.Samples(identityId).Select(sample => sample.CameraId)
            .Concat(sightings.CamerasOf(Sightings(identityId, claims))).Concat(claims.Select(claim => claim.CameraId)))
        {
            if (!cameras.Contains(camera))
            {
                cameras.Add(camera);
            }
        }

        return cameras;
    }

    /// <summary>
    /// Deletes a person of this module and everything held for them (the class's steps). <paramref name="entry"/> makes the audit row of
    /// an action and a description that starts with a verb ("started deleting …"), for whoever asked. False when nothing of such a person
    /// was left, and always for another module's identity or kind: nothing is written then. A step that throws leaves the delete pending;
    /// trying again, or the next start, finishes it.
    /// </summary>
    public bool Delete(string identityId, Func<string, string, AuditEntry> entry)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            if (identities.Get(identityId) is { } identity && !IsPerson(identity))
            {
                return false;
            }

            if (!HasData(identityId))
            {
                return false;
            }

            string shown = Shown(identityId);
            if (Begin(identityId))
            {
                audit.Write(entry(AuditActions.IdentityDeleteStarted, string.Create(CultureInfo.InvariantCulture,
                    $"started deleting {shown} of {moduleName}: their samples, their lists' entries, their reviews and the faces of every sighting that named or suggested them.")));
            }

            // On the request's thread the logs are tried once, never waited on: a busy log leaves the end to the background finish.
            Run(identityId, shown, entry, patient: false);
            return true;
        }
    }

    /// <summary>The people whose delete has begun and not finished, oldest first.</summary>
    public IReadOnlyList<string> Pending() => control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT identity_id FROM faces_identity_deletions ORDER BY started_ms, identity_id;";
        var ids = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    });

    /// <summary>Finishes one pending delete, as the system, off a request: true when it finished, false when it was not pending or its logs are still busy.</summary>
    public bool Resume(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        lock (_gate)
        {
            if (!Pending().Contains(identityId, StringComparer.Ordinal))
            {
                return false;
            }

            return Run(identityId, Shown(identityId), System, patient: true);
        }
    }

    /// <summary>Finishes every pending delete, as the system; returns how many finished. The first that throws stops the rest.</summary>
    public int Resume()
    {
        int finished = Pending().Count(Resume);
        CheckpointControl();
        return finished;
    }

    /// <summary>Empties the control database's log when a finished delete could not (its row's old page); off a request.</summary>
    public void CheckpointControl()
    {
        if (_controlLogBusy)
        {
            _controlLogBusy = !WalCheckpoint.Truncate(control.Connect);
        }
    }

    private static AuditEntry System(string action, string description) =>
        new(action, "done", "system", null, SystemActor, null, null, $"{SystemActor} {description}", null);

    /// <returns>True when the delete finished; false when a log was busy, so it stays pending for the background finish.</returns>
    private bool Run(string identityId, string shown, Func<string, string, AuditEntry> entry, bool patient)
    {
        // Found before anything goes: the sample-source tracks are read from the samples, which go in the last step.
        IReadOnlyList<FaceSightingStore.ClaimRow> claims = Claims(identityId);
        IReadOnlyCollection<string> tracks = Sightings(identityId, claims);
        sightings.DeleteObjects(tracks, module);
        Step(identityId, EventsStep);
        RewriteAll(FaceEvents(claims, tracks));
        Step(identityId, PersonStep);

        // Under the gate face decisions share (FaceDecisionGate): the person goes, then one more pass over what a decision named or
        // claimed meanwhile from a gallery read before (both steps idempotent). A decision after this finds the person gone.
        lock (_decisions.Lock)
        {
            samples.DeleteIdentity(identityId);
            IReadOnlyList<FaceSightingStore.ClaimRow> late = Claims(identityId);
            HashSet<string> again = [.. sightings.NamingObjects(identityId, module), .. late.Select(claim => claim.ObjectId).OfType<string>()];
            sightings.DeleteObjects(again, module);
            RewriteAll(FaceEvents(late, again));
        }

        // The old pages of the rewritten events leave the logs' file too (secure_delete zeroes freed pages). While a reader keeps the log
        // busy the delete is not finished: it stays pending, with no end row, and the background finish tries again.
        if (!sightings.Checkpoint(patient))
        {
            return false;
        }

        // The end row is written before the delete's row goes, once: the step moves to done in one write, and only that write audits.
        if (Done(identityId))
        {
            audit.Write(entry(AuditActions.IdentityDeleted, string.Create(CultureInfo.InvariantCulture,
                $"deleted {shown} of {moduleName}, with their samples, their lists' entries, their reviews and the faces of every sighting that named or suggested them; the events stay, as a deleted person's.")));
        }

        Finish(identityId);
        if (!(patient ? WalCheckpoint.Truncate(control.Connect) : WalCheckpoint.TryOnce(control.Connect)))
        {
            _controlLogBusy = true;
        }

        return true;
    }

    private void RewriteAll(List<BoxEvent> faces)
    {
        foreach (BoxEvent face in faces)
        {
            Rewrite(face);
        }
    }

    /// <summary>The tracks whose faces go: named by the person, claimed by a face event, or a sample's source that named no one.</summary>
    private HashSet<string> Sightings(string identityId, IReadOnlyList<FaceSightingStore.ClaimRow> claims)
    {
        var tracks = new HashSet<string>(sightings.NamingObjects(identityId, module), StringComparer.Ordinal);
        tracks.UnionWith(claims.Select(claim => claim.ObjectId).OfType<string>());
        foreach (string source in samples.Samples(identityId).Select(sample => sample.SourceObjectId).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            // A track that named someone, or whose event names or suggests someone, is that person's sighting: it stays.
            if (tracks.Contains(source) || sightings.IsNamed(source, module)
                || events.Find(EnrichmentIngest.EventIdOf(module, source)) is { } held && Claimed(held))
            {
                continue;
            }

            tracks.Add(source);
        }

        return tracks;
    }

    /// <summary>The face events to rewrite: those claiming the person, and those of their tracks (only this module's kind).</summary>
    private List<BoxEvent> FaceEvents(IReadOnlyList<FaceSightingStore.ClaimRow> claims, IReadOnlyCollection<string> tracks)
    {
        var found = new Dictionary<string, BoxEvent>(StringComparer.Ordinal);
        foreach (string id in claims.Select(claim => claim.EventId).Concat(tracks.Select(track => EnrichmentIngest.EventIdOf(module, track))))
        {
            if (!found.ContainsKey(id) && events.Find(id) is { } face && face.Source == eventParts.Source && face.Kind == eventParts.Kind)
            {
                found[id] = face;
            }
        }

        return [.. found.Values];
    }

    private IReadOnlyList<FaceSightingStore.ClaimRow> Claims(string identityId) => sightings.Claiming(identityId, eventParts.Source, eventParts.Kind,
        FaceIngest.IdentityData, FaceIngest.SuggestionData, EnrichmentIngest.ObjectData);

    /// <summary>Whether a face event names or suggests anyone.</summary>
    private static bool Claimed(BoxEvent face) => face.Data.ContainsKey(FaceIngest.IdentityData) || face.Data.ContainsKey(FaceIngest.SuggestionData);

    /// <summary>A face event as a deleted person's sighting: its claim and its crop gone, on no list. Unchanged when it already is.</summary>
    private void Rewrite(BoxEvent face)
    {
        var data = face.Data.Where(pair => !ClaimKeys.Contains(pair.Key, StringComparer.Ordinal)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        data[EnrichmentIngest.ListsData] = "[]";
        data[DeletedData] = "true";
        if (data.Count == face.Data.Count && data.All(pair => face.Data.TryGetValue(pair.Key, out string? held) && held == pair.Value))
        {
            return;
        }

        // Written by the store, which throws when the write fails (OpenEvents.Revise would log and go on): a delete never finishes over
        // an event still naming the person. Then told quietly, so open screens drop the name and nothing notifies.
        BoxEvent revised = face with { Data = data };
        events.Update(revised);
        bus?.Publish(new EventChange(revised, EventPhase.Updated) { Quiet = true });
    }

    private bool IsPerson(Store.Identity identity) => identity.Module == module && identity.Kind == "person";

    /// <summary>A person as an audit row names them.</summary>
    private string Shown(string identityId) => identities.Get(identityId)?.Name is { Length: > 0 } named ? $"\"{named}\"" : "a person";

    /// <summary>Records the delete as begun; true when it was not already pending (so the start is audited once).</summary>
    private bool Begin(string identityId) => control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO faces_identity_deletions (identity_id, started_ms, step) VALUES ($identity, $now, $step)
            ON CONFLICT (identity_id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$identity", identityId);
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$step", SightingsStep);
        return command.ExecuteNonQuery() == 1;
    });

    private void Step(string identityId, string step) => control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // A delete done (its end row written) and stopped before its row went is never moved back, so its end is not audited twice.
        command.CommandText = "UPDATE faces_identity_deletions SET step = $step WHERE identity_id = $identity AND step <> $done;";
        command.Parameters.AddWithValue("$identity", identityId);
        command.Parameters.AddWithValue("$step", step);
        command.Parameters.AddWithValue("$done", DoneStep);
        return command.ExecuteNonQuery();
    });

    /// <summary>Marks the delete done; true for the one write that did, so the end row is written once, before the row goes.</summary>
    private bool Done(string identityId) => control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE faces_identity_deletions SET step = $done, done_ms = $now WHERE identity_id = $identity AND step <> $done;";
        command.Parameters.AddWithValue("$identity", identityId);
        command.Parameters.AddWithValue("$done", DoneStep);
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery() == 1;
    });

    /// <summary>Removes the delete's row, so no row names the person afterwards.</summary>
    private void Finish(string identityId) => control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM faces_identity_deletions WHERE identity_id = $identity;";
        command.Parameters.AddWithValue("$identity", identityId);
        return command.ExecuteNonQuery();
    });
}

/// <summary>
/// Finishes every person's delete that is still pending (1h D11): at start, in the host's start-up before the tier-2 enqueuer queues new
/// face jobs, a delete a stop cut short; then every <see cref="Every"/>, off any request, a delete whose logs a reader kept busy (PR 486
/// review), and a control log a finished delete could not empty. A delete that fails again stays pending for the next try; the host
/// starts all the same. Logs counts only.
/// </summary>
/// <param name="time">The clock of the later tries; without it only the start's.</param>
public sealed class IdentityDeletionResume(IdentityDeletion deletion, ILoggerFactory loggers, TimeProvider? time = null) : IHostedService, IDisposable
{
    /// <summary>How often a pending delete is tried again: soon enough that its end row follows within minutes. Not a setting.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.AiCategory);
    private ITimer? _timer;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Tick();
        _timer = time?.CreateTimer(_ => Tick(), null, Every, Every);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>How many tries a delete may stay pending on a busy log before it is said once (PR 486 re-review). Not a setting.</summary>
    public const int QuietTries = 10;

    /// <summary>What has been said of one pending delete: that it fails, and that its log stayed busy past <see cref="QuietTries"/>.</summary>
    private sealed class Said
    {
        public bool Failing { get; set; }

        public int Busy { get; set; }

        public bool Warned { get; set; }
    }

    private readonly Lock _ticking = new();
    private readonly Dictionary<string, Said> _said = new(StringComparer.Ordinal);
    private bool _readFailing;
    private bool _controlFailing;

    /// <summary>
    /// One try of every pending delete, never thrown (a timer thread must not throw). Each trouble is said once as it starts and once as it
    /// clears, never every minute: a failure by its type, a log busy past <see cref="QuietTries"/> tries as a warning. Counts only.
    /// </summary>
    internal void Tick()
    {
        lock (_ticking)
        {
            IReadOnlyList<string> pending;
            try
            {
                pending = deletion.Pending();
            }
#pragma warning disable CA1031 // Reading what is pending failed: said once, and the next try reads it again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                if (!_readFailing)
                {
                    _readFailing = true;
                    ControlLog.IdentityDeleteNotResumed(_logger, error.GetType().Name);
                }

                return;
            }

            if (_readFailing)
            {
                _readFailing = false;
                ControlLog.IdentityDeleteRecovered(_logger);
            }

            int finished = 0;
            foreach (string identityId in pending)
            {
                if (!_said.TryGetValue(identityId, out Said? said))
                {
                    said = new Said();
                    _said[identityId] = said;
                }

                try
                {
                    if (deletion.Resume(identityId))
                    {
                        finished++;
                        Clear(identityId, said);
                    }
                    else if (++said.Busy > QuietTries && !said.Warned)
                    {
                        said.Warned = true;
                        ControlLog.IdentityDeleteStillPending(_logger, said.Busy);
                    }
                }
#pragma warning disable CA1031 // A delete that cannot finish now must not stop the host: it stays pending and is tried again.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    if (!said.Failing)
                    {
                        said.Failing = true;
                        ControlLog.IdentityDeleteNotResumed(_logger, error.GetType().Name);
                    }
                }
            }

            // A delete finished elsewhere (asked again) is no longer pending: what was said of it clears too.
            foreach (string gone in _said.Keys.Except(pending, StringComparer.Ordinal).ToList())
            {
                Clear(gone, _said[gone]);
            }

            CheckpointControl();
            if (finished > 0)
            {
                ControlLog.IdentityDeletesResumed(_logger, finished);
            }
        }
    }

    private void Clear(string identityId, Said said)
    {
        if (said.Failing)
        {
            ControlLog.IdentityDeleteRecovered(_logger);
        }

        _said.Remove(identityId);
    }

    private void CheckpointControl()
    {
        try
        {
            deletion.CheckpointControl();
            _controlFailing = false;
        }
#pragma warning disable CA1031 // Emptying the control log failed: said once, tried again at the next tick.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (!_controlFailing)
            {
                _controlFailing = true;
                ControlLog.IdentityDeleteNotResumed(_logger, error.GetType().Name);
            }
        }
    }
}

