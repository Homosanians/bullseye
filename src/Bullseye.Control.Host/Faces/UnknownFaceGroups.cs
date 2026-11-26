using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>A group of unknown faces as the screen shows it (1h D9): how many tracks, first and last seen, the cameras and its best face.</summary>
public sealed record UnknownFaceGroupModel(string Id, int Count, DateTimeOffset FirstAt, DateTimeOffset LastAt, IReadOnlyList<string> Cameras, string CropUrl);

/// <summary>
/// The groups, the most recently seen first. <paramref name="Truncated"/> is true when the bounds cut them short (the newest faces only
/// were grouped): the screen says so.
/// </summary>
public sealed record UnknownFaceGroupsResponse(IReadOnlyList<UnknownFaceGroupModel> Items, bool Truncated);

/// <summary>
/// The bounds of the unknown face groups: the most face vectors read, newest first (<paramref name="Scan"/>), and the most faces grouped
/// (<paramref name="MostFaces"/>). A test may register its own.
/// </summary>
public sealed record UnknownFaceGroupLimits(int Scan, int MostFaces)
{
    /// <summary>What Bullseye uses: 4000 vectors read, 600 faces grouped (brute force).</summary>
    public static UnknownFaceGroupLimits Default { get; } = new(4000, 600);
}

/// <summary>Groups of unknown faces, and whether the bounds cut them short.</summary>
public sealed record UnknownGroups(IReadOnlyList<UnknownGroup> Groups, bool Truncated);

/// <summary>Names a group once: its best faces become a new person's samples, on these lists.</summary>
public sealed record NameFaceGroupRequest(string? Name, IReadOnlyList<string>? ListIds);

