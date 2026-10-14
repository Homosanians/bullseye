using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>The setting layers as they are stored, in one snapshot, and what could not be read of them.</summary>
/// <param name="Global">The global layer; empty when none is stored.</param>
/// <param name="Cameras">The overrides of every camera that has any, by camera id.</param>
/// <param name="Unreadable">
/// What a stored row holds that the codec could not read (a key from nowhere, a value of the wrong
/// kind, text that is not JSON), by camera id or null for the global layer. The rest of the row is served.
/// A row like that is only made by hand or by damage, since every save is checked first.
/// </param>
public sealed record StoredSettings(
    SettingsLayer Global,
    IReadOnlyDictionary<string, SettingsLayer> Cameras,
    IReadOnlyList<InstallationProblem> Unreadable)
{
    /// <summary>The settings of anything that is not a camera of its own (the storage limits, for one) and of a camera without overrides.</summary>
    public ResolvedSettings ResolveGlobal() => SettingsResolver.Resolve(BuiltInDefaults.Settings, Global);

    /// <summary>One camera's settings with the defaults, the global layer and its own overrides applied, and where each value came from.</summary>
    public ResolvedSettings Resolve(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return SettingsResolver.Resolve(BuiltInDefaults.Settings, Global, Cameras.GetValueOrDefault(cameraId));
    }
}

/// <summary>A setting that differs after a save, for the camera it is about or for the global layer (null).</summary>
public sealed record InstallationChange(string? CameraId, SettingChange Change);

/// <summary>
/// What a save came to.
/// </summary>
/// <param name="Problems">
/// Every reason the save was refused, with the path and, where it concerns a camera, its id. Empty
/// when the layer was saved (or was stored already). A refused save changed nothing.
/// </param>
/// <param name="ConfigVersion">
/// The configuration version the save took, or null when it took none: it was refused, or it changed
/// nothing the recorder must hear.
/// </param>
/// <param name="Changes">What the save changed in the resolved settings, with whether it restarts a session. Empty when nothing changed.</param>
/// <param name="Layer">The layer as it is stored afterwards; as it was when the save was refused.</param>
public sealed record SettingsSaveResult(
    IReadOnlyList<InstallationProblem> Problems,
    long? ConfigVersion,
    IReadOnlyList<InstallationChange> Changes,
    SettingsLayer Layer)
{
    public bool IsSaved => Problems.Count == 0;
}

/// <summary>
/// The stored setting layers: the global one and one per camera that has overrides. A layer is kept
/// as the JSON <see cref="SettingsCodec"/> writes, so that the same layer is the same text.
/// <para>
/// Saving. A layer is checked before it is stored: on its own (<see cref="SettingsValidator.Validate(SettingsLayer?, SettingLayer, IReadOnlyCollection{string}?)"/>)
/// and then in the installation it joins, because a change to the global layer can make a camera's
/// resolved settings invalid (<see cref="SettingsValidator.ValidateInstallation"/>), with this release's
/// own rule: <c>events_only</c> needs events, which are Phase 2 (decision D24). A save that fails
/// changes nothing and returns every problem. The problems that count are those of the layer being
/// saved and those the save would add anywhere; a layer that was wrong before (made by hand, say) does
/// not stop a save elsewhere.
/// </para>
/// <para>
/// A save that changes what is stored and what the recorder must hear (the resolved settings of the
/// global layer or of the camera differ) takes the next configuration version in the same transaction
/// as the row. One that changes the stored layer but not the resolved settings stores it and takes no
/// version. One that changes nothing writes nothing: every commit waits for the disk.
/// </para>
/// <para>
/// Every change is read, checked and written in one transaction under the database's writer lock,
/// so two saves at once cannot undo each other. Settings hold no secrets, and nothing is stored
/// sealed; the free text a setting can hold (a jurisdiction, a log rule's attribute, a counted
/// event's kind) is not for passwords.
/// </para>
/// </summary>
public sealed class SettingsStore(ControlDatabase database, TimeProvider time)
{
    public const string GlobalScope = "global";

    /// <summary>
    /// The scope a camera's layer is stored under is this followed by the camera's id.
    /// <see cref="CameraStore.Delete"/> removes the row by the same prefix.
    /// </summary>
    public const string CameraScopePrefix = "camera:";

    private static readonly Meter Meter = new("Bullseye.Control");

    private static readonly Counter<long> Saves = Meter.CreateCounter<long>(
        "bullseye.control.settings.saves",
        "{save}",
        "Setting saves by outcome: refused, unchanged, stored (kept, nothing for the recorder to hear) or pushed (took a configuration version).");

    public SettingsLayer Global() => Snapshot().Global;

    public SettingsLayer Camera(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return Snapshot().Cameras.GetValueOrDefault(cameraId, SettingsLayer.Empty);
    }

