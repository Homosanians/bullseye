using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Modules;

/// <summary>
/// What a module adds to Bullseye's extension points (manifest schema 2). Every point here is <em>additive</em>,
/// so that several modules contribute side by side, in a fixed order (<see cref="AdditivePoint"/>), and none
/// overwrites another. An <em>exclusive</em> point (one provider per camera, such as PTZ with ONVIF as the built-in) is a different
/// kind and will sit beside these, not inside them.
/// </summary>
public sealed record ModuleContributions(IReadOnlyList<ModuleSettingsContribution> Settings)
{
    /// <summary>A module that contributes nothing: every schema 1 manifest.</summary>
    public static ModuleContributions None { get; } = new([]);

    /// <summary>
    /// The filter condition kinds a module may contribute: a condition of one of these is offered, and accepted in a filter that
    /// is written, only while a module that contributes it is on. <c>list_match</c> needs the module's identities and lists; <c>text_match</c>
    /// its tier-2 reads with text; <c>attribute</c> its tier-2 reads of an object's look; <c>describes</c> a text model
    /// to read a sentence with; <c>identity_match</c> its tier-2 reads that name whom or what they are of, and <c>unknown_face</c> those that name no one.
    /// </summary>
    public static IReadOnlySet<string> FilterConditionKinds { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Filters.ListMatchCondition.Name,
        Filters.TextMatchCondition.Name,
        Filters.IdentityMatchCondition.Name,
        Filters.UnknownFaceCondition.Name,
        Filters.AttributeCondition.Name,
        Filters.DescribesCondition.Name,
    };

    /// <summary>The model task a module must name (its manifest's <c>models</c>) to contribute <c>describes</c>: a sentence is read by it.</summary>
    public const string TextModelTask = "text_embed";

    /// <summary>The filter condition kinds the module adds (schema 2): its lists' <c>list_match</c>, its reads' <c>text_match</c>. Empty for most modules.</summary>
    public IReadOnlyList<string> FilterConditions { get; init; } = [];

    /// <summary>The group the filters made for the module's lists sit in (schema 2); null for a module that declares none.</summary>
    public ModuleFilterGroup? FilterGroup { get; init; }

    /// <summary>What the module knows by name (schema 2), for its row in the filter condition <c>identity_match</c>; null for a module that knows none.</summary>
    public ModuleByName? ByName { get; init; }

    public bool IsEmpty => Settings.Count == 0 && FilterConditions.Count == 0 && FilterGroup is null && ByName is null;
}

/// <summary>
/// The group a module's own filters are listed under: its heading, its place and the page the module's lists are on. It has no id of its own: the group's id is the module's, so
/// a module can name no group but its own.
/// </summary>
public sealed record ModuleFilterGroup(string Label, int Order, string Route);

/// <summary>
/// What a module knows by name: what they are called ("People", "Vehicles"), the route of its own API that answers them (<c>GET {prefix}/{Read}</c>,
/// only those the reader may see) and the page they are kept on.
/// </summary>
public sealed record ModuleByName(string Label, string Read, string Route);

/// <summary>
/// Some of a module's own settings, put at one <see cref="SettingsTarget"/>: <paramref name="Title"/> is the card's heading on a
/// page, or the subheading over the rows in a card, a camera-panel group or the module's own tab. Moving them is a change of
/// <paramref name="Target"/> alone.
/// </summary>
public sealed record ModuleSettingsContribution(string Target, string Title, int Order, IReadOnlyList<string> Rows);

/// <summary>What a settings target is: a page (the module adds a card), a card or a camera-panel group (it adds rows), or the module's own tab on Settings › Intelligence.</summary>
public enum SettingsTargetKind
{
    Page,
    Card,
    CameraGroup,
    ModuleTab,
}

/// <summary>One place in the settings UI a module may contribute settings to, from <c>src/Bullseye.Contracts/settings-targets.json</c>.</summary>
public sealed record SettingsTarget(string Id, SettingsTargetKind Kind)
{
    /// <summary>The layer the rows are set at there: a camera-panel group's are the camera's, every other target's the global layer's.</summary>
    public SettingLayer Layer => Kind == SettingsTargetKind.CameraGroup ? SettingLayer.Camera : SettingLayer.Global;
}

