using System.Globalization;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// The one owner of <c>&lt;data&gt;/objects/</c> (VMS-1): the best frames of our detector's objects, written from the bytes a
/// result carries. A file is <c>&lt;camera&gt;/&lt;yyyy-MM-dd&gt;/&lt;object id&gt;.jpg</c>, the day of the object's start in UTC, and
/// an object's <c>best_frame_ref</c> is that path. A ref is served or deleted only when it has exactly that shape and resolves inside the
/// folder, so no ref can name a file outside it.
/// <para>
/// The folder is held under <see cref="Cap"/>: past it the oldest day goes, on every camera, until it is under again; when the newest day
/// alone is over, its oldest files go, never the frame just written. An object whose file went that way keeps its ref, and its best frame
/// answers 404.
/// </para>
/// </summary>
public sealed partial class BestFrameStore
{
    /// <summary>The folder's name under the data directory.</summary>
    public const string FolderName = "objects";

    /// <summary>The most the folder holds (1 GiB), a fixed constant, not a setting.</summary>
    public const long DefaultCap = 1L << 30;

    private readonly Lock _gate = new();
    private readonly ILogger _logger;
    private readonly Action<string> _deleteFolder;
    private long _bytes = -1;

    public BestFrameStore(string dataDirectory, ILoggerFactory loggers, long cap = DefaultCap)
        : this(dataDirectory, loggers, cap, folder => Directory.Delete(folder, recursive: true))
    {
    }

    /// <param name="deleteFolder">
    /// How a day folder is deleted. Tests make it fail: no file mode stops a delete on every system, root on Linux deletes anything.
    /// </param>
    internal BestFrameStore(string dataDirectory, ILoggerFactory loggers, long cap, Action<string> deleteFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cap);
        ArgumentNullException.ThrowIfNull(deleteFolder);
        _deleteFolder = deleteFolder;
        Folder = Path.GetFullPath(Path.Combine(dataDirectory, FolderName));
        Cap = cap;
        _logger = loggers.CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>The folder, as a full path.</summary>
    public string Folder { get; }

    /// <summary>The most the folder holds, in bytes.</summary>
    public long Cap { get; }

    /// <summary>Writes an object's best frame, replacing the one it had, through a file beside it that is moved over it.</summary>
    /// <returns>The ref to keep in <c>best_frame_ref</c>.</returns>
    /// <exception cref="ArgumentException">The camera or object id cannot be part of a path.</exception>
    public string Write(string cameraId, string objectId, DateTimeOffset start, ReadOnlySpan<byte> jpeg)
    {
        string reference = ReferenceOf(cameraId, objectId, start);
        string path = Path.GetFullPath(Path.Combine(Folder, reference));
        lock (_gate)
        {
            long before = _bytes < 0 ? Measure() : _bytes;
            long replaced = File.Exists(path) ? new FileInfo(path).Length : 0;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string partial = path + ".partial";
            using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(jpeg);
            }

            File.Move(partial, path, overwrite: true);
            _bytes = before - replaced + jpeg.Length;
            if (_bytes > Cap)
            {
                KeepUnderCapLocked(keep: path);
            }
        }

