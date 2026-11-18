using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// The AI load's history (2026-11-15): 24 hours at one point a minute for each series, in a fixed-size ring per series, kept in one
/// preallocated file so a restart keeps it. The file never grows: its size is set by <see cref="SeriesCap"/> and <see cref="Slots"/> when
/// it is made, and each closed minute overwrites its slot in place (one write pass a minute).
/// <para>Layout, little-endian: a 32-byte header (<c>BSAILD02</c>, <c>int32</c> series cap, <c>int32</c> slots), then one <c>int64</c>
/// unix minute per slot (0: empty), then each series' key (<see cref="KeyBytes"/> of UTF-8, zero-padded; empty: a free place), then each
/// series' slots as <c>float32</c> (NaN: not measured). A file of another shape is replaced by an empty one.</para>
/// <para>Durability (review, 2026-11-15): there is no checksum and no fsync (the box runs on eMMC). A minute's values are written
/// before its stamp, so a write cut off part way leaves the slot stamped with a minute more than a day old, which is never read. Without
/// fsync the system may still put the stamp on disk before the values; after a power cut that one minute can then show the values of the
/// same minute a day earlier. That is the price of no checksum, and it is accepted: a figure shown as a minute's worth, never a crash.</para>
/// A series with no measured value in the last day is dropped and its place reused, on load and with each minute; a series past the
/// cap, or whose key is too long, is not kept (each logged once). Thread-safe.
/// </summary>
public sealed class AiLoadRing
{
    /// <summary>One slot a minute for a day.</summary>
    public const int Slots = 1440;

    /// <summary>The most series kept: sources times their figures. A box with 3 modules uses about 75, per-camera figures being kept out of it.</summary>
    public const int SeriesCap = 256;

    /// <summary>The longest key, in UTF-8 bytes: a module id (32), a dot, "own.", and a figure id (32), with room.</summary>
    public const int KeyBytes = 80;

    public const int StepMs = 60_000;

    private const int HeaderBytes = 32;
    private static readonly byte[] Magic = "BSAILD02"u8.ToArray();

    private readonly string _path;
    private readonly ILogger _log;
    private readonly int _cap;
    private readonly Lock _gate = new();
    private readonly long[] _stamps = new long[Slots];
    private readonly float[] _values;
    private readonly string[] _keys;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private bool _failing;
    private bool _toldFull;
    private bool _toldLong;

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

