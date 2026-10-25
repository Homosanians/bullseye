using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Bullseye.Control.Host.Cases;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class StoredZipWriterTests
{
    private static readonly DateTimeOffset Moment = new(2026, 10, 13, 8, 30, 14, TimeSpan.Zero);

    /// <summary>Bit by bit, the way the format defines it: the check on the table-driven CRC the writer uses.</summary>
    internal static uint ReferenceCrc(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    [Fact]
    public async Task What_is_written_reads_back_with_the_frameworks_zip_reader()
    {
        byte[] small = Encoding.UTF8.GetBytes("Hello, case.");
        byte[] large = new byte[300_001];
        new Random(7).NextBytes(large);
        var sink = new NoSeekSink();

        await using (var zip = new StoredZipWriter(sink))
        {
            await zip.AddAsync("README.txt", Moment, (entry, token) => entry.WriteAsync(small, token).AsTask(), CancellationToken.None);
            await zip.AddAsync("clips/01-gate/empty.mp4", Moment, static (_, _) => Task.CompletedTask, CancellationToken.None);

            // Written in uneven pieces, with a name that is not ASCII.
            await zip.AddAsync("clips/01-gate/двор.mp4", Moment.AddYears(1), async (entry, token) =>
            {
                for (int at = 0; at < large.Length; at += 70_001)
                {
                    await entry.WriteAsync(large.AsMemory(at, Math.Min(70_001, large.Length - at)), token);
                }
            }, CancellationToken.None);
        }

        using var archive = new ZipArchive(new MemoryStream(sink.Bytes()), ZipArchiveMode.Read);
        Assert.Equal(["README.txt", "clips/01-gate/empty.mp4", "clips/01-gate/двор.mp4"], archive.Entries.Select(entry => entry.FullName));
        Assert.Equal([small.Length, 0, large.Length], archive.Entries.Select(entry => (int)entry.Length));
        Assert.Equal([ReferenceCrc(small), 0u, ReferenceCrc(large)], archive.Entries.Select(entry => entry.Crc32));
        Assert.Equal(small, Read(archive.Entries[0]));
        Assert.Empty(Read(archive.Entries[1]));
        Assert.Equal(large, Read(archive.Entries[2]));
        Assert.Equal(new DateTime(2026, 10, 13, 8, 30, 14), archive.Entries[0].LastWriteTime.DateTime);
        Assert.Equal(sink.Bytes().Length, (int)sink.Length);
    }

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    [Fact]
    public void The_crc_is_the_standard_one_whatever_the_length_and_alignment()
    {
        // "123456789" is the standard check value of CRC-32.
        Assert.Equal(0xCBF43926u, StoredZipWriter.Crc32.Of("123456789"u8));
        byte[] data = new byte[1000];
        new Random(3).NextBytes(data);
        for (int length = 0; length < 40; length++)
        {
            Assert.Equal(ReferenceCrc(data.AsSpan(3, length)), StoredZipWriter.Crc32.Of(data.AsSpan(3, length)));
        }

        Assert.Equal(ReferenceCrc(data), StoredZipWriter.Crc32.Of(data));
    }

    [Fact]
    public async Task An_entry_over_four_gibibytes_gets_zip64_fields()
    {
        const long Size = (4L << 30) + 10;
        var sink = new CountingSink();
        byte[] block = new byte[1 << 20];
        for (int index = 0; index < block.Length; index++)
        {
            block[index] = (byte)index;
        }

        await using (var zip = new StoredZipWriter(sink))
        {
            await zip.AddAsync("clips/01-gate/big.mp4", Moment, async (entry, token) =>
            {
                long left = Size;
                while (left > 0)
                {
                    int piece = (int)Math.Min(block.Length, left);
                    await entry.WriteAsync(block.AsMemory(0, piece), token);
                    left -= piece;
                }
            }, CancellationToken.None);
            await zip.AddAsync("after.txt", Moment, (entry, token) => entry.WriteAsync("x"u8.ToArray(), token).AsTask(), CancellationToken.None);
        }

        byte[] tail = sink.Tail();
        long total = sink.Length;

        // End record: two entries, and the directory's offset is past 4 GiB, so the 32-bit field says "see the ZIP64 record".
        int end = tail.Length - 22;
        Assert.Equal(0x06054b50u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 10)));
        Assert.Equal(0xFFFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16)));

        // The locator, then the ZIP64 end record it points at.
        int locator = end - 20;
        Assert.Equal(0x07064b50u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(locator)));
        long recordAt = (long)BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(locator + 8));
        Assert.Equal(total - tail.Length + (locator - 56), recordAt);
        int record = locator - 56;
        Assert.Equal(0x06064b50u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(record)));
        Assert.Equal(2ul, BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(record + 32)));
        ulong directorySize = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(record + 40));
        ulong directoryAt = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(record + 48));
        Assert.True(directoryAt > 0xFFFFFFFFul);
        Assert.Equal((ulong)(total - tail.Length + record) - directorySize, directoryAt);

        // The first central record: sizes say "see the extra field", which holds the real size twice; the offset is small.
        int central = (int)(directoryAt - (ulong)(total - tail.Length));
        Assert.True(central >= 0, "the tail kept is too short for the directory");
        Assert.Equal(0x02014b50u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(central)));
        Assert.Equal((ushort)45, BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(central + 6)));
        Assert.Equal(0xFFFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(central + 20)));
        Assert.Equal(0xFFFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(central + 24)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(central + 42)));
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(central + 28));
        int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(central + 30));
        Assert.Equal(20, extraLength);
        int extra = central + 46 + nameLength;
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(extra)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(extra + 2)));
        Assert.Equal((ulong)Size, BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(extra + 4)));
        Assert.Equal((ulong)Size, BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(extra + 12)));

        // The second record starts after the big entry, so its offset is past 4 GiB and is in an extra field of its own.
        int second = extra + extraLength;
        Assert.Equal(0x02014b50u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(second)));
        Assert.Equal(0xFFFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(second + 42)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(second + 20)));
        Assert.Equal(12, BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(second + 30)));
    }

    [Fact]
    public async Task More_than_sixty_five_thousand_entries_get_a_zip64_end_record_and_read_back()
    {
        var sink = new NoSeekSink();
        await using (var zip = new StoredZipWriter(sink))
        {
            for (int index = 0; index < 65_540; index++)
            {
                await zip.AddAsync($"e/{index}", Moment, static (_, _) => Task.CompletedTask, CancellationToken.None);
            }
        }

        using var archive = new ZipArchive(new MemoryStream(sink.Bytes()), ZipArchiveMode.Read);
        Assert.Equal(65_540, archive.Entries.Count);
        Assert.Equal("e/65539", archive.Entries[^1].FullName);
    }

    [Fact]
    public async Task The_writer_never_seeks_or_writes_synchronously()
    {
        var sink = new NoSeekSink();

        await using (var zip = new StoredZipWriter(sink))
        {
            await zip.AddAsync("a", Moment, (entry, token) => entry.WriteAsync(new byte[100_000], token).AsTask(), CancellationToken.None);
            await zip.AddAsync("b", Moment, static async (entry, token) =>
            {
                await entry.WriteAsync(new byte[10], token);
                Assert.Throws<NotSupportedException>(() => entry.Write(new byte[1], 0, 1));
                Assert.Throws<NotSupportedException>(() => entry.Seek(0, SeekOrigin.Begin));
                Assert.Throws<NotSupportedException>(() => entry.Position);
            }, CancellationToken.None);
        }

        Assert.True(sink.Length > 100_000);
    }

    [Fact]
    public async Task An_archive_whose_entry_failed_or_that_was_abandoned_is_not_finished()
    {
        var failed = new NoSeekSink();
        await using (var zip = new StoredZipWriter(failed))
        {
            await zip.AddAsync("a", Moment, (entry, token) => entry.WriteAsync(new byte[10], token).AsTask(), CancellationToken.None);
            await Assert.ThrowsAsync<IOException>(() => zip.AddAsync("b", Moment, static (_, _) => throw new IOException("cut"), CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => zip.AddAsync("c", Moment, static (_, _) => Task.CompletedTask, CancellationToken.None));
        }

        var abandoned = new NoSeekSink();
        await using (var zip = new StoredZipWriter(abandoned))
        {
            await zip.AddAsync("a", Moment, (entry, token) => entry.WriteAsync(new byte[10], token).AsTask(), CancellationToken.None);
            zip.Abandon();
        }

        // No end record: no program takes what was written for a whole archive.
        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(failed.Bytes()), ZipArchiveMode.Read));
        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(abandoned.Bytes()), ZipArchiveMode.Read));
    }

    /// <summary>A response body: written to asynchronously only, and nothing else works.</summary>
    private sealed class NoSeekSink : Stream
    {
        private readonly MemoryStream _bytes = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _bytes.Length;

        public override long Position
        {
            get => throw new NotSupportedException("A response body has no position.");
            set => throw new NotSupportedException("A response body has no position.");
        }

        public byte[] Bytes() => _bytes.ToArray();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _bytes.WriteAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _bytes.WriteAsync(buffer, offset, count, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Write asynchronously.");

        public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException("Write asynchronously.");

        public override void Flush() => throw new NotSupportedException("Flush asynchronously.");

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException("A response body cannot seek.");

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Counts what is written and keeps the last 4 KiB, so that gibibytes pass through and none is held.</summary>
    private sealed class CountingSink : Stream
    {
        private const int Keep = 4096;
        private readonly byte[] _tail = new byte[Keep];
        private long _count;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _count;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public byte[] Tail() => _count >= Keep ? [.. _tail] : _tail[(Keep - (int)_count)..];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadOnlySpan<byte> span = buffer.Span;
            _count += span.Length;
            if (span.Length >= Keep)
            {
                span[^Keep..].CopyTo(_tail);
            }
            else
            {
                _tail.AsSpan(span.Length).CopyTo(_tail);
                span.CopyTo(_tail.AsSpan(Keep - span.Length));
            }

            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
