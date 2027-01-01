using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Modules;

/// <summary>
/// One module as its <c>module.json</c> declares it: the contract first-party modules and later plugins share.
/// Nothing about a module lives only in code. The schema is <c>src/Bullseye.Contracts/module.schema.json</c>; a later field comes with
/// schema 2, never by changing one here.
/// </summary>
/// <param name="ApiPrefix">The module's own section of the API, a path such as <c>/api/v1/demo</c>; every route under it is the module's.</param>
public sealed record ModuleManifest(int Schema, string Id, string Version, string Name, string Signing,
    ModuleLicenceInfo Licence, ModuleSwitch Switch, IReadOnlyList<string> Settings, IReadOnlyList<ModuleScreen> Screens,
    IReadOnlyList<string> SearchFilters, IReadOnlyList<string> EventKinds, string ApiPrefix,
    IReadOnlyList<ModuleTable> Tables, IReadOnlyList<string> Models, ModuleBudget Budget,
    ModulePlacementNeeds Placement, IReadOnlyList<ModulePermission> Permissions)
{
    /// <summary>The newest schema version this release reads; it reads every one from 1.</summary>
    public const int CurrentSchema = 2;

    /// <summary>What the module adds to the additive extension points (schema 2): today its settings contributions. Empty for schema 1.</summary>
    public ModuleContributions Contributes { get; init; } = ModuleContributions.None;

    /// <summary>
    /// The delivery steps the module adds to the notification pipeline (schema 2): each step's id, its slot and the
    /// permission it runs under. Empty for most modules. The core runs a step only while its module is on and declares it here.
    /// </summary>
    public IReadOnlyList<ModuleDeliveryStep> DeliverySteps { get; init; } = [];

    /// <summary>
    /// What the module reads from recorded footage (schema 2): which tracks get its tier-2 jobs, the enrichment kind its
    /// reads come as, the event each track gets, and its crops' cap. Null for a module with no tier-2 work.
    /// </summary>
    public ModuleTier2? Tier2 { get; init; }

    /// <summary>
    /// Event kinds, as <c>source.kind</c>, the module made once and makes no more (<see cref="Events.RetiredEventKinds"/>): rows of them wait
    /// for retention, hidden from everything a person sees.
    /// </summary>
    public IReadOnlyList<string> RetiredEventKinds { get; init; } = [];

    /// <summary>
    /// The known someones or somethings the module keeps and puts on lists (schema 2): the identity kind, the kind of
    /// member they are known by and the route its API serves them under. Null for a module without identities.
    /// </summary>
    public ModuleIdentities? Identities { get; init; }

    /// <summary>
    /// The feature users are given a level of (schema 2; permissions layer 1): its id, what view and manage let a user
    /// do, and its defaults by preset. Null for a module whose screens every user who may see them uses alike.
    /// </summary>
    public ModuleUserAccess? UserAccess { get; init; }

    /// <summary>
    /// The module's own figures (schema 2; AI load, 2026-11-15), at most <see cref="ModuleMetric.MaxPerModule"/>: what it reports with
    /// its job results and the System page draws with the core's charts. Empty for most modules.
    /// </summary>
    public IReadOnlyList<ModuleMetric> Metrics { get; init; } = [];

    /// <summary>
    /// The whole pictures the module reads from recorded footage with no track (schema 2): its settings for the interval and the gap
    /// between scenes, and the picture change that makes one. Null for a module with no scene work.
    /// </summary>
    public ModuleScenes? Scenes { get; init; }

    /// <summary>
    /// The admin's choice among the module's models (schema 2): the setting that names the set in use, and the catalogue
    /// field whose value names a set. Null for a module that has one model per task, or adds optional ones beside it.
    /// </summary>
    public ModuleModelChoice? ModelChoice { get; init; }

    /// <summary>
    /// Whether the module's work is not wired yet (schema 2; no switch without a working feature behind it): it reads
    /// unavailable ("Coming later"), cannot be switched on and starts nothing, even with every model of its tasks present. The task that
    /// wires its pipeline removes the field. False for most modules.
    /// </summary>
    public bool ComingLater { get; init; }

    /// <summary>
    /// Of its <see cref="Models"/>, the tasks it uses when present but can run without (schema 2, optional): the faces' body re-ID, which only
    /// the middle tier needs. They are sent and shown like the others; their absence never keeps the module from being ready.
    /// </summary>
    public IReadOnlyList<string> OptionalModels { get; init; } = [];
}

