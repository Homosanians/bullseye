using System.Text.Json;
using System.Text.Json.Serialization;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Host;

/// <summary>
/// The run journal on the disk (<see cref="RunJournal"/>), plain JSON beside the rest of the media core's data. Writing is as
/// <see cref="AppliedConfigurationFile"/> saves: a new file, flushed to the disk, moved over the old one, then the directory
/// synced where the system allows it, so a kill or a power cut leaves one whole journal. Not safe for two writers at once:
/// the caller keeps writes apart.
/// </summary>
internal static class RunJournalFile
{
    public const string FileName = "run-journal.json";

    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>The journal written last; null when there is none or it cannot be read. Never throws.</summary>
    public static RunJournal? Read(string path) => Read(path, out _);

    /// <summary>
    /// The journal written last; null when there is none (<paramref name="unreadable"/> false) or when something is there and
    /// cannot be read (true): empty, cut short, damaged, missing a member, or a directory in its place. Never throws.
    /// </summary>
    public static RunJournal? Read(string path, out bool unreadable)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        unreadable = false;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return null;
            }

            if (JsonSerializer.Deserialize(File.ReadAllBytes(path), RunJournalJson.Default.RunJournal) is { Version: not null, Pending: { } pending } journal
                && !pending.Any(outage => outage?.Id is null))
            {
                return journal;
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Below: what cannot be read is not there.
        }

        unreadable = true;
        return null;
    }

    /// <param name="logger">Where a skipped sync of the directory is said, at Debug; null says nothing.</param>
    /// <exception cref="IOException">The journal could not be written; the one before, if any, is as it was.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public static void Write(string path, RunJournal journal, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(journal);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal, RunJournalJson.Default.RunJournal);

        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full)!;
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

        string temporary = full + ".tmp";
        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, full, overwrite: true);
        AppliedConfigurationFile.SyncDirectory(directory, logger);
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(RunJournal))]
internal sealed partial class RunJournalJson : JsonSerializerContext;
