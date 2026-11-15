using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Stills;

/// <summary>
/// The pictures made from recordings, kept as files so that the next ask for the same keyframe costs no ffmpeg run:
/// <c>&lt;data&gt;/stills/&lt;camera&gt;/&lt;stream&gt;/&lt;keyframe unix ms&gt;.jpg</c> at 320 px, and <c>&lt;ms&gt;-640.jpg</c> at 640 (the key has the width). It is a cache, never footage: it is capped at
/// <see cref="MaxBytes"/> (the least recently used go first), it can be deleted at any time, and the service never serves a file
/// whose segment the media core no longer has. The index is in memory and is rebuilt from the folder at the start.
/// </summary>
public sealed class StillCache
{
    /// <summary>The most bytes the folder may hold.</summary>
    public const long MaxBytes = 256L * 1024 * 1024;

    /// <summary>How often files of footage that has expired are swept.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(10);

    private const string FolderName = "stills";
    private const string Extension = ".jpg";
    private const string TemporaryExtension = ".tmp";
    private const string WidthSeparator = "-";

    private readonly string _root;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly long _cap;
    private readonly Lock _gate = new();
    private readonly Dictionary<Key, LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _byUse = new();
    private long _bytes;

    /// <param name="dataDirectory">The data directory; the pictures go in its <c>stills</c> folder.</param>
    /// <param name="time">The clock that stamps a file when it is used.</param>
    /// <param name="logger">Where a file that could not be written is logged.</param>
    /// <param name="cap">The most bytes held; <see cref="MaxBytes"/> unless a test says less.</param>
    public StillCache(string dataDirectory, TimeProvider time, ILogger logger, long cap = MaxBytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _root = Path.Combine(dataDirectory, FolderName);
        _time = time;
        _logger = logger;
        _cap = cap;
        Rebuild();
    }

