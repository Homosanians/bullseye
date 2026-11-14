using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// The AI load's history (2026-11-15): 24 hours at one point a minute for each series, in a fixed-size ring per series, kept in one
/// preallocated file so a restart keeps it. The file never grows: its size is set by <see cref="SeriesCap"/> and <see cref="Slots"/> when
/// it is made, and each closed minute overwrites its slot in place (one write pass a minute, no fsync: the box runs on eMMC).
/// <para>Layout, little-endian: a 32-byte header (<c>BSAILD01</c>, <c>int32</c> series cap, <c>int32</c> slots), then one <c>int64</c>
/// unix minute per slot (0: empty), then each series' key (64 bytes of UTF-8, zero-padded; empty: unused), then each series' slots as
/// <c>float32</c> (NaN: not measured). A minute's values are written before its stamp, so a write torn by a power cut leaves the slot
/// stamped with a minute more than a day old, which is never read. A file of another shape is replaced by an empty one.</para>
/// A series past the cap is not kept (logged once). Thread-safe.
/// </summary>
public sealed class AiLoadRing
{
    /// <summary>One slot a minute for a day.</summary>
    public const int Slots = 1440;

    /// <summary>The most series kept: sources times their figures. A box with 3 modules uses about 60.</summary>
    public const int SeriesCap = 256;

    /// <summary>The longest key, in UTF-8 bytes.</summary>
    public const int KeyBytes = 64;

    public const int StepMs = 60_000;

    private const int HeaderBytes = 32;
    private static readonly byte[] Magic = "BSAILD01"u8.ToArray();

    private readonly string _path;
    private readonly ILogger _log;
    private readonly int _cap;
    private readonly Lock _gate = new();
    private readonly long[] _stamps = new long[Slots];
    private readonly float[] _values;
    private readonly string[] _keys;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private bool _failing;
    private bool _full;

