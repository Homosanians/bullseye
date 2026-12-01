using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Updates;

/// <summary>
/// How the last update ended, from the updater's <c>status.json</c>: <c>updated</c> (the updater's <c>done</c>), <c>rolled-back</c> (the
/// switch was undone), <c>interrupted</c> (stopped before the switch, nothing changed; it may be asked again), <c>failed</c> (left for the
/// admin) or <c>refused</c> (turned down before anything stopped). <paramref name="Error"/> is the updater's sentence with every path taken out.
/// <paramref name="Automatic"/> is true when the schedule asked for it (<c>requestedBy: schedule</c>), not an admin.
/// </summary>
public sealed record UpdateResultModel(string State, string? From, string? To, string? Error, DateTimeOffset? At, bool Automatic = false);

/// <summary>
/// The updater as Bullseye sees it: <c>absent</c>, <c>idle</c>, <c>busy</c> (a request waits or an update is in hand; <paramref name="Step"/>
/// names its step) or <c>failed</c> (the last update failed and was left for the admin), and how the last update ended.
/// </summary>
public sealed record UpdaterView(string Presence, string? Step, UpdateResultModel? LastResult);

/// <summary>Why a request was not written.</summary>
public enum UpdateRequestRefusal
{
    None,

    /// <summary>No updater: no fresh heartbeat, or no <c>updates</c> volume.</summary>
    Absent,

    /// <summary>An update is in hand.</summary>
    Busy,

    /// <summary>A request is waiting for the updater to take it.</summary>
    Pending,

    /// <summary>The target is not a version <c>X.Y.Z[-pre]</c>, or the requester neither a user id (32 lower-case hex digits) nor <c>schedule</c>.</summary>
    BadRequest,
}

/// <summary>The id of the request written, or why none was.</summary>
public sealed record UpdateRequestResult(string? Id, UpdateRequestRefusal Refusal);

/// <summary>
/// The files Bullseye and the updater share in the <c>updates</c> volume (release plumbing, Task 7 and 8; docs/src/content/docs/updating.md, "Its
/// files"). It reads the updater's <c>updater.json</c> (a heartbeat every 10 s) and <c>status.json</c>, and writes <c>request.json</c>:
/// <c>{"id", "target", "requestedBy", "at"}</c>, in that order and nothing else, the one shape <c>deploy/updater/updater.sh</c> takes.
/// <para>
/// A request is written whole: a new file under another name in the same folder, then renamed to <c>request.json</c>, so the updater never
/// reads half of one. It is never written over a request still waiting, nor while an update is in hand: one lock in this process, and a
/// look for <c>request.json</c> under it, as only Bullseye makes that name and the updater only takes it away. The folder is the
/// updater's (<c>root:1654</c>, 1775, sticky): Bullseye may add a file and remove its own, never one the updater wrote.
/// </para>
/// </summary>
public sealed partial class UpdaterLink
{
    /// <summary><c>BULLSEYE_UPDATES_DIR</c>'s default, where the compose file mounts the <c>updates</c> volume.</summary>
    public const string DefaultDirectory = "/updates";

    public const string RequestFile = "request.json";

    /// <summary>The updater's history: how each update ended and who asked, one JSON line each (Task 10).</summary>
    public const string HistoryFile = "history";

    // 99 lines and the rolled-back and failed ones, a few hundred bytes each (the updater reads at most 1 MiB of it too).
    private const int MaxHistoryBytes = 1024 * 1024;

    /// <summary>An updater whose heartbeat is older than this is absent: it writes one every 10 s.</summary>
    public static readonly TimeSpan HeartbeatLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// An update in hand whose status and heartbeat are both older than this is taken for an updater that was removed mid-update. A long
    /// step (a backup, a pull) writes no heartbeat, so a stale heartbeat alone does not make an update in hand absent.
    /// </summary>
    public static readonly TimeSpan InHandLimit = TimeSpan.FromHours(1);

    // Bullseye's own temporary files; the updater's are ".updater.*" and ".request.*", so the names never meet.
    private const string TemporaryPrefix = ".bullseye-request-";
    private const int MaxReadBytes = 4096;
    private const string Crockford = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static readonly Lock Writing = new();
    private static readonly HashSet<string> InHand = new(StringComparer.Ordinal)
    {
        "resolving", "verifying", "stopping", "backing-up", "switching", "gating", "rolling-back",
    };

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly RandomNumberGenerator _random;