/// <summary>
/// The Faces screen's Unknown faces (1h Task 12, D9): faces that named nobody, grouped by likeness (<see cref="UnknownGrouping"/>) at the
/// global match threshold, computed when asked and never stored as people. Only large faces (a small face only links a track), still
/// kept, within their camera's <c>analysis.unknown_face_days</c>, and of cameras the user may watch: a face the user may not see is left
/// out before grouping, so it neither shows nor joins two of their faces into one group (the safe rule). Bounded: the newest
/// <see cref="UnknownFaceGroupLimits.Scan"/> face vectors are read (<c>embeddings_by_module_time</c>), at most
/// <see cref="UnknownFaceGroupLimits.MostFaces"/> of them are grouped, and the answer says when either cut it short.
/// </summary>
public sealed class UnknownFaceGroups(ModuleManifest module, FaceSightingStore store, SettingsStore settings, TimeProvider time,
    UnknownFaceGroupLimits? limits = null)
{
    private readonly UnknownFaceGroupLimits _limits = limits ?? UnknownFaceGroupLimits.Default;

    /// <summary>The most faces of a group that become the new person's samples.</summary>
    public const int SamplesFromGroup = 5;

    /// <summary>The groups <paramref name="who"/> may see.</summary>
    public UnknownGroups Groups(Principal? who, FaceReaders readers)
    {
        ArgumentNullException.ThrowIfNull(readers);
        DateTimeOffset now = time.GetUtcNow();
        var cutoffs = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        var faces = new List<UnknownFace>();
        (IReadOnlyList<FaceSightingStore.UnknownFaceRow> rows, bool scanFull) = store.Unknown(module.Id, _limits.Scan);
        bool truncated = scanFull;
        foreach (FaceSightingStore.UnknownFaceRow row in rows)
        {
            if (faces.Count == _limits.MostFaces)
            {
                truncated = true;
                break;
            }

            JsonObject value = ValueOf(row.Value);
            if (Flag(value, "small") || !readers.MayRead(who, row.CameraId))
            {
                continue;
            }

            if (!cutoffs.TryGetValue(row.CameraId, out DateTimeOffset? cutoff))
            {
                cutoff = FaceRetentionSweep.UnknownCutoff(settings.Resolve(row.CameraId).Settings.UnknownFaceRetention, now);
                cutoffs[row.CameraId] = cutoff;
            }

            if (cutoff is { } before && row.Created < before)
            {
                continue;
            }

            faces.Add(new UnknownFace(row.Id, row.ObjectId, row.CameraId, row.At, Number(value, "quality") ?? 0, row.Vector, row.Model, row.ModelVersion));
        }

        return new UnknownGroups(UnknownGrouping.Group(faces, settings.ResolveGlobal().Settings.FaceMatchThreshold), truncated);
    }

    /// <summary>A group as the screen shows it.</summary>
    public UnknownFaceGroupModel Model(UnknownGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return new UnknownFaceGroupModel(group.Id, group.Tracks, group.Faces.Min(face => face.At), group.Faces.Max(face => face.At),
            [.. group.Faces.Select(face => face.CameraId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            $"{module.ApiPrefix.TrimStart('/')}/unknown-groups/{Uri.EscapeDataString(group.Id)}/crop");
    }

    /// <summary>The tracks whose faces would be enrolled, best face first: each track once.</summary>
    public static IReadOnlyList<string> TracksByBestFace(UnknownGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return [.. group.Faces.OrderByDescending(face => face.Quality).ThenBy(face => face.Id, StringComparer.Ordinal)
            .Select(face => face.ObjectId).Distinct(StringComparer.Ordinal)];
    }

    private static JsonObject ValueOf(string? json)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrEmpty(json) ? "{}" : json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static double? Number(JsonObject value, string key) =>
        value[key] is JsonValue node && node.TryGetValue(out double number) && double.IsFinite(number) ? number : null;

    private static bool Flag(JsonObject value, string key) => value[key] is JsonValue node && node.TryGetValue(out bool flag) && flag;
}

/// <summary>
/// Naming a group of unknown faces is done once (1h D9): one naming at a time, and a group any of whose tracks was in a group named in
/// the last <see cref="Remembered"/> answers with the person it made. So a double submit makes one person, and so does the far end of a
/// named group's chain that the new person's samples do not match (single link joins faces the samples may not reach). Kept in memory,
/// bounded: a restart forgets it.
/// </summary>
public sealed class FaceGroupNaming : IDisposable
{
    /// <summary>How long the tracks of a named group are remembered: as long as unknown faces are kept by default.</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromDays(14);

    private const int MostRemembered = 20_000;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Dictionary<string, (string IdentityId, DateTimeOffset At)> _tracks = new(StringComparer.Ordinal);

    public void Dispose() => _one.Dispose();

    /// <summary>Runs <paramref name="work"/> alone.</summary>
    public async Task<T> AloneAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return work();
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The person a group of these tracks was named as, while remembered; the most recent when several.</summary>
    public string? NamedAs(IEnumerable<string> tracks, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return tracks.Select(track => _tracks.TryGetValue(track, out (string IdentityId, DateTimeOffset At) held) && now - held.At < Remembered ? held : default)
            .Where(held => held.IdentityId is not null)
            .OrderByDescending(held => held.At)
            .Select(held => held.IdentityId)
            .FirstOrDefault();
    }

    /// <summary>Remembers the tracks of a group that was named.</summary>
    public void Remember(IEnumerable<string> tracks, string identityId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        foreach (string old in _tracks.Where(each => now - each.Value.At >= Remembered).Select(each => each.Key).ToList())
        {
            _tracks.Remove(old);
        }

        foreach (string track in tracks)
        {
            if (_tracks.Count >= MostRemembered && !_tracks.ContainsKey(track))
            {
                _tracks.Remove(_tracks.MinBy(each => each.Value.At).Key);
            }

            _tracks[track] = (identityId, now);
        }
    }

    /// <summary>The audit words of a naming.</summary>
    public static string AuditWords(string user, string name, string module, int samples) =>
        string.Create(CultureInfo.InvariantCulture, $"{user} named a group of unknown faces \"{name}\" of {module}, from {samples} of its faces.");
}