/// <summary>
/// A module's model choice (schema 2), so the model library names no module. The catalogue's models of the module's tasks
/// that carry the same value of <paramref name="By"/> are one set, used together (an image tower and a text tower of one embedding model:
/// a vector of one is useless with a vector of the other). <paramref name="Setting"/>, one of the module's own settings, names the set in use;
/// empty, the first complete set in the catalogue's order is.
/// </summary>
public sealed record ModuleModelChoice(string Setting, string By);

/// <summary>The rules of a manifest's model choice that a schema cannot state.</summary>
public static class ModuleModelChoiceRules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.ModelChoice is not { } choice)
        {
            yield break;
        }

        string who = $"The module {manifest.Id}";
        if (manifest.Schema < 2)
        {
            yield return $"{who} declares a model choice, which comes with manifest schema 2.";
        }

        if (!manifest.Settings.Contains(choice.Setting, StringComparer.Ordinal))
        {
            yield return $"{who}: its model choice setting {choice.Setting} is not one of its settings.";
        }

        if (manifest.Models.Count == 0)
        {
            yield return $"{who} declares a model choice but names no models.";
        }
    }
}

/// <summary>
/// A module's scene work (schema 2), so the core's scene scheduler names no module. Each is one of the module's own settings:
/// <paramref name="Interval"/>, how often a scene is made when nothing else made one (0 for none); <paramref name="EventGap"/>, the least gap
/// between scenes made by an event, motion or a picture change; <paramref name="Change"/>, the picture change that makes a scene with no event
/// (0 is off), or null for a module that makes no change scenes.
/// </summary>
public sealed record ModuleScenes(string Interval, string EventGap, string? Change = null)
{
    /// <summary>The setting paths the block names.</summary>
    public IEnumerable<string> Paths => Change is null ? [Interval, EventGap] : [Interval, EventGap, Change];
}

/// <summary>The rules of a manifest's scenes block that a schema cannot state.</summary>
public static class ModuleScenesRules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Scenes is not { } scenes)
        {
            yield break;
        }

        string who = $"The module {manifest.Id}";
        if (manifest.Schema < 2)
        {
            yield return $"{who} declares scenes, which come with manifest schema 2.";
        }

        foreach (string path in scenes.Paths.Where(path => !manifest.Settings.Contains(path, StringComparer.Ordinal)))
        {
            yield return $"{who}: its scene setting {path} is not one of its settings.";
        }
    }
}

/// <summary>
/// One of a module's own figures (AI load): <paramref name="Label"/> is a key in the module's text catalog (its namespace is the module
/// id); <paramref name="Unit"/> is <c>per_second</c>, <c>ms</c>, <c>percent</c>, <c>bytes</c> or <c>count</c>; <paramref name="Kind"/>
/// is <c>gauge</c> (its value now) or <c>counter</c> (a running total, drawn as its rate a second).
/// </summary>
public sealed record ModuleMetric(string Id, string Label, string Unit, string Kind)
{
    public const int MaxPerModule = 8;

    public bool Counter => Kind == "counter";
}

/// <summary>The rules of a manifest's metrics that a schema cannot state.</summary>
public static class ModuleMetricRules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Metrics.Count == 0)
        {
            yield break;
        }

        string who = $"The module {manifest.Id}";
        if (manifest.Schema < 2)
        {
            yield return $"{who} declares metrics, which come with manifest schema 2.";
        }

        if (manifest.Metrics.Count > ModuleMetric.MaxPerModule)
        {
            yield return $"{who} declares {manifest.Metrics.Count} metrics; at most {ModuleMetric.MaxPerModule} are kept.";
        }

        foreach (string id in manifest.Metrics.GroupBy(metric => metric.Id, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
        {
            yield return $"{who} declares the metric {id} more than once.";
        }
    }
}

