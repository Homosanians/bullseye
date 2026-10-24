namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>What time zone strings a simulated camera takes.</summary>
public enum ZoneRuleSupport
{
    /// <summary>A POSIX TZ string, with or without a daylight saving rule (<c>CET-1CEST,M3.5.0,M10.5.0/3</c>).</summary>
    PosixRule,

    /// <summary>A fixed offset only (<c>UTC-3</c>): a string with a rule, which has a comma, is refused.</summary>
    FixedOffsetOnly,
}

/// <summary>
/// A simulated camera's clock, and the settings that go with it: how far it is from real time, the time
/// zone, the NTP servers. Mutable (SetSystemDateAndTime and the simulator's control path change it), and
/// thread safe. The offset is the camera's clock minus real time.
/// </summary>
public sealed class SimulatedClock(TimeSpan offset, bool refuseSet, ZoneRuleSupport zoneRules)
{
    private readonly Lock _gate = new();
    private TimeSpan _offset = offset;
    private bool _refuseSet = refuseSet;
    private ZoneRuleSupport _zoneRules = zoneRules;
    private string _dateTimeType = "NTP";
    private string _timeZone = "UTC0";
    private bool _daylightSavings;
    private bool _ntpFromDhcp;
    private IReadOnlyList<(string Type, string Address)> _ntpServers = [];

    /// <summary>The camera's clock minus real time.</summary>
    public TimeSpan Offset
    {
        get
        {
            lock (_gate)
            {
                return _offset;
            }
        }

        set
        {
            lock (_gate)
            {
                _offset = value;
            }
        }
    }

    /// <summary>True: SetSystemDateAndTime and SetNTP answer a SOAP fault and change nothing.</summary>
    public bool RefuseSet
    {
        get
        {
            lock (_gate)
            {
                return _refuseSet;
            }
        }

        set
        {
            lock (_gate)
            {
                _refuseSet = value;
            }
        }
    }

    /// <summary>What zone strings the camera takes.</summary>
    public ZoneRuleSupport ZoneRules
    {
        get
        {
            lock (_gate)
            {
                return _zoneRules;
            }
        }

        set
        {
            lock (_gate)
            {
                _zoneRules = value;
            }
        }
    }

    /// <summary>"Manual" or "NTP", as last set.</summary>
    public string DateTimeType
    {
        get
        {
            lock (_gate)
            {
                return _dateTimeType;
            }
        }
    }

    /// <summary>The time zone string as last set (POSIX TZ).</summary>
    public string TimeZone
    {
        get
        {
            lock (_gate)
            {
                return _timeZone;
            }
        }
    }

    /// <summary>The daylight saving flag as last set.</summary>
    public bool DaylightSavings
    {
        get
        {
            lock (_gate)
            {
                return _daylightSavings;
            }
        }
    }

    /// <summary>The NTP settings as last set.</summary>
    public (bool FromDhcp, IReadOnlyList<(string Type, string Address)> Servers) Ntp
    {
        get
        {
            lock (_gate)
            {
                return (_ntpFromDhcp, _ntpServers);
            }
        }
    }

    /// <summary>The camera's time now, in UTC.</summary>
    public DateTimeOffset Now(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return time.GetUtcNow() + Offset;
    }

    /// <summary>True when the camera takes this zone string.</summary>
    public bool Accepts(string zone) => ZoneRules == ZoneRuleSupport.PosixRule || !zone.Contains(',', StringComparison.Ordinal);

    /// <summary>Stores a set: the type, the zone, the daylight saving flag and, for a manual type, the new time (the offset from real time follows).</summary>
    public void Set(string dateTimeType, string timeZone, bool daylightSavings, DateTimeOffset? newUtc, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        lock (_gate)
        {
            _dateTimeType = dateTimeType;
            _timeZone = timeZone;
            _daylightSavings = daylightSavings;
            if (newUtc is { } moment)
            {
                _offset = moment - time.GetUtcNow();
            }
        }
    }

    /// <summary>Stores the NTP settings.</summary>
    public void SetNtp(bool fromDhcp, IReadOnlyList<(string Type, string Address)> servers)
    {
        lock (_gate)
        {
            _ntpFromDhcp = fromDhcp;
            _ntpServers = servers;
        }
    }
}
