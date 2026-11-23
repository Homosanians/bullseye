using Bullseye.Control.Host.Stills;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// A copied clip on its way to being masked: a file of the box's own under <c>&lt;data&gt;/exports/</c>, and the box's one encoder slot,
/// held from before the copy until the encode is done. Disposing it deletes the file and gives the slot back, on every path. The writer
/// writes the regular MP4 into <see cref="Stream"/>; once it is done, <see cref="EncodeIntoAsync"/> sends it on, masked.
/// </summary>
public sealed class MaskedClip : IAsyncDisposable
{
    private readonly string _folder;
    private readonly IDisposable _slot;
    private FileStream _file;
    private int _disposed;

    private MaskedClip(string folder, string maskAddress, IDisposable slot)
    {
        _folder = folder;
        MaskAddress = maskAddress;
        _slot = slot;
        (Path, _file) = Open(folder);
    }

    public string Path { get; private set; }

    public string MaskAddress { get; }

    /// <summary>Where the copied clip is written.</summary>
    public Stream Stream => _file;

    internal static MaskedClip Create(string folder, string maskAddress, IDisposable slot)
    {
        try
        {
            return new MaskedClip(folder, maskAddress, slot);
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    /// <summary>Throws the copy so far away and starts a new one, keeping the slot: a copy from another stream never follows part of one.</summary>
    public async Task RenewAsync()
    {
        await _file.DisposeAsync().ConfigureAwait(false);
        Delete(Path);
        (Path, _file) = Open(_folder);
    }

    /// <summary>Closes the copy and sends it, masked, to <paramref name="output"/>.</summary>
    public async Task EncodeIntoAsync(IClipMasker masker, Stream output, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(masker);
        // Closed first: the encoder opens it as a file of its own.
        await _file.DisposeAsync().ConfigureAwait(false);
        await masker.EncodeAsync(Path, MaskAddress, output, cancellation).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _file.DisposeAsync().ConfigureAwait(false);
            Delete(Path);
        }
        finally
        {
            _slot.Dispose();
        }
    }

    private static (string Path, FileStream File) Open(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N") + ".mp4");
        return (path, new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 64 * 1024, FileOptions.Asynchronous));
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Why a clip of a camera with privacy masks cannot be exported now: the encoder is in use, or the box lacks room for the copy.</summary>
public sealed class ClipMaskUnavailableException(string message, bool busy) : Exception(message)
{
    /// <summary>The encoder is in use by another export: ask again later (429). Otherwise there is no room (503).</summary>
    public bool Busy { get; } = busy;
}

/// <summary>
/// What an export needs to burn the masks in: the masks, the encoder, the box's data folder for the copies, and its one encoder slot
///. The slot is taken before the copy is made, so two exports never fill the disk with copies that wait; a copy is made only
/// with at least <see cref="MinFreeBytes"/> free on the data folder's volume.
/// </summary>
public sealed class ClipMasking(PrivacyMasks masks, IClipMasker masker, string dataDirectory, Func<string, long>? freeBytes = null) : IDisposable
{
    /// <summary>The room a copy needs: a half-hour main stream clip is about 1 GB, and the volume also holds the recordings.</summary>
    public const long MinFreeBytes = 2L * 1024 * 1024 * 1024;

    private readonly SemaphoreSlim _slot = new(1, 1);
    private readonly Func<string, long> _freeBytes = freeBytes ?? FreeBytesOf;

    public IClipMasker Masker => masker;

    /// <summary>The camera's privacy masks as they are now, by name (<see cref="PrivacyMasks.Revision"/>): an export checks it stays the same.</summary>
    public string Revision(string cameraId) => masks.Revision(cameraId);

    public void Dispose() => _slot.Dispose();

    private string Folder => Path.Combine(dataDirectory, "exports");

    /// <summary>
    /// A place for one clip of the camera when it has privacy masks, holding the encoder slot; null when it has none, and the clip is
    /// copied as before. <paramref name="wait"/>: wait for the slot (a case archive, which has begun) rather than be refused at once.
    /// </summary>
    /// <exception cref="ClipMaskUnavailableException">The slot is taken and not waited for, or there is not room for the copy.</exception>
    public async Task<MaskedClip?> ForAsync(string cameraId, bool wait, CancellationToken cancellation)
    {
        if (masks.FrameAddress(cameraId) is not { } address)
        {
            return null;
        }

        if (wait)
        {
            await _slot.WaitAsync(cancellation).ConfigureAwait(false);
        }
        else if (!_slot.Wait(0, CancellationToken.None))
        {
            throw new ClipMaskUnavailableException("Another download with a privacy mask is being prepared. Try again when it is done.", busy: true);
        }

        var slot = new Slot(_slot);
        if (_freeBytes(dataDirectory) < MinFreeBytes)
        {
            slot.Dispose();
            throw new ClipMaskUnavailableException("The server has too little free space to prepare a download with a privacy mask.", busy: false);
        }

        return MaskedClip.Create(Folder, address, slot);
    }

    /// <summary>Deletes copies a stopped box left behind; at start.</summary>
    public void Sweep()
    {
        if (!Directory.Exists(Folder))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(Folder, "*.mp4"))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    private static long FreeBytesOf(string directory)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(directory)).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private sealed class Slot(SemaphoreSlim slot) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slot.Release();
            }
        }
    }
}