/// <summary>
/// A module's feature for users (schema 2; permissions layer 1): <paramref name="Feature"/> is its id, unique on the box and never a core
/// feature's (<see cref="Access.FeatureRules.Core"/>); <paramref name="Name"/> is how the Users panel names it; <paramref name="View"/> and
/// <paramref name="Manage"/> say what each level lets a user do; <paramref name="Defaults"/> is the level by preset when nobody chose one.
/// The module's own routes ask <see cref="Access.AccessControl.DecideFeature"/> with <see cref="ToFeature"/>.
/// </summary>
public sealed record ModuleUserAccess(string Feature, string Name, string View, string Manage, Access.FeatureDefaults Defaults)
{
    public Access.UserFeature ToFeature() => new(Feature, Defaults);
}

/// <summary>The rules of a manifest's userAccess block that a schema cannot state.</summary>
public static class ModuleUserAccessRules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.UserAccess is not { } access)
        {
            yield break;
        }

        string who = $"The module {manifest.Id}";
        if (manifest.Schema < 2)
        {
            yield return $"{who} declares userAccess, which comes with manifest schema 2.";
        }

        if (Access.FeatureRules.Core.Any(core => string.Equals(core.Id, access.Feature, StringComparison.Ordinal)))
        {
            yield return $"{who}: its feature {access.Feature} is the core's.";
        }
    }

    /// <summary>A feature id another accepted module declared already.</summary>
    public static IEnumerable<string> Conflicts(ModuleManifest manifest, ModuleManifest other)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(other);
        if (manifest.UserAccess is { } mine && other.UserAccess is { } theirs && string.Equals(mine.Feature, theirs.Feature, StringComparison.Ordinal))
        {
            yield return $"The feature {mine.Feature} is declared by more than one module: {other.Id}, {manifest.Id}.";
        }
    }
}

/// <summary>
/// A module's identities and lists (schema 2), so the core's lists API names no module: <paramref name="Kind"/> is the kind of
/// its identities (<c>identities.kind</c>), <paramref name="Member"/> the kind of member they are known by (<c>identity_members.member_kind</c>;
/// with tier-2 text, a text folded into the search key like a read's), and <paramref name="Route"/> the segment under the module's API
/// prefix its identities are served at. Its lists are served at <c>lists</c>, and with tier-2 text its reads at <c>reads</c>.
/// </summary>
public sealed record ModuleIdentities(string Kind, string Member, string Route)
{
    /// <summary>The segments of the lists API every module with identities has: an identity route cannot be one.</summary>
    public static IReadOnlyList<string> Reserved { get; } = ["lists", "reads"];

    /// <summary>The shared tables its data is in: a module with identities names each of them.</summary>
    public static IReadOnlyList<string> Tables { get; } = ["identities", "identity_members", "lists", "list_members", "list_cooldowns"];
}

/// <summary>The rules of a manifest's identities block that a schema cannot state.</summary>
public static class ModuleIdentitiesRules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Identities is not { } identities)
        {
            yield break;
        }

        string who = $"The module {manifest.Id}";
        if (manifest.Schema < 2)
        {
            yield return $"{who} declares identities, which come with manifest schema 2.";
        }

        if (ModuleIdentities.Reserved.Contains(identities.Route, StringComparer.Ordinal))
        {
            yield return $"{who}: its identities cannot be served at {identities.Route}, which the lists API serves itself.";
        }

        foreach (string table in ModuleIdentities.Tables.Where(table =>
            !manifest.Tables.Any(own => own.Shared && own.Database == "control" && own.Table == table)))
        {
            yield return $"{who} declares identities but not the shared control table {table}, so deleting its data would leave them.";
        }
    }
}

