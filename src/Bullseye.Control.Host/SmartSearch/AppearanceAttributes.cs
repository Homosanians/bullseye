using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>An object's attribute rows (<c>enrichments</c>, kind <see cref="AttributeCondition.RowKind"/>) as values, whichever event they are told on.</summary>
public static class AppearanceAttributes
{
    /// <summary>A row's attribute and value, from its search key <c>&lt;attribute&gt;:&lt;value&gt;</c>; null for a row without one.</summary>
    public static (string Attribute, string Value)? Parts(Enrichment row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.SearchKey?.Split(':', 2) is [{ } attribute, { } value] ? (attribute, value) : null;
    }

    /// <summary>The rows' attribute values, those that have a confidence.</summary>
    public static IReadOnlyList<StoredAttributeValue> Stored(IEnumerable<Enrichment> rows) =>
        [.. rows.Where(row => row.Kind == AttributeCondition.RowKind && row.Confidence is not null)
            .Select(row => (Row: row, Parts: Parts(row)))
            .Where(each => each.Parts is not null)
            .Select(each => new StoredAttributeValue(each.Parts!.Value.Attribute, each.Parts.Value.Value, each.Row.Confidence!.Value))];

    /// <summary>
    /// The best row of each attribute at or above <paramref name="least"/> (the surest; of two as sure, the smaller id), by attribute. What
    /// is told of an object: all of them go together, and a direction alone, which no model found, is nothing to tell.
    /// </summary>
    public static SortedDictionary<string, (string Value, Enrichment Row)> Best(IEnumerable<Enrichment> rows, double least, string directionAttribute)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var chosen = new SortedDictionary<string, (string Value, Enrichment Row)>(StringComparer.Ordinal);
        foreach (Enrichment each in rows)
        {
            if (each.Kind != AttributeCondition.RowKind || each.Confidence is not { } p || p < least || Parts(each) is not { } parts)
            {
                continue;
            }

            if (!chosen.TryGetValue(parts.Attribute, out var held) || p > held.Row.Confidence
                || (p == held.Row.Confidence && string.CompareOrdinal(each.Id, held.Row.Id) < 0))
            {
                chosen[parts.Attribute] = (parts.Value, each);
            }
        }

        if (!chosen.Keys.Any(attribute => attribute != directionAttribute))
        {
            chosen.Clear();
        }

        return chosen;
    }
}
