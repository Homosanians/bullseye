namespace Bullseye.Control.Domain.Ptz;

/// <summary>Where a preset is kept.</summary>
public enum PtzPresetKind
{
    /// <summary>A slot on the camera, known by the camera's token.</summary>
    Camera,

    /// <summary>Coordinates stored in Bullseye; the camera holds nothing.</summary>
    Position,
}

/// <summary>
/// The keys presets are known by in Bullseye and in the API: <c>slot:&lt;token&gt;</c> for a camera's slot, <c>pos:&lt;id&gt;</c> for a
/// stored position. The key of the stored home position is <see cref="Home"/>. Duplicates are found by key (that is, by token), never by name.
/// </summary>
public static class PtzKeys
{
    public const string Home = "pos:home";

    public const int MaxLength = 96;

    public static string Slot(string token) => "slot:" + token;

    public static string Position(string id) => "pos:" + id;

    public static bool IsValid(string? key) =>
        key is { Length: <= MaxLength }
        && ((key.StartsWith("slot:", StringComparison.Ordinal) && key.Length > 5) || (key.StartsWith("pos:", StringComparison.Ordinal) && key.Length > 4))
        && !key.Any(char.IsControl);

    /// <summary>The camera's token of a slot key; null for any other key.</summary>
    public static string? TokenOf(string key) => key.StartsWith("slot:", StringComparison.Ordinal) ? key[5..] : null;

    /// <summary>True for a token this box will keep: not empty, not long, no control character.</summary>
    public static bool IsKeepable(string? token) => token is { Length: > 0 and <= MaxLength - 5 } && !token.Any(char.IsControl);
}

/// <summary>A preset as Bullseye keeps it.</summary>
/// <param name="Name">The name in Bullseye. A rename changes this and nothing on the camera.</param>
/// <param name="CameraName">The name the camera gave the slot when last seen, to tell when it kept a name of its own.</param>
/// <param name="LastSeen">When the camera last listed the slot; null for a stored position.</param>
/// <param name="Missing">The camera no longer lists the slot.</param>
public sealed record StoredPreset(
    string Key,
    PtzPresetKind Kind,
    string Name,
    PtzPoint? Position,
    string? CameraName,
    DateTimeOffset? LastSeen,
    bool Missing,
    DateTimeOffset Created);

/// <summary>A preset the camera lists.</summary>
public sealed record CameraPreset(string Token, string? Name, PtzPoint? Position);

/// <summary>What merging the camera's list into Bullseye's did: the whole list to show, and the rows to write.</summary>
public sealed record PresetMerge(IReadOnlyList<StoredPreset> Presets, IReadOnlyList<StoredPreset> Changed, IReadOnlyList<string> Imported, IReadOnlyList<string> Vanished);

/// <summary>
/// The camera's presets and Bullseye's names for them, joined by token (spec rules 2 and 7). The camera's list is read afresh
/// each time and decides what exists: a slot it no longer lists is marked <see cref="StoredPreset.Missing"/> (kept, so the
/// name is not lost if it returns), a slot new to Bullseye is imported under the camera's name, and a slot Bullseye has a name for keeps that name
/// whatever the camera calls it.
/// </summary>
public static class PtzPresetMerge
{
    public static PresetMerge Merge(IReadOnlyList<StoredPreset> stored, IReadOnlyList<CameraPreset> camera, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(camera);
        var byKey = stored.ToDictionary(preset => preset.Key, StringComparer.Ordinal);
        var result = new List<StoredPreset>();
        var changed = new List<StoredPreset>();
        var imported = new List<string>();
        var vanished = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (CameraPreset listed in camera.Where(preset => PtzKeys.IsKeepable(preset.Token)))
        {
            string key = PtzKeys.Slot(listed.Token);
            if (!seen.Add(key))
            {
                continue;
            }

            string cameraName = CleanName(listed.Name) ?? $"Preset {listed.Token}";
            if (byKey.TryGetValue(key, out StoredPreset? known))
            {
                StoredPreset updated = known with { CameraName = cameraName, Position = listed.Position ?? known.Position, LastSeen = now, Missing = false };
                result.Add(updated);
                if (updated != known)
                {
                    changed.Add(updated);
                }
            }
            else
            {
                var added = new StoredPreset(key, PtzPresetKind.Camera, cameraName, listed.Position, cameraName, now, false, now);
                result.Add(added);
                changed.Add(added);
                imported.Add(key);
            }
        }

        foreach (StoredPreset preset in stored)
        {
            if (preset.Kind == PtzPresetKind.Camera && !seen.Contains(preset.Key))
            {
                StoredPreset gone = preset with { Missing = true };
                result.Add(gone);
                if (!preset.Missing)
                {
                    changed.Add(gone);
                    vanished.Add(preset.Key);
                }
            }
            else if (preset.Kind == PtzPresetKind.Position)
            {
                result.Add(preset);
            }
        }

        return new PresetMerge([.. result.OrderBy(preset => preset.Kind).ThenBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(preset => preset.Key, StringComparer.Ordinal)], changed, imported, vanished);
    }

    /// <summary>The longest name Bullseye keeps for a preset.</summary>
    public const int MaxNameLength = 80;

    /// <summary>
    /// A name a camera gave, made safe to keep and show: control characters out, white space trimmed, at most <see cref="MaxNameLength"/> characters.
    /// Null when nothing is left. A camera's words are untrusted.
    /// </summary>
    public static string? CleanName(string? name)
    {
        if (name is null)
        {
            return null;
        }

        string clean = new([.. name.Where(character => !char.IsControl(character))]);
        clean = clean.Trim();
        if (clean.Length > MaxNameLength)
        {
            clean = clean[..MaxNameLength].TrimEnd();
        }

        return clean.Length == 0 ? null : clean;
    }

    /// <summary>
    /// What the camera made of a name it was given: true when it kept another one. A camera with fixed slots reports
    /// <c>Preset003</c> for the name "Front gate". Bullseye keeps its own name either way; this only lets the answer say so.
    /// </summary>
    public static bool CameraKeptAnotherName(string asked, string? listed) =>
        listed is not null && !string.Equals(asked.Trim(), listed.Trim(), StringComparison.Ordinal);
}
