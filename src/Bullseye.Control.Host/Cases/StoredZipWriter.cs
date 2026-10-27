using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// Writes a ZIP archive of stored (not compressed) entries to a stream that cannot seek and is never read: a response body.
/// <list type="bullet">
/// <item>Every entry is a local header with method 0 and general-purpose bit 3, so the sizes and the CRC-32 follow the body in a
/// data descriptor and nothing needs to be known before the body is written. Bit 11 says the name is UTF-8.</item>
/// <item>At the end come the central directory and the end-of-central-directory record, each with its ZIP64 form when a size, an
/// offset or the count reaches the 32-bit (or 16-bit) maximum.</item>
/// <item>Only asynchronous writes are made; nothing is read, nothing is seeked, and the offsets are counted here.</item>
/// </list>
/// An entry larger than 4 GiB is described fully by the central directory (ZIP64 fields, 8-byte sizes in its descriptor, version 45).
/// Its local header cannot say so beforehand, as the size is not known then, so such an entry is read from the central directory,
/// as every ordinary extractor does, and not by a reader that goes through the file from its start.
/// <para>
/// An archive that was abandoned (<see cref="Abandon"/>) or whose entry failed is not finished: it has no central directory, so no
/// reader takes it for a whole archive.
/// </para>
/// </summary>
public sealed class StoredZipWriter : IAsyncDisposable
{
    private const uint LocalHeader = 0x04034b50;
    private const uint DataDescriptor = 0x08074b50;
    private const uint CentralHeader = 0x02014b50;
    private const uint EndRecord = 0x06054b50;
    private const uint Zip64EndRecord = 0x06064b50;
    private const uint Zip64Locator = 0x07064b50;
    private const ushort Utf8AndDescriptor = 0x0808;
    private const ushort Version20 = 20;
    private const ushort Version45 = 45;
    private const ulong Max32 = 0xFFFFFFFF;
    private const int Max16 = 0xFFFF;

    private readonly Stream _output;
    private readonly List<Entry> _entries = [];
    private ulong _offset;
    private bool _broken;
    private bool _finished;
    private bool _writingEntry;
    private (EntryStream Body, byte[] Name, ulong Start, ushort DosTime, ushort DosDate)? _current;

    /// <param name="output">Where the archive goes. It is only written to, and only with asynchronous writes.</param>
    public StoredZipWriter(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
    }

    /// <summary>How many bytes have been written.</summary>
    public long Written => checked((long)_offset);

