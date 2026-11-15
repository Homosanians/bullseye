using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Host.Media;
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
    public static async Task WriteAsync(CaseRecord @case, IReadOnlyList<ClipRecord> clips, Func<string, string> cameraName, Func<string, bool> cameraExists, SegmentReader segments, TimeProvider time, int leftOut, Stream output, bool forShare, CancellationToken cancellation, ClipMasking? masking = null)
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
        var streams = new string[ordered.Length];
        var fallbacks = new StreamFallback[ordered.Length];
        for (int index = 0; index < ordered.Length; index++)
        {
            ClipRecord clip = ordered[index];
            streams[index] = clip.Stream;

            // The camera was deleted: nothing is asked of the media core for it, and the clip is listed with no files.
            if (!cameraExists(clip.CameraId))
            {
                listed[index] = [];
                continue;
            }

            // Retention by space keeps main fewer days than sub: a clip whose stream kept less of the span than the other takes the other.
            StreamChoice choice = await segments.ChooseAsync(clip.CameraId, clip.Stream, clip.StartUtc, clip.EndUtc, cancellation).ConfigureAwait(false);
            streams[index] = choice.Stream;
            listed[index] = choice.Segments;
            fallbacks[index] = choice.Fallback;
        }

        DateTimeOffset exported = time.GetUtcNow();
        var zip = new StoredZipWriter(output);
        try
        {
            var written = new List<string>[ordered.Length];
            for (int index = 0; index < ordered.Length; index++)
            {
                ClipRecord clip = ordered[index];
                (written[index], MediaUnavailableException? unread) = await WriteClipAsync(zip, index + 1, clip, streams[index], listed[index], cameraName, segments, forShare, cancellation, masking).ConfigureAwait(false);

                // The stream's segments are listed, but none could be read: the other stream is tried, and taken only if it gave a file.
                // When one of them is listed and its file is gone, the other is taken only if it covers the clip whole: never a part of it.
                if (written[index].Count == 0 && listed[index].Count > 0 && streams[index] == clip.Stream)
                {
                    string other = SegmentReader.OtherStream(clip.Stream);
                    IReadOnlyList<Wire.Segment> theirs = await segments.ListAsync(clip.CameraId, other, clip.StartUtc, clip.EndUtc, cancellation).ConfigureAwait(false);
                    List<string> files = [];
                    if (theirs.Count > 0 && (unread is null || CoversWhole(theirs, clip)))
                    {
                        (files, MediaUnavailableException? theirsUnread) = await WriteClipAsync(zip, index + 1, clip, other, theirs, cameraName, segments, forShare, cancellation, masking).ConfigureAwait(false);
                        if (theirsUnread is not null)
                        {
                            ExceptionDispatchInfo.Throw(theirsUnread);
                        }
                    }

                    if (files.Count > 0)
                    {
                        streams[index] = other;
                        fallbacks[index] = StreamFallback.Missing;
                        written[index] = files;
                    }
                }

                if (unread is not null && written[index].Count == 0)
                {
                    ExceptionDispatchInfo.Throw(unread);
                }

                // Nothing of the clip was written: no stream is named for it.
                if (written[index].Count == 0)
                {
                    streams[index] = clip.Stream;
                    fallbacks[index] = StreamFallback.None;
                }
            }

            string?[] named = [.. streams.Select((stream, index) => written[index].Count == 0 ? null : stream)];
            await AddTextAsync(zip, "case.json", exported, (forShare ? SharedManifestJson(@case, ordered, named, written, cameraName, exported) : ManifestJson(@case, ordered, named, written, cameraName, exported)), cancellation).ConfigureAwait(false);
            await AddTextAsync(zip, "README.txt", exported, Readme(@case, ordered, named, fallbacks, written, cameraName, exported, time.LocalTimeZone, leftOut, forShare), cancellation).ConfigureAwait(false);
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
    /// Writes one clip of <paramref name="stream"/> from <paramref name="listed"/>: one file for the clip, another from each place the
    /// camera's resolution or codec changed. Answers the names of the files written; none when nothing could be read. A segment that
    /// is listed and whose file is gone before anything of the clip was written is answered (<c>Unread</c>, with no file), so that the
    /// other stream may give the clip whole; after that it is thrown, and the archive is not finished.
    /// </summary>
    private static async Task<(List<string> Files, MediaUnavailableException? Unread)> WriteClipAsync(StoredZipWriter zip, int number, ClipRecord clip, string stream, IReadOnlyList<Wire.Segment> listed, Func<string, string> cameraName, SegmentReader segments, bool forShare, CancellationToken cancellation, ClipMasking? masking = null)
    {
        List<string> written = [];
        IReadOnlyList<Wire.Segment> rest = listed;
        while (rest.Count > 0)
        {
            string? name = null;
            DateTimeOffset started = default;
            // A camera with privacy masks: the file is copied to the box first, then encoded again into the archive with the masks
            // burned in.
            // The masks as this file begins: its writes stop if they change meanwhile.
            string maskRevision = masking?.Revision(clip.CameraId) ?? string.Empty;
            bool Same() => (masking?.Revision(clip.CameraId) ?? string.Empty) == maskRevision;
            await using MaskedClip? masked = masking is null ? null : await masking.ForAsync(clip.CameraId, wait: true, cancellation).ConfigureAwait(false);
            ClipMp4Writer.Result result;
            try
            {
                result = await ClipMp4Writer.WriteAsync(
                    clip.CameraId,
                    stream,
                    rest,
                    clip.StartUtc,
                    clip.EndUtc,
                    segments,
                    async (first, token) =>
                    {
                        started = first;
                        name = forShare ? SharedFileName(number, cameraName(clip.CameraId), stream, first) : FileName(number, clip.CameraId, stream, first);
                        return masked is null ? new MaskGuardStream(await zip.BeginEntryAsync(name, first, token).ConfigureAwait(false), Same) : masked.Stream;
                    },
                    cancellation).ConfigureAwait(false);
            }
            catch (MediaUnavailableException missing) when (missing.SegmentFileMissing && name is null && written.Count == 0)
            {
                return ([], missing);
            }
            if (name is not null)
            {
                if (masked is not null)
                {
                    Stream entry = await zip.BeginEntryAsync(name, started, cancellation).ConfigureAwait(false);
                    await masked.EncodeIntoAsync(masking!.Masker, new MaskGuardStream(entry, Same), cancellation).ConfigureAwait(false);
                }

                await zip.EndEntryAsync(cancellation).ConfigureAwait(false);
                written.Add(name);
            }

            // Nothing more was taken: what is left cannot be read as footage of this clip.
            if (result.Rest.Count == rest.Count)
            {
                break;
            }

            rest = result.Rest;
        }

        return (written, null);
    }

    /// <summary>Whether <paramref name="theirs"/> covers the clip's span as a stream that keeps it whole does (<see cref="SegmentReader.WholeSlack"/>).</summary>
    private static bool CoversWhole(IReadOnlyList<Wire.Segment> theirs, ClipRecord clip) =>
        SegmentReader.Covered(theirs, clip.StartUtc, clip.EndUtc) >= (long)(clip.EndUtc - clip.StartUtc).TotalMilliseconds - (long)SegmentReader.WholeSlack.TotalMilliseconds;

    /// <summary>
    /// The path of a clip's file in the archive, from the time of its first frame:
    /// <c>clips/&lt;nn&gt;-&lt;camera id&gt;/&lt;yyyyMMdd-HHmmss&gt;Z-&lt;stream&gt;.mp4</c>, the stream being the one the file holds.
    /// </summary>
    internal static string FileName(int number, string cameraId, string stream, DateTimeOffset start) =>
        string.Create(CultureInfo.InvariantCulture, $"clips/{number:00}-{cameraId}/{start.UtcDateTime:yyyyMMdd-HHmmss}Z-{stream}.mp4");

    /// <summary>
    /// The path of a clip's file in a shared archive: <c>clips/&lt;nn&gt;-&lt;camera label&gt;/&lt;yyyyMMdd-HHmmss&gt;Z-&lt;stream&gt;.mp4</c>.
    /// The label keeps its letters and digits, spaces included; anything a path or a file system would read otherwise becomes a dash.
    /// </summary>
    internal static string SharedFileName(int number, string label, string stream, DateTimeOffset start) =>
        string.Create(CultureInfo.InvariantCulture, $"clips/{number:00}-{Label(label)}/{start.UtcDateTime:yyyyMMdd-HHmmss}Z-{stream}.mp4");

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

    private static string ManifestJson(CaseRecord @case, ClipRecord[] clips, string?[] streams, List<string>[] files, Func<string, string> cameraName, DateTimeOffset exported)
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
                stream = streams[index],
                start = Utc(clip.StartUtc),
                end = Utc(clip.EndUtc),
                note = clip.Note,
                files = files[index],
            }).ToArray(),
        };
        return JsonSerializer.Serialize(manifest, Json) + "\n";
    }

    /// <summary>The manifest of a shared archive: the fields of the shared case's answer, so no camera id, user name or address.</summary>
    private static string SharedManifestJson(CaseRecord @case, ClipRecord[] clips, string?[] streams, List<string>[] files, Func<string, string> cameraName, DateTimeOffset exported)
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
                stream = streams[index],
                start = Utc(clip.StartUtc),
                end = Utc(clip.EndUtc),
                note = clip.Note,
                files = files[index],
            }).ToArray(),
        };
        return JsonSerializer.Serialize(manifest, Json) + "\n";
    }

    private static string Readme(CaseRecord @case, ClipRecord[] clips, string?[] streams, StreamFallback[] fallbacks, List<string>[] files, Func<string, string> cameraName, DateTimeOffset exported, TimeZoneInfo zone, int leftOut, bool forShare)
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
            text.Append("Clip ").Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(": ").Append(cameraName(clip.CameraId));

            // A clip with no file names no stream: it has none in the archive.
            text.Append(streams[index] is { } stream ? $", {stream} stream\n" : "\n");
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

            if (fallbacks[index] != StreamFallback.None)
            {
                // The clip was added in the other quality, which retention removed for all or part of this span.
                string quality = streams[index] == "sub" ? "standard" : "high";
                string reach = fallbacks[index] == StreamFallback.Partial ? "the whole clip" : "this clip";
                text.Append("  Only ").Append(quality).Append(" quality is kept for ").Append(reach).Append(".\n");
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
