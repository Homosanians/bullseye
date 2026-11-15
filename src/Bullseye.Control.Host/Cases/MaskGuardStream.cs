namespace Bullseye.Control.Host.Cases;

/// <summary>A camera's privacy masks changed while an export of it was being written: the export stops, as its picture may now be wrong.</summary>
public sealed class PrivacyMasksChangedException() : IOException("The camera's privacy masks changed while the download was made.");

/// <summary>
/// The stream an export of a camera writes to, checked before every write (each fragment of a copied clip, then its moov): once the camera's
/// privacy masks are no longer those the export began with (a mask drawn, moved or removed meanwhile), the next write throws
/// <see cref="PrivacyMasksChangedException"/> and the download is cut there. The stream itself is the caller's to close.
/// </summary>
public sealed class MaskGuardStream(Stream inner, Func<bool> stillTheSame) : Stream
{
    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        Check();
        inner.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Check();
        inner.Write(buffer);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Check();
        await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void Check()
    {
        if (!stillTheSame())
        {
            throw new PrivacyMasksChangedException();
        }
    }
}
