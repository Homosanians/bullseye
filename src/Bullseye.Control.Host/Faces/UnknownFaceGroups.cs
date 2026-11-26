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

/// <summary>The groups, the most recently seen first.</summary>
public sealed record UnknownFaceGroupsResponse(IReadOnlyList<UnknownFaceGroupModel> Items);

/// <summary>Names a group once: its best faces become a new person's samples, on these lists.</summary>
public sealed record NameFaceGroupRequest(string? Name, IReadOnlyList<string>? ListIds);

/// <summary>
/// The Faces screen's Unknown faces (1h Task 12, D9): faces that named nobody, grouped by likeness (<see cref="UnknownGrouping"/>) at the
/// global match threshold, computed when asked and never stored as people. Only large faces (a small face only links a track), still
/// kept, within their camera's <c>analysis.unknown_face_days</c>, and of cameras the user may watch: a face the user may not see is left
/// out before grouping, so it neither shows nor joins two of their faces into one group (the safe rule). Bounded: the newest
/// <see cref="Scan"/> face vectors are read (<c>embeddings_by_module_time</c>), and at most <see cref="MostFaces"/> of them are grouped.
/// </summary>
public sealed class UnknownFaceGroups(ModuleManifest module, FaceSightingStore store, SettingsStore settings, TimeProvider time)
{
    /// <summary>The most face vectors read, newest first.</summary>
    public const int Scan = 4000;

    /// <summary>The most faces grouped: brute force over at most this many.</summary>
    public const int MostFaces = 600;

    /// <summary>The most faces of a group that become the new person's samples.</summary>
    public const int SamplesFromGroup = 5;

    /// <summary>The groups <paramref name="who"/> may see.</summary>
    public IReadOnlyList<UnknownGroup> Groups(Principal? who, FaceReaders readers)
    {
        ArgumentNullException.ThrowIfNull(readers);
        DateTimeOffset now = time.GetUtcNow();
        var cutoffs = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        var faces = new List<UnknownFace>();
        foreach (FaceSightingStore.UnknownFaceRow row in store.Unknown(module.Id, Scan))
        {
            if (faces.Count == MostFaces)
            {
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

        return UnknownGrouping.Group(faces, settings.ResolveGlobal().Settings.FaceMatchThreshold);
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
/// Naming a group of unknown faces is done once (1h D9): one naming at a time, and a group named in the last <see cref="Remembered"/>
/// answers with the person it made, so a double submit makes one person. Kept in memory: a restart forgets it, but by then the group's
/// faces name the person and the group is gone.
/// </summary>
public sealed class FaceGroupNaming : IDisposable
{
    public void Dispose() => _one.Dispose();

    /// <summary>How long a named group's person is remembered.</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromMinutes(10);

    private const int MostRemembered = 256;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Dictionary<string, (string IdentityId, DateTimeOffset At)> _named = new(StringComparer.Ordinal);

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

    /// <summary>The person a group was named as, while remembered.</summary>
    public string? NamedAs(string groupId, DateTimeOffset now) =>
        _named.TryGetValue(groupId, out (string IdentityId, DateTimeOffset At) held) && now - held.At < Remembered ? held.IdentityId : null;

    /// <summary>Remembers that a group was named.</summary>
    public void Remember(string groupId, string identityId, DateTimeOffset now)
    {
        foreach (string old in _named.Where(each => now - each.Value.At >= Remembered).Select(each => each.Key).ToList())
        {
            _named.Remove(old);
        }

        if (_named.Count >= MostRemembered)
        {
            _named.Remove(_named.MinBy(each => each.Value.At).Key);
        }

        _named[groupId] = (identityId, now);
    }

    /// <summary>The audit words of a naming.</summary>
    public static string AuditWords(string user, string name, string module, int samples) =>
        string.Create(CultureInfo.InvariantCulture, $"{user} named a group of unknown faces \"{name}\" of {module}, from {samples} of its faces.");
}
