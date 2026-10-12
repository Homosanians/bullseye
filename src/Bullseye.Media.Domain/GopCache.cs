namespace Bullseye.Media.Domain;

/// <summary>
/// Holds the last complete GOP and the current partial GOP of one stream, so a new
/// viewer can start decoding at once. Safe for one writer and any number of readers.
/// </summary>
public sealed class GopCache
{
    private readonly long _maxBytes;
    private readonly Lock _gate = new();
    private List<AccessUnit> _previous = [];
    private List<AccessUnit> _current = [];
    private long _previousBytes;
    private long _currentBytes;
    private long _overflowCount;

    /// <param name="maxBytes">
    /// Hard cap on cached bytes. A camera that never sends a keyframe, or a smart codec
    /// with a very long GOP, would otherwise grow the cache without limit.
    /// </param>
    public GopCache(long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _maxBytes = maxBytes;
    }

    /// <summary>How many times the current GOP was thrown away because it passed the cap.</summary>
    public long OverflowCount
    {
        get
        {
            lock (_gate)
            {
                return _overflowCount;
            }
        }
    }

    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _previousBytes + _currentBytes;
            }
        }
    }

    public void Append(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        lock (_gate)
        {
            if (unit.IsKeyframe)
            {
                _previous = _current;
                _previousBytes = _currentBytes;
                _current = [unit];
                _currentBytes = unit.Data.Length;
            }
            else if (_current.Count == 0)
            {
                // Nothing can be decoded before a keyframe, so there is nothing worth caching.
                return;
            }
            else
            {
                _current.Add(unit);
                _currentBytes += unit.Data.Length;
            }

            if (_previousBytes + _currentBytes > _maxBytes)
            {
                _previous = [];
                _previousBytes = 0;
            }

            if (_currentBytes > _maxBytes)
            {
                _current = [];
                _currentBytes = 0;
                _overflowCount++;
            }
        }
    }

    /// <summary>
    /// The frames a new viewer needs: from the most recent keyframe to the newest frame.
    /// Empty until a keyframe arrives, and again after an overflow until the next keyframe.
    /// </summary>
    public IReadOnlyList<AccessUnit> SnapshotFromLastKeyframe()
    {
        lock (_gate)
        {
            return [.. _current];
        }
    }

    /// <summary>The last complete GOP followed by the current partial GOP.</summary>
    public IReadOnlyList<AccessUnit> Snapshot()
    {
        lock (_gate)
        {
            return [.. _previous, .. _current];
        }
    }
}
