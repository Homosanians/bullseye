using Microsoft.Extensions.Logging;

namespace Bullseye.Diagnostics;

/// <summary>
/// One severity rule. A rule with only <paramref name="CategoryPrefix"/> is a scope rule:
/// it sets the minimum level for a component. A rule with an attribute name and value is
/// an attribute rule: it applies to lines that carry that property, such as one camera.
/// An attribute rule may also be limited to a category prefix.
/// </summary>
public sealed record LogRule(
    LogLevel MinimumLevel,
    string? CategoryPrefix = null,
    string? AttributeName = null,
    string? AttributeValue = null)
{
    public bool IsAttributeRule => AttributeName is not null;
}

/// <summary>
/// Decides whether a log line is written. The most specific matching rule wins: an
/// attribute rule beats a scope rule, and a longer category prefix beats a shorter one.
/// </summary>
public sealed class LogRuleSet
{
    private readonly LogRule[] _rules;

    public LogRuleSet(LogLevel defaultLevel, IEnumerable<LogRule>? rules = null)
    {
        DefaultLevel = defaultLevel;
        _rules = rules is null ? [] : [.. rules];
        LowestLevel = _rules.Length == 0
            ? defaultLevel
            : (LogLevel)Math.Min((int)defaultLevel, _rules.Min(rule => (int)rule.MinimumLevel));
    }

    public LogLevel DefaultLevel { get; }

    /// <summary>The lowest level any rule can let through; nothing below it needs formatting.</summary>
    public LogLevel LowestLevel { get; }

    public LogLevel MinimumLevel(string category, IReadOnlyDictionary<string, string> attributes)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(attributes);

        LogRule? best = null;
        foreach (LogRule rule in _rules)
        {
            if (rule.CategoryPrefix is not null && !category.StartsWith(rule.CategoryPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (rule.IsAttributeRule
                && !(attributes.TryGetValue(rule.AttributeName!, out string? value)
                    && string.Equals(value, rule.AttributeValue, StringComparison.Ordinal)))
            {
                continue;
            }

            if (best is null || IsMoreSpecific(rule, best))
            {
                best = rule;
            }
        }

        return best?.MinimumLevel ?? DefaultLevel;
    }

    public bool IsEnabled(string category, LogLevel level, IReadOnlyDictionary<string, string> attributes) =>
        level != LogLevel.None && level >= MinimumLevel(category, attributes);

    private static bool IsMoreSpecific(LogRule candidate, LogRule current)
    {
        if (candidate.IsAttributeRule != current.IsAttributeRule)
        {
            return candidate.IsAttributeRule;
        }

        return (candidate.CategoryPrefix?.Length ?? 0) > (current.CategoryPrefix?.Length ?? 0);
    }
}

/// <summary>
/// Holds the rule set in use. Replacing <see cref="Current"/> takes effect on the next
/// log line, which is how severity changes without a restart.
/// </summary>
public sealed class LogRuleSource(LogRuleSet initial)
{
    private volatile LogRuleSet _current = initial ?? throw new ArgumentNullException(nameof(initial));

    public LogRuleSet Current
    {
        get => _current;
        set => _current = value ?? throw new ArgumentNullException(nameof(value));
    }
}