    /// <summary>The override layer of every camera that has one, by camera id.</summary>
    public IReadOnlyDictionary<string, SettingsLayer> Cameras() => Snapshot().Cameras;

    /// <summary>One camera's settings with where each value came from.</summary>
    public ResolvedSettings Resolve(string cameraId) => Snapshot().Resolve(cameraId);

    /// <summary>The global layer's settings with where each value came from.</summary>
    public ResolvedSettings ResolveGlobal() => Snapshot().ResolveGlobal();

    /// <summary>Every stored layer, read in one statement so that a save cannot fall between two of them.</summary>
    public StoredSettings Snapshot()
    {
        using SqliteConnection connection = database.Connect();
        return ReadAll(connection, null);
    }

    /// <summary>Saves the global layer whole.</summary>
    public SettingsSaveResult SaveGlobal(SettingsLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return Save(null, (_, _) => layer);
    }

    /// <summary>Saves a camera's overrides whole. An empty layer removes the row: the camera then inherits everything.</summary>
    public SettingsSaveResult SaveCamera(string cameraId, SettingsLayer layer)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(layer);
        return Save(cameraId, (_, _) => layer);
    }

    /// <summary>
    /// Changes the global layer as a PATCH would (see <see cref="SettingsCodec.Apply"/>), on the layer as
    /// it is stored at that moment, then saves it. <paramref name="inherit"/> lists settings to take
    /// out of the layer altogether.
    /// </summary>
    public SettingsSaveResult UpdateGlobal(IReadOnlyDictionary<string, JsonElement> changes, IReadOnlyCollection<string>? inherit = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return Save(null, (current, problems) => Change(current, changes, inherit, problems));
    }

    /// <summary>Changes a camera's overrides like <see cref="UpdateGlobal"/>.</summary>
    public SettingsSaveResult UpdateCamera(string cameraId, IReadOnlyDictionary<string, JsonElement> changes, IReadOnlyCollection<string>? inherit = null)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(changes);
        return Save(cameraId, (current, problems) => Change(current, changes, inherit, problems));
    }

    private static SettingsLayer Change(
        SettingsLayer current,
        IReadOnlyDictionary<string, JsonElement> changes,
        IReadOnlyCollection<string>? inherit,
        ICollection<SettingProblem> problems)
    {
        SettingsLayer layer = SettingsCodec.Apply(current, changes, problems);
        foreach (string path in inherit ?? [])
        {
            if (SettingsCodec.Paths.Contains(path, StringComparer.Ordinal))
            {
                layer = SettingsCodec.Inherit(layer, path);
            }
            else
            {
                problems.Add(new SettingProblem(path, $"{path} is not a setting."));
            }
        }

        return layer;
    }

    private SettingsSaveResult Save(string? cameraId, Func<SettingsLayer, ICollection<SettingProblem>, SettingsLayer> make)
    {
        (SettingsSaveResult result, string outcome) = database.Write((connection, transaction) =>
        {
            StoredSettings before = ReadAll(connection, transaction);
            SettingsLayer current = cameraId is null ? before.Global : before.Cameras.GetValueOrDefault(cameraId, SettingsLayer.Empty);
            if (cameraId is not null && !CameraExists(connection, transaction, cameraId))
            {
                return Refused(current, [new InstallationProblem(cameraId, new SettingProblem(string.Empty, $"There is no camera '{cameraId}'."))]);
            }

            var own = new List<SettingProblem>();
            SettingsLayer next = make(current, own);
            if (own.Count > 0)
            {
                return Refused(current, [.. own.Select(problem => new InstallationProblem(cameraId, problem))]);
            }

            StoredSettings after = With(before, cameraId, next);
            List<InstallationProblem> problems = Check(before, after, cameraId, next);
            if (problems.Count > 0)
            {
                return Refused(current, problems);
            }

            string json = SettingsCodec.ToJson(next);
            if (json == SettingsCodec.ToJson(current))
            {
                return (new SettingsSaveResult([], null, [], current), "unchanged");
            }

            Write(connection, transaction, cameraId is null ? GlobalScope : CameraScopePrefix + cameraId, json);
            List<InstallationChange> changes = Compare(before, after, cameraId);
            if (changes.Count == 0)
            {
                return (new SettingsSaveResult([], null, [], next), "stored");
            }

            long version = database.NextConfigVersion(connection, transaction);
            return (new SettingsSaveResult([], version, changes, next), "pushed");
        });

        Saves.Add(
            1,
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("camera", cameraId));
        return result;
    }

    private static (SettingsSaveResult, string) Refused(SettingsLayer current, IReadOnlyList<InstallationProblem> problems) =>
        (new SettingsSaveResult(problems, null, [], current), "refused");

    private static StoredSettings With(StoredSettings stored, string? cameraId, SettingsLayer layer)
    {
        if (cameraId is null)
        {
            return stored with { Global = layer };
        }

        var cameras = new Dictionary<string, SettingsLayer>(stored.Cameras, StringComparer.Ordinal) { [cameraId] = layer };
        return stored with { Cameras = cameras };
    }

    /// <summary>
    /// The problems that stop a save: every problem of the layer being saved, and every problem anywhere
    /// that the save adds. The same checks as <see cref="SettingsValidator.ValidateInstallation"/> on the
    /// installation as it would be, plus the rules of this release.
    /// </summary>
    private static List<InstallationProblem> Check(StoredSettings before, StoredSettings after, string? cameraId, SettingsLayer next)
    {
        static (string?, string, string) Key(InstallationProblem problem) => (problem.CameraId, problem.Problem.Path, problem.Problem.Message);

        HashSet<(string?, string, string)> existing =
        [
            .. SettingsValidator.ValidateInstallation(BuiltInDefaults.Settings, before.Global, before.Cameras).Select(Key),
        ];
        List<InstallationProblem> problems =
        [
            .. SettingsValidator.ValidateInstallation(BuiltInDefaults.Settings, after.Global, after.Cameras)
                .Where(problem => problem.CameraId == cameraId || !existing.Contains(Key(problem))),
        ];

        if (next.Mode == RecordingMode.EventsOnly)
        {
            problems.Add(new InstallationProblem(
                cameraId,
                new SettingProblem(SettingPaths.Mode, "Events only needs events, which come with a later release; use always or never.")));
        }

        return problems;
    }

    /// <summary>
    /// What the save changes in what the recorder is given: the resolved settings of the global layer and
    /// of every camera that has a layer, before and after. A camera without a layer is what the global
    /// layer says, so it is not listed on its own.
    /// </summary>
    private static List<InstallationChange> Compare(StoredSettings before, StoredSettings after, string? cameraId)
    {
        var changes = new List<InstallationChange>();
        if (cameraId is null)
        {
            Add(null, before.ResolveGlobal(), after.ResolveGlobal());
            foreach (string id in before.Cameras.Keys.Union(after.Cameras.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                Add(id, before.Resolve(id), after.Resolve(id));
            }
        }
        else
        {
            Add(cameraId, before.Resolve(cameraId), after.Resolve(cameraId));
        }

        return changes;

        void Add(string? id, ResolvedSettings was, ResolvedSettings now) =>
            changes.AddRange(SettingsComparison.Compare(was.Settings, now.Settings).Select(change => new InstallationChange(id, change)));
    }

    private static bool CameraExists(SqliteConnection connection, SqliteTransaction transaction, string cameraId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM cameras WHERE id = $id;";
        command.Parameters.AddWithValue("$id", cameraId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Stores the layer's JSON under the scope; the empty layer is no row.</summary>
    private void Write(SqliteConnection connection, SqliteTransaction transaction, string scope, string json)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$scope", scope);
        if (json == "{}")
        {
            command.CommandText = "DELETE FROM settings WHERE scope = $scope;";
        }
        else
        {
            command.CommandText = """
                INSERT INTO settings (scope, json, updated_ms) VALUES ($scope, $json, $now)
                ON CONFLICT (scope) DO UPDATE SET json = excluded.json, updated_ms = excluded.updated_ms;
                """;
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        }

        command.ExecuteNonQuery();
    }

    private static StoredSettings ReadAll(SqliteConnection connection, SqliteTransaction? transaction)
    {
        SettingsLayer global = SettingsLayer.Empty;
        var cameras = new Dictionary<string, SettingsLayer>(StringComparer.Ordinal);
        var unreadable = new List<InstallationProblem>();

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;

        // Not LIKE: that ignores case, and a scope is exactly "global" or "camera:" and an id.
        command.CommandText = "SELECT scope, json FROM settings WHERE scope = $global OR substr(scope, 1, $length) = $prefix ORDER BY scope;";
        command.Parameters.AddWithValue("$global", GlobalScope);
        command.Parameters.AddWithValue("$length", CameraScopePrefix.Length);
        command.Parameters.AddWithValue("$prefix", CameraScopePrefix);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string scope = reader.GetString(0);
            string? cameraId = scope == GlobalScope ? null : scope[CameraScopePrefix.Length..];
            var problems = new List<SettingProblem>();
            SettingsLayer layer = SettingsCodec.Parse(reader.GetString(1), problems);
            unreadable.AddRange(problems.Select(problem => new InstallationProblem(cameraId, problem)));
            if (cameraId is null)
            {
                global = layer;
            }
            else if (layer != SettingsLayer.Empty)
            {
                cameras[cameraId] = layer;
            }
        }

        return new StoredSettings(global, cameras, unreadable);
    }
}
