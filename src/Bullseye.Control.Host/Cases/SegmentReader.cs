using System.Net;
using Bullseye.Control.Host.Media;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// Reads segments from the media core for the case archive (and, in Task 19, for a shared link): the list of the segments that
/// overlap a span, and one segment file as a stream. Opens a file with a recordings ticket and, when the media core refuses the
/// ticket, asks once more with the key read again, as the video routes do.
/// </summary>
public sealed class SegmentReader(IMediaCore media, MediaTickets tickets)
{
    /// <summary>The segments of one stream that overlap <paramref name="from"/> to <paramref name="to"/> (the end is not included), oldest first.</summary>
    /// <remarks>
    /// The list is whole or there is none: a clip, an export or a shared link made from a list the index is still filling would
    /// be missing footage without a word, and an empty main list sends a clip to the sub stream. While the media core's index is
    /// rebuilt this throws <see cref="MediaUnavailableException"/> with <see cref="MediaUnavailableException.RecordingsIndexing"/>.
    /// </remarks>
    /// <exception cref="MediaUnavailableException">The media core does not answer, or its index is still being rebuilt.</exception>
    /// <exception cref="MediaRefusedException">The media core cannot use the request.</exception>
    public async Task<IReadOnlyList<Wire.Segment>> ListAsync(string cameraId, string stream, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        Wire.SegmentsReply reply = await media.ListSegmentsAsync(
            new Wire.SegmentsRequest
            {
                CameraId = cameraId,
                Role = RoleOf(stream),
                FromUnixMs = from.ToUnixTimeMilliseconds(),
                ToUnixMs = to.ToUnixTimeMilliseconds(),
                // Asked for so that "being indexed" can be told apart from a media core that does not answer; a partial list is never used.
                AcceptIncomplete = true,
            },
            cancellation).ConfigureAwait(false);
        if (reply.IndexIncomplete)
        {
            throw new MediaUnavailableException("The index of the recordings is still being rebuilt.") { RecordingsIndexing = true };
        }

        return [.. reply.Segments];
    }

    /// <summary>
    /// Whether the media core's index still has the segment of <paramref name="stream"/> that starts at <paramref name="startMs"/>.
    /// Asked for a partial list and decided from it even while the index is still filling: such a list may lack a file that
    /// has no row yet, never a row the index has, and a row leaves the index only when retention has removed its file.
    /// </summary>
    /// <exception cref="MediaUnavailableException">The media core does not answer.</exception>
    /// <exception cref="MediaRefusedException">The media core cannot use the request.</exception>
    public async Task<bool> IsListedAsync(string cameraId, string stream, long startMs, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        Wire.SegmentsReply reply = await media.ListSegmentsAsync(
            new Wire.SegmentsRequest { CameraId = cameraId, Role = RoleOf(stream), FromUnixMs = startMs, ToUnixMs = startMs + 1, AcceptIncomplete = true },
            cancellation).ConfigureAwait(false);
        return reply.Segments.Any(segment => segment.StartUnixMs == startMs);
    }

    /// <summary>
    /// The segment file's body, streamed through a recordings ticket. The caller disposes the stream, which lets go of the media
    /// core's answer.
    /// </summary>
    /// <returns>Null when the media core answers 404: retention removed the file, or it never was there.</returns>
    /// <exception cref="MediaUnavailableException">The media core does not answer, or answers with something that is not a file.</exception>
    public async Task<Stream?> OpenAsync(string cameraId, string stream, long startMs, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        HttpResponseMessage response = await media.GetSegmentAsync(cameraId, stream, startMs, tickets.Issue(cameraId, stream, MediaTicket.UseRecordings), null, cancellation).ConfigureAwait(false);
        try
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized && tickets.ReloadAfterRefusal().Changed)
            {
                response.Dispose();
                response = await media.GetSegmentAsync(cameraId, stream, startMs, tickets.Issue(cameraId, stream, MediaTicket.UseRecordings), null, cancellation).ConfigureAwait(false);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                response.Dispose();
                return null;
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new MediaUnavailableException("The media core did not give the segment.");
            }

            Stream body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            return new Owning(body, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>How much less of a span a stream may cover and still count as covering it whole: the gaps between segments.</summary>
    public static readonly TimeSpan WholeSlack = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The stream a clip, a download or an archive takes of <paramref name="from"/> to <paramref name="to"/>, and its segments:
    /// <paramref name="asked"/> where it covers the span as well as the other stream does, else the other stream, which covers
    /// more of it (retention by space keeps main fewer days than sub). Neither kept anything: <paramref name="asked"/> with no segments.
    /// </summary>
    /// <exception cref="MediaUnavailableException">The media core does not answer, or its index is still being rebuilt.</exception>
    /// <exception cref="MediaRefusedException">The media core cannot use the request.</exception>
    public async Task<StreamChoice> ChooseAsync(string cameraId, string asked, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        IReadOnlyList<Wire.Segment> own = await ListAsync(cameraId, asked, from, to, cancellation).ConfigureAwait(false);
        long span = (to - from).Ticks / TimeSpan.TicksPerMillisecond;
        long slack = (long)WholeSlack.TotalMilliseconds;
        long ownCovered = Covered(own, from, to);
        if (ownCovered >= span - slack)
        {
            return new StreamChoice(asked, own, StreamFallback.None);
        }

        string other = OtherStream(asked);
        IReadOnlyList<Wire.Segment> theirs = await ListAsync(cameraId, other, from, to, cancellation).ConfigureAwait(false);
        long otherCovered = Covered(theirs, from, to);
        return otherCovered > ownCovered + slack || (ownCovered == 0 && otherCovered > 0)
            ? new StreamChoice(other, theirs, ownCovered == 0 ? StreamFallback.Missing : StreamFallback.Partial)
            : new StreamChoice(asked, own, StreamFallback.None);
    }

    /// <summary>The milliseconds of <paramref name="from"/> to <paramref name="to"/> that the segments hold.</summary>
    internal static long Covered(IReadOnlyList<Wire.Segment> segments, DateTimeOffset from, DateTimeOffset to)
    {
        long start = from.ToUnixTimeMilliseconds();
        long end = to.ToUnixTimeMilliseconds();
        long covered = 0;
        foreach (Wire.Segment segment in segments)
        {
            long first = Math.Max(start, segment.StartUnixMs);
            long last = Math.Min(end, segment.StartUnixMs + Math.Max(segment.DurationMs, 1));
            covered += Math.Max(0, last - first);
        }

        return covered;
    }

    /// <summary>
    /// The other stream of a camera: what a clip, a download or an archive takes where the one asked for kept nothing of the span
    /// (retention by space keeps main fewer days than sub).
    /// </summary>
    public static string OtherStream(string stream) => stream == "sub" ? "main" : "sub";

    private static Wire.StreamRole RoleOf(string stream) => stream == "sub" ? Wire.StreamRole.Sub : Wire.StreamRole.Main;

    /// <summary>A read-only stream that disposes the response its body belongs to.</summary>
    private sealed class Owning(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            response.Dispose();
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Why a stream other than the one asked for was taken: none, the one asked for kept nothing of the span, or only part of it.</summary>
public enum StreamFallback
{
    None,
    Missing,
    Partial,
}

/// <summary>The stream <see cref="SegmentReader.ChooseAsync"/> took, its segments of the span, and why.</summary>
public sealed record StreamChoice(string Stream, IReadOnlyList<Wire.Segment> Segments, StreamFallback Fallback);
