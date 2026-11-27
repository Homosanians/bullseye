using System.Globalization;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The one owner of <c>&lt;data&gt;/crops/</c> (VMS-1; 1f D12): the pictures the modules' enrichments name, each module in a folder of its
/// own. A crop is <c>&lt;module&gt;/&lt;owner&gt;/&lt;yyyy-MM-dd&gt;/&lt;name&gt;.jpg</c> (the owner a camera id, or a module's own grouping,
/// such as a gallery; the day the object's start), and that path is the <c>crop_ref</c> a row keeps. A crop may have a context picture
/// beside it, <c>&lt;name&gt;.context.jpg</c> (a plate's vehicle), which goes wherever the crop goes. A ref is served or deleted only when
/// it has exactly that shape, resolves inside the folder and passes through no link, so no ref can name a file outside it.
/// <para>
/// A module given a cap (<see cref="CapOf"/>) is held under it by when its files were written, oldest first, whatever day they are filed
/// under (a re-index writes into old days): down to <see cref="CapFloor"/> of the cap, so a full folder is not walked at every write.
/// A file written within <see cref="Fresh"/> is never taken, nor the one being written: its row may not have committed yet, and a crop
/// just stored is never deleted under it. A row whose file went to the cap keeps its ref, and its picture answers 404. A module without
/// a cap (a gallery) is never thinned. Files that no row names (a crash between a commit and a file delete) and writes cut off half way
/// (<c>.partial</c>) are taken by <see cref="Tier2.EnrichmentCropSweep"/>.
/// </para>
/// </summary>
public sealed partial class EnrichmentCropStore : IEnrichmentCrops
{
    /// <summary>The folder's name under the data directory.</summary>
    public const string FolderName = "crops";

    /// <summary>The ending of a context picture's name.</summary>
    public const string ContextSuffix = ".context.jpg";

    /// <summary>The ending of a file being written, moved over its name when whole.</summary>
    public const string PartialSuffix = ".partial";

    /// <summary>How recent a file the cap leaves alone: longer than a write and its row's commit, like the sweep's grace.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    /// <summary>What share of its cap a module is brought down to once over it.</summary>
    public const double CapFloor = 0.9;

    private const string Jpeg = ".jpg";

    private readonly Lock _gate = new();
    private readonly ILogger _logger;
    private readonly IReadOnlyDictionary<string, long> _caps;
    private readonly Dictionary<string, long> _bytes = new(StringComparer.Ordinal);

