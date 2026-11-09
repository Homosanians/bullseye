using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Contracts.Ai;

namespace Bullseye.Ai.Host;

/// <summary>
/// The AI host's cache of the models the control host sent it (1d Task 18b): <c>&lt;data&gt;/ai/models</c>, its own folder,
/// with a <c>models.json</c> the registry reads beside the image's. The control host holds the library and sends each model over its link
/// (<c>PutModel</c>), so an AI host in another container or on another machine needs no shared folder and never downloads.
/// <para>
/// A file is written to a temporary name in this folder, its SHA-256 checked against the entry's, and only then renamed into place as
/// <c>&lt;sha256&gt;.onnx</c>: a name from the entry never becomes a path. A file that differs, is longer or shorter than said, or comes
/// with an entry that cannot be used is deleted and refused. One change at a time; after each the registry is read again.
/// </para>
/// </summary>
public sealed class SentModels : IDisposable
{
    private const string FileSuffix = ".onnx";
    private const string IncomingPrefix = ".incoming-";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly string _directory;
    private readonly Action _reload;
    private readonly Func<string?> _inUse;
    private readonly long _capacity;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _listGate = new();

    /// <param name="directory">The cache folder; made when the first model comes.</param>
    /// <param name="reload">Reads the registry again; called after every change.</param>
    /// <param name="inUse">The model the cameras use now: never taken out to make room. Null for none.</param>
    /// <param name="capacity">The most the cache holds in all; <see cref="ModelLimits.MaxCacheBytes"/> unless a test names less.</param>
    public SentModels(string directory, Action reload, Func<string?>? inUse = null, long capacity = ModelLimits.MaxCacheBytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(reload);
        _directory = directory;
        _reload = reload;
        _inUse = inUse ?? (() => null);
        _capacity = capacity;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>The cache folder.</summary>
    public string Directory => _directory;

    /// <summary>Takes one model: the first part's entry and size, then the file in the later parts.</summary>
    public async Task<PutModelReply> PutAsync(IAsyncEnumerable<ModelPart> parts, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(parts);
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        string? incoming = null;
        try
        {
            await using IAsyncEnumerator<ModelPart> reader = parts.GetAsyncEnumerator(cancellation);
            if (!await reader.MoveNextAsync().ConfigureAwait(false))
            {
                return Refused("Nothing was sent.");
            }

            ModelPart first = reader.Current;
            if (Entry(first.EntryJson, first.Size, out string? problem) is not { } entry)
            {
                return Refused(problem!);
            }

            string name = entry["name"]!.GetValue<string>();
            string? sha256 = entry["sha256"]?.GetValue<string>();
            System.IO.Directory.CreateDirectory(_directory);
            if (sha256 is not null)
            {
                incoming = Path.Combine(_directory, IncomingPrefix + Guid.NewGuid().ToString("N"));
                string? written = await WriteAsync(incoming, first, reader, first.Size, sha256, cancellation).ConfigureAwait(false);
                if (written is not null)
                {
                    return Refused(written);
                }

                string file = sha256 + FileSuffix;
                File.Move(incoming, Path.Combine(_directory, file), overwrite: true);
                incoming = null;
                entry["file"] = file;
            }
            else if (first.Chunk.Length > 0 || await reader.MoveNextAsync().ConfigureAwait(false))
            {
                return Refused("An entry without a file came with bytes.");
            }

            JsonArray models = ReadList();
            JsonNode? same = models.FirstOrDefault(node => node?["name"]?.GetValue<string>() == name);
            if (same is not null)
            {
                models.Remove(same);
            }

            if (!MakeRoom(models, first.Size))
            {
                // Nothing more can go: the new file is deleted below, with the list as it was.
                if (entry["file"] is JsonValue f && f.TryGetValue(out string? kept) && !ReadList().Any(node => node?["file"]?.GetValue<string>() == kept))
                {
                    TryDelete(Path.Combine(_directory, kept));
                }

                return Refused("The AI host's model cache is full.");
            }

            models.Add(entry);
            WriteList(models);
            _reload();
            return new PutModelReply { Accepted = true };
        }
        finally
        {
            if (incoming is not null)
            {
                TryDelete(incoming);
            }

            _gate.Release();
        }
    }

    /// <summary>The models the cache keeps, by name and SHA-256 (empty for an entry without a file).</summary>
    public IReadOnlyList<(string Name, string Sha256)> List()
    {
        lock (_listGate)
        {
            return [.. ReadList()
                .OfType<JsonObject>()
                .Select(node => (Name: node["name"] is JsonValue n && n.TryGetValue(out string? name) ? name : null,
                    Sha256: node["sha256"] is JsonValue h && h.TryGetValue(out string? hash) ? hash : string.Empty))
                .Where(model => model.Name is not null)
                .Select(model => (model.Name!, model.Sha256))];
        }
    }

    /// <summary>
    /// Takes models out of <paramref name="models"/>, those sent longest ago first and never the one in use, until <paramref name="adding"/>
    /// more bytes fit under the capacity. False when they cannot.
    /// </summary>
    private bool MakeRoom(JsonArray models, long adding)
    {
        long Size(JsonNode? node) =>
            node?["file"] is JsonValue f && f.TryGetValue(out string? file) && File.Exists(Path.Combine(_directory, file))
                ? new FileInfo(Path.Combine(_directory, file)).Length
                : 0;

        long total = models.Sum(Size);
        string? inUse = _inUse();
        foreach (JsonNode? node in models.ToList())
        {
            if (total + adding <= _capacity)
            {
                break;
            }

            if (node?["name"]?.GetValue<string>() == inUse)
            {
                continue;
            }

            total -= Size(node);
            models.Remove(node);
        }

        return total + adding <= _capacity;
    }

    /// <summary>Takes a sent model out of the cache. False when the cache has none of that name.</summary>
    public async Task<bool> RemoveAsync(string name, CancellationToken cancellation)
    {
        if (!ModelLimits.IsName(name))
        {
            return false;
        }

        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            JsonArray models = ReadList();
            JsonNode? same = models.FirstOrDefault(node => node?["name"]?.GetValue<string>() == name);
            if (same is null)
            {
                return false;
            }

            models.Remove(same);
            WriteList(models);
            _reload();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The entry the first part carries, checked: a name that is never a path, and a hash and size for a file.</summary>
    private static JsonObject? Entry(string json, long size, out string? problem)
    {
        problem = null;
        JsonObject? entry;
        try
        {
            entry = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            entry = null;
        }

        if (entry is null)
        {
            problem = "The entry cannot be read.";
            return null;
        }

        string? name = entry["name"] is JsonValue n && n.TryGetValue(out string? text) ? text : null;
        if (!ModelLimits.IsName(name))
        {
            problem = "The entry's name cannot be used.";
            return null;
        }

        string? sha256 = entry["sha256"] is JsonValue h && h.TryGetValue(out string? hash) ? hash.ToLowerInvariant() : null;
        if (sha256 is null)
        {
            if (size != 0 || entry["file"] is not null)
            {
                problem = "The entry names a file but no SHA-256.";
                return null;
            }

            return entry;
        }

        if (!ModelLimits.IsSha256(sha256))
        {
            problem = "The entry's SHA-256 is not 64 hex digits.";
            return null;
        }

        if (size is <= 0 or > ModelLimits.MaxFileBytes)
        {
            problem = "The file's size is not one this host takes.";
            return null;
        }

        entry["sha256"] = sha256;
        return entry;
    }

    /// <returns>Null when the file is whole and its hash is the entry's; otherwise why not.</returns>
    private static async Task<string?> WriteAsync(string path, ModelPart first, IAsyncEnumerator<ModelPart> reader, long size, string sha256, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written = 0;
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            ModelPart? part = first;
            while (part is not null)
            {
                if (part.Chunk.Length > 0)
                {
                    written += part.Chunk.Length;
                    if (written > size)
                    {
                        return "The file is longer than its size.";
                    }

                    hash.AppendData(part.Chunk.Span);
                    await file.WriteAsync(part.Chunk.Memory, cancellation).ConfigureAwait(false);
                }

                part = await reader.MoveNextAsync().ConfigureAwait(false) ? reader.Current : null;
            }

            await file.FlushAsync(cancellation).ConfigureAwait(false);
        }

        if (written != size)
        {
            return "The file is shorter than its size.";
        }

        string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        return actual == sha256 ? null : "The file's SHA-256 is not the entry's.";
    }

    private JsonArray ReadList()
    {
        string path = Path.Combine(_directory, "models.json");
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(File.ReadAllText(path))?["models"] is JsonArray list ? (JsonArray)list.DeepClone() : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Writes the list through a temporary file, then deletes every model file no entry names and any left-over incoming file.</summary>
    private void WriteList(JsonArray models)
    {
        System.IO.Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "models.json");
        string temporary = path + ".new";
        File.WriteAllText(temporary, new JsonObject { ["models"] = models }.ToJsonString(Indented));
        lock (_listGate)
        {
            File.Move(temporary, path, overwrite: true);
        }

        var named = new HashSet<string>(
            models.Select(node => node?["file"] is JsonValue f && f.TryGetValue(out string? file) ? file : null).OfType<string>(),
            StringComparer.Ordinal);
        foreach (string file in System.IO.Directory.EnumerateFiles(_directory, "*" + FileSuffix))
        {
            if (!named.Contains(Path.GetFileName(file)))
            {
                TryDelete(file);
            }
        }

        foreach (string file in System.IO.Directory.EnumerateFiles(_directory, IncomingPrefix + "*"))
        {
            TryDelete(file);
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
            // Left behind; the next change sweeps a model file no entry names.
        }
    }

    private static PutModelReply Refused(string reason) => new() { Accepted = false, Refused = reason };
}
