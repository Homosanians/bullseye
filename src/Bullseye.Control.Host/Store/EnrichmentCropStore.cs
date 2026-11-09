using System.Globalization;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The one owner of <c>&lt;data&gt;/crops/</c> (VMS-1; 1f D12): the pictures the modules' enrichments name, plates now and faces next, each
/// module in a folder of its own. A crop is <c>&lt;module&gt;/&lt;owner&gt;/&lt;yyyy-MM-dd&gt;/&lt;name&gt;.jpg</c> (the owner a camera id,
/// or a module's own grouping, such as a gallery), and that path is the <c>crop_ref</c> a row keeps. A crop may have a context picture
/// beside it, <c>&lt;name&gt;.context.jpg</c> (a plate's vehicle), which goes wherever the crop goes. A ref is served or deleted only when
/// it has exactly that shape and resolves inside the folder, so no ref can name a file outside it.
/// <para>
/// A module given a cap (<see cref="CapOf"/>) is held under it: past it its oldest day goes, on every owner, until it is under again;
/// when its newest day alone is over, that day's oldest files go, never the one just written. A row whose file went that way keeps its
/// ref, and its picture answers 404. A module without a cap (a gallery) is never thinned. Files that no row names (a crash between a
/// commit and a file delete) are found by <see cref="Tier2.EnrichmentCropSweep"/>.
/// </para>
/// </summary>
public sealed partial class EnrichmentCropStore : IEnrichmentCrops
{
    /// <summary>The folder's name under the data directory.</summary>
    public const string FolderName = "crops";

    /// <summary>The ending of a context picture's name.</summary>
    public const string ContextSuffix = ".context.jpg";

    private const string Jpeg = ".jpg";

    private readonly Lock _gate = new();
    private readonly ILogger _logger;
    private readonly IReadOnlyDictionary<string, long> _caps;
    private readonly Dictionary<string, long> _bytes = new(StringComparer.Ordinal);

