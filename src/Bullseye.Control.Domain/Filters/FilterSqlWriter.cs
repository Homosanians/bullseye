using System.Globalization;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// Collects the query form of a filter's conditions: SQL text over <c>events</c> and <c>objects</c> of the log database, every value a named
/// parameter (<see cref="Parameters"/>) that the caller binds. The domain writes no database code; the host binds the values and registers
/// <see cref="WeekOnFunction"/> on the connection. One writer per statement.
/// </summary>
public sealed class FilterSqlWriter(string prefix = "$fc")
{
    /// <summary>
    /// The SQL function the time condition calls: <c>bullseye_week_on(days, start_ms)</c> is 1 when the hour of <c>start_ms</c> on the box's
    /// wall clock is on in <c>days</c> (the seven strings of a <c>WeekSchedule</c>, joined), else 0. SQLite's own <c>localtime</c> is the
    /// server's zone, not the box's <c>time.zone</c>, so the host gives this one, which calls <c>WeekSchedule.IsOn</c>.
    /// </summary>
    public const string WeekOnFunction = "bullseye_week_on";

    private readonly List<KeyValuePair<string, object>> _parameters = [];
    private int _objects;

    /// <summary>The values to bind, by name.</summary>
    public IReadOnlyList<KeyValuePair<string, object>> Parameters => _parameters;

    /// <summary>A value as a parameter: its name.</summary>
    public string Value(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string name = prefix + _parameters.Count.ToString(CultureInfo.InvariantCulture);
        _parameters.Add(new(name, value));
        return name;
    }

    /// <summary>The values as parameters, comma separated.</summary>
    public string List(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return string.Join(", ", values.Select(Value));
    }

    /// <summary>A fresh alias for an object subquery, so nested groups never share one.</summary>
    internal string NextObjectAlias() => "fo" + (_objects++).ToString(CultureInfo.InvariantCulture);
}