/// <summary>
/// A module's tier-2 work (schema 2), so the core's enqueuer and ingest name no module:
/// <list type="bullet">
/// <item><paramref name="Kind"/>: the enrichment kind of its reads.</item>
/// <item><paramref name="Labels"/>: the track labels it reads (a label of the detector, or a sub-label a model reports as one); weak tracks
/// never.</item>
/// <item><paramref name="Event"/>: the <c>source.kind</c> each track's best read is, one of its <c>eventKinds</c>; null for a module whose
/// results enrich the object's own event instead (<see cref="EnrichesObjectEvent"/>).</item>
/// <item><paramref name="MinConfidence"/>: the setting, one of its own, below which a read is kept as low and never alerts; a track with no
/// read at or above it gets the second pass.</item>
/// <item><paramref name="Text"/>: its reads carry a <c>text</c> (in their value) that is normalized, folded into the search key
/// (<see cref="Tier2.EnrichmentText"/>) and redacted in every log line.</item>
/// <item><paramref name="Moments"/>: how many best moments the second pass reads, 1 to 5.</item>
/// <item><paramref name="CropCapMiB"/>: the most its crops take on the disk, oldest day first; 0 for no cap.</item>
/// </list>
/// </summary>
public sealed record ModuleTier2(string Kind, IReadOnlyList<string> Labels, string? Event, string MinConfidence, bool Text, int Moments, int CropCapMiB)
{
    /// <summary>
    /// The module's results are added to the object's own event (<see cref="Events.EventEnrichment"/>) and make no event of
    /// their own, so one track stays one item. Then it declares no <see cref="Event"/>.
    /// </summary>
    public bool EnrichesObjectEvent { get; init; }

    /// <summary>
    /// The key of its reads' value that says whether the reader that made a read is calibrated (optional); a read where it is false is kept
    /// and searchable but alerts no one. Null: every read is calibrated.
    /// </summary>
    public string? CalibratedKey { get; init; }

    /// <summary>
    /// The key of its reads' value that holds how many frames a consensus read pooled (optional): a job's read with it above 0 is the one
    /// the track's event, its lists and its alerts follow, the job's other reads kept as the raw record; the second pass is skipped only on
    /// such a read, and reads its moments near each other in one job. Null: the module's reads are not pooled, and the surest read leads.
    /// </summary>
    public string? ConsensusKey { get; init; }

    /// <summary>
    /// The key of its reads' value that is true for a read that cannot stand alone (optional): a plate that fitted none of its formats, a
    /// face below the least size (kept for the middle tier only). Such a read never skips the second pass whatever its
    /// confidence; a plate read so is also kept low (searchable, never alerting). Null: no read of the module is held so.
    /// </summary>
    public string? UnfittedKey { get; init; }

    /// <summary>
    /// The key of its reads' value that is true for a read the module is not sure of though it stands (optional): a plate that only its
    /// levelled read fitted to a format. Such a read is kept low (searchable, shown, never alerting) and never skips the second pass.
    /// Null: no read of the module is held so.
    /// </summary>
    public string? UnsureKey { get; init; }

    /// <summary>
    /// The module's results are vectors of a model, so what a track or a scene hour lacks of the model in use can be made up later from the
    /// recordings: the catch-up sweep does it. False: the sweep leaves the module alone.
    /// </summary>
    public bool CatchUp { get; init; }

    /// <summary>
    /// The setting of how many days the module's vectors are kept, 0 for as long as what they describe (optional): the catch-up reaches no
    /// further back, or what it wrote would be swept again. Null: as far as the footage goes.
    /// </summary>
    public string? KeptDays { get; init; }

    /// <summary>
    /// The setting of the break between pushes about one identity of one of the module's lists on one camera, for a list without a break of
    /// its own. One of the module's settings. Null: such a list follows the camera's
    /// <c>notifications.break_time</c>.
    /// </summary>
    public string? ListCooldown { get; init; }

