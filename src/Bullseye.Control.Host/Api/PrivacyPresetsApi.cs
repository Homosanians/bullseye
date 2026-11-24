using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Privacy;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>One starting value of a preset, as the settings API takes it, and why.</summary>
public sealed record PresetValueModel(string Path, JsonElement Value, string Reason);

/// <summary>A jurisdiction preset (1h D12). <paramref name="Verified"/> is false until a qualified person has checked it.</summary>
public sealed record PresetModel(
    string Id, string Name, bool Verified, bool HostedSearch, string Summary, IReadOnlyList<PresetValueModel> Values, IReadOnlyList<string> Sources);

/// <summary>Every preset, and the notice that goes with them: not legal advice, and the owner's responsibility.</summary>
public sealed record PresetsModel(string Notice, IReadOnlyList<PresetModel> Presets);

/// <summary>
/// The jurisdiction presets (1h Task 10, D12): the list, and what a settings save does with them. The choice is <c>privacy.jurisdiction</c>
/// through the settings API. Choosing a preset sets the values still at their starting value in the same save; a save that takes a value
/// beyond the chosen preset is refused (409 <see cref="Problems.BeyondPreset"/>) until it is sent with <c>confirmBeyondPreset</c>, then
/// audited with the user, the setting and both values. Nothing is ever locked.
/// </summary>
public static class PrivacyPresetsApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("privacy/presets", () => Results.Ok(new PresetsModel(
            JurisdictionPresets.Notice,
            [
                .. JurisdictionPresets.All.Select(preset => new PresetModel(
                    preset.Id,
                    preset.Name,
                    preset.Verified,
                    preset.HostedSearch,
                    preset.Summary,
                    [.. preset.Values.Select(value => new PresetValueModel(value.Path, value.Value, value.Reason))],
                    preset.Sources)),
            ])))
        .WithName("GetPrivacyPresets").WithTags("Settings")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<PresetsModel>();
    }

    /// <summary>
    /// What a save will do with the presets, worked out on <paramref name="stored"/>: the values to save (the request's, and on the global
    /// layer the chosen preset's starting values the request does not name), the settings it takes beyond the preset in effect after it, and
    /// whether it chooses another preset. A request the codec refuses is left as it is: the save reports it.
    /// </summary>
    internal static PresetPlan Plan(StoredSettings stored, string? cameraId, Dictionary<string, JsonElement> values, IReadOnlyList<string>? inherit)
    {
        EffectiveSettings before = Resolve(stored, cameraId, Layer(stored, cameraId));
        if (Proposed(stored, cameraId, values, inherit) is not { } after)
        {
            return new PresetPlan(values, [], false, before, before.Jurisdiction);
        }

        bool chooses = cameraId is null && !string.Equals(after.Jurisdiction, before.Jurisdiction, StringComparison.Ordinal);
        if (chooses)
        {
            Dictionary<string, JsonElement> merged = new(values, StringComparer.Ordinal);
            foreach ((string path, JsonElement value) in JurisdictionPresets.Choose(before, before.Jurisdiction, after.Jurisdiction))
            {
                if (!values.ContainsKey(path) && inherit?.Contains(path) != true)
                {
                    merged[path] = value;
                }
            }

            values = merged;
            after = Proposed(stored, cameraId, values, inherit) ?? after;
        }

        return new PresetPlan(values, JurisdictionPresets.Beyond(before, after, after.Jurisdiction), chooses, before, after.Jurisdiction);
    }

    /// <summary>The refusal of a save beyond the preset, one field error per setting.</summary>
    internal static IResult Refusal(PresetPlan plan)
    {
        JurisdictionPreset preset = JurisdictionPresets.Find(plan.Preset)!;
        return Problems.Of(
            StatusCodes.Status409Conflict,
            Problems.BeyondPreset,
            "Beyond the jurisdiction preset",
            $"Nothing was saved. The {preset.Name} preset suggests less; send the change again with confirmBeyondPreset to save it.",
            errors: [.. plan.Beyond.Select(path => new FieldError(path, $"Beyond the {preset.Name} preset, which suggests {Suggested(preset, path)}."))]);
    }

    /// <summary>The audit rows of a saved change: the preset chosen with what it set, and each value taken beyond the preset with both values.</summary>
    internal static void Audit(HttpContext context, string? cameraId, PresetPlan plan, StoredSettings after)
    {
        EffectiveSettings now = Resolve(after, cameraId, Layer(after, cameraId));
        string user = context.SignedInUser()?.Name ?? "-";
        string where = cameraId is null ? string.Empty : " for " + (context.RequestServices.GetService<CameraStore>()?.Find(cameraId)?.Name ?? cameraId);
        if (plan.Chooses)
        {
            string chosen = JurisdictionPresets.Find(now.Jurisdiction)?.Name is { } name ? $"the {name} preset" : "no preset";
            string[] set = [.. JurisdictionPresets.Paths
                .Where(path => JurisdictionPresets.Describe(plan.Before, path) != JurisdictionPresets.Describe(now, path))
                .Select(path => $"{path} from {JurisdictionPresets.Describe(plan.Before, path)} to {JurisdictionPresets.Describe(now, path)}")];
            string what = set.Length == 0 ? "no privacy setting changed" : string.Join(", ", set);
            context.Record(context.Audit(AuditActions.SettingsChanged, $"{user} chose {chosen}: {what}.", target: SettingPaths.Jurisdiction));
        }

        if (JurisdictionPresets.Find(now.Jurisdiction) is not { } preset)
        {
            return;
        }

        foreach (string path in plan.Beyond)
        {
            context.Record(context.Audit(
                AuditActions.SettingsChanged,
                $"{user} went beyond the {preset.Name} preset{where}: {path} from {JurisdictionPresets.Describe(plan.Before, path)} to {JurisdictionPresets.Describe(now, path)}; the preset suggests {Suggested(preset, path)}.",
                cameraId,
                target: path));
        }
    }

    private static string Suggested(JurisdictionPreset preset, string path)
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Apply(SettingsLayer.Empty, new Dictionary<string, JsonElement> { [path] = preset.ValueOf(path) }, problems);
        return JurisdictionPresets.Describe(SettingsResolver.Resolve(BuiltInDefaults.Settings, layer).Settings, path);
    }

    private static SettingsLayer Layer(StoredSettings stored, string? cameraId) =>
        cameraId is null ? stored.Global : stored.Cameras.GetValueOrDefault(cameraId, SettingsLayer.Empty);

    private static EffectiveSettings Resolve(StoredSettings stored, string? cameraId, SettingsLayer layer) =>
        (cameraId is null ? SettingsResolver.Resolve(BuiltInDefaults.Settings, layer) : SettingsResolver.Resolve(BuiltInDefaults.Settings, stored.Global, layer)).Settings;

    private static EffectiveSettings? Proposed(StoredSettings stored, string? cameraId, Dictionary<string, JsonElement> values, IReadOnlyList<string>? inherit)
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Apply(Layer(stored, cameraId), values, problems);
        foreach (string? path in inherit ?? [])
        {
            if (path is not null && SettingsCodec.IsSetting(path))
            {
                layer = SettingsCodec.Inherit(layer, path);
            }
        }

        return problems.Count == 0 ? Resolve(stored, cameraId, layer) : null;
    }
}

/// <summary>What a settings save does with the presets (<see cref="PrivacyPresetsApi.Plan"/>).</summary>
/// <param name="Values">The values to save: the request's, with the chosen preset's starting values added.</param>
/// <param name="Beyond">The settings the save takes beyond the preset in effect after it.</param>
/// <param name="Chooses">Whether the save chooses another preset (or none).</param>
/// <param name="Before">The settings of the layer's scope before the save.</param>
/// <param name="Preset">The preset in effect after the save: what <paramref name="Beyond"/> is measured against.</param>
internal sealed record PresetPlan(Dictionary<string, JsonElement> Values, IReadOnlyList<string> Beyond, bool Chooses, EffectiveSettings Before, string Preset);
