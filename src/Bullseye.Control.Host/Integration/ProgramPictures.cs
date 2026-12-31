using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The pictures programs are given: the best frame of an event's object, or a keyframe of the recording. Both are all of what the camera
/// saw with its privacy masks laid over it, never a crop: a crop of a face or of a plate is almost the name itself, which a token may
/// lack the right to.
/// <para>
/// At most <see cref="ProgramLimits.ImagesAtOnce"/> are answered at once, for all programs together, and they are made with
/// <see cref="ProgramStillEncoder"/>, so people are never kept waiting by them. A picture keeps its place until it is done, whether the
/// program still waits for it or not: one that asks and hangs up would otherwise have as many made as it likes. Every step has a time limit
/// of its own. Threads: any.
/// </para>
/// </summary>
public sealed class ProgramPictures(
    Func<ProgramLimits> limits, ProgramStillEncoder encoder, StillService stills, MaskedPictures masked, BestFrameStore frames, ObjectStore objects,
    SettingsStore settings, IMediaCore media, TimeProvider time)
{
    private readonly Lock _gate = new();
    private int _asked;

    /// <summary>How many are being answered now, for all programs together.</summary>
    public int Asked
    {
        get
        {
            lock (_gate)
            {
                return _asked;
            }
        }
    }

    /// <summary>
    /// The picture of an event of <paramref name="camera"/>: its object's best frame, or the recording at its start when none is kept.
    /// Null when programs have as many pictures as they may.
    /// </summary>
    /// <param name="viewer">The token's id, for the log.</param>
    public Task<StillResult?> OfEventAsync(string viewer, BoxEvent e, string camera) => InPlaceAsync(async () =>
        await BestFrameAsync(e, camera).ConfigureAwait(false)
        ?? await RecordedAsync(viewer, camera, e.StartUtc).ConfigureAwait(false));

    /// <summary>
    /// The recording of <paramref name="camera"/> at a moment, or, without one, its last keyframe that is fully written. Null when programs
    /// have as many pictures as they may.
    /// </summary>
    /// <param name="viewer">The token's id, for the log.</param>
    /// <exception cref="MediaUnavailableException">The recorder does not answer.</exception>
    public Task<StillResult?> OfCameraAsync(string viewer, string camera, DateTimeOffset? at) => InPlaceAsync(() =>
        at is { } moment ? RecordedAsync(viewer, camera, moment) : NewestAsync(viewer, camera));

    private async Task<StillResult?> InPlaceAsync(Func<Task<StillResult>> picture)
    {
        lock (_gate)
        {
            if (_asked >= limits().ImagesAtOnce)
            {
                return null;
            }

            _asked++;
        }

        try
        {
            return await picture().ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _asked--;
            }
        }
    }

    /// <summary>The kept best frame of the event's object, a whole frame; null when there is none to show.</summary>
    private async Task<StillResult?> BestFrameAsync(BoxEvent e, string camera)
    {
        // The object an event names is another program's word: a frame of another camera is not this event's picture.
        if (!objects.WithBestFrame([(e.Id, e.Data.GetValueOrDefault(EnrichmentIngest.ObjectData))]).TryGetValue(e.Id, out string? id)
            || objects.Find(id) is not { BestFrameRef: { } reference, BestFrameAt: { } at } row
            || !string.Equals(row.CameraId, camera, StringComparison.Ordinal)
            || frames.PathOf(reference) is not { } path)
        {
            return null;
        }

        switch (await masked.GetAsync(camera, path, null, encoder, CancellationToken.None).ConfigureAwait(false))
        {
            case MaskedPicture.AsKept kept:
                try
                {
                    return new StillResult.Picture(await File.ReadAllBytesAsync(kept.Path).ConfigureAwait(false), at.ToUnixTimeMilliseconds());
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    return null;
                }

            case MaskedPicture.Masked made:
                return new StillResult.Picture(made.Jpeg, at.ToUnixTimeMilliseconds());
            case MaskedPicture.Busy:
                return new StillResult.Busy();
            default:
                return null;
        }
    }

    private async Task<StillResult> RecordedAsync(string viewer, string camera, DateTimeOffset at)
    {
        foreach (Wire.StreamRole role in Roles(camera))
        {
            if (await StillAsync(viewer, camera, role, at.ToUnixTimeMilliseconds()).ConfigureAwait(false) is var found and not StillResult.NotFound)
            {
                return found;
            }
        }

        return new StillResult.NotFound();
    }

    private async Task<StillResult> NewestAsync(string viewer, string camera)
    {
        if (settings.Resolve(camera).Settings.Mode == RecordingMode.Never)
        {
            // What is left is from before it was switched off, and would pass for a picture of now.
            return new StillResult.NotFound();
        }

        bool writing = false;
        foreach (Wire.StreamRole role in Roles(camera))
        {
            NewestKeyframe newest;
            try
            {
                newest = await ZonesApi.NewestClosedKeyframeAsync(media, camera, role, time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (MediaRefusedException)
            {
                continue;
            }

            writing |= newest.Writing;
            if (newest.AtMs is { } at && await StillAsync(viewer, camera, role, at).ConfigureAwait(false) is var found and not StillResult.NotFound)
            {
                return found;
            }
        }

        return writing ? new StillResult.NotYet() : new StillResult.NotFound();
    }

    private Task<StillResult> StillAsync(string viewer, string camera, Wire.StreamRole role, long atMs) =>
        stills.GetAsync(viewer, camera, role == Wire.StreamRole.Main ? "main" : "sub", atMs, StillWidths.Large, encoder, CancellationToken.None);

    /// <summary>
    /// The small stream first, which is the cheaper one to make a picture of, and the main one where it has nothing. A camera set to record
    /// its main stream alone may have small footage of long ago, so there it is the other way round.
    /// </summary>
    private Wire.StreamRole[] Roles(string camera) => settings.Resolve(camera).Settings.Streams == RecordedStreams.Main
        ? [Wire.StreamRole.Main, Wire.StreamRole.Sub]
        : [Wire.StreamRole.Sub, Wire.StreamRole.Main];
}