    /// <summary>
    /// The module can work from the sub stream where the main stream is gone. False: its jobs read the main stream or
    /// nothing, as a plate read from a small picture could name the wrong car.
    /// </summary>
    public bool SubFallback { get; init; }

    /// <summary>
    /// The second pass reads its moments near each other in one job, as a module with a <see cref="ConsensusKey"/> does, but every read
    /// counts against the confidence setting (the faces' body re-ID checks a track's crops within one job, so its best moments
    /// meet there). False: one job per moment, unless the module pools for a consensus.
    /// </summary>
    public bool PoolMoments { get; init; }

    /// <summary>
    /// The control host learns static places per camera from the module's unfitted reads (<see cref="Tier2.StaticPlaces"/>: the camera's
    /// clock read as a plate), sends the learned ones with each job as ignored regions, and keeps those the AI host reports used. False: its
    /// jobs carry none.
    /// </summary>
    public bool StaticPlaces { get; init; }

    /// <summary>
    /// A box cut at the picture's bottom edge may be a second-pass moment (<see cref="Tier2.Tier2Moments.Largest"/>): a person nearest the
    /// camera is cut at the feet while the head is whole. A box cut at the top or a side never is, as what the module reads may be cut there.
    /// False: a moment's box is off every edge (a plate at the bottom of a cut car may be out of the picture).
    /// </summary>
    public bool BottomCutMoments { get; init; }

    /// <summary>
    /// The control host has an ingest of its own for the module's reads, which decides itself whom or what one is of (the faces' galleries).
    /// False: the shared ingest writes them, and names one by its text alone, among the module's <see cref="ModuleManifest.Identities"/>.
    /// </summary>
    public bool OwnIngest { get; init; }

    /// <summary>Whether the second pass reads the moments near each other in one job: <see cref="PoolMoments"/> or a <see cref="ConsensusKey"/>.</summary>
    public bool Pooled => PoolMoments || ConsensusKey is not null;

    /// <summary>Whether a read's value says it fitted no format: the module's <see cref="UnfittedKey"/> is true in it; false without the key.</summary>
    public bool Unfitted(System.Text.Json.Nodes.JsonObject value) =>
        UnfittedKey is { } key && value is not null && value[key] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue(out bool unfitted) && unfitted;

    /// <summary>Whether a read's value says the module is not sure of it: the module's <see cref="UnsureKey"/> is true in it; false without the key.</summary>
    public bool Unsure(System.Text.Json.Nodes.JsonObject value) =>
        UnsureKey is { } key && value is not null && value[key] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue(out bool unsure) && unsure;

