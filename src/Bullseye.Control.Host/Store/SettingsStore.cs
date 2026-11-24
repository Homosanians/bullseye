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
/// <param name="Revisions">
/// The revision of every stored row, by camera id; the global layer is under the empty string. A layer
/// with no row has revision 0. The number grows by one with every change of the row.
/// </param>
public sealed record StoredSettings(
    SettingsLayer Global,
    IReadOnlyDictionary<string, SettingsLayer> Cameras,
    IReadOnlyList<InstallationProblem> Unreadable,
    IReadOnlyDictionary<string, long> Revisions)
{
    /// <summary>The revision of the global layer (null) or of a camera's layer; 0 when nothing is stored.</summary>
    public long RevisionOf(string? cameraId) => Revisions.GetValueOrDefault(cameraId ?? string.Empty);

    /// <summary>The settings of anything that is not a camera of its own (the storage limits, for one) and of a camera without overrides.</summary>
    public ResolvedSettings ResolveGlobal() => SettingsResolver.Resolve(BuiltInDefaults.Settings, Global);

    /// <summary>One camera's settings with the defaults, the global layer and its own overrides applied, and where each value came from.</summary>
    public ResolvedSettings Resolve(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return SettingsResolver.Resolve(BuiltInDefaults.Settings, Global, Cameras.GetValueOrDefault(cameraId));
    }

    /// <summary>The same with a mode's layer last (<see cref="SettingsStore.ResolveActive"/>); null is no mode layer, the same as <see cref="Resolve(string)"/>.</summary>
    public ResolvedSettings Resolve(string cameraId, SettingsLayer? mode)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return SettingsResolver.Resolve(BuiltInDefaults.Settings, Global, Cameras.GetValueOrDefault(cameraId), mode);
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
/// <param name="Revision">The layer's revision afterwards; the current one when the save was refused or stale.</param>
/// <param name="IsStale">The caller's expected revision was not the stored one: someone else saved first. Nothing was changed and there is no problem to show; read again.</param>
/// <param name="IsUnreadable">
/// Refused because the stored row has parts the codec cannot read and the caller did not pass
/// <c>discardUnreadable</c>; <see cref="Problems"/> says which. Checked after the revision and before
/// the change itself, so a refusal for damage carries no problem of the change.
/// </param>
/// <param name="Stored">
/// Every layer as the save's own transaction left them, for an answer that shows what this save did
/// and not a later one; null when the save was refused or stale.
/// </param>
public sealed record SettingsSaveResult(
    IReadOnlyList<InstallationProblem> Problems,
    long? ConfigVersion,
    IReadOnlyList<InstallationChange> Changes,
    SettingsLayer Layer,
    long Revision = 0,
    bool IsStale = false,
    bool IsUnreadable = false,
    StoredSettings? Stored = null)
{
    /// <summary>True when the layer is stored as asked (or was stored so already).</summary>
    public bool IsSaved => Problems.Count == 0 && !IsStale;
}

/// <summary>
/// The stored setting layers: the global one and one per camera that has overrides. A layer is kept
/// as the JSON <see cref="SettingsCodec"/> writes, so that the same layer is the same text.
/// <para>
/// Saving. A layer is checked before it is stored: on its own (<see cref="SettingsValidator.Validate(SettingsLayer?, SettingLayer)"/>)
/// and then in the installation it joins, because a change to the global layer can make a camera's
/// resolved settings invalid (<see cref="SettingsValidator.ValidateInstallation"/>), with this release's
/// own rules. A save that fails
/// changes nothing and returns every problem. The problems that count are those of the layer being
/// saved and those the save would add anywhere; a layer that was wrong before (made by hand, say) does
/// not stop a save elsewhere.
/// </para>
/// <para>
/// A save that changes the stored layer and a setting the recorder is told of
/// (<see cref="RecorderBoundSettings"/>) as it resolves, for the global layer or for a camera, takes the
/// next configuration version in the same transaction as the row. One that changes the stored layer
/// but nothing the recorder hears (a jurisdiction, an alert rule, a camera value equal to the inherited
/// one) stores it and takes no version. One that changes nothing writes nothing: every commit waits for
/// the disk. <see cref="SettingsSaveResult.Changes"/> lists every resolved change, recorder-bound or not.
/// </para>
/// <para>
/// Every change is read, checked and written in one transaction under the database's writer lock,
/// so two updates at once cannot undo each other. Each row has a revision that grows by one with every
/// change; a whole-layer save may pass the revision it read and is then refused as stale when someone
/// saved in between. A row is never deleted when a layer is emptied (so a revision is never reused);
/// it holds <c>{}</c>, and is removed with its camera.
/// </para>
/// <para>
/// A stored row the codec could not read whole (hand-edited or damaged) is never saved over without
/// notice: a save or update of that layer is refused with a problem that says what is damaged, unless
/// the caller passes <c>discardUnreadable: true</c>.
/// </para>
/// <para>
/// Settings hold no secrets and nothing is stored sealed. The free-text settings (log-rule attribute
/// names and values, alert-rule ids, counted-event kinds, the jurisdiction) are stored in clear and are
/// not for secrets. The API layer must not log request bodies and must not echo submitted values in
/// problems; this store's problems name the path and never the value.
/// </para>
/// </summary>
public sealed class SettingsStore
{
    public const string GlobalScope = "global";

    /// <summary>
    /// The scope a camera's layer is stored under is this followed by the camera's id.
    /// <see cref="CameraStore.Delete"/> removes the row by the same prefix.
    /// </summary>
    public const string CameraScopePrefix = "camera:";

    private readonly ControlDatabase _database;
    private readonly TimeProvider _time;
    private readonly Counter<long> _saves;
    private long _generation;

    /// <param name="database">The control database.</param>
    /// <param name="time">The clock for the update time of a row.</param>
    /// <param name="meter">The process's <c>Bullseye.Control</c> meter, owned by the host; the store adds its counter to it.</param>
    public SettingsStore(ControlDatabase database, TimeProvider time, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(meter);
        _database = database;
        _time = time;
        _saves = meter.CreateCounter<long>(
            "bullseye.control.settings.saves",
            "{save}",
            "Setting saves by outcome: refused, stale, unchanged, stored (kept, nothing for the recorder to hear) or pushed (took a configuration version).");
    }

    /// <summary>
    /// The one-time upgrade for a project decision, run at start: a box whose stored global layer sets any of the days
    /// (<c>retention.total_days</c>, <c>tiered</c>, <c>high_quality_days</c>; <c>event_days</c> is read by schema migration 12) and not the strategy chose a day
    /// limit before the strategy existed, perhaps for a legal reason, so the strategy is stored as <c>days</c> and the limit keeps
    /// applying. Every other box gets the default, the automatic one. Does nothing once the strategy is stored.
    /// </summary>
    /// <returns>True when it stored the strategy.</returns>
    public bool KeepStoredDays()
    {
        StoredSettings stored = Snapshot();
        SettingsLayer global = stored.Global;
        bool chose = global.RetentionTotalDays is not null || global.RetentionTiered is not null
            || global.RetentionHighQualityDays is not null;
        if (global.RetentionStrategy is not null || !chose)
        {
            return false;
        }

        return SaveGlobal(global with { RetentionStrategy = RetentionStrategy.Days }, stored.RevisionOf(null)).IsSaved;
    }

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

    /// <summary>
    /// The box-wide layer of the mode active now, as the mode clock gives it (<see cref="HomeAway.ModeClock"/> sets this as it is made); null before then
    /// and where no clock runs, which is no mode layer.
    /// </summary>
    public Func<SettingsLayer?>? ActiveModeLayer { get; set; }

    /// <summary>
    /// One camera's settings with the active mode's layer last (modes spec 2026-11-23). Only what Bullseye does by itself reads it: an automatic follow
    /// (<see cref="Domain.Ptz.AutotrackDefault.Automatic"/>). <see cref="Resolve"/> and <see cref="ResolveGlobal"/> stay mode-free, so the settings API,
    /// its inherited values and resets, the validator and the replay never show a mode's value as the camera's own.
    /// </summary>
    public ResolvedSettings ResolveActive(string cameraId) => Snapshot().Resolve(cameraId, ActiveModeLayer?.Invoke());

    /// <summary>
    /// Raised when the mode's layer that applies may have changed: the active mode changed, or the active mode's layer was saved. A handler only takes note
    /// (a running automatic follow is checked again), as with <see cref="Changed"/>.
    /// </summary>
    public event Action? ActiveModeChanged;

    /// <summary>Raises <see cref="ActiveModeChanged"/>: the mode clock after a change, the mode settings API after a save.</summary>
    public void NoteActiveModeChanged() => ActiveModeChanged?.Invoke();

    private Domain.Filters.CountedLists? _countedBefore;

    /// <summary>
    /// What the retired <c>events.counted</c> held (F8 item 7). Whoever reads it first takes it from the stored layers when no one has yet (in
    /// one write, as the camera alarms conversion and a save do), so a reader that starts before the conversion (the media link's footage)
    /// never reads the defaults in place of a box's own lists. The <c>counted</c> condition and the events from before the conversion read it.
    /// </summary>
    public Domain.Filters.CountedLists CountedBefore
    {
        get
        {
            if (_countedBefore is { } known)
            {
                return known;
            }

            using (SqliteConnection connection = _database.Connect())
            {
                _countedBefore = Alerts.CountedBefore.Read(connection, null);
            }

            _countedBefore ??= _database.Write((connection, transaction) =>
            {
                Alerts.CountedBefore.Capture(connection, transaction);
                return Alerts.CountedBefore.Read(connection, transaction);
            });
            return _countedBefore ?? Domain.Filters.CountedLists.None;
        }
    }

    /// <summary>Reads <see cref="CountedBefore"/> again at its next use (a test that set it).</summary>
    internal void ForgetCountedBefore() => _countedBefore = null;

    /// <summary>Every stored layer, read in one statement so that a save cannot fall between two of them.</summary>
    public StoredSettings Snapshot()
    {
        using SqliteConnection connection = _database.Connect();
        return ReadAll(connection, null);
    }

    /// <summary>
    /// The <c>meta</c> key of the fixed space limit that fit the recordings location when it was saved: the size, in bytes, written
    /// by a save that set it while the media core's figure was known and held it. Any other save that changes
    /// the size drops it, so the record never vouches for a size it did not see.
    /// </summary>
    public const string SpaceLimitFitKey = "space_limit_fit_bytes";

    /// <summary>
    /// True when the global space limit is a fixed size with no record of fitting the disk when it was saved
    /// (<see cref="SpaceLimitFitKey"/>). The ruling: a size with no record (one saved before the record was kept, or while the disk's
    /// figure was not known) counts as over when saved. Its shortfall is then the Settings row's to say, not a health warning.
    /// False for a share of the disk, which keeps its warning.
    /// </summary>
    public bool SpaceLimitWasOverWhenSaved()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteTransaction transaction = connection.BeginTransaction();
        if (ReadAll(connection, transaction).ResolveGlobal().Settings.SpaceLimitBytes is not long bytes)
        {
            return false;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", SpaceLimitFitKey);
        return !(command.ExecuteScalar() is string text
            && long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long fit)
            && fit == bytes);
    }

    /// <summary>Keeps or drops the record of <see cref="SpaceLimitFitKey"/> in the save's own transaction, when the save changed the size.</summary>
    private static void RecordSpaceLimitFit(SqliteConnection connection, SqliteTransaction transaction, StoredSettings before, StoredSettings after, long? holds)
    {
        long? was = before.ResolveGlobal().Settings.SpaceLimitBytes;
        long? now = after.ResolveGlobal().Settings.SpaceLimitBytes;
        if (was == now)
        {
            return;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$key", SpaceLimitFitKey);
        if (now is long bytes && holds is long figure && bytes <= figure)
        {
            command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
            command.Parameters.AddWithValue("$value", bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            command.CommandText = "DELETE FROM meta WHERE key = $key;";
        }

        command.ExecuteNonQuery();
    }

    /// <summary>Saves the global layer whole.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="expectedRevision">The revision the caller read (<see cref="StoredSettings.RevisionOf"/>, 0 for none); another one makes the save stale.</param>
    /// <param name="discardUnreadable">True to save over a stored row that could not be read whole.</param>
    public SettingsSaveResult SaveGlobal(SettingsLayer layer, long? expectedRevision = null, bool discardUnreadable = false)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return Save(null, (_, _) => layer, expectedRevision, discardUnreadable);
    }

    /// <summary>Saves a camera's overrides whole. An empty layer means the camera inherits everything.</summary>
    /// <param name="cameraId">The camera.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="expectedRevision">The revision the caller read; another one makes the save stale.</param>
    /// <param name="discardUnreadable">True to save over a stored row that could not be read whole.</param>
    public SettingsSaveResult SaveCamera(string cameraId, SettingsLayer layer, long? expectedRevision = null, bool discardUnreadable = false)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(layer);
        return Save(cameraId, (_, _) => layer, expectedRevision, discardUnreadable);
    }

    /// <summary>
    /// Changes the global layer as a PATCH would (see <see cref="SettingsCodec.Apply"/>), on the layer as
    /// it is stored at that moment, then saves it. <paramref name="inherit"/> lists settings to take
    /// out of the layer altogether. A JSON <c>null</c> in <paramref name="changes"/> is "unset here" and
    /// is taken for the optional settings only (<see cref="SettingsCodec.HasNoValueState"/>); for any
    /// other it is a problem, since "inherit" is said with <paramref name="inherit"/>. A setting both in
    /// <paramref name="changes"/> and in <paramref name="inherit"/> is a problem.
    /// </summary>
    /// <param name="changes">The settings to set, by path.</param>
    /// <param name="inherit">The settings to inherit again.</param>
    /// <param name="discardUnreadable">True to save over a stored row that could not be read whole.</param>
    /// <param name="expectedRevision">The revision the caller read; another one makes the update stale, checked in the same transaction as the write.</param>
    /// <param name="spaceLimitHolds">What the recordings location holds as the media core last measured it, or null when not known: a fixed size this save sets at most it is recorded as fitting (<see cref="SpaceLimitFitKey"/>).</param>
    public SettingsSaveResult UpdateGlobal(IReadOnlyDictionary<string, JsonElement> changes, IReadOnlyCollection<string>? inherit = null, bool discardUnreadable = false, long? expectedRevision = null, long? spaceLimitHolds = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return Save(null, (current, problems) => Change(current, changes, inherit, problems), expectedRevision, discardUnreadable, spaceLimitHolds);
    }

    /// <summary>Changes a camera's overrides like <see cref="UpdateGlobal"/>.</summary>
    public SettingsSaveResult UpdateCamera(string cameraId, IReadOnlyDictionary<string, JsonElement> changes, IReadOnlyCollection<string>? inherit = null, bool discardUnreadable = false, long? expectedRevision = null)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(changes);
        return Save(cameraId, (current, problems) => Change(current, changes, inherit, problems), expectedRevision, discardUnreadable);
    }

    /// <summary>The path problems of an update name for a list of settings to inherit that holds an empty entry.</summary>
    public const string InheritPath = "inherit";

    /// <summary>
    /// The stored layer without the values its level no longer takes, as when a setting became per camera only (<c>ptz.move_mode</c>).
    /// The resolver ignores those values already; dropping them here keeps them from refusing every later save of that layer.
    /// </summary>
    private static SettingsLayer WithoutDisallowed(SettingsLayer layer, SettingLayer level)
    {
        foreach (SettingInfo info in SettingCatalog.All)
        {
            if (!info.AllowedAt(level) && SettingsCodec.IsSetting(info.Path))
            {
                layer = SettingsCodec.Inherit(layer, info.Path);
            }
        }

        return layer;
    }

    private static SettingsLayer Change(
        SettingsLayer current,
        IReadOnlyDictionary<string, JsonElement> changes,
        IReadOnlyCollection<string>? inherit,
        ICollection<SettingProblem> problems)
    {
        // Problems are never about the value: a value may be anything a user pasted.
        foreach ((string path, JsonElement value) in changes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (value.ValueKind == JsonValueKind.Null && SettingsCodec.IsSetting(path) && !SettingsCodec.HasNoValueState(path))
            {
                problems.Add(new SettingProblem(path, $"{path} always has a value; to inherit it, list it in inherit."));
            }
        }

        // Each process takes its log rules from how it was started until the log viewer of a later
        // release reads this setting: a rule stored now would do nothing, then take effect unremembered.
        if (changes.ContainsKey(SettingPaths.LogRules))
        {
            problems.Add(new SettingProblem(SettingPaths.LogRules, "Log rules are not available yet; the log level is set when Bullseye starts (BULLSEYE_LOG_LEVEL)."));
        }

        foreach (string? path in inherit ?? [])
        {
            if (path is null)
            {
                problems.Add(new SettingProblem(InheritPath, "An entry of inherit is empty."));
            }
            else if (changes.ContainsKey(path))
            {
                problems.Add(new SettingProblem(path, $"{path} is both given a value and inherited; say one of the two."));
            }
        }

        // Every refused path is reported, so the change is applied too, though it is refused already.
        SettingsLayer layer = SettingsCodec.Apply(current, changes, problems);
        foreach (string? path in inherit ?? [])
        {
            if (path is null || changes.ContainsKey(path))
            {
                // Reported above.
                continue;
            }

            if (SettingsCodec.IsSetting(path))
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

    private SettingsSaveResult Save(
        string? cameraId,
        Func<SettingsLayer, ICollection<SettingProblem>, SettingsLayer> make,
        long? expectedRevision,
        bool discardUnreadable,
        long? spaceLimitHolds = null)
    {
        (SettingsSaveResult result, string outcome) = _database.Write((connection, transaction) =>
        {
            StoredSettings before = ReadAll(connection, transaction);
            SettingsLayer current = WithoutDisallowed(
                cameraId is null ? before.Global : before.Cameras.GetValueOrDefault(cameraId, SettingsLayer.Empty),
                cameraId is null ? SettingLayer.Global : SettingLayer.Camera);
            long revision = before.RevisionOf(cameraId);
            if (cameraId is not null && !CameraExists(connection, transaction, cameraId))
            {
                return Refused(current, revision, [new InstallationProblem(cameraId, new SettingProblem(string.Empty, $"There is no camera '{cameraId}'."))]);
            }

            if (expectedRevision is long expected && expected != revision)
            {
                return (new SettingsSaveResult([], null, [], current, revision, IsStale: true), "stale");
            }

            List<InstallationProblem> damage =
            [
                .. before.Unreadable.Where(problem => problem.CameraId == cameraId).Select(problem => new InstallationProblem(
                    cameraId,
                    new SettingProblem(
                        problem.Problem.Path,
                        $"The stored settings are damaged and cannot be read whole ({(problem.Problem.Path.Length == 0 ? "the row" : problem.Problem.Path)}: {problem.Problem.Message}). Saving would drop what cannot be read; save again with the damaged part discarded to go on."))),
            ];
            if (damage.Count > 0 && !discardUnreadable)
            {
                return (new SettingsSaveResult(damage, null, [], current, revision, IsUnreadable: true), "refused");
            }

            var own = new List<SettingProblem>();
            SettingsLayer next = make(current, own);
            if (own.Count > 0)
            {
                return Refused(current, revision, [.. own.Select(problem => new InstallationProblem(cameraId, problem))]);
            }

            StoredSettings after = With(before, cameraId, next);
            List<InstallationProblem> problems = Check(before, after, cameraId, next);
            if (problems.Count > 0)
            {
                return Refused(current, revision, problems);
            }

            string json = SettingsCodec.ToJson(next);
            if (json == SettingsCodec.ToJson(current) && damage.Count == 0)
            {
                return (new SettingsSaveResult([], null, [], current, revision, Stored: before), "unchanged");
            }

            long newRevision = revision + 1;
            Write(connection, transaction, cameraId is null ? GlobalScope : CameraScopePrefix + cameraId, json, newRevision);
            if (cameraId is null)
            {
                RecordSpaceLimitFit(connection, transaction, before, after, spaceLimitHolds);
            }

            StoredSettings saved = Written(after, cameraId, newRevision);
            List<InstallationChange> changes = Compare(before, after, cameraId);
            if (!changes.Any(change => RecorderBoundSettings.IsBound(change.Change.Path)))
            {
                return (new SettingsSaveResult([], null, changes, next, newRevision, Stored: saved), "stored");
            }

            long version = _database.NextConfigVersion(connection, transaction);
            return (new SettingsSaveResult([], version, changes, next, newRevision, Stored: saved), "pushed");
        });

        // After the commit, so that a reader who sees the new generation reads the new rows.
        if (outcome is "stored" or "pushed")
        {
            Interlocked.Increment(ref _generation);
            Changed?.Invoke();
        }

        _saves.Add(
            1,
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("camera", cameraId));
        return result;
    }

    /// <summary>
    /// Moves on with every save that changed a layer, global or a camera's, once it is committed. A reader that keeps something it
    /// resolved from the settings keeps the generation it read it at, and reads again when this has moved. Only this store writes
    /// layers; a deleted camera's row goes with the camera, whose readers go with it.
    /// </summary>
    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>
    /// Raised with every save that changed a layer, after the commit and outside the writer lock, on the saving thread. A handler only
    /// takes note (the analysis pusher, 1d Task 12b, wakes on it) and reads the settings on its own time.
    /// </summary>
    public event Action? Changed;

    private static (SettingsSaveResult, string) Refused(SettingsLayer current, long revision, IReadOnlyList<InstallationProblem> problems) =>
        (new SettingsSaveResult(problems, null, [], current, revision), "refused");

    /// <summary>The installation as the transaction leaves it: the layer's new revision, and nothing unreadable left in the row just written.</summary>
    private static StoredSettings Written(StoredSettings after, string? cameraId, long revision)
    {
        var revisions = new Dictionary<string, long>(after.Revisions, StringComparer.Ordinal) { [cameraId ?? string.Empty] = revision };
        return after with
        {
            Unreadable = [.. after.Unreadable.Where(problem => problem.CameraId != cameraId)],
            Revisions = revisions,
        };
    }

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

        // The network a scan on opening Add camera covers follows the scan route's own rule
        //, so a range saved here is one the scan then takes.
        if (next.NetworkScanRange is { Length: > 0 } range
            && !problems.Any(problem => problem.Problem.Path == SettingPaths.NetworkScanRange)
            && Adoption.ScanRanges.Parse(range) is null)
        {
            problems.Add(new InstallationProblem(cameraId, new SettingProblem(SettingPaths.NetworkScanRange, SettingsValidator.NetworkScanRangeRule)));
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

    /// <summary>Stores the layer's JSON under the scope with its new revision. An empty layer is a row holding <c>{}</c>, so the revision is never reused.</summary>
    private void Write(SqliteConnection connection, SqliteTransaction transaction, string scope, string json, long revision)
    {
        // F8 item 7: events.counted is retired and this save leaves it out; what it held is taken first, unless it was taken at the start.
        Alerts.CountedBefore.Capture(connection, transaction);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO settings (scope, json, updated_ms, revision) VALUES ($scope, $json, $now, $revision)
            ON CONFLICT (scope) DO UPDATE SET json = excluded.json, updated_ms = excluded.updated_ms, revision = excluded.revision;
            """;
        command.Parameters.AddWithValue("$scope", scope);
        command.Parameters.AddWithValue("$json", json);
        command.Parameters.AddWithValue("$now", _time.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$revision", revision);
        command.ExecuteNonQuery();
    }

    private static StoredSettings ReadAll(SqliteConnection connection, SqliteTransaction? transaction)
    {
        SettingsLayer global = SettingsLayer.Empty;
        var cameras = new Dictionary<string, SettingsLayer>(StringComparer.Ordinal);
        var unreadable = new List<InstallationProblem>();
        var revisions = new Dictionary<string, long>(StringComparer.Ordinal);

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;

        // Not LIKE: that ignores case, and a scope is exactly "global" or "camera:" and an id.
        command.CommandText = "SELECT scope, json, revision FROM settings WHERE scope = $global OR substr(scope, 1, $length) = $prefix ORDER BY scope;";
        command.Parameters.AddWithValue("$global", GlobalScope);
        command.Parameters.AddWithValue("$length", CameraScopePrefix.Length);
        command.Parameters.AddWithValue("$prefix", CameraScopePrefix);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string scope = reader.GetString(0);
            string? cameraId = scope == GlobalScope ? null : scope[CameraScopePrefix.Length..];
            revisions[cameraId ?? string.Empty] = reader.GetInt64(2);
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

        return new StoredSettings(global, cameras, unreadable, revisions);
    }
}
