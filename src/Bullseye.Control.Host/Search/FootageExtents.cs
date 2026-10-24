using System.Collections.Concurrent;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Search;

/// <summary>What the media core said of a camera's footage.</summary>
/// <param name="Known">False when the media core did not answer.</param>
/// <param name="Oldest">The oldest start of either stream's footage; null when the camera has none.</param>
public sealed record ExtentLookup(bool Known, DateTimeOffset? Oldest)
{
    public static ExtentLookup Unknown { get; } = new(false, null);

    public static ExtentLookup NoFootage { get; } = new(true, null);
}

/// <summary>
/// How far back a camera's footage reaches, asked of the media core once per camera in 30 s (D7). The cache holds at most
/// one entry per camera, and "the core did not answer" is kept for 5 s only.
/// </summary>
public sealed class FootageExtents(IMediaCore media, TimeProvider time)
{
    /// <summary>How long an answer is kept.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(30);

    /// <summary>How long "the media core did not answer" is kept.</summary>
    public static readonly TimeSpan KeepUnknownFor = TimeSpan.FromSeconds(5);

    /// <summary>The most cameras kept; past it the stale entries go first, then the cache starts over.</summary>
    private const int MaxEntries = 512;

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, ExtentLookup Lookup)> _kept = new(StringComparer.Ordinal);

    /// <returns>The oldest footage start of either stream, null for none; throws nothing: an unreachable core gives Unknown.</returns>
    public async Task<ExtentLookup> OldestAsync(string cameraId, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        DateTimeOffset now = time.GetUtcNow();
        if (_kept.TryGetValue(cameraId, out (DateTimeOffset At, ExtentLookup Lookup) hit) && now - hit.At < (hit.Lookup.Known ? KeepFor : KeepUnknownFor))
        {
            return hit.Lookup;
        }

        ExtentLookup lookup;
        try
        {
            Wire.ExtentReply reply = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = cameraId }, cancellation).ConfigureAwait(false);
            long? oldest = null;
            foreach (Wire.StreamExtent stream in reply.Streams)
            {
                // A stream of no role, or without a range, has no footage to speak of.
                if (stream.Role != Wire.StreamRole.Unspecified && stream.Range is { } range)
                {
                    oldest = oldest is { } soFar ? Math.Min(soFar, range.StartUnixMs) : range.StartUnixMs;
                }
            }

            lookup = oldest is { } start ? new ExtentLookup(true, DateTimeOffset.FromUnixTimeMilliseconds(start)) : ExtentLookup.NoFootage;
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            // Kept briefly: a recorder that is away is not asked again by every search of the next few seconds.
            Keep(cameraId, now, ExtentLookup.Unknown);
            return ExtentLookup.Unknown;
        }

        Keep(cameraId, now, lookup);
        return lookup;
    }

    private void Keep(string cameraId, DateTimeOffset now, ExtentLookup lookup)
    {
        if (_kept.Count >= MaxEntries && !_kept.ContainsKey(cameraId))
        {
            foreach (KeyValuePair<string, (DateTimeOffset At, ExtentLookup Lookup)> entry in _kept)
            {
                if (now - entry.Value.At >= KeepFor)
                {
                    _kept.TryRemove(entry.Key, out _);
                }
            }

            if (_kept.Count >= MaxEntries)
            {
                _kept.Clear();
            }
        }

        _kept[cameraId] = (now, lookup);
    }
}