    /// <summary>Whether the read of <paramref name="value"/> is one the module is not sure of (<see cref="Unsure(System.Text.Json.Nodes.JsonObject)"/>).</summary>
    public bool Unsure(string? value)
    {
        try
        {
            return UnsureKey is not null && !string.IsNullOrEmpty(value) && System.Text.Json.Nodes.JsonNode.Parse(value) is System.Text.Json.Nodes.JsonObject read && Unsure(read);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Whether the read of <paramref name="value"/> fitted no format (<see cref="Unfitted(System.Text.Json.Nodes.JsonObject)"/>).</summary>
    public bool Unfitted(string? value)
    {
        try
        {
            return UnfittedKey is not null && !string.IsNullOrEmpty(value) && System.Text.Json.Nodes.JsonNode.Parse(value) is System.Text.Json.Nodes.JsonObject read && Unfitted(read);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>How many frames the read of <paramref name="value"/> pooled (its <see cref="ConsensusKey"/>); 0 for none, or no key.</summary>
    public int ConsensusOf(string? value)
    {
        if (ConsensusKey is not { } key || string.IsNullOrEmpty(value))
        {
            return 0;
        }

        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(value) is System.Text.Json.Nodes.JsonObject read && read[key] is System.Text.Json.Nodes.JsonValue frames
                && frames.TryGetValue(out int count) && count > 0 ? count : 0;
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
    }

    /// <summary>The source and kind of <see cref="Event"/>; both empty for a module that makes no event.</summary>
    public (string Source, string Kind) EventParts => Event is null ? (string.Empty, string.Empty) : Events.RetiredEventKinds.Parts(Event);
}

/// <summary>The rules of a manifest's tier-2 block that a schema cannot state.</summary>
public static class ModuleTier2Rules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Tier2 is not { } tier2)
        {
            yield break;
        }

        string who = $"The module {manifest.Id}";
        if (manifest.Schema < 2)
        {
            yield return $"{who} declares tier-2 work, which comes with manifest schema 2.";
        }

        if (tier2.EnrichesObjectEvent && tier2.Event is not null)
        {
            yield return $"{who}: its tier-2 results enrich the object's event, so it declares no tier-2 event of its own.";
        }
        else if (!tier2.EnrichesObjectEvent && tier2.Event is null)
        {
            yield return $"{who}: its tier-2 work needs an event, or enrichesObjectEvent.";
        }
        else if (tier2.Event is { } made && !manifest.EventKinds.Contains(made, StringComparer.Ordinal))
        {
            yield return $"{who}: its tier-2 event {made} is not one of its eventKinds.";
        }

        foreach (string retired in manifest.RetiredEventKinds.Where(kind => manifest.EventKinds.Contains(kind, StringComparer.Ordinal)))
        {
            yield return $"{who}: {retired} cannot be both made and retired.";
        }

        if (tier2.KeptDays is { } kept && !manifest.Settings.Contains(kept, StringComparer.Ordinal))
        {
            yield return $"{who}: its tier-2 keptDays {kept} is not one of its settings.";
        }

        if (tier2.ListCooldown is { } cooldown && !manifest.Settings.Contains(cooldown, StringComparer.Ordinal))
        {
            yield return $"{who}: its tier-2 listCooldown {cooldown} is not one of its settings.";
        }

        if (!manifest.Settings.Contains(tier2.MinConfidence, StringComparer.Ordinal))
        {
            yield return $"{who}: its tier-2 confidence setting {tier2.MinConfidence} is not one of its settings.";
        }
    }
}

/// <summary>
/// A delivery step a module contributes (schema 2): <paramref name="Id"/> names its code's step; <paramref name="Order"/> is its slot, 1 to 999
/// and none of the built-ins' (100, 200, 300); <paramref name="Permission"/> is <see cref="Permission"/>, which the module must also declare.
/// </summary>
public sealed record ModuleDeliveryStep(string Id, int Order, string Permission)
{
    /// <summary>The permission a delivery step runs under: it reads who is told about what, and decides the channels.</summary>
    public const string DeliveryPermission = "notifications.delivery";
}

/// <summary>The rules of a manifest's delivery steps that a schema cannot state, one manifest at a time.</summary>
public static class ModuleDeliveryStepRules
{
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string who = $"The module {manifest.Id}";
        if (manifest.DeliverySteps.Count > 0 && manifest.Schema < 2)
        {
            yield return $"{who} declares delivery steps, which come with manifest schema 2.";
        }

        foreach (ModuleDeliveryStep step in manifest.DeliverySteps)
        {
            if (step.Order is < Notifications.DeliveryPolicies.FirstModuleSlot or > Notifications.DeliveryPolicies.LastModuleSlot
                || Notifications.DeliveryPolicies.IsBuiltInSlot(step.Order))
            {
                yield return $"{who}: its delivery step {step.Id} takes slot {step.Order}; a module's step takes 1 to 999, not 100, 200 or 300.";
            }

            if (step.Permission != ModuleDeliveryStep.DeliveryPermission
                || !manifest.Permissions.Any(permission => permission.Name == ModuleDeliveryStep.DeliveryPermission))
            {
                yield return $"{who}: its delivery step {step.Id} must run under {ModuleDeliveryStep.DeliveryPermission}, which the module must declare.";
            }
        }

