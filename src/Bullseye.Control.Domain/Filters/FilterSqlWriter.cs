using System.Globalization;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// Collects the query form of a filter's conditions: SQL text over <c>events</c> and <c>objects</c> of the log database, every value a named
/// parameter (<see cref="Parameters"/>) that the caller binds. The domain writes no database code; the host binds the values, and every log
/// database connection has <see cref="WeekOnFunction"/> and <see cref="CosineFunction"/>. One writer per statement.
/// </summary>
public sealed class FilterSqlWriter(string prefix = "$fc")
{
    /// <summary>
    /// The SQL function the <c>describes</c> condition calls (1g D14): <c>bullseye_cosine(vector, q)</c> is the cosine of two stored vectors
    /// (the <c>embeddings.vector</c> encoding), each brought to unit length, computed as the in-memory form's vector search computes it, so both
    /// forms see the same number; null when either cannot be read or their lengths differ.
    /// </summary>
    public const string CosineFunction = "bullseye_cosine";

    /// <summary>
    /// The SQL function the time condition calls: <c>bullseye_week_on(days, start_ms, zone)</c> is 1 when the hour of <c>start_ms</c> on the
    /// wall clock of the time zone <c>zone</c> (the box's <c>time.zone</c>) is on in <c>days</c> (the seven strings of a <c>WeekSchedule</c>,
    /// joined), else 0. SQLite's own <c>localtime</c> is the server's zone, so the host gives this one, which calls <c>WeekSchedule.IsOn</c>.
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
