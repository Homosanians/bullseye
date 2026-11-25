using System.Globalization;
using System.Text.Json;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// What the update gate reads from a release's <c>release.json</c> (spec D2-d, made by <c>deploy/release/make-release-json.sh</c>):
/// the target's version, the oldest version that may update to it, its compose contract, its control database schema and its AI host
/// contract. Every other key is left alone, <c>updaterDigest</c> included, which is <c>null</c> until the updater image is published.
/// </summary>
public sealed record ReleaseManifest(string Version, string MinUpgradeFrom, int Compose, int ControlSchema, int AiHost)
{
    /// <summary>Reads the manifest; anything missing, of the wrong type, or not a version throws <see cref="FormatException"/>.</summary>
    public static ReleaseManifest Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string version = VersionAt(root, "version");
            string minimum = VersionAt(root, "minUpgradeFrom");
            return new ReleaseManifest(version, minimum, Number(root, "compose"), Number(Object(root, "schemas"), "control"), Number(Object(root, "contracts"), "aiHost"));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new FormatException("release.json cannot be read: " + error.Message, error);
        }
    }

    private static JsonElement Object(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object
            ? value
            : throw new FormatException($"release.json has no object \"{name}\"");

    private static int Number(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            ? number
            : throw new FormatException($"release.json has no number \"{name}\"");

    private static string VersionAt(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            && ProductVersion.TryParse(value.GetString(), out _)
            ? value.GetString()!
            : throw new FormatException($"release.json has no version \"{name}\"");
}

/// <summary>
/// What the running install is, for the checks before an update: the running version, the schema its control database is at, the
/// compose contract its container was given (null when it was given none), a separate AI host if one is set (null for the one in the
/// image, which the update replaces with its own), the bytes the updater's backup would copy and the bytes free beside them.
/// </summary>
public sealed record PreflightFacts(string RunningVersion, int ControlSchema, int? ComposeContract, ExternalAiFacts? ExternalAi, long BackupBytes, long FreeBytes);

/// <summary>A separate AI host: where it is, and the contract revision it reported; null when it did not answer.</summary>
public sealed record ExternalAiFacts(string Address, int? Contract);

/// <summary>
/// Why an update is refused before anything stops. Each value is the command's exit code: 0 is a pass, 1 a control plane that does
/// not answer, 2 a usage error, so the refusals start at 3. When several hold, all are listed and the lowest names the exit code.
/// </summary>
public enum PreflightRefusal
{
    /// <summary>The database's schema is newer than the target's: the target would refuse to start on it.</summary>
    Schema = 3,

    /// <summary>The running version is below the target's <c>minUpgradeFrom</c>.</summary>
    MinUpgradeFrom = 4,

    /// <summary>The target's compose contract is not the installed one: the compose file or <c>.env</c> must change by hand.</summary>
    Compose = 5,

    /// <summary>
    /// A separate AI host speaks another contract than the target, or does not answer, so it cannot be told. The AI host in the image
    /// never refuses: it is updated with it.
    /// </summary>
    AiContract = 6,

    /// <summary>The target is older than the running version.</summary>
    Downgrade = 7,

    /// <summary>Less than twice the backup's size is free on the data volume.</summary>
    Space = 8,
}

/// <summary>One refusal: its reason and a sentence for the admin.</summary>
public sealed record Refusal(PreflightRefusal Reason, string Message)
{
    /// <summary>The reason as the command's output names it.</summary>
    public string Name => Reason switch
    {
        PreflightRefusal.Schema => "schema",
        PreflightRefusal.MinUpgradeFrom => "min-upgrade-from",
        PreflightRefusal.Compose => "compose",
        PreflightRefusal.AiContract => "ai-contract",
        PreflightRefusal.Downgrade => "downgrade",
        _ => "space",
    };
}

/// <summary>The checks' verdict: every refusal that holds, in exit-code order.</summary>
public sealed record PreflightResult(IReadOnlyList<Refusal> Refused)
{
    public bool Pass => Refused.Count == 0;

    /// <summary>0 on a pass, otherwise the first refusal's code.</summary>
    public int ExitCode => Pass ? 0 : (int)Refused[0].Reason;
}

/// <summary>
/// The update gate before anything stops: an update that would break the install is refused while recording still runs. A pure
/// decision; the command gathers the facts by reading only.
/// </summary>
public static class UpdatePreflight
{
    /// <summary>The backup needs this many times its own size free: the copy, and room for the new release to run beside it.</summary>
    public const int SpaceFactor = 2;

    public static PreflightResult Evaluate(ReleaseManifest target, PreflightFacts running)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(running);
        ProductVersion to = Parsed(target.Version);
        ProductVersion minimum = Parsed(target.MinUpgradeFrom);
        bool known = ProductVersion.TryParse(running.RunningVersion, out ProductVersion from);
        var refused = new List<Refusal>();
        if (running.ControlSchema > target.ControlSchema)
        {
            refused.Add(new Refusal(PreflightRefusal.Schema, Text(
                $"The database is at schema {running.ControlSchema}, newer than the {target.ControlSchema} that {target.Version} knows: {target.Version} would refuse to start on it.")));
        }

        if (!known || from < minimum)
        {
            refused.Add(new Refusal(PreflightRefusal.MinUpgradeFrom, Text(
                $"{target.Version} updates only from {target.MinUpgradeFrom} or later, and this server runs {(known ? from.ToString() : "an unknown version")}. Update to {target.MinUpgradeFrom} first.")));
        }

        if (running.ComposeContract != target.Compose)
        {
            string installed = running.ComposeContract is int contract ? contract.ToString(CultureInfo.InvariantCulture) : "none";
            refused.Add(new Refusal(PreflightRefusal.Compose, Text(
                $"{target.Version} needs compose contract {target.Compose}, and this install has {installed}. Follow the Upgrade notes of its release to change docker-compose.yml and .env by hand.")));
        }

        if (running.ExternalAi is { Contract: null } away)
        {
            refused.Add(new Refusal(PreflightRefusal.AiContract, Text(
                $"The AI host at {away.Address} does not answer, so whether it works with {target.Version} cannot be told. Check that it is reachable, or update the AI host at {away.Address} to {target.Version} first.")));
        }
        else if (running.ExternalAi is { Contract: int contract } external && contract != target.AiHost)
        {
            refused.Add(new Refusal(PreflightRefusal.AiContract, Text(
                $"The AI host at {external.Address} speaks AI contract {contract}, and {target.Version} needs {target.AiHost}. Update the AI host at {external.Address} to {target.Version} first.")));
        }

        if (known && to < from)
        {
            refused.Add(new Refusal(PreflightRefusal.Downgrade, Text(
                $"{target.Version} is older than the running {from}. Going back to an earlier release is done by hand; see Updating, Going back to an earlier release.")));
        }

        long needed = running.BackupBytes > long.MaxValue / SpaceFactor ? long.MaxValue : running.BackupBytes * SpaceFactor;
        if (running.FreeBytes < needed)
        {
            refused.Add(new Refusal(PreflightRefusal.Space, Text(
                $"The backup before the update needs {needed} bytes free on the data volume, twice the {running.BackupBytes} bytes it copies, and {running.FreeBytes} are free.")));
        }

        return new PreflightResult(refused);
    }

    private static string Text(FormattableString message) => message.ToString(CultureInfo.InvariantCulture);

    // A manifest is checked when it is read (ReleaseManifest.Parse), so a version that is not one was made by hand.
    private static ProductVersion Parsed(string text) =>
        ProductVersion.TryParse(text, out ProductVersion version) ? version : throw new FormatException($"release.json names \"{text}\", which is not a version");
}

/// <summary>Sizes on the data volume, for the space check. An interface so that tests can say how full a disk is.</summary>
public interface IDataSpace
{
    /// <summary>The bytes the updater's backup copies: the data directory without <c>models/</c>, <c>backups/</c> and <c>run/</c>.</summary>
    long BackupBytes(string dataDirectory);

    /// <summary>The bytes free to this process on the volume that holds the data directory.</summary>
    long FreeBytes(string dataDirectory);
}

/// <summary>The data volume as it is. It only lists and measures; it opens no file.</summary>
public sealed class DataSpace : IDataSpace
{
    /// <summary>The top-level folders the backup leaves out (spec D2-b, step 4).</summary>
    public static readonly IReadOnlySet<string> LeftOut = new HashSet<string>(["models", "backups", "run"], StringComparer.Ordinal);

    // The recordings index (SegmentIndex.FileName, with its -wal and -shm) is not copied either: a rollback makes it again from the files.
    // It lives on the recordings volume; one at the top of the data directory is left out all the same.
    private const string IndexFile = "index.sqlite";

    public long BackupBytes(string dataDirectory)
    {
        var root = new DirectoryInfo(dataDirectory);
        if (!root.Exists)
        {
            return 0;
        }

        // Hidden files count (on Linux, every dot-file is hidden): the backup copies them too. Links are not followed.
        var top = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        long total = root.EnumerateFiles("*", top).Where(file => !file.Name.StartsWith(IndexFile, StringComparison.Ordinal)).Sum(file => file.Length);
        foreach (DirectoryInfo directory in root.EnumerateDirectories("*", top))
        {
            if (!LeftOut.Contains(directory.Name))
            {
                total += directory.EnumerateFiles("*", options).Sum(file => file.Length);
            }
        }

        return total;
    }

    public long FreeBytes(string dataDirectory)
    {
        string full = Path.GetFullPath(dataDirectory);
        try
        {
            // On Linux any path names its volume; on Windows only a root does.
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }
}
