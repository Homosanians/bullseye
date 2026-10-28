using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// Writes a case as one ZIP archive (D11). It holds one MP4 per clip, joined from its segments by <see cref="ClipMp4Writer"/> as
/// the clip download is (by copy: nothing is encoded again, so there is no audio the recording did not have; a clip over a change
/// of the camera's resolution or codec is one file each side of it), a <c>case.json</c> and a <c>README.txt</c> that say what the
/// clips are and which files belong to them.
/// <para>
/// The segments of every clip are listed first, before a byte is written, so that a media core that does not answer is found
/// while the caller can still answer with a problem. The two description files are written last, after the footage: a clip whose
/// segments retention removed between the listing and the reading has no file, and none is named.
/// Each segment is read through <see cref="SegmentReader"/> one fragment at a time; only the sample tables are held.
/// </para>
/// A failure after the first byte leaves an archive without a central directory (see <see cref="StoredZipWriter"/>), which no reader
/// takes for a whole one, and the exception reaches the caller.
/// </summary>
public static class CaseArchiveWriter
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Writes the case's ZIP to <paramref name="output"/> as D11 says.</summary>
    /// <param name="cameraName">A camera's name from its id; the id itself for a camera that is gone.</param>
    /// <param name="time">Its clock stamps the export; its zone is the box's zone the README gives times in.</param>
    /// <exception cref="Media.MediaUnavailableException">The media core does not answer.</exception>
    public static Task WriteAsync(CaseRecord @case, IReadOnlyList<ClipRecord> clips, Func<string, string> cameraName, Func<string, bool> cameraExists, SegmentReader segments, TimeProvider time, int leftOut, Stream output, CancellationToken cancellation) =>
        WriteAsync(@case, clips, cameraName, cameraExists, segments, time, leftOut, output, forShare: false, cancellation);

    /// <summary>
    /// Writes the case's ZIP; with <paramref name="forShare"/>, as a share link's devices get it (Task 19): no camera id leaves.
    /// Each clip's folder is named by its camera's label (<paramref name="cameraName"/>) and its number, which keeps two cameras
    /// of one label apart, and <c>case.json</c> holds the fields of the shared case's answer only. Without it, the owner's archive.
    /// </summary>
    public static async Task WriteAsync(CaseRecord @case, IReadOnlyList<ClipRecord> clips, Func<string, string> cameraName, Func<string, bool> cameraExists, SegmentReader segments, TimeProvider time, int leftOut, Stream output, bool forShare, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraExists);
        ArgumentNullException.ThrowIfNull(@case);
        ArgumentNullException.ThrowIfNull(clips);
        ArgumentNullException.ThrowIfNull(cameraName);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(output);

        ClipRecord[] ordered = [.. clips.OrderBy(clip => clip.StartUtc).ThenBy(clip => clip.EndUtc).ThenBy(clip => clip.Id, StringComparer.Ordinal)];
        var listed = new IReadOnlyList<Wire.Segment>[ordered.Length];
        for (int index = 0; index < ordered.Length; index++)
        {
            ClipRecord clip = ordered[index];

            // The camera was deleted: nothing is asked of the media core for it, and the clip is listed with no files.
            if (!cameraExists(clip.CameraId))
            {
                listed[index] = [];
                continue;
            }

            listed[index] = await segments.ListAsync(clip.CameraId, clip.Stream, clip.StartUtc, clip.EndUtc, cancellation).ConfigureAwait(false);
        }

        DateTimeOffset exported = time.GetUtcNow();
        var zip = new StoredZipWriter(output);
        try
        {
            var written = new List<string>[ordered.Length];
            for (int index = 0; index < ordered.Length; index++)
            {
                ClipRecord clip = ordered[index];
                written[index] = [];
                IReadOnlyList<Wire.Segment> rest = listed[index];

                // One file for the clip; another from each place the camera's resolution or codec changed.
                while (rest.Count > 0)
                {
                    int number = index + 1;
                    string? name = null;
                    ClipMp4Writer.Result result = await ClipMp4Writer.WriteAsync(
                        clip.CameraId,
                        clip.Stream,
                        rest,
                        clip.StartUtc,
                        clip.EndUtc,
                        segments,
                        async (started, token) =>
                        {
                            name = forShare ? SharedFileName(number, cameraName(clip.CameraId), clip, started) : FileName(number, clip, started);
                            return await zip.BeginEntryAsync(name, started, token).ConfigureAwait(false);
                        },
                        cancellation).ConfigureAwait(false);
                    if (name is not null)
                    {
                        await zip.EndEntryAsync(cancellation).ConfigureAwait(false);
                        written[index].Add(name);
                    }

                    // Nothing more was taken: what is left cannot be read as footage of this clip.
                    if (result.Rest.Count == rest.Count)
                    {
                        break;
                    }

                    rest = result.Rest;
                }
            }

            await AddTextAsync(zip, "case.json", exported, (forShare ? SharedManifestJson(@case, ordered, written, cameraName, exported) : ManifestJson(@case, ordered, written, cameraName, exported)), cancellation).ConfigureAwait(false);
            await AddTextAsync(zip, "README.txt", exported, Readme(@case, ordered, written, cameraName, exported, time.LocalTimeZone, leftOut, forShare), cancellation).ConfigureAwait(false);
            await zip.FinishAsync(cancellation).ConfigureAwait(false);
        }
        catch
        {
            zip.Abandon();
            throw;
        }
        finally
        {
            await zip.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The path of a clip's file in the archive, from the time of its first frame:
    /// <c>clips/&lt;nn&gt;-&lt;camera id&gt;/&lt;yyyyMMdd-HHmmss&gt;Z-&lt;stream&gt;.mp4</c>.
    /// </summary>
    internal static string FileName(int number, ClipRecord clip, DateTimeOffset start) =>
        string.Create(CultureInfo.InvariantCulture, $"clips/{number:00}-{clip.CameraId}/{start.UtcDateTime:yyyyMMdd-HHmmss}Z-{clip.Stream}.mp4");

    /// <summary>
    /// The path of a clip's file in a shared archive: <c>clips/&lt;nn&gt;-&lt;camera label&gt;/&lt;yyyyMMdd-HHmmss&gt;Z-&lt;stream&gt;.mp4</c>.
    /// The label keeps its letters and digits, spaces included; anything a path or a file system would read otherwise becomes a dash.
    /// </summary>
    internal static string SharedFileName(int number, string label, ClipRecord clip, DateTimeOffset start) =>
        string.Create(CultureInfo.InvariantCulture, $"clips/{number:00}-{Label(label)}/{start.UtcDateTime:yyyyMMdd-HHmmss}Z-{clip.Stream}.mp4");

    /// <summary>A camera label as one path segment: at most 60 characters, no separator, dot run or control character; "camera" when nothing is left.</summary>
    internal static string Label(string label)
    {
        var text = new StringBuilder();
        foreach (char letter in label)
        {
            if (text.Length >= 60)
            {
                break;
            }

            bool plain = char.IsLetterOrDigit(letter) || letter is ' ' or '-' or '_' or '(' or ')';
            if (plain)
            {
                text.Append(letter);
            }
            else if (text.Length > 0 && text[^1] != '-')
            {
                text.Append('-');
            }
        }

        string result = text.ToString().Trim(' ', '-');
        return result.Length == 0 ? "camera" : result;
    }

    private static Task AddTextAsync(StoredZipWriter zip, string name, DateTimeOffset modified, string text, CancellationToken cancellation)
    {
        byte[] bytes = new UTF8Encoding(false).GetBytes(text);
        return zip.AddAsync(name, modified, async (entry, token) => await entry.WriteAsync(bytes, token).ConfigureAwait(false), cancellation);
    }

    private static string Utc(DateTimeOffset moment) => moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string ManifestJson(CaseRecord @case, ClipRecord[] clips, List<string>[] files, Func<string, string> cameraName, DateTimeOffset exported)
    {
        var manifest = new
        {
            title = @case.Title,
            summary = @case.Summary,
            exportedAt = Utc(exported),
            clips = clips.Select((clip, index) => new
            {
                camera = cameraName(clip.CameraId),
                cameraId = clip.CameraId,
                stream = clip.Stream,
                start = Utc(clip.StartUtc),
                end = Utc(clip.EndUtc),
                note = clip.Note,
                files = files[index],
            }).ToArray(),
        };
        return JsonSerializer.Serialize(manifest, Json) + "\n";
    }

    /// <summary>The manifest of a shared archive: the fields of the shared case's answer, so no camera id, user name or address.</summary>
    private static string SharedManifestJson(CaseRecord @case, ClipRecord[] clips, List<string>[] files, Func<string, string> cameraName, DateTimeOffset exported)
    {
        var manifest = new
        {
            title = @case.Title,
            summary = @case.Summary,
            exportedAt = Utc(exported),
            clips = clips.Select((clip, index) => new
            {
                id = clip.Id,
                cameraName = cameraName(clip.CameraId),
                stream = clip.Stream,
                start = Utc(clip.StartUtc),
                end = Utc(clip.EndUtc),
                note = clip.Note,
                files = files[index],
            }).ToArray(),
        };
        return JsonSerializer.Serialize(manifest, Json) + "\n";
    }

    private static string Readme(CaseRecord @case, ClipRecord[] clips, List<string>[] files, Func<string, string> cameraName, DateTimeOffset exported, TimeZoneInfo zone, int leftOut, bool forShare)
    {
        var text = new StringBuilder();
        text.Append("Case: ").Append(@case.Title).Append('\n');
        text.Append("Exported: ").Append(Both(exported, zone)).Append('\n');
        if (@case.Summary.Length > 0)
        {
            text.Append('\n').Append("Summary:\n").Append(@case.Summary).Append('\n');
        }

        text.Append('\n').Append(CaseRules.RetentionCopy).Append('\n');
        if (leftOut > 0)
        {
            // A share's recipient is told only that some are left out, never whose scope left them out.
            text.Append('\n').Append(leftOut.ToString(CultureInfo.InvariantCulture)).Append(forShare ? " clips of this case are left out of this share.\n" : " clips were left out: you may not export their cameras.\n");
        }

        for (int index = 0; index < clips.Length; index++)
        {
            ClipRecord clip = clips[index];
            text.Append('\n');
            text.Append("Clip ").Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(": ").Append(cameraName(clip.CameraId)).Append(", ").Append(clip.Stream).Append(" stream\n");
            text.Append("  From: ").Append(Both(clip.StartUtc, zone)).Append('\n');
            text.Append("  To:   ").Append(Both(clip.EndUtc, zone)).Append('\n');
            if (clip.Note.Length > 0)
            {
                text.Append("  Note: ").Append(clip.Note).Append('\n');
            }

            if (files[index].Count == 0)
            {
                text.Append("  No footage was found for this clip.\n");
                continue;
            }

            text.Append("  Files:\n");
            foreach (string file in files[index])
            {
                text.Append("    ").Append(file).Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>A moment in the box's zone and in UTC.</summary>
    private static string Both(DateTimeOffset moment, TimeZoneInfo zone)
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(moment, zone);
        return string.Create(CultureInfo.InvariantCulture, $"{local:yyyy-MM-dd HH:mm:ss zzz} (server time), {moment.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC");
    }
}
