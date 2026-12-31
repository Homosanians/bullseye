using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Stills;

/// <summary>What a picture kept on the box comes to for a viewer.</summary>
public abstract record MaskedPicture
{
    /// <summary>The camera has no privacy mask: the file is served as it is.</summary>
    public sealed record AsKept(string Path) : MaskedPicture;

    /// <summary>The file with the camera's privacy masks laid over it.</summary>
    public sealed record Masked(byte[] Jpeg) : MaskedPicture;

    /// <summary>The encoder is full: the page asks again.</summary>
    public sealed record Busy : MaskedPicture;

    /// <summary>The picture could not be masked, so it is not served.</summary>
    public sealed record Unavailable : MaskedPicture;
}

/// <summary>
/// The whole-frame pictures the box keeps (best frames) as a viewer is given them: with the camera's privacy masks laid over by ffmpeg
/// when it has any. A masked picture is kept in memory, up to <see cref="MaxBytes"/>, under its file's place, size and time and the
/// masks' revision, so a page of best frames costs one run each only once. May be used from several threads at once.
/// </summary>
public sealed class MaskedPictures(PrivacyMasks masks, IStillEncoder encoder)
{
    /// <summary>The most the kept masked pictures take.</summary>
    public const long MaxBytes = 32L * 1024 * 1024;

    private readonly Lock _gate = new();
    private readonly Dictionary<Key, LinkedListNode<(Key Key, byte[] Jpeg)>> _kept = [];
    private readonly LinkedList<(Key Key, byte[] Jpeg)> _byUse = new();
    private long _bytes;

    private readonly record struct Key(string Path, long Length, DateTime Written, string Revision, PictureWindow? Window);

    /// <summary>The size a cut-out's mask picture is drawn at; ffmpeg scales it to the picture, every touched pixel black.</summary>
    private const int WindowSide = 512;

    /// <summary>The picture at <paramref name="path"/>, a whole frame of <paramref name="cameraId"/>, as a viewer is given it.</summary>
    public Task<MaskedPicture> GetAsync(string cameraId, string path, CancellationToken cancellation) => GetAsync(cameraId, path, null, cancellation);

    /// <summary>
    /// The picture at <paramref name="path"/>, cut from <paramref name="window"/> of a frame of <paramref name="cameraId"/> (the whole
    /// frame when null), as a viewer is given it: the masks laid over the part of it they reach, the file as it is when none does.
    /// </summary>
    public Task<MaskedPicture> GetAsync(string cameraId, string path, PictureWindow? window, CancellationToken cancellation) =>
        GetAsync(cameraId, path, window, null, cancellation);

    /// <summary>
    /// The picture for a caller that has only <paramref name="places"/> to make pictures in: one whose masked copy is not kept yet is made once it
    /// has a place, and is <see cref="MaskedPicture.Busy"/> when none comes free.
    /// </summary>
    internal async Task<MaskedPicture> GetAsync(string cameraId, string path, PictureWindow? window, Places? places, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(path);
        string revision = masks.Revision(cameraId);
        string? address = revision.Length == 0 ? null
            : window is { } part ? masks.AddressFor(cameraId, WindowSide, WindowSide, part)
            : masks.FrameAddress(cameraId);
        if (address is null)
        {
            return new MaskedPicture.AsKept(path);
        }

        byte[] jpeg;
        Key key;
        try
        {
            var info = new FileInfo(path);
            key = new Key(path, info.Length, info.LastWriteTimeUtc, revision, window);
            lock (_gate)
            {
                if (_kept.TryGetValue(key, out LinkedListNode<(Key Key, byte[] Jpeg)>? node))
                {
                    _byUse.Remove(node);
                    _byUse.AddFirst(node);
                    return new MaskedPicture.Masked(node.Value.Jpeg);
                }
            }

            jpeg = await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new MaskedPicture.Unavailable();
        }

        using IDisposable? held = places is null ? null : await places.EnterAsync(cancellation).ConfigureAwait(false);
        if (places is not null && held is null)
        {
            return new MaskedPicture.Busy();
        }

        switch (await encoder.MaskAsync(jpeg, address, cancellation).ConfigureAwait(false))
        {
            case StillEncoding.Jpeg made when masks.Revision(cameraId) == revision:
                Keep(key, made.Bytes);
                return new MaskedPicture.Masked(made.Bytes);
            case StillEncoding.Jpeg:
            case StillEncoding.Busy:
                // The masks changed while it was made, or the encoder is full: asked again.
                return new MaskedPicture.Busy();
            default:
                return new MaskedPicture.Unavailable();
        }
    }

    private void Keep(Key key, byte[] jpeg)
    {
        lock (_gate)
        {
            if (_kept.ContainsKey(key) || jpeg.Length > MaxBytes)
            {
                return;
            }

            _kept[key] = _byUse.AddFirst((key, jpeg));
            _bytes += jpeg.Length;
            while (_bytes > MaxBytes && _byUse.Last is { } oldest)
            {
                _byUse.RemoveLast();
                _kept.Remove(oldest.Value.Key);
                _bytes -= oldest.Value.Jpeg.Length;
            }
        }
    }
}