    public AiLoadRing(string path, ILogger<AiLoadRing> log, int seriesCap = SeriesCap)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(log);
        _path = path;
        _log = log;
        _cap = seriesCap;
        _values = new float[_cap * Slots];
        _keys = new string[_cap];
        Array.Fill(_values, float.NaN);
        Array.Fill(_keys, string.Empty);
    }

    /// <summary>The file's size: fixed by the cap and the slots.</summary>
    public long FileBytes => HeaderBytes + (Slots * 8L) + ((long)_cap * KeyBytes) + ((long)_cap * Slots * 4);

    /// <summary>The series kept, in the order they came.</summary>
    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_gate)
            {
                return [.. _keys.Take(_index.Count)];
            }
        }
    }

    /// <summary>Reads the file, or makes it at its full size when it is missing or of another shape. Never throws for the file's sake.</summary>
    public void Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length == FileBytes && TryRead(File.ReadAllBytes(_path)))
                {
                    return;
                }

                Make();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Failed(error.Message);
            }
        }
    }

    /// <summary>
    /// Keeps one minute: each key's value (null: not measured) in the minute's slot, and NaN there for every kept series not given, so a
    /// slot never shows a day-old value. Written to the file at once.
    /// </summary>
    public void Record(long minuteUnixMs, IReadOnlyDictionary<string, double?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        long minute = minuteUnixMs / StepMs;
        int slot = (int)(minute % Slots);
        lock (_gate)
        {
            var added = new List<int>();
            foreach (string key in values.Keys)
            {
                if (!_index.ContainsKey(key) && Add(key) is int index)
                {
                    added.Add(index);
                }
            }

            for (int series = 0; series < _index.Count; series++)
            {
                _values[(series * Slots) + slot] = values.TryGetValue(_keys[series], out double? value) && value is double v && double.IsFinite(v) ? (float)v : float.NaN;
            }

            _stamps[slot] = minute;
            Write(slot, added);
        }
    }

    /// <summary>The series' last 24 hours up to <paramref name="nowUnixMs"/>'s minute, oldest first: <see cref="Slots"/> values, null where not measured.</summary>
    public (long StartUnixMs, IReadOnlyList<double?> Values) Series(string key, long nowUnixMs)
    {
        long last = nowUnixMs / StepMs;
        long first = last - Slots + 1;
        var values = new double?[Slots];
        lock (_gate)
        {
            if (_index.TryGetValue(key, out int series))
            {
                for (long minute = first; minute <= last; minute++)
                {
                    int slot = (int)(minute % Slots);
                    float value = _values[(series * Slots) + slot];
                    values[minute - first] = _stamps[slot] == minute && !float.IsNaN(value) ? Math.Round(value, 3) : null;
                }
            }
        }

        return (first * StepMs, values);
    }

    private int? Add(string key)
    {
        if (_index.Count >= _cap || Encoding.UTF8.GetByteCount(key) > KeyBytes)
        {
            if (!_full)
            {
                _full = true;
                AiLoadLog.SeriesNotKept(_log, key, _cap);
            }

            return null;
        }

        int index = _index.Count;
        _index[key] = index;
        _keys[index] = key;
        Array.Fill(_values, float.NaN, index * Slots, Slots);
        return index;
    }

    private bool TryRead(byte[] bytes)
    {
        if (!bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic)
            || BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)) != _cap
            || BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12)) != Slots)
        {
            return false;
        }

        int offset = HeaderBytes;
        for (int slot = 0; slot < Slots; slot++, offset += 8)
        {
            _stamps[slot] = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset));
        }

        for (int series = 0; series < _cap; series++, offset += KeyBytes)
        {
            ReadOnlySpan<byte> raw = bytes.AsSpan(offset, KeyBytes);
            int length = raw.IndexOf((byte)0);
            string key = Encoding.UTF8.GetString(length < 0 ? raw : raw[..length]);
            if (key.Length == 0)
            {
                break;
            }

            _keys[series] = key;
            _index[key] = series;
        }

        offset = HeaderBytes + (Slots * 8) + (_cap * KeyBytes);
        for (int i = 0; i < _values.Length; i++, offset += 4)
        {
            _values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
        }

        return true;
    }

    /// <summary>A new file of its full size: the header, no stamp, no key, every value NaN.</summary>
    private void Make()
    {
        string temporary = _path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] header = new byte[HeaderBytes];
            Magic.CopyTo(header, 0);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), _cap);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), Slots);
            stream.Write(header);
            stream.Write(new byte[(Slots * 8) + (_cap * KeyBytes)]);
            byte[] nan = new byte[Slots * 4];
            for (int i = 0; i < Slots; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(nan.AsSpan(i * 4), float.NaN);
            }

            for (int series = 0; series < _cap; series++)
            {
                stream.Write(nan);
            }

            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
        Array.Clear(_stamps);
        Array.Fill(_values, float.NaN);
        Array.Fill(_keys, string.Empty);
        _index.Clear();
    }

    /// <summary>The minute's slot of every series, new keys with their cleared slots, then the stamp, in place.</summary>
    private void Write(int slot, List<int> added)
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.Read);
            byte[] four = new byte[4];
            long values = HeaderBytes + (Slots * 8L) + ((long)_cap * KeyBytes);
            foreach (int series in added)
            {
                byte[] key = new byte[KeyBytes];
                Encoding.UTF8.GetBytes(_keys[series]).CopyTo(key, 0);
                stream.Position = HeaderBytes + (Slots * 8L) + ((long)series * KeyBytes);
                stream.Write(key);
                byte[] all = new byte[Slots * 4];
                for (int i = 0; i < Slots; i++)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(all.AsSpan(i * 4), _values[(series * Slots) + i]);
                }

                stream.Position = values + ((long)series * Slots * 4);
                stream.Write(all);
            }

            for (int series = 0; series < _index.Count; series++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(four, _values[(series * Slots) + slot]);
                stream.Position = values + (((long)series * Slots) + slot) * 4;
                stream.Write(four);
            }

            byte[] stamp = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(stamp, _stamps[slot]);
            stream.Position = HeaderBytes + (slot * 8L);
            stream.Write(stamp);
            stream.Flush();
            if (_failing)
            {
                _failing = false;
                AiLoadLog.RingBack(_log, _path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Failed(error.Message);
        }
    }

    private void Failed(string message)
    {
        if (!_failing)
        {
            _failing = true;
            AiLoadLog.RingFailed(_log, _path, message);
        }
    }
}
