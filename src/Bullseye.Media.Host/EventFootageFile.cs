using System.Text.Json;

namespace Bullseye.Media.Host;

/// <summary>
/// The event footage set the media core holds (<see cref="EventFootageSet"/>), kept beside <see cref="AppliedConfigurationFile"/>
/// so that after a restart the footage of counted events stays protected before the control plane has connected, or without
/// it (a storage decision). Camera ids and times are no secret: the file is plain JSON, owner-only like the rest of the data directory.
/// Saving is as <see cref="AppliedConfigurationFile"/> saves: a new file, flushed to the disk, moved over the old one. Not safe
/// for two savers at once: the caller keeps saves apart.
/// </summary>
public sealed class EventFootageFile
{
    public const string FileName = "event-footage.json";

    /// <summary>The layout of the file. A file of another one (a newer release's) loads as unreadable.</summary>
    public const int Format = 1;

    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions Json = new() { RespectRequiredConstructorParameters = true };

    private readonly string _path;
    private readonly ILogger? _logger;

    /// <param name="path">The file; its directory is made when it is missing.</param>
    /// <param name="logger">Where a skipped sync of the directory is said, at Debug; null says nothing.</param>
    public EventFootageFile(string path, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = Path.GetFullPath(path);
        _logger = logger;
    }

    /// <summary>The file beside <paramref name="configuration"/>'s, in the same data directory.</summary>
    public static EventFootageFile Beside(AppliedConfigurationFile configuration, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new EventFootageFile(Path.Combine(Path.GetDirectoryName(configuration.FilePath)!, FileName), logger);
    }

    public string FilePath => _path;

    /// <exception cref="IOException">The file could not be written; the one before, if any, is as it was.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    /// <param name="set">The set the core holds.</param>
    /// <param name="dropped">The ranges that left it and still protect (<see cref="DroppedRanges"/>), so a restart inside their window keeps them.</param>
    public void Save(EventFootageSet set, IReadOnlyList<DroppedRange>? dropped = null)
    {
        ArgumentNullException.ThrowIfNull(set);
        var model = new Model(
            Format,
            set.Digest.ToArray(),
            [.. set.Cameras.Select(camera => new CameraModel(camera.CameraId, [.. camera.StartsMs], [.. camera.EndsMs], camera.OpenFromMs, camera.AlertStartsMs is null ? null : [.. camera.AlertStartsMs], camera.AlertEndsMs is null ? null : [.. camera.AlertEndsMs], camera.AlertOpenFromMs))])
        {
            Dropped = dropped is { Count: > 0 }
                ? [.. dropped.Select(range => new DroppedModel(range.CameraId, range.Start.UtcTicks, range.End?.UtcTicks, range.Until.UtcTicks))]
                : null,
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(model, Json);

        string directory = Path.GetDirectoryName(_path)!;
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, OwnerOnlyDirectory);
            options.UnixCreateMode = OwnerOnlyFile;
        }

        string temporary = _path + ".new";
        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
        AppliedConfigurationFile.SyncDirectory(directory, _logger);
    }

    /// <summary>
    /// The set saved last; <see cref="EventFootageSet.None"/> when there is none (<paramref name="unreadable"/> false) or when
    /// the file is there and cannot be used (true): damaged, cut short, of another format, or a set the core would refuse.
    /// Never throws.
    /// </summary>
    public EventFootageSet Load(out bool unreadable) => Load(out unreadable, out _);

    /// <summary>As <see cref="Load(out bool)"/>, with the ranges that had left the set and still protected when it was saved; none when unreadable.</summary>
    public EventFootageSet Load(out bool unreadable, out IReadOnlyList<DroppedRange> dropped)
    {
        unreadable = false;
        dropped = [];
        try
        {
            if (!File.Exists(_path))
            {
                return EventFootageSet.None;
            }

            if (JsonSerializer.Deserialize<Model>(File.ReadAllBytes(_path), Json) is { Format: Format, Cameras: { } cameras } model
                && !cameras.Exists(camera => camera is null)
                && EventFootageSet.Create(model.Digest ?? [], [.. cameras.Select(camera => new EventFootageCamera(camera.CameraId, camera.StartsMs, camera.EndsMs, camera.OpenFromMs, camera.AlertStartsMs, camera.AlertEndsMs, camera.AlertOpenFromMs))], out _) is { } set)
            {
                // A held range that makes no sense is left out; it only ever adds protection, for a while.
                dropped = [.. (model.Dropped ?? [])
                    .Where(range => range is { CameraId.Length: > 0 } && range.StartTicks >= 0 && range.EndTicks is null or >= 0 && range.UntilTicks >= 0
                        && range.StartTicks <= DateTimeOffset.MaxValue.UtcTicks && (range.EndTicks ?? 0) <= DateTimeOffset.MaxValue.UtcTicks && range.UntilTicks <= DateTimeOffset.MaxValue.UtcTicks)
                    .Select(range => new DroppedRange(
                        range.CameraId,
                        new DateTimeOffset(range.StartTicks, TimeSpan.Zero),
                        range.EndTicks is { } end ? new DateTimeOffset(end, TimeSpan.Zero) : null,
                        new DateTimeOffset(range.UntilTicks, TimeSpan.Zero)))];
                return set;
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Below: what cannot be used is not there.
        }

        unreadable = true;
        return EventFootageSet.None;
    }

    private sealed record Model(int Format, byte[]? Digest, List<CameraModel> Cameras)
    {
        /// <summary>Absent in a file saved before Events only, or with nothing held.</summary>
        public List<DroppedModel>? Dropped { get; init; }
    }

    private sealed record DroppedModel(string CameraId, long StartTicks, long? EndTicks, long UntilTicks);

    // Absent and null both mean no open range.
    private sealed record CameraModel(
        string CameraId,
        List<long> StartsMs,
        List<long> EndsMs,
        long? OpenFromMs = null,
        List<long>? AlertStartsMs = null,
        List<long>? AlertEndsMs = null,
        long? AlertOpenFromMs = null);
}