        foreach (IGrouping<string, ModuleDeliveryStep> twice in manifest.DeliverySteps.GroupBy(step => step.Id, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            yield return $"{who} declares the delivery step {twice.Key} twice.";
        }
    }
}

/// <summary>The licence flag a module needs and what kind of licence it is: <c>free</c>, <c>paid</c> or <c>trial</c>.</summary>
public sealed record ModuleLicenceInfo(string Flag, string Kind);

/// <summary>The on/off setting that switches a module on, and the layers it may be set at: <c>global</c> and <c>camera</c>.</summary>
public sealed record ModuleSwitch(string Setting, IReadOnlyList<string> Scopes)
{
    public const string Global = "global";
    public const string Camera = "camera";

    public bool PerCamera => Scopes.Contains(Camera, StringComparer.Ordinal);
}

/// <summary>A screen the module adds: its id, its route in the web app and where its menu entry goes (<c>main</c>, <c>settings</c> or <c>none</c>).</summary>
public sealed record ModuleScreen(string Id, string Route, string Menu);

/// <summary>A table the module writes. A shared table has a <c>module</c> column, and the module's rows are those that name it.</summary>
public sealed record ModuleTable(string Database, string Table, bool Shared);

/// <summary>A module's declared resources; estimates until <paramref name="Measured"/>. Shown beside the measured figures, never a cap.</summary>
public sealed record ModuleBudget(double MemoryMiB, double CpuShare, double GpuSecondsPerHour, bool Measured);

/// <summary>The hardware a worker must have to run the module, and the hardware it runs better on: <c>cpu</c>, <c>intel_gpu</c>, <c>nvidia</c>.</summary>
public sealed record ModulePlacementNeeds(IReadOnlyList<string> Requires, IReadOnlyList<string> Prefers);

/// <summary>A permission the module needs, by name, at one of three levels: <c>normal</c>, <c>sensitive</c> or <c>privileged</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name is the one the plan's contract gives: a manifest's permissions[] entry.")]
public sealed record ModulePermission(string Name, string Level);

/// <summary>
/// The rules between manifests and the settings catalogue that a schema cannot state. Pure functions, in two parts: a manifest's own
/// problems (<see cref="Own"/>), and its conflicts with the modules already accepted (<see cref="Conflicts"/>). The registry runs both
/// at start and turns off only the module they name: a broken manifest never stops the host or another module.
/// </summary>
public static class ModuleManifestRules
{
    /// <summary>Every problem of the manifests, together: each against the catalogue, and the manifests against each other.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyList<ModuleManifest> manifests, IReadOnlyList<SettingInfo> catalogue, IReadOnlyList<SettingsTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(targets);
        Dictionary<string, SettingInfo> known = catalogue.ToDictionary(info => info.Path, StringComparer.Ordinal);
        Dictionary<string, SettingsTarget> places = targets.ToDictionary(target => target.Id, StringComparer.Ordinal);
        var problems = new List<string>();
        for (int i = 0; i < manifests.Count; i++)
        {
            problems.AddRange(Own(manifests[i], known, places));
            problems.AddRange(Conflicts(manifests[i], [.. manifests.Take(i)]));
        }

        return problems;
    }