    /// <param name="caps">The cap of each module that has one, in bytes (D12: plates 512 MiB).</param>
    public EnrichmentCropStore(string dataDirectory, ILoggerFactory loggers, IReadOnlyDictionary<string, long>? caps = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(loggers);
        Folder = Path.GetFullPath(Path.Combine(dataDirectory, FolderName));
        _caps = caps ?? new Dictionary<string, long>(StringComparer.Ordinal);
        if (_caps.Any(cap => !SegmentShape().IsMatch(cap.Key) || cap.Value <= 0))
        {
            throw new ArgumentException("A cap is a module id and a positive number of bytes.", nameof(caps));
        }

        _logger = loggers.CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>The folder, as a full path.</summary>
    public string Folder { get; }

    /// <summary>The modules that have a cap.</summary>
    public IEnumerable<string> CappedModules => _caps.Keys;

    /// <summary>A module's cap in bytes; null when it has none.</summary>
    public long? CapOf(string module) => _caps.TryGetValue(module, out long cap) ? cap : null;

    /// <summary>The ref a crop is kept under, written or not.</summary>
    /// <exception cref="ArgumentException">The module, owner or name cannot be part of a path.</exception>
    public static string ReferenceOf(string module, string owner, DateTimeOffset day, string name)
    {
        if (!SegmentShape().IsMatch(module ?? string.Empty) || !SegmentShape().IsMatch(owner ?? string.Empty) || !NameShape().IsMatch(name ?? string.Empty))
        {
            throw new ArgumentException("A crop is kept under a module id, an owner and a name of letters, digits, '-' and '_'.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{module}/{owner}/{day.UtcDateTime:yyyy-MM-dd}/{name}{Jpeg}");
    }

    /// <summary>The ref of a crop's context picture.</summary>
    /// <exception cref="ArgumentException">The ref is not a crop's.</exception>
    public static string ContextOf(string reference)
    {
        if (!IsCrop(reference))
        {
            throw new ArgumentException("Not a crop's ref.", nameof(reference));
        }

        return string.Concat(reference.AsSpan(0, reference.Length - Jpeg.Length), ContextSuffix);
    }

    /// <summary>True for a ref of a crop (not of a context picture) of this store's shape.</summary>
    public static bool IsCrop(string? reference) => reference is not null && RefShape().IsMatch(reference) && !reference.EndsWith(ContextSuffix, StringComparison.Ordinal);

    /// <summary>Writes a crop, and its context picture when one is given, through files beside them that are moved over them.</summary>
    /// <returns>The crop's ref, for the row's <c>crop_ref</c>.</returns>
    /// <exception cref="ArgumentException">The module, owner or name cannot be part of a path.</exception>
    public string Write(string module, string owner, DateTimeOffset day, string name, ReadOnlySpan<byte> jpeg, ReadOnlySpan<byte> context = default)
    {
        string reference = ReferenceOf(module, owner, day, name);
        string path = Resolve(reference)!;
        lock (_gate)
        {
            long added = WriteFile(path, jpeg);
            if (!context.IsEmpty)
            {
                added += WriteFile(Resolve(ContextOf(reference))!, context);
            }

            if (_caps.TryGetValue(module, out long cap))
            {
                long before = _bytes.TryGetValue(module, out long held) ? held : Measure(module) - added;
                _bytes[module] = before + added;
                if (_bytes[module] > cap)
                {
                    KeepUnderCapLocked(module, cap, keep: path);
                }
            }
        }

        return reference;
    }

    /// <summary>The full path of a ref's file; null when the ref is not one this store makes, or its file is gone.</summary>
    public string? PathOf(string reference)
    {
        string? path = Resolve(reference);
        return path is not null && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Deletes the files of the refs, each crop with its context picture. A ref this store does not make, or a file already gone, is
    /// passed over.
    /// </summary>
    public void Delete(IReadOnlyList<string> cropRefs)
    {
        ArgumentNullException.ThrowIfNull(cropRefs);
        lock (_gate)
        {
            foreach (string reference in cropRefs)
            {
                if (Resolve(reference) is not { } path)
                {
                    continue;
                }

                DeleteFile(path);
                if (IsCrop(reference))
                {
                    DeleteFile(Resolve(ContextOf(reference))!);
                }
            }

            // Measured again at the next write: what a delete freed is not worth a walk now.
            _bytes.Clear();
        }
    }

    /// <summary>
    /// Every crop's ref (context pictures left out) last written before <paramref name="before"/>, with the context pictures whose crop
    /// is gone: what the orphan sweep checks against the rows. A folder that cannot be listed is passed over.
    /// </summary>
    public IReadOnlyList<string> WrittenBefore(DateTimeOffset before)
    {
        var found = new List<string>();
        if (!Directory.Exists(Folder))
        {
            return found;
        }

        try
        {
            foreach (string path in Directory.EnumerateFiles(Folder, "*" + Jpeg, SearchOption.AllDirectories))
            {
                string reference = Path.GetRelativePath(Folder, path).Replace('\\', '/');
                if (!RefShape().IsMatch(reference) || File.GetLastWriteTimeUtc(path) >= before.UtcDateTime)
                {
                    continue;
                }

                if (IsCrop(reference))
                {
                    found.Add(reference);
                }
                else if (!File.Exists(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(path)[..^ContextSuffix.Length] + Jpeg)))
                {
                    // A context picture whose crop is gone names nothing.
                    found.Add(reference);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.CropNotDeleted(_logger, error.GetType().Name);
        }

        return found;
    }

    /// <summary>Measures each capped module again and takes its oldest days while it is over its cap.</summary>
    public void KeepUnderCap()
    {
        lock (_gate)
        {
            foreach ((string module, long cap) in _caps)
            {
                _bytes[module] = Measure(module);
                if (_bytes[module] > cap)
                {
                    KeepUnderCapLocked(module, cap, keep: null);
                }
            }
        }
    }

    /// <summary>
    /// The module's oldest days go first, on every owner. When its newest day alone is still over the cap, that day's oldest files go
    /// (by when they were written), never <paramref name="keep"/>, the file just written, nor its context picture.
    /// </summary>
    private void KeepUnderCapLocked(string module, long cap, string? keep)
    {
        string root = Path.Combine(Folder, module);
        if (!Directory.Exists(root))
        {
            return;
        }

        try
        {
            IGrouping<string, string>[] days = [.. Directory.EnumerateDirectories(root)
                .SelectMany(owner => Directory.EnumerateDirectories(owner))
                .Where(day => DayShape().IsMatch(Path.GetFileName(day)))
                .GroupBy(day => Path.GetFileName(day), StringComparer.Ordinal)
                .OrderBy(day => day.Key, StringComparer.Ordinal)];
            for (int n = 0; n < days.Length - 1 && _bytes[module] > cap; n++)
            {
                foreach (string folder in days[n])
                {
                    _bytes[module] -= DeleteFolder(folder);
                }
            }

            if (_bytes[module] <= cap || days.Length == 0)
            {
                return;
            }

            string? keepContext = keep is null ? null : string.Concat(keep.AsSpan(0, keep.Length - Jpeg.Length), ContextSuffix);
            foreach (FileInfo file in days[^1].SelectMany(folder => new DirectoryInfo(folder).EnumerateFiles("*" + Jpeg)).OrderBy(file => file.LastWriteTimeUtc))
            {
                if (_bytes[module] <= cap)
                {
                    break;
                }

                if (string.Equals(file.FullName, keep, StringComparison.Ordinal) || string.Equals(file.FullName, keepContext, StringComparison.Ordinal))
                {
                    continue;
                }

                long length = file.Length;
                if (DeleteFile(file.FullName))
                {
                    _bytes[module] -= length;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.CropNotDeleted(_logger, error.GetType().Name);
        }
    }

    private long Measure(string module)
    {
        string root = Path.Combine(Folder, module);
        try
        {
            return Directory.Exists(root) ? new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) : 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.CropNotDeleted(_logger, error.GetType().Name);
            return 0;
        }
    }

    private static long WriteFile(string path, ReadOnlySpan<byte> bytes)
    {
        long replaced = File.Exists(path) ? new FileInfo(path).Length : 0;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string partial = path + ".partial";
        using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
        }

        File.Move(partial, path, overwrite: true);
        return bytes.Length - replaced;
    }

    private long DeleteFolder(string folder)
    {
        long freed = 0;
        try
        {
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles())
            {
                long length = file.Length;
                if (DeleteFile(file.FullName))
                {
                    freed += length;
                }
            }

            Directory.Delete(folder, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.CropNotDeleted(_logger, error.GetType().Name);
        }

        return freed;
    }

    private bool DeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.CropNotDeleted(_logger, error.GetType().Name);
            return false;
        }
    }

    /// <summary>The full path of a ref of this store's shape inside the folder; null for any other.</summary>
    private string? Resolve(string? reference)
    {
        if (reference is null || !RefShape().IsMatch(reference))
        {
            return null;
        }

        string path = Path.GetFullPath(Path.Combine(Folder, reference));
        return path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentShape();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameShape();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex DayShape();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}/[A-Za-z0-9_-]{1,64}/[0-9]{4}-[0-9]{2}-[0-9]{2}/[A-Za-z0-9_-]{1,64}(\.context)?\.jpg$", RegexOptions.CultureInvariant)]
    private static partial Regex RefShape();
}