    /// <summary>The series kept.</summary>
    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_gate)
            {
                return [.. _index.Keys];
            }
        }
    }

    /// <summary>
    /// Reads the file, or makes it at its full size when it is missing or of another shape, then drops the series with nothing measured in
    /// the day before <paramref name="nowUnixMs"/>. Never throws for the file's sake.
    /// </summary>
    public void Load(long nowUnixMs)
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length == FileBytes && TryRead(File.ReadAllBytes(_path)))
                {
                    Evict(nowUnixMs / StepMs, writeKeys: true);
                    return;
                }

                Clear();
                WriteWhole();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Failed(error.Message);
            }
        }
    }

    /// <summary>
    /// Keeps one minute: each key's value (null or not a finite float: not measured) in the minute's slot, and NaN there for every kept
    /// series not given, so a slot never shows a day-old value. Written to the file at once.
    /// </summary>
    public void Record(long minuteUnixMs, IReadOnlyDictionary<string, double?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        long minute = minuteUnixMs / StepMs;
        int slot = (int)(((minute % Slots) + Slots) % Slots);
        lock (_gate)
        {
            // Before the slot takes this minute's stamp: its old values are a day old and count for nothing.
            List<int> evicted = Evict(minute, writeKeys: false);
            _stamps[slot] = minute;
            var added = new List<int>();
            foreach ((string key, double? value) in values)
            {
                if (!_index.ContainsKey(key) && value is not null && Add(key) is int index)
                {
                    added.Add(index);
                }
            }

            foreach ((string key, int series) in _index)
            {
                _values[(series * Slots) + slot] = values.TryGetValue(key, out double? value) ? Single(value) : float.NaN;
            }

            Write(slot, [.. added, .. evicted]);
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
                    int slot = (int)(((minute % Slots) + Slots) % Slots);
                    float value = _values[(series * Slots) + slot];
                    values[minute - first] = _stamps[slot] == minute && float.IsFinite(value) ? Math.Round(value, 3) : null;
                }
            }
        }

        return (first * StepMs, values);
    }

    /// <summary>A value as the file keeps it: NaN unless it is a finite float (1e300 would be +Infinity, which JSON cannot carry).</summary>
    private static float Single(double? value) => value is double v && float.IsFinite((float)v) ? (float)v : float.NaN;

    /// <summary>
    /// Frees the places of series with no finite value in a slot stamped within the day up to <paramref name="minute"/>. Returns the
    /// places freed; with <paramref name="writeKeys"/> their keys are cleared in the file at once.
    /// </summary>
    private List<int> Evict(long minute, bool writeKeys)
    {
        var freed = new List<int>();
        foreach ((string key, int series) in _index.ToArray())
        {
            bool measured = false;
            for (int slot = 0; slot < Slots && !measured; slot++)
            {
                long stamp = _stamps[slot];
                measured = stamp > minute - Slots && stamp <= minute && float.IsFinite(_values[(series * Slots) + slot]);
            }

            if (!measured)
            {
                _index.Remove(key);
                _keys[series] = string.Empty;
                Array.Fill(_values, float.NaN, series * Slots, Slots);
                freed.Add(series);
            }
        }

        if (writeKeys && freed.Count > 0)
        {
            Write(slot: null, freed);
        }

        return freed;
    }

    private int? Add(string key)
    {
        if (Encoding.UTF8.GetByteCount(key) > KeyBytes)
        {
            if (!_toldLong)
            {
                _toldLong = true;
                AiLoadLog.KeyTooLong(_log, key[..Math.Min(key.Length, KeyBytes)], KeyBytes);
            }

            return null;
        }

        int index = Array.FindIndex(_keys, each => each.Length == 0);
        if (index < 0)
        {
            if (!_toldFull)
            {
                _toldFull = true;
                AiLoadLog.SeriesNotKept(_log, key, _cap);
            }

            return null;
        }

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

        Clear();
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
            if (key.Length > 0 && _index.TryAdd(key, series))
            {
                _keys[series] = key;
            }
        }

        offset = HeaderBytes + (Slots * 8) + (_cap * KeyBytes);
        for (int i = 0; i < _values.Length; i++, offset += 4)
        {
            _values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
        }

        return true;
    }

    private void Clear()
    {
        Array.Clear(_stamps);
        Array.Fill(_values, float.NaN);
        Array.Fill(_keys, string.Empty);
        _index.Clear();
    }

    /// <summary>The whole state, written to a new file and put in place of the old; a failure leaves no temporary file behind.</summary>
    private void WriteWhole()
    {
        string temporary = _path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] header = new byte[HeaderBytes];
                Magic.CopyTo(header, 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), _cap);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), Slots);
                stream.Write(header);
                byte[] stamps = new byte[Slots * 8];
                for (int slot = 0; slot < Slots; slot++)
                {
                    BinaryPrimitives.WriteInt64LittleEndian(stamps.AsSpan(slot * 8), _stamps[slot]);
                }

                stream.Write(stamps);
                for (int series = 0; series < _cap; series++)
                {
                    stream.Write(KeyOf(series));
                }

                stream.Write(ValuesOf(0, _values.Length));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private byte[] KeyOf(int series)
    {
        byte[] key = new byte[KeyBytes];
        Encoding.UTF8.GetBytes(_keys[series]).CopyTo(key, 0);
        return key;
    }

    private byte[] ValuesOf(int from, int count)
    {
        byte[] bytes = new byte[count * 4];
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), _values[from + i]);
        }

        return bytes;
    }

    /// <summary>
    /// In place: the keys and every slot of <paramref name="changed"/> places (new or freed series), then the minute's slot of every series
    /// and its stamp. A file that is missing (it could not be made at start, the disk full) is made whole from what is held.
    /// </summary>
    private void Write(int? slot, List<int> changed)
    {
        try
        {
            if (!File.Exists(_path))
            {
                WriteWhole();
            }
            else
            {
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.Read);
                long keys = HeaderBytes + (Slots * 8L);
                long values = keys + ((long)_cap * KeyBytes);
                foreach (int series in changed.Distinct())
                {
                    stream.Position = keys + ((long)series * KeyBytes);
                    stream.Write(KeyOf(series));
                    stream.Position = values + ((long)series * Slots * 4);
                    stream.Write(ValuesOf(series * Slots, Slots));
                }

                if (slot is int at)
                {
                    byte[] four = new byte[4];
                    foreach (int series in _index.Values)
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(four, _values[(series * Slots) + at]);
                        stream.Position = values + ((((long)series * Slots) + at) * 4);
                        stream.Write(four);
                    }

                    byte[] stamp = new byte[8];
                    BinaryPrimitives.WriteInt64LittleEndian(stamp, _stamps[at]);
                    stream.Position = HeaderBytes + (at * 8L);
                    stream.Write(stamp);
                }

                stream.Flush();
            }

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

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left for the next make, which overwrites it.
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