    /// <summary>The bytes the cache holds.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>How many pictures the cache holds.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>The picture of a keyframe at a width, and the file is marked as used now; null when there is none.</summary>
    public byte[]? TryGet(string camera, string stream, long keyframeMs, int widthPx = StillWidths.Default)
    {
        if (!Valid(camera, stream) || !StillWidths.IsAllowed(widthPx))
        {
            return null;
        }

        var key = new Key(camera, stream, keyframeMs, widthPx);
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
            {
                return null;
            }

            string path = PathOf(key);
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                _byUse.Remove(node);
                _byUse.AddLast(node);
                File.SetLastWriteTimeUtc(path, _time.GetUtcNow().UtcDateTime);
                return bytes;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The file went away under the cache: the entry goes too.
                Forget(node);
                return null;
            }
        }
    }

    /// <summary>
    /// Keeps a picture: written under a temporary name in its folder and renamed into place, so that a reader never sees half of
    /// one. The least recently used pictures are deleted until the cache is within its cap. Returns false when the file could not be written.
    /// </summary>
    public bool Put(string camera, string stream, long keyframeMs, byte[] jpeg, int widthPx = StillWidths.Default) =>
        Put(camera, stream, keyframeMs, jpeg, widthPx, null);

    /// <summary>
    /// The camera's generation: <see cref="DeleteCamera"/> moves it on. A picture made from a generation that has moved on since is not
    /// kept (<see cref="Put(string, string, long, byte[], int, long?)"/>): its camera's masks changed while it was made.
    /// </summary>
    public long Generation(string camera)
    {
        lock (_gate)
        {
            return _generations.GetValueOrDefault(camera);
        }
    }

    /// <summary>As <see cref="Put(string, string, long, byte[], int)"/>, kept only while the camera is still at <paramref name="generation"/> (checked under the cache's lock); false otherwise.</summary>
    public bool Put(string camera, string stream, long keyframeMs, byte[] jpeg, int widthPx, long? generation)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        if (!Valid(camera, stream) || !StillWidths.IsAllowed(widthPx) || jpeg.Length == 0 || jpeg.Length > _cap)
        {
            return false;
        }

        var key = new Key(camera, stream, keyframeMs, widthPx);
        string path = PathOf(key);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + TemporaryExtension;
        lock (_gate)
        {
            if (generation is { } made && _generations.GetValueOrDefault(camera) != made)
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temporary, jpeg);
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ControlLog.StillNotCached(_logger, error.GetType().Name);
                TryDelete(temporary);
                return false;
            }

            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? existing))
            {
                Forget(existing, deleteFile: false);
            }

            var node = new LinkedListNode<Entry>(new Entry(key, jpeg.Length));
            _entries[key] = node;
            _byUse.AddLast(node);
            _bytes += jpeg.Length;
            while (_bytes > _cap && _byUse.First is { } oldest)
            {
                Forget(oldest);
            }
        }

        return true;
    }

    /// <summary>Deletes the pictures, at every width, of the greatest keyframe at or before a moment of a stream: those a moment with no footage may have had.</summary>
    public void DeleteAtOrBefore(string camera, string stream, long ms)
    {
        if (!Valid(camera, stream))
        {
            return;
        }

        lock (_gate)
        {
            long? best = null;
            foreach (Key key in _entries.Keys)
            {
                if (key.Camera == camera && key.Stream == stream && key.Ms <= ms && (best is null || key.Ms > best))
                {
                    best = key.Ms;
                }
            }

            foreach (LinkedListNode<Entry> node in _entries.Values.Where(node => node.Value.Key.Camera == camera && node.Value.Key.Stream == stream && node.Value.Key.Ms == best).ToList())
            {
                Forget(node);
            }
        }
    }

    /// <summary>The cameras and streams that have pictures.</summary>
    public IReadOnlyList<(string Camera, string Stream)> Streams()
    {
        lock (_gate)
        {
            return [.. _entries.Keys.Select(key => (key.Camera, key.Stream)).Distinct()];
        }
    }

    /// <summary>Deletes the pictures of a stream from before a moment: the footage they were made from is gone. Returns how many.</summary>
    public int DeleteBefore(string camera, string stream, long ms)
    {
        lock (_gate)
        {
            List<LinkedListNode<Entry>> expired = [.. _entries.Values.Where(node => node.Value.Key.Camera == camera && node.Value.Key.Stream == stream && node.Value.Key.Ms < ms)];
            foreach (LinkedListNode<Entry> node in expired)
            {
                Forget(node);
            }

            return expired.Count;
        }
    }

    /// <summary>Deletes every picture of a camera, both streams and every width: its privacy masks changed, and a picture may show what one now hides. Returns how many.</summary>
    public int DeleteCamera(string camera)
    {
        lock (_gate)
        {
            _generations[camera] = _generations.GetValueOrDefault(camera) + 1;
            List<LinkedListNode<Entry>> made = [.. _entries.Values.Where(node => node.Value.Key.Camera == camera)];
            foreach (LinkedListNode<Entry> node in made)
            {
                Forget(node);
            }

            return made.Count;
        }
    }

    private readonly Dictionary<string, long> _generations = new(StringComparer.Ordinal);

    private static bool Valid(string camera, string stream) => CameraIds.IsCanonical(camera) && stream is "main" or "sub";

    /// <summary>A picture's file: <c>&lt;ms&gt;.jpg</c> at the default width, as 1c named them, and <c>&lt;ms&gt;-&lt;width&gt;.jpg</c> at another.</summary>
    private string PathOf(Key key) => Path.Combine(
        _root,
        key.Camera,
        key.Stream,
        (key.Width == StillWidths.Default
            ? key.Ms.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{key.Ms}{WidthSeparator}{key.Width}")) + Extension);

    /// <summary>The keyframe and the width a file name says, or false for a name the cache did not make.</summary>
    private static bool TryParseName(string stem, out long ms, out int width)
    {
        width = StillWidths.Default;
        int separator = stem.IndexOf(WidthSeparator, StringComparison.Ordinal);
        string msText = separator < 0 ? stem : stem[..separator];
        bool parsed = long.TryParse(msText, NumberStyles.None, CultureInfo.InvariantCulture, out ms);
        if (parsed && separator >= 0)
        {
            parsed = int.TryParse(stem[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out width)
                && width != StillWidths.Default
                && StillWidths.IsAllowed(width);
        }

        return parsed;
    }

    private void Forget(LinkedListNode<Entry> node, bool deleteFile = true)
    {
        _entries.Remove(node.Value.Key);
        _byUse.Remove(node);
        _bytes -= node.Value.Length;
        if (deleteFile)
        {
            TryDelete(PathOf(node.Value.Key));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be deleted now is found again by the next sweep or the next start.
        }
    }

    /// <summary>Reads the folder: the index in memory is what the files are, oldest use first. A half-written file of a stopped process is deleted.</summary>
    private void Rebuild()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        var found = new List<(Key Key, long Length, DateTime Used)>();
        try
        {
            foreach (string cameraFolder in Directory.EnumerateDirectories(_root))
            {
                string camera = Path.GetFileName(cameraFolder);
                foreach (string streamFolder in Directory.EnumerateDirectories(cameraFolder))
                {
                    string stream = Path.GetFileName(streamFolder);
                    foreach (string file in Directory.EnumerateFiles(streamFolder))
                    {
                        var info = new FileInfo(file);
                        if (info.Name.EndsWith(TemporaryExtension, StringComparison.Ordinal))
                        {
                            TryDelete(file);
                        }
                        else if (Valid(camera, stream)
                            && info.Extension == Extension
                            && TryParseName(Path.GetFileNameWithoutExtension(info.Name), out long ms, out int width))
                        {
                            found.Add((new Key(camera, stream, ms, width), info.Length, info.LastWriteTimeUtc));
                        }
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.StillNotCached(_logger, error.GetType().Name);
        }

        lock (_gate)
        {
            foreach ((Key key, long length, _) in found.OrderBy(item => item.Used))
            {
                var node = new LinkedListNode<Entry>(new Entry(key, length));
                _entries[key] = node;
                _byUse.AddLast(node);
                _bytes += length;
            }

            while (_bytes > _cap && _byUse.First is { } oldest)
            {
                Forget(oldest);
            }
        }
    }

    private readonly record struct Key(string Camera, string Stream, long Ms, int Width);

    private sealed record Entry(Key Key, long Length);
}