    /// <param name="caps">The cap of each module that has one, in bytes (D12: plates 512 MiB, from its manifest).</param>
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
        if (!SegmentShape().IsMatch(module ?? string.Empty) || !SegmentShape().IsMatch(owner ?? string.Empty) || !SegmentShape().IsMatch(name ?? string.Empty))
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
    /// <exception cref="ArgumentException">The module, owner or name cannot be part of a path, or the path passes through a link.</exception>
    public string Write(string module, string owner, DateTimeOffset day, string name, ReadOnlySpan<byte> jpeg, ReadOnlySpan<byte> context = default)
    {
        string reference = ReferenceOf(module, owner, day, name);
        lock (_gate)
        {
            string path = Resolve(reference) ?? throw new ArgumentException("The crop's folder passes through a link.", nameof(owner));
            string contextPath = Resolve(ContextOf(reference)) ?? path;
            long added = WriteFile(path, jpeg);
            if (!context.IsEmpty)
            {
                added += WriteFile(contextPath, context);
            }

            if (_caps.TryGetValue(module, out long cap))
            {
                long before = _bytes.TryGetValue(module, out long held) ? held : Measure(module) - added;
                _bytes[module] = before + added;
                if (_bytes[module] > cap)
                {
                    KeepUnderCapLocked(module, cap, new HashSet<string>([path, contextPath], StringComparer.Ordinal));
                }
            }
        }

        return reference;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The copy keeps the ref's top folder, day and name under <paramref name="owner"/>, written through a file beside it that is moved over
    /// it, so a second copy of the same crop overwrites the first and leaves nothing behind. Never through a link on either side.
    /// </remarks>
    public string? CopyTo(string reference, string owner)
    {
        if (!IsCrop(reference) || !SegmentShape().IsMatch(owner ?? string.Empty))
        {
            return null;
        }

        string[] parts = reference.Split('/');
        string copy = string.Join('/', parts[0], owner, parts[2], parts[3]);
        if (copy == reference)
        {
            return reference;
        }

        lock (_gate)
        {
            if (PathOf(reference) is not { } from || Resolve(copy) is not { } to)
            {
                return null;
            }

            WriteFile(to, File.ReadAllBytes(from));
        }

        return copy;
    }

    /// <summary>The full path of a ref's file; null when the ref is not one this store makes, passes through a link, or its file is gone.</summary>
    public string? PathOf(string reference)
    {
        string? path = Resolve(reference);
        return path is not null && File.Exists(path) && !IsLink(path) ? path : null;
    }

    /// <summary>How an owner's folder is listed: one level (the owner/day layout), never through a link (PR 486 review).</summary>
    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    /// <inheritdoc/>
    /// <remarks>
    /// Only <c>&lt;crops&gt;/folder/owner</c> and its day folders, one level, each only while it is empty. Nothing under a link is
    /// entered or removed: a link anywhere on the way (<see cref="HasLink"/>), or a day folder that is one, is passed over. A folder that
    /// cannot be listed or removed is passed over too (a later delete of the same owner tries again).
    /// </remarks>
    public void DeleteEmptyFolders(string folder, string owner)
    {
        if (OwnerFolder(folder, owner) is not { } root)
        {
            return;
        }

        lock (_gate)
        {
            try
            {
                foreach (string day in Directory.EnumerateDirectories(root, "*", OneLevel).Where(day => !IsLink(day)))
                {
                    DeleteIfEmpty(day);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Passed over: the owner's folder stays until a later delete finds it empty.
            }

            DeleteIfEmpty(root);
        }
    }

    /// <inheritdoc/>
    /// <remarks>The crops (context pictures left out) in the owner's day folders, one level, never through a link.</remarks>
    public IReadOnlyList<string> CropsOf(string folder, string owner)
    {
        if (OwnerFolder(folder, owner) is not { } root)
        {
            return [];
        }

        var found = new List<string>();
        try
        {
            foreach (string day in Directory.EnumerateDirectories(root, "*", OneLevel).Where(day => !IsLink(day)))
            {
                foreach (string file in Directory.EnumerateFiles(day, "*" + Jpeg, OneLevel))
                {
                    string reference = Path.GetRelativePath(Folder, file).Replace('\\', '/');
                    if (RefShape().IsMatch(reference) && IsCrop(reference) && Resolve(reference) is not null)
                    {
                        found.Add(reference);
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Passed over: what could not be listed stays until a later delete of the same owner.
        }

        return found;
    }

    /// <summary>The full path of <c>&lt;crops&gt;/folder/owner</c> when it is there with no link on the way; null otherwise.</summary>
    private string? OwnerFolder(string? folder, string? owner)
    {
        if (!SegmentShape().IsMatch(folder ?? string.Empty) || !SegmentShape().IsMatch(owner ?? string.Empty))
        {
            return null;
        }

        string root = Path.Combine(Folder, folder!, owner!);
        return Directory.Exists(root) && !HasLink(root) && NamedExactly(root, folder!, owner!) ? root : null;
    }

    /// <summary>
    /// Whether the top folder and the owner's folder are named on the disk exactly as asked, byte for byte (PR 511 re-review): on a disk
    /// that ignores case, "ABC" would open the folder "abc", whose files no row names under "ABC", so a sweep would take another owner's.
    /// </summary>
    private bool NamedExactly(string root, string folder, string owner)
    {
        try
        {
            // The names are letters, digits, '-' and '_' (SegmentShape), so each is its own search pattern; the match is then compared exactly.
            string top = Path.Combine(Folder, folder);
            return new DirectoryInfo(Folder).EnumerateDirectories(folder).Any(entry => string.Equals(entry.Name, folder, StringComparison.Ordinal))
                && new DirectoryInfo(top).EnumerateDirectories(owner).Any(entry => string.Equals(entry.Name, owner, StringComparison.Ordinal))
                && Directory.Exists(root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void DeleteIfEmpty(string folder)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Passed over.
        }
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
                if (IsCrop(reference) && Resolve(ContextOf(reference)) is { } context)
                {
                    DeleteFile(context);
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
        foreach (FileInfo file in Files(Folder, "*" + Jpeg))
        {
            string reference = Path.GetRelativePath(Folder, file.FullName).Replace('\\', '/');
            if (!RefShape().IsMatch(reference) || file.LastWriteTimeUtc >= before.UtcDateTime)
            {
                continue;
            }

            if (IsCrop(reference))
            {
                found.Add(reference);
            }
            else if (!File.Exists(Path.Combine(file.DirectoryName!, file.Name[..^ContextSuffix.Length] + Jpeg)))
            {
                // A context picture whose crop is gone names nothing.
                found.Add(reference);
            }
        }

        return found;
    }

    /// <summary>Deletes the writes cut off half way (<c>.partial</c>) last touched before <paramref name="before"/>; returns how many went.</summary>
    public int DeletePartialsBefore(DateTimeOffset before)
    {
        int deleted = 0;
        lock (_gate)
        {
            foreach (FileInfo file in Files(Folder, "*" + PartialSuffix))
            {
                if (file.LastWriteTimeUtc < before.UtcDateTime && !IsLink(file.FullName) && DeleteFile(file.FullName))
                {
                    deleted++;
                }
            }
        }

        return deleted;
    }

    /// <summary>Measures each capped module again and takes its oldest files while it is over its cap.</summary>
    public void KeepUnderCap()
    {
        lock (_gate)
        {
            foreach ((string module, long cap) in _caps)
            {
                _bytes[module] = Measure(module);
                if (_bytes[module] > cap)
                {
                    KeepUnderCapLocked(module, cap, new HashSet<string>(StringComparer.Ordinal));
                }
            }
        }
    }

    /// <summary>
    /// Takes the module's files oldest written first, crops with their context pictures, down to <see cref="CapFloor"/> of the cap; never
    /// one of <paramref name="keep"/> (the write in hand) nor one written within <see cref="Fresh"/>.
    /// </summary>
    private void KeepUnderCapLocked(string module, long cap, HashSet<string> keep)
    {
        long floor = (long)(cap * CapFloor);
        DateTime fresh = DateTime.UtcNow - Fresh;
        foreach (FileInfo file in Files(Path.Combine(Folder, module), "*" + Jpeg).OrderBy(file => file.LastWriteTimeUtc))
        {
            if (_bytes[module] <= floor || file.LastWriteTimeUtc >= fresh)
            {
                break;
            }

            if (keep.Contains(file.FullName))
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

    /// <summary>The bytes of a module's whole files: half-written ones (<c>.partial</c>) are the sweep's, not counted.</summary>
    private long Measure(string module) => Files(Path.Combine(Folder, module), "*" + Jpeg).Sum(file => file.Length);

    /// <summary>The files under a folder matching a pattern, links left out; empty when it cannot be listed.</summary>
    private List<FileInfo> Files(string root, string pattern)
    {
        try
        {
            return Directory.Exists(root) && !IsLink(root)
                ? [.. new DirectoryInfo(root).EnumerateFiles(pattern, new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })]
                : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.CropNotDeleted(_logger, error.GetType().Name);
            return [];
        }
    }

    private static long WriteFile(string path, ReadOnlySpan<byte> bytes)
    {
        long replaced = File.Exists(path) ? new FileInfo(path).Length : 0;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string partial = path + PartialSuffix;
        using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
        }

        File.Move(partial, path, overwrite: true);
        return bytes.Length - replaced;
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

    /// <summary>
    /// The full path of a ref of this store's shape inside the folder; null for any other, and for one whose folders under the store's
    /// folder, or whose file, is a link (a link could point anywhere).
    /// </summary>
    private string? Resolve(string? reference)
    {
        if (reference is null || !RefShape().IsMatch(reference))
        {
            return null;
        }

        string path = Path.GetFullPath(Path.Combine(Folder, reference));
        if (!path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        return HasLink(path) ? null : path;
    }

    /// <summary>Whether the path, or any folder on the way to it under the store's folder, is a link (a link could point anywhere).</summary>
    private bool HasLink(string path)
    {
        for (string? step = path; step is not null && step.Length > Folder.Length; step = Path.GetDirectoryName(step))
        {
            if (IsLink(step))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the path is there and is a link (a symbolic link or another reparse point).</summary>
    private static bool IsLink(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists || Directory.Exists(path) ? (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 : false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentShape();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}/[A-Za-z0-9_-]{1,64}/[0-9]{4}-[0-9]{2}-[0-9]{2}/[A-Za-z0-9_-]{1,64}(\.context)?\.jpg$", RegexOptions.CultureInvariant)]
    private static partial Regex RefShape();
}