    public UpdaterLink(string directory, TimeProvider time, RandomNumberGenerator? random = null)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _random = random ?? RandomNumberGenerator.Create();
    }

    /// <summary>
    /// How each update ended, oldest first, from the updater's <c>history</c> (one JSON line each: the newest 100 or so, and every rolled-back and failed one): empty before the first,
    /// and null when the file is there but cannot be read (not a plain file, larger than a history, unreadable), so that a caller that
    /// must know the history (the schedule) asks nothing. A line not in the updater's shape is left out.
    /// </summary>
    public IReadOnlyList<UpdateOutcome>? History()
    {
        string path = Path.Combine(_directory, HistoryFile);
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return [];
            }

            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null)
            {
                return null;
            }

            // One bounded read: at most one byte past the limit, so a file that grows between a look and a read is still refused.
            byte[] buffer = new byte[MaxHistoryBytes + 1];
            int length = 0;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int read;
                while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
                {
                    length += read;
                }
            }

            if (length > MaxHistoryBytes)
            {
                return null;
            }

            var outcomes = new List<UpdateOutcome>();
            foreach (string line in Encoding.UTF8.GetString(buffer, 0, length).Split('\n'))
            {
                if (Outcome(line) is { } outcome)
                {
                    outcomes.Add(outcome);
                }
            }

            return outcomes;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static UpdateOutcome? Outcome(string line)
    {
        if (line.Length is 0 or > 1024)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            Dictionary<string, JsonElement> json = document.RootElement.EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
            string? raw = Text(json, "state");
            string? state = raw == "done" ? "updated" : raw is "rolled-back" or "interrupted" or "failed" or "refused" ? raw : null;
            return state is null || Text(json, "id") is not { } id || !UlidShape().IsMatch(id)
                ? null
                : new UpdateOutcome(id, state, VersionText(json, "from"), VersionText(json, "to"), Text(json, "requestedBy") == "schedule", TimeOf(json));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The updater now, from its heartbeat, its status and a request waiting.</summary>
    public UpdaterView Read()
    {
        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset? beat = ReadObject("updater.json") is { } heartbeat ? TimeOf(heartbeat) : null;
        Status? status = ReadStatus();
        bool fresh = beat is { } at && now - at <= HeartbeatLimit;
        UpdateResultModel? last = status is { InHand: false } ended ? ended.Result : null;

        if (status is { InHand: true } running)
        {
            DateTimeOffset latest = new[] { running.At, beat }.Max() ?? DateTimeOffset.MinValue;
            return fresh || now - latest <= InHandLimit
                ? new UpdaterView("busy", running.State, null)
                : new UpdaterView("absent", null, null);
        }

        if (!fresh)
        {
            return new UpdaterView("absent", null, last);
        }

        if (File.Exists(Path.Combine(_directory, RequestFile)))
        {
            return new UpdaterView("busy", "requested", last);
        }

        return new UpdaterView(last?.State == "failed" ? "failed" : "idle", null, last);
    }

    /// <summary>
    /// Writes a request to update to <paramref name="target"/>, asked by <paramref name="requestedBy"/> (<c>schedule</c>, or the admin's user id as the account store keeps it, 32 lower-case hex
    /// digits, the one other shape the updater takes), and
    /// returns its new id (a ULID); or refuses, writing nothing.
    /// </summary>
    public UpdateRequestResult Request(string target, string requestedBy)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(requestedBy);
        if (!ProductVersion.TryParse(target, out ProductVersion version) || version.Commit is not null || target.StartsWith('v')
            || !(requestedBy == "schedule" || UserIdShape().IsMatch(requestedBy)))
        {
            return new UpdateRequestResult(null, UpdateRequestRefusal.BadRequest);
        }

        lock (Writing)
        {
            if (!Directory.Exists(_directory))
            {
                return new UpdateRequestResult(null, UpdateRequestRefusal.Absent);
            }

            UpdaterView view = Read();
            if (File.Exists(Path.Combine(_directory, RequestFile)))
            {
                return new UpdateRequestResult(null, UpdateRequestRefusal.Pending);
            }

            if (view.Presence == "absent")
            {
                return new UpdateRequestResult(null, UpdateRequestRefusal.Absent);
            }

            if (view.Presence == "busy")
            {
                return new UpdateRequestResult(null, UpdateRequestRefusal.Busy);
            }

            DateTimeOffset now = _time.GetUtcNow();
            string id = NewUlid(now, _random);
            string body = string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"id\":\"{id}\",\"target\":\"{target}\",\"requestedBy\":\"{requestedBy}\",\"at\":\"{now.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\"}}\n");
            string temporary = Path.Combine(_directory, TemporaryPrefix + id + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(Encoding.UTF8.GetBytes(body));
                    stream.Flush(flushToDisk: true);
                }

                // rename(2): the name appears whole. Over nothing, as the look above under the lock found no request.
                File.Move(temporary, Path.Combine(_directory, RequestFile), overwrite: true);
                return new UpdateRequestResult(id, UpdateRequestRefusal.None);
            }
            catch
            {
                TryDelete(temporary);
                throw;
            }
        }
    }

    /// <summary>
    /// Bullseye's own temporary files left by a crash between the write and the rename; the updater ignores them, so they only take room.
    /// </summary>
    public void RemoveLeftovers()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(_directory, TemporaryPrefix + "*.tmp"))
        {
            TryDelete(path);
        }
    }

    /// <summary>A ULID: 48 bits of milliseconds and 80 random bits, in Crockford base 32.</summary>
    public static string NewUlid(DateTimeOffset now, RandomNumberGenerator random)
    {
        ArgumentNullException.ThrowIfNull(random);
        Span<byte> bytes = stackalloc byte[16];
        long ms = Math.Max(0, now.ToUnixTimeMilliseconds());
        for (int i = 5; i >= 0; i--)
        {
            bytes[i] = (byte)(ms & 0xFF);
            ms >>= 8;
        }

        random.GetBytes(bytes[6..]);
        return Base32(bytes);
    }

    // 128 bits as 26 characters of 5 bits, the first holding the top 3 (0 to 7), as a ULID is written.
    private static string Base32(ReadOnlySpan<byte> bytes)
    {
        UInt128 value = 0;
        foreach (byte b in bytes)
        {
            value = (value << 8) | b;
        }

        Span<char> text = stackalloc char[26];
        for (int i = 25; i >= 0; i--)
        {
            text[i] = Crockford[(int)(value & 31)];
            value >>= 5;
        }

        return new string(text);
    }

    private Status? ReadStatus()
    {
        if (ReadObject("status.json") is not { } status
            || Text(status, "state") is not { } state)
        {
            return null;
        }

        bool inHand = InHand.Contains(state);
        string? reported = state switch
        {
            "done" => "updated",
            "rolled-back" or "interrupted" or "failed" or "refused" => state,
            _ => null,
        };
        if (!inHand && reported is null)
        {
            return null;
        }

        DateTimeOffset? at = TimeOf(status);
        return new Status(
            inHand,
            state,
            at,
            reported is null ? null : new UpdateResultModel(reported, VersionText(status, "from"), VersionText(status, "to"), Redact(Text(status, "error")), at, Text(status, "requestedBy") == "schedule"));
    }

    private Dictionary<string, JsonElement>? ReadObject(string name)
    {
        string path = Path.Combine(_directory, name);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Length > MaxReadBytes)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static string? Text(Dictionary<string, JsonElement> json, string name) =>
        json.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? VersionText(Dictionary<string, JsonElement> json, string name) =>
        Text(json, name) is { } text && ProductVersion.TryParse(text, out _) && text.Length <= 64 ? text : null;

    private static DateTimeOffset? TimeOf(Dictionary<string, JsonElement> json) =>
        Text(json, "at") is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
            ? at
            : null;

    // The updater's sentences may name its paths (the install folder, /updates, /data); the API names none.
    private static string? Redact(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return null;
        }

        string text = AbsolutePath().Replace(error, "(a path)");
        text = new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]);
        return text.Length <= 500 ? text : text[..500];
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left for RemoveLeftovers at the next start.
        }
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex UserIdShape();

    [GeneratedRegex("^[0-9A-HJKMNP-TV-Z]{26}$")]
    private static partial Regex UlidShape();

    // A path: a slash that does not follow a word character or a dot (so "and/or" and "0.2.0/x" stay), then anything up to a space or quote.
    [GeneratedRegex("""(?<![\w.])/[^\s'"`]*""")]
    private static partial Regex AbsolutePath();

    private sealed record Status(bool InHand, string State, DateTimeOffset? At, UpdateResultModel? Result);
}
