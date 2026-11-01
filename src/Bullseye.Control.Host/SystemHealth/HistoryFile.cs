using System.Buffers.Binary;
using System.Text;
using Bullseye.Control.Domain.SystemHealth;

namespace Bullseye.Control.Host.SystemHealth;

/// <summary>
/// The minute points of the system figures, appended to a small file so a week of charts survives a
/// restart. One record a minute, little-endian:
/// <c>int32 length</c>, <c>int64 unixMs</c>, <c>uint16 count</c>, then per key a length-prefixed UTF-8
/// <c>string</c> (as <see cref="BinaryWriter"/> writes it) and a <c>double</c> (NaN for null), then a
/// <c>uint32</c> CRC-32 of the record from <c>length</c> through the last value. <c>length</c> counts
/// every byte after itself, the CRC included. Each record is written with one write and flushed,
/// without fsync (the box runs on eMMC); a record torn by a power cut fails its length or CRC check, and
/// loading cuts the file there. Thread-safe.
/// </summary>
public sealed class HistoryFile(string path, TimeProvider time, ILogger<HistoryFile> log)
{
    /// <summary>How far back <see cref="Compact"/> keeps records.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    private const int LengthSize = sizeof(int);
    private const int CrcSize = sizeof(uint);
    private const int MinLength = sizeof(long) + sizeof(ushort) + CrcSize;
    private const int MaxLength = 1 << 20;

    private readonly Lock _gate = new();
    private bool _failing;

    /// <summary>Appends one minute. A failure is logged once until a write works again, and never thrown.</summary>
    public void Append(long unixMs, IReadOnlyDictionary<string, double?> values)
    {
        byte[] record = Encode(unixMs, values);
        lock (_gate)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    stream.Write(record);
                    stream.Flush();
                }

                if (_failing)
                {
                    _failing = false;
                    HistoryFileLog.AppendRecovered(log, path);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!_failing)
                {
                    _failing = true;
                    HistoryFileLog.AppendFailed(log, path, error.Message);
                }
            }
        }
    }

    /// <summary>
    /// Loads every whole record into <paramref name="history"/>, oldest first, leaving out keys
    /// <paramref name="keep"/> refuses. Stops at the first short or damaged record and cuts the file
    /// there. Returns the number of records loaded; a missing file loads none.
    /// </summary>
    public int LoadInto(MetricHistory history, Func<string, bool> keep)
    {
        lock (_gate)
        {
            byte[] bytes;
            try
            {
                if (!File.Exists(path))
                {
                    return 0;
                }

                bytes = File.ReadAllBytes(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                HistoryFileLog.LoadFailed(log, path, error.Message);
                return 0;
            }

            int loaded = 0;
            int offset = 0;
            while (TryDecode(bytes, offset, out int length, out long unixMs, out Dictionary<string, double?>? values))
            {
                foreach (string key in values.Keys.Where(key => !keep(key)).ToArray())
                {
                    values.Remove(key);
                }

                history.LoadMinute(unixMs, values);
                loaded++;
                offset += length;
            }

            if (offset < bytes.Length)
            {
                Truncate(offset, loaded);
            }

            return loaded;
        }
    }

    /// <summary>Rewrites the file with only the records newer than <see cref="Keep"/>, replacing it atomically.</summary>
    public void Compact()
    {
        lock (_gate)
        {
            string temporary = path + ".tmp";
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                byte[] bytes = File.ReadAllBytes(path);
                long cutoff = (time.GetUtcNow() - Keep).ToUnixTimeMilliseconds();
                using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int offset = 0;
                    while (TryDecode(bytes, offset, out int length, out long unixMs, out _))
                    {
                        if (unixMs > cutoff)
                        {
                            output.Write(bytes, offset, length);
                        }

                        offset += length;
                    }

                    output.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                HistoryFileLog.CompactFailed(log, path, error.Message);
            }
        }
    }

    private static byte[] Encode(long unixMs, IReadOnlyDictionary<string, double?> values)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0); // the length, filled in below
            writer.Write(unixMs);
            writer.Write(checked((ushort)values.Count));
            foreach ((string key, double? value) in values)
            {
                writer.Write(key);
                writer.Write(value ?? double.NaN);
            }

            writer.Write(0u); // the CRC, filled in below
        }

        byte[] record = buffer.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(record, record.Length - LengthSize);
        uint crc = Crc32Ieee.Compute(record.AsSpan(0, record.Length - CrcSize));
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(record.Length - CrcSize), crc);
        return record;
    }

    /// <summary>Reads the record at <paramref name="offset"/>; false when it is short, damaged or absent. <paramref name="length"/> is its whole size.</summary>
    private static bool TryDecode(byte[] bytes, int offset, out int length, out long unixMs, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Dictionary<string, double?>? values)
    {
        length = 0;
        unixMs = 0;
        values = null;
        int remaining = bytes.Length - offset;
        if (remaining < LengthSize)
        {
            return false;
        }

        int body = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        if (body is < MinLength or > MaxLength || body > remaining - LengthSize)
        {
            return false;
        }

        int whole = LengthSize + body;
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + whole - CrcSize));
        if (Crc32Ieee.Compute(bytes.AsSpan(offset, whole - CrcSize)) != stored)
        {
            return false;
        }

        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, offset + LengthSize, body - CrcSize, writable: false), Encoding.UTF8);
            long at = reader.ReadInt64();
            int count = reader.ReadUInt16();
            var read = new Dictionary<string, double?>(count, StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string key = reader.ReadString();
                double value = reader.ReadDouble();
                read[key] = double.IsNaN(value) ? null : value;
            }

            if (reader.BaseStream.Position != reader.BaseStream.Length)
            {
                return false;
            }

            length = whole;
            unixMs = at;
            values = read;
            return true;
        }
        catch (Exception error) when (error is EndOfStreamException or IOException or DecoderFallbackException or FormatException)
        {
            return false;
        }
    }

    private void Truncate(int length, int records)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
            stream.SetLength(length);
            HistoryFileLog.TailCut(log, path, records);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            HistoryFileLog.LoadFailed(log, path, error.Message);
        }
    }
}
