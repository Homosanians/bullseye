using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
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
/// At most <see cref="ProgramLimits.ImagesAtOnce"/> are answered at once, for all programs together. Of those that are not ready yet,
/// <see cref="PlacesToMake"/> are read from the recorder and encoded at once, so one place of the encoder is always left for people. A
/// picture counts until it is done, whether the program still waits for it or not: one that asks and hangs up would otherwise have as many
/// made as it likes. Every step has a time limit of its own. Threads: any.
/// </para>
/// </summary>
public sealed class ProgramPictures(
    Func<ProgramLimits> limits, StillService stills, MaskedPictures masked, BestFrameStore frames, ObjectStore objects,
    SettingsStore settings, IMediaCore media, TimeProvider time) : IDisposable
{
    /// <summary>The most pictures that are made for programs at once: all but one of the encoder's places.</summary>
    public static readonly int PlacesToMake = Math.Max(1, FfmpegStillEncoder.MaxRuns - 1);

    /// <summary>
    /// A place is held from before the slice is read from the recorder until the picture is encoded, so a caller without one reads no slice and
    /// takes nothing from the encoder. Where the keyframe is, is looked up before, and that may still take a read of the recorder. A caller
    /// waits for a place as long as a picture waits for the encoder. With a place it then stands in the encoder's own line like everybody, and
    /// may wait there as long again when other callers have the encoder.
    /// </summary>
    private readonly Places _places = new(PlacesToMake, FfmpegStillEncoder.WaitForPlace, time);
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

    /// <summary>How many of them wait for a place to be made in.</summary>
    public int Waiting => _places.Waiting;

    public void Dispose() => _places.Dispose();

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
            || objects.Find(id) is not { BestFrameAt: { } at } row
            || !string.Equals(row.CameraId, camera, StringComparison.Ordinal))
        {
            return null;
        }

        switch (await ObjectsApi.BestFrameOfAsync(row, frames, masked, _places, CancellationToken.None).ConfigureAwait(false))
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
        // The small stream first: it is the cheaper one to make a picture of.
        StillResult found = await StillAsync(viewer, camera, Wire.StreamRole.Sub, at.ToUnixTimeMilliseconds()).ConfigureAwait(false);
        return found is StillResult.NotFound ? await StillAsync(viewer, camera, Wire.StreamRole.Main, at.ToUnixTimeMilliseconds()).ConfigureAwait(false) : found;
    }

    private async Task<StillResult> NewestAsync(string viewer, string camera)
    {
        EffectiveSettings set = settings.Resolve(camera).Settings;
        if (set.Mode == RecordingMode.Never)
        {
            // What is left is from before it was switched off, and would pass for a picture of now.
            return new StillResult.NotFound();
        }

        NewestKeyframe sub = await NewestOfAsync(camera, Wire.StreamRole.Sub).ConfigureAwait(false);
        NewestKeyframe main = await NewestOfAsync(camera, Wire.StreamRole.Main).ConfigureAwait(false);

        // The files of the two streams end at different moments, up to a file apart. Small footage older than that is from before something
        // changed: a camera that records its main stream alone now, or whose small stream has failed.
        bool mainFirst = main.AtMs - sub.AtMs > set.SegmentLength.TotalMilliseconds;
        (Wire.StreamRole, long?)[] order = mainFirst
            ? [(Wire.StreamRole.Main, main.AtMs), (Wire.StreamRole.Sub, sub.AtMs)]
            : [(Wire.StreamRole.Sub, sub.AtMs), (Wire.StreamRole.Main, main.AtMs)];
        foreach ((Wire.StreamRole role, long? newest) in order)
        {
            if (newest is { } at && await StillAsync(viewer, camera, role, at).ConfigureAwait(false) is var found and not StillResult.NotFound)
            {
                return found;
            }
        }

        return sub.Writing || main.Writing ? new StillResult.NotYet() : new StillResult.NotFound();
    }

    private async Task<NewestKeyframe> NewestOfAsync(string camera, Wire.StreamRole role)
    {
        try
        {
            return await ZonesApi.NewestClosedKeyframeAsync(media, camera, role, time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (MediaRefusedException)
        {
            return default;
        }
    }

    private Task<StillResult> StillAsync(string viewer, string camera, Wire.StreamRole role, long atMs) =>
        stills.GetAsync(viewer, camera, role == Wire.StreamRole.Main ? "main" : "sub", atMs, StillWidths.Large, _places, CancellationToken.None);
}