/// <summary>
/// An additive extension point's one ordering rule: by the contribution's own order, then by module id. Deterministic, so two modules
/// that contribute to one place always sit in the same order, each beside the other.
/// </summary>
public static class AdditivePoint
{
    /// <summary>The items in the point's order: lowest <c>order</c> first, ties by module id (ordinal).</summary>
    public static IReadOnlyList<(string ModuleId, T Item)> Order<T>(IEnumerable<(string ModuleId, int Order, T Item)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. items.OrderBy(item => item.Order).ThenBy(item => item.ModuleId, StringComparer.Ordinal).Select(item => (item.ModuleId, item.Item))];
    }

    /// <summary>The settings contributions to one target of these modules, in the point's order.</summary>
    public static IReadOnlyList<(string ModuleId, ModuleSettingsContribution Item)> SettingsAt(IEnumerable<ModuleManifest> modules, string target)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return Order(modules.SelectMany(module => module.Contributes.Settings
            .Where(contribution => string.Equals(contribution.Target, target, StringComparison.Ordinal))
            .Select(contribution => (module.Id, contribution.Order, contribution))));
    }
}

/// <summary>
/// The rules of a manifest's contributions that a schema cannot state, one manifest at a time: a module contributes only its
/// own settings, at a known target, at a layer the catalogue allows there, and never its global switch (that is Settings › Modules');
/// one whose lists make filters declares the group they sit in.
/// </summary>
public static class ModuleContributionRules
{
    /// <summary>The schema contributions come with.</summary>
    public const int Schema = 2;

