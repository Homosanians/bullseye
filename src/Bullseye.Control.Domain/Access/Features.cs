namespace Bullseye.Control.Domain.Access;

/// <summary>
/// How far a user may use one feature (permissions layer 1), in rising order: not at all, look, or change. A
/// feature is a part of the app that is not one camera's: the core's cases, or a module's own (its manifest's <c>userAccess</c>).
/// Camera permissions and scopes still say whose footage a feature shows.
/// </summary>
public enum FeatureLevel
{
    None,
    View,
    Manage,
}

/// <summary>
/// What a feature's level is by default, by preset, when nobody chose one: <paramref name="ViewOnly"/> for a "view only" user, and
/// <paramref name="LiveOnly"/> for a "live only" one. Full is an admin, who always manages. A custom set takes view only's default when it
/// holds Playback and live only's when it does not.
/// </summary>
public sealed record FeatureDefaults(FeatureLevel ViewOnly, FeatureLevel LiveOnly);

/// <summary>
/// A feature users are given a level of: its id (<c>cases</c>, or a module's <c>userAccess.feature</c>) and its defaults. The core
/// declares <see cref="FeatureRules.Cases"/>; a module declares its own in its manifest, so the core names none.
/// </summary>
public sealed record UserFeature(string Id, FeatureDefaults Defaults);

/// <summary>Pure rules over feature levels: the defaults, a user's level, the wire names.</summary>
public static class FeatureRules
{
    /// <summary>The core's cases: view is the user's own cases (make, change, share, delete), manage is every case.</summary>
    public static UserFeature Cases { get; } = new("cases", new FeatureDefaults(FeatureLevel.View, FeatureLevel.None));

    /// <summary>The features the core declares itself; the modules' come from their manifests.</summary>
    public static IReadOnlyList<UserFeature> Core { get; } = [Cases];

    /// <summary>
    /// A feature's level for a user nobody chose one for: manage for an admin; else the default of the user's preset, a custom set
    /// counting as view only when it holds Playback and as live only when it does not (the migration of 2026-11-11: nobody gains or
    /// loses much).
    /// </summary>
    public static FeatureLevel DefaultFor(UserFeature feature, Role role, Permissions set)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (role == Role.Admin)
        {
            return FeatureLevel.Manage;
        }

        return PermissionRules.LevelOf(role, set) switch
        {
            AccessLevel.ViewOnly => feature.Defaults.ViewOnly,
            AccessLevel.LiveOnly => feature.Defaults.LiveOnly,
            _ => PermissionRules.Holds(set, Permissions.Playback) ? feature.Defaults.ViewOnly : feature.Defaults.LiveOnly,
        };
    }

    /// <summary>The user's level of a feature: none for <see cref="User.Nobody"/>, manage for an admin, else the one stored for them, else the default.</summary>
    public static FeatureLevel LevelOf(User user, UserFeature feature)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(feature);
        if (user.IsNobody)
        {
            return FeatureLevel.None;
        }

        if (user.Role == Role.Admin)
        {
            return FeatureLevel.Manage;
        }

        return user.Features.TryGetValue(feature.Id, out FeatureLevel chosen) && Enum.IsDefined(chosen)
            ? chosen
            : DefaultFor(feature, user.Role, user.Permissions);
    }

    /// <summary>The wire names: <c>none</c>, <c>view</c>, <c>manage</c>.</summary>
    public static string WireName(FeatureLevel level) => level switch
    {
        FeatureLevel.View => "view",
        FeatureLevel.Manage => "manage",
        _ => "none",
    };

    public static bool TryParse(string? wireName, out FeatureLevel level)
    {
        level = wireName switch
        {
            "none" => FeatureLevel.None,
            "view" => FeatureLevel.View,
            "manage" => FeatureLevel.Manage,
            _ => (FeatureLevel)(-1),
        };
        return Enum.IsDefined(level);
    }
}

/// <summary>
/// The feature levels chosen for one user, by feature id: a read-only map compared by its entries, so two users with the same choices
/// are equal (records compare their members) and it prints as stored, <c>cases=manage,plates=view</c>.
/// </summary>
public sealed class FeatureLevelDictionary : IReadOnlyDictionary<string, FeatureLevel>, IEquatable<FeatureLevelDictionary>
{
    private readonly SortedDictionary<string, FeatureLevel> _levels;

    public FeatureLevelDictionary(IEnumerable<KeyValuePair<string, FeatureLevel>>? levels = null)
    {
        _levels = new SortedDictionary<string, FeatureLevel>(StringComparer.Ordinal);
        foreach ((string id, FeatureLevel level) in levels ?? [])
        {
            _levels[id] = level;
        }
    }

    /// <summary>No level chosen: every feature follows the preset.</summary>
    public static FeatureLevelDictionary None { get; } = new();

    public int Count => _levels.Count;

    public IEnumerable<string> Keys => _levels.Keys;

    public IEnumerable<FeatureLevel> Values => _levels.Values;

    public FeatureLevel this[string key] => _levels[key];

    public bool ContainsKey(string key) => _levels.ContainsKey(key);

    public bool TryGetValue(string key, out FeatureLevel value) => _levels.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<string, FeatureLevel>> GetEnumerator() => _levels.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(FeatureLevelDictionary? other) => other is not null && _levels.SequenceEqual(other._levels);

    public override bool Equals(object? obj) => obj is FeatureLevelDictionary other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach ((string id, FeatureLevel level) in _levels)
        {
            hash.Add(id, StringComparer.Ordinal);
            hash.Add(level);
        }

        return hash.ToHashCode();
    }

    /// <summary>As stored: <c>cases=manage,plates=view</c>, by feature id in ordinal order.</summary>
    public override string ToString() => string.Join(',', _levels.Select(entry => $"{entry.Key}={FeatureRules.WireName(entry.Value)}"));
}
