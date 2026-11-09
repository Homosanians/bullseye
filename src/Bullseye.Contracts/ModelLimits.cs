using System.Text.RegularExpressions;

namespace Bullseye.Contracts.Ai;

/// <summary>
/// What both ends of the model library (1d Task 18b) agree on: the control host, which holds the library, and the AI host,
/// which gets each model over <c>PutModel</c> and tests one over <c>TestModel</c>.
/// </summary>
public static partial class ModelLimits
{
    /// <summary>
    /// The largest model file taken, from a download, an upload or the control host. The largest file the catalogue lists is 15.5 MB
    /// (dfine-n) and the largest candidate measured, a plate detector, 28.6 MB; this leaves room for custom models many times that.
    /// </summary>
    public const long MaxFileBytes = 512L * 1024 * 1024;

    /// <summary>
    /// The most the AI host's cache of sent models holds in all. Above it, the models sent longest ago and not in use are taken out first;
    /// a model that still does not fit is refused.
    /// </summary>
    public const long MaxCacheBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>The bytes of one <c>PutModel</c> part: well under gRPC's 4 MiB message limit.</summary>
    public const int ChunkBytes = 1024 * 1024;

    /// <summary>The longest side of a <c>TestModel</c> picture, so its BGR rows fit one message (1280 × 960 × 3 is 3.5 MiB).</summary>
    public const int MaxTestSide = 1280;

    /// <summary>The most pixels of a <c>TestModel</c> picture.</summary>
    public const int MaxTestPixels = 1280 * 960;

    /// <summary>
    /// Whether a model's name can be used as it is: 1 to 64 ASCII letters, digits, dots, dashes or underscores, starting with a letter
    /// or a digit, and never two dots in a row, so a name is never a path or part of one.
    /// </summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>Whether a value is a SHA-256 written as 64 lower-case hex digits.</summary>
    public static bool IsSha256(string? value) => value is { Length: 64 } && value.All(character => char.IsAsciiDigit(character) || character is >= 'a' and <= 'f');

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
