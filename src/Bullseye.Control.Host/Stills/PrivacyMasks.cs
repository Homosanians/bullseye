using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Stills;

/// <summary>
/// Each camera's privacy masks, as the box lays them over every picture it makes: stills, the zone editor's picture, best
/// frames, crops and exports. Read from <see cref="ZoneStore"/> once and kept until the camera's zones change. Nobody is shown what is
/// under a mask in this release, an admin neither: one who may edit the camera can remove the mask, which the audit log keeps.
/// <para>
/// Live video and recorded segments go to the browser as the camera sent them, and the browser lays the masks over them at display (the
/// spec masks "at display"; inside the recording later). A raw segment route therefore still carries what is under a mask.
/// </para>
/// May be used from several threads at once.
/// </summary>
public sealed class PrivacyMasks
{
    /// <summary>The size a still's mask picture is drawn at: ffmpeg scales it to the still, rounding every touched pixel to black.</summary>
    public const int StillWidth = 640;

    public const int StillHeight = 360;

    private readonly ZoneStore _zones;
    private readonly ConcurrentDictionary<string, Kept> _kept = new(StringComparer.Ordinal);

    public PrivacyMasks(ZoneStore zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        _zones = zones;
        _zones.Changed += Forget;
    }

    /// <summary>Raised with a camera's id once its privacy masks may have changed, after the save: what was made with the old ones goes.</summary>
    public event Action<string>? Changed;

    /// <summary>The camera's privacy masks, each a polygon of fractions of the whole picture; none for a camera without any.</summary>
    public IReadOnlyList<IReadOnlyList<ZonePoint>> Of(string cameraId) => Get(cameraId).Masks;

    /// <summary>A short name of the camera's masks as they are now: equal names, equal masks. Empty for none.</summary>
    public string Revision(string cameraId) => Get(cameraId).Revision;

    /// <summary>The masks' picture for a still or the zone editor's picture, as a <c>data:</c> address; null when the camera has none.</summary>
    public string? StillAddress(string cameraId) => Get(cameraId).StillAddress;

    /// <summary>The masks' picture for a whole frame kept on the box (a best frame) at any size, as a <c>data:</c> address; null when the camera has none.</summary>
    public string? FrameAddress(string cameraId) => Get(cameraId).FrameAddress;

    /// <summary>
    /// The masks' picture for a frame of <paramref name="width"/> by <paramref name="height"/> pixels that shows <paramref name="window"/>
    /// of the picture (the whole when null); null when no mask reaches it.
    /// </summary>
    public string? AddressFor(string cameraId, int width, int height, PictureWindow? window = null)
    {
        IReadOnlyList<IReadOnlyList<ZonePoint>> masks = Of(cameraId);
        if (masks.Count == 0)
        {
            return null;
        }

        (int w, int h) = PrivacyMaskPicture.SizeFor(width, height);
        PrivacyMaskPicture picture = PrivacyMaskPicture.Draw(masks, w, h, window);
        return picture.Any() ? picture.ToDataAddress() : null;
    }

    /// <summary>
    /// Whether a crop of an object (a plate, a face, and their context pictures) may show something under a mask: its place in the frame
    /// is not kept, so the whole reach of the object's box path is looked at, and an object whose path is missing counts as under one.
    /// A camera without masks hides nothing.
    /// </summary>
    public bool HidesObject(string cameraId, byte[]? boxPath)
    {
        Kept kept = Get(cameraId);
        if (kept.Masks.Count == 0)
        {
            return false;
        }

        return PrivacyMaskPicture.ObjectReach(boxPath) is not { } reach || kept.Grid!.Meets(reach);
    }

    private Kept Get(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        if (_kept.TryGetValue(cameraId, out Kept? kept))
        {
            return kept;
        }

        // A save while this reads makes what it read stale: it is answered, and not kept.
        long generation = Interlocked.Read(ref _generation);
        Kept read = Read(cameraId);
        if (Interlocked.Read(ref _generation) == generation)
        {
            _kept.TryAdd(cameraId, read);
        }

        return read;
    }

    private long _generation;

    private Kept Read(string cameraId)
    {
        IReadOnlyList<IReadOnlyList<ZonePoint>> masks = [.. _zones.List(cameraId).Where(zone => zone.Kind == ZoneKind.PrivacyMask).Select(zone => zone.Points)];
        if (masks.Count == 0)
        {
            return Kept.None;
        }

        var text = new StringBuilder();
        foreach (IReadOnlyList<ZonePoint> mask in masks)
        {
            foreach (ZonePoint point in mask)
            {
                text.Append(CultureInfo.InvariantCulture, $"{point.X:R},{point.Y:R};");
            }

            text.Append('|');
        }

        string revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
        PrivacyMaskPicture still = PrivacyMaskPicture.Draw(masks, StillWidth, StillHeight);
        PrivacyMaskPicture frame = PrivacyMaskPicture.Draw(masks, PrivacyMaskPicture.MaxWidth, PrivacyMaskPicture.MaxWidth * 9 / 16);
        return new Kept(
            masks,
            revision,
            still.Any() ? still.ToDataAddress() : null,
            frame.Any() ? frame.ToDataAddress() : null,
            PrivacyMaskPicture.Draw(masks, GridSide, GridSide));
    }

    /// <summary>The side of the grid an object's reach is looked at on: coarse, and drawn generously, so a mask is never missed.</summary>
    private const int GridSide = 128;

    private void Forget(string cameraId)
    {
        Interlocked.Increment(ref _generation);
        _kept.TryRemove(cameraId, out _);
        Changed?.Invoke(cameraId);
    }

    private sealed record Kept(IReadOnlyList<IReadOnlyList<ZonePoint>> Masks, string Revision, string? StillAddress, string? FrameAddress, PrivacyMaskPicture? Grid)
    {
        public static Kept None { get; } = new([], string.Empty, null, null, null);
    }
}