    /// <summary>The problems of one manifest alone: its schema, its switch, its settings against the catalogue, and its contributions.</summary>
    public static IReadOnlyList<string> Own(ModuleManifest manifest, IReadOnlyDictionary<string, SettingInfo> known, IReadOnlyDictionary<string, SettingsTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(targets);
        var problems = new List<string>();
        string who = $"The module {manifest.Id}";
        if (manifest.Schema is < 1 or > ModuleManifest.CurrentSchema)
        {
            problems.Add($"{who} has manifest schema {manifest.Schema}; this release reads schema 1 to {ModuleManifest.CurrentSchema}.");
        }

        if (!manifest.Settings.Contains(manifest.Switch.Setting, StringComparer.Ordinal))
        {
            problems.Add($"{who}: its switch {manifest.Switch.Setting} is not among the settings it owns.");
        }

        foreach (string path in manifest.Settings.Where(path => !known.ContainsKey(path)))
        {
            problems.Add($"{who} names the setting {path}, which is not in the settings catalogue.");
        }

        // A module's settings are its own namespace (the switch aside, which may sit with its kind: analysis.demo), so no
        // module can own a core setting or another module's. A path the catalogue grants to this module, named before the rule,
        // is its own too (SettingCatalog.OwnedOutsideNamespace).
        foreach (string path in manifest.Settings.Where(path => path != manifest.Switch.Setting
            && !path.StartsWith(manifest.Id + ".", StringComparison.Ordinal)
            && !(SettingCatalog.OwnedOutsideNamespace.TryGetValue(path, out string? owner) && string.Equals(owner, manifest.Id, StringComparison.Ordinal))))
        {
            problems.Add($"{who} owns the setting {path}, which is outside its namespace {manifest.Id}.*.");
        }

        if (known.TryGetValue(manifest.Switch.Setting, out SettingInfo? info))
        {
            if (!string.Equals(info.Unit, "on/off", StringComparison.Ordinal))
            {
                problems.Add($"{who}: its switch {manifest.Switch.Setting} is not an on/off setting.");
            }

            if (!info.AllowedAt(SettingLayer.Global) || manifest.Switch.PerCamera != info.AllowedAt(SettingLayer.Camera))
            {
                problems.Add($"{who}: the scopes of its switch are not the layers {manifest.Switch.Setting} may be set at.");
            }
        }
        else if (!manifest.Settings.Contains(manifest.Switch.Setting, StringComparer.Ordinal))
        {
            problems.Add($"{who}: its switch {manifest.Switch.Setting} is not in the settings catalogue.");
        }

        problems.AddRange(ModuleContributionRules.Problems(manifest, known, targets));
        problems.AddRange(ModuleDeliveryStepRules.Problems(manifest));
        problems.AddRange(ModuleTier2Rules.Problems(manifest));
        problems.AddRange(ModuleScenesRules.Problems(manifest));
        problems.AddRange(ModuleModelChoiceRules.Problems(manifest));
        problems.AddRange(ModuleIdentitiesRules.Problems(manifest));
        problems.AddRange(ModuleUserAccessRules.Problems(manifest));
        problems.AddRange(ModuleMetricRules.Problems(manifest));
        problems.AddRange(ModuleTableRules.Problems(manifest));
        return problems;
    }

    /// <summary>What a manifest claims that a module accepted before it already has: its id, a setting, its API section or an own table.</summary>
    public static IReadOnlyList<string> Conflicts(ModuleManifest manifest, IReadOnlyList<ModuleManifest> accepted)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(accepted);
        var problems = new List<string>();
        foreach (ModuleManifest other in accepted)
        {
            if (string.Equals(other.Id, manifest.Id, StringComparison.Ordinal))
            {
                problems.Add($"Two manifests have the id {manifest.Id}.");
                continue;
            }

            foreach (string path in manifest.Settings.Where(path => other.Settings.Contains(path, StringComparer.Ordinal)))
            {
                problems.Add($"The setting {path} is claimed by more than one module: {other.Id}, {manifest.Id}.");
            }

            if (Overlap(other.ApiPrefix, manifest.ApiPrefix))
            {
                problems.Add($"The modules {other.Id} and {manifest.Id} claim the same API section: {other.ApiPrefix} and {manifest.ApiPrefix}.");
            }

            problems.AddRange(ModuleTableRules.Conflicts(manifest, other));
            problems.AddRange(ModuleUserAccessRules.Conflicts(manifest, other));
        }

        return problems;
    }

    /// <summary>True when one prefix is the other, or the other's ancestor, segment by segment (<c>/api/v1/demo</c> holds <c>/api/v1/demo/lists</c>, not <c>/api/v1/demox</c>).</summary>
    public static bool Overlap(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        string a = first.TrimEnd('/');
        string b = second.TrimEnd('/');
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            || b.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase);
    }
}