    /// <summary>
    /// Adds one entry: <paramref name="writeBody"/> writes its bytes to the stream it is given, which counts them and runs their CRC.
    /// Entries are written one at a time.
    /// </summary>
    /// <param name="name">The entry's path, with <c>/</c> as the separator. At most 65,535 bytes of UTF-8.</param>
    /// <param name="modified">Stored as a DOS date and time in UTC, from 1980 to 2107.</param>
    public async Task AddAsync(string name, DateTimeOffset modified, Func<Stream, CancellationToken, Task> writeBody, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(writeBody);
        Stream body = await BeginEntryAsync(name, modified, cancellation).ConfigureAwait(false);
        try
        {
            await writeBody(body, cancellation).ConfigureAwait(false);
        }
        catch
        {
            _broken = true;
            _writingEntry = false;
            throw;
        }

        await EndEntryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts one entry and gives the stream its body is written to, for a body that is not written by one callback: the entry
    /// ends with <see cref="EndEntryAsync"/>. A body that fails half way leaves the archive to be abandoned (<see cref="Abandon"/>).
    /// </summary>
    /// <param name="name">The entry's path, with <c>/</c> as the separator. At most 65,535 bytes of UTF-8.</param>
    /// <param name="modified">Stored as a DOS date and time in UTC, from 1980 to 2107.</param>
    public async Task<Stream> BeginEntryAsync(string name, DateTimeOffset modified, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_finished || _broken)
        {
            throw new InvalidOperationException("The archive is finished or has failed.");
        }

        if (_writingEntry)
        {
            throw new InvalidOperationException("An entry is being written; entries are written one at a time.");
        }

        byte[] encoded = Encoding.UTF8.GetBytes(name);
        if (encoded.Length is 0 or > Max16)
        {
            throw new ArgumentException("The name of an entry has 1 to 65,535 bytes.", nameof(name));
        }

        _writingEntry = true;
        try
        {
            (ushort dosTime, ushort dosDate) = DosTime(modified);
            ulong start = _offset;
            byte[] header = new byte[30 + encoded.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), LocalHeader);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), Version20);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), Utf8AndDescriptor);

            // Method 0 (stored) at 8; the CRC and both sizes are zero here, as bit 3 says.
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), dosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), dosDate);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), (ushort)encoded.Length);
            encoded.CopyTo(header.AsSpan(30));
            await WriteAsync(header, cancellation).ConfigureAwait(false);
            _current = (new EntryStream(this), encoded, start, dosTime, dosDate);
            return _current.Value.Body;
        }
        catch
        {
            _broken = true;
            _writingEntry = false;
            throw;
        }
    }

    /// <summary>Ends the entry <see cref="BeginEntryAsync"/> started: its data descriptor, with the size and the CRC of its body.</summary>
    public async Task EndEntryAsync(CancellationToken cancellation)
    {
        if (_current is not { } current)
        {
            throw new InvalidOperationException("No entry is being written.");
        }

        (EntryStream body, byte[] encoded, ulong start, ushort dosTime, ushort dosDate) = current;
        _current = null;
        try
        {
            uint crc = body.Crc;
            ulong size = body.Count;
            bool big = size >= Max32;
            byte[] descriptor = new byte[big ? 24 : 16];
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(0), DataDescriptor);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(4), crc);
            if (big)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(descriptor.AsSpan(8), size);
                BinaryPrimitives.WriteUInt64LittleEndian(descriptor.AsSpan(16), size);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(8), (uint)size);
                BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(12), (uint)size);
            }

            await WriteAsync(descriptor, cancellation).ConfigureAwait(false);
            _entries.Add(new Entry(encoded, start, size, crc, dosTime, dosDate));
        }
        catch
        {
            _broken = true;
            throw;
        }
        finally
        {
            _writingEntry = false;
        }
    }

    /// <summary>Writes the central directory and the end record. Does nothing a second time, nor after a failure or <see cref="Abandon"/>.</summary>
    public async Task FinishAsync(CancellationToken cancellation)
    {
        if (_finished || _broken)
        {
            return;
        }

        _finished = true;
        try
        {
            ulong directoryStart = _offset;
            foreach (Entry entry in _entries)
            {
                await WriteAsync(CentralRecord(entry), cancellation).ConfigureAwait(false);
            }

            ulong directorySize = _offset - directoryStart;
            ulong count = (ulong)_entries.Count;
            bool zip64 = count >= Max16 || directoryStart >= Max32 || directorySize >= Max32;
            if (zip64)
            {
                ulong recordStart = _offset;
                byte[] record = new byte[56 + 20];
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0), Zip64EndRecord);
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(4), 44);
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(12), Version45);
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(14), Version45);

                // Disk numbers (16 and 20) stay zero.
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(24), count);
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(32), count);
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(40), directorySize);
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(48), directoryStart);
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(56), Zip64Locator);
                BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(64), recordStart);
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(72), 1);
                await WriteAsync(record, cancellation).ConfigureAwait(false);
            }

            byte[] end = new byte[22];
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(0), EndRecord);
            BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), count >= Max16 ? (ushort)Max16 : (ushort)count);
            BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), count >= Max16 ? (ushort)Max16 : (ushort)count);
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), directorySize >= Max32 ? (uint)Max32 : (uint)directorySize);
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), directoryStart >= Max32 ? (uint)Max32 : (uint)directoryStart);
            await WriteAsync(end, cancellation).ConfigureAwait(false);
        }
        catch
        {
            _broken = true;
            throw;
        }
    }

    /// <summary>The archive will not be finished: whatever was written stays without a central directory.</summary>
    public void Abandon() => _broken = true;

    /// <summary>Finishes the archive, unless it failed or was abandoned.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_finished && !_broken && !_writingEntry)
        {
            await FinishAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static byte[] CentralRecord(Entry entry)
    {
        bool bigSize = entry.Size >= Max32;
        bool bigOffset = entry.Offset >= Max32;
        int extraLength = bigSize || bigOffset ? 4 + ((bigSize ? 16 : 0) + (bigOffset ? 8 : 0)) : 0;
        byte[] record = new byte[46 + entry.Name.Length + extraLength];
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0), CentralHeader);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), Version45);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), extraLength > 0 ? Version45 : Version20);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), Utf8AndDescriptor);

        // Method 0 (stored) at 10.
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(12), entry.DosTime);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(14), entry.DosDate);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), entry.Crc);
        uint size32 = bigSize ? (uint)Max32 : (uint)entry.Size;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(20), size32);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(24), size32);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(28), (ushort)entry.Name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(30), (ushort)extraLength);

        // Comment length, disk number, internal and external attributes: zero.
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(42), bigOffset ? (uint)Max32 : (uint)entry.Offset);
        entry.Name.CopyTo(record.AsSpan(46));
        if (extraLength > 0)
        {
            Span<byte> extra = record.AsSpan(46 + entry.Name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(extra, 0x0001);
            BinaryPrimitives.WriteUInt16LittleEndian(extra[2..], (ushort)(extraLength - 4));
            int at = 4;

            // In the order the format fixes: the original size, the compressed size, then the offset.
            if (bigSize)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(extra[at..], entry.Size);
                BinaryPrimitives.WriteUInt64LittleEndian(extra[(at + 8)..], entry.Size);
                at += 16;
            }

            if (bigOffset)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(extra[at..], entry.Offset);
            }
        }

        return record;
    }

    private static (ushort Time, ushort Date) DosTime(DateTimeOffset modified)
    {
        DateTime utc = modified.UtcDateTime;
        if (utc.Year < 1980)
        {
            utc = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }
        else if (utc.Year > 2107)
        {
            utc = new DateTime(2107, 12, 31, 23, 59, 58, DateTimeKind.Utc);
        }

        return ((ushort)((utc.Hour << 11) | (utc.Minute << 5) | (utc.Second / 2)), (ushort)(((utc.Year - 1980) << 9) | (utc.Month << 5) | utc.Day));
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
    {
        await _output.WriteAsync(bytes, cancellation).ConfigureAwait(false);
        _offset += (ulong)bytes.Length;
    }

    private sealed record Entry(byte[] Name, ulong Offset, ulong Size, uint Crc, ushort DosTime, ushort DosDate);

    /// <summary>The stream an entry's body is written to: counts the bytes, runs the CRC, and writes them on, asynchronously only.</summary>
    private sealed class EntryStream(StoredZipWriter owner) : Stream
    {
        private uint _crc = uint.MaxValue;

        public ulong Count { get; private set; }

        public uint Crc => ~_crc;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _crc = Crc32.Update(_crc, buffer.Span);
            Count += (ulong)buffer.Length;
            await owner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        // Nothing is buffered here, so there is nothing to flush; the response flushes itself.
        public override void Flush()
        {
        }

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Write asynchronously.");

        public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException("Write asynchronously.");

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>CRC-32 of the ZIP format: the polynomial 0xEDB88320 reflected, 8 bytes at a time from tables made here.</summary>
    internal static class Crc32
    {
        private static readonly uint[][] Tables = Make();

        /// <summary>The CRC-32 of <paramref name="data"/>.</summary>
        public static uint Of(ReadOnlySpan<byte> data) => ~Update(uint.MaxValue, data);

        /// <summary>Continues a running value (start from <see cref="uint.MaxValue"/>; the result is the complement of the CRC).</summary>
        public static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            uint[] t0 = Tables[0];
            int i = 0;
            if (data.Length >= 8)
            {
                uint[] t1 = Tables[1], t2 = Tables[2], t3 = Tables[3], t4 = Tables[4], t5 = Tables[5], t6 = Tables[6], t7 = Tables[7];
                for (; i + 8 <= data.Length; i += 8)
                {
                    uint low = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]) ^ crc;
                    uint high = BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 4)..]);
                    crc = t7[low & 0xFF] ^ t6[(low >> 8) & 0xFF] ^ t5[(low >> 16) & 0xFF] ^ t4[low >> 24]
                        ^ t3[high & 0xFF] ^ t2[(high >> 8) & 0xFF] ^ t1[(high >> 16) & 0xFF] ^ t0[high >> 24];
                }
            }

            for (; i < data.Length; i++)
            {
                crc = t0[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }

            return crc;
        }

        private static uint[][] Make()
        {
            var tables = new uint[8][];
            tables[0] = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint value = n;
                for (int bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
                }

                tables[0][n] = value;
            }

            for (int k = 1; k < 8; k++)
            {
                tables[k] = new uint[256];
                for (int n = 0; n < 256; n++)
                {
                    uint previous = tables[k - 1][n];
                    tables[k][n] = tables[0][previous & 0xFF] ^ (previous >> 8);
                }
            }

            return tables;
        }
    }
}
