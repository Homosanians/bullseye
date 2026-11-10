using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using KeyframeMiss = Bullseye.Contracts.Media.KeyframeMiss;
using KeyframeWire = Bullseye.Contracts.Media.KeyframeWire;

namespace Bullseye.Media.Host;

/// <summary>
/// <c>GET /keyframes/{camera}/{stream}?at=&lt;unix ms&gt;,…</c>: the keyframes of up to <see cref="KeyframeWire.MaxMoments"/> moments of a
/// recording, for the browser to decode (trick play), as <see cref="KeyframeWire"/> lays them out. Only the control plane asks,
/// with a ticket of use <c>recordings</c>, as playback's. Each moment's keyframe is the one at or before it, found as a still's
/// is (the index's keyframe offsets, or the file's box headers); of its fragment only the <c>moof</c> and the keyframe's own bytes
/// are read, and the decoder configuration comes from the segment's init segment. The media core decodes nothing.
/// <para>
/// The reads take one place among the still reads (<see cref="StillReads"/>: four at once, eight waiting two seconds) while the
/// answer is read, never while it is written, so trick play and stills together never take more of the disk than stills alone
/// did, and a viewer that stops reading holds no place; recording is never waited on. The answer, reads and writes, takes at
/// most <see cref="AnswerDeadline"/>. A segment being written is not read (its moments say <see cref="KeyframeMiss.NotYet"/>).
/// </para>
/// <list type="bullet">
/// <item>400: no moment, more than <see cref="KeyframeWire.MaxMoments"/>, or one that is not a whole number of milliseconds.</item>
/// <item>401: the ticket is missing, expired or for something else.</item>
/// <item>503: the media core keeps no index, or four reads run and eight wait (<c>Retry-After: 1</c>).</item>
/// <item>200: the answer, a record for each moment in the order asked; what a moment lacks is said in its record.</item>
/// </list>
/// </summary>
public static class KeyframeEndpoint
{
    /// <summary>The timescale the recorder writes its files with.</summary>
    private const uint Timescale = (uint)MediaTime.ClockRate;