        return reference;
    }

    /// <summary>The ref an object's best frame is kept under, written or not: what <see cref="Write"/> returns for the same object.</summary>
    /// <exception cref="ArgumentException">The camera or object id cannot be part of a path.</exception>
    public static string ReferenceOf(string cameraId, string objectId, DateTimeOffset start)
    {
        if (!CameraIds.IsCanonical(cameraId) || !ObjectIdShape().IsMatch(objectId ?? string.Empty))
        {
            throw new ArgumentException("A best frame is kept under a camera id and an object id.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{cameraId}/{start.UtcDateTime:yyyy-MM-dd}/{objectId}.jpg");
    }

    /// <summary>
    /// Deletes a camera's day folders before the UTC day of <paramref name="before"/>, whatever refers to them: the sweep's way to the files
    /// no row refers to any more. A folder that cannot be listed or deleted is logged and left for the next sweep.
    /// </summary>
    /// <returns>How many files went.</returns>
    public int DeleteDaysBefore(string cameraId, DateTimeOffset before)
    {
        if (!CameraIds.IsCanonical(cameraId))
        {
            return 0;
        }

        string camera = Path.Combine(Folder, cameraId);
        string day = DayOf(before);
        int deleted = 0;
        lock (_gate)
        {
            string[] folders;
            try
            {
                folders = Directory.Exists(camera) ? [.. Directory.EnumerateDirectories(camera)] : [];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ControlLog.BestFrameNotDeleted(_logger, error.GetType().Name);
                return 0;
            }

            foreach (string folder in folders)
            {
                string name = Path.GetFileName(folder);
                if (DayShape().IsMatch(name) && string.CompareOrdinal(name, day) < 0)
                {
                    deleted += DeleteFolder(folder);
                }
            }
        }

        return deleted;
    }

    /// <summary>The name of the day folder <paramref name="at"/> falls in: its UTC day, as an object's start names its folder.</summary>
    public static string DayOf(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The full path of a ref's file; null when the ref is not one this store makes, or its file is gone.</summary>
    public string? PathOf(string reference)
    {
        string? path = Resolve(reference);
        return path is not null && File.Exists(path) ? path : null;
    }

    /// <summary>Deletes the files of <paramref name="references"/>; a ref this store does not make, or a file already gone, is passed over.</summary>
    public void Delete(IEnumerable<string> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        lock (_gate)
        {
            foreach (string reference in references)
            {
                if (Resolve(reference) is { } path)
                {
                    DeleteFile(path);
                }
            }
        }
    }

    /// <summary>The cameras that have a folder here: what the sweep asks the media core about.</summary>
    public IReadOnlyList<string> Cameras()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        return [.. Directory.EnumerateDirectories(Folder).Select(Path.GetFileName).OfType<string>().Where(CameraIds.IsCanonical).Order(StringComparer.Ordinal)];
    }

    /// <summary>Measures the folder again and takes the oldest days while it is over the cap.</summary>
    public void KeepUnderCap()
    {
        lock (_gate)
        {
            _bytes = Measure();
            if (_bytes > Cap)
            {
                KeepUnderCapLocked(keep: null);
            }
        }
    }

    /// <summary>
    /// The oldest days go first, on every camera. When the newest day alone is still over the cap, its oldest files go (object ids begin
    /// with the start, so by name), never <paramref name="keep"/>, the file just written.
    /// </summary>
    private void KeepUnderCapLocked(string? keep)
    {
        IGrouping<string, string>[] days = [.. Cameras()
            .SelectMany(camera => Directory.EnumerateDirectories(Path.Combine(Folder, camera)))
            .Where(day => DayShape().IsMatch(Path.GetFileName(day)))
            .GroupBy(day => Path.GetFileName(day), StringComparer.Ordinal)
            .OrderBy(day => day.Key, StringComparer.Ordinal)];
        int taken = 0;
        for (int n = 0; n < days.Length - 1 && _bytes > Cap; n++)
        {
            foreach (string folder in days[n])
            {
                DeleteFolder(folder);
            }

            taken++;
        }

        int files = 0;
        if (_bytes > Cap && days.Length > 0)
        {
            string[] newest = [.. days[^1]
                .SelectMany(folder => Directory.EnumerateFiles(folder, "*.jpg"))
                .Where(file => !string.Equals(file, keep, StringComparison.Ordinal))
                .OrderBy(Path.GetFileName, StringComparer.Ordinal)];
            for (int n = 0; n < newest.Length && _bytes > Cap; n++)
            {
                files += DeleteFile(newest[n]) ? 1 : 0;
            }
        }

        if (taken > 0 || files > 0)
        {
            ControlLog.BestFramesCapped(_logger, taken, files, Cap / (1024 * 1024));
        }
    }

    /// <summary>Deletes a day folder, keeping the measured size; returns how many files it held.</summary>
    private int DeleteFolder(string folder)
    {
        try
        {
            int count = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count();
            long length = Size(folder);
            _deleteFolder(folder);
            if (_bytes >= 0)
            {
                _bytes = Math.Max(0, _bytes - length);
            }

            return count;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.BestFrameNotDeleted(_logger, error.GetType().Name);
            return 0;
        }
    }

    private bool DeleteFile(string path)
    {
        try
        {
            long length = File.Exists(path) ? new FileInfo(path).Length : 0;
            File.Delete(path);
            if (_bytes >= 0)
            {
                _bytes = Math.Max(0, _bytes - length);
            }

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.BestFrameNotDeleted(_logger, error.GetType().Name);
            return false;
        }
    }

    private long Measure() => Directory.Exists(Folder) ? Size(Folder) : 0;

    private static long Size(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);

    /// <summary>The full path of a ref of this store's shape that resolves inside the folder; null for any other.</summary>
    private string? Resolve(string? reference)
    {
        if (reference is null || !ReferenceShape().IsMatch(reference) || !CameraIds.IsCanonical(reference[..reference.IndexOf('/', StringComparison.Ordinal)]))
        {
            return null;
        }

        string path = Path.GetFullPath(Path.Combine(Folder, reference));
        return path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path : null;
    }

    [GeneratedRegex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectIdShape();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex DayShape();

    [GeneratedRegex(@"^[^/\\.][^/\\]*/\d{4}-\d{2}-\d{2}/[0-9a-f]{32}\.jpg$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceShape();
}
