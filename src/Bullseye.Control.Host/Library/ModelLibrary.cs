using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Library;

/// <summary>What became of a change to the library. Codes, never prose: the page says them in its own words.</summary>
public enum LibraryOutcome
{
    Done,
    NotFound,
    BuiltIn,
    NoFile,
    HashDiffers,
    TooLarge,
    BadName,
    BadFamily,
    Taken,
    NotPending,
    NoSpace,
}

/// <summary>One model of the library as it stands.</summary>
/// <param name="Model">Its catalogue entry, or the entry an admin added (custom).</param>
/// <param name="Custom">An admin added it; it is not in the catalogue.</param>
/// <param name="Confirmed">A custom model the admin confirmed after its test; always true for the catalogue's.</param>
/// <param name="Present">Its file is in the library and its SHA-256 is the entry's (or it needs none, or the image ships it).</param>
public sealed record LibraryEntry(CatalogueModel Model, bool Custom, bool Confirmed, bool Present)
{
    /// <summary>Whether <c>detection.model</c> may name it: a detector, present and verified, and confirmed when custom.</summary>
    public bool Offered => Model.Task == ModelCatalogue.DetectTask && Present && Confirmed;
}

/// <summary>A model the AI host may be sent: its task, its entry as sent, and its file in the library (null for an entry without one).</summary>
public sealed record SendItem(string Name, string Task, string Sha256, long Size, JsonObject Entry, string? Path);

/// <summary>
/// The model library: the catalogue's models and the custom ones, with their files in <c>&lt;data&gt;/models</c>,
/// which this host owns. Nothing here fetches: <see cref="InstallAsync"/> and <see cref="AddCustomAsync"/> take a stream an admin's action
/// opened (a download from the catalogue's address, or an upload).
/// <para>
/// Every file is written to a temporary name in the library, its SHA-256 checked as it is written, and only then renamed into place. A file
/// whose hash differs from the catalogue's, or that is longer than the catalogue's size or <see cref="ModelLimits.MaxFileBytes"/>, is deleted
/// and refused. The name on disk is the catalogue's plain file name, or <c>custom-&lt;name&gt;.onnx</c> for a checked name: never a name a
/// request gave as a path.
/// </para>
/// <para>
/// The custom models are entries of the library's <c>models.json</c>, marked <c>custom</c>, with their own hash and family. One waits for the
/// admin's confirmation (<see cref="Confirm"/>) before <c>detection.model</c> may name it. An entry put there by hand before the library
/// counts as a confirmed custom model.
/// </para>
/// </summary>
public sealed class ModelLibrary : IDisposable
{
    /// <summary>The library's list of custom models, in the registry's format.</summary>
    public const string ListFile = "models.json";

