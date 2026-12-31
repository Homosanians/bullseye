using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Faces;

/// <summary>What a merge of two people did.</summary>
public enum IdentityMergeOutcome
{
    /// <summary>The person was merged in and is gone.</summary>
    Merged,

    /// <summary>Either one is no person of this module (a merge done before, a made-up id, another module's identity): nothing changed.</summary>
    NotFound,

    /// <summary>A person was to be merged into themselves: nothing changed.</summary>
    Same,

    /// <summary>The delete of either one has begun and not finished: nothing changed.</summary>
    Pending,
}

/// <summary>
/// Merging one person of the faces module into another (the Immich way): duplicates happen, for one when a manager who sees
/// only the gate makes a second "Person A" with Add to list. The person merged in (B) goes; the one kept (A) keeps its id, name and
/// enrolment, and everything held for B becomes A's, in steps, each idempotent and found by B's id exactly (never by a pattern):
/// <list type="number">
/// <item><b>Person rows</b> (one transaction): A is on every list either was on, one row each; a cooldown on both keeps the later push, so A
/// is not pushed again too soon; B's reviewed matches become A's, A's own kept where both reviewed one sighting; B's members become A's.</item>
/// <item><b>Saved filters</b> that name B name A instead, once, so a "Person B" filter keeps finding them. A filter this release cannot
/// read is never rewritten.</item>
/// <item><b>Events</b>: face events that name or suggest B name or suggest A, with A's name, quietly (nothing notifies). Their lists, word
/// and confidence stay as recorded. Before the faces, so whoever is shown B through a face still is after a stop here.</item>
/// <item><b>Faces</b> (<c>logs.sqlite</c>): faces that named B name A.</item>
/// <item><b>Samples and person</b>, in one write (<see cref="FaceSampleStore.MergeInto"/>): B's samples become A's, each crop copied into
/// A's gallery folder first, so no file stays under B's id; A holds at most <see cref="FaceSampleStore.MostPerIdentity"/>, past it the
/// lowest quality go with their crops, as when a better sample replaces one; and B goes. What is left in B's gallery folder goes after,
/// never through a link, after the one audit row, written once: by the run whose write removed B. A run that finds B gone sweeps B's
/// folder again.</item>
/// </list>
/// The whole run holds the gate face decisions share (<see cref="FaceDecisionGate"/>): no face is named B while B's faces move, and a
/// decision after the merge finds B gone and names no one. B and B's samples go last, so a stop at any step leaves B there, still shown
/// through their pictures to whoever was allowed to merge them, and running the merge again finishes it and changes nothing a whole run
/// would not. Never changed: another person's rows (an id that only starts with B's
/// too), footage and events (none is added or removed), case clips, another module's rows, and the audit log (rows about B from before stay
/// as written, and read "a deleted person" once B is gone).
/// </summary>
/// <param name="moduleName">The module's name, as the audit row says it.</param>
/// <param name="eventParts">The source and kind of its face events.</param>
/// <param name="bus">Where a rewritten event is told, quietly, so open screens show A (no notice, e-mail or rule acts on it).</param>
/// <param name="deletion">The person deletes, whose pending ones are refused (a person being deleted is not merged).</param>
public sealed class IdentityMerge(string module, string moduleName, (string Source, string Kind) eventParts, ControlDatabase control,
    IdentityStore identities, FaceSampleStore samples, FaceSightingStore sightings, EventStore events, IEventBus? bus, IAuditLog audit, TimeProvider time,
    FaceDecisionGate? gate = null, IdentityDeletion? deletion = null)
{
    private readonly FaceDecisionGate _decisions = gate ?? new FaceDecisionGate();

    /// <summary>
    /// Merges <paramref name="fromId"/> (B) into <paramref name="intoId"/> (A): the class's steps. <paramref name="entry"/> makes the audit
    /// row of an action and a description that starts with a verb ("merged …"), for whoever asked. Nothing is written unless both are
    /// people of this module, two different ones, neither being deleted. A step that throws leaves B there; running it again finishes it.
    /// </summary>
    public IdentityMergeOutcome Merge(string intoId, string fromId, Func<string, string, AuditEntry> entry)
    {
        ArgumentNullException.ThrowIfNull(intoId);
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(entry);
        if (string.Equals(intoId, fromId, StringComparison.Ordinal))
        {
            return IdentityMergeOutcome.Same;
        }

        lock (_decisions.Lock)
        {
            if (Person(intoId) is not { } into || Person(fromId) is null)
            {
                // A run after B went (a stop between B's write and B's files): what is left in B's id folder goes, as after a delete.
                if (identities.Get(fromId) is null)
                {
                    samples.FinishMerge(fromId, []);
                }

                return IdentityMergeOutcome.NotFound;
            }

            if (deletion is not null && deletion.Pending().Any(id => id == intoId || id == fromId))
            {
                return IdentityMergeOutcome.Pending;
            }

            MovePersonRows(fromId, intoId);
            long now = time.GetUtcNow().ToUnixTimeMilliseconds();
            control.Write((connection, transaction) => FilterStore.RepointPerson(connection, transaction, fromId, intoId, now));

            // The events before the faces: a manager shown B only through a face (its search key) still finds B after a stop here.
            foreach (BoxEvent face in FaceEvents(fromId))
            {
                Rewrite(face, fromId, into);
            }

            sightings.Repoint(fromId, intoId, module);

            // Last, in one write: B's samples move (the best kept) and B goes; only the run whose write removed B audits, at once, before
            // B's files go, so a stop in the clean-up loses no row (a run after it sweeps B's folder).
            if (samples.MergeInto(fromId, intoId) is not { } files)
            {
                return IdentityMergeOutcome.NotFound;
            }

            // Both names leave the audit's cache: B is gone, and A's rows read again.
            identities.Forget(fromId);
            identities.Forget(intoId);

            audit.Write(entry(AuditActions.IdentityMerged, string.Create(CultureInfo.InvariantCulture,
                $"merged {Merged} into {AuditTargets.Placeholder} of {AuditTargets.Plain(moduleName)}: that person's samples (the best {FaceSampleStore.MostPerIdentity} kept), lists, reviews and sightings are theirs now, and filters of that person find them.")) with
            { Target = AuditTargets.Identity(intoId) });
            samples.FinishMerge(fromId, files);
            return IdentityMergeOutcome.Merged;
        }
    }

    /// <summary>What the audit row says for the person merged in, who is gone once it is read (no name or id kept).</summary>
    public const string Merged = "a merged person";

    private Identity? Person(string id) => identities.Get(id) is { Kind: "person" } person && person.Module == module ? person : null;

    /// <summary>B's list rows, cooldowns, reviewed matches and members become A's, in one transaction (the class's second step).</summary>
    private void MovePersonRows(string fromId, string intoId) => control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE OR IGNORE list_members SET identity_id = $into WHERE identity_id = $from AND module = $module;
            DELETE FROM list_members WHERE identity_id = $from AND module = $module;
            INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms, held)
                SELECT list_id, $into, camera_id, module, last_push_ms, held FROM list_cooldowns WHERE identity_id = $from AND module = $module AND true
                ON CONFLICT (list_id, identity_id, camera_id) DO UPDATE SET last_push_ms = max(last_push_ms, excluded.last_push_ms), held = max(held, excluded.held);
            DELETE FROM list_cooldowns WHERE identity_id = $from AND module = $module;
            UPDATE OR IGNORE faces_verdicts SET identity_id = $into WHERE identity_id = $from;
            DELETE FROM faces_verdicts WHERE identity_id = $from;
            UPDATE identity_members SET identity_id = $into WHERE identity_id = $from AND module = $module;
            """;
        command.Parameters.AddWithValue("$from", fromId);
        command.Parameters.AddWithValue("$into", intoId);
        command.Parameters.AddWithValue("$module", module);
        return command.ExecuteNonQuery();
    });

    /// <summary>The face events (only this module's kind) that name or suggest B.</summary>
    private List<BoxEvent> FaceEvents(string fromId)
    {
        var found = new List<BoxEvent>();
        foreach (FaceSightingStore.ClaimRow claim in sightings.Claiming(fromId, eventParts.Source, eventParts.Kind, FaceIngest.IdentityData,
            FaceIngest.SuggestionData, EnrichmentIngest.ObjectData))
        {
            if (events.Find(claim.EventId) is { } face && face.Source == eventParts.Source && face.Kind == eventParts.Kind)
            {
                found.Add(face);
            }
        }

        return found;
    }

    /// <summary>A face event naming or suggesting B, as A's: its claim and its lists' people; unchanged when it already is.</summary>
    private void Rewrite(BoxEvent face, string fromId, Identity into)
    {
        var data = face.Data.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        if (data.TryGetValue(FaceIngest.IdentityData, out string? named) && named == fromId)
        {
            data[FaceIngest.IdentityData] = into.Id;
            if (into.Name is { } name)
            {
                data[FaceIngest.NameData] = name;
            }
            else
            {
                data.Remove(FaceIngest.NameData);
            }
        }

        if (data.TryGetValue(FaceIngest.SuggestionData, out string? suggested) && Parse(suggested) is JsonObject suggestion
            && suggestion["identityId"] is JsonValue id && id.TryGetValue(out string? who) && who == fromId)
        {
            suggestion["identityId"] = into.Id;
            suggestion["name"] = into.Name;
            data[FaceIngest.SuggestionData] = suggestion.ToJsonString();
        }

        if (data.TryGetValue(EnrichmentIngest.ListIdentitiesData, out string? listed) && Lists(listed) is { } lists && lists.ContainsValue(fromId))
        {
            data[EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(lists.ToDictionary(pair => pair.Key,
                pair => pair.Value == fromId ? into.Id : pair.Value, StringComparer.Ordinal));
        }

        if (data.Count == face.Data.Count && data.All(pair => face.Data.TryGetValue(pair.Key, out string? held) && held == pair.Value))
        {
            return;
        }

        // Written by the store, which throws when the write fails: B is never removed while an event still names them.
        BoxEvent revised = face with { Data = data };
        events.Update(revised, past: true);
        bus?.Publish(new EventChange(revised, EventPhase.Updated) { Quiet = true });
    }

    private static JsonNode? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, string>? Lists(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