    public static IEnumerable<string> Problems(ModuleManifest manifest, IReadOnlyDictionary<string, SettingInfo> catalogue, IReadOnlyDictionary<string, SettingsTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(targets);
        string who = $"The module {manifest.Id}";
        if (!manifest.Contributes.IsEmpty && manifest.Schema < Schema)
        {
            yield return $"{who} contributes settings, which come with manifest schema {Schema}.";
        }

        foreach (ModuleSettingsContribution contribution in manifest.Contributes.Settings)
        {
            if (!targets.TryGetValue(contribution.Target, out SettingsTarget? target))
            {
                yield return $"{who} contributes settings to {contribution.Target}, which is not a settings target.";
                continue;
            }

            foreach (string row in contribution.Rows)
            {
                if (!manifest.Settings.Contains(row, StringComparer.Ordinal))
                {
                    yield return $"{who} contributes the setting {row} to {target.Id}, which is not one of its own settings.";
                    continue;
                }

                if (string.Equals(row, manifest.Switch.Setting, StringComparison.Ordinal) && target.Layer != SettingLayer.Camera)
                {
                    yield return $"{who} contributes its switch {row} to {target.Id}; the switch is on Settings › Modules, and only a camera's own value is drawn elsewhere.";
                    continue;
                }

                if (catalogue.TryGetValue(row, out SettingInfo? info) && !info.AllowedAt(target.Layer))
                {
                    yield return $"{who} contributes the setting {row} to {target.Id}, but it may not be set at the {target.Layer.ToString().ToLowerInvariant()} layer.";
                }
            }
        }

        foreach (IGrouping<string, ModuleSettingsContribution> twice in manifest.Contributes.Settings.GroupBy(contribution => contribution.Target, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            yield return $"{who} contributes to {twice.Key} twice.";
        }

        if (manifest.Contributes.FilterGroup is not null && Filters.FilterListGroups.Core.Any(group => string.Equals(group.Id, manifest.Id, StringComparison.Ordinal)))
        {
            yield return $"{who} declares a filterGroup, but {manifest.Id} is one of Bullseye's own groups.";
        }

        if (manifest.Contributes.FilterGroup is null && manifest.Contributes.FilterConditions.Contains(Filters.ListMatchCondition.Name, StringComparer.Ordinal))
        {
            // Each of its lists makes a filter, and those are listed under the module, never among people's.
            yield return $"{who} contributes the filter condition {Filters.ListMatchCondition.Name} but declares no filterGroup, so its lists' filters have no group.";
        }

        bool names = manifest.Contributes.FilterConditions.Contains(Filters.IdentityMatchCondition.Name, StringComparer.Ordinal);
        if (names && manifest.Contributes.ByName is null)
        {
            yield return $"{who} contributes the filter condition {Filters.IdentityMatchCondition.Name} but declares no byName, so what it knows has no name in the filter editor.";
        }
        else if (!names && manifest.Contributes.ByName is not null)
        {
            yield return $"{who} declares byName but does not contribute the filter condition {Filters.IdentityMatchCondition.Name}, so its row is never drawn.";
        }

        if (manifest is { Contributes.ByName: { } known, Identities: { } served } && !string.Equals(known.Read, served.Route, StringComparison.Ordinal))
        {
            yield return $"{who} reads its known things at {known.Read}, but its identities are served at {served.Route}.";
        }

        if (names)
        {
            foreach (string problem in NamingProblems(manifest))
            {
                yield return $"{who} contributes the filter condition {Filters.IdentityMatchCondition.Name} but {problem}";
            }
        }

        foreach (string kind in manifest.Contributes.FilterConditions)
        {
            if (!ModuleContributions.FilterConditionKinds.Contains(kind))
            {
                yield return $"{who} contributes the filter condition {kind}, which is not one a module may contribute.";
            }
            else if (kind == Filters.ListMatchCondition.Name && manifest.Identities is null
                && !manifest.Tables.Any(table => table is { Database: "control", Table: "lists", Shared: true }))
            {
                // A module has lists through the core's identities (plates) or its own API on the shared lists table.
                yield return $"{who} contributes the filter condition {kind} but declares no identities and no lists table, so it has no lists.";
            }
            else if (kind == Filters.TextMatchCondition.Name && manifest.Tier2 is not { Text: true })
            {
                yield return $"{who} contributes the filter condition {kind} but reads no text, so it has none to match.";
            }
            else if (kind is Filters.IdentityMatchCondition.Name or Filters.UnknownFaceCondition.Name && manifest.Tier2 is null)
            {
                yield return $"{who} contributes the filter condition {kind} but declares no tier-2 work, so it reads no one.";
            }
            else if (kind == Filters.AttributeCondition.Name && manifest.Tier2 is null)
            {
                yield return $"{who} contributes the filter condition {kind} but declares no tier-2 work, so it reads no attributes.";
            }
            else if (kind == Filters.DescribesCondition.Name && (manifest.Tier2 is null || !manifest.Models.Contains(ModuleContributions.TextModelTask, StringComparer.Ordinal)))
            {
                yield return $"{who} contributes the filter condition {kind} but names no {ModuleContributions.TextModelTask} model or no tier-2 work, so it reads no sentence.";
            }
        }
    }

    /// <summary>
    /// Why a filter by name could never tell of what the module knows. The shared ingest names a read by its text, among the identities the
    /// core keeps for the module; a module with an ingest of its own (<see cref="ModuleTier2.OwnIngest"/>) decides itself, and keeps whom it
    /// knows in the shared table. Either way a notice comes of an event of our detector's.
    /// </summary>
    private static IEnumerable<string> NamingProblems(ModuleManifest manifest)
    {
        if (manifest.Tier2 is not { } tier2)
        {
            // Said with the other kinds that need tier-2 work.
            yield break;
        }

        if (tier2.OwnIngest)
        {
            if (manifest.Identities is null && !manifest.Tables.Any(table => table is { Database: "control", Table: "identities", Shared: true }))
            {
                yield return "declares no identities and no identities table, so it knows no one to name.";
            }
        }
        else
        {
            if (manifest.Identities is null)
            {
                yield return "declares no identities, so no read of it names one: the shared table alone needs an ingest of the module's own (tier2.ownIngest).";
            }

            if (!tier2.Text)
            {
                yield return "reads no text (tier2.text), which is all the shared ingest names a read by.";
            }
        }

        if (tier2.Event?.StartsWith(Analysis.AnalysisSources.ServerAnalytics + ".", StringComparison.Ordinal) != true)
        {
            yield return $"its reads make no {Analysis.AnalysisSources.ServerAnalytics} event (tier2.event), so no notice comes of one.";
        }
    }
}
