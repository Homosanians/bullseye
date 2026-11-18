using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Media.Mp4;
using Grpc.Core;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>A camera's recorded stream: the main stream for every module's job, the sub stream also for the offset (1f Task 8).</summary>
public enum RecordedRole
{
    Main,
    Sub,
}

/// <summary>A window of one camera's recorded stream to read (1f D4).</summary>
/// <param name="Wait">How long the media core may wait for fragments still being written (it bounds this at 10 s).</param>
/// <param name="Grant">
/// The control host's grant for the read (spec "Recorded reads by the AI host"), passed through untouched; null until grants land
/// (Task 9). The AI host never makes or widens one.
/// </param>
/// <param name="Role">Which of the camera's streams: main unless said.</param>
/// <param name="Background">Read in the media core's background lane: it takes no place from any other read.</param>
public sealed record RecordedWindow(string CameraId, DateTimeOffset From, DateTimeOffset To, TimeSpan Wait, string? Grant, RecordedRole Role = RecordedRole.Main, bool Background = false);

/// <summary>Part of a recorded read, in order.</summary>
/// <param name="Format">What the units after it decode with; on the first part with units and on every change, null otherwise.</param>
/// <param name="Units">Access units in decode order.</param>
/// <param name="End">The last part.</param>
/// <param name="Reason">On the last part, the media core's reason (gone, start_gone, not_written, busy, not_allowed), empty when whole.</param>
/// <param name="FragmentsSkipped">On the last part, the fragments the media core could not read.</param>
public sealed record RecordedPart(StreamFormat? Format, IReadOnlyList<EncodedUnit> Units, bool End, string Reason, int FragmentsSkipped);

/// <summary>Reads recorded footage: the media core's <c>ReadRecorded</c>, or a fake in tests.</summary>
public interface IRecordedReader
{
    IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, CancellationToken cancellation);
}

/// <summary>
/// <c>ReadRecorded</c> on the analysis feed's socket, as the AI host's identity (D21). The parameter sets are split into NAL units and
/// the picture's size read from the SPS, since the decoder opens at the stream's own size.
/// </summary>
public sealed class RecordedReader(Wire.MediaCoreControl.MediaCoreControlClient client, string token) : IRecordedReader
{
    /// <summary>
    /// The metadata a grant travels in until Task 9 fixes its wire form; sent only with a grant, and a media core before grants
    /// ignores it.
    /// </summary>
    public const string GrantHeader = Bullseye.Security.ReadGrant.Header;

    public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(window);
        var request = new Wire.RecordedRead
        {
            CameraId = window.CameraId,
            Role = window.Role == RecordedRole.Sub ? Wire.StreamRole.Sub : Wire.StreamRole.Main,
            FromUnixMs = window.From.ToUnixTimeMilliseconds(),
            ToUnixMs = window.To.ToUnixTimeMilliseconds(),
            WaitMs = (int)Math.Clamp(window.Wait.TotalMilliseconds, 0, 10_000),
            Background = window.Background,
        };
        var headers = new Metadata { { "authorization", "Bearer " + token } };
        if (window.Grant is { Length: > 0 } grant)
        {
            headers.Add(GrantHeader, grant);
        }

        using AsyncServerStreamingCall<Wire.RecordedBatch> call = client.ReadRecorded(request, headers, cancellationToken: cancellation);
        ulong sequence = 0;
        string codec = string.Empty;
        while (await call.ResponseStream.MoveNext(cancellation).ConfigureAwait(false))
        {
            Wire.RecordedBatch batch = call.ResponseStream.Current;
            StreamFormat? format = null;
            if (batch.Codec.Length > 0)
            {
                codec = batch.Codec;
            }

            if (!batch.ParameterSets.IsEmpty)
            {
                format = ParameterSets.Format(codec, batch.ParameterSets.Memory);
            }

            var units = new List<EncodedUnit>(batch.Units.Count);
            foreach (Wire.RecordedUnit unit in batch.Units)
            {
                units.Add(new EncodedUnit(sequence++, DateTimeOffset.FromUnixTimeMilliseconds(unit.PtsUnixMs), unit.Keyframe, false, unit.AnnexB.Memory));
            }

            yield return new RecordedPart(format, units, batch.End, batch.Reason, batch.FragmentsSkipped);
            if (batch.End)
            {
                yield break;
            }
        }
    }
}

/// <summary>Annex-B parameter sets: split into NAL units, and the picture's size from the SPS.</summary>
public static class ParameterSets
{
    /// <exception cref="InvalidDataException">No SPS, or one that does not parse, or a codec the decoder does not know.</exception>
    public static StreamFormat Format(string codec, ReadOnlyMemory<byte> annexB)
    {
        IReadOnlyList<ReadOnlyMemory<byte>> units = Split(annexB);
        foreach (ReadOnlyMemory<byte> unit in units)
        {
            ReadOnlySpan<byte> nal = StripStartCode(unit.Span);
            if (nal.IsEmpty)
            {
                continue;
            }

            if (codec == StreamFormat.H264 && (nal[0] & 0x1F) == 7)
            {
                H264Sps sps = H264Sps.Parse(nal);
                return new StreamFormat(codec, sps.Width, sps.Height, ReadOnlyMemory<byte>.Empty, units);
            }

            if (codec == StreamFormat.H265 && ((nal[0] >> 1) & 0x3F) == 33)
            {
                H265Sps sps = H265Sps.Parse(nal);
                return new StreamFormat(codec, sps.Width, sps.Height, ReadOnlyMemory<byte>.Empty, units);
            }
        }

        throw new InvalidDataException($"The {codec} parameter sets hold no SPS this reader knows.");
    }

    /// <summary>Each NAL unit with its start code, in order.</summary>
    public static IReadOnlyList<ReadOnlyMemory<byte>> Split(ReadOnlyMemory<byte> annexB)
    {
        ReadOnlySpan<byte> span = annexB.Span;
        var starts = new List<int>();
        for (int i = 0; i + 2 < span.Length; i++)
        {
            if (span[i] == 0 && span[i + 1] == 0 && span[i + 2] == 1)
            {
                starts.Add(i > 0 && span[i - 1] == 0 ? i - 1 : i);
                i += 2;
            }
        }

        var units = new List<ReadOnlyMemory<byte>>(starts.Count);
        for (int k = 0; k < starts.Count; k++)
        {
            int end = k + 1 < starts.Count ? starts[k + 1] : span.Length;
            units.Add(annexB[starts[k]..end]);
        }

        return units;
    }

    private static ReadOnlySpan<byte> StripStartCode(ReadOnlySpan<byte> unit)
    {
        int i = 0;
        while (i < unit.Length && unit[i] == 0)
        {
            i++;
        }

        return i < unit.Length && unit[i] == 1 ? unit[(i + 1)..] : unit;
    }
}
