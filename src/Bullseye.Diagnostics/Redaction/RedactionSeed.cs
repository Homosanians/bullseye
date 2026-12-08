namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// The sensitive values a diagnostics file must not hold, read from the database and the modules before anything is
/// redacted, and the sources that could not be read.
/// </summary>
public sealed class RedactionSeed
{
    private readonly List<SeededValue> values = [];
    private readonly List<SeedGap> gaps = [];

    /// <summary>The sources that failed, so the logs they would have scrubbed are left out.</summary>
    public IReadOnlyList<SeedGap> Gaps => gaps;

    /// <summary>Every value added, in the order it was added.</summary>
    public IEnumerable<SeededValue> Values => values;

    /// <summary>Adds a value; <paramref name="order"/> is its creation order in the database and numbers its token (<c>Camera 3</c>).</summary>
    public void Add(SensitiveKind kind, string value, int order)
    {
        ArgumentNullException.ThrowIfNull(value);
        values.Add(new SeededValue(kind, value, order));
    }

    /// <summary>Records a source that failed; a null <paramref name="categoryPrefix"/> stands for all logs.</summary>
    public void MarkGap(string source, string? categoryPrefix, string reason) =>
        gaps.Add(new SeedGap(source, categoryPrefix, reason));
}

/// <summary>A seed source that failed, and the log categories it would have scrubbed (null: all).</summary>
public sealed record SeedGap(string Source, string? CategoryPrefix, string Reason);

/// <summary>One sensitive value and its creation order.</summary>
public sealed record SeededValue(SensitiveKind Kind, string Value, int Order);