    /// <summary>The longest an answer may take, its reads and its writes: past it the connection is closed.</summary>
    public static readonly TimeSpan AnswerDeadline = TimeSpan.FromSeconds(15);

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/keyframes/{camera}/{stream}", KeyframesAsync);
    }

    private static async Task KeyframesAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        if (!SegmentPath.IsValidCameraId(camera) || stream is not ("main" or "sub"))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such stream.").ConfigureAwait(false);
            return;
        }

        StreamRole role = stream == "sub" ? StreamRole.Sub : StreamRole.Main;
        IServiceProvider services = context.RequestServices;
        if (!MediaEndpoints.Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, stream, MediaTicket.UseRecordings))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        if (KeyframeWire.Moments(context.Request.Query["at"]) is not { } moments)
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, $"The moments are 1 to {KeyframeWire.MaxMoments} whole numbers of Unix milliseconds, comma-separated.").ConfigureAwait(false);
            return;
        }

        if (services.GetRequiredService<MediaCore>().Index is not { } index)
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "The recorder keeps no index of its recordings.").ConfigureAwait(false);
            return;
        }

        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        TimeProvider time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        // The whole answer, reads and writes, is bounded: a viewer that stops reading cannot keep a read place, nor the
        // connection, for longer than this.
        using var deadline = new CancellationTokenSource(AnswerDeadline, time);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
        CancellationToken cancellation = bounded.Token;

        List<ReadOnlyMemory<byte>> parts;
        IDisposable? turn = await services.GetRequiredService<StillReads>().EnterAsync(cancellation).ConfigureAwait(false);
        if (turn is null)
        {
            context.Response.Headers.RetryAfter = "1";
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "Too many pictures are being read; try again.").ConfigureAwait(false);
            return;
        }

        var answer = new Answer(services.GetRequiredService<ISegmentStore>(), index, camera, role);
        try
        {
            // Read whole (at most MaxAnswerBytes) under the read place, which goes before a byte is written: a slow reader
            // of the answer holds no place among the still reads.
            parts = [KeyframeWire.Magic.ToArray()];
            long length = KeyframeWire.Magic.Length;
            bool cut = false;
            foreach (long atMs in moments)
            {
                if (length >= KeyframeWire.MaxAnswerBytes)
                {
                    cut = true;
                    break;
                }

                foreach (ReadOnlyMemory<byte> part in await answer.ForAsync(atMs, logger, cancellation).ConfigureAwait(false))
                {
                    parts.Add(part);
                    length += part.Length;
                }
            }

            parts.Add(KeyframeWire.EndRecord(cut));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Gone, or past the deadline: nothing has been sent.
            context.Abort();
            return;
        }
        finally
        {
            answer.Dispose();
            turn.Dispose();
        }

        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = KeyframeWire.ContentType;
        response.Headers.CacheControl = "no-store";
        response.ContentLength = parts.Sum(part => (long)part.Length);
        try
        {
            foreach (ReadOnlyMemory<byte> part in parts)
            {
                await response.Body.WriteAsync(part, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A reader that did not take the answer within the deadline: the connection goes.
            HostLog.KeyframesNotTaken(logger, camera, role == StreamRole.Sub ? "sub" : "main");
            context.Abort();
        }
        catch (IOException error)
        {
            // The viewer's connection was reset while the answer went out.
            HostLog.KeyframesConnectionLost(logger, error, camera, role == StreamRole.Sub ? "sub" : "main");
        }
    }

    /// <summary>One answer's reads: each segment's file opened once and its configuration read once; each keyframe sent once.</summary>
    private sealed class Answer(ISegmentStore store, SegmentIndex index, string camera, StreamRole role) : IDisposable
    {
        private readonly Dictionary<SegmentId, Stream?> _files = [];
        private readonly Dictionary<SegmentId, SegmentVideo?> _videos = [];
        private readonly Dictionary<(SegmentId, long), (long KeyframeMs, long NextMs)> _sent = [];
        private SegmentVideo? _configured;

        /// <summary>The records of one moment: a config first when the keyframe's differs from the last one sent.</summary>
        public async Task<IReadOnlyList<ReadOnlyMemory<byte>>> ForAsync(long atMs, ILogger logger, CancellationToken cancellation)
        {
            try
            {
                return await ReadAsync(atMs, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (error is SqliteException or SegmentStoreException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException or OverflowException)
            {
                HostLog.StillUnavailable(logger, error, camera, role == StreamRole.Sub ? "sub" : "main");
                return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.Unreadable)];
            }
        }

        private async Task<IReadOnlyList<ReadOnlyMemory<byte>>> ReadAsync(long atMs, CancellationToken cancellation)
        {
            if (index.KeyframeAt(camera, role, DateTimeOffset.FromUnixTimeMilliseconds(atMs)) is not { } place)
            {
                return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.NoRecording)];
            }

            if (place.SegmentOpen)
            {
                return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.NotYet)];
            }

            SegmentId segment = place.Segment.Id;
            if (!_files.TryGetValue(segment, out Stream? file))
            {
                file = store.OpenRead(segment);
                _files[segment] = file;
            }

            if (file is null)
            {
                return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.NoRecording)];
            }

            if (place.FromFile)
            {
                if (StillSlicer.FromFile(file, place.Segment, DateTimeOffset.FromUnixTimeMilliseconds(atMs), Timescale) is not { } walked)
                {
                    return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.NoRecording)];
                }

                place = walked;
            }

            if (_sent.TryGetValue((segment, place.FragmentStart), out (long KeyframeMs, long NextMs) sent))
            {
                return [KeyframeWire.SameRecord(atMs, sent.KeyframeMs, sent.NextMs)];
            }

            if (!_videos.TryGetValue(segment, out SegmentVideo? video))
            {
                video = await KeyframeReader.VideoAsync(file, place, cancellation).ConfigureAwait(false);
                _videos[segment] = video;
            }

            if (video is null)
            {
                return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.Unreadable)];
            }

            switch (await KeyframeReader.ReadAsync(file, place, video, cancellation).ConfigureAwait(false))
            {
                case KeyframeRead.Found found:
                    long keyframeMs = found.KeyframeUtc.ToUnixTimeMilliseconds();
                    long nextMs = found.NextUtc.ToUnixTimeMilliseconds();
                    _sent[(segment, place.FragmentStart)] = (keyframeMs, nextMs);
                    var parts = new List<ReadOnlyMemory<byte>>(3);
                    if (_configured is null || !_configured.Configuration.Equals(video.Configuration))
                    {
                        _configured = video;
                        parts.Add(KeyframeWire.ConfigRecord(video.Configuration.CodecString, video.Configuration.Width, video.Configuration.Height, video.Configuration.ConfigurationRecord.Span));
                    }

                    parts.Add(KeyframeWire.KeyframeHead(atMs, keyframeMs, nextMs, found.Sample.Length));
                    parts.Add(found.Sample);
                    return parts;
                case KeyframeRead.TooLarge:
                    return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.TooLarge)];
                default:
                    return [KeyframeWire.NoneRecord(atMs, KeyframeMiss.Unreadable)];
            }
        }

        public void Dispose()
        {
            foreach (Stream? file in _files.Values)
            {
                file?.Dispose();
            }
        }
    }
}