    private const string IncomingPrefix = ".incoming-";
    private const string CustomPrefix = "custom-";
    private const string FileSuffix = ".onnx";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly string _directory;
    private readonly ModelCatalogue _catalogue;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written, string Sha256)> _hashes = new(StringComparer.Ordinal);

    /// <param name="directory">The library's folder, <c>&lt;data&gt;/models</c>; made when the first file comes.</param>
    /// <param name="catalogue">The catalogue this build carries.</param>
    public ModelLibrary(string directory, ModelCatalogue catalogue)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(catalogue);
        _directory = Path.GetFullPath(directory);
        _catalogue = catalogue;
        SweepIncoming();
    }

    /// <summary>The bytes <c>&lt;data&gt;</c> keeps free after a model's file is written: the box's database, logs and stills need room too.</summary>
    public const long FreeSpaceReserveBytes = 1024L * 1024 * 1024;

    /// <summary>Whether a file of <paramref name="bytes"/> fits on the library's disk with <see cref="FreeSpaceReserveBytes"/> left; true when the disk cannot be read.</summary>
    public bool HasRoomFor(long bytes)
    {
        try
        {
            string root = Directory.Exists(_directory) ? _directory : Path.GetDirectoryName(_directory) ?? _directory;
            return new DriveInfo(root).AvailableFreeSpace - bytes >= FreeSpaceReserveBytes;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>At start: a file a download or upload left half written when the host stopped is deleted.</summary>
    private void SweepIncoming()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(_directory, IncomingPrefix + "*"))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Left; never listed.
            }
        }
    }

    /// <summary>Raised after a model was installed, added, confirmed or removed: the AI host is then sent what changed.</summary>
    public event Action? Changed;

    public ModelCatalogue Catalogue => _catalogue;

    public void Dispose() => _write.Dispose();

    /// <summary>The catalogue's models, then the custom ones, each with whether its file is here and verified.</summary>
    public IReadOnlyList<LibraryEntry> List()
    {
        var entries = new List<LibraryEntry>();
        foreach (CatalogueModel model in _catalogue.Models)
        {
            // A catalogue entry with no file has nothing to verify, so it is never present (unless the image ships it): a module
            // needing its task would otherwise look ready with no model, and the entry would be sent with no path.
            entries.Add(new LibraryEntry(model, Custom: false, Confirmed: true, Present: model.BuiltIn || (model.File is not null && Verified(model))));
        }

        foreach ((CatalogueModel model, bool confirmed) in Customs())
        {
            entries.Add(new LibraryEntry(model, Custom: true, confirmed, Present: model.File is null || Verified(model)));
        }

        return entries;
    }

    public LibraryEntry? Find(string name) => ModelLimits.IsName(name) ? List().FirstOrDefault(entry => entry.Model.Name == name) : null;

    /// <summary>Whether <c>detection.model</c> may name the model: a detector, present and verified, and confirmed when custom.</summary>
    public bool Offers(string name) => Find(name)?.Offered == true;

    /// <summary>The models the AI host may be sent: every present model that the image does not ship, custom ones waiting for their confirmation included (so they can be tested).</summary>
    public IReadOnlyList<SendItem> ToSend() =>
        [.. List().Where(entry => entry.Present && !entry.Model.BuiltIn).Select(entry => new SendItem(
            entry.Model.Name,
            entry.Model.Task,
            entry.Model.Sha256 ?? string.Empty,
            entry.Model.Size,
            Sendable(entry.Model),
            entry.Model.File is null ? null : Path.Combine(_directory, entry.Model.File)))];

    /// <summary>Installs a catalogue model from <paramref name="content"/>: written aside, checked against the catalogue's hash and size, then put in place.</summary>
    /// <param name="progress">Told the bytes written so far.</param>
    public async Task<LibraryOutcome> InstallAsync(string name, Stream content, IProgress<long>? progress, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!ModelLimits.IsName(name) || _catalogue.Find(name) is not { } model)
        {
            return LibraryOutcome.NotFound;
        }

        if (model.BuiltIn)
        {
            return LibraryOutcome.BuiltIn;
        }

        if (model.File is null || model.Sha256 is null)
        {
            return LibraryOutcome.NoFile;
        }

        (LibraryOutcome outcome, _, _) = await StoreAsync(content, model.Size, model.Sha256, model.File, progress, cancellation).ConfigureAwait(false);
        if (outcome == LibraryOutcome.Done)
        {
            Changed?.Invoke();
        }

        return outcome;
    }

    /// <summary>Whether a custom model of this name and family may be added now, before any of its file is read: <see cref="LibraryOutcome.Done"/>, or why not.</summary>
    public LibraryOutcome MayAdd(string name, string family, string? inForce) =>
        !ModelLimits.IsName(name) ? LibraryOutcome.BadName
        : IsTaken(name, inForce) ? LibraryOutcome.Taken
        : Pattern(family) is null ? LibraryOutcome.BadFamily
        : LibraryOutcome.Done;

    /// <summary>
    /// Adds a custom model (not in the catalogue): its file, its own hash recorded, and the catalogue's detector of <paramref name="family"/>
    /// as the pattern of its input and output. It waits for <see cref="Confirm"/> before <c>detection.model</c> may name it.
    /// </summary>
    /// <param name="inForce">The model <c>detection.model</c> names now: its name is taken, even when no model of it is here.</param>
    public async Task<(LibraryOutcome Outcome, string? Sha256)> AddCustomAsync(string name, string family, Stream content, CancellationToken cancellation, string? inForce = null, IProgress<long>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        LibraryOutcome may = MayAdd(name, family, inForce);
        if (may != LibraryOutcome.Done || Pattern(family) is not { } pattern)
        {
            return (may, null);
        }

        string file = CustomPrefix + name + FileSuffix;
        (LibraryOutcome outcome, string? sha256, _) = await StoreAsync(
            content, ModelLimits.MaxFileBytes, expected: null, file, progress, cancellation,
            // Asked again under the lock: another file of the name may have come in while this one was on its way, and it keeps its place.
            free: () => !IsTaken(name, inForce),
            placed: (hash, size) => ListCustom(pattern, name, family, file, hash, size)).ConfigureAwait(false);
        if (outcome != LibraryOutcome.Done)
        {
            return (outcome, null);
        }

        Changed?.Invoke();
        return (LibraryOutcome.Done, sha256);
    }

    /// <summary>Puts a custom model whose file is in place on the library's list. The caller holds the lock.</summary>
    private void ListCustom(CatalogueModel pattern, string name, string family, string file, string sha256, long size)
    {
        JsonObject entry = (JsonObject)pattern.Entry.DeepClone();
        entry.Remove("source");
        entry.Remove("builtIn");
        entry["name"] = name;
        entry["version"] = "custom-" + sha256[..8];
        entry["task"] = ModelCatalogue.DetectTask;
        entry["family"] = family;
        entry["file"] = file;
        entry["sha256"] = sha256;
        entry["size"] = size;
        entry["licence"] = "not recorded";
        entry["licenceUrl"] = null;
        entry["trainingData"] = "not recorded";
        entry["custom"] = true;
        entry["confirmed"] = false;
        JsonArray list = ReadList();
        list.Add(entry);
        WriteList(list);
    }

    /// <summary>Whether the name is the catalogue's, a custom model's, the one in force, or a custom file's left on disk.</summary>
    private bool IsTaken(string name, string? inForce) =>
        name == inForce || _catalogue.Find(name) is not null || Customs().Any(custom => custom.Model.Name == name)
        || File.Exists(Path.Combine(_directory, CustomPrefix + name + FileSuffix));

    /// <summary>The admin's confirmation of a custom model: <c>detection.model</c> may name it from now on.</summary>
    public LibraryOutcome Confirm(string name)
    {
        if (!ModelLimits.IsName(name))
        {
            return LibraryOutcome.NotFound;
        }

        _write.Wait();
        try
        {
            JsonArray list = ReadList();
            JsonObject? entry = list.OfType<JsonObject>().FirstOrDefault(item => Text(item, "name") == name);
            if (entry is null)
            {
                return LibraryOutcome.NotFound;
            }

            if (entry["confirmed"] is not JsonValue c || !c.TryGetValue(out bool confirmed) || confirmed)
            {
                return LibraryOutcome.NotPending;
            }

            entry["confirmed"] = true;
            WriteList(list);
        }
        finally
        {
            _write.Release();
        }

        Changed?.Invoke();
        return LibraryOutcome.Done;
    }

    /// <summary>Removes a model's file, and a custom model's entry. The image's own model is never removed.</summary>
    public LibraryOutcome Remove(string name)
    {
        if (!ModelLimits.IsName(name))
        {
            return LibraryOutcome.NotFound;
        }

        _write.Wait();
        try
        {
            if (_catalogue.Find(name) is { } model)
            {
                if (model.BuiltIn)
                {
                    return LibraryOutcome.BuiltIn;
                }

                if (model.File is null || !File.Exists(Path.Combine(_directory, model.File)))
                {
                    return LibraryOutcome.NotFound;
                }

                File.Delete(Path.Combine(_directory, model.File));
            }
            else
            {
                JsonArray list = ReadList();
                JsonObject? entry = list.OfType<JsonObject>().FirstOrDefault(item => Text(item, "name") == name);
                if (entry is null)
                {
                    return LibraryOutcome.NotFound;
                }

                list.Remove(entry);
                WriteList(list);
                if (Text(entry, "file") is { } file && ModelCatalogue.IsPlainFileName(file)
                    && !list.OfType<JsonObject>().Any(item => Text(item, "file") == file))
                {
                    File.Delete(Path.Combine(_directory, file));
                }
            }
        }
        finally
        {
            _write.Release();
        }

        Changed?.Invoke();
        return LibraryOutcome.Done;
    }

    /// <summary>Writes <paramref name="content"/> aside, hashing it, and moves it into place only when whole and, if one is given, of the expected hash.</summary>
    /// <param name="free">Asked under the lock, before the file is put in place: whether that place is still free. None: the file replaces what is there.</param>
    /// <param name="placed">Told under the same lock, with the hash and size, once the file is in place; when it fails the file goes again.</param>
    private async Task<(LibraryOutcome Outcome, string? Sha256, long Size)> StoreAsync(Stream content, long limit, string? expected, string file, IProgress<long>? progress, CancellationToken cancellation, Func<bool>? free = null, Action<string, long>? placed = null)
    {
        Directory.CreateDirectory(_directory);
        string target = Path.GetFullPath(Path.Combine(_directory, file));
        if (!ModelCatalogue.IsPlainFileName(file) || Path.GetDirectoryName(target) != _directory)
        {
            return (LibraryOutcome.BadName, null, 0);
        }

        string incoming = Path.Combine(_directory, IncomingPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written = 0;
            await using (var output = new FileStream(incoming, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                {
                    written += read;
                    if (written > limit)
                    {
                        return (LibraryOutcome.TooLarge, null, 0);
                    }

                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                    progress?.Report(written);
                }

                await output.FlushAsync(cancellation).ConfigureAwait(false);
            }

            string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (written == 0 || (expected is not null && (actual != expected || written != limit)))
            {
                return (LibraryOutcome.HashDiffers, null, 0);
            }

            await _write.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                if (free?.Invoke() == false)
                {
                    return (LibraryOutcome.Taken, null, 0);
                }

                File.Move(incoming, target, overwrite: free is null);
                FileInfo info = new(target);
                _hashes[target] = (info.Length, info.LastWriteTimeUtc, actual);
                try
                {
                    placed?.Invoke(actual, written);
                }
                catch
                {
                    // Not on the list, it would only keep its name taken.
                    File.Delete(target);
                    throw;
                }
            }
            finally
            {
                _write.Release();
            }

            return (LibraryOutcome.Done, actual, written);
        }
        finally
        {
            try
            {
                File.Delete(incoming);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Left behind; it is never listed and the next start's sweep (SweepIncoming) takes it.
            }
        }
    }

    /// <summary>Whether the model's file is here, of the catalogue's size and hash. A file's hash is read once per length and write time.</summary>
    private bool Verified(CatalogueModel model)
    {
        if (model.File is null || model.Sha256 is null)
        {
            return false;
        }

        string path = Path.Combine(_directory, model.File);
        FileInfo info = new(path);
        if (!info.Exists || (model.Size > 0 && info.Length != model.Size))
        {
            return false;
        }

        if (!_hashes.TryGetValue(path, out (long Length, DateTime Written, string Sha256) known) || known.Length != info.Length || known.Written != info.LastWriteTimeUtc)
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                known = (info.Length, info.LastWriteTimeUtc, Convert.ToHexStringLower(SHA256.HashData(stream)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            _hashes[path] = known;
        }

        return known.Sha256 == model.Sha256;
    }

    /// <summary>The custom models of the library's list, each with whether it is confirmed. An entry that cannot be used safely is left out.</summary>
    private IEnumerable<(CatalogueModel Model, bool Confirmed)> Customs()
    {
        foreach (JsonObject entry in ReadList().OfType<JsonObject>())
        {
            string? name = Text(entry, "name");
            string? file = Text(entry, "file");
            string? sha256 = Text(entry, "sha256")?.ToLowerInvariant();
            if (!ModelLimits.IsName(name) || _catalogue.Find(name!) is not null || Text(entry, "family") is not { } family)
            {
                continue;
            }

            if (file is not null && (!ModelCatalogue.IsPlainFileName(file) || !ModelLimits.IsSha256(sha256)))
            {
                continue;
            }

            long size = entry["size"] is JsonValue s && s.TryGetValue(out long bytes) ? bytes : 0;

            // An entry put here by hand before the library has no mark: its admin placed it, so it counts as confirmed.
            bool confirmed = entry["confirmed"] is not JsonValue c || !c.TryGetValue(out bool value) || value;
            yield return (new CatalogueModel(
                name!, Text(entry, "version") ?? string.Empty, Text(entry, "task") ?? ModelCatalogue.DetectTask, family, file,
                file is null ? null : sha256, size, Source: null, Text(entry, "licence") ?? "not recorded", Text(entry, "licenceUrl"),
                Text(entry, "trainingData") ?? "not recorded", BuiltIn: false, (JsonObject)entry.DeepClone()), confirmed);
        }
    }

    /// <summary>The catalogue's detector of the family: the pattern of a custom model's input and output.</summary>
    private CatalogueModel? Pattern(string family) =>
        _catalogue.Models.FirstOrDefault(model => model.Task == ModelCatalogue.DetectTask && model.Family == family && model.File is not null);

    /// <summary>The detector families a custom model may be: those the catalogue has a detector of.</summary>
    public IReadOnlyList<string> CustomFamilies() =>
        [.. _catalogue.Models.Where(model => model.Task == ModelCatalogue.DetectTask && model.File is not null).Select(model => model.Family).Distinct(StringComparer.Ordinal)];

    /// <summary>The entry as the AI host's registry reads it: the library's own marks and the address left out.</summary>
    private static JsonObject Sendable(CatalogueModel model)
    {
        JsonObject entry = (JsonObject)model.Entry.DeepClone();
        foreach (string key in new[] { "source", "builtIn", "custom", "confirmed" })
        {
            entry.Remove(key);
        }

        return entry;
    }

    private JsonArray ReadList()
    {
        string path = Path.Combine(_directory, ListFile);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return root?["models"] is JsonArray list ? (JsonArray)list.DeepClone() : [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteList(JsonArray list)
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, ListFile);
        string temporary = path + ".new";
        File.WriteAllText(temporary, new JsonObject { ["models"] = list }.ToJsonString(Indented));
        File.Move(temporary, path, overwrite: true);
    }

    private static string? Text(JsonObject entry, string key) =>
        entry[key] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}
